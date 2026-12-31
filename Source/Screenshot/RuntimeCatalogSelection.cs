namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    // A queued selection can outlive a game. Do not accept another game's
    // history or a later session after a restart as evidence for this job.
    internal string[] VisibleForSelection(string path,ApiSettings settings) =>
        Enabled&&!closing&&StringComparer.OrdinalIgnoreCase.Equals(exe,path)
            ? RecentRuntimeSources(settings) : [];
}

internal static class RuntimeCatalogSelection
{
    // The normal scan, estimates, export and all-text preparation never call
    // this to enlarge their input. These are candidates for an explicit pick.
    internal static string[] Additional(ExperimentalRpgCatalog.Result catalog,ApiSettings settings,
        IReadOnlyCollection<string>? witnessed,TranslationWorkspaceStore store,CancellationToken token)
    {
        if(witnessed is not {Count:>0})return [];
        var syntax=CatalogTranslationPreparation.Syntax(catalog.Engine);
        var candidates=witnessed.Take(256).Where(s=>!string.IsNullOrWhiteSpace(s)&&s.Length<=6000&&!s.Contains('\0'))
            .ToHashSet(StringComparer.Ordinal);
        // The regular reader owns every declared entry, language branch and
        // intentional exclusion, even when it omitted it from the active list.
        foreach(var entry in catalog.Entries)
        {
            token.ThrowIfCancellationRequested();
            candidates.Remove(entry.Text);
            if(candidates.Count==0)return [];
        }
        if(catalog.SourceCatalog is {} source)
        {
            foreach(var branch in source.LanguageBranches)
            {
                token.ThrowIfCancellationRequested();
                candidates.Remove(branch.Source);
                if(candidates.Count==0)return [];
            }
            if(source.SkippedSourceTexts is {} filtered)candidates.ExceptWith(filtered);
        }
        candidates.ExceptWith(store.UserSkippedSources());
        candidates.ExceptWith(store.Snapshot().Manual.Keys);
        return candidates.Where(s=>RpgTranslationText.HasTranslatableText(s,syntax)&&
            !GameResourcePath.IsFile(s)&&!GameResourcePath.IsProgram(s)&&
            TranslationLanguagePolicy.ShouldTranslate(s,settings)&&!GameBrandNames.Keep(s,settings))
            .ToArray();
    }
}
