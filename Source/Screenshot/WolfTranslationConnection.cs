using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed class EmbeddedTransportBusyException : IOException
{internal EmbeddedTransportBusyException(Exception inner):base("游戏连接暂时忙，正在等待恢复。",inner){}}

internal sealed class WolfTranslationConnection : IResumableTranslationMailbox
{
    public TranslationMailbox Mailbox { get; }
    public void Remember(GameInfo game)
    {
        if(Connected&&peer!=null)Mailbox.Arm(game,peer,folder,secret,id);
    }

    private readonly string exe,folder,secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly SemaphoreSlim gate=new(1,1);private readonly CancellationTokenSource lifetime=new();
    private Process? peer,launcher;private int id;private bool ready,disposed;
    internal WolfTranslationConnection(string exe):this(exe,null){}
    internal WolfTranslationConnection(string exe,TranslationMailbox? resume){
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            secret=resume.ResumeRecord.Secret;
            id=resume.FirstId;
        }
        this.exe=Path.GetFullPath(exe);folder=resume?.ResumeRecord.Directory??NativeGameSessionFiles.Create(exe,"wolf");}
    public bool Connected=>ready&&!disposed&&peer is not null&&!peer.HasExited;
    private IReadOnlySet<char> displaySeparators = new HashSet<char>();
    private TranslationWorkspaceStore? displayStore;
    private IReadOnlyDictionary<string,string> speakerCache = new Dictionary<string,string>();
    internal void ConfigureDisplay(ApiSettings settings)
    {
        displayStore=TranslationWorkspaceStore.For(exe,settings);
        var display=RpgTranslationCache.LoadDisplay(exe,settings);
        var labels=CatalogPersistence182.Read<Dictionary<string,string>>(display.Path+".wolf-speakers.json")
            ?? new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var pair in GameSpeakerLabels.Roles(displayStore))labels.TryAdd(pair.Key,pair.Value);
        foreach(var pair in display.Entries)labels[pair.Key]=pair.Value;
        foreach(var pair in displayStore.Snapshot().Manual)labels[pair.Key]=pair.Value;
        speakerCache=labels;
        using var scope=GameTranslationLiterals.ForGame(exe);
        displaySeparators=WolfInterpreterRules.ActiveSeparators;
        if(displaySeparators.Count>0 && WolfSentenceProfile.Read(exe,"") is not null)displaySeparators=new HashSet<char>();
    }
    private string Render(string text)=>displayStore is null ? text :
        WolfInterpreterRules.RenderHeaders(text,displaySeparators,displayStore.Snapshot().Terms,speakerCache);
    internal ApiSettings? NumericSettings {get;set;}
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        var overflow=new List<string>();
        var accepted=new Dictionary<string,string>(StringComparer.Ordinal);long bytes=1024;
        foreach(var p in entries){if(p.Key.Length is <1 or >6000||p.Value.Length is <1 or >12000||p.Key.Contains('\0')||p.Value.Contains('\0')||!RpgTranslationText.ValidCachedPair(p.Key,p.Value,EmbeddedTextSyntax.Wolf))continue;long cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p))+64;if(bytes+cost>30L*1024*1024||accepted.Count>=100000){overflow.Add(p.Key);continue;}accepted[p.Key]=Render(WolfDisplayWrapping.Fit(p.Key,p.Value));bytes+=cost;}
        File.WriteAllText(Path.Combine(folder,"startup.json"),JsonSerializer.Serialize(new{secret,entries=accepted,numericRows=NumericBridgeRules.Startup(exe,NumericSettings,accepted)}),new UTF8Encoding(false));
        EmbeddedStartupTail.For(this).Set(accepted.Count,overflow);
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(!WolfGameAdapter.IsInstalled(exe))throw new IOException("翻译组件不完整或游戏已更新，请重新应用翻译。");
        string component=GameMakerGameAdapter.InGame(exe,WolfGameAdapter.Folder);
        var info=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe),CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        GameLaunchEnvironment.ClearSession(info);
        GameTestCopyEnvironment.Apply(info);NativeGameSessionFiles.ApplySteamIdentity(info);
        GameFontSettings.ApplyWolfLaunch(info,exe);
        info.FileName=Path.Combine(component,"FusionWolfLaunch.exe");info.ArgumentList.Add(exe);info.ArgumentList.Add(Path.Combine(component,"FusionWolf.dll"));
        // Optional, resource-verified whole-display source contract. Unknown
        // games continue through the existing renderer/cache path unchanged.
        WolfSentenceProfile.WriteSession(exe,folder,secret);
        info.Environment["FUSION_WOLF_SESSION"]=folder;info.Environment["FUSION_WOLF_SECRET"]=secret;
        info.Environment["FUSION_WOLF_TRANSLATION"]=translationAtStartup?"1":"0";info.Environment["FUSION_WOLF_OWNER_PID"]=Environment.ProcessId.ToString();return info;
    }
    internal bool SteamLaunch {get;set;}
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        ct.Token.ThrowIfCancellationRequested();
        var info=StartInfo(translationAtStartup);
        if(SteamLaunch&&translationAtStartup)return await WolfSteamLaunch.LaunchAsync(exe,info,ct.Token).ConfigureAwait(false);
        ct.CancelAfter(35000);
        launcher=Process.Start(info)??throw new IOException("未能准备游戏启动。");
        try
        {
            while(true)
            {
                ct.Token.ThrowIfCancellationRequested();
                if(await GodotFileTransport.ReadJsonAsync(Path.Combine(folder,"launch.json"),ct.Token) is {} reply)
                {
                    if(reply.GetProperty("secret").GetString()!=secret)throw new IOException("游戏启动记录验证失败。");
                    if(!reply.GetProperty("ok").GetBoolean())throw new IOException("WOLF 内嵌组件未能加载（阶段 "+reply.GetProperty("error").GetInt32()+"），原游戏文件未改动。");
                    var actual=Process.GetProcessById(reply.GetProperty("pid").GetInt32());
                    if(!string.Equals(actual.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase)){actual.Dispose();throw new IOException("游戏进程路径不匹配。");}
                    return actual;
                }
                if(launcher.HasExited)throw new IOException("WOLF 启动组件已退出，未建立游戏连接。");
                await Task.Delay(25,ct.Token);
            }
        }
        catch{if(!launcher.HasExited)launcher.Kill();throw;}
    }
    public void Launched(int pid){peer=Process.GetProcessById(pid);}
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);ct.CancelAfter(15000);
        while(true)
        {
            ct.Token.ThrowIfCancellationRequested();if(peer?.HasExited!=false)throw new IOException("游戏已退出。");
            if(await GodotFileTransport.ReadJsonAsync(Path.Combine(folder,"hello.json"),ct.Token) is {} hello)
            {
                if(hello.GetProperty("secret").GetString()!=secret||hello.GetProperty("protocol").GetInt32()!=133||hello.GetProperty("engine").GetString()!="wolf"||hello.GetProperty("pid").GetInt32()!=peer.Id)throw new IOException("WOLF 翻译连接验证失败。");
                ready=true;return;
            }
            await Task.Delay(25,ct.Token);
        }
    }
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);if(!TranslationFrameCommands.WaitForFrame(request))ct.CancelAfter(15000);bool entered=false;
        if(request["op"]?.GetValue<string>()=="translationDisable"&&Connected)
        {
            await TranslationFrameCommands.PublishRestoreIntentAsync(folder,secret,ct.Token);
        }
        try
        {
            await gate.WaitAsync(ct.Token);entered=true;
            if(!Connected)throw new IOException("游戏连接已关闭。");int current=Mailbox.Advance(ref id);var q=PrepareFontRequest(exe,request);
            if(q["op"]?.GetValue<string>()=="translationApply" && q["entries"] is JsonArray rows && displayStore is not null){
                q=(JsonObject)q.DeepClone();
                foreach(var row in (JsonArray)q["entries"]!)if(row is JsonObject entry && entry["text"]?.GetValue<string>() is {} textValue)entry["text"]=Render(textValue);
            }
            q["id"]=current;q["secret"]=secret;
            string text=q.ToJsonString();if(Encoding.UTF8.GetByteCount(text)>262144)throw new IOException("翻译请求超过限制。");
            await GodotFileTransport.PublishAsync(Path.Combine(folder,"request.json"),text,ct.Token);string response=Path.Combine(folder,"response-"+current+".json");
            while(true)
            {
                ct.Token.ThrowIfCancellationRequested();if(!Connected)throw new IOException("游戏连接已关闭。");
                if(await GodotFileTransport.ReadJsonAsync(response,ct.Token) is {} r)
                {
                    if(r.GetProperty("id").GetInt32()!=current||r.GetProperty("secret").GetString()!=secret)throw new IOException("游戏响应验证失败。");
                    if(!r.GetProperty("ok").GetBoolean())
                    {
                        TryDeleteResponse(response);
                        string message=r.TryGetProperty("result",out var detail)&&detail.TryGetProperty("message",out var m)&&m.ValueKind==JsonValueKind.String?m.GetString()??"":"";
                        if(request["op"]?.GetValue<string>()=="translationApply")throw new GameDataOperationException(message);
                    throw new IOException(message.Length is >0 and <=500?message:"游戏未接受此操作。");
                    }
                    TryDeleteResponse(response);return r.GetProperty("result").Clone();
                }
                await Task.Delay(20,ct.Token);
            }
        }
        catch(Exception ex)when(Connected&&request["op"]?.GetValue<string>().StartsWith("translation",StringComparison.Ordinal)==true&&Transient(ex))
        {throw new EmbeddedTransportBusyException(ex);}
        catch(OperationCanceledException ex)when(!cancellation.IsCancellationRequested&&!lifetime.IsCancellationRequested&&Connected&&request["op"]?.GetValue<string>().StartsWith("translation",StringComparison.Ordinal)==true)
        {throw new EmbeddedTransportBusyException(ex);}
        finally{if(entered)gate.Release();}
    }
    internal static JsonObject PrepareFontRequest(string exe,JsonObject request)
    {
        var result=(JsonObject)request.DeepClone();
        if(result["op"]?.GetValue<string>()!="fontPreferences")return result;
        string mode=result["mode"]?.GetValue<string>()??"";
        if(mode=="default")
        {
            result["path"]="";result["family"]="";result["sha256"]="";return result;
        }
        if(mode!="custom")throw new IOException("字体选择无效，当前字体保持不变。");
        // Validate the current owned file again at the transport boundary. A
        // failed startup validation must never become an implicit live reset.
        var start=new ProcessStartInfo();GameFontSettings.ApplyWolfLaunch(start,exe);
        if(start.Environment.ContainsKey("FUSION_WOLF_FONT_FAILED")||
            !start.Environment.TryGetValue(GameFontSettings.PathVariable,out var path)||string.IsNullOrEmpty(path)||
            !start.Environment.TryGetValue(GameFontSettings.FamilyVariable,out var family)||string.IsNullOrEmpty(family)||
            !start.Environment.TryGetValue("FUSION_WOLF_FONT_HASH",out var hash)||hash?.Length!=64)
            throw new IOException("自定义字体文件缺失或已改变，当前字体保持不变。请重新选择或恢复默认。");
        foreach(var item in new[]{("path",path),("family",family),("sha256",hash)})
        {
            string supplied=result[item.Item1]?.GetValue<string>()??"";
            if(supplied.Length>0&&!string.Equals(supplied,item.Item2,StringComparison.Ordinal))
                throw new IOException("字体选择已发生变化，本次未更换当前字体。请重试。");
            result[item.Item1]=item.Item2;
        }
        return result;
    }
    private static bool Transient(Exception e)=>(e is IOException or UnauthorizedAccessException or JsonException)&&
        (e is JsonException||(e.HResult&0xffff) is 5 or 32 or 33||e.InnerException is not null&&Transient(e.InnerException));
    private static void TryDeleteResponse(string response)
    {
        // Consumption succeeded. Cleanup is not part of the game operation;
        // an external reader holding the file must not stop translation.
        try{File.Delete(response);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        if(!Mailbox.KeepPeer)try{File.WriteAllText(Path.Combine(folder,"stop.json"),JsonSerializer.Serialize(new{secret}),new UTF8Encoding(false));}catch(IOException){}catch(UnauthorizedAccessException){}
        Mailbox.Dispose();lifetime.Cancel();peer?.Dispose();launcher?.Dispose();
    }
}
