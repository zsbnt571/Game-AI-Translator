using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ScreenshotTranslationUiTester;

internal sealed class KiriLiveConnection : IEmbeddedTranslationConnection
{
    private readonly GameInfo game;
    private readonly KiriLivePatch.Plan plan;
    private readonly Dictionary<string,string> translations=new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime=new();
    private readonly object gate=new();
    private readonly Queue<string> pending=new();
    private Process? process;
    private bool enabled,allowProvider=true,answered;
    private volatile bool disposed,ready;
    private string key="",current="";
    private long since;
    private int epoch;
    private static readonly UnicodeEncoding Wire=new(false,true,true);

    internal KiriLiveConnection(GameInfo game)
    {
        this.game=game;
        plan=KiriLivePatch.Take(game);
    }
    public bool Connected=>ready&&!disposed&&process is {HasExited:false};
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        lock(gate)
        {
            foreach(var row in entries.Take(100000))translations[row.Key]=row.Value;
        }
    }
    private string FileAt(string name)
    {
        string path=Path.Combine(plan.Folder,name+".txt");
        if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        return path;
    }
    private void Write(string name,string text)
    {
        string path=FileAt(name),part=path+"."+Guid.NewGuid().ToString("N");
        using(var stream=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(stream,Wire))writer.Write(text+"\r\n");
        try{File.Move(part,path,true);}finally{if(File.Exists(part))File.Delete(part);}
    }
    private string Read(string name)
    {
        using var file=new FileStream(FileAt(name),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(file.Length is <4 or >128)return "";
        Span<byte> b=stackalloc byte[128];
        int count=file.Read(b);
        if(count<4||count%2!=0||b[0]!=0xff||b[1]!=0xfe)return "";
        return Wire.GetString(b[2..count]).TrimEnd('\r','\n');
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(!KiriLivePatch.IsInstalled(game))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        for(var d=new DirectoryInfo(plan.Folder);d!=null;d=d.Parent)
            if(d.Exists&&d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        Directory.CreateDirectory(plan.Folder);
        Write("hello","");Write("request","");Write("answer","");
        enabled=translationAtStartup;
        Write("state",enabled?plan.Nonce:"");
        var info=new ProcessStartInfo(game.ExePath){WorkingDirectory=Path.GetDirectoryName(game.ExePath)!,UseShellExecute=false};
        GameLaunchEnvironment.ClearSession(info);
        GameTestCopyEnvironment.Apply(info);
        return info;
    }
    public void Launched(int pid)=>process=Process.GetProcessById(pid);
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellation);
        while(process is {HasExited:false})
        {
            ct.Token.ThrowIfCancellationRequested();
            try
            {
                if(Read("hello")==plan.Nonce)
                {
                    // A newly created Win32 process may not have a main
                    // module yet. Verify the path after KAG has loaded, before
                    // processing the first request.
                    process.Refresh();
                    if(!string.Equals(process.MainModule?.FileName,Path.GetFullPath(game.ExePath),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
                    ready=true;
                    _=WatchAsync(lifetime.Token);
                    return;
                }
            }
            catch(IOException){}
            await Task.Delay(40,ct.Token).ConfigureAwait(false);
        }
        throw new IOException(UiLanguage.Text("游戏已经退出。"));
    }
    // Never interpret a submitted value as a path, a line of dialogue or code.
    internal static int RequestId(string request,int count)
    {
        int p=request.IndexOf(':');
        if(p is <1 or >6||request.Length-p is <2 or >9)return -1;
        return int.TryParse(request.AsSpan(0,p),NumberStyles.None,CultureInfo.InvariantCulture,out var index)
            &&index>=0&&index<count&&int.TryParse(request.AsSpan(p+1),NumberStyles.None,CultureInfo.InvariantCulture,out _)?index:-1;
    }
    internal static bool SafeText(string? text)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=6000&&
        !text.Any(c=>c is '[' or ']' or '\u2028' or '\u2029'||char.IsControl(c))&&
        text.TrimStart()[0] is not (';' or '*' or '@' or '&' or '%');
    private void Respond()
    {
        if(answered||current.Length==0)return;
        bool known=translations.TryGetValue(current,out var text);
        if(enabled&&!known&&Environment.TickCount64-since<(allowProvider?3800:350))return;
        string answer=enabled&&SafeText(text)&&text!=current?text!:"";
        Write("answer",key+"\r\n"+(answer.Length!=0?KiriScenario.CaptionFace(answer):0)+"\r\n"+answer);
        answered=true;
    }
    private async Task WatchAsync(CancellationToken token)
    {
        try
        {
            DateTime last=DateTime.MinValue;
            int count=0;
            while(!token.IsCancellationRequested)
            {
                lock(gate)
                {
                    if(!Connected)return;
                    if(enabled)try
                    {
                        DateTime stamp=File.GetLastWriteTimeUtc(FileAt("request"));
                        if(stamp!=last||++count>=20)
                        {
                            string request=Read("request");
                            int id=RequestId(request,plan.Sources.Length);
                            if(id>=0&&key!=request)
                            {
                                key=request;current=plan.Sources[id];answered=false;since=Environment.TickCount64;
                                if(pending.Count<128)pending.Enqueue(current);
                            }
                            last=stamp;count=0;
                        }
                        Respond();
                    }
                    catch(Exception e)when(e is IOException or DecoderFallbackException){}
                }
                await Task.Delay(22,token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception e){ready=false;AppLog.Write("kag3",e.GetType().Name);}
    }
    public Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        lock(gate)
        {
            if(!Connected)throw new IOException(UiLanguage.Text("游戏已经退出。"));
            object result;
            switch(request["op"]?.GetValue<string>())
            {
                case "translationPrepare":
                    epoch++;
                    result=new{epoch,exactStartupPrime=true};
                    break;
                case "translationEnable":
                    allowProvider=request["liveFill"]?.GetValue<bool>()??true;
                    Write("state",plan.Nonce);
                    enabled=true;
                    result=new{epoch,enabled=true};
                    break;
                case "translationDisable":
                    enabled=false;epoch++;pending.Clear();
                    Write("state","");Respond();translations.Clear();
                    result=new{epoch,enabled=false,restorePending=0};
                    break;
                case "translationPoll":
                    var texts=pending.Distinct(StringComparer.Ordinal).ToArray();
                    pending.Clear();
                    if(enabled&&!answered&&current.Length!=0&&texts.Length==0)texts=[current];
                    result=new{epoch,texts};
                    break;
                case "translationApply":
                    if(request["epoch"]?.GetValue<int>()!=epoch){result=new{epoch,stale=true};break;}
                    if(request["replaceExact"]?.GetValue<bool>()==true)translations.Clear();
                    int stored=0;
                    foreach(var row in request["entries"]!.AsArray())
                    {
                        if(row?["source"]?.GetValue<string>() is not {} source||row["text"]?.GetValue<string>() is not {} text)continue;
                        translations[source]=text;
                        stored++;
                    }
                    Respond();
                    result=new{epoch,stored};
                    break;
                case "translationCatalog":
                    result=new{epoch,total=0,next=0,done=true,skipped=0,texts=Array.Empty<string>()};
                    break;
                default:throw new NotSupportedException();
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(result));
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;enabled=false;lifetime.Cancel();
            try{if(Read("state")==plan.Nonce){Write("state","");Respond();}}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or DecoderFallbackException){AppLog.Write("kag3",e.GetType().Name);}
            process?.Dispose();lifetime.Dispose();
        }
    }
}
