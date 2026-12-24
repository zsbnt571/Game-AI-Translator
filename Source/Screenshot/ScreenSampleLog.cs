using System.Diagnostics;
namespace ScreenshotTranslationUiTester;

// Only bounded, internal stage names and counters go to this log. The shared
// app log rotates at 2 MiB. No pixels, recognized text or transport details.
internal sealed class ScreenSampleLog
{
    private readonly string session=Guid.NewGuid().ToString("N")[..10];
    private long next,lastOffered,lastPaint;
    private int count=-1;
    internal long Start()=>Interlocked.Increment(ref next);
    internal static long Age(DateTime captured)=>Math.Max(0,(long)(DateTime.UtcNow-captured).TotalMilliseconds);
    internal static long Ms(long start)=>(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    internal void Write(long sample,string stage,string metrics)=>
        AppLog.Write("ScreenTranslationConnection-session",$"session={session} sample={sample} stage={stage} {metrics}");
    internal void Offer(ScreenTranslationFrame frame,int lines)
    {
        if(Interlocked.Exchange(ref lastOffered,frame.Sample)!=frame.Sample)
            Write(frame.Sample,"poll",$"offered={lines} ageMs={Age(frame.CapturedUtc)}");
    }
    internal void Painted(ScreenTranslationFrame frame,int drawn)
    {
        if(lastPaint==frame.Sample&&drawn==count)return;
        lastPaint=frame.Sample;count=drawn;
        Write(frame.Sample,"overlay",$"drawn={drawn} ageMs={Age(frame.CapturedUtc)}");
    }
}
