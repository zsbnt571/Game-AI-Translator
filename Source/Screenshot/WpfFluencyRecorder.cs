using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using W = System.Windows;
using M = System.Windows.Media;


namespace ScreenshotTranslationUiTester;

internal interface IFluencyCardView { int VisibleCards(W.FrameworkElement owner); }

internal sealed class WpfFluencyRecorder : IDisposable
{
    private static WpfFluencyRecorder? current;
    internal static bool Enabled => current != null;
    internal static string Folder => AppDataPaths.LogsRoot;
    private readonly WpfWorkspaceWindow window;
    private readonly FluencyLog log;
    private readonly FluencySamples samples;
    private readonly long start = Stopwatch.GetTimestamp();
    private readonly DispatcherTimer heartbeat;
    private readonly FluencyUiHooks hooks;
    private readonly List<IFluencyCardView> cards = [];
    private bool cardsDirty = true, previouslyGpuCapable, fallbackSeen, suspended;
    private double hz;
    private nint monitor;
    private long nextDisplayRead, actionTime, navTime;
    private FluencyAction lastAction, navAction;
    private FluencyLocation? navigationTarget;
    private TimeSpan previousRender = TimeSpan.MinValue;

    internal static void Start(WpfWorkspaceWindow window)
    {
        if (current == null) current = new(window);
    }
    internal static void Stop() { current?.Dispose(); current = null; }
    internal static void Mark(FluencyAction action)
    {
        if (current is {} s)
        {
            long now = Stopwatch.GetTimestamp();
            if (action is FluencyAction.CardHover or FluencyAction.CardTilt && s.lastAction is FluencyAction.Wheel or FluencyAction.Scrollbar
                && now - s.actionTime < Stopwatch.Frequency / 5) return;
            s.lastAction = action; s.actionTime = now;
        }
    }
    internal static void Navigate(FluencyLocation target, FluencyAction action)
    {
        if (current is not {} s) return;
        if (s.navigationTarget == target) return;
        long now = Stopwatch.GetTimestamp();
        s.navTime = s.hooks.LastClick > 0 && now - s.hooks.LastClick < Stopwatch.Frequency / 2 ? s.hooks.LastClick : now;
        s.navigationTarget = target; s.navAction = action; Mark(action);
    }
    internal static void CardsChanged() { if (current != null) current.cardsDirty = true; }

    private WpfFluencyRecorder(WpfWorkspaceWindow window)
    {
        this.window = window;
        log = new(Folder);
        samples = new(log.Add, start, 0);
        log.Add(new { type = "session", version = 1, utc = DateTime.UtcNow, simulated = false,
            clock = "WPF CompositionTarget.Rendering / Stopwatch; before composition, not scan-out",
            navigation = "input or navigation start to first target layout/render callback",
            graphics = "WPF tier and forced software are observable; per-draw fallback and GPU completion are not",
            contextLayout = "groups of four: first interval index, page id, settings section, action id",
            pages = Enum.GetNames<FluencyPage>(), actions = Enum.GetNames<FluencyAction>() });
        EnvironmentSnapshot();
        M.CompositionTarget.Rendering += Rendering;
        M.RenderCapability.TierChanged += TierChanged;
        window.Closed += Closed;
        window.StateChanged += StateChanged; window.IsVisibleChanged += VisibilityChanged;
        hooks = new(window, () => window.DiagnosticsPage, Activity, Mark, samples);
        heartbeat = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, Heartbeat, window.Dispatcher);
        heartbeat.Start();
        samples.Reset(Stopwatch.GetTimestamp());
    }
    private static void Closed(object? sender, EventArgs e) => Stop();
    private void VisibilityChanged(object sender, W.DependencyPropertyChangedEventArgs e) => StateChanged(sender, EventArgs.Empty);
    private void StateChanged(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        bool hidden = !window.IsVisible || window.WindowState == W.WindowState.Minimized;
        if (hidden == suspended) return;
        samples.Reset(now); previousRender = TimeSpan.MinValue; suspended = hidden;
        log.Add(new { type = "visibility", hidden, atMs = Elapsed(now) });
    }
    private void TierChanged(object? sender, EventArgs e) => EnvironmentSnapshot();
    private void Heartbeat(object? sender, EventArgs e)
    {
        if (log.Failure != null) { Stop(); return; }
        if (!suspended) samples.CloseElapsedSeconds(Stopwatch.GetTimestamp());
        EnvironmentSnapshot();
    }

    private FluencyAction Activity(long now) => navigationTarget != null ? navAction :
        now - actionTime < Stopwatch.Frequency / 4 ? lastAction : FluencyAction.Idle;
    private double Elapsed(long now) => FluencySamples.Milliseconds(now - start);
    private void Rendering(object? sender, EventArgs e)
    {
        if (suspended || e is not M.RenderingEventArgs rendering || rendering.RenderingTime == previousRender) return;
        previousRender = rendering.RenderingTime;
        long now = Stopwatch.GetTimestamp();
        FluencyLocation page = window.DiagnosticsPage;
        samples.Frame(now, page, Activity(now));
        if (navigationTarget == page && window.IsMeasureValid && window.IsArrangeValid && window.DiagnosticsPageReady)
        {
            samples.Navigation(navTime, now, page, navAction);
            navigationTarget = null; cardsDirty = true;
        }
        else if (navigationTarget != null && now - navTime > 10 * Stopwatch.Frequency)
        {
            log.Add(new { type = "navigationUnconfirmed", page = navigationTarget.ToString(), action = navAction.ToString() });
            navigationTarget = null;
        }
    }


    private void EnvironmentSnapshot()
    {
        long now = Stopwatch.GetTimestamp();
        nint handle = new WindowInteropHelper(window).Handle;
        var screen = Screen.FromHandle(handle);
        nint nextMonitor = MonitorFromWindow(handle, 2);
        if (nextMonitor != monitor || now >= nextDisplayRead)
        {
            monitor = nextMonitor; nextDisplayRead = now + 3 * Stopwatch.Frequency;
            hz = GetRefreshRate(screen.DeviceName); samples.SetRate(now, hz);
        }
        var dpi = M.VisualTreeHelper.GetDpi(window);
        int tier = M.RenderCapability.Tier >> 16;
        bool forcedSoftware = M.RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly
            || (W.PresentationSource.FromVisual(window) as HwndSource)?.CompositionTarget?.RenderMode == RenderMode.SoftwareOnly;
        bool software = tier == 0 || forcedSoftware;
        fallbackSeen |= previouslyGpuCapable && software;
        previouslyGpuCapable = !software;
        if (cardsDirty) { cards.Clear(); CollectCards(window); cardsDirty = false; }
        int visible = cards.Sum(v => v.VisibleCards(window));
        log.Add(EnvironmentRecord(Elapsed(now), window.DiagnosticsPage, hz, screen.Bounds.Width, screen.Bounds.Height,
            dpi.DpiScaleX, dpi.DpiScaleY, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(window.ActualHeight * dpi.DpiScaleY), visible, tier, software, fallbackSeen, window.DiagnosticsPreferences));
    }

    internal static object EnvironmentRecord(double atMs, FluencyLocation page, double refreshHz, int screenWidthPx, int screenHeightPx,
        double scaleX, double scaleY, int windowWidthPx, int windowHeightPx, int visibleCards, int tier, bool software,
        bool wholeWindowSoftwareTransition, LibraryPreferences prefs)
    {
        object Border(LibraryBorderState state)
        {
            var b = LibraryBorderProfiles.Resolve(prefs, (LibraryGameBorders?)null, state);
            return new { mode = b.Mode.ToString(), color = b.EffectColor, parameters = b.Rim };
        }
        // Normalized visual preferences only; the preferences object also contains user data.
        return new { type = "environment", atMs, page = page.ToString(), refreshHz, screenWidthPx, screenHeightPx, scaleX, scaleY,
            windowWidthPx, windowHeightPx, visibleCards, tier, renderer = software ? "software" : "hardware-capable", wholeWindowSoftwareTransition,
            hover = LibraryCardHover.Get(prefs.CardHoverEffect).Id, idleBorder = Border(LibraryBorderState.Idle),
            hoverBorder = Border(LibraryBorderState.Hover), runningBorder = Border(LibraryBorderState.Running),
            prefs.UseHoverBorderWhileRunning, prefs.DarkenHoverFrame, prefs.ShowFrames, prefs.ShowNames, prefs.CoverWidth, prefs.ShelfCoverWidth, prefs.Portrait, prefs.ShelfPortrait };
    }
    private void CollectCards(W.DependencyObject node)
    {
        if (node is IFluencyCardView view) { cards.Add(view); return; }
        if (node is not (M.Visual or M.Media3D.Visual3D)) return;
        int count = M.VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++) CollectCards(M.VisualTreeHelper.GetChild(node, i));
    }

    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    // DEVMODEW uses a 32-WCHAR device name and display union. No device name is written to the log.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(184)] public uint Frequency;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode value);
    // EnumDisplaySettings rounds 159.9 Hz to 160; use the monitor's active rational timing first.
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterId { public uint Low; public int High; }
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct DisplayPath
    {
        [FieldOffset(0)] public AdapterId SourceAdapter;
        [FieldOffset(8)] public uint SourceId;
        [FieldOffset(48)] public uint RefreshNumerator;
        [FieldOffset(52)] public uint RefreshDenominator;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplaySourceName
    {
        public uint Type, Size;
        public AdapterId Adapter;
        public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? GdiName;
    }
    [StructLayout(LayoutKind.Sequential, Size = 64)] private struct DisplayDeviceMode { private uint type; }
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] DisplayPath[] pathInfo,
        ref uint modes, [Out] DisplayDeviceMode[] modeInfo, nint topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DisplaySourceName source);
    internal static double GetRefreshRate(string device)
    {
        const uint activePaths = 2;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (GetDisplayConfigBufferSizes(activePaths, out uint count, out uint modes) != 0 || count == 0 || count > 1024 || modes > 8192) break;
            var paths = new DisplayPath[count];
            int status = QueryDisplayConfig(activePaths, ref count, paths, ref modes, new DisplayDeviceMode[modes], 0);
            if (status == 122) continue; // The monitor topology changed between the two reads.
            if (status != 0) break;
            foreach (var path in paths.Take((int)count))
            {
                var source = new DisplaySourceName { Type = 1, Size = (uint)Marshal.SizeOf<DisplaySourceName>(), Adapter = path.SourceAdapter, Id = path.SourceId };
                if (path.RefreshDenominator > 0 && path.RefreshNumerator > 0 && DisplayConfigGetDeviceInfo(ref source) == 0
                    && string.Equals(device, source.GdiName, StringComparison.OrdinalIgnoreCase))
                    return (double)path.RefreshNumerator / path.RefreshDenominator;
            }
            break;
        }
        var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        return EnumDisplaySettings(device, -1, ref mode) && (mode.Fields & 0x400000) != 0 && mode.Frequency > 1 ? mode.Frequency : 0;
    }
    public void Dispose()
    {
        heartbeat.Stop();
        hooks.Dispose();
        M.CompositionTarget.Rendering -= Rendering; M.RenderCapability.TierChanged -= TierChanged;
        window.Closed -= Closed; window.StateChanged -= StateChanged; window.IsVisibleChanged -= VisibilityChanged;
        samples.Flush(Stopwatch.GetTimestamp()); log.Add(new { type = "stop", atMs = Elapsed(Stopwatch.GetTimestamp()) }); log.Dispose();
    }
}
