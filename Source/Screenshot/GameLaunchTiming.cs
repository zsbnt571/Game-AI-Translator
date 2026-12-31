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

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
    private static int Owner(IntPtr window)=>
        GetWindowThreadProcessId(window,out uint pid)==0?0:unchecked((int)pid);
    private static bool Responds(IntPtr window)=>
        SendMessageTimeout(window,0,UIntPtr.Zero,IntPtr.Zero,2,60,out _)!=IntPtr.Zero;

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window,System.Text.StringBuilder name,int capacity);

    // A Steam relay may own a perfectly responsive Windows dialog. A
    // disabled main window might also be waiting for one. Let the user
    // resolve it normally and keep looking for the playable window.
    private static bool PlayerWindow(IntPtr window)
    {
        if(!IsWindowVisible(window)||!IsWindowEnabled(window))return false;
        var name=new System.Text.StringBuilder(64);
        return GetClassName(window,name,name.Capacity)>0&&name.ToString()!="#32770";
    }

    // The window can be replaced or disabled during the message round trip.
    // Never hand a stale HWND to a provider, even if the first probe replied.
    internal static bool Ready(IntPtr window,int pid,Func<IntPtr,int> owner,Func<IntPtr,bool> responds,
        Func<IntPtr,bool>? eligible=null)=>
        window!=IntPtr.Zero&&pid>0&&owner(window)==pid&&(eligible==null||eligible(window))&&
        responds(window)&&owner(window)==pid&&(eligible==null||eligible(window));
    internal static IntPtr ResponsiveWindow(Process process,bool requirePlayer=false)
    {
        process.Refresh();
        if(process.HasExited)return IntPtr.Zero;
        var window=process.MainWindowHandle;
        return Ready(window,process.Id,Owner,Responds,requirePlayer?PlayerWindow:null)&&!process.HasExited
            ?window:IntPtr.Zero;
    }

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
                if(ResponsiveWindow(process)!=IntPtr.Zero)
                    return (TimeSpan?)Stopwatch.GetElapsedTime(start);
                await Task.Delay(250,cancellation).ConfigureAwait(false);
            }
            return null;
        },cancellation);
        Window=seen;
    }
}
