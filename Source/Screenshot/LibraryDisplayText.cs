namespace ScreenshotTranslationUiTester;

// Captions belong to the view. Preserve raw engine keys for grouping, navigation,
// detection and storage. The identically named OCR status has a different meaning.
internal static class LibraryDisplayText
{
    internal static string Engine(string name) => !UiLanguage.IsTranslated ? name : name switch
    {
        "待识别" => UiLanguage.Text("游戏库引擎待识别"),
        "未知引擎" => UiLanguage.Text("游戏库未知引擎"),
        "待重新定位" => UiLanguage.Text("游戏库待重新定位"),
        "辅助工具" => UiLanguage.Text(name),
        _ => name
    };

    // Use the same concise, library-specific label in both views.
    internal static string CompactEngine(string name) => Engine(name);

    internal static string Navigation(string name, string text, bool compact = true) =>
        text.StartsWith(name, StringComparison.Ordinal)
            ? (compact ? CompactEngine(name) : Engine(name)) + text[name.Length..] : text;
}
