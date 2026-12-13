namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private string _desktopStatus = "就绪";
    internal string DesktopStatus
    {
        get => _desktopStatus;
        set
        {
            if (_desktopStatus == value) return;
            _desktopStatus = value; ScreenshotWorkspace?.SetStatus(value); WpfStatusChanged?.Invoke();
        }
    }
}
