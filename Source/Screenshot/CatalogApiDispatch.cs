namespace ScreenshotTranslationUiTester;

internal sealed class CatalogApiDispatch(bool free)
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long,Func<bool>> games=new();
    private static long nextGame;
    private static readonly object priorityGate=new();
    private static int visible;
    private static TaskCompletionSource? idle;
    internal static async Task<string> WithCurrentPriority(Func<Task<string>> request)
    {
        lock(priorityGate)
            if(++visible==1)idle=new(TaskCreationOptions.RunContinuationsAsynchronously);
        try{return await request().ConfigureAwait(false);}
        finally
        {
            lock(priorityGate)
                if(--visible==0){idle!.TrySetResult();idle=null;}
        }
    }
    internal bool Free=>free;
    private int width=3, quietPeriods;
    private long nextSend, recoverAt;
    internal bool Slowed=>!free && width<3;
    internal int Width=>free || games.Values.Any(live=>live()) ? 1 : width;
    internal void Slow(DateTime retryAt=default)
    {
        width=1;
        quietPeriods=Math.Min(5,quietPeriods+1);
        long header=(long)Math.Ceiling((retryAt-DateTime.UtcNow).TotalMilliseconds);
        nextSend=Math.Max(nextSend,Environment.TickCount64+Math.Max(1000L<<quietPeriods,header));
        recoverAt=nextSend+4000;
    }
    internal async Task Wait(CancellationToken token,bool selectedInGame=false)
    {
        token.ThrowIfCancellationRequested();
        long delay=nextSend-Environment.TickCount64;
        if(delay>0)await Task.Delay(TimeSpan.FromMilliseconds(delay),token);
        if(free)return;
        // An explicit in-game retry is interactive too. Give the current line
        // a head start, without letting a hung request or a continuous line
        // of new captions block the user's selection. Never shorten Retry-After.
        long yieldUntil=Environment.TickCount64+2000;
        while(true)
        {
            Task? foreground;
            lock(priorityGate)foreground=idle?.Task;
            if(foreground==null)return;
            if(!selectedInGame)await foreground.WaitAsync(token).ConfigureAwait(false);
            else
            {
                long remaining=yieldUntil-Environment.TickCount64;
                if(remaining<=0)break;
                try{await foreground.WaitAsync(TimeSpan.FromMilliseconds(remaining),token).ConfigureAwait(false);}
                catch(TimeoutException){break;}
            }
        }
        token.ThrowIfCancellationRequested();
    }
    internal void Success()
    {
        if(width>=3 || Environment.TickCount64<recoverAt)return;
        width++;
        quietPeriods=Math.Max(0,quietPeriods-1);
        recoverAt=Environment.TickCount64+4000;
    }
    internal static IDisposable ObserveGame(Func<bool> live)
    {
        long id=Interlocked.Increment(ref nextGame);
        games[id]=live;
        return new Registration(id);
    }
    private sealed class Registration(long id):IDisposable
    {
        public void Dispose()=>games.TryRemove(id,out _);
    }
}
