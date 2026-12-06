namespace ScreenshotTranslationUiTester;

public abstract partial class DesktopApplicationController
{
    public event EventHandler? GotFocus, LostFocus, BackColorChanged, ForeColorChanged, CursorChanged, ClientSizeChanged;
    public event LayoutEventHandler? Layout;
    public event KeyEventHandler? KeyDown;
    public event MouseEventHandler? MouseDown, MouseMove, MouseUp, MouseDoubleClick, MouseWheel;
    public event InvalidateEventHandler? Invalidated;
    protected virtual bool ShowWithoutActivation => false;
    protected virtual void OnActivated(EventArgs e) => Activated?.Invoke(this,e);
    protected virtual void OnDeactivate(EventArgs e) => Deactivate?.Invoke(this,e);
    protected virtual void OnGotFocus(EventArgs e) => GotFocus?.Invoke(this,e);
    protected virtual void OnLostFocus(EventArgs e) => LostFocus?.Invoke(this,e);
    protected virtual void OnLayout(LayoutEventArgs e) => Layout?.Invoke(this,e);
    protected virtual void OnKeyDown(KeyEventArgs e) => KeyDown?.Invoke(this,e);
    protected virtual void OnMouseDown(MouseEventArgs e) => MouseDown?.Invoke(this,e);
    protected virtual void OnMouseMove(MouseEventArgs e) => MouseMove?.Invoke(this,e);
    protected virtual void OnMouseUp(MouseEventArgs e) => MouseUp?.Invoke(this,e);
    protected virtual void OnMouseDoubleClick(MouseEventArgs e) => MouseDoubleClick?.Invoke(this,e);
    protected virtual void OnMouseWheel(MouseEventArgs e) => MouseWheel?.Invoke(this,e);
    protected virtual bool ProcessDialogKey(Keys key) => false;
    protected virtual void SetVisibleCore(bool value) { if(value)Show();else Hide(); }
    protected void SetStyle(ControlStyles style,bool enabled){ }
    protected void UpdateStyles(){ }
    public void SetBounds(int x,int y,int width,int height)=>Bounds=new(x,y,width,height);
    public void Invalidate(Rectangle rectangle) { NativeView?.InvalidateVisual();Invalidated?.Invoke(this,new(rectangle)); }
    public void Invalidate(Region region) { Invalidate(); }
    public Rectangle RestoreBounds
    {
        get
        {
            if(NativeView is { RestoreBounds: var r }&&!r.IsEmpty&&double.IsFinite(r.X))return new((int)Math.Round(r.X*DeviceDpi/96d),(int)Math.Round(r.Y*DeviceDpi/96d),(int)Math.Round(r.Width*DeviceDpi/96d),(int)Math.Round(r.Height*DeviceDpi/96d));
            return Bounds;
        }
    }
    private Cursor cursor=Cursors.Default;
    public Cursor Cursor { get=>cursor;set { if(cursor!=value){cursor=value;CursorChanged?.Invoke(this,EventArgs.Empty);} } }
    private DialogResult dialogResult;
    public DialogResult DialogResult { get=>dialogResult;set { dialogResult=value; } }
    private IButtonControl? acceptButton,cancelButton;
    public IButtonControl? AcceptButton { get=>acceptButton;set { acceptButton=value; } }
    public IButtonControl? CancelButton { get=>cancelButton;set { cancelButton=value; } }
    public Form? Owner { get=>null;set { } }
    public bool Modal=>NativeView is WpfFormWindow { ModalView:true };
    public bool Capture { get=>NativeView?.IsMouseCaptured??false;set { if(NativeView is { } view){if(value)view.CaptureMouse();else view.ReleaseMouseCapture();} } }
    public bool ShowIcon { get=>true;set { } }
    public bool MaximizeBox { get=>true;set { } }
    public bool MinimizeBox { get=>true;set { } }
    public Color TransparencyKey { get=>Color.Empty;set { } }
    protected bool DoubleBuffered { get=>true;set { } }
}
