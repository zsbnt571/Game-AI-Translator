using System.Drawing.Drawing2D;

namespace ScreenshotTranslationUiTester;

internal enum ScreenshotPaneView { OriginalImage, TranslatedImage, SourceText, TranslatedText }
internal enum ScreenshotPaneFitMode { Window, Width, Manual }

// FontSize is in 96-DPI logical pixels; Zoom is relative to fit-to-window.
// Pan is an additional image translation when native scrolling reaches an edge.
internal sealed record ScreenshotPaneViewState(
    ScreenshotPaneView View = ScreenshotPaneView.OriginalImage,
    int FontSize = 16,
    ScreenshotPaneFitMode FitMode = ScreenshotPaneFitMode.Window,
    float Zoom = 1,
    int ScrollX = 0,
    int ScrollY = 0,
    int PanX = 0,
    int PanY = 0);

internal static class ScreenshotPaneLabels
{
    internal static string ViewTitle(ScreenshotPaneView value) => value switch
    {
        ScreenshotPaneView.OriginalImage => "原图", ScreenshotPaneView.TranslatedImage => "译图",
        ScreenshotPaneView.SourceText => "原文", _ => "译文"
    };
}
