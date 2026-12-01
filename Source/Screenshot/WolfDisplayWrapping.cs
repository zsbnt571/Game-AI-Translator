using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class WolfDisplayWrapping
{
    internal static string Fit(string source, string translated) =>
        TranslationLineLayout.Fit(source, translated, EmbeddedTextSyntax.Wolf);
}
