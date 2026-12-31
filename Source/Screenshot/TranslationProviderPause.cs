namespace ScreenshotTranslationUiTester;

// The transport belongs to a single live game. The first request after the delay
// is an ordinary pending translation, so recovery sends no extra paid probe.
internal sealed class TranslationProviderPause
{
    private readonly object gate=new();
    private DateTime due;
    private bool authentication,stopped,probing;
    private int attempt;
    internal int IntervalSeconds { get;set; }=10;
    internal bool Reconnecting {get{lock(gate)return attempt>0&&!stopped&&!authentication;}}
    internal bool Stopped {get{lock(gate)return stopped;}}
    internal static bool Transient(string code)=>code is "provider-timeout" or "provider-unavailable" or "provider-rate-limited";
    internal void Observe(string code,DateTime now,DateTime retryAt=default)
    {
        lock(gate)
        {
            if(code=="provider-authentication"){authentication=true;probing=false;return;}
            if(!Transient(code)||stopped||authentication)return;
            // A previous concurrent batch cannot settle a newer probe.
            if(attempt==0)Backoff(now);
            if(retryAt>due)due=retryAt;
        }
    }
    private void Backoff(DateTime now)
    {
        attempt=Math.Min(30,attempt+1);
        int seconds=Math.Min(120,Math.Clamp(IntervalSeconds,1,120)*(1<<Math.Min(7,attempt-1)));
        due=now.AddSeconds(seconds);probing=false;
    }
    internal bool Blocked(DateTime now){lock(gate)return authentication||stopped||attempt>0&&(now<due||probing);}
    internal DateTime EligibleAt {get{lock(gate)return due;}}
    internal bool BeginProbe(){lock(gate){if(attempt==0||stopped||authentication||probing)return false;probing=true;return true;}}
    internal void EndProbe(bool reachedProvider,DateTime now)
    {
        lock(gate){
            if(!probing)return;
            if(reachedProvider){if(!stopped){attempt=0;due=default;}probing=false;}
            else Backoff(now);
        }
    }
    internal void ReleaseUnusedProbe(){lock(gate)probing=false;}
    internal void Stop(){lock(gate){stopped=true;probing=false;}}
    internal void Retry(){lock(gate){authentication=false;stopped=false;probing=false;attempt=0;due=default;}}
    internal string Status(DateTime now)
    {
        lock(gate){
            if(stopped)return "已停止自动重连";
            if(authentication)return "API 认证失败，检查方案后点击重试。";
            return attempt>0?$"正在重连（第 {attempt} 次）"+(now<due?$"，{Math.Ceiling((due-now).TotalSeconds)} 秒后重试":""):"";
        }
    }
}
