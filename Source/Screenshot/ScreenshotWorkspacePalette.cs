namespace ScreenshotTranslationUiTester;

// Local screenshot-page styling. Shared game-library controls keep their own theme.
internal static class ScreenshotWorkspaceStyle
{
    private static readonly ThemePalette Day = new(
        Color.FromArgb(245,248,252), Color.White, Color.FromArgb(234,240,246),
        Color.FromArgb(40,65,83), Color.FromArgb(99,127,155),
        Color.FromArgb(45,118,221), Color.FromArgb(217,228,241));
    internal static ThemePalette Palette => UiTheme.Current.Main.GetBrightness() >= .5f ? Day : UiTheme.Current;
}
