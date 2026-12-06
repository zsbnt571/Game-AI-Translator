using System.ComponentModel;
using System.Windows.Threading;
using W = System.Windows;

namespace ScreenshotTranslationUiTester;

/// <summary>
/// Application lifetime and UI-thread dispatch, independent of a Forms window.
/// </summary>
public abstract partial class DesktopApplicationController : Component, IWin32Window
{
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private bool closed, disposed, disposing;
    private IntPtr nativeHandle;
    protected virtual W.Window? NativeView => null;
    protected DesktopApplicationController()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
    }
    public bool IsDisposed => disposed;
    public bool Disposing => disposing;
    // Forms permits this readiness check from workers. WindowInteropHelper does
    // not: even reading Handle verifies WPF thread ownership. Cache it on the UI
    // thread so persistence notifications can safely decide whether to dispatch.
    public bool IsHandleCreated
    {
        get
        {
            if(disposed)return false;
            if(Volatile.Read(ref nativeHandle)!=IntPtr.Zero)return true;
            if(!dispatcher.CheckAccess()||NativeView is not {} view)return false;
            var value=new System.Windows.Interop.WindowInteropHelper(view).Handle;
            Volatile.Write(ref nativeHandle,value);return value!=IntPtr.Zero;
        }
    }
    public virtual IntPtr Handle => NativeView is { } view ? new System.Windows.Interop.WindowInteropHelper(view).EnsureHandle() : IntPtr.Zero;
    public bool InvokeRequired => !dispatcher.CheckAccess();
    public IAsyncResult BeginInvoke(Delegate action, params object?[]? arguments) => dispatcher.InvokeAsync(() => action.DynamicInvoke(arguments)).Task;
    public IAsyncResult BeginInvoke(Action action) => BeginInvoke((Delegate)action);
    public object? Invoke(Delegate action, params object?[]? arguments) => dispatcher.Invoke(() => action.DynamicInvoke(arguments));
    public void Invoke(Action action) { dispatcher.Invoke(action); }
    public object? EndInvoke(IAsyncResult result) => ((Task<object?>)result).GetAwaiter().GetResult();
    public void CreateControl() { _ = Handle; }
    public void SuspendLayout() { }
    public void ResumeLayout(bool performLayout = true) { }
    public void PerformLayout() { }
    public void Invalidate() { Invalidate(ClientRectangle); }
    public void Invalidate(bool invalidateChildren) { Invalidate(ClientRectangle); }
    public void Refresh() { NativeView?.UpdateLayout(); }
    public void Update() { NativeView?.UpdateLayout(); }
    public void Show() { NativeView?.Show(); }
    public void Hide() { NativeView?.Hide(); }
    public void Activate() { NativeView?.Activate(); }
    public void BringToFront() => Activate();
    public bool Focus() => NativeView?.Focus() ?? false;
    public bool ContainsFocus => NativeView?.IsActive ?? false;
    public bool Focused => NativeView?.IsActive ?? false;
    public bool Visible { get => NativeView?.IsVisible ?? false; set { if (value) Show(); else Hide(); } }
    public void Close()
    {
        if (closed || disposed) return;
        var request = new FormClosingEventArgs(CloseReason.UserClosing, false);
        OnFormClosing(request);
        if (request.Cancel) return;
        CompleteClose(CloseReason.UserClosing, true);
    }
    protected void CompleteClose(CloseReason reason, bool dispose)
    {
        if (!closed) { closed = true; OnFormClosed(new(reason)); }
        if (dispose) Dispose();
    }
    protected virtual void OnLoad(EventArgs e) => Load?.Invoke(this, e);
    protected virtual void OnShown(EventArgs e) => Shown?.Invoke(this, e);
    protected virtual void OnFormClosing(FormClosingEventArgs e) => FormClosing?.Invoke(this, e);
    protected virtual void OnFormClosed(FormClosedEventArgs e) => FormClosed?.Invoke(this, e);
    protected virtual void OnHandleCreated(EventArgs e) => HandleCreated?.Invoke(this, e);
    protected virtual void OnResize(EventArgs e) => Resize?.Invoke(this, e);
    protected virtual void OnSizeChanged(EventArgs e) => SizeChanged?.Invoke(this, e);
    protected virtual void OnResizeBegin(EventArgs e) => ResizeBegin?.Invoke(this, e);
    protected virtual void OnResizeEnd(EventArgs e) => ResizeEnd?.Invoke(this, e);
    protected virtual void OnVisibleChanged(EventArgs e) => VisibleChanged?.Invoke(this, e);
    protected virtual void OnPaint(PaintEventArgs e) => Paint?.Invoke(this, e);
    protected virtual void OnPaintBackground(PaintEventArgs e) { }
    protected virtual CreateParams CreateParams => new();
    protected virtual bool ProcessCmdKey(ref Message message, Keys key) => false;
    protected virtual void WndProc(ref Message message) { }
    protected override void Dispose(bool disposing)
    {
        if (disposed || this.disposing) return;
        this.disposing = disposing;
        try
        {
            if (disposing && !closed) { closed = true; OnFormClosed(new(CloseReason.None)); }
            disposed = true;
            NativeHostReleased();
            base.Dispose(disposing);
        }
        finally { this.disposing = false; }
    }
    public event EventHandler? Load, Shown, HandleCreated, Activated, Deactivate, Resize, ResizeBegin, ResizeEnd, TextChanged, FontChanged, SizeChanged, LocationChanged, VisibleChanged;
    public event DpiChangedEventHandler? DpiChanged;
    public event FormClosingEventHandler? FormClosing;
    public event FormClosedEventHandler? FormClosed;
    public event PaintEventHandler? Paint;
    internal void NativeHostCreated()
    {
        Volatile.Write(ref nativeHandle,NativeView is {} view?new System.Windows.Interop.WindowInteropHelper(view).Handle:IntPtr.Zero);
        OnHandleCreated(EventArgs.Empty);
    }
    internal void NativeHostReleased()=>Volatile.Write(ref nativeHandle,IntPtr.Zero);
    internal void NativeHostActivated() => Activated?.Invoke(this, EventArgs.Empty);
    internal void NativeHostDeactivated() => Deactivate?.Invoke(this, EventArgs.Empty);
    internal void NativeHostResized() { CacheNativeGeometry(); OnResize(EventArgs.Empty); OnSizeChanged(EventArgs.Empty); ClientSizeChanged?.Invoke(this,EventArgs.Empty); }
    internal void NativeHostMoved() { CacheNativeGeometry(); LocationChanged?.Invoke(this,EventArgs.Empty); }
    private void CacheNativeGeometry() { if(NativeBounds is { } bounds){size=bounds.Size;location=bounds.Location;}if(NativeView is { } view)windowState=(FormWindowState)(int)view.WindowState; }
    internal void NativeHostVisibilityChanged() => OnVisibleChanged(EventArgs.Empty);
    private string text = "";
    public string Text { get => text; set { if (text != value) { text = value; TextChanged?.Invoke(this, EventArgs.Empty); } } }
    private Font font = SystemFonts.MessageBoxFont!;
    public Font Font { get => font; set { font = value; FontChanged?.Invoke(this, EventArgs.Empty); } }
    public int DeviceDpi => (NativeView is { } view ? (int)Math.Round(System.Windows.Media.VisualTreeHelper.GetDpi(view).PixelsPerInchX) : NativeDesktopDpi());
    private static int NativeDesktopDpi() { try { return (int)GetDpiForSystem(); } catch { return 96; } }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    private Size size = new(1440, 880), minimumSize, maximumSize;
    private Point location;
    private Rectangle? NativeBounds
    {
        get
        {
            if (NativeView is not { } view) return null;
            var handle = new System.Windows.Interop.WindowInteropHelper(view).Handle;
            return handle != IntPtr.Zero && GetWindowRect(handle, out var bounds) ? Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom) : null;
        }
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { internal int Left,Top,Right,Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out NativeRect rectangle);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr handle, out NativeRect rectangle);
    public Size Size { get => NativeBounds?.Size ?? size; set { size=value; if (NativeView is { } view) { view.Width=value.Width*96d/DeviceDpi; view.Height=value.Height*96d/DeviceDpi; } } }
    public Size ClientSize
    {
        get
        {
            if (IsHandleCreated && GetClientRect(Handle, out var bounds)) return new(bounds.Right-bounds.Left,bounds.Bottom-bounds.Top);
            return Size;
        }
        set { var outer=Size;var client=ClientSize;Size=new(value.Width+outer.Width-client.Width,value.Height+outer.Height-client.Height); }
    }
    public Rectangle ClientRectangle => new(Point.Empty, ClientSize);
    public Rectangle DisplayRectangle => ClientRectangle;
    public Size MinimumSize { get => minimumSize; set { minimumSize = value; } }
    public Size MaximumSize { get => maximumSize; set { maximumSize = value; } }
    public Point Location { get => NativeBounds?.Location ?? location; set { location=value; if (NativeView is { } view) { view.Left=value.X*96d/DeviceDpi; view.Top=value.Y*96d/DeviceDpi; } } }
    public Rectangle Bounds { get => new(Location, Size); set { Location = value.Location; Size = value.Size; } }
    public int Width { get => Size.Width; set => Size = new(value, Height); }
    public int Height { get => Size.Height; set => Size = new(Width, value); }
    public int Left { get => Location.X; set => Location = new(value, Top); }
    public int Top { get => Location.Y; set => Location = new(Left, value); }
    public Point PointToScreen(Point point) { var scale = DeviceDpi / 96d; var p = NativeView!.PointToScreen(new(point.X / scale, point.Y / scale)); return new((int)p.X, (int)p.Y); }
    public Point PointToClient(Point point) { var scale = DeviceDpi / 96d; var p = NativeView!.PointFromScreen(new(point.X, point.Y)); return new((int)(p.X * scale), (int)(p.Y * scale)); }
    public Rectangle RectangleToScreen(Rectangle rectangle) => new(PointToScreen(rectangle.Location), rectangle.Size);
    public Form[] OwnedForms => [];
    public void DrawToBitmap(Bitmap bitmap, Rectangle bounds) => throw new InvalidOperationException("The window has no native rendering surface.");
    public void CenterToScreen() { }
    public Control? GetChildAtPoint(Point point) => null;
    public static Keys ModifierKeys => Control.ModifierKeys;
    public static Point MousePosition => Control.MousePosition;
    public static MouseButtons MouseButtons => Control.MouseButtons;
    // Presentation settings are ordinary values until a view is attached.
    private Color backColor, foreColor;
    public Color BackColor { get => backColor; set { if(backColor!=value){backColor = value;BackColorChanged?.Invoke(this,EventArgs.Empty);} } }
    public Color ForeColor { get => foreColor; set { if(foreColor!=value){foreColor = value;ForeColorChanged?.Invoke(this,EventArgs.Empty);} } }
    public AutoScaleMode AutoScaleMode { get => AutoScaleMode.None; set { } }
    public SizeF AutoScaleDimensions { get => new(96, 96); set { } }
    private FormBorderStyle formBorderStyle=FormBorderStyle.Sizable;
    private FormStartPosition startPosition=FormStartPosition.WindowsDefaultLocation;
    public FormBorderStyle FormBorderStyle { get => formBorderStyle; set { formBorderStyle=value; } }
    public FormStartPosition StartPosition { get => startPosition; set { startPosition=value; } }
    public Padding Padding { get => Padding.Empty; set { } }
    public DockStyle Dock { get => DockStyle.None; set { } }
    public bool TopLevel { get => true; set { } }
    private bool showInTaskbar=true;
    private FormWindowState windowState;
    public bool ShowInTaskbar { get => NativeView?.ShowInTaskbar ?? showInTaskbar; set { showInTaskbar=value;if (NativeView is { } view) view.ShowInTaskbar = value;} }
    public FormWindowState WindowState { get => (NativeView is { } view?(FormWindowState)(int)view.WindowState:windowState); set { windowState=value;if (NativeView is { } view) view.WindowState = (W.WindowState)(int)value;} }
    private Icon? icon;
    public Icon? Icon { get => icon; set { icon = value; } }
    public bool KeyPreview { get => true; set { } }
    private bool topMost;
    private double opacity = 1;
    public bool TopMost { get => NativeView?.Topmost ?? topMost; set { topMost = value; if (NativeView is { } view) view.Topmost = value; } }
    public double Opacity { get => NativeView?.Opacity ?? opacity; set { opacity = value; if (NativeView is { } view) view.Opacity = value; } }
    private bool enabled=true;
    public bool Enabled { get => NativeView?.IsEnabled ?? enabled; set { enabled=value;if (NativeView is { } view) view.IsEnabled=value;} }
    private object? tag;
    private string name="";
    public object? Tag { get=>tag;set { tag=value; } }
    public string Name { get=>name;set { name=value; } }
}
