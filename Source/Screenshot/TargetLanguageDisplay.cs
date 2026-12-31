namespace ScreenshotTranslationUiTester;

public static class TargetLanguageDisplay
{
    internal static readonly IReadOnlyList<(string Display, string Code, string Label)> Languages =
        Array.AsReadOnly<(string Display, string Code, string Label)>(
        [
            ("中文", "zh-CN", "中文"),
            ("繁體中文", "zh-TW", "繁体中文"),
            ("English", "en", "英语"),
            ("日本語", "ja", "日语"),
            ("한국어", "ko", "韩语"),
            ("Español", "es", "西班牙语"),
            ("Français", "fr", "法语"),
            ("Deutsch", "de", "德语"),
            ("Русский", "ru", "俄语"),
            ("Polski", "pl", "波兰语"),
            ("Português (Brasil)", "pt-BR", "葡萄牙语（巴西）"),
        ]);
    internal static readonly IReadOnlyList<string> Codes = Array.AsReadOnly(Languages.Select(x => x.Code).ToArray());
    public static IReadOnlyList<string> DisplayNames => Languages.Select(x => x.Display).ToArray();

    // Source detection uses the family "pt". Keep the Brazilian region in
    // translation profiles, package IDs, requests and saved translation files.
    internal static bool IsBrazilianPortuguese(string? value) => value?.Trim().Replace('_','-').ToLowerInvariant() is
        "pt" or "pt-br" or "portuguese" or "português" or "portuguese (brazil)" or "brazilian portuguese" or
        "português (brasil)" or "português brasileiro" or "葡萄牙语" or "葡萄牙语（巴西）";

    public static string DisplayFromCode(string? value)
    {
        if (IsBrazilianPortuguese(value)) return "Português (Brasil)";
        var normalized = (value ?? "").Trim();
        var match = Languages.FirstOrDefault(x =>
            string.Equals(x.Code, normalized, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(match.Display)) return match.Display;
        return normalized.ToLowerInvariant() switch
        {
            "simplified chinese" => "中文",
            "traditional chinese" => "繁體中文",
            "english" => "English",
            "japanese" => "日本語",
            "korean" => "한국어",
            "spanish" => "Español",
            "french" => "Français",
            "german" => "Deutsch",
            "pl-pl" or "polish" or "polski" or "波兰语" => "Polski",
            "ru-ru" or "russian" or "русский" or "俄语" => "Русский",
            _ => normalized.Length==0 ? "中文" : normalized
        };
    }

    public static string CodeFromDisplay(string? display)
    {
        if (IsBrazilianPortuguese(display)) return "pt-BR";
        var normalized = (display ?? "").Trim();
        var match = Languages.FirstOrDefault(x =>
            string.Equals(x.Display, normalized, StringComparison.Ordinal));
        if (!string.IsNullOrEmpty(match.Code)) return match.Code;
        var byCode = Languages.FirstOrDefault(x =>
            string.Equals(x.Code, normalized, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(byCode.Code)) return byCode.Code;
        if(normalized.ToLowerInvariant() is "pl-pl" or "polish" or "polski" or "波兰语")return "pl";
        return normalized.ToLowerInvariant() is "ru-ru" or "russian" or "русский" or "俄语" ? "ru" : (normalized.Length==0 ? "zh-CN" : normalized);
    }
}

public static class UiTargetLanguageDisplay
{
    internal static string LocalizedName(string? code) => UiLanguage.Text(DisplayFromCode(code));
    // Resource menus can include a generic Portuguese source and a Brazilian
    // target at the same time. The selected value is always the original code.
    internal static string[] ResourceChoices(string[] codes, string preferred, bool original)
    {
        static string Name(string code) => code.Equals("pt", StringComparison.OrdinalIgnoreCase)
            ? UiLanguage.Text("葡萄牙语") : LocalizedName(code);
        string automatic = UiLanguage.Text(original ? "游戏原始语言" : "自动选择资源语言");
        if (codes.Contains(preferred, StringComparer.OrdinalIgnoreCase))
            automatic += " · " + Name(preferred);
        string Label(string code)
        {
            string name = Name(code);
            return UiLanguage.Text("游戏文本语言") + " · " +
                (name.Equals(code, StringComparison.OrdinalIgnoreCase) ? code : name + " (" + code + ")");
        }
        return [automatic, .. codes.Select(Label)];
    }

    public static IReadOnlyList<string> DisplayNames => TargetLanguageDisplay.Languages.Select(x => x.Label).ToArray();

    public static string DisplayFromCode(string? value)
    {
        string name = TargetLanguageDisplay.DisplayFromCode(value);
        return TargetLanguageDisplay.Languages.FirstOrDefault(x => x.Display == name).Label ?? name;
    }

    public static string CodeFromDisplay(string? display)
    {
        string label = (display ?? "").Trim();
        return TargetLanguageDisplay.Languages.FirstOrDefault(x => x.Label == label).Code
            ?? TargetLanguageDisplay.CodeFromDisplay(label);
    }
}
