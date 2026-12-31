using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ScreenshotTranslationUiTester;
internal sealed class WebTranslationConnection : IResumableTranslationMailbox
{
    private ConstructLocalSession? local;
    // The ChoiceScript launcher can acknowledge the transport and navigate
    // to a second document. Both documents need the same session seed.
    private bool retainForNavigation;
    public TranslationMailbox Mailbox { get; }
    public void Remember(GameInfo game)
    {
        if(local==null&&Connected&&peer!=null)Mailbox.Arm(game,peer,folder,secret,id);
    }

    private readonly string exe,folder,secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly CancellationTokenSource lifetime=new();private readonly SemaphoreSlim gate=new(1,1);
    private Process? peer;private bool ready,disposed;private int id;
    internal WebTranslationConnection(string exe):this(exe,null){}
    internal WebTranslationConnection(string exe,TranslationMailbox? resume){
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            secret=resume.ResumeRecord.Secret;
            id=resume.FirstId;
        }
        this.exe=Path.GetFullPath(exe);folder=resume?.ResumeRecord.Directory??Path.Combine(WebGameAdapter.Storage(exe),"sessions",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);}
    public bool Connected=>ready&&!disposed&&(local==null||local.Connected)&&peer is not null&&!peer.HasExited;
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        var overflow=new List<string>();
        var accepted=new Dictionary<string,string>(StringComparer.Ordinal);long size=1024;
        foreach(var e in entries){if(e.Key.Length is <1 or >6000||e.Value.Length is <1 or >12000)continue;long bytes=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(e))+64;if(size+bytes>30*1024*1024||accepted.Count>=100000){overflow.Add(e.Key);continue;}accepted.Add(e.Key,e.Value);size+=bytes;}
        PortableDataStorage.WriteJson(Path.Combine(folder,"startup.json"),new{secret,entries=accepted});
        EmbeddedStartupTail.For(this).Set(accepted.Count,overflow);
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(!WebGameAdapter.IsInstalled(exe))throw new IOException("网页翻译组件或资源包已变化，请重新应用翻译。");
        var info=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
        GameLaunchEnvironment.ClearSession(info);
        GameFontSettings.ApplyLaunch(info,exe,translationAtStartup,independent:true);
        var detected=WebGameAdapter.Detect(exe);
        retainForNavigation=detected?.Engine=="ChoiceScript";
        if(detected is {Host:"WebView2",Candidate:true} bundle)
        {
            GameTestCopyEnvironment.Apply(info);
            if(File.Exists(WebGameAdapter.InGame(exe,GameTestCopyEnvironment.Marker)))
            {
                info.Environment["WEBVIEW2_USER_DATA_FOLDER"]=WebGameAdapter.InGame(exe,".fusion-test-data/web-profile");
                info.Environment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"]="--mute-audio";
            }
            local=new ConstructLocalSession(exe,bundle,translationAtStartup);
            return info;
        }
        info.Environment["FUSION_WEB_SESSION"]=folder;info.Environment["FUSION_WEB_SECRET"]=secret;info.Environment["FUSION_WEB_START"]=translationAtStartup?"1":"0";GameTestCopyEnvironment.Apply(info);
        if(File.Exists(WebGameAdapter.InGame(exe,GameTestCopyEnvironment.Marker))){string profile=WebGameAdapter.InGame(exe,".fusion-test-data/web-profile");Directory.CreateDirectory(profile);info.ArgumentList.Add("--user-data-dir="+profile);info.ArgumentList.Add("--mute-audio");info.Environment["FUSION_WEB_TEST_DATA"]=profile;}
        else{info.Environment.Remove("FUSION_WEB_TEST_DATA");info.Environment.Remove("FUSION_WEB_TEST_HIDDEN");}return info;
    }
    internal bool SteamLaunch {get;set;}
    private WebSteamSession? steamSession;
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var info=StartInfo(translationAtStartup);
        if(!translationAtStartup||!SteamLaunch)return Process.Start(info)??throw new IOException("未能启动游戏。");
        if(WebGameAdapter.Detect(exe) is not {Candidate:true,Host:"NW.js"}||local!=null)
            throw new EmbeddedCompatibilityException(SteamTranslationLaunch.Unavailable);
        var app=SteamTranslationLaunch.RequireId(exe);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellation);
        steamSession=new(app,exe,info,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        try{return await UnitySteamLaunch175.LaunchAsync(exe,app,linked.Token).ConfigureAwait(false);}
        catch{steamSession.Dispose();throw;}
    }
    public void Launched(int pid){peer=Process.GetProcessById(pid);local?.Launched(pid);}
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        try{await AcceptCoreAsync(cancellation).ConfigureAwait(false);}
        finally{steamSession?.Dispose();}
    }
    private async Task AcceptCoreAsync(CancellationToken cancellation)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellation);ct.CancelAfter(60000);
        if(local!=null)
        {
            string path=Path.Combine(folder,"startup.json");
            await local.AcceptAsync(path,secret,ct.Token);
            try{File.Delete(path);}catch(IOException){}
            ready=true;return;
        }
        while(true){ct.Token.ThrowIfCancellationRequested();if(peer?.HasExited!=false)throw new IOException("游戏已经退出。");if(await GodotFileTransport.ReadJsonAsync(Path.Combine(folder,"hello.json"),ct.Token) is {} h){if(h.GetProperty("secret").GetString()!=secret||h.GetProperty("protocol").GetInt32()!=131)throw new IOException("网页翻译连接校验失败。");if(!string.Equals(peer.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))throw new IOException("游戏进程不匹配。");if(!retainForNavigation)DeleteStartup();ready=true;return;}await Task.Delay(50,ct.Token);}
    }
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        if(local==null&&request["op"]?.GetValue<string>()=="translationDisable"&&Connected)
            await TranslationFrameCommands.PublishRestoreIntentAsync(folder,secret,cancellation);

        using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellation);if(!TranslationFrameCommands.WaitForFrame(request))ct.CancelAfter(15000);await gate.WaitAsync(ct.Token);
        try{if(!Connected)throw new IOException("网页翻译连接已断开。");int current=Mailbox.Advance(ref id);
            if(local!=null)return await local.RequestAsync(request,current,ct.Token);
            request["id"]=current;request["secret"]=secret;string raw=request.ToJsonString();if(Encoding.UTF8.GetByteCount(raw)>262144)throw new IOException("翻译请求超过限制。");await GodotFileTransport.PublishAsync(Path.Combine(folder,"request.json"),raw,ct.Token);string response=Path.Combine(folder,"response-"+current+".json");
            while(true){ct.Token.ThrowIfCancellationRequested();if(!Connected)throw new IOException("游戏已经退出。");if(await GodotFileTransport.ReadJsonAsync(response,ct.Token) is {} r){if(r.GetProperty("id").GetInt32()!=current||r.GetProperty("secret").GetString()!=secret)throw new IOException("游戏连接响应校验失败。");try{File.Delete(response);}catch(IOException){}if(!r.GetProperty("ok").GetBoolean()){string message=r.TryGetProperty("error",out var error)&&error.ValueKind==JsonValueKind.String?error.GetString()??"":"";if(request["op"]?.GetValue<string>()=="translationApply")throw new GameDataOperationException(message);
                    throw new IOException(message.Length is >0 and <=256?message:"游戏未接受请求。");}return r.GetProperty("result").Clone();}await Task.Delay(20,ct.Token);}
        }finally{gate.Release();}
    }
    private void DeleteStartup()
    {
        try{File.Delete(Path.Combine(folder,"startup.json"));}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public void Dispose(){if(disposed)return;disposed=true;steamSession?.Dispose();local?.Dispose();if(retainForNavigation)DeleteStartup();if(!Mailbox.KeepPeer)try{File.WriteAllText(Path.Combine(folder,"stop"),secret);DeleteStartup();}catch(IOException){}catch(UnauthorizedAccessException){}Mailbox.Dispose();lifetime.Cancel();peer?.Dispose();}
}
