using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed record RuntimeTranslationLine(string Source,string Translation,string Status);

internal sealed partial class RpgTranslationSession : IDisposable
{
    private readonly IGameDataConnection connection;
    private readonly CancellationTokenSource lifetime=new();
    private readonly Func<string,ApiSettings,CancellationToken,Task<string>> translate;
    private readonly ApiSettings singleSettings,batchSettings;
    private bool AllowProvider=>options.EditionPlayback?.LiveFill!=false;
    private bool liveScriptLookahead;
    private string cachePath="",displayCachePath="";
    private readonly string exe;
    private readonly ApiSettings cacheSettings;
    private IReadOnlySet<string> skippedMessageLines=new HashSet<string>(StringComparer.Ordinal);
    private readonly TranslationWorkspaceStore workspace;
    private TranslationWorkspaceStore.Document workspaceDocument;
    private readonly DisplayDecorationIndex decorations=new([]);
    private IReadOnlySet<string>? preparedDecorationLiterals;
    private volatile HashSet<string> catalogueMenuOptions=new(StringComparer.Ordinal);
    private readonly TranslationTemplates templates=new();
    private readonly TranslationFieldFormats fieldFormats=new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Locale,string Source),byte> fieldArguments=new();
    private string? ReadFormatOwner(string source,TranslationWorkspaceStore.Document document)
    {
        if(TryManual(source,document,out var manual))return manual;
        if(document.Requests.ContainsKey(source))return null;
        if(fieldArguments.ContainsKey((SourceLocale,source))&&displayCache.TryGetValue(source,out var argument)
            &&displayGlossary.Matches(source,argument,document.Terms)&&AutomaticTranslationQuality.Valid(source,argument,cacheSettings,document.Terms,options.Syntax))return argument;
        if(!cache.TryGetValue(source,out var value)
            ||!nativeGlossary.Matches(source,value,document.Terms)||provisional.Contains(source)
            ||!AutomaticTranslationQuality.Valid(source,value,cacheSettings,document.Terms,options.Syntax,skippedMessageLines))return null;
        return value;
    }
    private bool bridgeFieldFormats, numericFieldsOnly;
    private (long Revision,long FormatRevision,string Locale, int Epoch)? sentFormats;
    private long formatRevision,fieldPublishedAt;
    private bool sentAnyFormat;
    private void AttachFormats(JsonObject request)
    {
        var doc=System.Threading.Volatile.Read(ref workspaceDocument);
        var stamp=(doc.Revision,System.Threading.Interlocked.Read(ref formatRevision),SourceLocale,bridgePrepareEpoch);
        if(sentFormats==stamp)return;
        long now=Environment.TickCount64;
        if(sentAnyFormat&&sentFormats is {} last&&last.Revision==doc.Revision&&last.Locale==SourceLocale&&last.Epoch==bridgePrepareEpoch
            &&now-fieldPublishedAt<250)return;
        sentFormats=stamp;fieldPublishedAt=now;
        var rows=cacheSettings.PreserveNumbers && localeTranslations.IsDefault(SourceLocale)
            ?fieldFormats.Export(s=>ReadFormatOwner(s,doc),doc.Manual):[];
        var names=localeTranslations.IsDefault(SourceLocale)?fieldFormats.ExportLabelNames(s=>ReadFormatOwner(s,doc)):new();
        request["fieldNames"]=JsonSerializer.SerializeToNode(names);
        sentAnyFormat=rows.Count>0||names.Count>0;
        request["fieldFormats"]=JsonSerializer.SerializeToNode(rows);
        var panels=new Dictionary<string,string[]>(StringComparer.Ordinal);int panelBytes=0;
        foreach(var p in cache)
        {
            if(rows.Count==0||panels.Count>=256||panelBytes>256*1024)break;
            if(doc.Manual.ContainsKey(p.Key)||doc.Requests.ContainsKey(p.Key))continue;
            string canonical;
            bool found=p.Key.Contains('\n')?FormatSource(p.Key,doc,true,out canonical):
                fieldFormats.TryFamily(p.Key,s=>ReadFormatOwner(s,doc),doc.Manual,out canonical);
            if(found&&canonical!=p.Value){
                panels[p.Key]=[p.Value,canonical];panelBytes+=4*(p.Key.Length+p.Value.Length+canonical.Length);
            }
        }
        request["fieldPanels"]=JsonSerializer.SerializeToNode(panels);
        var words=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var argument in fieldArguments.Keys.Where(k=>k.Locale==SourceLocale))
            if(ReadFormatOwner(argument.Source,doc) is {} word)words[argument.Source]=word;
        request["fieldWords"]=JsonSerializer.SerializeToNode(words);
        if(numericFieldsOnly)
        {
            // Leave room for the envelope and role updates on 256 KiB mailboxes.
            // Never send a truncated family: a missing conflict could change its meaning.
            request.Remove("fieldNames");
            request.Remove("fieldPanels");
            if(connection is WolfTranslationConnection or GameMakerTranslationConnection)
            {
                request["fieldFormats"]=new JsonArray();
                request.Remove("fieldWords");
                request["numericRows"]=JsonSerializer.SerializeToNode(NumericBridgeRules.Snapshot(rows));
            }
            if(JsonSerializer.SerializeToUtf8Bytes(request).Length>192*1024)
            {
                request["fieldFormats"]=new JsonArray();
                request["fieldWords"]=new JsonObject();
                if(request.ContainsKey("numericRows"))request["numericRows"]=new JsonArray();
            }
        }
    }
    // Generated labels sent as exact bridge entries must follow subsequent corrections to their peers.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Locale,string Source),string> generatedLabels=new();
    private bool FormatLabel(string source,TranslationWorkspaceStore.Document doc,out string text)
    {
        if(!fieldFormats.TryLabelName(source,s=>ReadFormatOwner(s,doc),doc.Manual,out text))return false;
        generatedLabels[(SourceLocale,source)]=text;
        return true;
    }
    private bool FormatSource(string source,TranslationWorkspaceStore.Document doc,bool panel,out string text)
    {
        text="";
        if(options.CacheScope!=TranslationCacheScope.Native||!localeTranslations.IsDefault(SourceLocale)
            ||doc.Requests.ContainsKey(source)||EffectiveContext(source)!=null)return false;
        if(decorations.IsAuthored(source)&&!cache.ContainsKey(source))
            return !panel && FormatLabel(source,doc,out text);
        return panel?cacheSettings.PreserveNumbers&&fieldFormats.TryPanel(source,s=>ReadFormatOwner(s,doc),out text,doc.Manual):
            cacheSettings.PreserveNumbers&&fieldFormats.TryField(source,s=>ReadFormatOwner(s,doc),out text,doc.Manual)||
            FormatLabel(source,doc,out text)||
            fieldFormats.TryDecorated(source,s=>ReadFormatOwner(s,doc),out text,doc.Manual,cacheSettings.PreserveNumbers);
    }
    private readonly GameDialogueContexts dialogueContexts=new();
    private readonly GameCharacterProfiles characters;
    private GameCharacterTranslationCache characterCache=new(),preparedCharacterCache=new();
    private bool characterDirty,savingCharacterCache;
    private Lazy<Dictionary<string,GameChoiceGroup>>? plainChoiceGroups,contextChoiceGroups;
    private GameChoiceGroup? activeChoices;
    private HashSet<string> dualChoiceSources=new(StringComparer.Ordinal);

    internal static HashSet<string> DualChoiceSources(IEnumerable<CatalogTextOrigin> origins)
    {
        var spoken=new HashSet<string>(StringComparer.Ordinal);
        var choices=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in origins)
        {
            if(row.Kind=="dialogue")spoken.Add(row.Text);
            if(row.Kind=="choice")choices.Add(row.Text);
        }
        choices.IntersectWith(spoken);
        return choices;
    }

    // A contextual choice is addressed by the question and the entire
    // ordered group. It never replaces an ordinary dialogue in the flat cache.
    private void AttachChoiceDisplay(JsonObject request)
    {
        if(options.Syntax!=EmbeddedTextSyntax.Rpg || activeChoices is not {} group ||
            !group.Options.Any(dualChoiceSources.Contains) || group.RequestContext(cacheSettings) is not {} context)return;
        var document=EffectiveWorkspace();
        var items=new JsonArray();
        foreach(string label in group.Options.Distinct(StringComparer.Ordinal))
        {
            if(!dualChoiceSources.Contains(label) || TryManual(label,document,out _) || document.Requests.ContainsKey(label))continue;
            if(!dialogueCache.TryGet(label,context,cacheSettings,document.Terms,out var text,options.Syntax) &&
                !preparedChoices.TryGet(label,context,cacheSettings,document.Terms,out text,options.Syntax))continue;
            items.Add(new JsonObject{["source"]=label,["text"]=WrapNativeText(label,text)});
        }
        if(items.Count>0)request["choiceDisplay"]=new JsonObject{
            ["question"]=group.Question,["options"]=JsonSerializer.SerializeToNode(group.Options),["entries"]=items};
    }
    private GameChoiceGroup? FindChoices(string source)
    {
        if(activeChoices?.Options.Contains(source,StringComparer.Ordinal)==true)return activeChoices;
        if(dualChoiceSources.Contains(source))return null;
        var groups=GameChoiceGroup.SendsPrevious(cacheSettings)?contextChoiceGroups:plainChoiceGroups;
        return groups?.Value.GetValueOrDefault(source);
    }
    private GameDialogueContextCache preparedChoices=new();
    private GameDialogueContext? EffectiveContext(string source)
    {
        if(FindChoices(source)?.RequestContext(cacheSettings) is {} choiceContext)return choiceContext;
        dialogueContexts.TryGet(source,out var legacy);
        return roleBlockedSources.Contains(source)&&(!characters.TryResolve(source,out var choice)||choice.Selection==CharacterGenderSelection.Auto)
            ?legacy:GameCharacterAgreement.Resolve(characters,cacheSettings,source,legacy);
    }
    private GameDialogueContextCache dialogueCache=new();
    private GameDialogueRoleCache dialogueRoleCache=new();
    private GameDialogueRoleCache preparedDialogueRoleCache=new();
    // Existing unresolved sources retain their legacy retry/evidence path for
    // this session. Later role failures must not downgrade accepted attribution.
    private HashSet<string> roleBlockedSources=new(StringComparer.Ordinal);
    private TranslationWorkspaceStore.Document? libraryRaw,libraryEffective;
    private TranslationWorkspaceStore.Document EffectiveWorkspace(bool force=false)
    {
        var raw=workspace.Snapshot(force);
        lock(workspace) { if(!ReferenceEquals(raw,libraryRaw)){libraryEffective=TranslationLibrary.WithPacks(raw,cacheSettings);libraryRaw=raw;}return libraryEffective!; }
    }
    private TranslationGlossaryCache nativeGlossary=new(),displayGlossary=new();
    private readonly HashSet<string> staleGlossary=new(StringComparer.Ordinal);
    private readonly HashSet<string> provisional=new(StringComparer.Ordinal);
    private System.Collections.Concurrent.ConcurrentDictionary<string,string> boundaryAliases=new(StringComparer.Ordinal);
    private DisplayFormatAliases formatAliases=new();
    private void RefreshBoundaryAliases()
    {
        var formats=new DisplayFormatAliases();
        foreach(var source in cache.Keys)formats.Add(source);
        foreach(var source in workspaceDocument.Manual.Keys)formats.Add(source);
        System.Threading.Volatile.Write(ref formatAliases,formats);
        System.Threading.Volatile.Write(ref manualAliases,IndexManual(workspaceDocument));
        RegisterWolfManualTemplates(workspaceDocument);
        foreach(string owner in workspaceDocument.Manual.Keys)fieldFormats.Add(owner);
        if(UsesDisplayTemplates)
            foreach(string source in workspaceDocument.Manual.Keys)displayTemplates.Add(source);
        var index=new System.Collections.Concurrent.ConcurrentDictionary<string,string>(StringComparer.Ordinal);
        foreach(string source in cache.Keys)IndexBoundary(index,source);
        System.Threading.Volatile.Write(ref boundaryAliases,index);
    }
    private void IndexBoundary(System.Collections.Concurrent.ConcurrentDictionary<string,string> index,string source)
    {
        string key=DisplayBoundaryAliases.Key(source);
        if(key.Length==0||(!options.DisplayBoundaryWhitespace&&key==source))return;
        index.AddOrUpdate(key,source,(_,old)=>options.DisplayBoundaryWhitespace
            ?(source.Length<old.Length||source.Length==old.Length&&string.CompareOrdinal(source,old)<0?source:old)
            :old==source?old:"");
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> versionChanges=new(StringComparer.Ordinal);
    private void RememberNative(string source,string text,bool share=false)
    {
        if(cache.GetValueOrDefault(source)!=text)
        {
            MarkTranslationChanged(source);
            if(share)versionChanges[source]=text;
            if(TranslationFieldFormats.Analyze(source)!=null||source.Contains('\n')||source.Length<=60)
                System.Threading.Interlocked.Increment(ref formatRevision);
        }
        cache[source]=text;
        System.Threading.Volatile.Read(ref formatAliases).Add(source);
        fieldFormats.Add(source);
        IndexWolfTemplate(source);
        if(UsesGeneric)lineAliases.Add(source);
        if(UsesDisplayTemplates&&displayTemplates.Add(source))
            System.Threading.Interlocked.Increment(ref displayTemplateRevision);
        IndexBoundary(System.Threading.Volatile.Read(ref boundaryAliases),source);
    }
    private bool TryManual(string source,TranslationWorkspaceStore.Document document,out string text)
    {
        text=TranslationWorkspaceStore.Manual(document,source,options.Syntax,options.CatalogBoundOnly)??"";
        if(text.Length==0 && TranslationGlossary.Exact(source,document.Terms) is {Length:>0} exact && TranslationWorkspaceStore.Valid(source,exact,options.Syntax))text=exact;
        if(text.Length>0)return true;
        if(decorations.Find(source) is {} owner&&TranslationWorkspaceStore.Manual(document,owner.Source,options.Syntax,options.CatalogBoundOnly) is {} whole)
        {text=owner.Render(whole);return true;}
        var aliases=System.Threading.Volatile.Read(ref manualAliases);
        // A completed provider result can race a newly saved correction before
        // the periodic refresh. Match aliases to that document's revision too.
        if(aliases.Revision!=document.Revision)aliases=IndexManual(document);
        string key=options.DisplayBoundaryWhitespace?DisplayBoundaryAliases.Key(source):source;
        if(options.DisplayBoundaryWhitespace&&!decorations.IsAuthored(source)&&aliases.Boundary.TryGetValue(key,out var manual))
            text=TranslationWorkspaceStore.Manual(document,manual,options.Syntax,options.CatalogBoundOnly)??"";
        if(text.Length>0){text=DisplayBoundaryAliases.Key(text);return text.Length>0;}
        if(UsesGeneric&&!decorations.IsAuthored(source)&&aliases.Lines.TryGet(source,
            original=>TranslationWorkspaceStore.Manual(document,original,options.Syntax,options.CatalogBoundOnly),out var manualLines)
            &&TranslationWorkspaceStore.Valid(source,manualLines,options.Syntax,options.CatalogBoundOnly))
        {text=manualLines;return true;}
        return false;
    }
    private bool TryNative(string source,out string text,TranslationWorkspaceStore.Document? latest=null)
    {
        bool found=TryNativeUnwrapped(source,out text,latest);
        if(found)text=WrapNativeText(source,text);
        return found;
    }

    private bool TryNativeUnwrapped(string source,out string text,TranslationWorkspaceStore.Document? latest=null,bool ordinaryOnly=false)
    {
        var document=latest??System.Threading.Volatile.Read(ref workspaceDocument);
        if(TryManual(source,document,out text))return true;
        if(options.Adapter=="rgss"&&!cache.ContainsKey(source)&&!document.Requests.ContainsKey(source)&&
            source.IndexOf('\n') is >0 and <=50&&EffectiveContext(source)==null&&
            RgssPage.TryCompose(source,line=>TryNativeUnwrapped(line,out var translated,document,ordinaryOnly)?translated:null,out text))
            return true;
        if(AwaitDisplayProof(source)){text="";return false;}
        if(catalogueMenuOptions.Contains(source)||TranslationLanguagePolicy.IsLanguageChoice(source)){text=source;return true;}
        if(GameSpeakerLabels.TryLabel(document,source,out text))return true;
        if(churnDisplay.TryGetValue((SourceLocale,source),out var kept)){text=kept;return true;}
        if(EffectiveContext(source) is null&&localeTranslations.Resolve(SourceLocale,source,out text))
            return text.Length>0&&TranslationWorkspaceStore.Valid(source,text,options.Syntax,options.CatalogBoundOnly);
        if(EffectiveContext(source) is {} context && !(ordinaryOnly && context.ChoiceScope is not null))
        {
            if(context.Character is not null)
            {
                if(characterCache.TryGet(source,context,cacheSettings,document.Terms,out text,options.Syntax)
                    ||preparedCharacterCache.TryGet(source,context,cacheSettings,document.Terms,out text,options.Syntax))return true;
                // A choice edit cannot erase the previously usable 129 variant.
                if(dialogueContexts.TryGet(source,out var legacyRole)&&legacyRole.Roles is not null
                    &&(dialogueRoleCache.TryGet(source,legacyRole,cacheSettings,document.Terms,out text,options.Syntax)
                    ||preparedDialogueRoleCache.TryGet(source,legacyRole,cacheSettings,document.Terms,out text,options.Syntax)))return true;
            }
            if(context.ChoiceScope is not null)
            {
                if(dialogueCache.TryGet(source,context,cacheSettings,document.Terms,out text,options.Syntax)||
                    preparedChoices.TryGet(source,context,cacheSettings,document.Terms,out text,options.Syntax))return true;
                // Fall through to existing ordinary translations until explicitly retranslated.
            }
            else if(!context.HasAgreement)
            {
                if(dialogueCache.TryGet(source,context,cacheSettings,document.Terms,out text,options.Syntax))return true;
                // Restoring Auto with unknown evidence must retain a previously
                // accepted character variant, without weakening legacy contexts.
                return characterCache.TryRetained(source,characters,cacheSettings,document.Terms,out text,options.Syntax)
                    ||preparedCharacterCache.TryRetained(source,characters,cacheSettings,document.Terms,out text,options.Syntax);
            }
            if(dialogueRoleCache.TryGet(source,context,cacheSettings,document.Terms,out text,options.Syntax))return true;
            if(preparedDialogueRoleCache.TryGet(source,context,cacheSettings,document.Terms,out text,options.Syntax))return true;
            if(context.ChoiceScope is null&&GameDialogueContext.Create(context.Previous) is {} legacyContext
                &&dialogueCache.TryGet(source,legacyContext,cacheSettings,document.Terms,out text,options.Syntax))return true;
            // Role agreement is an enhancement. Until a validated variant is
            // available, retain the usable ordinary translation and its receipt.
            // Never relabel that fallback as a successful role translation.
        }
        if(decorations.Find(source) is {} decorated)
        {
            string? value=TranslationWorkspaceStore.Manual(document,decorated.Source,options.Syntax,options.CatalogBoundOnly);
            if(value==null&&!document.Requests.ContainsKey(decorated.Source)&&cache.TryGetValue(decorated.Source,out var previous)
                &&nativeGlossary.Matches(decorated.Source,previous,document.Terms))value=previous;
            if(value!=null){text=decorated.Render(value);return true;}
        }
        string key=options.DisplayBoundaryWhitespace?DisplayBoundaryAliases.Key(source):source;
        text=cache.GetValueOrDefault(source,"");
        // Patch only the rendered form of known automatic quick captions.
        // Manual rows returned above; storage and glossary remain untouched.
        if(text.Length>0&&GameReplyLanguage.PossibleLabel(source)&&!document.Manual.ContainsKey(source)&&!document.Requests.ContainsKey(source))
            text=GameReplyLanguage.PlaybackCaption(source,text,cacheSettings,document.Terms,options.Syntax);
        if(text.Length>0&&GameReplyLanguage.ConfirmedForeign(source,text,cacheSettings,document.Terms,options.Syntax))
        {text="";return false;}
        if(text.Length==0&&!document.Requests.ContainsKey(source)&&EffectiveContext(source)==null&&
            !decorations.IsAuthored(source)&&localeTranslations.IsDefault(SourceLocale)&&
            System.Threading.Volatile.Read(ref formatAliases).Owner(source,k=>cache.ContainsKey(k)||document.Manual.ContainsKey(k)) is {} alias&&
            !document.Requests.ContainsKey(alias)&&!skippedMessageLines.Contains(alias))
        {
            string? value=TranslationWorkspaceStore.Manual(document,alias,options.Syntax,options.CatalogBoundOnly);
            if(value==null&&cache.TryGetValue(alias,out var cached)&&nativeGlossary.Matches(alias,cached,document.Terms))value=cached;
            if(value!=null)
            {
                string rendered=DisplayFormatAliases.Render(source,alias,value);
                if(TranslationWorkspaceStore.Valid(source,rendered,options.Syntax,options.CatalogBoundOnly))text=rendered;
            }
        }
        if(cacheSettings.PreserveNumbers && localeTranslations.IsDefault(SourceLocale) && EffectiveContext(source)==null && !document.Requests.ContainsKey(source)
            && fieldFormats.TryFamily(source,s=>ReadFormatOwner(s,document),document.Manual,out var family))text=family;
        if(source.Contains('\n')&&FormatSource(source,document,true,out var panel))text=panel;
        if(text.Length==0&&FormatSource(source,document,false,out var numeric))text=numeric;
        if(text.Length==0&&options.DisplayBoundaryWhitespace&&!decorations.IsAuthored(source)&&System.Threading.Volatile.Read(ref boundaryAliases).TryGetValue(key,out var original)
            &&cache.TryGetValue(original,out var reused)&&nativeGlossary.Matches(original,reused,document.Terms))text=DisplayBoundaryAliases.Key(reused);
        // Preserve exact and authored forms, and do not turn an ambiguous
        // whitespace variant into an ordinary cache entry.
        if(text.Length==0&&!options.DisplayBoundaryWhitespace&&!decorations.IsAuthored(source)&&
            !document.Requests.ContainsKey(source)&&EffectiveContext(source)==null&&localeTranslations.IsDefault(SourceLocale))
        {
            var trimmed=DisplayBoundaryAliases.Key(source);
            var other=System.Threading.Volatile.Read(ref boundaryAliases).GetValueOrDefault(trimmed);
            string? owner=cache.ContainsKey(trimmed)?(other==null?trimmed:null):other;
            if(!string.IsNullOrEmpty(owner)&&owner!=source&&!document.Requests.ContainsKey(owner)&&!skippedMessageLines.Contains(owner)
                &&cache.TryGetValue(owner,out var value)&&nativeGlossary.Matches(owner,value,document.Terms))
                text=DisplayBoundaryAliases.Render(source,value);
        }
        bool ownOnly=decorations.IsAuthored(source)&&text.Length==0;
        if(!ownOnly)text=FindGenericLines(source,document,text);
        if(!ownOnly&&text.Length==0&&UsesDisplayTemplates&&!document.Requests.ContainsKey(source))
        {
            // Resolve against today's correction, glossary and retry state.
            // Do not persist an expansion: its owner may be corrected later.
            string? ReadTemplate(string owner)
            {
                if(TranslationWorkspaceStore.Manual(document,owner,options.Syntax) is {} manual)return manual;
                if(document.Requests.ContainsKey(owner)||!cache.TryGetValue(owner,out var automatic)
                    ||!nativeGlossary.Matches(owner,automatic,document.Terms)
                    ||!AutomaticTranslationQuality.Valid(owner,automatic,cacheSettings,document.Terms,options.Syntax,skippedMessageLines))return null;
                return automatic;
            }
            if(displayTemplates.TryGet(source,ReadTemplate,out var expanded)
                &&TranslationWorkspaceStore.Valid(source,expanded,options.Syntax))
            {text=expanded;derivedDisplaySources[source]=0;}
        }
        if(!ownOnly&&text.Length==0&&source.StartsWith('【')&&TryGalCaption(source,document,out var caption))
        {
            // On PF8 a slot drawn before the first dialogue can supply
            // the actual body on load, with a separate nameplate. Only
            // shorten that synthetic reply. Validate the full caption
            // above and leave existing translations and overrides alone.
            bool separate=options.Adapter==GalRuntime.Artemis&&caption.LocalizedSpeaker&&
                connection is IGalCaptionHistory history&&history.SummaryBeforeDialogue(source,caption.SourceLine);
            text=separate?caption.Dialogue:caption.Full;
        }
        if(!ownOnly&&text.Length==0)text=FindWolfText(source,document);
        if(text.Length==0&&(characterCache.TryRetained(source,characters,cacheSettings,document.Terms,out var retained,options.Syntax)
            ||preparedCharacterCache.TryRetained(source,characters,cacheSettings,document.Terms,out retained,options.Syntax)))text=retained;
        if(text.Length==0 && source.Contains('\n') && !document.Requests.ContainsKey(source) && EffectiveContext(source)==null)
        {
            var parts=AuthoredMessage.Parts(source,document.Terms,UsesWolf);
            if(parts.Length==1)return TryNativeUnwrapped(AuthoredMessage.Fold(source),out text,document);
            bool changed=false;
            for(int i=0;i<parts.Length;i+=2)
            {
                string part=parts[i];
                if(skippedMessageLines.Contains(part)||!RpgTranslationText.HasTranslatableText(part,options.Syntax))continue;
                if(!TryNativeUnwrapped(part,out string translated,document))return false;
                changed|=translated!=part;parts[i]=translated;
            }
            string joined=string.Concat(parts);
            if(changed && TranslationWorkspaceStore.Valid(source,joined,options.Syntax,options.CatalogBoundOnly))text=joined;
        }
        if(text.Length==0&&nativeLabels?.Lookup(source,SourceLocale) is {} label&&EffectiveContext(source)==null&&
            !document.Manual.ContainsKey(source)&&!document.Requests.ContainsKey(source)&&!skippedMessageLines.Contains(source)&&
            TranslationLanguagePolicy.ShouldTranslate(source,cacheSettings)&&
            AutomaticTranslationQuality.Valid(source,label,cacheSettings,document.Terms,options.Syntax,skippedMessageLines))text=label;
        return text.Length>0;
    }
    // Glossary receipts and workspace changes must validate the complete
    // caption even when a separate nameplate owns the visible speaker.
    private bool TryGalCaption(string source,TranslationWorkspaceStore.Document document,out GalDisplayLines.Caption target)
    {
        if(GalRuntime.Handles(options.Adapter)&&source.StartsWith('【')&&
            !cache.ContainsKey(source)&&!document.Requests.ContainsKey(source)&&!document.Manual.ContainsKey(source)&&
            !skippedMessageLines.Contains(source)&&EffectiveContext(source)==null&&localeTranslations.IsDefault(SourceLocale))
        {
            // Only combine complete, exact fields that are already available
            // in this game's current edition. Do not persist the derived row.
            string? CaptionField(string field)
            {
                if(document.Requests.ContainsKey(field)||skippedMessageLines.Contains(field)||
                    EffectiveContext(field)!=null||provisional.Contains(field))return null;
                if(TryManual(field,document,out var manual))return manual;
                if(document.Manual.ContainsKey(field)||!cache.TryGetValue(field,out var value)||
                    !nativeGlossary.Matches(field,value,document.Terms))return null;
                if(value==field&&field.All(c=>char.IsAsciiLetterOrDigit(c)||" '-".Contains(c)))return value;
                return AutomaticTranslationQuality.Valid(field,value,cacheSettings,document.Terms,options.Syntax,skippedMessageLines)?value:null;
            }
            bool HasField(string field)=>cache.ContainsKey(field)||document.Manual.ContainsKey(field)||
                document.Requests.ContainsKey(field)||skippedMessageLines.Contains(field)||
                provisional.Contains(field)||EffectiveContext(field)!=null;
            if(GalDisplayLines.TryCaption(source,CaptionField,out var caption,HasField)&&
                TranslationWorkspaceStore.Valid(source,caption.Full,options.Syntax)&&
                (nativeGlossary.Matches(source,caption.Full,document.Terms)||
                 nativeGlossary.IsUntracked(source)&&GalDisplayLines.UsesOnlySpeakerTerm(source,caption.Full,document.Terms)))
            {
                target=caption;
                return true;
            }
        }
        target=default;
        return false;
    }

    private UnityLocaleLabels? nativeLabels;
    private readonly EmbeddedTranslationOptions options;
    private readonly EmbeddedSourceLanguagePolicy languagePolicy;
    private readonly SourceLocaleTranslations localeTranslations;
    private string SourceLocale => languagePolicy.Tracker.LiveLocale.Length>0||languagePolicy.Tracker.LastDeclared ? languagePolicy.Tracker.Locale : "";
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> cache=new(StringComparer.Ordinal);
    // Display-only results have no writeback permission. Keep them out of the
    // embedded cache, including next launch's startup prime. Persist them in a
    // separate file so opening the same screen again needs no provider request.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> displayCache=new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> selectedCatalogueSources=new(StringComparer.Ordinal);
    // Writeback can already contain a newly saved manual correction while the
    // periodic queue refresh is still pending. Readback must see that revision.
    private bool HasRoleContext(string source)=>EffectiveContext(source)?.HasAgreement==true;
    private string LookupDisplay(string source)=>localeTranslations.Resolve(SourceLocale,source,out var text,display:true)?text:displayCache.GetValueOrDefault(source)??"";
    internal string Lookup(string source)=>!languagePolicy.AllowsVisibleText(source)||!selectedCatalogueSources.ContainsKey(source)&&!languagePolicy.AllowsRuntime(source)?"":TryNative(source,out var text,EffectiveWorkspace())?text:LookupDisplay(source);
    private readonly TranslationRetrySchedule failures=new();
    private bool dirty,roleDirty,savingNativeCache,savingRoleCache;
    private string cacheSaveError="";
    private int cacheSaveFailures;
    private DateTime nextCacheSaveAttempt=DateTime.MinValue;
    private volatile bool retryRequested;
    private readonly TranslationProviderPause providerPause=new();
    private RpgTranslationBatchProgress? providerProbe;
    private volatile bool readOnlyWindowVisible;
    private string[] readOnlyTexts=[];
    internal string[] ReadOnlyTexts=>System.Threading.Volatile.Read(ref readOnlyTexts);
    internal void SetReadOnlyWindowVisible(bool visible)=>readOnlyWindowVisible=visible;
    private int failedCount;
    private Task? worker;
    private readonly DialoguePresentation presentation=new();
    private readonly TranslationLineHistory lineHistory;
    private readonly TranslationNameSightings sightings=new();
    private readonly TranslationRequestBudget requestBudget=new();
    private readonly int[] providerRequests=new int[3];
    private volatile bool stopOwnsFinalReport;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Locale,string Source),string> churnDisplay=new();
    private volatile bool openingFailed;
    private string openingKeep="";
    private bool OpeningHealthy=>AllowProvider&&!openingFailed&&!providerPause.Stopped&&!providerPause.Reconnecting&&!providerPause.Blocked(DateTime.UtcNow);
    private readonly TranslationLatency latency=new();
    private readonly CatalogCoverage coverage=new();
    private readonly PreloadObservations preloadObservations;
    private readonly string latencySession=Guid.NewGuid().ToString("N");
    private readonly string latencyGameId;
    private readonly DialoguePageEvidence pageEvidence;
    internal void RecordProblemNow()=>pageEvidence.Problem("manual");
    private DateTime nextLatencyLog;
    private bool bridgePrepared,bridgeEnabled,bridgePrimed,bridgeExactPrime;
    private int bridgePrepareEpoch;
    internal volatile bool TransportLost;
    private Exception? lastTransportError;
    private async Task<JsonElement> ScheduledRequest(JsonObject request)
    {
        request["deferIfPaused"]=true;
        string op=request["op"]?.GetValue<string>()??"";
        try
        {
            bridgeOperation=op;
            if(op is "translationEnable" or "translationPoll")AttachMenu(request,op=="translationEnable");
            if(bridgeFieldFormats && op is "translationEnable" or "translationPoll")AttachFormats(request);
            if(op is "translationPoll" or "translationApply")
                return await latency.MeasureAsync(op=="translationPoll"?TranslationLatency.Stage.BridgePoll:TranslationLatency.Stage.BridgeApply,()=>connection.RequestAsync(request,lifetime.Token)).ConfigureAwait(false);
            return await connection.RequestAsync(request,lifetime.Token).ConfigureAwait(false);
        }
        catch(Exception e)when(!lifetime.IsCancellationRequested&&e is IOException or TimeoutException or OperationCanceledException)
        {if(request.ContainsKey("fieldFormats"))sentFormats=null;
            if(request.ContainsKey("menuLabels")||request.ContainsKey("pictureLabels"))sentMenu=null;
            Volatile.Write(ref lastTransportError,e);throw;}
    }
    private Dictionary<string,string> StartupExact(TranslationWorkspaceStore.Document document,bool completeSnapshot,RpgStartupChecks? checks=null)
    {
        var exact=cache.Where(p=>nativeGlossary.Matches(p.Key,p.Value,document.Terms)
            ||staleGlossary.Contains(p.Key)&&!AwaitDisplayProof(p.Key)&&AutomaticTranslationQuality.Displayable(p.Key,p.Value,cacheSettings,null,options.Syntax)).Take(completeSnapshot?int.MaxValue:100000)
            .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        if(checks is not null)StartupStep("select-receipts");
        GameReplyLanguage.ProjectCaptions(exact,cacheSettings,document,options.Syntax);
        foreach(string key in exact.Keys.Where(k=>k.Contains('\n')&&!document.Manual.ContainsKey(k)).ToArray())
            if(FormatSource(key,document,true,out var panel))exact[key]=panel;
        foreach(var pair in document.Manual)
            if(TranslationWorkspaceStore.Valid(pair.Key,pair.Value,options.Syntax)&&
                (completeSnapshot||exact.ContainsKey(pair.Key)||exact.Count<100000))exact[pair.Key]=pair.Value;
        localeTranslations.Apply(SourceLocale,exact,document.Manual);
        GameSpeakerLabels.Project(document,exact);
        if(checks is not null)StartupStep("select-manual-locale-speakers");
        exact=EmbeddedStartupCache.Select(exact.Where(p=>checks?.AllowsVisibleText(p.Key)??languagePolicy.AllowsVisibleText(p.Key))
            .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal),SourceLanguageMode.Auto);
        if(checks is not null)StartupStep("select-language");
        var display=new Dictionary<string,string>(exact.Count,StringComparer.Ordinal);
        foreach(var pair in exact)display[pair.Key]=AuthoredMessage.DisplayWithSkippedLines(pair.Key,pair.Value,skippedMessageLines,line=>exact.GetValueOrDefault(line));
        return display;
    }
    private bool warmed;
    private Dictionary<string,string>? launchExact;
    private long launchRevision;
    private HashSet<string>? launchSkipped;
    private string launchLocale="",launchFiles="";
    private string StartupFileStamp()
    {
        string prepared=CatalogTranslationPreparation.PathFor(exe,cacheSettings);
        string native=prepared[..^".prepared.json".Length]+".json";
        string[] paths=[native,native+".previous",native+".recovered.json",native+".glossary.json",prepared,prepared+".source-locales.json",displayCachePath];
        return string.Join('|',paths.Select(p=>{
            if(string.IsNullOrEmpty(p))return "";
            var file=new FileInfo(p);return file.Exists?$"{file.Length}/{file.LastWriteTimeUtc.Ticks}":"";
        }));
    }
    internal bool WarmFilesChanged()=>warmed&&StartupFileStamp()!=launchFiles;

    private readonly System.Diagnostics.Stopwatch startupClock=System.Diagnostics.Stopwatch.StartNew();
    private long stageMark;
    private void StartupStep(string stage)
    {
        long elapsed=startupClock.ElapsedMilliseconds;
        AppLog.Write(StartupLogCategory,
            $"session={latencySession} step={stage} elapsedMs={elapsed} stageMs={elapsed-stageMark}");
        stageMark=elapsed;
    }
    internal void WarmRpgStartup(RpgGameDataConnection pipe)
    {
        if(drainingSessions.TryGetValue(exe,out var previous)&&!previous.IsCompleted)return;
        using var stamps=new TranslationGlossary.StampScope();
        var checks=LoadStartupState();
        var doc=EffectiveWorkspace();
        checks?.SameWorkspace(doc);
        var exact=StartupExact(doc,true,checks);
        StartupStep("select-exact");
        var shells=RpgLocalizedMigration.StartupRows(cache,nativeGlossary,doc,skippedMessageLines,true);
        long maximum=exact.Sum(p=>64L+6L*(p.Key.Length+p.Value.Length));
        var shellRows=shells.ToArray();
        maximum+=shellRows.Sum(row=>6L*row.ToJsonString().Length+1);
        var ordered=exact.Count>100000||maximum>31L*1024*1024?EmbeddedStartupCache.InCatalogOrder(exe,cacheSettings,exact):exact;
        StartupStep("order-startup");
        pipe.WriteRpgStartup(ordered,shellRows);
        launchSkipped=new(skippedMessageLines,StringComparer.Ordinal);
        launchExact=exact;launchRevision=doc.Revision;launchLocale=SourceLocale;
        launchFiles=StartupFileStamp();
        warmed=true;StartupStep("startup-file");
    }
    private bool primeDuringPreparation;
    private sealed class StalePreparation : Exception { }

    private void InvalidatePrime()
    {
        bridgePrimed=false;
        if(bridgeEnabled && primeDuringPreparation) ResetPreparation();
    }
    private void ResetPreparation()
    {
        bridgePrepared=bridgeEnabled=bridgePrimed=false;
        deltaPeer=null;deltaRows.Clear();deltaPage=null;
    }
    private async Task PrepareBridgeAsync()
    {
        for(int attempt=0;;attempt++)
        {
            try{await PrepareBridgeAttemptAsync();return;}
            catch(StalePreparation) when(attempt==0){ResetPreparation();}
            catch(StalePreparation){throw new IOException("游戏未接受翻译请求。");}
        }
    }
    private IOException PreparationRejected(string site,string op,int? epoch,JsonElement receipt,string reason)
    {
        var error=TranslationRequestReceipt.Rejected(site,op,epoch,receipt,reason);
        if(TranslationRequestReceipt.Stale(receipt))throw new StalePreparation();
        return error;
    }
    private async Task PrepareBridgeAttemptAsync()
    {
        if(!bridgePrepared)
        {
            await TranslationFrameCommands.BeforePrepareAsync(connection,lifetime.Token);
            // Mixed visible text must not ask Ren'Py or another catalogue bridge
            // to enumerate every alternative translation shipped with the game.
            var prepare=new JsonObject{["op"]="translationPrepare",["sourceLanguage"]=SourceLanguageMode.Auto.ToString()};
            PrepareRenpyContracts(prepare);
            prepare["characterRuntimeContract"]=GameCharacterRuntimeLane.Contract;
            if(options.StartupCache)prepare["preserveStartup"]=true;
            if(connection is IRpgStartupSnapshot rpg&&rpgFeatures.Startup){
                prepare["preserveStartup"]=true;prepare["snapshotId"]=rpg.SnapshotId;
            }
            var receipt=await ScheduledRequest(prepare);StartupStep("prepare");
            if(TranslationRequestReceipt.Stale(receipt))
                throw PreparationRejected("prepare","translationPrepare",null,receipt,"stale");
            primeDuringPreparation=receipt.ValueKind==JsonValueKind.Object &&
                receipt.TryGetProperty("primeDuringPreparation",out var preparingOnly)&&preparingOnly.ValueKind==JsonValueKind.True;
            if(connection is IRpgStartupSnapshot peer&&receipt.TryGetProperty("deltaPrime",out var capabilityDelta)&&capabilityDelta.ValueKind==JsonValueKind.True){
                deltaPeer=peer;
                if(!receipt.TryGetProperty("retained",out var retained)||retained.ValueKind!=JsonValueKind.True){peer.ConfirmedExact.Clear();peer.ShellSignature="";}
            }
            if(rpgFeatures.Startup&&deltaPeer is null)
                await RpgLocalizedMigration.PrimeAsync(receipt,cache,nativeGlossary,EffectiveWorkspace(true),ScheduledRequest,lifetime.Token,workspace.UserSkippedSources());
            characterRuntimeNegotiated=GameCharacterRuntimeLane.Negotiated(receipt);
            liveScriptLookahead=(UsesRenpy || rpgFeatures.Lookahead)&&receipt.TryGetProperty("liveScriptLookahead",out var supported)&&supported.ValueKind==JsonValueKind.True;
            bridgeExactPrime=options.CacheScope==TranslationCacheScope.Native&&!options.CatalogBoundOnly&&
                receipt.ValueKind==JsonValueKind.Object&&receipt.TryGetProperty("exactStartupPrime",out var capability)&&capability.ValueKind==JsonValueKind.True;
            if(bridgeExactPrime)
            {
                if(!receipt.TryGetProperty("epoch",out var generation)||generation.ValueKind!=JsonValueKind.Number||!generation.TryGetInt32(out bridgePrepareEpoch))
                    throw PreparationRejected("prepare","translationPrepare",null,receipt,"missingEpoch");
            }
            bridgeFieldFormats=receipt.TryGetProperty("fieldFormats",out var formatsSupported)&&formatsSupported.ValueKind==JsonValueKind.True;
            numericFieldsOnly=receipt.TryGetProperty("numericFieldsOnly",out var numericOnly)&&numericOnly.ValueKind==JsonValueKind.True;
            sentFormats=null;
            bridgePrepared=true;
        }
        if(deltaPeer is not null&&!bridgePrimed){
            do {
                long revision=EffectiveWorkspace(true).Revision;
                await PrepareDeltaAsync(deltaPeer);
                bridgePrimed=revision==EffectiveWorkspace(true).Revision;
                lifetime.Token.ThrowIfCancellationRequested();
            }while(!bridgePrimed);
        }
        if(bridgeExactPrime&&!bridgePrimed)
        {
            // Only a bridge advertising a separate exact map may receive unseen
            // native rows. A bounded snapshot never grants template authority.
            // RPG prefix resolution needs the complete accepted dictionary before the first frame.
            bool completeSnapshot=rpgFeatures.Startup;
            var budget=System.Diagnostics.Stopwatch.StartNew();
            for(int revisionAttempt=0;revisionAttempt<3&&!bridgePrimed;revisionAttempt++)
            {
                var document=EffectiveWorkspace(true);
                var exact=StartupExact(document,completeSnapshot);
                JsonArray page=[];int bytes=0,pages=0;long totalBytes=0;bool replace=true;
                async Task SendPage()
                {
                    var sent=await WritePageAsync(new(){["op"]="translationApply",["epoch"]=bridgePrepareEpoch,
                        ["prime"]=true,["exactOnly"]=true,["replaceExact"]=replace},page);
                    var receipt=sent.Receipt;
                    if(!sent.Recovered&&(EmbeddedWritebackReceipt.Count(receipt,"epoch")!=bridgePrepareEpoch||
                        !EmbeddedWritebackReceipt.SourcePairsStored(receipt,bridgePrepareEpoch,sent.Rows,options.Syntax)))
                        throw PreparationRejected("exactPage","translationApply",bridgePrepareEpoch,receipt,"exactPageNotStored");
                    if(replace)deliveredText.Clear();
                    RememberDelivered(sent.Rows);
                    page=[];bytes=0;replace=false;pages++;
                }
                var deferred=EmbeddedStartupTail.For(connection).Sources();
                foreach(var pair in exact)
                {
                    if(deferred.Contains(pair.Key))continue;
                    var row=new JsonObject{["source"]=pair.Key,["text"]=pair.Value};
                    int size=Encoding.UTF8.GetByteCount(row.ToJsonString());
                    if(size>=60000)continue; // Same single-entry bound as live writeback.
                    if(!completeSnapshot&&(totalBytes+size>31L*1024*1024||pages>=128||pages>0&&budget.ElapsedMilliseconds>=5000))break;
                    if(page.Count>0&&(page.Count>=128||bytes+size>42000))await SendPage();
                    page.Add(row);bytes+=size;totalBytes+=size;
                }
                // Empty snapshots deliberately revoke a launch-time snapshot too.
                await SendPage();
                if(EffectiveWorkspace(true).Revision==document.Revision)bridgePrimed=true;
                else if(budget.ElapsedMilliseconds>=5000)throw TranslationRequestReceipt.Rejected("exactRevision","translationApply",bridgePrepareEpoch,reason:"workspaceChangedDuringPrime");
                // A changed correction or glossary restarts from a replacement
                // page; no row from the old snapshot survives into enable.
            }
            StartupStep($"pages-complete totalMs={budget.ElapsedMilliseconds}");
            if(!bridgePrimed)throw TranslationRequestReceipt.Rejected("exactRevision","translationApply",bridgePrepareEpoch,reason:"workspaceRevisionRetryLimit");
        }
        bool? deferredStored=null;
        if(deferredPreparePage is {} pendingTail&&bridgeExactPrime){
            var sent=await WritePageAsync(new(){["op"]="translationApply",["epoch"]=bridgePrepareEpoch,
                ["prime"]=true,["exactOnly"]=true},pendingTail.Page);
            var answer=sent.Receipt;
            if(TranslationRequestReceipt.Stale(answer))throw TranslationRequestReceipt.Rejected("prepareTail","translationApply",bridgePrepareEpoch,answer,"staleAfterRetry");
            deferredStored=sent.Recovered||EmbeddedWritebackReceipt.SourcePairsStored(answer,bridgePrepareEpoch,sent.Rows,options.Syntax);
        }
        if(!bridgeEnabled)
        {
            var enable=new JsonObject{["op"]="translationEnable",["prepared"]=true};
            if(bridgeExactPrime)enable["epoch"]=bridgePrepareEpoch;
            enable["liveFill"]=AllowProvider;enable["openingHealthy"]=OpeningHealthy;
            if(rpgFeatures.PaintCatalog)enable["paintCatalogExpected"]=true;
            var receipt=await ScheduledRequest(enable);StartupStep("enable");
            if(TranslationRequestReceipt.Stale(receipt)||bridgeExactPrime&&EmbeddedWritebackReceipt.Count(receipt,"epoch")!=bridgePrepareEpoch)
                throw PreparationRejected("enable","translationEnable",bridgePrepareEpoch,receipt,"activationNotConfirmed");
            bridgeEnabled=true;
        }
        if(deferredPreparePage is {} completedTail){
            var overflow=EmbeddedStartupTail.For(connection);
            if(deferredStored==true)overflow.Advance(completedTail.Examined);
            else if(deferredStored==false)overflow.RetryUnconfirmed(completedTail.Examined);
            deferredPreparePage=null;retryingTail=false;
        }
    }
    private readonly PaintSourceCatalog paintCatalog=new();
    private JsonArray paintMatches=[];
    private JsonArray paintFallbackAnswers=[];
    private JsonArray terminalPaintRows=[];
    private readonly HashSet<string> reportedTerminalPaintRows=new(StringComparer.Ordinal);
    private readonly HashSet<string> paintFallbackPending=new(StringComparer.Ordinal);
    private void AnswerPaintFallback(string source,string text)
    {
        paintFallbackAnswers.Add(new JsonObject{["source"]=source,["text"]=text});
        paintFallbackPending.Remove(source);
    }
    private void ClearPaintCatalog()
    {
        terminalPaintRows=[];reportedTerminalPaintRows.Clear();paintCatalog.Clear();paintMatches=[];paintFallbackAnswers=[];paintFallbackPending.Clear();
    }
    private async Task<JsonElement> PollBridgeAsync(JsonObject? paintBatch, JsonObject? desktopLookup = null)
    {
        await PrepareBridgeAsync();
        var request=new JsonObject{["op"]="translationPoll",["openingHealthy"]=OpeningHealthy,["openingKeep"]=openingKeep};
        AttachChoiceDisplay(request);
        if(terminalPaintRows.Count>0){request["terminalRows"]=terminalPaintRows;terminalPaintRows=[];}
        if(paintBatch is not null)request["paintCatalog"]=paintBatch;
        if(desktopLookup is not null)request["desktopLookup"]=desktopLookup.DeepClone();
        if(paintFallbackAnswers.Count>0){request["paintFallbackAnswers"]=paintFallbackAnswers;paintFallbackAnswers=[];}
        if(paintMatches.Count>0){request["paintMatches"]=paintMatches;paintMatches=[];}
        if(!AllowProvider)request["liveFill"]=false;
        if(characterRuntimeNegotiated)characterRuntime?.AddReplies(request);
        var result=await ScheduledRequest(request);
        if(!firstPoll){firstPoll=true;StartupStep("first-poll");return result;}
        if(NextDeltaPage() is {} page){
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var sent=await WritePageAsync(new(){["op"]="translationApply",["epoch"]=bridgePrepareEpoch,
                ["prime"]=true,["exactOnly"]=true},page);
            var answer=sent.Receipt;
            if(!sent.Recovered&&!EmbeddedWritebackReceipt.SourcePairsStored(answer,bridgePrepareEpoch,sent.Rows,options.Syntax)){
                var error=TranslationRequestReceipt.Rejected("deltaPage","translationApply",bridgePrepareEpoch,answer,"deltaPageNotStored");
                if(!TranslationRequestReceipt.Stale(answer)||retryingDelta)throw error;
                ResetPreparation();retryingDelta=true;
                await PrepareBridgeAsync();
                return result;
            }
            retryingDelta=false;
            foreach(var row in sent.Rows)deltaPeer!.ConfirmedExact[row!["source"]!.GetValue<string>()]=row["text"]!.GetValue<string>();
            deltaPage=null;sentPages++;pageMs+=watch.ElapsedMilliseconds;
            if(deltaRows.Count==0)StartupStep($"pages-finished count={sentPages} sendMs={pageMs}");
        }
        else if(deltaPeer is null&&result.TryGetProperty("epoch",out var generation)&&generation.TryGetInt32(out int activeEpoch))
            await SendStartupTailAsync(activeEpoch);
        return result;
    }
    private (JsonArray Page,int Examined)? deferredPreparePage;
    private async Task SendStartupTailAsync(int epoch)
    {
        var tail=EmbeddedStartupTail.For(connection);
        var keys=tail.Read();if(keys.Length==0)return;
        var document=EffectiveWorkspace();
        JsonArray page=[];int examined=0,bytes=0;
        foreach(var source in keys)
        {
            string? value=TranslationWorkspaceStore.Manual(document,source,options.Syntax,options.CatalogBoundOnly);
            bool renderOnly=tail.IsDisplayOnly(source);
            if(value is null&&renderOnly&&displayCache.TryGetValue(source,out var display)&&displayGlossary.Matches(source,display,document.Terms))value=display;
            if(value is null&&cache.TryGetValue(source,out var native)&&nativeGlossary.Matches(source,native,document.Terms))value=native;
            if(localeTranslations.Resolve(SourceLocale,source,out var localized)&&!document.Manual.ContainsKey(source))value=localized;
            if(value is not null&&languagePolicy.AllowsVisibleText(source))
            {
                var row=new JsonObject{["source"]=source,["text"]=AuthoredMessage.DisplayWithSkippedLines(source,value,skippedMessageLines,line=>cache.GetValueOrDefault(line))};
                if(renderOnly)row["displayOnly"]=true;
                int length=Encoding.UTF8.GetByteCount(row.ToJsonString());
                if(length<60000){
                    if(page.Count>0&&bytes+length>42000)break;
                    page.Add(row);bytes+=length;
                }
            }
            examined++;
        }
        if(page.Count>0)
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var sent=await WritePageAsync(new(){["op"]="translationApply",["epoch"]=epoch,
                ["prime"]=true,["exactOnly"]=true,["startupTail"]=true},page);
            var receipt=sent.Receipt;
            if(TranslationRequestReceipt.Stale(receipt)){
                var error=TranslationRequestReceipt.Rejected("startupTail","translationApply",epoch,receipt,"stale");
                if(retryingTail)throw error;
                retryingTail=true;
                // Older exact-snapshot peers accept deferred pairs only before enable.
                if(bridgeExactPrime&&deltaPeer is null)deferredPreparePage=(page,examined);
                ResetPreparation();await PrepareBridgeAsync();
                return;
            }
            retryingTail=false;
            int acknowledged=Math.Max(EmbeddedWritebackReceipt.Count(receipt,"accepted")??0,
                Math.Max(EmbeddedWritebackReceipt.Count(receipt,"applied")??0,EmbeddedWritebackReceipt.Count(receipt,"stored")??0));
            if(!sent.Recovered&&acknowledged<sent.Rows.Count)
            {
                StartupStep($"page-receipt attempted={page.Count} accepted={acknowledged}");
                tail.RetryUnconfirmed(examined);
                return;
            }
            RememberDelivered(sent.Rows);
            sentPages++;pageMs+=watch.ElapsedMilliseconds;
        }
        tail.Advance(examined);
        if(tail.Read().Length==0)StartupStep($"pages-finished count={sentPages} sendMs={pageMs} unconfirmed={tail.Sources().Count}");
    }
    private IRpgStartupSnapshot? deltaPeer;
    private readonly Queue<KeyValuePair<string,string>> deltaRows=new();
    private JsonArray? deltaPage;
    private JsonArray? NextDeltaPage()
    {
        if(deltaPage is not null)return deltaPage;
        JsonArray next=[];int bytes=0;
        while(next.Count<128&&deltaRows.TryPeek(out var pair))
        {
            var row=new JsonObject{["source"]=pair.Key,["text"]=pair.Value};
            int size=Encoding.UTF8.GetByteCount(row.ToJsonString());
            if(size>=60000){deltaRows.Dequeue();continue;}
            if(next.Count>0&&bytes+size>42000)break;
            deltaRows.Dequeue();next.Add(row);bytes+=size;
        }
        return deltaPage=next.Count>0?next:null;
    }
    private bool firstPoll,retryingDelta,retryingLive,retryingTail;
    private int sentPages;
    private long pageMs;
    private async Task PrepareDeltaAsync(IRpgStartupSnapshot peer)
    {
        var document=EffectiveWorkspace(true);skippedMessageLines=workspace.UserSkippedSources();
        var rows=RpgLocalizedMigration.StartupRows(cache,nativeGlossary,document,skippedMessageLines,true).ToArray();
        string signature=RpgLocalizedMigration.Signature(rows);
        if(peer.ShellSignature!=signature)
        {
            var receipt=await ScheduledRequest(new(){["op"]="translationResetShells",["epoch"]=bridgePrepareEpoch});
            if(TranslationRequestReceipt.Stale(receipt))throw PreparationRejected("resetShells","translationResetShells",bridgePrepareEpoch,receipt,"stale");
            if(EmbeddedWritebackReceipt.Count(receipt,"epoch")!=bridgePrepareEpoch)throw new IOException("游戏翻译连接已更换。");
            await RpgLocalizedMigration.SendAsync(bridgePrepareEpoch,rows,ScheduledRequest,lifetime.Token);
            peer.ShellSignature=signature;
        }
        var desired=launchExact is not null&&launchSkipped!.SetEquals(skippedMessageLines)&&launchRevision==document.Revision&&launchLocale==SourceLocale&&launchFiles==StartupFileStamp()
            ?launchExact:StartupExact(document,true);
        launchExact=null;launchSkipped=null;
        deltaRows.Clear();deltaPage=null;sentPages=0;pageMs=0;
        // Revoke changed or removed text before enabling the new view.
        var obsolete=peer.ConfirmedExact.Where(p=>!desired.TryGetValue(p.Key,out var value)||value!=p.Value).Select(p=>p.Key).ToArray();
        if(obsolete.Length>0&&obsolete.Length==peer.ConfirmedExact.Count)
        {
            var receipt=await ScheduledRequest(new(){["op"]="translationForgetExact",["epoch"]=bridgePrepareEpoch,["all"]=true});
            if(TranslationRequestReceipt.Stale(receipt))throw PreparationRejected("forgetAll","translationForgetExact",bridgePrepareEpoch,receipt,"stale");
            if(EmbeddedWritebackReceipt.Count(receipt,"epoch")!=bridgePrepareEpoch)throw new IOException("游戏翻译连接已更换。");
            peer.ConfirmedExact.Clear();
        }
        else
        {
            var revoked=new List<string>();int bytes=0;
            async Task Revoke()
            {
                var receipt=await ScheduledRequest(new(){["op"]="translationForgetExact",["epoch"]=bridgePrepareEpoch,["sources"]=JsonSerializer.SerializeToNode(revoked)});
                if(TranslationRequestReceipt.Stale(receipt)||EmbeddedWritebackReceipt.Count(receipt,"accepted")!=revoked.Count||EmbeddedWritebackReceipt.Count(receipt,"epoch")!=bridgePrepareEpoch)throw PreparationRejected("revoke","translationForgetExact",bridgePrepareEpoch,receipt,"revocationNotConfirmed");
                foreach(var key in revoked)peer.ConfirmedExact.Remove(key);
                revoked.Clear();bytes=0;
            }
            foreach(string key in obsolete)
            {
                int size=JsonSerializer.SerializeToUtf8Bytes(key).Length+1;
                if(revoked.Count>0&&(revoked.Count>=256||bytes+size>42000))await Revoke();
                revoked.Add(key);bytes+=size;
            }
            if(revoked.Count>0)await Revoke();
        }
        foreach(var pair in desired)
            if(peer.ConfirmedExact.GetValueOrDefault(pair.Key)!=pair.Value)deltaRows.Enqueue(pair);
        StartupStep($"pages-planned preloaded={peer.ConfirmedExact.Count} pending={deltaRows.Count}");

    }
    internal bool Enabled {get;private set;}
    // Unity can stop accepting new work while individual text/font restorations
    // remain unconfirmed. Keep that ownership distinct from scheduling Enabled.
    internal bool RestorePending {get;private set;}
    private volatile string statusText="翻译关闭";
    private volatile string slowLoopActivity="";
    private volatile bool closing;
    private const string ClosingText="正在关闭翻译。尚未解决的失败记录和已有译文仍保留。";
    internal string Status {get=>closing?UiLanguage.Text(ClosingText):statusText;private set=>statusText=value;}
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Task> drainingSessions=new(StringComparer.OrdinalIgnoreCase);
    internal string CacheWarning=>(dirty||roleDirty||characterDirty)&&cacheSaveError.Length>0?"缓存保存失败，本次新增译文尚未持久保存："+cacheSaveError:"";
    internal int FailedCount=>System.Threading.Volatile.Read(ref failedCount);
    private EmbeddedTranslationQueueSnapshot snapshot=new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> recentRuntimeSources=new();
    internal string[] RecentRuntimeSources(ApiSettings settings)=>
        settings.TranslationEditionId==cacheSettings.TranslationEditionId&&MixedGameTranslation.SameLanguage(settings,cacheSettings)?recentRuntimeSources.ToArray():[];
    internal EmbeddedTranslationQueueSnapshot Snapshot
    {
        get
        {
            var current=Volatile.Read(ref snapshot);
            string activity=closing?ClosingText:slowLoopActivity;
            return activity.Length==0?current:current with {LoopActivity=activity};
        }
    }
    private RuntimeTranslationLine[] runtimeLines=[];
    internal RuntimeTranslationLine[] RuntimeLines=>Enabled?System.Threading.Volatile.Read(ref runtimeLines):[];
    private int? writebacksConfirmed,writebacksFailed;
    private int? nativePreprocessorHits;
    private int? activeRenderedBindings,activeCachedWaitingBindings;
    private int? nativeCapturedTexts,nativeBindings,lastVerifiedBindings,nativeWritebackPending,fontBlockedBindings,revealingBindings,fontsOwned;
    private string nativeCaptureSemantics="unknown",fontStatus="unknown";
    private GameFontRuntimeStatus fontRuntimeStatus=new();
    internal Func<int> ReconnectInterval {get;set;}=()=>10;
    internal bool Reconnecting=>providerPause.Reconnecting&&Snapshot.RetryScheduledTexts>0;
    internal bool ReconnectStopped=>providerPause.Stopped;
    internal string ReconnectStatus=>FreeServiceTraffic.Shared.Status(cacheSettings.TranslationProviderKind) is {Length:>0} freeStatus ? freeStatus : providerPause.Status(DateTime.UtcNow);
    internal void StopReconnect()=>providerPause.Stop();
    internal void RetryFailures()=>retryRequested=true;
    private sealed record Job(string[] Sources,Task<Dictionary<string,string>> Work,bool Foreground,CancellationTokenSource Cancellation,Dictionary<string,string> RequestTokens,IReadOnlyDictionary<string,string> Terms,RpgTranslationBatchProgress Progress,IReadOnlyDictionary<string,GameDialogueContext> Contexts)
    {
        // These fields belong exclusively to RunAsync, never to provider callbacks.
        internal long LocaleGeneration {get;init;}
        internal string Locale {get;init;}="";
        internal readonly HashSet<string> Delivered=new(StringComparer.Ordinal);
        internal Dictionary<string,string> Slots {get;init;}=new(StringComparer.Ordinal);
        internal readonly Dictionary<string,(string Slot,string Longer)> Growth=new(StringComparer.Ordinal);

        internal bool Lookahead {get;init;}
        internal Dictionary<string,string> SourcePaths {get;init;}=new(StringComparer.Ordinal);
        internal IEnumerable<string> PendingSources=>Sources.Where(source=>!Delivered.Contains(source));
        internal bool HasResults=>Work.IsCompleted||Progress.Accepted.IsCompletedSuccessfully;
    }
    // Observation is incremental, so older screen text must remain queued.
    // Move this poll's text ahead of it without another entry or provider call.
    internal sealed class ForegroundQueue
    {
        private readonly LinkedList<string> order=new();
        private readonly Dictionary<string,LinkedListNode<string>> nodes=new(StringComparer.Ordinal);
        internal int Count=>nodes.Count;
        internal bool Contains(string source)=>nodes.ContainsKey(source);
        internal bool Enqueue(string source)
        {if(nodes.ContainsKey(source))return false;nodes[source]=order.AddLast(source);return true;}
        internal void Promote(IReadOnlyList<string> current)
        {
            for(int i=current.Count-1;i>=0;i--)
                if(nodes.TryGetValue(current[i],out var node)){order.Remove(node);order.AddFirst(node);}
        }
        // The KAG table is bounded at the producer. Keep its membership until
        // an epoch/locale reset, including while a name waits for terminology.
        // Membership alone never enqueues a second job after dispatch.
        private HashSet<string>? boundCaptions;
        internal void EnqueueBoundCaption(string source)
        {
            (boundCaptions??=new(StringComparer.Ordinal)).Add(source);
            Enqueue(source);
        }
        internal void ClearPredictions()
        {
            if(boundCaptions is null){Clear();return;}
            TrimPredictions(0);
        }
        private void TrimPredictions(int limit)
        {
            if(boundCaptions is null)
            {
                while(nodes.Count>limit)Remove(order.Last!.Value);
                return;
            }
            int predictions=0;
            for(var node=order.First;node!=null;)
            {
                var next=node.Next;
                if(!boundCaptions.Contains(node.Value)&&++predictions>limit)Remove(node.Value);
                node=next;
            }
        }
        // Only speculative sources have a limit. Observation, display receipts
        // and the retry ledger remain independent, so skipping pages cannot
        // drop a line seen on screen or let a prediction bypass retry backoff.
        internal const int PreviewLimit=48;
        internal void PreferPreview(IReadOnlyList<string> latest)
        {
            int count=Math.Min(latest.Count,PreviewLimit);
            for(int i=count-1;i>=0;i--)
            {
                string source=latest[i];
                if(nodes.TryGetValue(source,out var node)){order.Remove(node);order.AddFirst(node);}
                else nodes[source]=order.AddFirst(source);
            }
            if(nodes.Count>PreviewLimit)TrimPredictions(PreviewLimit);
        }
        internal string Peek()=>order.First!.Value;
        internal string Dequeue()
        {var node=order.First!;order.RemoveFirst();nodes.Remove(node.Value);return node.Value;}
        internal void Remove(string source)
        {if(nodes.Remove(source,out var node))order.Remove(node);}
        internal void Clear(){nodes.Clear();order.Clear();boundCaptions=null;}
    }
    private sealed class PendingWritebacks
    {
        private readonly ForegroundQueue order=new();
        private readonly ForegroundQueue age=new();
        private readonly Dictionary<string,string> values=new(StringComparer.Ordinal);
        private readonly Dictionary<string,string> accepted=new(StringComparer.Ordinal);
        private int pages;
        // One unanswered receipt must not throttle unrelated lines.
        private readonly Dictionary<string,(string Text,int Attempts,long Due)> retries=new(StringComparer.Ordinal);
        internal bool Ready=>values.Count>retries.Count||values.Keys.Any(key=>!retries.TryGetValue(key,out var retry)||retry.Due<=Environment.TickCount64);
        internal int Count=>values.Count;
        internal int AcceptedCount=>accepted.Count;
        internal bool HasReceipt(string source,string text)=>accepted.TryGetValue(source,out var acknowledged)&&acknowledged==text;
        internal void Set(string source,string text)
        {
            if(accepted.TryGetValue(source,out var previous)&&previous==text)
            {values.Remove(source);order.Remove(source);age.Remove(source);retries.Remove(source);return;}
            if(retries.TryGetValue(source,out var retry)&&retry.Text!=text)retries.Remove(source);
            values[source]=text;order.Enqueue(source);age.Enqueue(source);
        }
        internal void Promote(IReadOnlyList<string> current)=>order.Promote(current);
        internal void ForgetAcceptance()=>accepted.Clear();
        internal void Clear(){values.Clear();order.Clear();age.Clear();accepted.Clear();pages=0;retries.Clear();}
        internal void KeepOnly(Func<string,bool> allowed)
        {foreach(var source in values.Keys.Where(source=>!allowed(source)).ToArray()){values.Remove(source);order.Remove(source);age.Remove(source);retries.Remove(source);}}
        internal void Accepted(JsonArray entries)
        {
            foreach(var entry in entries)
            {
                string source=entry!["source"]!.GetValue<string>(), text=entry["text"]!.GetValue<string>();
                accepted[source]=text;
                retries.Remove(source);
                if(values.GetValueOrDefault(source)==text)Set(source,text);
            }
        }
        internal void Retry(JsonArray entries)
        {
            // Polls may be incremental. A missing/partial cache receipt must not
            // silently lose the only event for a translated visible label.
            foreach(var entry in entries)
            {
                string source=entry!["source"]!.GetValue<string>();
                string text=entry["text"]!.GetValue<string>();
                if(values.TryGetValue(source,out var newer)&&newer!=text)continue;
                Set(source,text);
                if(!values.ContainsKey(source))continue;
                int attempts=Math.Min(4,1+retries.GetValueOrDefault(source).Attempts);
                retries[source]=(text,attempts,Environment.TickCount64+125*(1<<attempts));
            }
        }
        internal JsonArray TakePage()
        {
            var entries=new JsonArray();int bytes=0,examined=0;
            if(order.Count==0||!Ready)return entries;
            int remaining=order.Count;
            long now=Environment.TickCount64;
            // Some bridges cannot confirm source-cache acceptance. Keep their
            // current retry path, but reserve every fourth page for the oldest
            // unsent values so a repeated full-screen snapshot cannot starve it.
            var selection=++pages%4==0?age:order;
            while(remaining-->0&&entries.Count<128&&examined<128)
            {
                string source=selection.Peek();
                if(retries.TryGetValue(source,out var retry)&&now<retry.Due)
                {
                    selection.Dequeue();selection.Enqueue(source);
                    continue;
                }
                var node=new JsonObject{["source"]=source,["text"]=values[source]};
                int size=Encoding.UTF8.GetByteCount(node.ToJsonString());
                if(entries.Count>0&&bytes+size>42000)break;
                order.Remove(source);age.Remove(source);values.Remove(source);examined++;
                // Preserve the bridge's existing single-entry safety limit.
                if(size<60000){entries.Add(node);bytes+=size;}
            }
            return entries;
        }
    }
    internal RpgTranslationSession(IGameDataConnection connection,string exe,ApiSettings settings,Func<string,ApiSettings,CancellationToken,Task<string>> translate,EmbeddedTranslationOptions? options=null)
    {
        this.connection=connection;this.exe=exe;
        lineHistory=new(requestBudget);
        if(connection is WolfTranslationConnection wolfDisplay)wolfDisplay.ConfigureDisplay(settings);
        characters=GameCharacterProfiles.For(exe);
        latencyGameId=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant())));
        this.options=options??EmbeddedTranslationOptions.ForLegacy(exe);
        rpgFeatures=RpgSessionFeatures.For(this.options);
        pageEvidence=new(exe,latencyGameId,latencySession,this.options.Syntax.ToString(),connection.GetType().Name,settings);
        this.translate=AllowProvider?translate:(_,_,_)=>Task.FromException<string>(new InvalidOperationException("当前译文视图只读取缓存。"));
        languagePolicy=new(settings,exe);
        var requestSettings=ApiSettingsSnapshot.Copy(settings);
        requestSettings.SourceLanguage=SourceLanguageMode.Auto;
        singleSettings=ApiSettingsSnapshot.Copy(requestSettings);batchSettings=ApiSettingsSnapshot.Copy(requestSettings);
        cacheSettings=ApiSettingsSnapshot.Copy(settings);
        fieldFormats.Language=cacheSettings.TargetLanguage;
        preloadObservations=new(exe,cacheSettings);
        ReadDisplayFunctions=token=>RenpyTranslationText.EnsurePlaybackProof(exe,cacheSettings,token);
        localeTranslations=SourceLocaleTranslations.For(exe,cacheSettings);localeTranslations.Begin(SourceLocale);
        enhancementRevocation=cacheSettings.CharacterGenderEnhancementEpoch.Cancellation.Token.Register(()=>
        {
            if(!CharacterGenderEnhancementPolicy.Selected(cacheSettings))return;
            if(Enabled)runningWhenEnhancementRevoked=true;
            lifetime.Cancel();
        });
        workspace=TranslationWorkspaceStore.For(exe,settings);workspaceDocument=EffectiveWorkspace();skippedMessageLines=workspace.UserSkippedSources();
        RpgTranslationPrompts.Configure(requestSettings,singleSettings,batchSettings);
    }
    internal Func<CancellationToken,Task<CatalogPreviewLoader.Preview>>? ReadAheadCatalog;
    internal Action? PublishTranslationFile;
    internal Action? BeforeTranslationCacheWrite { get; set; }
    internal volatile int EntryCatalogRemaining;
    internal volatile string EntryCatalogStatus="";
    private int entryCheckVersion;
    internal Func<CancellationToken,IReadOnlySet<string>?> ReadDisplayFunctions {get;init;}
    private Task<IReadOnlySet<string>?>? displayProofWork;
    private bool displayProofUnavailable;
    private readonly Dictionary<string,string> uncheckedDisplayNative=new(StringComparer.Ordinal),uncheckedDisplayCache=new(StringComparer.Ordinal);
    private bool AwaitDisplayProof(string source)=>(displayProofWork is not null||displayProofUnavailable)&&RenpyTranslationText.PossibleDisplayArgument(source);
    private sealed record EntryRead(int Version,string[] Sources);
    private EntryRead? entryRead;
    private async Task CheckEntryCatalog()
    {
        if(ReadAheadCatalog is null)return;
        if(GameNativeLocalization.OnlyVisible(exe,cacheSettings,activeLocale:languagePolicy.Tracker.LiveLocale))
        {
            Interlocked.Increment(ref entryCheckVersion);Volatile.Write(ref entryRead,null);
            EntryCatalogRemaining=0;EntryCatalogStatus=GameNativeLocalization.Notice(cacheSettings.TargetLanguage);return;
        }
        int version=Interlocked.Increment(ref entryCheckVersion);
        EntryCatalogStatus=UiLanguage.Text("正在检查可提前翻译的原文…");
        try
        {
            var read=await ReadAheadCatalog(lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            if(version!=Volatile.Read(ref entryCheckVersion))return;
            int total=read.Sources.Length;
            EntryCatalogStatus=total==0?UiLanguage.Text("当前语言范围内没有可提前翻译的原文。"):
                UiLanguage.Format($"进入时已译 {read.Ready:N0} / {total:N0} 句，可提前补译 {total-read.Ready:N0} 句。");
            if(!read.Catalog.Complete)EntryCatalogStatus+=" "+UiLanguage.Text("仅统计已读资源。");
            EntryCatalogRemaining=total-read.Ready;
            if(version==Volatile.Read(ref entryCheckVersion))
                Volatile.Write(ref entryRead,new EntryRead(version,read.Sources));
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception ex){if(version!=Volatile.Read(ref entryCheckVersion))return;EntryCatalogStatus=UiLanguage.Text("原文检查未完成。可在离线预译中重新读取。");AppLog.Write("entry-catalog",SafeDiagnosticOutput.ExceptionSummary(ex));}
    }
    internal Task StartAsync()=>Task.Run(async()=>
    {
        try
        {
            if(drainingSessions.TryGetValue(exe,out var previous))
                await previous.WaitAsync(lifetime.Token).ConfigureAwait(false);
            using var proof=UsesRenpy?RenpyTranslationText.ForGame(exe):null;
            if(proof is not null&&!RenpyTranslationText.HasPlaybackProof)
            {
                // A first offline scan also verifies which Python functions display
                // their string argument. Plain screen text can start immediately.
                displayProofWork=Task.Run(async()=>{
                    await CheckEntryCatalog();
                    lifetime.Token.ThrowIfCancellationRequested();
                    return ReadDisplayFunctions(lifetime.Token);
                },lifetime.Token);
            }
            bool separateEntryCheck=displayProofWork is null;
            await StartCoreAsync();
            if(separateEntryCheck)_=CheckEntryCatalog();
        }
        catch(Exception startupError)
        {
            lifetime.Cancel();
            // Startup cache may already be visible. A failed prepare/apply must
            // restore it too, even before the polling worker has been created.
            RestorePending=options.StartupCache;
            if(connection.Connected)
                try{presentation.Read(await connection.RequestAsync(new(){["op"]="translationDisable"}));RestorePending=false;}
                catch(Exception restoreError)
                {
                    Enabled=false;Status=WithCacheWarning("翻译启动失败，原文恢复未确认："+SafeDiagnosticOutput.ExceptionSummary(restoreError));
                    if(!PreserveConnectionAfterRestore(restoreError))connection.Dispose();
                    throw new IOException(Status,new AggregateException(startupError,restoreError));
                }
            Enabled=false;
            Status=WithCacheWarning(startupError is OperationCanceledException && lifetime.IsCancellationRequested
                ?UiLanguage.Text("已取消"): EngineName+" · "+BridgeStage+" · "+UiLanguage.Text("翻译启动失败：")+
                    (startupError is GameDataOperationException?RefusalReason(startupError.Message):SafeDiagnosticOutput.ExceptionSummary(startupError)));
            if(options.StartupCache&&!connection.Connected)Status+=" · 连接已断开，原文恢复未确认";
            throw;
        }
    });
    private RpgStartupChecks? LoadStartupState()
    {
        using var dialect=GameTranslationLiterals.ForGame(exe);
        lifetime.Token.ThrowIfCancellationRequested();
        if(RestorePending)throw new UnityRestoreUnconfirmedException();
        languagePolicy.NativeTargetVisible=GameNativeLocalization.TargetOnScreen(exe,cacheSettings,"");
        nativeLabels=options.Adapter is "unity-mono" or "unity-il2cpp"&&options.EditionPlayback==null&&
            options.CacheScope==TranslationCacheScope.Native&&languagePolicy.NativeTargetVisible&&
            !GameNativeLocalization.FullTranslation(exe)&&Path.GetDirectoryName(exe) is {Length:>0} gameFolder
            ?UnityLocaleLabels.Read(gameFolder,GameNativeLocalization.Locale(cacheSettings.TargetLanguage),lifetime.Token):null;
        characters.BeginSession();
        Status="正在准备已有译文…";
        StartupStep("cache-read-begin");
        var checks=rpgFeatures.Startup&&options.CacheScope==TranslationCacheScope.Native?new RpgStartupChecks(exe,cacheSettings,workspaceDocument,languagePolicy):null;
        var loaded=RpgTranslationCache.Normalize(RpgTranslationCache.Load(exe,cacheSettings,options.CacheScope,checks),options.Syntax);cachePath=loaded.Path;
        if(options.CacheScope==TranslationCacheScope.Native)templates.Bind(cachePath);
        pageEvidence.Prepared=loaded.PreparedSources;
        preparedDecorationLiterals=loaded.PreparedLiterals;
        decorations.UsePreparedLiterals(preparedDecorationLiterals);
        preparedChoices=GameDialogueContextCache.Load(CatalogTranslationPreparation.PathFor(exe,cacheSettings)+".choice-context-v1.json");
        dialogueContexts.Clear();dialogueCache=GameDialogueContextCache.Load(cachePath+".dialogue-context-v1.json");
        dialogueRoleCache=GameDialogueRoles.Applies(cacheSettings)?GameDialogueRoleCache.Load(cachePath+".dialogue-roles-v2.json"):new();
        preparedDialogueRoleCache=GameDialogueRoles.Applies(cacheSettings)?GameDialogueRoleCache.Load(CatalogTranslationPreparation.RolePathFor(exe,cacheSettings)):new();
        characterCache=GameCharacterTranslationCache.Load(cachePath+".characters-v1.json");
        preparedCharacterCache=GameCharacterTranslationCache.Load(CatalogTranslationPreparation.CharacterPathFor(exe,cacheSettings));
        InitializeCharacterRuntime();
        dirty=loaded.NeedsSave;
        nativeGlossary=TranslationGlossaryCache.Load(cachePath,loaded.Receipts);
        StartupStep("cache-read");
        var invalidCache=new List<TranslationWorkspaceStore.Issue>();
        var previousIssues=workspace.Issues().GroupBy(p=>p.Source,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Last(),StringComparer.Ordinal);
        requestBudget.Attach(workspace,cacheSettings,options.Syntax,SourceLocale,previousIssues.Values,workspaceDocument.Terms);
        roleBlockedSources=new(previousIssues.Keys,StringComparer.Ordinal);
        var revalidatedIssues=new Dictionary<string,TranslationWorkspaceStore.Issue>(StringComparer.Ordinal);
        void RevalidatePreviousIssue(string source,string value,string reason,TranslationGlossaryCache receipts)
        {
            if(reason.Length!=0||workspaceDocument.Manual.ContainsKey(source)||workspaceDocument.Requests.ContainsKey(source)
                ||!receipts.Matches(source,value,workspaceDocument.Terms))return;
            if(previousIssues.TryGetValue(source,out var old)&&old.Soft&&old.TextHash==TranslationAttemptStatus.TextHash(value)
                &&old.TermStamp==TranslationGlossary.Stamp(workspaceDocument.Terms,source))revalidatedIssues[source]=old;
        }
        void RestoreProvisional(string source,string value,string reason)
        {
            provisional.Add(source);
            var old=previousIssues.GetValueOrDefault(source);
            bool same=old is not null&&old.Soft&&old.TextHash==TranslationAttemptStatus.TextHash(value)&&old.TermStamp==TranslationGlossary.Stamp(workspaceDocument.Terms,source);
            int attempts=same&&(old!.RetryScope.Length==0||requestBudget.Restored(source))?Math.Clamp(old.Attempts,0,4):0;
            if(attempts>0)failures[source]=(attempts,attempts>=4?DateTime.MaxValue:DateTime.UtcNow,reason);
            invalidCache.Add(same?old!:TranslationAttemptStatus.Evidence(source,reason,attempts,value,workspaceDocument.Terms,true));
        }
        foreach(var pair in loaded.Entries)
        {
            if(AwaitDisplayProof(pair.Key)){uncheckedDisplayNative[pair.Key]=pair.Value;continue;}
            string reason=checks is not null&&(skippedMessageLines.Count==0||!pair.Key.Contains('\n'))?checks.Reason(pair.Key,pair.Value):
                AutomaticTranslationQuality.Reason(pair.Key,pair.Value,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines);
            // Offline filters and mixed-language spans stay untouched. A
            // verified display label must pass the same checks it passed
            // when the running game requested it in the first place.
            if(reason=="language-boundary"&&options.Adapter==KiriLivePatch.Id&&connection is KiriLiveConnection kiri
                &&options.CacheScope==TranslationCacheScope.Native&&localeTranslations.IsDefault(SourceLocale)
                &&!workspaceDocument.Manual.ContainsKey(pair.Key)&&!workspaceDocument.Requests.ContainsKey(pair.Key)
                &&!skippedMessageLines.Contains(pair.Key)&&languagePolicy.AllowsVisibleText(pair.Key)
                &&kiri.CanReuseCaption(pair.Key,pair.Value,cacheSettings,singleSettings,nativeGlossary,workspaceDocument.Terms,options.Syntax))
                reason="";
            var manual=TranslationWorkspaceStore.Manual(workspaceDocument,pair.Key,options.Syntax,options.CatalogBoundOnly);
            if(TranslationWorkspaceStore.Valid(pair.Key,pair.Value,options.Syntax,options.CatalogBoundOnly)&&
                (manual is not null||AutomaticTranslationQuality.Displayable(pair.Key,pair.Value,reason)
                    ||!nativeGlossary.Matches(pair.Key,pair.Value,workspaceDocument.Terms)&&AutomaticTranslationQuality.Valid(pair.Key,pair.Value,cacheSettings,null,options.Syntax)))
            {
                RememberNative(pair.Key,pair.Value);
                if(manual is null&&AutomaticTranslationQuality.Soft(reason))RestoreProvisional(pair.Key,pair.Value,reason);
                else RevalidatePreviousIssue(pair.Key,pair.Value,reason,nativeGlossary);
            }
            else
            {
                dirty=true;
                invalidCache.Add(new(pair.Key,"已有自动译文未通过检查："+TranslationAttemptStatus.Reason(reason)+"；读取原句后将自动补译。",DateTime.UtcNow));
            }
        }
        RefreshBoundaryAliases();
        var displayLoaded=RpgTranslationCache.Normalize(RpgTranslationCache.LoadDisplay(exe,cacheSettings,options.CacheScope),options.Syntax);displayCachePath=displayLoaded.Path;
        displayGlossary=TranslationGlossaryCache.Load(displayCachePath,displayLoaded.Receipts);
        dirty|=displayLoaded.NeedsSave;
        foreach(var pair in displayLoaded.Entries)
            if(AwaitDisplayProof(pair.Key))uncheckedDisplayCache[pair.Key]=pair.Value;
            else if(RpgTranslationText.ValidCachedPair(pair.Key,pair.Value,options.Syntax)&&AutomaticTranslationQuality.Displayable(pair.Key,pair.Value,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines))
            {
                displayCache[pair.Key]=pair.Value;
                string reason=AutomaticTranslationQuality.Reason(pair.Key,pair.Value,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines);
                if(AutomaticTranslationQuality.Soft(reason)&&
                    !(cache.TryGetValue(pair.Key,out var nativeValue)&&nativeGlossary.Matches(pair.Key,nativeValue,workspaceDocument.Terms)&&
                      AutomaticTranslationQuality.Valid(pair.Key,nativeValue,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines)))
                    RestoreProvisional(pair.Key,pair.Value,reason);
                else if(!cache.TryGetValue(pair.Key,out var preferred)||!nativeGlossary.Matches(pair.Key,preferred,workspaceDocument.Terms)
                    ||!AutomaticTranslationQuality.Valid(pair.Key,preferred,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines))
                    RevalidatePreviousIssue(pair.Key,pair.Value,reason,displayGlossary);
            }
            else dirty=true;
        if(options.CacheScope==TranslationCacheScope.Native)
            foreach(var issue in previousIssues.Values)
            {
                if(!GameTranslationLiterals.CanRecoverNumber(issue,workspaceDocument,cacheSettings,options.Syntax)
                    ||AwaitDisplayProof(issue.Source)||EffectiveContext(issue.Source)!=null||
                    options.CatalogBoundOnly&&!UnrealTranslationConnection.ValidPair(issue.Source,issue.Reply))continue;
                if(cache.TryGetValue(issue.Source,out var existing))
                {
                    if(existing==issue.Reply&&nativeGlossary.Matches(issue.Source,existing,workspaceDocument.Terms))
                        revalidatedIssues[issue.Source]=issue;
                    continue;
                }
                if(displayCache.ContainsKey(issue.Source))continue;
                RememberNative(issue.Source,issue.Reply);nativeGlossary.Accept(issue.Source,issue.Reply,workspaceDocument.Terms);dirty=true;
                // Retire the old issue on a later read after its result is durable.
            }
        StartupStep("stored-check");
        if(invalidCache.Count>0||revalidatedIssues.Count>0)
            workspace.RecordRevalidatedIssues(invalidCache,revalidatedIssues.Values,workspaceDocument.Revision);
        StartupStep("issue-record");
        if(options.CacheScope==TranslationCacheScope.Screen)
        {
            // Read-only reuse is safe for an explicitly opened screen overlay.
            // Never save this sidecar over the native queue's files or promote
            // OCR text into native startup/writeback permissions.
            foreach(var nativeLoaded in new[]{RpgTranslationCache.Load(exe,cacheSettings),RpgTranslationCache.LoadDisplay(exe,cacheSettings)})
            {
                var receipts=TranslationGlossaryCache.Load(nativeLoaded.Path,nativeLoaded.Receipts);
                foreach(var pair in nativeLoaded.Entries)
                    if(receipts.Matches(pair.Key,pair.Value,workspaceDocument.Terms)&&RpgTranslationText.ValidCachedPair(pair.Key,pair.Value,options.Syntax)
                        &&AutomaticTranslationQuality.Valid(pair.Key,pair.Value,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines)&&displayCache.TryAdd(pair.Key,pair.Value))
                    {displayGlossary.Accept(pair.Key,pair.Value,workspaceDocument.Terms);dirty=true;}
            }
        }
        var removed=AutomaticGlossaryRemovals.For(workspace,workspaceDocument);
        foreach(var p in cache)
            if(nativeGlossary.AdvanceRemoved(p.Key,p.Value,removed,workspaceDocument)||!workspaceDocument.Requests.ContainsKey(p.Key)&&nativeGlossary.TryAdvance(p.Key,p.Value,workspaceDocument.Terms,cacheSettings,options.Syntax))dirty=true;
        foreach(var p in displayCache)
            if(displayGlossary.AdvanceRemoved(p.Key,p.Value,removed,workspaceDocument)||!workspaceDocument.Requests.ContainsKey(p.Key)&&displayGlossary.TryAdvance(p.Key,p.Value,workspaceDocument.Terms,cacheSettings,options.Syntax))dirty=true;
        // Revisit only stale native Gal entries. Unchanged games and other
        // adapters neither read the review log nor rescan their dictionaries.
        var additions=options.CacheScope==TranslationCacheScope.Native&&GalRuntime.Handles(options.Adapter)
            ?new Lazy<IReadOnlyDictionary<string,string>>(()=>TranslationGlossaryCache.AutomaticAdditions(workspace)):null;
        foreach(var p in cache)
        {
            if(nativeGlossary.Matches(p.Key,p.Value,workspaceDocument.Terms))continue;
            if(additions!=null&&!provisional.Contains(p.Key)&&!failures.ContainsKey(p.Key)&&!skippedMessageLines.Contains(p.Key)
                &&!dialogueContexts.TryGet(p.Key,out _)&&!HasRoleContext(p.Key)
                &&nativeGlossary.TryAdoptAutomaticName(p.Key,p.Value,workspaceDocument,cacheSettings,options.Syntax,additions))
                dirty=true;
            else staleGlossary.Add(p.Key);
        }
        TranslationMemory.Publish(exe,cacheSettings,options.CacheScope,false,cache,nativeGlossary.ForSources(cache));
        TranslationMemory.Publish(exe,cacheSettings,options.CacheScope,true,displayCache,displayGlossary.ForSources(displayCache));
        foreach(var p in displayCache)if(!displayGlossary.Matches(p.Key,p.Value,workspaceDocument.Terms)&&
            !(cache.TryGetValue(p.Key,out var nativeValue)&&nativeGlossary.Matches(p.Key,nativeValue,workspaceDocument.Terms)&&
              AutomaticTranslationQuality.Valid(p.Key,nativeValue,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines)))staleGlossary.Add(p.Key);
        foreach(var p in dialogueCache.ForEditor(cacheSettings,workspaceDocument.Terms,options.Syntax))
            if(!AutomaticTranslationQuality.Valid(p.Key,p.Value,cacheSettings,workspaceDocument.Terms,options.Syntax,skippedMessageLines))provisional.Add(p.Key);
        // Preparation is a game-thread operation too. Switching away after its
        // publication can leave the receipt pending for as long as the game is
        // paused. Let the worker own it, just like polling and writeback, so
        // catalogue extraction, provider jobs and cache saves can start now.
        // PollBridgeAsync still enforces prepare -> enable -> epoch before any
        // writeback, and the worker restores originals if preparation fails.
        checks?.Save();
        StartupStep("cache-ready");
        return checks;
    }
    private Task StartCoreAsync()
    {
        if(!warmed)LoadStartupState();
        warmed=false;
        Status="正在后台读取文本并准备译文…";
        Enabled=true;StartupStep("worker-start");worker=Task.Run(RunAsync);
        return Task.CompletedTask;
    }
    // Acknowledgement is scoped to this bridge. A language/script match alone
    // cannot distinguish a Japanese source from a translated caption.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> deliveredText=new(StringComparer.Ordinal);
    private void RememberDelivered(JsonArray entries)
    {
        foreach(var row in entries)
        {
            if(row?["source"]?.GetValue<string>() is not {} source||row["text"]?.GetValue<string>() is not {} target)continue;
            lineHistory.Delivery(source,target,LineState.Accepted);
            var key=DisplayBoundaryAliases.Key(target);
            if(key.Length>0&&key!=DisplayBoundaryAliases.Key(source)&&deliveredText.Count<100000)deliveredText.TryAdd(key,0);
        }
    }
    private void AcceptPending(JsonElement result,JsonArray entries,int epoch,PendingWritebacks pending)
    {
        if(TranslationRequestReceipt.Stale(result)){
            var error=TranslationRequestReceipt.Rejected("liveApply","translationApply",epoch,result,"stale");
            if(retryingLive)throw error;
            retryingLive=true;
            pending.Retry(entries);
            // A newly negotiated epoch may already have superseded this batch.
            if(!bridgeExactPrime||bridgePrepareEpoch==epoch)ResetPreparation();
            return;
        }
        retryingLive=false;
        // Godot/Ren'Py count accepted cache rows as "applied", RPG uses
        // "accepted", and Unity explicitly returns "stored". This confirms
        // bridge cache acceptance only, never successful control rendering.
        // Legacy Unreal replies count identities. A newer explicit "stored"
        // receipt counts source pairs independently of native control writes.
        if(!options.CatalogBoundOnly||EmbeddedWritebackReceipt.Count(result,"stored") is not null)
        {
            if(EmbeddedWritebackReceipt.SourcePairsStored(result,epoch,entries,options.Syntax,options.CatalogBoundOnly)){pending.Accepted(entries);RememberDelivered(entries);}
            else{
                foreach(var entry in entries)presentation.Discard("bridgeRejected",entry!["source"]!.GetValue<string>());
                pending.Retry(entries);
            }
        }
        ReadWritebackCounts(result);
    }
    private void ReadWritebackCounts(JsonElement result)
    {
        latency.ReadRuntime(result);
        fontRuntimeStatus=fontRuntimeStatus.Read(result);
        if(EmbeddedWritebackReceipt.Count(result,"writebacksConfirmed") is {} confirmed)writebacksConfirmed=confirmed;
        if(EmbeddedWritebackReceipt.Count(result,"writebacksFailed") is {} failed)writebacksFailed=failed;
        if(EmbeddedWritebackReceipt.Count(result,"nativePreprocessorHits") is {} projected)nativePreprocessorHits=projected+(EmbeddedWritebackReceipt.Count(result,"legacyProjectionHits")??0);
        if(EmbeddedWritebackReceipt.Count(result,"activeRenderedBindings") is {} activeRendered)activeRenderedBindings=activeRendered;
        if(EmbeddedWritebackReceipt.Count(result,"activeCachedWaitingBindings") is {} activeWaiting)activeCachedWaitingBindings=activeWaiting;
        if(EmbeddedWritebackReceipt.Count(result,"rawCaptureCount") is {} captured)nativeCapturedTexts=captured;
        if(EmbeddedWritebackReceipt.Count(result,"bindings") is {} bindings)nativeBindings=bindings;
        if(EmbeddedWritebackReceipt.Count(result,"lastVerifiedBindings") is {} verified)lastVerifiedBindings=verified;
        if(EmbeddedWritebackReceipt.Count(result,"writebackPending") is {} pending)nativeWritebackPending=pending;
        if(EmbeddedWritebackReceipt.Count(result,"fontBlockedBindings") is {} blocked)fontBlockedBindings=blocked;
        if(EmbeddedWritebackReceipt.Count(result,"revealingBindings") is {} revealing)revealingBindings=revealing;
        if(EmbeddedWritebackReceipt.Count(result,"fontsOwned") is {} fonts)fontsOwned=fonts;
        if(result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("rawCaptureCountSemantics",out var semantics)&&semantics.ValueKind==JsonValueKind.String)
            nativeCaptureSemantics=SafeDiagnosticOutput.Summary(semantics.GetString()??"unknown");
        if(result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("fontStatus",out var font)&&font.ValueKind==JsonValueKind.String)
            fontStatus=SafeDiagnosticOutput.Summary(font.GetString()??"unknown");
    }
    private Task originIndexWork=Task.CompletedTask;
    private bool remoteOriginsIndexed;
    private int prefixProjectionChanged;
    internal void ReloadRestoredPrefixes()=>Interlocked.Exchange(ref prefixProjectionChanged,1);
    private void InspectTypingPrefixes(IEnumerable<string> sources,bool partial)
    {
        var paths=RemovedTypingPrefixes.Paths(exe,cacheSettings,options.CacheScope);
        if(!paths.Any(RemovedTypingPrefixes.NeedsInspection))return;
        var authored=sources.ToHashSet(StringComparer.Ordinal);
        foreach(string source in authored.ToArray())
            foreach(string line in source.Split('\n'))authored.Add(line.TrimEnd('\r'));
        var doc=EffectiveWorkspace();
        var protect=doc.Manual.Keys.Concat(doc.Requests.Keys).ToHashSet(StringComparer.Ordinal);
        foreach(var locale in doc.ManualBySource.Values){protect.UnionWith(locale.Manual.Keys);protect.UnionWith(locale.Requests.Keys);}
        var prepared=CatalogTranslationPreparation.Read(exe,cacheSettings);
        if(prepared is not null)protect.UnionWith(prepared.Entries.Keys);
        foreach(string path in paths)RemovedTypingPrefixes.Inspect(path,authored,protect,partial);
        ReloadRestoredPrefixes();
    }
    private void QueueOriginIndex(RpgTextCatalogResult value)
    {
        var settings=ApiSettingsSnapshot.Copy(cacheSettings);
        originIndexWork=originIndexWork.ContinueWith(previous=>
        {
            _=previous.Exception;
            TranslationOriginIndex.TrySave(exe,settings,value);
        },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
    }
    private DateTime nextTranslationFileSave;
    private Task<Exception?>? cacheSaveWork;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,long> pendingPersistence=new(StringComparer.Ordinal);
    private long writeRevision;
    private KeyValuePair<string,long>[] savingSources=[];
    internal int UnsavedTranslationCount=>pendingPersistence.Count;
    private void MarkTranslationChanged(string source)=>pendingPersistence[source]=Interlocked.Increment(ref writeRevision);

    private bool BeginCacheSave(bool finalAttempt=false)
    {
        if(cacheSaveWork is not null||!(dirty||roleDirty||characterDirty)||!finalAttempt&&DateTime.UtcNow<nextCacheSaveAttempt)return false;
        bool saveNative=dirty,saveRoles=roleDirty,saveCharacters=characterDirty;
        savingNativeCache=saveNative;savingRoleCache=saveRoles;
        savingCharacterCache=saveCharacters;
        var nativeSnapshot=new Dictionary<string,string>(cache,StringComparer.Ordinal);
        var linkedChanges=versionChanges.ToArray();
        var dialogueSnapshot=dialogueCache.Snapshot();
        var roleSnapshot=dialogueRoleCache.Snapshot();
        var characterSnapshot=characterCache.Snapshot();
        var displaySnapshot=new Dictionary<string,string>(displayCache,StringComparer.Ordinal);
        // Preserve pre-existing entries while formatter evidence is unavailable,
        // including if the session ends before the offline scan finishes.
        foreach(var pair in uncheckedDisplayNative)nativeSnapshot.TryAdd(pair.Key,pair.Value);
        foreach(var pair in uncheckedDisplayCache)displaySnapshot.TryAdd(pair.Key,pair.Value);
        var nativeReceipts=nativeGlossary.ForSources(nativeSnapshot);var displayReceipts=displayGlossary.ForSources(displaySnapshot);
        dirty=false;roleDirty=false;characterDirty=false; // Later arrivals remain independently dirty.
        savingSources=pendingPersistence.ToArray();
        cacheSaveWork=Persist();return true;
        async Task<Exception?> Persist()
        {
            try
            {
                await latency.MeasureAsync(TranslationLatency.Stage.CacheSave,()=>Task.Run(()=>
                {
                    BeforeTranslationCacheWrite?.Invoke();
                    if(saveNative)
                    {
                        localeTranslations.Save();
                        RemovedTypingPrefixes.Save(cachePath,nativeSnapshot,()=>TranslationReviewHistory.SaveRuntime(workspace,cachePath,nativeSnapshot));
                        if(UsesRenpy||dialogueSnapshot.Values.Any(v=>v.ChoiceScope is not null))TranslationStorage.WriteJson(cachePath+".dialogue-context-v1.json",dialogueSnapshot);
                        TranslationStorage.WriteJson(cachePath+".glossary.json",nativeReceipts);
                        TranslationStorage.WriteJson(displayCachePath+".glossary.json",displayReceipts);
                        if(displayCachePath.Length>0)RemovedTypingPrefixes.Save(displayCachePath,displaySnapshot,()=>TranslationStorage.WriteJson(displayCachePath,displaySnapshot));
                        TranslationMemory.Publish(exe,cacheSettings,options.CacheScope,false,nativeSnapshot,nativeReceipts);
                        if(options.CacheScope==TranslationCacheScope.Native)
                        {
                            TranslationVersionLinks.Written(exe,cacheSettings,linkedChanges.ToDictionary(StringComparer.Ordinal));
                            // A newer edit to the same source can arrive while this save is running.
                            foreach(var entry in linkedChanges)
                                ((ICollection<KeyValuePair<string,string>>)versionChanges).Remove(entry);
                        }
                        TranslationMemory.Publish(exe,cacheSettings,options.CacheScope,true,displaySnapshot,displayReceipts);
                    }
                    if(saveRoles&&roleSnapshot.Count>0)
                        TranslationStorage.WriteJson(cachePath+".dialogue-roles-v2.json",roleSnapshot,32*1024*1024);
                    if(saveCharacters&&characterSnapshot.Count>0)
                    {
                        characterCache.EnsureWritable();
                        TranslationStorage.WriteJson(cachePath+".characters-v1.json",characterSnapshot,32*1024*1024);
                    }
                    return true;
                })).ConfigureAwait(false);
                if(saveNative && !finalAttempt && DateTime.UtcNow>=nextTranslationFileSave && PublishTranslationFile is {} publish)
                {
                    nextTranslationFileSave=DateTime.UtcNow.AddMinutes(1);
                    await Task.Run(publish);
                }
                return null;
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){return ex;}
        }
    }
    private void CompleteCacheSave(bool finalAttempt=false)
    {
        if(cacheSaveWork?.IsCompleted!=true)return;
        var error=cacheSaveWork.GetAwaiter().GetResult();cacheSaveWork=null;
        string relativePath=Path.GetRelativePath(AppDataPaths.Root,cachePath);
        if(error is null)
        {
            foreach(var saved in savingSources)
                ((ICollection<KeyValuePair<string,long>>)pendingPersistence).Remove(saved);
            savingSources=[];
            cacheSaveError="";nextCacheSaveAttempt=DateTime.MinValue;
            if(cacheSaveFailures>0)AppLog.Write("translation-cache",$"stage=cache-save recovered=true path={relativePath} previousFailures={cacheSaveFailures}");
            cacheSaveFailures=0;return;
        }
        dirty|=savingNativeCache;roleDirty|=savingRoleCache;characterDirty|=savingCharacterCache;cacheSaveFailures=Math.Min(cacheSaveFailures+1,30);
        int retrySeconds=Math.Min(15,1<<Math.Min(cacheSaveFailures,4));
        nextCacheSaveAttempt=DateTime.UtcNow.AddSeconds(retrySeconds);
        cacheSaveError=SafeDiagnosticOutput.Summary(SafeDiagnosticOutput.ExceptionSummary(error));
        AppLog.Write("translation-cache",$"stage=cache-save final={finalAttempt} path={relativePath} hresult=0x{error.HResult:X8} retrySeconds={retrySeconds}",error);
    }
    private async Task FlushCacheAsync()
    {
        if(cacheSaveWork is not null){await cacheSaveWork;CompleteCacheSave(true);}
        if((dirty||roleDirty||characterDirty)&&BeginCacheSave(true)){await cacheSaveWork!;CompleteCacheSave(true);}
        if(PublishTranslationFile is {} publish)await Task.Run(publish);
        try{await originIndexWork;}catch(Exception ex){AppLog.Write("translation-origins","来源索引未能保存",ex);}
    }
    private string WithCacheWarning(string status)
    {
        const string marker=" · 缓存保存失败";
        int previous=status.IndexOf(marker,StringComparison.Ordinal);
        if(previous>=0)status=status[..previous];
        string warning=CacheWarning;
        return warning.Length==0?status:status+" · "+warning+(lifetime.IsCancellationRequested?"":"（将自动重试；当前翻译继续）");
    }
    private Task RunAsync() => new SessionLoop(this).RunAsync();
    internal bool StopRequested => lifetime.IsCancellationRequested;
    internal void TraceOrigin(string origin)=>StartupStep("origin-"+origin);
    // A connection can go away without a UI StopAsync. The worker still owns
    // the last snapshot until FinishAsync completes, including the file export.
    // Never block Dispose or let an older completion remove a newer writer.
    private void TrackCacheDrain(Task? work)
    {
        if(work is null||work.IsCompleted)return;
        if(drainingSessions.TryGetValue(exe,out var registered)&&ReferenceEquals(registered,work))return;
        var pending=drainingSessions.AddOrUpdate(exe,work,(_,current)=>
            current.IsCompleted||ReferenceEquals(current,work)?work:Task.WhenAll(current,work));
        _=pending.ContinueWith(done=>{
            ((ICollection<KeyValuePair<string,Task>>)drainingSessions).Remove(new(exe,done));
            if(done.Exception is {} error)AppLog.Write("translation","Background session shutdown",error.GetBaseException());
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    internal async Task StopForReplacementAsync(string reason)
    {
        TraceOrigin(reason);
        if(deltaPeer is null){await StopAsync();return;}
        lifetime.Cancel();
        if(worker is not null)await worker;else await FlushCacheAsync();
        Enabled=false;
    }
    private bool ScriptPeerExited=>connection is IScriptTranslationActivity {PeerExited:true};
    internal async Task StopAsync()
    {
        closing=true;TransportLost=false;TraceOrigin("disable");
        stopOwnsFinalReport=true;
        TrackCacheDrain(worker);
        lifetime.Cancel();
        string? restoreFailure=null;
        RestorePending=options.StartupCache;
        // Restoring originals must not wait for a provider which ignores cancellation.
        try
        {
            if(connection.Connected)TranslationFrameCommands.AcceptDisable(connection,receipt=>presentation.Read(receipt));
            else if(options.StartupCache&&!ScriptPeerExited)throw new UnityRestoreUnconfirmedException();
            RestorePending=false;
        }
        catch(Exception restoreError)
        {
            restoreFailure=SafeDiagnosticOutput.ExceptionSummary(restoreError);
            if(!PreserveConnectionAfterRestore(restoreError))connection.Dispose();
            throw;
        }
        finally
        {
            // Preserve accepted cache writes. A subsequent session for this game
            // waits for their owner before loading the cache again.
            Task drain=worker??Task.Run(FlushCacheAsync);
            if(await Task.WhenAny(drain,Task.Delay(1500)).ConfigureAwait(false)==drain)
                await drain.ConfigureAwait(false);
            else TrackCacheDrain(drain);
            presentation.Report(latencySession,latencyGameId,true);
            Enabled=false;runningWhenEnhancementRevoked=false;Status=WithCacheWarning(restoreFailure is null?"已关闭翻译":"翻译任务已停止，原文恢复未确认："+restoreFailure);closing=false;
        }
    }
    public void Dispose()
    {
        TransportLost=false;
        TrackCacheDrain(worker);
        enhancementRevocation.Dispose();
        lifetime.Cancel();
        Enabled=false;runningWhenEnhancementRevoked=false;characterEnhancementTransitionPending=false;
    }
}

