using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed class DefoldTranslationConnection : IResumableTranslationMailbox
{
    public TranslationMailbox Mailbox { get; }
    public void Remember(GameInfo game)
    {
        if(Connected&&peer!=null)Mailbox.Arm(game,peer,folder,secret,id);
    }

    private readonly string exe,folder,secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly SemaphoreSlim gate=new(1,1);private readonly CancellationTokenSource lifetime=new();
    private Process? peer;private int id;private bool ready,disposed;
    private readonly DefoldFontSession fonts;
    internal DefoldTranslationConnection(string exe):this(exe,null){}
    internal DefoldTranslationConnection(string exe,TranslationMailbox? resume){
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            secret=resume.ResumeRecord.Secret;
            id=resume.FirstId;
        }
        this.exe=Path.GetFullPath(exe);folder=resume?.ResumeRecord.Directory??NativeGameSessionFiles.Create(exe,"defold",compact:true);fonts=new(this.exe,folder);}
    public bool Connected=>ready&&!disposed&&peer is not null&&!peer.HasExited;
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        var overflow=new List<string>();
        var accepted=new Dictionary<string,string>(StringComparer.Ordinal);long bytes=1024;
        foreach(var p in entries){if(p.Key.Length is <1 or >6000||p.Value.Length is <1 or >12000||p.Key.Contains('\0')||p.Value.Contains('\0')||!RpgTranslationText.ValidCachedPair(p.Key,p.Value,EmbeddedTextSyntax.Generic))continue;long cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p))+64;if(bytes+cost>30L*1024*1024||accepted.Count>=100000){overflow.Add(p.Key);continue;}accepted[p.Key]=p.Value;bytes+=cost;}
        File.WriteAllText(Path.Combine(folder,"startup.json"),JsonSerializer.Serialize(new{secret,entries=accepted}),new UTF8Encoding(false));
        EmbeddedStartupTail.For(this).Set(accepted.Count,overflow);
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(!DefoldGameAdapter.IsInstalled(exe))throw new IOException("翻译资源不完整或游戏已更新，请重新应用翻译。");
        var info=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};GameLaunchEnvironment.ClearSession(info);GameTestCopyEnvironment.Apply(info);NativeGameSessionFiles.ApplySteamIdentity(info);
        info.ArgumentList.Add(fonts.PrepareLaunch());
        info.Environment["FUSION_DEFOLD_FONT_RESTART"]=fonts.RestartRequired?"1":"0";
        info.Environment["FUSION_DEFOLD_FONT_APPLIED"]=fonts.StartupApplied?"1":"0";
        info.Environment["FUSION_DEFOLD_FONT_FAILED"]=fonts.StartupFailed?"1":"0";
        info.Environment["FUSION_DEFOLD_FONT_HASH"]=fonts.StartupHash;
        info.Environment["FUSION_DEFOLD_SESSION"]=folder.Replace('\\','/');info.Environment["FUSION_DEFOLD_SECRET"]=secret;info.Environment["FUSION_DEFOLD_TRANSLATION"]=translationAtStartup?"1":"0";return info;
    }
    internal bool SteamLaunch {get;set;}
    private UnityLaunchBroker175? broker;
    internal static readonly string[] SteamFields=["FUSION_DEFOLD_SESSION","FUSION_DEFOLD_SECRET","FUSION_DEFOLD_TRANSLATION",
        "FUSION_DEFOLD_FONT_RESTART","FUSION_DEFOLD_FONT_APPLIED","FUSION_DEFOLD_FONT_FAILED","FUSION_DEFOLD_FONT_HASH"];
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var start=StartInfo(translationAtStartup);
        if(!translationAtStartup||!SteamLaunch)
            return Process.Start(start)??throw new IOException("未能启动游戏。");
        string id=NativeGameSessionFiles.SteamAppIdFor(exe)??throw new IOException("无法通过 Steam 启动游戏。请确认 Steam 已安装并登录，然后重试。");
        broker=new(exe,start,"fusion-steam-"+id,SteamFields,[]);
        try
        {
            return await UnitySteamLaunch175.LaunchAsync(exe,id,cancellation,
                _=>SteamTranslationLaunch.LaunchProject(id,start.ArgumentList.Single())).ConfigureAwait(false);
        }
        catch{broker.Dispose();broker=null;throw;}
    }
    public void Launched(int pid){peer=Process.GetProcessById(pid);}
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);ct.CancelAfter(60000);
        while(true){ct.Token.ThrowIfCancellationRequested();if(peer?.HasExited!=false)throw new IOException("游戏已退出。");
            if(await GodotFileTransport.ReadJsonAsync(Path.Combine(folder,"hello.json"),ct.Token) is {} h){if(h.GetProperty("secret").GetString()!=secret||h.GetProperty("protocol").GetInt32()!=133||h.GetProperty("engine").GetString()!="defold")throw new IOException("Defold 翻译连接验证失败。");peer.Refresh();if(!string.Equals(peer.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))throw new IOException("游戏进程路径不匹配。");ready=true;return;}await Task.Delay(50,ct.Token);}
    }
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        if(request["op"]?.GetValue<string>()=="translationDisable"&&Connected)
            await TranslationFrameCommands.PublishRestoreIntentAsync(folder,secret,cancellation);

        if(request["op"]?.GetValue<string>()=="fontPreferences")
        {
            using var preparation=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
            request=await fonts.PrepareAsync((JsonObject)request.DeepClone(),preparation.Token);
        }
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);await gate.WaitAsync(ct.Token);if(!TranslationFrameCommands.WaitForFrame(request))ct.CancelAfter(15000);
        try{if(!Connected)throw new IOException("游戏连接已关闭。");int current=Mailbox.Advance(ref id);var q=(JsonObject)request.DeepClone();q["id"]=current;q["secret"]=secret;string text=q.ToJsonString();if(Encoding.UTF8.GetByteCount(text)>262144)throw new IOException("翻译请求超过限制。");
            await GodotFileTransport.PublishAsync(Path.Combine(folder,"request.json"),text,ct.Token);string response=Path.Combine(folder,"response-"+current+".json");
            while(true){ct.Token.ThrowIfCancellationRequested();if(!Connected)throw new IOException("游戏连接已关闭。");if(await GodotFileTransport.ReadJsonAsync(response,ct.Token) is {} r){if(r.GetProperty("id").GetInt32()!=current||r.GetProperty("secret").GetString()!=secret)throw TranslationRequestReceipt.Transport("defold",request,r,false);if(!r.GetProperty("ok").GetBoolean())
                    {
                        try{File.Delete(response);}catch(IOException){}catch(UnauthorizedAccessException){}
                        throw TranslationRequestReceipt.Transport("defold",request,r);
                    }File.Delete(response);var result=r.GetProperty("result");if(result.TryGetProperty("fontError",out var fontError))throw new GameDataOperationException(fontError.GetString()??"Game font restoration could not be confirmed. Normal translation remains available.");return result.Clone();}await Task.Delay(20,ct.Token);}
        }finally{gate.Release();}
    }
    public void Dispose(){if(disposed)return;disposed=true;broker?.Dispose();if(!Mailbox.KeepPeer)try{File.WriteAllText(Path.Combine(folder,"stop.json"),JsonSerializer.Serialize(new{secret}),new UTF8Encoding(false));}catch(IOException){}catch(UnauthorizedAccessException){}Mailbox.Dispose();lifetime.Cancel();peer?.Dispose();}
}
