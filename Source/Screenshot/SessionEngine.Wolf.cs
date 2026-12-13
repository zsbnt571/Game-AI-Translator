namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private readonly WolfDisplayTemplates wolfTemplates=new();
    private int wolfTemplateRevision;
    private readonly object wolfManualGate=new();
    private long wolfManualRevision=-1;
    private void RegisterWolfManualTemplates(TranslationWorkspaceStore.Document document)
    {
        if(options.Syntax!=EmbeddedTextSyntax.Wolf||System.Threading.Volatile.Read(ref wolfManualRevision)==document.Revision)return;
        lock(wolfManualGate)
        {
            if(wolfManualRevision==document.Revision)return;
            foreach(var pair in document.Manual)
                if(TranslationWorkspaceStore.Valid(pair.Key,pair.Value,EmbeddedTextSyntax.Wolf))wolfTemplates.Register(pair.Key);
            System.Threading.Volatile.Write(ref wolfManualRevision,document.Revision);
        }
    }

    private string WrapNativeText(string source,string text) => UsesWolf ? WolfDisplayWrapping.Fit(source,text) : text;

    private bool UsesWolf => options.Syntax == EmbeddedTextSyntax.Wolf;

    private void IndexWolfTemplate(string source)
    {
        if(UsesWolf&&(source.Contains('\\')||WolfLanguageBranches.IsTemplate(source)||ClockDisplayTemplate.TrySource(source.Trim(),out _)))
        {wolfTemplates.Register(source);System.Threading.Interlocked.Increment(ref wolfTemplateRevision);}
    }

    private string FindWolfText(string source, TranslationWorkspaceStore.Document document)
    {
        if(!UsesWolf)return "";
        string text;
        RegisterWolfManualTemplates(document);
        WolfDisplayTemplates.Value? ResolvePart(string owner)
        {
            if(TryManual(owner,document,out var manual))return new WolfDisplayTemplates.Value(manual,true);
            // A pending retry or changed glossary cannot lend authority to
            // a newly expanded value. The original template stays intact.
            return !document.Requests.ContainsKey(owner)&&cache.TryGetValue(owner,out var automatic)
                &&nativeGlossary.Matches(owner,automatic,document.Terms)?new WolfDisplayTemplates.Value(automatic):null;
        }
        text=wolfTemplates.Find(source,ResolvePart);
        if(text.Length==0)text=WolfDisplayComposition.Find(source,part=>ResolvePart(part)?.Text,
            part=>ResolvePart(part)?.Text??wolfTemplates.Find(part,ResolvePart));
        if(text.Length>0&&!RpgTranslationText.ValidCachedPair(source,text,EmbeddedTextSyntax.Wolf))text="";
        return text;
    }

    private sealed partial class SessionLoop
    {
        private bool RuntimeFragmentAllowed(string source)
        {
            if(!session.UsesWolf||source.Trim(' ','\r','\n','\t').EnumerateRunes().Take(2).Count()!=1||catalog.Contains(source))return true;
            var document=session.EffectiveWorkspace();
            if(session.TryManual(source,document,out _))return true;
            bool Current(string text,TranslationGlossaryCache receipts)=>RpgTranslationText.ValidCachedPair(source,text,EmbeddedTextSyntax.Wolf)
                &&receipts.Matches(source,text,document.Terms)&&AutomaticTranslationQuality.Valid(source,text,session.cacheSettings,document.Terms,EmbeddedTextSyntax.Wolf,session.skippedMessageLines);
            if(session.cache.TryGetValue(source,out var exact)&&Current(exact,session.nativeGlossary)
                ||session.displayCache.TryGetValue(source,out var displayExact)&&Current(displayExact,session.displayGlossary))return true;
            // Some WOLF games draw a sentence as individual glyph calls.
            // Guessing a translation for each glyph wastes provider requests
            // and can corrupt the sentence. Structured catalogue labels and
            // explicitly saved exact translations keep their own authority.
            if(suppressedWolfFragments.Count<256&&suppressedWolfFragments.Add(source))
                AppLog.Write("translation-fragment","session="+session.latencySession+" game="+session.latencyGameId+" engine=wolf action=keep-original reason=unproven-single-scalar provider=skipped");
            return false;
        }

        private void RefreshWolfTemplates(int currentWolfTemplateRevision, Dictionary<string,string> updates)
        {
            if(session.UsesWolf&&currentWolfTemplateRevision!=deliveredWolfTemplateRevision)
            {
                // A previously sent expanded result is an exact key inside
                // the native display cache. Refresh those observed values
                // when its automatic owner changes, without persisting them.
                // CompleteRequests just published a new workspace revision;
                // do not consult the periodic snapshot's old retry token.
                var templateDocument=session.EffectiveWorkspace();
                foreach(string source in observed.Concat(aheadObserved).Distinct(StringComparer.Ordinal))
                    if(MayTranslate(source)&&session.TryNative(source,out var updated,templateDocument))updates[source]=updated;
                deliveredWolfTemplateRevision=currentWolfTemplateRevision;
            }
        }
    }
}
