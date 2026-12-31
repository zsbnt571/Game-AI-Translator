using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ScreenshotTranslationUiTester;

internal sealed class ArtemisLiveConnection : IEmbeddedTranslationConnection,IScriptTranslationActivity
{
    private readonly GameInfo game;
    private readonly ArtemisScenario.LivePlan plan;
    private readonly object gate=new();
    private readonly Dictionary<string,string> entries=new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime=new();
    private readonly TaskCompletionSource joined=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<string> pending=new();
    private readonly HashSet<string> reported=new();
    private readonly ScriptTranslationActivity signal=new();
    private readonly Dictionary<string,string> labels=new(StringComparer.Ordinal);
    private readonly HashSet<string> menuHits=new(StringComparer.Ordinal);
    private static bool Dialog(string? field)=>field is "@dialog/title" or "@dialog/message";
    private void RefreshLabels(JsonObject request)
    {
        if(request["menuLabels"] is not JsonObject rows)return;
        labels.Clear();menuHits.Clear();
        foreach(var (source,node) in rows.Take(256))
            if(source.Length is >0 and <=128 && node is JsonValue v && v.TryGetValue<string>(out var text)
                && text.Length<=128 && Literal(text))labels[source]=text;
    }
    internal Task Activity { get { lock(gate)return signal.Activity; } }
    Task IScriptTranslationActivity.Activity=>Activity;
    private readonly HashSet<string> upcoming=new(StringComparer.Ordinal);
    private readonly List<string> opening=new(2);
    private readonly HashSet<string> announced=new(StringComparer.OrdinalIgnoreCase);
    private void ClearHints(){opening.Clear();announced.Clear();upcoming.Clear();}
    internal const int ResponseBudgetMs=160;
    private static readonly UTF8Encoding Utf8=new(false,true);
    private Process? process;
    private NamedPipeServerStream? first;
    private volatile bool closed;
    private bool enabled,live=true;
    private int epoch;
    private string current="";
    private TaskCompletionSource<string>? waiting;
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);

    internal ArtemisLiveConnection(GameInfo game)
    {
        this.game=game;
        plan=ArtemisScenario.TakeLive(game);
    }
    bool IScriptTranslationActivity.PeerExited=>IScriptTranslationActivity.Exited(process);
    public bool Connected=>!closed&&joined.Task.IsCompletedSuccessfully&&process is {HasExited:false};
    public void PrimeStartup(IReadOnlyDictionary<string,string> source)
    {
        lock(gate)foreach(var pair in source.Take(100000))if(plan.Texts.Contains(pair.Key))entries[pair.Key]=pair.Value;
    }
    private NamedPipeServerStream Listen()=>new(plan.Channel,PipeDirection.InOut,2,PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,32768,32768);
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(!ArtemisScenario.Installed(game)||first!=null)throw new InvalidDataException();
        enabled=translationAtStartup;
        first=Listen();
        var info=new ProcessStartInfo(game.ExePath){WorkingDirectory=Path.GetDirectoryName(game.ExePath)!,UseShellExecute=false};
        GameLaunchEnvironment.ClearSession(info);
        GameTestCopyEnvironment.Apply(info);
        return info;
    }
    internal bool SteamLaunch {get;set;}
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        // Initialises the local session. Steam receives only the verified App ID.
        var start=StartInfo(translationAtStartup);
        if(!SteamLaunch)return Process.Start(start)??throw new IOException("未能准备游戏启动。");
        if(!translationAtStartup||!SteamTranslationLaunch.Available(game,refresh:true))
            throw new IOException(SteamTranslationLaunch.Unavailable);
        return await UnitySteamLaunch175.LaunchAsync(game.ExePath,SteamTranslationLaunch.RequireId(game.ExePath),cancellation)
            .ConfigureAwait(false);
    }
    public void Launched(int pid)
    {
        process=Process.GetProcessById(pid);
        var listener=Interlocked.Exchange(ref first,null)??throw new InvalidOperationException();
        _=Serve(listener,lifetime.Token);
    }
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        while(!cancellation.IsCancellationRequested&&!joined.Task.IsCompleted && !closed && process is {HasExited:false})
            await Task.WhenAny(joined.Task,Task.Delay(60,cancellation)).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if(!Connected)throw new IOException(UiLanguage.Text("游戏已经退出。"));
    }
    private async Task Serve(NamedPipeServerStream listener,CancellationToken stop)
    {
        try
        {
            // UTF-8 byte limits for the optional ID, separator, text and newline.
            var buffer=new byte[512+1+24000+2];
            while(!stop.IsCancellationRequested&&process is {HasExited:false})
            {
                await listener.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var client=listener;
                listener=Listen(); // allow consecutive tags without a gap
                if(!GetNamedPipeClientProcessId(client.SafePipeHandle,out uint pid)||pid!=process.Id)continue;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(5500);
                try
                {
                    int n=0;
                    while(n<buffer.Length)
                    {
                        int received=await client.ReadAsync(buffer.AsMemory(n),timeout.Token).ConfigureAwait(false);
                        if(received==0)break;
                        n+=received;
                        if(buffer[n-1]=='\n')break;
                    }
                    if(n==0||buffer[n-1]!='\n')continue;
                    var wire=Utf8 as Encoding;
                    string line;
                    try
                    {
                        line=Utf8.GetString(buffer,0,n-1);
                        // A CP932 byte sequence may itself be well-formed UTF-8.
                        if(plan.LegacyText&&!plan.Texts.Contains(line[(line.IndexOf('\t')+1)..].Trim()))
                        {
                            var jp=ArtemisScenario.Japanese();
                            try
                            {
                                string alt=jp.GetString(buffer,0,n-1);
                                if(plan.Texts.Contains(alt[(alt.IndexOf('\t')+1)..].Trim())){wire=jp;line=alt;}
                            }
                            catch(DecoderFallbackException){}
                        }
                    }
                    catch(DecoderFallbackException)when(plan.LegacyText)
                    {
                        wire=ArtemisScenario.Japanese();
                        line=wire.GetString(buffer,0,n-1);
                    }
                    line=line.TrimEnd('\r');
                    if(line.Length==0)joined.TrySetResult();
                    int separator=line.IndexOf('\t');
                    string? script=null;
                    if(separator>=0)
                    {
                        if(separator is 0 or >512||Utf8.GetByteCount(line.AsSpan(0,separator))>512)continue;
                        script=line[..separator];
                        if(script.Any(char.IsControl))continue;
                        line=line[(separator+1)..];
                    }
                    if(line.Any(char.IsControl)||Utf8.GetByteCount(line)>24000)continue;
                    line=line.Trim();
                    int requestEpoch;
                    lock(gate)requestEpoch=epoch;
                    string result=await ResolveAt(script,line,timeout.Token).ConfigureAwait(false);
                    bool native=false;
                    if(wire.CodePage==932&&plan.NativeOnly(script,line))
                    {
                        result=ArtemisLegacyFont.Native(result)??"";
                        native=result.Length>0&&result!=line;
                    }
                    else if(wire.CodePage==932)
                    {
                        string? coded=ArtemisLegacyFont.Encode(result);
                        if(coded!=null&&coded!=result&&plan.NeedsNative(script,line))
                        {
                            if(reported.Add("ruby"))AppLog.Write("artemis","Preserved native glyphs for ruby or ambiguous position");
                            result="";
                        }
                        else result=coded??"";
                    }
                    byte[] reply=wire.GetBytes((native?"\t":"")+result+"\n");
                    await client.WriteAsync(reply,timeout.Token).ConfigureAwait(false);
                    lock(gate)
                        if(enabled&&(epoch==requestEpoch||requestEpoch==0&&epoch==1)&&!Dialog(script)&&plan.MayRender(script,line))
                            signal.Returned(line,result.Length!=0&&result!=line);
                }
                catch(Exception e)when(e is IOException or DecoderFallbackException or OperationCanceledException){}
            }
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception e){AppLog.Write("artemis",e.GetType().Name);}
        finally{listener.Dispose();closed=true;}
    }
    internal static bool Literal(string? text)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=6000&&
        !text.Any(char.IsControl)&&!text.TrimStart().StartsWith('&')&&!text.Contains("://",StringComparison.Ordinal);
    private Task<string> Resolve(string line,CancellationToken token)=>ResolveAt(null,line,token);
    private async Task<string> ResolveAt(string? script,string line,CancellationToken token)
    {
        TaskCompletionSource<string> ticket;
        lock(gate)
        {
            if(!enabled)return "";
            if(Dialog(script))
            {
                if(line.Length is 0 or >128)return "";
                var key=TranslationGlossary.FoldWidth(line).ToLowerInvariant();
                if(!labels.TryGetValue(key,out var label))return "";
                if(menuHits.Count<96&&menuHits.Add(line))signal.Wake();
                return label;
            }
            if(script!=null&&line.Length==0)
            {
                if(!live||plan.Opening(script) is not {} firstLine||!announced.Add(script))return "";
                opening.Clear();
                void Suggest(string source)
                {
                    if(!entries.ContainsKey(source)&&plan.Texts.Contains(source))opening.Add(source);
                }
                Suggest(firstLine);
                if(plan.NextAt(script,firstLine) is {} second&&second!=firstLine)Suggest(second);
                if(opening.Count>0)signal.Wake();
                return "";
            }
            if(!plan.MayRender(script,line))return "";
            // Actual output wins over an unconsumed hint, e.g. after loading a save.
            opening.Clear();
            upcoming.Remove(line);
            string cursor=line;
            for(int i=0;live&&i<2&&upcoming.Count<8;i++)
            {
                if(plan.NextAt(script,cursor) is not {} next||next==line||next==cursor||!plan.Texts.Contains(next))break;
                if(!entries.ContainsKey(next)&&upcoming.Add(next))signal.Wake();
                cursor=next;
            }
            if(entries.TryGetValue(line,out string? known))return Literal(known)?known:"";
            current=line;
            waiting=ticket=new(TaskCreationOptions.RunContinuationsAsynchronously);
            if(pending.Count<128&&!pending.Contains(line))pending.Enqueue(line);
            signal.Wake();
        }
        try{return await BoundedReply(ticket.Task,token).ConfigureAwait(false);}
        finally{lock(gate){waiting=null;current="";}}
    }
    // The asynchronous cache still receives late provider replies.
    internal static async Task<string> BoundedReply(Task<string> reply,CancellationToken token)
    {
        try{return await reply.WaitAsync(TimeSpan.FromMilliseconds(ResponseBudgetMs),token).ConfigureAwait(false);}
        catch(TimeoutException){return "";}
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
                    // A startup-enabled bridge can receive a print before
                    // the session's first prepare. It belongs to this session.
                    // Later prepares must still invalidate the old epoch.
                    if(epoch!=0||!enabled)
                    {
                        signal.Reset();ClearHints();pending.Clear();waiting?.TrySetResult("");
                    }
                    epoch++;
                    result=new{epoch,exactStartupPrime=true};
                    break;
                case "translationEnable":
                    RefreshLabels(request);
                    live=request["liveFill"]?.GetValue<bool>()??true;
                    if(!live)ClearHints();
                    enabled=true;
                    result=new{epoch,enabled=true};
                    break;
                case "translationDisable":
                    signal.Reset();
                    enabled=false;epoch++;labels.Clear();menuHits.Clear();ClearHints();pending.Clear();waiting?.TrySetResult("");entries.Clear();
                    result=new{epoch,enabled=false,restorePending=0};
                    break;
                case "translationPoll":
                    RefreshLabels(request);
                    var texts=pending.Distinct(StringComparer.Ordinal).ToArray();
                    pending.Clear();
                    var scriptReplies=signal.Take();
                    string currentMessage=enabled&&waiting!=null?current:"";
                    if(currentMessage.Length>0&&!texts.Contains(currentMessage))texts=[currentMessage,..texts];
                    upcoming.RemoveWhere(x=>entries.ContainsKey(x)||texts.Contains(x));
                    string[] ahead=enabled&&live
                        ?upcoming.Concat(opening).Where(x=>!entries.ContainsKey(x)&&!texts.Contains(x)).Distinct(StringComparer.Ordinal).Take(2).ToArray()
                        :[];
                    opening.Clear();
                    upcoming.ExceptWith(ahead);
                    result=new{epoch,texts,ahead,currentMessage,scriptReplies,menuHits=menuHits.ToArray()};
                    menuHits.Clear();
                    break;
                case "translationApply":
                    if(request["epoch"]?.GetValue<int>()!=epoch){result=new{epoch,stale=true};break;}
                    if(request["replaceExact"]?.GetValue<bool>()==true)entries.Clear();
                    int stored=0;
                    foreach(var row in request["entries"]!.AsArray())
                    {
                        if(row?["source"]?.GetValue<string>() is not {} source||row["text"]?.GetValue<string>() is not {} text||
                            !plan.Texts.Contains(source)||!Literal(text))continue;
                        entries[source]=text;stored++;
                        if(source==current&&enabled)waiting?.TrySetResult(text);
                    }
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
        closed=true;
        lifetime.Cancel();
        lock(gate){signal.Reset();waiting?.TrySetResult("");pending.Clear();ClearHints();entries.Clear();labels.Clear();menuHits.Clear();}
        Interlocked.Exchange(ref first,null)?.Dispose();
        process?.Dispose();
    }
}

