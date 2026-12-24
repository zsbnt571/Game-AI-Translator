namespace ScreenshotTranslationUiTester;

internal enum EmbeddedTextSyntax { Rpg, Renpy, Generic, Yukar, Wolf, Resource }
internal enum TranslationCacheScope { Native, Screen }

// The scheduler owns translation, priority and cache. Engine adapters only supply
// a text catalogue and a reversible display bridge; they never receive API keys.
internal sealed record EmbeddedTranslationOptions(
    EmbeddedTextSyntax Syntax,
    bool RemoteCatalog,
    Func<CancellationToken,Task<RpgTextCatalogResult>>? DesktopCatalog = null,
    int ForegroundBatchSize = 8,
    bool CatalogBoundOnly = false,
    Func<ApiSettings,CancellationToken,Task<RpgTextCatalogResult>>? ConfiguredDesktopCatalog = null,
    bool StartupCache = false)
{
    internal string Adapter {get;init;}="";
    internal TranslationCacheScope CacheScope { get; init; } = TranslationCacheScope.Native;
    internal bool SupportsDormantHost { get; init; } = true;
    internal bool DisplayBoundaryWhitespace { get; init; }
    internal bool RemoteActiveSources { get; init; }
    internal EditionPlayback? EditionPlayback { get; init; }
    internal Func<CancellationToken,Task<RpgTextCatalogResult>>? SupplementalDesktopCatalog { get; init; }
    internal static EmbeddedTranslationOptions ForLegacy(string exe)
        => RenpyGameAdapter.Detect(exe) is not null
            ? new(EmbeddedTextSyntax.Renpy,true,StartupCache:true){Adapter="renpy"}
            : new(EmbeddedTextSyntax.Rpg,false,ForegroundBatchSize:1,StartupCache:true,
                ConfiguredDesktopCatalog:(settings,token)=>Task.Run(()=>RpgTextCatalog.Read(exe,token,settings.SourceLanguage,preferredLanguage:settings.CatalogLanguageHint),token)){Adapter="rpg-maker-mv"};
}
