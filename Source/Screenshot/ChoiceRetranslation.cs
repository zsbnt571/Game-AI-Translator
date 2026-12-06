namespace ScreenshotTranslationUiTester;

internal sealed record ChoiceRetranslation(string Exe,string SettingsIdentity,ExperimentalRpgCatalog.Result Catalog,
    IReadOnlySet<string> Hashes,int Count,string Estimate)
{
    internal string Summary=>UiLanguage.FormatTemplate("有 {0} 组选项可按上下文重翻，预计花费 {1}。",Count,Estimate);

    internal static ChoiceRetranslation? Read(GameInfo game,ApiSettings settings,CancellationToken token)
    {
        if(!GameChoiceGroup.SendsPrevious(settings)||!OfflineTranslationCapabilities.Inspect(game).CanRead)return null;
        var catalog=CatalogTranslationPreparation.ReadCatalog(game,settings,token);
        var syntax=CatalogTranslationPreparation.Syntax(game.Engine);
        var groups=GameChoiceGroup.FromCatalog(catalog.SourceCatalog?.Origins??[],GameChoiceGroup.SendsPrevious(settings));
        if(groups.Count==0)return null;
        var doc=TranslationWorkspaceStore.For(game.ExePath,settings).Snapshot();
        var originals=RpgTranslationCache.EffectiveForLocale(game.ExePath,settings,syntax,activeSourceLocale:catalog.SourceCatalog?.ConfiguredSourceLocale);
        var prepared=GameDialogueContextCache.Load(CatalogTranslationPreparation.PathFor(game.ExePath,settings)+".choice-context-v1.json");
        var current=GameDialogueContextCache.Load(RpgTranslationCache.LoadLocal(game.ExePath,settings,TranslationCacheScope.Native).Path+".dialogue-context-v1.json");
        var missing=new HashSet<string>(StringComparer.Ordinal);var affected=new List<GameChoiceGroup>();
        foreach(var group in groups.Values.Distinct())
        {
            token.ThrowIfCancellationRequested();
            if(group.Context(true) is not {} context)continue;
            var options=group.Options.Where(t=>groups.GetValueOrDefault(t)==group&&originals.ContainsKey(t)&&
                TranslationWorkspaceStore.Manual(doc,t,syntax) is null&&!prepared.TryGet(t,context,settings,doc.Terms,out _,syntax)
                &&!current.TryGet(t,context,settings,doc.Terms,out _,syntax)).ToArray();
            if(options.Length==0)continue;
            affected.Add(group);foreach(string t in options)missing.Add(CatalogPersistence182.Hash(t));
        }
        if(missing.Count==0)return null;
        string price=FreeTranslationProfiles.IsFree(settings.TranslationProviderKind)?UiLanguage.Text("免费"):
            TranslationCostEstimate.ChoiceCost(settings,affected) is {} amount?"USD "+amount.ToString("0.000000"):UiLanguage.Text("无法估算");
        return new(game.ExePath,FusionConfiguration.EditIdentity(settings),catalog,missing,affected.Count,price);
    }
}
