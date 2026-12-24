namespace ScreenshotTranslationUiTester;

internal static class FreeTranslationProfiles
{
    internal const string GoogleId = "465553494f4e40008000000000000001";
    internal const string BingId = "465553494f4e40008000000000000002";
    internal static readonly string[] Ids = [GoogleId, BingId];
    internal static bool IsBuiltIn(string? id) => id is GoogleId or BingId;
    internal static bool IsFree(TranslationProviderKind kind) =>
        kind is TranslationProviderKind.GoogleTranslate or TranslationProviderKind.BingTranslator;
    internal static void RequireModelForReview(ApiSettings settings)
    {
        if (IsFree(settings.TranslationProviderKind))
            throw new InvalidOperationException(UiLanguage.Text("请为 AI 分析选择语言模型方案。"));
    }
    internal static string Name(string id) => id == GoogleId
        ? UiLanguage.Text("谷歌翻译（免费）") : UiLanguage.Text("必应翻译（免费）");
    internal static ApiSettings Create(string id)
    {
        if (!IsBuiltIn(id)) throw new ArgumentException(nameof(id));
        bool google = id == GoogleId;
        return new ApiSettings
        {
            TranslationProviderKind = google ? TranslationProviderKind.GoogleTranslate : TranslationProviderKind.BingTranslator,
            TranslationProvider = google ? "google-translate" : "bing-translator",
            ApiUrl = google ? "https://translate.googleapis.com" : "https://www.bing.com/translator",
            Model = google ? "Google Translate" : "Bing Translator",
            ProviderDisplayName = google ? "Google Translate" : "Bing Translator",
            AllowEmptyApiKey = true, ApiKey = "", RefusalModel = "", RefusalProfileId = ""
        };
    }

    internal static void Materialize(FusionState next, string? id)
    {
        if (id is null || !IsBuiltIn(id) || next.Profiles.ContainsKey(id)) return;
        next.Profiles[id] = Create(id);
        next.ProfileInfo[id] = new() { Name = Name(id), Origin = "Fusion" };
    }
}

internal sealed partial class FusionConfiguration
{
    internal IEnumerable<KeyValuePair<string, ApiSettings>> AvailableProfiles() =>
        State.Profiles.Where(p => !FreeTranslationProfiles.IsBuiltIn(p.Key)).Concat(
            FreeTranslationProfiles.Ids.Select(id => KeyValuePair.Create(id, FreeTranslationProfiles.Create(id))));
}
