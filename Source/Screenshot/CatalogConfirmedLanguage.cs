namespace ScreenshotTranslationUiTester;

internal static class CatalogConfirmedLanguage
{
    // Only apply a confirmed locale to rows explicitly attributed to a resource branch.
    internal static string Sole(RpgTextCatalogResult? catalog)
    {
        if(catalog is null)return "";
        if(catalog.ConfiguredSourceLocale.Length>0)return GameSourceLanguageTracker.CanonicalLocale(catalog.ConfiguredSourceLocale);
        if(catalog.SoleCatalogLocale.Length>0)return GameSourceLanguageTracker.CanonicalLocale(catalog.SoleCatalogLocale);
        if(!catalog.ReadCompleted || catalog.AvailableLanguages.Length==0)return "";
        var locales=catalog.AvailableLanguages.Concat(catalog.LanguageBranches.Select(b=>b.Language))
            .Select(GameSourceLanguageTracker.CanonicalLocale).Distinct(StringComparer.Ordinal).ToArray();
        return locales.Length==1 ? locales[0] : "";
    }

    internal static string Manual(string? exe) => string.IsNullOrEmpty(exe) ? "" :
        CatalogPersistence182.Read<string>(Path.Combine(TranslationRoute.DataRoot(exe),"confirmed-resource-language.json")) ?? "";

    internal static void Confirm(string exe,string locale)
    {
        string value=GameSourceLanguageTracker.CanonicalLocale(locale);
        if(value.Length==0)throw new ArgumentException(nameof(locale));
        CatalogPersistence182.Write(Path.Combine(TranslationRoute.DataRoot(exe),"confirmed-resource-language.json"),value);
    }
}
