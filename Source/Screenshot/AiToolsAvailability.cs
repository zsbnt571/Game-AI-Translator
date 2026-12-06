using W = System.Windows;
using C = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal static class AiToolsAvailability
{
#if FUSION_AI_TOOLS
    internal static bool Enabled=>true;
#else
    internal static bool Enabled=>false;
#endif
    internal static C.StackPanel Preview(bool _)
    {
        var page = new C.StackPanel { Margin = new W.Thickness(20) };
        page.Children.Add(NativeDialogControls.Text(UiLanguage.Text("AI 工具暂未开放"), 20));
        return page;
    }
}
