using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

internal sealed class GameLaunchTiming(long start, GameLaunchMode mode,bool bare=false)
{
    internal bool Bare=>bare;
    internal bool Translated=>mode==GameLaunchMode.Translation;
    internal TimeSpan Preparation { get; } = Stopwatch.GetElapsedTime(start);
    internal TimeSpan? Window { get; private set; }
    internal TimeSpan? Connection { get; private set; }
    internal TimeSpan? Translation { get; private set; }
    internal void BridgeConnected()=>Connection??=Stopwatch.GetElapsedTime(start);
    internal void TranslationReady()
    {
        if(mode==GameLaunchMode.Translation)Translation??=Stopwatch.GetElapsedTime(start);
    }
    internal string Describe(GameLaunchTiming? comparison=null)
    {
        var parts=new List<string>{UiLanguage.Format($"启动准备 {Preparation.TotalSeconds:0.00} 秒")};
        if(Window is {} w)parts.Add(UiLanguage.Format($"进程启动后 {Math.Max(0,(w-Preparation).TotalSeconds):0.00} 秒首次响应"));
        if(Connection is {} c)parts.Add(UiLanguage.Format($"第 {c.TotalSeconds:0.00} 秒组件连接"));
        if(Translation is {} t)parts.Add(UiLanguage.Format($"第 {t.TotalSeconds:0.00} 秒译文队列启动"));
        string title=bare?"本次原游戏启动":Translated?"本次翻译启动":"本次启动";
        if(Window is {} current&&comparison?.Window is {} previous)
        {
            double difference=(current-previous).TotalSeconds;
            string prior=comparison.Bare?"上次原游戏":"上次翻译启动";
            parts.Add(UiLanguage.Format($"{prior} {previous.TotalSeconds:0.00} 秒首次响应，本次 {difference:+0.00;-0.00;0.00} 秒"));
        }
        return UiLanguage.Text(title)+" · "+string.Join(" · ",parts);
    }

    [DllImport("user32.dll",SetLastError=true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window,uint message,UIntPtr wParam,IntPtr lParam,
        uint flags,uint timeout,out UIntPtr value);

    internal async Task ObserveWindow(int pid,CancellationToken cancellation)
    {
        if(pid<=0||pid==Environment.ProcessId)return;
        var seen=await Task.Run(async () =>
        {
            using var process=Process.GetProcessById(pid);
            var watch=Stopwatch.StartNew();
            while(!process.HasExited && watch.Elapsed<TimeSpan.FromSeconds(90))
            {
                cancellation.ThrowIfCancellationRequested();
                process.Refresh();
                var handle=process.MainWindowHandle;
                if(handle!=IntPtr.Zero&&SendMessageTimeout(handle,0,UIntPtr.Zero,IntPtr.Zero,2,60,out _)!=IntPtr.Zero)
                    return (TimeSpan?)Stopwatch.GetElapsedTime(start);
                await Task.Delay(250,cancellation).ConfigureAwait(false);
            }
            return null;
        },cancellation);
        Window=seen;
    }
}
