using System.Diagnostics;

namespace ScreenshotTranslationUiTester;

internal static class DesktopStages
{
    private static readonly Stopwatch Clock=new();
    private static readonly HashSet<string> Recorded=[];
    internal static void Start()=>Clock.Start();
    internal static void Mark(string stage)
    {
        if(!Recorded.Add(stage))return;
        AppLog.Write("desktop-stages",$"{stage}: {Clock.Elapsed.TotalMilliseconds:F1} ms from managed entry; thread={Environment.CurrentManagedThreadId}; not user-perceived time");
    }
    internal static IDisposable MeasureOnce(string stage)=>new Measurement(stage);
    private sealed class Measurement(string stage):IDisposable
    {
        private readonly Stopwatch watch=Stopwatch.StartNew();
        public void Dispose(){if(Recorded.Add(stage))AppLog.Write("desktop-stages",$"{stage}: {watch.Elapsed.TotalMilliseconds:F1} ms preparation; not visual acceptance");}
    }
}

public sealed partial class MainForm
{
    private void EnsureSettingsCategory(int index)
    {
        if (index == 3 && _draftOriginal is null) LoadEditedProfile();
    }
    private void AttachDesktopStages()
    {
        PaintEventHandler? first=null;
        first=(_,_)=>{Paint-=first;DesktopStages.Mark("main-root-paint-callback");};Paint+=first;
        Shown+=(_,_)=>{DesktopStages.Mark("main-shown-event");BeginInvoke((Action)(()=>{if(!IsDisposed)DesktopStages.Mark("first-ui-message-turn");}));};
    }
}

