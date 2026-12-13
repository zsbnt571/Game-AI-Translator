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
        var page = new C.StackPanel { Margin = new W.Thickness(24), MaxWidth = 1160 };
        var text = NativeDialogControls.Text(UiLanguage.Text("AI 工具暂未开放"), 20);
        text.FontWeight = W.FontWeights.SemiBold;
        var frame = new C.Border { Child = text, Padding = new(20), CornerRadius = new(8), BorderThickness = new(1) };
        frame.SetResourceReference(C.Border.BackgroundProperty, "Fusion.Secondary");
        frame.SetResourceReference(C.Border.BorderBrushProperty, "Fusion.Border");
        page.Children.Add(frame);
        return page;
    }
}
