using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// A fresh private profile also keeps the optional provider's cache and
// previous source selections out of other games and language sessions.
internal sealed class GalRuntimeProfile : IDisposable,IAsyncDisposable
{
    private readonly string parent=Path.GetFullPath(AppDataPaths.TempRoot);
    private readonly string name="gal-"+Guid.NewGuid().ToString("N");
    private string Root=>Path.Combine(parent,name);
    private bool owned;
    private long created;
    private int disposed;
    private Process? tool;

    internal string CreateWorkspace()
    {
        if(owned||disposed!=0||Directory.Exists(Root)||File.Exists(Root))throw new IOException("Session already exists");
        var root=Directory.CreateDirectory(Root);
        for(DirectoryInfo? d=root;d!=null;d=d.Parent)
            if(d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Session directory contains a link");
        created=root.CreationTimeUtc.Ticks;
        owned=true;
        return Root;
    }

    internal void Prepare()
    {
        using var verified=GalRuntime.Verify();
        CreateWorkspace();
        using(var archive=new ZipArchive(verified,ZipArchiveMode.Read))archive.ExtractToDirectory(Root);
        string dir=Path.Combine(Root,"LunaTranslator_x64");
        string user=Path.Combine(dir,"userconfig");
        Directory.CreateDirectory(user);
        var settings=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"LunaTranslator","defaultconfig","config.json")))!.AsObject();
        Configure(settings,FileVersionInfo.GetVersionInfo(Path.Combine(dir,"LunaTranslator.exe")));
        File.WriteAllText(Path.Combine(user,"config.json"),settings.ToJsonString());
        using(var asset=typeof(GalRuntimeProfile).Assembly.GetManifestResourceStream("Fusion.GalTranslator.py")??throw new InvalidDataException())
        using(var output=new FileStream(Path.Combine(user,"selfbuild.py"),FileMode.CreateNew))
            asset.CopyTo(output);
    }

    internal static void Configure(JsonObject settings,FileVersionInfo provider)
    {
        // The portable provider opens its documentation in the default browser
        // if this first-run setting is absent, independently of startupautohide.
        // Seed only our disposable profile, using its native four-part format.
        settings["load_doc_or_log"]=new JsonArray(provider.FileMajorPart,provider.FileMinorPart,
            provider.FileBuildPart,provider.FilePrivatePart);
        foreach(string key in new[]{"fanyi","reader","cishu","metadata","sourcestatus2"})
            if(settings[key] is JsonObject group)
                foreach(var (id,item) in group)
                    if(item is JsonObject row)
                        row["use"]=key=="fanyi"&&id=="selfbuild"||key=="sourcestatus2"&&id=="texthook";
        settings["fanyi"]!["selfbuild"]!["use_trans_cache"]=false;
        settings["autoupdate"]=false;
        settings["autorun"]=true;
        settings["autoopenselecttext"]=false;
        settings["startupautohide"]=true;
        settings["languageuse2"]="zh";
        settings["srclang3"]="ja";
        settings["tgtlang4"]="zh";
        settings["toppest_translator"]="selfbuild";
        settings["embedded"]=new JsonObject{["timeout_translate"]=7,["displaymode"]=0,["changefont"]=true,["changefont_font"]="Microsoft YaHei"};
    }

    private NamedPipeServerStream? channel;
    internal NamedPipeServerStream Channel=>channel??throw new InvalidOperationException();

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);

    internal static async Task AuthenticateAsync(NamedPipeServerStream server,int service,Func<bool> running,CancellationToken token)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var connect=server.WaitForConnectionAsync(limit.Token);
        while(!connect.IsCompleted)
        {
            if(!running())
            {
                limit.Cancel();
                try{await connect.ConfigureAwait(false);}catch(OperationCanceledException){}
                throw new IOException("Translator closed before handshake");
            }
            await Task.WhenAny(connect,Task.Delay(150,limit.Token)).ConfigureAwait(false);
        }
        await connect.ConfigureAwait(false);
        limit.Token.ThrowIfCancellationRequested();
        if(!GetNamedPipeClientProcessId(server.SafePipeHandle,out var client)||client!=service||!running())
            throw new IOException("Translator identity changed");
    }

    internal async Task ConnectAsync(CancellationToken token,Process? player=null)
    {
        token.ThrowIfCancellationRequested();
        if(channel!=null||player is {HasExited:true})throw new IOException("Invalid session");
        string key=Guid.NewGuid().ToString("N");
        channel=new NamedPipeServerStream("FusionGal-"+key,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance,65536,65536);
        int service=Start(key);
        await AuthenticateAsync(channel,service,()=>Running&&player is not {HasExited:true},token).ConfigureAwait(false);
        AppLog.Write("gal-session",player==null?"stage=providerReady":"stage=providerJoined");
    }

    private int Start(string session)
    {
        if(!owned||disposed!=0||tool!=null)throw new InvalidOperationException();
        string dir=Path.Combine(Root,"LunaTranslator_x64");
        var start=new ProcessStartInfo(Path.Combine(dir,"LunaTranslator.exe"))
        {UseShellExecute=false,WorkingDirectory=dir,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        GameLaunchEnvironment.ClearSession(start);
        start.Environment["FUSION_GAL_SESSION"]=session;
        tool=Process.Start(start)??throw new IOException("LunaTranslator startup failed");
        return tool.Id;
    }
    internal Task<Process> StartJapaneseGameAsync(ProcessStartInfo start,CancellationToken token)
    {
        if(!owned||disposed!=0||channel?.IsConnected!=true||!Running)throw new IOException("日文环境尚未就绪。");
        return KiriJapaneseLaunch.StartAsync(Root,start,token);
    }
    internal bool Running=>tool is {HasExited:false};
    public void Dispose()=>CloseAsync(false).GetAwaiter().GetResult();
    public ValueTask DisposeAsync()=>CloseAsync(true);

    private async ValueTask CloseAsync(bool allowRetry)
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        try
        {
            // Release an idle provider even if the player failed to launch.
            // Its first read is still waiting for a verified game window.
            channel?.Dispose();
            if(tool!=null)
            {
                using(tool)
                {
                    if(!tool.WaitForExit(5000))
                    {
                        if(!string.Equals(tool.MainModule?.FileName,tool.StartInfo.FileName,StringComparison.OrdinalIgnoreCase))return;
                        tool.Kill(false);
                        if(!tool.WaitForExit(3000))return;
                    }
                }
            }
            // The provider's WebView may finish flushing its profile just
            // after the provider exits. Never stop a browser to release it.
            if(!owned)return;
            for(int attempt=0;;attempt++)
            {
                try
                {
                    var root=new DirectoryInfo(Root);
                    if(root.FullName!=Path.Combine(parent,name)||!root.Exists||root.CreationTimeUtc.Ticks!=created)return;
                    for(DirectoryInfo? d=root;d!=null;d=d.Parent)
                        if(d.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
                    if(!Plain(root))return;
                    Directory.Delete(root.FullName,true);
                    return;
                }
                catch(Exception e)when(allowRetry&&attempt<5&&e is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(40<<attempt).ConfigureAwait(false);
                }
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {AppLog.Write("gal-session-cleanup",e.GetType().Name);}
    }
    private static bool Plain(DirectoryInfo root)
    {
        foreach(var f in root.EnumerateFileSystemInfos())
            if(f.Attributes.HasFlag(FileAttributes.ReparsePoint)||f is DirectoryInfo dir&&!Plain(dir))return false;
        return true;
    }
}
