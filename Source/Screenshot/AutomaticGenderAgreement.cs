using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// This optional request aid reads only the CURRENT original item. It never
// creates a character profile, combines items, changes a cache identity, or
// modifies source text. The provider entry point calls it after cache lookup.
internal static class AutomaticGenderAgreement
{
    internal static bool Applies(ApiSettings settings) => false;
    internal static bool HasCurrentEvidence(string source) => false;
    internal static bool BlocksInheritedEvidence(string source) => false;
    internal static ApiSettings Attach(ApiSettings settings,IReadOnlyDictionary<string,string>? originals) => settings;
}
