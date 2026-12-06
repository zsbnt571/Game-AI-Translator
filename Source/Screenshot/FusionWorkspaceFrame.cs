using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private bool _workspaceResizing;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SuppressNativeWorkspaceFrame();
    }

    private void SuppressNativeWorkspaceFrame()
    {
        // WS_THICKFRAME keeps resize/taskbar semantics, but Fusion owns all
        // visible frame pixels, including the active and inactive states.
        int disabled=1; // DWMNCRP_DISABLED
        DwmSetWindowAttribute(Handle,2,ref disabled,sizeof(int));
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
}
