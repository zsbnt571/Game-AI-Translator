using System.ComponentModel;
using System.Runtime.CompilerServices;
using W = System.Windows;
using WC = System.Windows.Controls;
using WM = System.Windows.Media;
using WI = System.Windows.Input;

namespace ScreenshotTranslationUiTester;

// The application keeps one existing service/session owner. Native WPF surfaces
// can replace its views without creating a second queue, settings store or API client.
internal static class WpfWorkspace
{
    internal static System.Windows.Interop.RenderMode RenderingMode(IEnumerable<string> arguments) =>
        arguments.Contains("--software-rendering", StringComparer.OrdinalIgnoreCase)
            ? System.Windows.Interop.RenderMode.SoftwareOnly
            : System.Windows.Interop.RenderMode.Default;

    internal static void Run(MainForm main)
    {
        if (RenderingMode(Environment.GetCommandLineArgs()) == System.Windows.Interop.RenderMode.SoftwareOnly)
            WM.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var app = new W.Application { ShutdownMode = W.ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            if(!DesktopActionErrors.Recoverable(e.Exception))return;
            e.Handled=true;
            DesktopActionErrors.Report(e.Exception);
        };
        var window = new WpfWorkspaceWindow(main);
        app.Run(window);
    }
}

internal static class WpfDrawing
{
    private static readonly Dictionary<int, WM.SolidColorBrush> Brushes = [];
    private static readonly ConditionalWeakTable<Bitmap, WM.Imaging.BitmapSource> Images = new();
    private static readonly Dictionary<(string Key,int Color,int Size),WM.Imaging.BitmapSource> Icons=[];
    private static readonly Dictionary<string, WM.FontFamily> Fonts = new(StringComparer.Ordinal);
    internal static WM.FontFamily FontFamily(string name)
    {
        if (Fonts.TryGetValue(name, out var font)) return font;
        if (Fonts.Count >= 64) Fonts.Clear();
        return Fonts[name] = new(name);
    }
    internal static WM.SolidColorBrush Brush(Color color)
    {
        int key = color.ToArgb();
        if (Brushes.TryGetValue(key, out var brush)) return brush;
        brush = new(WM.Color.FromArgb(color.A, color.R, color.G, color.B));
        brush.Freeze();
        if (Brushes.Count > 256) Brushes.Clear();
        return Brushes[key] = brush;
    }
    internal static WM.Imaging.BitmapSource Image(Bitmap bitmap) => Images.GetValue(bitmap, source =>
    {
        // One upload per bitmap lifetime; scrolling never encodes or rescales a cover.
        var rect = new Rectangle(0, 0, source.Width, source.Height);
        using var normalized = source.Clone(rect, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var data = normalized.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var image = WM.Imaging.BitmapSource.Create(source.Width, source.Height, 96, 96,
                WM.PixelFormats.Pbgra32, null, data.Scan0, data.Stride * source.Height, data.Stride);
            image.Freeze(); return image;
        }
        finally { normalized.UnlockBits(data); }
    });
    internal static WM.Imaging.BitmapSource Icon(string key, Color color, int size = 32)
    {
        var cacheKey=(key,color.ToArgb(),size);if(Icons.TryGetValue(cacheKey,out var cached))return cached;
        using var bitmap = new Bitmap(size, size);
        using (var graphics = Graphics.FromImage(bitmap)) WorkspaceSkin.Icon(graphics, key, new(0, 0, size, size), color);
        if(Icons.Count>256)Icons.Clear();return Icons[cacheKey]=Image(bitmap);
    }
}

internal sealed class WpfWorkspaceWindow : W.Window
{
    private readonly MainForm main;

    private readonly WpfLibraryWorkspace library;
    private readonly WpfSettingsWorkspace settings;
    private readonly WpfScreenshotWorkspace screenshots;
    private WpfTestWorkspace? tests;
    private WpfAiToolsWorkspace? aiTools;
    private WC.StackPanel? aiPreview;
    private WC.Grid workspace = null!;
    private readonly WC.Border border = new();
    private readonly WC.Grid caption = new() { Height = 40 };
    private readonly WC.StackPanel tabs = new() { Orientation = WC.Orientation.Horizontal };
    private readonly WC.Button pin = new(), theme = new(), minimize = new(), maximize = new(), close = new();
    private static readonly WM.Geometry SunGeometry = CaptionGeometry("M 11.5,8 A 3.5,3.5 0 1 1 4.5,8 A 3.5,3.5 0 1 1 11.5,8 M 8,1 V 2.5 M 8,13.5 V 15 M 1,8 H 2.5 M 13.5,8 H 15 M 3,3 L 4.1,4.1 M 11.9,11.9 L 13,13 M 3,13 L 4.1,11.9 M 11.9,4.1 L 13,3");
    private static readonly WM.Geometry MoonGeometry = CaptionGeometry("M 14,9.1 C 13.3,12.2 11.1,14 8.1,14 C 4.7,14 2,11.3 2,8 C 2,4.9 4,2.7 6.7,2 C 5.6,4.2 6.1,6.7 7.7,8.3 C 9.3,9.9 11.8,10.5 14,9.1 Z");
    private static readonly WM.Geometry MaximizeGeometry = CaptionGeometry("M 3,3 H 13 V 13 H 3 Z");
    private static readonly WM.Geometry RestoreGeometry = CaptionGeometry("M 5,2 H 14 V 11 H 12 M 2,5 H 11 V 14 H 2 Z");
    private readonly System.Windows.Shapes.Path themeGlyph = CaptionGlyph(MoonGeometry);
    private readonly System.Windows.Shapes.Path minimizeGlyph = CaptionGlyph(CaptionGeometry("M 3,8 H 13"));
    private readonly System.Windows.Shapes.Path maximizeGlyph = CaptionGlyph(MaximizeGeometry);
    private readonly System.Windows.Shapes.Path closeGlyph = CaptionGlyph(CaptionGeometry("M 3,3 L 13,13 M 13,3 L 3,13"));
    private readonly System.Windows.Shapes.Path pinGlyph = CaptionGlyph(CaptionGeometry("M 5,2 H 11 L 10.5,7 L 13,10 H 3 L 5.5,7 Z M 8,10 V 14"));
    private readonly Dictionary<string, (WC.Button Button, WC.Border Line)> navigation = [];
    private readonly Dictionary<string, (string Text, Font Font, int Dpi)> navigationMetrics = [];
    private readonly Dictionary<string,double> navigationPreferredWidths = [];
    private readonly WC.TextBlock product = new() { Text = "Fusion", FontFamily = new("Segoe UI"), FontWeight = W.FontWeights.Bold, FontSize = 16, VerticalAlignment = W.VerticalAlignment.Center };
    private readonly WC.TextBlock version = new() { Text = BuildIdentity.VersionLabel, FontFamily = new("Segoe UI"), FontSize = 12, VerticalAlignment = W.VerticalAlignment.Center };
    private readonly WC.Image brand = new() { Width = 24, Height = 24, VerticalAlignment = W.VerticalAlignment.Center };
    private bool controllerClosed, requestingClose;
    private readonly WpfViewRefresh workspaceRefresh;
    private string refreshedPage = "";

    internal WpfWorkspaceWindow(MainForm main)
    {
        this.main = main;
        workspaceRefresh = new(Dispatcher, RefreshWorkspaceNow);
        Resources.MergedDictionaries.Add(WpfThemeResources.Create());
        Title = main.Text;
        var workArea = W.SystemParameters.WorkArea;
        Width = Math.Min(1440, workArea.Width); Height = Math.Min(880, workArea.Height);
        MinWidth = Math.Min(900, Width); MinHeight = Math.Min(640, Height);
        WindowStartupLocation = W.WindowStartupLocation.CenterScreen;
        WindowStyle = W.WindowStyle.None;
        ResizeMode = W.ResizeMode.CanResize;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        WM.TextOptions.SetTextFormattingMode(this, WM.TextFormattingMode.Display);
        WM.TextOptions.SetTextRenderingMode(this, WM.TextRenderingMode.ClearType);
        W.Shell.WindowChrome.SetWindowChrome(this, new W.Shell.WindowChrome
        {
            CaptionHeight = 40, ResizeBorderThickness = new W.Thickness(5),
            GlassFrameThickness = new W.Thickness(0), CornerRadius = new W.CornerRadius(0),
            UseAeroCaptionButtons = false
        });
        SourceInitialized += (_, _) => System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(ConstrainMaximizedWindow);
        WpfPresentationRecovery.Attach(this);
        var root = new WC.Grid();
        root.RowDefinitions.Add(new() { Height = new W.GridLength(40) });
        root.RowDefinitions.Add(new() { Height = new W.GridLength(1, W.GridUnitType.Star) });
        border.BorderThickness = new W.Thickness(1); border.Child = root; Content = border;
        caption.ColumnDefinitions.Add(new() { Width = new W.GridLength(237) });
        caption.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        caption.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        caption.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        var identity = new WC.Canvas();
        identity.Children.Add(brand); WC.Canvas.SetLeft(brand, 8); WC.Canvas.SetTop(brand, 8);
        identity.Children.Add(product); WC.Canvas.SetLeft(product, 42); WC.Canvas.SetTop(product, 8);
        identity.Children.Add(version); WC.Canvas.SetLeft(version, 104); WC.Canvas.SetTop(version, 11);
        caption.Children.Add(identity);
        foreach (var pair in new[] { ("内嵌翻译", "游戏库"), ("主页", "截图翻译"), ("测试区", "测试区"), ("AI工具", "AI 工具"), ("设置", "设置") })
        {
            var button = Button(pair.Item2, 88, () => main.WpfNavigate(pair.Item1));
            var line = new WC.Border { Height = 3, Margin = new(10,0,10,0), CornerRadius = new(2,2,0,0), VerticalAlignment = W.VerticalAlignment.Bottom };
            var item = new WC.Grid(); item.Children.Add(button); item.Children.Add(line);
            line.IsHitTestVisible = false;
            tabs.Children.Add(item); navigation[pair.Item1] = (button, line);
        }
        WC.Grid.SetColumn(tabs, 1); caption.Children.Add(tabs);
        var commands = new WC.StackPanel { Orientation = WC.Orientation.Horizontal };
        PrepareButton(pin, "窗口置顶", 44, () => { Topmost = !Topmost; RefreshChrome(); });
        W.Automation.AutomationProperties.SetAutomationId(pin,"WindowAlwaysOnTop");
        PrepareButton(theme, "切换主题", 44, main.WpfToggleTheme);
        PrepareButton(minimize, "最小化", 44, () => WindowState = W.WindowState.Minimized);
        PrepareButton(maximize, "最大化 / 还原", 44, () => WindowState = WindowState == W.WindowState.Maximized ? W.WindowState.Normal : W.WindowState.Maximized);
        PrepareButton(close, "关闭", 44, Close);
        commands.Children.Add(pin); commands.Children.Add(theme); commands.Children.Add(minimize); commands.Children.Add(maximize); commands.Children.Add(close);
        WC.Grid.SetColumn(commands, 3); caption.Children.Add(commands); root.Children.Add(caption);
        workspace=new WC.Grid();WC.Grid.SetRow(workspace,1);root.Children.Add(workspace);
        main.AttachWpfWorkspace(this);

        main.WpfLibraryAttached();library=new(main);workspace.Children.Add(library);
        settings=new(main);workspace.Children.Add(settings);
        screenshots=new(main.ScreenshotWorkspace, main.ScreenshotCommands);main.WpfScreenshotView=screenshots;workspace.Children.Add(screenshots);
        screenshots.RegisterHistoryFind(this);
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == WI.Key.System ? e.SystemKey : e.Key;
            if (main.NativeBindingKey(key, WI.Keyboard.Modifiers) ||
                key == WI.Key.Escape && !screenshots.EditingHistoryQuery && main.WpfShotEscape())
                e.Handled = true;
        };
        PreviewMouseDown += (_, e) => { if (main.NativeBindingMouse(e.ChangedButton,0,WI.Keyboard.Modifiers,PointToScreen(e.GetPosition(this))) || main.HandleNativePageMouse(e.ChangedButton, released: false)) e.Handled = true; };
        PreviewMouseWheel += (_, e) => { if(main.NativeBindingMouse(null,e.Delta,WI.Keyboard.Modifiers,PointToScreen(e.GetPosition(this))))e.Handled=true; };
        PreviewMouseUp += (_, e) => { if (main.NativeBindingMouseReleased(e.ChangedButton) || main.HandleNativePageMouse(e.ChangedButton, released: true)) e.Handled = true; };
        main.FormClosed += (_, _) => { controllerClosed = true; if (!requestingClose) Close(); };
        main.TextChanged += (_, _) => Title = main.Text;
        Loaded += (_, _) => { main.StartWpfServices(); RefreshChrome(); };
        Activated += (_, _) => { if (!main.IsDisposed) main.WpfWindowActivated(); };
        Deactivated += (_, _) => { if (!main.IsDisposed) main.WpfWindowDeactivated(); };
        SizeChanged += (_, _) => { main.NativeHostResized(); RefreshCaptionLayout(); };
        IsVisibleChanged += (_, _) => main.NativeHostVisibilityChanged();
        StateChanged += (_, _) => { main.NativeHostResized(); RefreshWindowState(); };
        Closed += (_, _) => { workspaceRefresh.Dispose(); tests?.Dispose(); aiTools?.Dispose(); library.Dispose(); screenshots.Dispose(); settings.Dispose(); if (!main.IsDisposed) main.Dispose(); };
        RefreshChrome();
    }
    private WC.Button Button(string text, double width, Action action)
    {
        var button = new WC.Button(); PrepareButton(button, text, width, action); return button;
    }
    private static WM.Geometry CaptionGeometry(string data)
    {
        var geometry = WM.Geometry.Parse(data); geometry.Freeze(); return geometry;
    }
    private static System.Windows.Shapes.Path CaptionGlyph(WM.Geometry geometry) => new()
    {
        // All caption commands share one viewport and stroke, independent of text fonts.
        Data = geometry, Width = 16, Height = 16, Stretch = WM.Stretch.None,
        StrokeThickness = 1.25, StrokeStartLineCap = WM.PenLineCap.Round,
        StrokeEndLineCap = WM.PenLineCap.Round, StrokeLineJoin = WM.PenLineJoin.Round,
        IsHitTestVisible = false, Focusable = false
    };
    private IntPtr ConstrainMaximizedWindow(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        // Pause periodic refreshes while the native window is moving or sizing.
        if (message == 0x0231) main.WpfSetInteractiveResize(true); // WM_ENTERSIZEMOVE
        if (message == 0x0232) main.WpfSetInteractiveResize(false); // WM_EXITSIZEMOVE
        if(message!=0x0024)return IntPtr.Zero; // WM_GETMINMAXINFO
        var monitor=Screen.FromHandle(hwnd);var area=monitor.WorkingArea;var bounds=monitor.Bounds;
        var limits=System.Runtime.InteropServices.Marshal.PtrToStructure<WindowLimits>(lParam);
        limits.MaxPosition=new(area.Left-bounds.Left,area.Top-bounds.Top);
        limits.MaxSize=new(area.Width,area.Height);
        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);
        limits.MinTrackSize=new((int)Math.Min(area.Width,MinWidth*dpi.DpiScaleX),(int)Math.Min(area.Height,MinHeight*dpi.DpiScaleY));
        System.Runtime.InteropServices.Marshal.StructureToPtr(limits,lParam,false);handled=true;return IntPtr.Zero;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WindowLimits { public Point Reserved,MaxSize,MaxPosition,MinTrackSize,MaxTrackSize; }
    private void PrepareButton(WC.Button button, string text, double width, Action action)
    {
        button.Content = text; button.Width = width; button.Height = 40;
        button.Padding = new W.Thickness(12, 0, 12, 0); button.BorderThickness = new W.Thickness(0);
        button.VerticalContentAlignment = W.VerticalAlignment.Center;
        button.HorizontalContentAlignment = W.HorizontalAlignment.Center;
        button.Cursor = WI.Cursors.Hand;
        var panel = new W.FrameworkElementFactory(typeof(WC.Border));
        panel.SetValue(WC.Border.BackgroundProperty, new W.TemplateBindingExtension(WC.Control.BackgroundProperty));
        var presenter = new W.FrameworkElementFactory(typeof(WC.ContentPresenter));
        presenter.SetValue(W.FrameworkElement.HorizontalAlignmentProperty, W.HorizontalAlignment.Center);
        presenter.SetValue(W.FrameworkElement.VerticalAlignmentProperty, W.VerticalAlignment.Center);
        panel.AppendChild(presenter);
        button.Template = new WC.ControlTemplate(typeof(WC.Button)) { VisualTree = panel };
        WpfUiLanguage.Property(button,W.Automation.AutomationProperties.NameProperty,text);
        WpfUiLanguage.Property(button,W.FrameworkElement.ToolTipProperty,text);
        W.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.MouseEnter += (_, _) => RefreshCaptionButtonBackground(button, true);
        button.MouseLeave += (_, _) => RefreshCaptionButtonBackground(button, false);
        button.Click += (_, _) => action();
    }
    private void RefreshCaptionButtonBackground(WC.Button button, bool hovering)
    {
        var palette = UiTheme.Current;
        bool current = navigation.TryGetValue(main.WpfPage, out var active) && active.Button == button;
        button.Background = WpfDrawing.Brush(hovering || current ? palette.Control : palette.Main);
    }
    internal void RefreshChrome()
    {
        if (main.IsDisposed) return;
        Title=main.Text;
        var p = UiTheme.Current;
        WpfThemeResources.Apply(Resources);
        Background = border.Background = WpfDrawing.Brush(p.Main);
        border.BorderBrush = WpfDrawing.Brush(p.Border);
        caption.Background = WpfDrawing.Brush(p.Main);
        FontFamily = WpfDrawing.FontFamily(main.Font.FontFamily.Name);
        FontSize = main.Font.SizeInPoints * 96 / 72;
        Foreground = product.Foreground = WpfDrawing.Brush(p.Text); version.Foreground = WpfDrawing.Brush(p.SecondaryText);
        brand.Source = WpfDrawing.Icon("brand", p.Accent);
        foreach (var pair in navigation)
        {
            var original = main.WpfNavigationButton(pair.Key);
            var navigationText = pair.Key=="AI工具"?AiToolsText.Text("AiTools"):original.Text;
            var button = pair.Value.Button;
            button.Content = navigationText;
            if(pair.Key=="AI工具")button.Opacity=AiToolsAvailability.Enabled?1:.55;
            var metrics = (navigationText, original.Font, main.DeviceDpi);
            if (!navigationMetrics.TryGetValue(pair.Key, out var previous) || previous != metrics)
            {
                navigationPreferredWidths[pair.Key] = Math.Max(88, TextRenderer.MeasureText(navigationText, original.Font).Width * 96d / main.DeviceDpi + 32);
                navigationMetrics[pair.Key] = metrics;
            }
            bool active = main.WpfPage == pair.Key;
            button.Background = WpfDrawing.Brush(active ? p.Control : p.Main);
            button.FontWeight = active ? W.FontWeights.SemiBold : W.FontWeights.Normal;
            button.Foreground = WpfDrawing.Brush(active ? p.Accent : p.Text);
            pair.Value.Line.Background = active ? WpfDrawing.Brush(p.Accent) : WM.Brushes.Transparent;
            W.Automation.AutomationProperties.SetName(button, navigationText);
            button.ToolTip = navigationText;
        }
        RefreshCaptionLayout();
        foreach (var button in new[] { pin, theme, minimize, maximize, close })
        { RefreshCaptionButtonBackground(button,button.IsMouseOver); button.Foreground = WpfDrawing.Brush(p.SecondaryText); }
        bool dark=p.Main.GetBrightness()<.5f;
        themeGlyph.Data = dark ? SunGeometry : MoonGeometry;
        foreach (var glyph in new[] { themeGlyph, minimizeGlyph, maximizeGlyph, closeGlyph })
            glyph.Stroke = WpfDrawing.Brush(p.SecondaryText);
        theme.Content = themeGlyph; minimize.Content = minimizeGlyph;
        var pinColor=Topmost?(dark?Color.White:Color.FromArgb(66,66,66)):p.SecondaryText;
        pinGlyph.Stroke=WpfDrawing.Brush(pinColor);
        pinGlyph.Fill=Topmost?WpfDrawing.Brush(pinColor):WM.Brushes.Transparent;
        pin.Content=pinGlyph;
        pin.ToolTip=UiLanguage.Text(Topmost?"取消置顶":"窗口置顶");
        W.Automation.AutomationProperties.SetName(pin,(string)pin.ToolTip);
        maximize.Content = maximizeGlyph; close.Content = closeGlyph;
        RefreshWindowState();
        RefreshWorkspace();
    }
    private void RefreshWindowState() => maximizeGlyph.Data = WindowState == W.WindowState.Maximized ? RestoreGeometry : MaximizeGeometry;
    private void RefreshCaptionLayout()
    {
        if(caption.ColumnDefinitions.Count<4)return;
        double width=ActualWidth>0?ActualWidth:Width;
        // At minimum width, reduce navigation padding before sacrificing the
        // fixed window controls. Text and saved page identities stay unchanged.
        double preferred=navigationPreferredWidths.Values.Sum();
        double trim=navigation.Count>0?Math.Clamp((preferred-(width-2-220-40))/navigation.Count,0,24):0;
        foreach(var pair in navigation)if(navigationPreferredWidths.TryGetValue(pair.Key,out double desired))pair.Value.Button.Width=desired-trim;
        double identityWidth=Math.Clamp(width-2-220-navigation.Values.Sum(x=>x.Button.Width),40,237);
        caption.ColumnDefinitions[0].Width=new W.GridLength(identityWidth);
        version.Visibility=identityWidth>=212?W.Visibility.Visible:W.Visibility.Collapsed;
        product.Visibility=identityWidth>=104?W.Visibility.Visible:W.Visibility.Collapsed;
    }
    internal bool OpenCharacterTrial(CharacterTrial character)
    {
        main.WpfNavigate("测试区");
        if(main.WpfPage!="测试区")return false;
        RefreshWorkspace();
        return tests?.UseCharacter(character)==true;
    }
    internal void RefreshWorkspace()
    {
        if (main.IsDisposed) return;
        workspaceRefresh.Request();
        // A navigation must reveal its target immediately. Other notifications
        // in the same dispatcher turn share a single refresh.
        if (refreshedPage != main.WpfPage) workspaceRefresh.Flush();
    }
    internal FluencyLocation DiagnosticsPage => FluencyLocation.From(main.WpfPage, main.WpfLibraryHome, main.WpfSettingsCategory);
    internal LibraryPreferences DiagnosticsPreferences => main.NativeLibraryPreferences;
    internal bool DiagnosticsPageReady => lastDiagnosticsLayout == DiagnosticsPage;
    private FluencyLocation? lastDiagnosticsLayout;

    private void RefreshWorkspaceNow()
    {
        if (main.IsDisposed) return;
        refreshedPage = main.WpfPage;
        if(library is null)return;
        bool game=main.WpfPage=="内嵌翻译", configuration=main.WpfPage=="设置", shot=main.WpfPage=="主页";

        library.Visibility=game?W.Visibility.Visible:W.Visibility.Collapsed;
        if(settings is not null) { settings.Visibility=configuration?W.Visibility.Visible:W.Visibility.Collapsed; if(configuration)settings.Refresh(); }
        if(screenshots is not null) { screenshots.Visibility=shot?W.Visibility.Visible:W.Visibility.Collapsed; if(shot)screenshots.Refresh(); }
        bool testing=main.WpfPage=="测试区";
        if(testing && tests is null){tests=new(main.NativeTrialConfiguration,main.NativeGameTextLibrary,main.NativeGameTextProfile,main.NativeGameTextSelection,main.ConfirmMissingTranslation,()=>_ = main.OpenCatalogJobs182(showRecords:true),main.ShowGameRuntimeTranslation);workspace.Children.Add(tests);}
        if(tests is not null){tests.Visibility=testing?W.Visibility.Visible:W.Visibility.Collapsed;tests.SetActive(testing);}
        bool assisting=main.WpfPage=="AI工具";
        if(assisting && !AiToolsAvailability.Enabled && aiPreview==null){aiPreview=AiToolsAvailability.Preview(false);workspace.Children.Add(aiPreview);}
        if(aiPreview!=null)aiPreview.Visibility=assisting?W.Visibility.Visible:W.Visibility.Collapsed;
        if(assisting && AiToolsAvailability.Enabled && aiTools is null){aiTools=new(main);workspace.Children.Add(aiTools);}
        if(aiTools is not null){aiTools.Visibility=assisting?W.Visibility.Visible:W.Visibility.Collapsed;if(assisting)aiTools.Refresh();}
        if(game)library.Refresh();
        if (WpfFluencyRecorder.Enabled) lastDiagnosticsLayout = DiagnosticsPage;
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!controllerClosed)
        {
            requestingClose = true;
            try { main.Close(); } finally { requestingClose = false; }
            e.Cancel = !controllerClosed;
        }
        base.OnClosing(e);
    }
}

public sealed partial class MainForm
{
    private WpfWorkspaceWindow? _wpfWindow;
    protected override W.Window? NativeView => _wpfWindow;
    internal string WpfPage => _currentMainPage;
    internal W.Window? WpfNativeWindow => _wpfWindow;
    private bool _nativeServicesStarted;
    internal void StartWpfServices() { if (_nativeServicesStarted) return; _nativeServicesStarted=true; NativeHostCreated(); OnLoad(EventArgs.Empty); OnShown(EventArgs.Empty); }
    internal bool DesktopVisible => _wpfWindow is { } window ? window.IsVisible && window.WindowState!=W.WindowState.Minimized : Visible;
    internal DesktopNavigationItem WpfNavigationButton(string page) => _nativeNavigation[page];
    internal void WpfNavigate(string page) => NavigateWorkspace(page);
    private void NavigateWorkspace(string page)
    {
        ShowPage(page);
        if (_currentMainPage != page) return;
        if (page != "设置") ClearProfileReturn();
        if (page == "内嵌翻译") ShowLibraryHome();
    }
    internal void WpfToggleTheme() => ToggleTheme();
    internal void WpfWindowActivated() { NativeHostActivated(); ValidateUiInvariants("WpfActivate"); }
    internal void WpfWindowDeactivated() => NativeHostDeactivated();
    internal void WpfSetInteractiveResize(bool active)
    {
        if (_workspaceResizing == active) return;
        _workspaceResizing = active;

        if (!active && _wpfWindow is { } window)
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                if (!IsDisposed && !_workspaceResizing && DesktopVisible && _currentMainPage == "内嵌翻译")
                    RefreshGameState();
            }));
    }
    internal void AttachWpfWorkspace(WpfWorkspaceWindow window)
    {
        _wpfWindow = window;

    }
    public new void Hide() { base.Hide(); _wpfWindow?.Hide(); }
    public new void Show() { if (_wpfWindow is { } window) { if (!window.IsVisible) window.Show(); } else base.Show(); }
    public new void Activate() { if (_wpfWindow is null) base.Activate(); else _wpfWindow.Activate(); }
    public new void BringToFront() { if (_wpfWindow is null) base.BringToFront(); else _wpfWindow.Activate(); }
    public new bool ShowInTaskbar
    { get => _wpfWindow?.ShowInTaskbar ?? base.ShowInTaskbar; set { if (_wpfWindow is null) base.ShowInTaskbar = value; else _wpfWindow.ShowInTaskbar = value; } }
    public new FormWindowState WindowState
    {
        get => _wpfWindow is null ? base.WindowState : (FormWindowState)(int)_wpfWindow.WindowState;
        set { if (_wpfWindow is null) base.WindowState = value; else _wpfWindow.WindowState = (W.WindowState)(int)value; }
    }
}
