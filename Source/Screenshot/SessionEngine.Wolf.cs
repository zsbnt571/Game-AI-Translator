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
        private readonly WolfBilingualMenu wolfSelector=new();
        private string wolfSpacer="";
        private bool wolfSelectorChanged;
        private long wolfSelectorVersion=-1;

        private void ReadWolfMenu(System.Text.Json.JsonElement poll)
        {
            if(!session.UsesWolf||TranslationLanguagePolicy.Canonical(session.cacheSettings.TargetLanguage)!="zh")return;
            if(poll.TryGetProperty("texts",out var rows)&&rows.ValueKind==System.Text.Json.JsonValueKind.Array&&rows.GetArrayLength()>0)
                wolfSelectorChanged=true;
            wolfSelector.Observe(poll,Environment.TickCount64);
        }

        // The effective document also contains the built-in menus. Those are
        // automatic defaults, unlike a manual edit or user-defined glossary.
        private bool WolfAuthored(string source,TranslationWorkspaceStore.Document document)=>
            userSkipped.Contains(source)||document.Requests.ContainsKey(source)||
            session.TryManual(source,session.workspace.Snapshot(),out _)||
            WolfBilingualMenu.HasCustomTerm(source,document);

        private void UpdateWolfSelector(Dictionary<string,string> updates)
        {
            string a=wolfSelector.Primary,b=wolfSelector.Secondary;
            if(wolfSpacer.Length==0&&(a.Length==0||b.Length==0))return;
            var doc=session.EffectiveWorkspace();
            if(!wolfSelectorChanged&&wolfSelectorVersion==doc.Revision&&!updates.ContainsKey(a)&&!updates.ContainsKey(b))return;
            wolfSelectorChanged=false;wolfSelectorVersion=doc.Revision;
            string next="";
            if(a.Length>0&&b.Length>0&&!WolfAuthored(a,doc)&&!WolfAuthored(b,doc)&&MayTranslate(a)&&MayTranslate(b)&&
                session.TryNative(a,out var first,doc)&&session.TryNative(b,out var second,doc)&&wolfSelector.Redundant(first,second))
            {
                next=b;
                updates.TryAdd(a,first);updates.TryAdd(b,second);
            }
            // WOLF reports newly observed captions incrementally. Restore
            // the secondary label on exit, epoch change or a manual edit.
            if(wolfSpacer.Length!=0&&wolfSpacer!=next)
                updates.TryAdd(wolfSpacer,session.TryNative(wolfSpacer,out var prior,doc)?prior:wolfSpacer);
            wolfSpacer=next;
        }

        private string WolfMenuText(string source,string display)
        {
            if(source==wolfSpacer&&source.Length>0)
                return WolfAuthored(source,session.EffectiveWorkspace())?display:"\u3000";
            if(!source.Contains('\n')||TranslationLanguagePolicy.Canonical(session.cacheSettings.TargetLanguage)!="zh")return display;
            var doc=session.EffectiveWorkspace();
            if(WolfAuthored(source,doc)||source.Split('\n').Any(s=>WolfAuthored(s.Trim(),doc)))return display;
            return WolfBilingualMenu.Combine(source,display);
        }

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
