namespace ScreenshotTranslationUiTester;

// Engine detection is descriptive. Only a registered adapter path grants an
// action; a newly recognised engine must not inherit another engine's controls.
internal static class GameCapabilities
{
    internal static bool EmbeddedTranslation(GameInfo? game) => game is not null &&
        !(game.Engine=="Unity Mono" && ScenarioFilePatch.Handles(game)) &&
        (!OfflineTranslationCapabilities.TracksMainResource(game.Engine)||OfflineTranslationCapabilities.Inspect(game).SupportsEmbeddedAsset) &&
        (game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz" or "renpy" ||
         game.Support == SupportLevel.Candidate && EmbeddedGameAdapters.Handles(game));

    internal static string TranslationSummary(GameInfo game, bool embedded, OfflineTranslationCapability resource,string target)
    {
        if(!embedded&&game.NeedsGalComponent)
            return UiLanguage.Text(GalRuntime.ComponentNotice)+"\n"+UiLanguage.Text(resource.Reason);
        if(embedded&&GalRuntime.Handles(game.AdapterId))
            return UiLanguage.Text(GalRuntime.Notice)+"\n"+UiLanguage.Text(resource.Reason);
        string play=UiLanguage.Text(ScenarioFilePatch.Hint(game)??(embedded && game.AdapterId=="visionaire" && resource.Format=="VIS3" ? resource.OfflineUse : embedded ? "游戏内可以显示已有译文，也可以边玩边翻。" : "没有可用的内嵌组件，游玩时可用屏幕翻译。"));
        string offline=game.Details is KiriScenario.SignatureNotice or ArtemisScenario.AstNotice or ArtemisScenario.LayoutNotice
            ? UiLanguage.Text(resource.Reason) : resource.CanRead ? UiLanguage.Text("可以离线读取原文并提前翻译。") : UiLanguage.Text(resource.Reason);
        var fontSupport=GameFontCapabilities.ForGame(game);
        string font=UiLanguage.Text(!string.IsNullOrWhiteSpace(fontSupport.Limitation)?fontSupport.Limitation:
            fontSupport.Custom?"可以更换游戏内字体。":"当前接入方式不能更换游戏内字体。");
        string detail=UiLanguage.Text(embedded?"有语言包或画面文字可核对时，可以提前补译。人名开关作用于已识别的人物；名字框需要游戏提供说话人。":
            resource.CanRead?"可以补译已读到的原文并导出。名字框和正文的显示由游戏控制。":"没有可补译的原文目录，也无法更换游戏名字框中的人名。");
        var language=new GameSourceLanguageTracker(game.ExePath);
        string last=language.LastDeclared && language.Locale.Length>0
            ?UiLanguage.FormatTemplate("上次由游戏确认的文字语言为 {0}。",language.Locale):"";
        string native=GameNativeLocalization.FindForPage(game.ExePath,target);
        return string.Join("\n",new[]{play,offline,detail,font,last,native.Length==0?"":(GameNativeLocalization.FullTranslation(game.ExePath)||language.LastDeclared&&GameNativeLocalization.Locale(language.Locale)!=GameNativeLocalization.Locale(target))?UiLanguage.FormatTemplate("游戏自带 {0}，当前按正常范围翻译。语言文件为 {1}。",target,native):GameNativeLocalization.Notice(target)}.Where(t=>t.Length>0));
    }

    internal static bool TranslationToggleKey(GameInfo? game) => false;

    // These adapters have an authenticated host connection that can remain idle
    // until translation or modification is explicitly enabled.
    internal static bool DormantTranslationRuntime(GameInfo? game) => game is not null && EmbeddedTranslation(game)
        && (!EmbeddedGameAdapters.Handles(game) || EmbeddedGameAdapters.Options(game).SupportsDormantHost);

    internal static bool DefaultTranslationLaunch(GameInfo? game, bool requested)
        => requested && EmbeddedTranslation(game);
}

public sealed partial class MainForm
{
    private bool GameTranslationReady(GameInfo? game)
        => _fusion is not null && GameTranslationReady(_fusion, UiSettings, game);

    // Shared with guarded verification; this is the same readiness check used by the visible launch controls.
    internal static bool GameTranslationReady(FusionConfiguration? configuration, ApiSettings basis, GameInfo? game)
    {
        if (game is null || configuration is null) return false;
        try
        {
            var settings=configuration.GameSettings(basis,game.ExePath);
            return FusionConfiguration.Missing(settings).Count==0||
                MixedGameTranslation.Current(MixedGameTranslation.Read(game.ExePath),settings)!=null;
        }
        catch (InvalidOperationException) { return false; }
        catch (KeyNotFoundException) { return false; }
        catch (IOException) { return false; }
        catch (System.Text.Json.JsonException) { return false; }
    }
}

