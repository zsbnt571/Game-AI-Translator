using W = System.Windows;
using C = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

// The same editor can live in the game detail sheet or in its original standalone window.
internal class WpfDetailTool : C.ContentControl, IDisposable
{
    protected readonly IWin32Window DialogOwner;
    protected readonly Action Dismiss;
    protected bool IsDisposed { get; private set; }
    protected event Action? Released;
    internal virtual bool RetainWork => false;
    internal virtual bool CanClose() => true;

    private readonly IDisposable? childLifetime;

    internal WpfDetailTool(IWin32Window owner, Action dismiss, IDisposable? childLifetime=null)
    {
        DialogOwner=owner; Dismiss=dismiss; this.childLifetime=childLifetime;
        HorizontalContentAlignment=W.HorizontalAlignment.Stretch;
        VerticalContentAlignment=W.VerticalAlignment.Stretch;
        Loaded+=(_,_)=>WpfUiLanguage.Dialog(this);
        UiLanguage.LanguageChanged+=LanguageChanged;
    }
    private void LanguageChanged(object? sender,EventArgs e) => WpfUiLanguage.Dialog(this);
    public void Dispose()
    {
        if(IsDisposed)return;
        IsDisposed=true;
        UiLanguage.LanguageChanged-=LanguageChanged;
        Released?.Invoke(); Released=null;
        if(childLifetime is not null)childLifetime.Dispose();
        else if(Content is IDisposable child)child.Dispose();
    }
}

internal class NativeDetailToolWindow : NativeDialogWindow
{
    protected NativeDetailToolWindow(string title,double width,double height):base(title,width,height) { }
    protected void Host(WpfDetailTool tool)
    {
        Content=tool;
        Closing+=(_,e)=>{if(!e.Cancel)e.Cancel=!tool.CanClose();};
        Closed+=(_,_)=>tool.Dispose();
    }
}
