using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed class VisionaireTranslationConnection184 : IResumableTranslationMailbox
{
    internal static EmbeddedTranslationOptions SessionOptions(GameInfo game) =>
        new(EmbeddedTextSyntax.Resource,false,ConfiguredDesktopCatalog:(settings,token)=>Task.Run(()=>VisionaireCatalog183.Read(game,token,settings.SourceLanguage,settings.CatalogLanguageHint),token),StartupCache:true){SupportsDormantHost=false};

    public TranslationMailbox Mailbox { get; }
    public void Remember(GameInfo game)
    {
        if(Connected&&peer!=null)Mailbox.Arm(game,peer,folder,secret,serial);
    }

    private readonly string exe,folder,secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly SemaphoreSlim gate=new(1,1);private readonly CancellationTokenSource lifetime=new();
    private VisionaireLegacySession? legacy;
    private Process? peer;private int serial;private bool ready,disposed,launchPrepared;
    internal VisionaireTranslationConnection184(string executable):this(executable,null){}
    internal VisionaireTranslationConnection184(string executable,TranslationMailbox? resume){
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            secret=resume.ResumeRecord.Secret;
            serial=resume.FirstId;
        }
        exe=Path.GetFullPath(executable);folder=resume?.ResumeRecord.Directory??NativeGameSessionFiles.Create(exe,"visionaire",compact:true);}
    public bool Connected=>ready&&!disposed&&peer is not null&&!peer.HasExited;
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        var overflow=new List<string>();
        var accepted=new Dictionary<string,string>(StringComparer.Ordinal);long bytes=1024;
        foreach(var p in entries)
        {
            if(p.Key.Length is <1 or >6000||p.Value.Length is <1 or >12000||p.Key.Contains('\0')||p.Value.Contains('\0')||!RpgTranslationText.ValidCachedPair(p.Key,p.Value,EmbeddedTextSyntax.Resource))continue;
            long cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p))+64;if(bytes+cost>30L*1024*1024||accepted.Count>=100000){overflow.Add(p.Key);continue;}
            accepted[p.Key]=p.Value;bytes+=cost;
        }
        TranslationStorage.WriteJson(Path.Combine(folder,"startup.json"),new{secret,entries=accepted,fontRanges=VisionaireFontCoverage.Read(exe)});
        EmbeddedStartupTail.For(this).Set(accepted.Count,overflow);
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(!VisionaireGameAdapter184.IsInstalled(exe))throw new IOException("Visionaire 翻译组件或游戏资源已改变，请重新应用翻译。");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
        GameLaunchEnvironment.ClearSession(start);GameTestCopyEnvironment.Apply(start);NativeGameSessionFiles.ApplySteamIdentity(start);
        // The player's narrow getenv and its UTF-8 file API do not agree on non-ASCII paths.
        start.Environment["FUSION_VISIONAIRE_SESSION_UTF8"]=Convert.ToHexString(Encoding.UTF8.GetBytes(folder));start.Environment["FUSION_VISIONAIRE_SECRET"]=secret;
        start.Environment["FUSION_VISIONAIRE_TRANSLATION"]=translationAtStartup?"1":"0";
        legacy=VisionaireGameAdapter184.PrepareLaunch(exe,folder,start);launchPrepared=legacy==null;return start;
    }
    public void Launched(int pid){peer=Process.GetProcessById(pid);}
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);ct.CancelAfter(60000);
        while(true)
        {
            ct.Token.ThrowIfCancellationRequested();if(peer?.HasExited!=false)throw new IOException("游戏已退出。");
            if(await GodotFileTransport.ReadJsonAsync(Path.Combine(folder,"hello.json"),ct.Token) is {} h)
            {
                if(h.GetProperty("secret").GetString()!=secret||h.GetProperty("protocol").GetInt32()!=184||h.GetProperty("engine").GetString()!="visionaire")throw new IOException("Visionaire 翻译连接验证失败。");
                if(!h.GetProperty("liveDraw").GetBoolean())throw new IOException("此 Visionaire 运行库缺少所需文字接口，未启用游戏内替换。");
                peer.Refresh();if(!string.Equals(peer.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))throw new IOException("游戏进程路径不匹配。");
                legacy?.ReleaseFiles();
                if(launchPrepared)VisionaireGameAdapter184.ClearLaunch(exe);launchPrepared=false;ready=true;return;
            }
            await Task.Delay(50,ct.Token);
        }
    }
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        if(request["op"]?.GetValue<string>()=="translationDisable"&&Connected)
            await TranslationFrameCommands.PublishRestoreIntentAsync(folder,secret,cancellation);

        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);await gate.WaitAsync(ct.Token);
        // Queue-owned calls retain their published request while the player is
        // paused. Cancellation still releases the gate before Disable/restore.
        if(!TranslationFrameCommands.WaitForFrame(request)&&request["deferIfPaused"]?.GetValue<bool>()!=true)ct.CancelAfter(15000);
        try
        {
            if(!Connected)throw new IOException("游戏连接已关闭。");int id=Mailbox.Advance(ref serial);var q=(JsonObject)request.DeepClone();q["id"]=id;q["secret"]=secret;
            string text=q.ToJsonString();if(Encoding.UTF8.GetByteCount(text)>262144)throw new IOException("翻译请求超过限制。");
            await GodotFileTransport.PublishAsync(Path.Combine(folder,"request.json"),text,ct.Token);
            string response=Path.Combine(folder,"response-"+id+".json");
            while(true)
            {
                ct.Token.ThrowIfCancellationRequested();if(!Connected)throw new IOException("游戏连接已关闭。");
                if(await GodotFileTransport.ReadJsonAsync(response,ct.Token) is {} r)
                {
                    if(r.GetProperty("id").GetInt32()!=id||r.GetProperty("secret").GetString()!=secret)throw TranslationRequestReceipt.Transport("visionaire",request,r,false);if(!r.GetProperty("ok").GetBoolean())
                    {
                        try{File.Delete(response);}catch(IOException){}catch(UnauthorizedAccessException){}
                        throw TranslationRequestReceipt.Transport("visionaire",request,r);
                    }
                    File.Delete(response);return r.GetProperty("result").Clone();
                }
                await Task.Delay(25,ct.Token);
            }
        }
        finally{gate.Release();}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        if(!Mailbox.KeepPeer)try{TranslationStorage.WriteJson(Path.Combine(folder,"stop.json"),new{secret});}catch(IOException){}catch(UnauthorizedAccessException){}
        if(launchPrepared)try{VisionaireGameAdapter184.ClearLaunch(exe);}catch(IOException){}catch(UnauthorizedAccessException){}
        legacy?.Dispose();
        Mailbox.Dispose();lifetime.Cancel();peer?.Dispose();
    }
}
