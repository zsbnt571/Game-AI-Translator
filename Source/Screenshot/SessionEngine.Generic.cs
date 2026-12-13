namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private bool UsesGeneric => options.Syntax == EmbeddedTextSyntax.Generic;

    private readonly DisplayLineEndingAliases lineAliases=new();
    private readonly DisplayTemplateAliases displayTemplates=new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> derivedDisplaySources=new(StringComparer.Ordinal);
    private int displayTemplateRevision;
    private bool UsesDisplayTemplates=>UsesGeneric&&!options.CatalogBoundOnly;
    private sealed record ManualDisplayAliases(long Revision,Dictionary<string,string> Boundary,DisplayLineEndingAliases Lines);
    private ManualDisplayAliases manualAliases=new(-1,new(StringComparer.Ordinal),new());
    private ManualDisplayAliases IndexManual(TranslationWorkspaceStore.Document document)
    {
        var lines=new DisplayLineEndingAliases();
        if(UsesGeneric)
            foreach(string source in document.Manual.Keys)lines.Add(source);
        return new(document.Revision,options.DisplayBoundaryWhitespace?DisplayBoundaryAliases.Index(document.Manual.Keys):new(StringComparer.Ordinal),lines);
    }

    private string FindGenericLines(string source, TranslationWorkspaceStore.Document document, string text)
    {
        if(text.Length==0&&UsesGeneric&&lineAliases.TryGet(source,
            original=>cache.TryGetValue(original,out var value)&&nativeGlossary.Matches(original,value,document.Terms)?value:null,out var lines)
            &&TranslationWorkspaceStore.Valid(source,lines,options.Syntax,options.CatalogBoundOnly))text=lines;
        return text;
    }

    private IEnumerable<string> ExpandGenericEdits(IEnumerable<string> manualChanges, IEnumerable<string> catalog, IEnumerable<string> observed, IEnumerable<string> aheadObserved)
    {
        if(UsesGeneric)
        {
            var keys=manualChanges.Select(DisplayLineEndingAliases.Key).ToHashSet(StringComparer.Ordinal);
            manualChanges=manualChanges.Concat(catalog.Concat(observed).Concat(aheadObserved).Where(source=>keys.Contains(DisplayLineEndingAliases.Key(source))));
            if(UsesDisplayTemplates)manualChanges=manualChanges.Concat(observed).Concat(aheadObserved);
        }
        return manualChanges;
    }

    private sealed partial class SessionLoop
    {
        private void RefreshDisplayTemplates(int currentDisplayTemplateRevision, Dictionary<string,string> updates)
        {
            if(session.UsesDisplayTemplates&&currentDisplayTemplateRevision!=deliveredDisplayTemplateRevision)
            {
                var templateDocument=session.EffectiveWorkspace();
                foreach(string source in observed.Concat(aheadObserved).Distinct(StringComparer.Ordinal))
                    if(MayTranslate(source))
                    {
                        if(session.TryNative(source,out var updated,templateDocument))updates[source]=updated;
                        else if(session.derivedDisplaySources.TryRemove(source,out _))
                        {updates[source]=source;visible.Enqueue(source);}
                    }
                deliveredDisplayTemplateRevision=currentDisplayTemplateRevision;
            }
        }
    }
}
