namespace ScreenshotTranslationUiTester;

internal enum AppDialogKind { Information, Warning, Error, Confirmation, DestructiveConfirmation }

internal static class AppDialog
{
    internal static DialogResult Show(IWin32Window? owner, string title, string message, AppDialogKind kind = AppDialogKind.Information, string? details = null, string? actionLabel = null)
    {
        using var dialog = new NativeMessageDialog(title, message, kind, details, actionLabel);
        return dialog.ShowDialog(owner);
    }
    internal static string UserFacingError(Exception ex)=>ex switch
    {
        VisionRuntimeMissingException missing=>missing.UserMessage,
        UnauthorizedAccessException=>"没有访问所需文件或目录的权限。请检查安装位置和安全软件设置。",
        FileNotFoundException or DirectoryNotFoundException=>"所需的本地组件或文件缺失。请打开模型与运行环境管理进行修复。",
        TimeoutException or TaskCanceledException=>"操作超时。请检查本地运行环境或网络连接后重试。",
        HttpRequestException=>"无法连接翻译服务。请检查网络、Base URL 和 Provider 设置。",
        _=>"操作失败。可查看技术详情或诊断日志。"
    };
}

internal static class ModalSafety
{
    private static bool IsTopMost(IWin32Window? window) => window switch { DesktopApplicationController native=>native.TopMost, Form form=>form.TopMost, _=>false };
    private static void SetTopMost(IWin32Window? window, bool value) { if(window is DesktopApplicationController native)native.TopMost=value;else if(window is Form form)form.TopMost=value; }
    private static bool Alive(IWin32Window? window)=>window switch { DesktopApplicationController native=>!native.IsDisposed&&!native.Disposing, Form form=>!form.IsDisposed&&!form.Disposing, _=>false };
    internal static DialogResult Show(IWin32Window? owner, Form dialog)
    {
        UiLanguage.BindTree(dialog);
        var ownerForm=owner;
        var wasTopMost=ownerForm is not null && IsTopMost(ownerForm);
        try
        {
            if(wasTopMost)SetTopMost(ownerForm!,false);
            SetTopMost(dialog,wasTopMost);
            return owner is null?dialog.ShowDialog():dialog.ShowDialog(owner);
        }
        finally
        {
            if(Alive(ownerForm))SetTopMost(ownerForm,wasTopMost);
        }
    }

    internal static DialogResult Show(IWin32Window? owner, DesktopForm dialog)
    {
        var topmost=IsTopMost(owner);
        try { if(topmost)SetTopMost(owner,false);dialog.TopMost=topmost;return dialog.ShowDialog(owner); }
        finally { if(Alive(owner))SetTopMost(owner,topmost); }
    }

    internal static T Run<T>(IWin32Window owner, Func<T> show)
    {
        var wasTopMost=IsTopMost(owner);
        try{if(wasTopMost)SetTopMost(owner,false);return show();}
        finally{if(Alive(owner))SetTopMost(owner,wasTopMost);}
    }
}

internal sealed class VisionRuntimeMissingException(string userMessage,string technicalDetail,string missingPath):FileNotFoundException(technicalDetail,missingPath)
{ internal string UserMessage{get;}=userMessage; internal string TechnicalDetail{get;}=technicalDetail; }
