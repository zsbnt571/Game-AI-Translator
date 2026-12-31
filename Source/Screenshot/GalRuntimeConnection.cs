using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal enum GalTextAccess { Waiting, ReadOnly, Writable, TitlePreview, AwaitingPage, MenuOnly }

internal sealed class GalRuntimeConnection(GameInfo game) : IEmbeddedTranslationConnection,IScriptTranslationActivity,IGalCaptionHistory
{
    // This is a preference of the verified, isolated provider. It compares
    // these three fields when its own built-in source appears again. Never
    // expose a live process location or log a selector. Reuse outside
    // the app process requires a separate protected, player-scoped record.
    internal sealed record Channel(string Id,uint Context,uint Subcontext)
    {
        internal static Channel? Parse(JsonElement selection)
        {
            if(selection.ValueKind!=JsonValueKind.Array||selection.GetArrayLength()!=3||
               selection[0].ValueKind!=JsonValueKind.String||selection[0].GetString() is not {Length:>0 and <=256} name||
               !name.All(c=>c>='!'&&c<='~')||
               selection[1].ValueKind!=JsonValueKind.Number||!selection[1].TryGetUInt32(out var channel)||
               selection[2].ValueKind!=JsonValueKind.Number||!selection[2].TryGetUInt32(out var subchannel))return null;
            return new(name,channel,subchannel);
        }
        internal object[] Setting()=>[Id,Context,Subcontext];
    }
    // Each verified player gets its own short-lived preference. Switching
    // to another title cannot evict or transfer the previous title's source.
    internal sealed class ChannelMemory
    {
        private sealed record Entry(long Size,long Stamp,Channel Source);
        private readonly Dictionary<string,Entry> choices=new(StringComparer.OrdinalIgnoreCase);
        internal Channel? Select(string path,long size,long stamp,Channel? offered=null,bool forget=false)
        {
            lock(choices)
            {
                if(forget){choices.Remove(path);return null;}
                if(offered!=null)
                {
                    if(!choices.ContainsKey(path)&&choices.Count>=64)choices.Remove(choices.Keys.First());
                    choices[path]=new(size,stamp,offered);
                    return offered;
                }
                if(!choices.TryGetValue(path,out var choice))return null;
                if(choice.Size==size&&choice.Stamp==stamp)return choice.Source;
                choices.Remove(path);
                return null;
            }
        }
    }
    private static readonly ChannelMemory Recent=new();
    private GalSourcePreference? preference;
    private Channel? ReopenPreference(Channel? offered=null,bool forget=false)
    {
        if(game.AdapterId!=GalRuntime.Artemis)return null;
        try
        {
            var file=new FileInfo(game.ExePath);
            var player=preference?.PlayerKey??file.FullName;
            if(!file.Exists)return Recent.Select(player,0,0,forget:true);
            return Recent.Select(player,file.Length,file.LastWriteTimeUtc.Ticks,offered,forget);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return null;}
    }
    private readonly GalPageExchange pages=new();
    private int traceCount;
    private void ReportSteps(JsonElement packet)
    {
        if(!packet.TryGetProperty("steps",out var steps)||steps.ValueKind!=JsonValueKind.Array||steps.GetArrayLength()>48)return;
        foreach(var step in steps.EnumerateArray())
        {
            if(step.ValueKind!=JsonValueKind.Array||step.GetArrayLength()!=3||step[0].ValueKind!=JsonValueKind.String||
               step[1].ValueKind!=JsonValueKind.Number||!step[1].TryGetInt64(out long at))continue;
            if(step[2].ValueKind!=JsonValueKind.Number||!step[2].TryGetInt64(out var page)||page<0)continue;
            var kind=step[0].GetString();
            if(kind is not ("select" or "added" or "removed" or "selectionFailed" or "selected" or "confirmed" or "contextual" or
               "unconfirmed" or "readOnlyText" or "displayText" or "reopen" or "callback" or
               "backgroundEmbed" or "normalEmbed" or "sourceLost" or
               "disabled" or "invalid" or "pending" or "notready" or "window" or "send" or "remembered" or "reply" or "original"))continue;
            if(traceCount++<768)AppLog.Write("gal-session",$"peer={peer?.Id} at={at} page={page} stage={kind}");
        }
    }
    private readonly CancellationTokenSource lifetime=new();
    private readonly TaskCompletionSource joined=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? peer;
    private GalRuntimeProfile? prepared;
    private int launching;
    private volatile bool closed;
    private bool requested;
    internal GameInfo RunningGame=>game;
    internal bool SteamLaunch {get;set;}
    internal bool? JapaneseLocale {get;set;}
    internal bool UsingJapaneseLocale {get;private set;}
    private volatile bool detectedMojibake;
    internal bool LocaleSuggested=>detectedMojibake&&JapaneseLocale==null&&!UsingJapaneseLocale;
    private volatile bool peerExited;
    private volatile GalTextAccess access;
    private KiriMenuBar? menuBar;
    private ArtemisExitDialog? exitDialog;
    internal GalTextAccess TextAccess
    {
        get
        {
            if(closed)return GalTextAccess.Waiting;
            var observed=access;
            return observed!=GalTextAccess.Writable&&menuBar?.Showing==true?GalTextAccess.MenuOnly:observed;
        }
    }
    // A registered writer may have observed text without ever being asked
    // for a replacement. Never infer page delivery from the provider clock.
    internal static GalTextAccess Classify(bool writable,bool observed,bool awaitingPage=false,bool preview=false)
    {
        if(writable)return awaitingPage?GalTextAccess.AwaitingPage:GalTextAccess.Writable;
        if(observed)return GalTextAccess.ReadOnly;
        return awaitingPage&&preview?GalTextAccess.TitlePreview:GalTextAccess.Waiting;
    }
    internal Task Completion {get;private set;}=Task.CompletedTask;
    public Task Activity=>pages.Activity;
    bool IGalCaptionHistory.SummaryBeforeDialogue(string summary,string dialogue)
        =>pages.SummaryBeforeDialogue(summary,dialogue);
    void IScriptTranslationActivity.RetryScheduled(int epoch,string source,DateTime eligibleUtc)
        =>pages.RetryScheduled(epoch,source,eligibleUtc);
    ScriptReplyTurn? IScriptTranslationActivity.PendingTurn(int epoch,string source)=>pages.PendingTurn(epoch,source);
    void IScriptTranslationActivity.SkipUnsent(int epoch,long page,string source)
        =>pages.SkipUnsent(epoch,page,source);
    public bool PeerExited=>peerExited||IScriptTranslationActivity.Exited(peer);
    public bool Connected=>!closed&&joined.Task.IsCompletedSuccessfully&&!PeerExited;
    public void PrimeStartup(IReadOnlyDictionary<string,string> source) { }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        GalRuntime.Check(game);
        requested=translationAtStartup;
        var info=new ProcessStartInfo(game.ExePath){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(game.ExePath)!};
        GameLaunchEnvironment.ClearSession(info);
        GameTestCopyEnvironment.Apply(info,kiriEngine:game.AdapterId==GalRuntime.Kiri?game.Engine:null);
        return info;
    }
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(closed||peer!=null||Interlocked.Exchange(ref launching,1)!=0)throw new InvalidOperationException();
        var start=StartInfo(translationAtStartup);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        var token=linked.Token;
        try
        {
            if(translationAtStartup)
            {
                // Only the private provider and its UI are started here.
                // Even for Steam, the first reply with player identity waits
                // for Launched and a responsive window owned by that player.
                var profile=new GalRuntimeProfile();
                try
                {
                    await Task.Run(profile.Prepare,token).ConfigureAwait(false);
                    await profile.ConnectAsync(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if(Interlocked.CompareExchange(ref prepared,profile,null)!=null)throw new InvalidOperationException();
                }
                catch{await profile.DisposeAsync().ConfigureAwait(false);throw;}
            }
            token.ThrowIfCancellationRequested();
            if(!SteamLaunch)
            {
                if(translationAtStartup&&game.AdapterId==GalRuntime.Kiri&&
                    KiriJapaneseLaunch.Offer(game,refresh:true)&&(JapaneseLocale??KiriJapaneseLaunch.Suggested(game,refresh:true)))
                {
                    var provider=prepared??throw new IOException("日文环境尚未就绪。");
                    var launched=await provider.StartJapaneseGameAsync(start,token).ConfigureAwait(false);
                    UsingJapaneseLocale=true;
                    return launched;
                }
                return Process.Start(start)??throw new IOException("未能准备游戏启动。");
            }
            if(!translationAtStartup||!SteamTranslationLaunch.Available(game,refresh:true))throw new IOException(SteamTranslationLaunch.Unavailable);
            return await UnitySteamLaunch175.LaunchAsync(game.ExePath,SteamTranslationLaunch.RequireId(game.ExePath),
                token,requirePlayerWindow:true).ConfigureAwait(false);
        }
        catch
        {
            if(Interlocked.Exchange(ref prepared,null) is {} idle)await idle.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder path,ref uint length);
    public void Launched(int pid)
    {
        if(peer!=null||closed)throw new InvalidOperationException();
        var process=Process.GetProcessById(pid);
        try
        {
            // The module list can still be empty immediately after Process.Start.
            var path=new StringBuilder(32768);
            uint length=(uint)path.Capacity;
            if(process.HasExited||!QueryFullProcessImageName(process.Handle,0,path,ref length)||
               !Path.GetFullPath(path.ToString()).Equals(Path.GetFullPath(game.ExePath),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Game identity changed");
            peer=process;
            if(!requested){joined.TrySetResult();return;}
            if(game.AdapterId==GalRuntime.Kiri)menuBar=new KiriMenuBar(process);
            Completion=Task.Run(()=>RunAsync(process,lifetime.Token));
        }
        catch{process.Dispose();throw;}
    }
    public Task AcceptAsync(CancellationToken cancellation=default)=>joined.Task.WaitAsync(TimeSpan.FromSeconds(35),cancellation);
    public Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(!Connected||!requested)throw new IOException("游戏已经退出。");
        var result=pages.Request(request);
        menuBar?.Request(request);
        exitDialog?.Request(request);
        return Task.FromResult(result);
    }

    private async Task RunAsync(Process gameProcess,CancellationToken token)
    {
        try
        {
            var ready=Interlocked.Exchange(ref prepared,null);
            await using var profile=ready??new GalRuntimeProfile();
            if(ready==null)
            {
                token.ThrowIfCancellationRequested();
                profile.Prepare();
                await profile.ConnectAsync(token,gameProcess).ConfigureAwait(false);
            }
            if(game.AdapterId==GalRuntime.Artemis)
                preference=GalSourcePreference.Open(AppDataPaths.CacheRoot,game.ExePath,GalRuntime.Digest);
            var pipe=profile.Channel;
            using var start=CancellationTokenSource.CreateLinkedTokenSource(token);
            start.CancelAfter(TimeSpan.FromSeconds(30));
            using var input=new StreamReader(pipe,new UTF8Encoding(false,true),false,4096,true);
            using var output=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true,NewLine="\n"};
            long last=0;
            bool acceptedPage=false,offerPreview=false,registered=false;
            long generation=0;
            while(!token.IsCancellationRequested&&!gameProcess.HasExited)
            {
                var raw=await input.ReadLineAsync(last==0?start.Token:token).ConfigureAwait(false);
                if(raw==null||raw.Length>65536)break;
                using var doc=JsonDocument.Parse(raw);
                var packet=doc.RootElement;
                long n=packet.GetProperty("n").GetInt64();
                if(n!=++last)throw new InvalidDataException();
                ReportSteps(packet);
                // An identical channel can disappear and come back between
                // state polls. Only the current writer can confirm its page.
                if(packet.TryGetProperty("generation",out var g))
                {
                    if(g.ValueKind!=JsonValueKind.Number||!g.TryGetInt64(out long now)||now<generation)
                        throw new InvalidDataException();
                    if(now!=generation)
                    {
                        generation=now;
                        preference?.SourceChanged();
                        acceptedPage=registered=false;
                        access=GalTextAccess.Waiting;
                    }
                }
                preference?.NextPacket(packet,n,pages.Enabled&&packet.TryGetProperty("generation",out _));
                bool translated=false;
                object reply;
                switch(packet.GetProperty("kind").GetString())
                {
                    case "open" when n==1:
                        // A process can create its window before entering its
                        // message loop, then replace it during provider startup.
                        // Check at the last possible moment. This never needs a
                        // title-specific sleep or a guess about the first line.
                        IntPtr target=IntPtr.Zero;
                        bool pending=false;
                        int windowChecks=0;
                        // A local Artemis game can draw its title as soon
                        // as its first window starts dispatching messages.
                        // Retry quickly during initialization. Keep the same
                        // owner and responsiveness checks on every attempt.
                        bool earlyWindow=!SteamLaunch&&game.AdapterId==GalRuntime.Artemis;
                        var probe=Stopwatch.StartNew();
                        while(target==IntPtr.Zero)
                        {
                            start.Token.ThrowIfCancellationRequested();
                            if(!profile.Running||gameProcess.HasExited)throw new IOException("Client exited before window readiness");
                            windowChecks++;
                            target=GameLaunchTiming.ResponsiveWindow(gameProcess,requirePlayer:SteamLaunch);
                            if(target!=IntPtr.Zero)break;
                            if(!pending)AppLog.Write("gal-session",$"peer={gameProcess.Id} stage=awaitWindow");
                            pending=true;
                            int interval=earlyWindow&&probe.ElapsedMilliseconds<1000?15:100;
                            await Task.Delay(interval,start.Token).ConfigureAwait(false);
                        }
                        long hwnd=target.ToInt64();
                        if(game.AdapterId==GalRuntime.Artemis)
                            exitDialog=new ArtemisExitDialog(gameProcess,target);
                        if(game.AdapterId==GalRuntime.Kiri&&!SteamLaunch&&!UsingJapaneseLocale&&JapaneseLocale==null)
                        {
                            detectedMojibake=KiriJapaneseLaunch.Observe(game,target,gameProcess.Id);
                            if(detectedMojibake)AppLog.Write("gal-session",$"peer={gameProcess.Id} stage=japaneseSuggested");
                        }
                        AppLog.Write("gal-session",$"peer={gameProcess.Id} stage=windowReady probes={windowChecks} waitedMs={probe.ElapsedMilliseconds}");
                        // Family and bitness were validated on launch. Only accept
                        // entries also declared writable by the current provider.
                        string[] sources=game.AdapterId==GalRuntime.Artemis?["EmbedArtemis"]:
                            ["EmbedKrkrZ","EmbedKiriKiri","EmbedKrkr2","Krkr2wcs","TextRender"];
                        var previous=(ReopenPreference()??preference?.Previous)?.Setting();
                        offerPreview=game.AdapterId==GalRuntime.Artemis&&previous==null;
                        access=Classify(false,false,true,offerPreview);
                        AppLog.Write("gal-session",$"peer={gameProcess.Id} stage=open remembered={previous!=null}");
                        joined.TrySetResult();
                        reply=new{n,pid=gameProcess.Id,window=hwnd,game=game.ExePath,sources,previous};
                        break;
                    case "state" when n>1:
                        bool available=packet.GetProperty("supported").GetBoolean();
                        if(registered!=available)
                            AppLog.Write("gal-session",available?"display source available":"display source lost");
                        if(registered&&!available)acceptedPage=false;
                        registered=available;
                        if(packet.TryGetProperty("forget",out var forget)&&forget.ValueKind==JsonValueKind.True)
                        {
                            ReopenPreference(forget:true);
                            preference?.Select(null);
                            AppLog.Write("gal-session","selection not unique");
                        }
                        else if(available&&pages.Enabled&&packet.TryGetProperty("preference",out var selection)&&selection.ValueKind!=JsonValueKind.Null)
                        {
                            var channel=Channel.Parse(selection);
                            bool saved=channel!=null&&ReopenPreference(channel)!=null;
                            preference?.Select(saved?channel:null);
                            AppLog.Write("gal-session",saved?"selection accepted":"selection not reusable");
                        }
                        bool read=packet.TryGetProperty("observed",out var observed)&&observed.ValueKind==JsonValueKind.True;
                        // Publish a single snapshot so the title and detail cannot
                        // disagree when a source appears or is removed.
                        access=Classify(available,read,!acceptedPage,offerPreview);
                        joined.TrySetResult();
                        reply=new{n,enabled=pages.Enabled};
                        break;
                    case "page" when n>1:
                        string text=packet.GetProperty("text").GetString()??"";
                        // On reopen the first page can precede source registration.
                        if(!acceptedPage&&pages.Enabled&&!string.IsNullOrWhiteSpace(text))
                        {
                            acceptedPage=true;
                            if(registered)access=GalTextAccess.Writable;
                        }
                        string result=await pages.TranslateAsync(n,text,TimeSpan.FromSeconds(6),token).ConfigureAwait(false);
                        reply=new{n,result};
                        translated=pages.Enabled&&!string.IsNullOrWhiteSpace(result)&&result!=text;
                        break;
                    default:throw new InvalidDataException();
                }
                await output.WriteLineAsync(JsonSerializer.Serialize(reply).AsMemory(),token).ConfigureAwait(false);
                // Delivery to the client is distinct from acceptance there,
                // and neither is evidence of a visible game page.
                if(translated)preference?.Sent(n);
            }
        }
        catch(Exception ex)
        {
            AppLog.Write("gal-session",ex.GetType().Name);
            joined.TrySetException(new IOException("翻译组件尚未启动。",ex));
        }
        finally
        {
            closed=true;pages.Stop();joined.TrySetCanceled();menuBar?.Dispose();exitDialog?.Dispose();
            peerExited=IScriptTranslationActivity.Exited(gameProcess);
            if(peerExited||lifetime.IsCancellationRequested)gameProcess.Dispose();
        }
    }
    public void Dispose()
    {
        closed=true;
        lifetime.Cancel();joined.TrySetCanceled();pages.Stop();menuBar?.Dispose();exitDialog?.Dispose();
        Interlocked.Exchange(ref prepared,null)?.Dispose();
        if(!requested||Completion.IsCompleted)peer?.Dispose();
    }
}
