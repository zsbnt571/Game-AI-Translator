namespace ScreenshotTranslationUiTester;

internal static class ToastNotifier
{
    public static void Show(string message)
    {
NativeToast.Show(message);    }
}
