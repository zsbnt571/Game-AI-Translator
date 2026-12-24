namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed class LoopTiming : IDisposable
    {
        private readonly RpgTranslationSession session;
        private readonly System.Threading.Timer timer;
        private readonly object gate=new();
        private string stage="",waiting="",activity="";
        private long started,nextReport;

        internal LoopTiming(RpgTranslationSession session)
        {
            this.session=session;
            timer=new(_=>Tick(),null,1000,1000);
        }

        internal void Enter(string name,string reason,string status)
        {
            lock(gate)
            {
                long now=Environment.TickCount64;
                if(stage.Length>0&&now-started>=2000)Report(now,"finished");
                session.slowLoopActivity="";
                stage=name;waiting=reason;activity=status;started=now;nextReport=now+2000;
            }
        }

        private void Tick()
        {
            lock(gate)
            {
                long now=Environment.TickCount64;
                if(stage.Length==0||now<nextReport)return;
                session.slowLoopActivity=activity;
                Report(now,"pending");
                nextReport=now+10000;
            }
        }

        private void Report(long now,string state)=>AppLog.Write("translation-latency",
            $"session={session.latencySession} game={session.latencyGameId} loopStage={stage} wait={waiting} elapsedMs={now-started} state={state}");

        public void Dispose()
        {
            timer.Dispose();
            Enter("","","");
        }
    }
}
