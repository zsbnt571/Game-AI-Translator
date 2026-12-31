using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;

namespace ScreenshotTranslationUiTester;

// Per-game, per-target evidence for names. It is not an all-word dictionary.
// Only explicit name fields or Japanese name + honorific evidence can create an
// automatic mapping; ordinary words and ambiguous aliases remain contextual.
internal sealed class GameTerminology
{
    internal sealed record Evidence(string Sentence,string Location);
    internal sealed record Name(string Source,string Kind,Evidence[] Examples)
    {
        public string EntityKey { get; init; } = "";
    }
    private sealed record Document(int Version,Name[] Names,string[] Ignored);
    internal sealed record View(string Source,string Translation,string Kind,Evidence[] Examples,string[] Conflicts,bool KeepOriginal,bool Automatic);
    private static readonly ConcurrentDictionary<string,GameTerminology> instances=new(StringComparer.OrdinalIgnoreCase);
    private readonly TranslationWorkspaceStore store;
    private readonly string path;
    private readonly object gate=new();
    private readonly SemaphoreSlim preparation=new(1,1);
    private readonly Dictionary<string,Name> names=new(StringComparer.Ordinal);
    private readonly HashSet<string> ignored=new(StringComparer.Ordinal);
    private sealed class RequestState
    {
        internal readonly HashSet<string> Attempted=new(StringComparer.Ordinal);
        internal int TransientFailures;
        internal readonly Dictionary<string,int> OwnedSources=new(StringComparer.Ordinal);
        internal readonly HashSet<string> InFlight=new(StringComparer.Ordinal);
        internal readonly Dictionary<string,(string Text,string Stamp)> Prepared=new(StringComparer.Ordinal);
        internal int Owners;
        internal DateTime RetryAfter;
        internal int BlockedStatus;
        internal bool Blocked(DateTime now)=>BlockedStatus!=0||now<RetryAfter;
        internal void ResetFailures(){TransientFailures=0;RetryAfter=default;BlockedStatus=0;}
        internal long Generation;
    }
    private readonly Dictionary<string,RequestState> requests=new(StringComparer.Ordinal);
    private RequestState State(ApiSettings settings)
    {
        // Credentials only participate in an in-memory digest. Correcting a
        // provider/key/prompt creates a fresh retry budget in this process.
        string identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(settings))));
        lock(gate)
        {
            if(!requests.TryGetValue(identity,out var state))
            {
                if(requests.Count>=16)
                {
                    string? idle=requests.FirstOrDefault(p=>p.Value.Owners==0&&p.Value.InFlight.Count==0).Key;
                    if(idle is not null)requests.Remove(idle);
                }
                requests[identity]=state=new();
            }
            return state;
        }
    }
    internal HashSet<string> SkippedSources()
    {lock(gate)return ignored.Concat(store.Snapshot().RemovedNames.Keys).ToHashSet(StringComparer.Ordinal);}
    internal void RetryPending()
    {lock(gate)foreach(var state in requests.Values){state.Attempted.Clear();state.Prepared.Clear();state.ResetFailures();state.Generation++;}}
    // One session owns the exact sources it already translates. A dedicated
    // name request may still prepare a name found only inside another sentence.
    // Counts keep one session's disposal from releasing another session's work.
    internal sealed class SourceOwnership : IDisposable
    {
        private readonly GameTerminology owner;
        private readonly RequestState state;
        private readonly HashSet<string> sources=new(StringComparer.Ordinal);
        private bool disposed;
        private SourceOwnership(GameTerminology owner,RequestState state){this.owner=owner;this.state=state;state.Owners++;}
        internal void Add(IEnumerable<string> values)
        {lock(owner.gate){if(disposed)return;foreach(string source in values)if(sources.Add(source))state.OwnedSources[source]=state.OwnedSources.GetValueOrDefault(source)+1;}}
        public void Dispose()
        {lock(owner.gate){if(disposed)return;disposed=true;foreach(string source in sources){int remaining=state.OwnedSources[source]-1;if(remaining==0)state.OwnedSources.Remove(source);else state.OwnedSources[source]=remaining;}sources.Clear();state.Owners--;}}
        internal static SourceOwnership Create(GameTerminology owner,ApiSettings settings)
        {lock(owner.gate)return new(owner,owner.State(settings));}
    }
    internal SourceOwnership OwnSources(ApiSettings settings)=>SourceOwnership.Create(this,settings);
    internal bool IsPreparing(string source,ApiSettings settings)
    {var state=State(settings);lock(gate)return state.InFlight.Contains(source);}
    internal string[] PendingSources(ApiSettings settings)
    {var doc=store.Snapshot();lock(gate)return names.Values.Where(n=>!ignored.Contains(n.Source)&&!doc.RemovedNames.ContainsKey(n.Source)&&!doc.Terms.ContainsKey(n.Source)&&TranslationLanguagePolicy.ShouldTranslate(n.Source,settings)).Select(n=>n.Source).ToArray();}
    private bool readable=true;
    private GameTerminology(TranslationWorkspaceStore store)
    {
        this.store=store;path=store.FilePath+".names.json";
        try
        {
            if(!File.Exists(path))return;
            if(new FileInfo(path).Length>16*1024*1024){readable=false;return;}
            var doc=JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
            if(doc is null||doc.Version!=1||doc.Names is null||doc.Ignored is null||doc.Names.Length>2000||doc.Ignored.Length>4000){readable=false;return;}
            var established=store.Snapshot().Terms;bool changed=false;
            foreach(var n in doc.Names)if(n is not null&&EligibleName(n.Source)&&n.Examples is not null)
            {
                var clean=n with {Examples=n.Examples.Where(e=>e is not null).Take(4).ToArray()};
                var validated=Revalidate(clean);
                if(validated is null && established.ContainsKey(n.Source))validated=clean;
                if(validated is null){changed=true;continue;}
                if(validated.Kind!=n.Kind)changed=true;
                names.TryAdd(n.Source,validated);
            }
            ignored.UnionWith(doc.Ignored.Where(EligibleName));
            if(changed)Save();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){readable=false;AppLog.Write("game-terminology","名称资料未能读取；已有人工词语仍可使用",ex);}
    }
    internal static GameTerminology For(string exe,ApiSettings settings)=>For(TranslationWorkspaceStore.For(exe,settings));
    internal static GameTerminology For(TranslationWorkspaceStore store)=>instances.GetOrAdd(store.FilePath,_=>new(store));
    internal bool HasPending(ApiSettings settings)
    {
        var state=State(settings);var doc=store.Snapshot();lock(gate)return !state.Blocked(DateTime.UtcNow)&&names.Values.Any(n=>!ignored.Contains(n.Source)&&!doc.RemovedNames.ContainsKey(n.Source)&&!state.OwnedSources.ContainsKey(n.Source)&&!state.InFlight.Contains(n.Source)&&!state.Attempted.Contains(n.Source)&&!doc.Terms.ContainsKey(n.Source)&&!doc.Manual.ContainsKey(n.Source)&&!doc.Requests.ContainsKey(n.Source)&&TranslationLanguagePolicy.ShouldTranslate(n.Source,settings));
    }
    // This gate belongs to one game's automatic name review and one complete
    // request profile. A failed glossary must never stop a visible dialogue.
    internal string PreparationWarning(ApiSettings settings)
    {
        var state=State(settings);
        lock(gate)
        {
            if(state.BlockedStatus!=0)
                return UiLanguage.Text("统一译名已暂停。请检查方案，再到“译文与术语” → “更多”重试待准备名称。")+$" (HTTP {state.BlockedStatus})";
            return DateTime.UtcNow<state.RetryAfter?UiLanguage.Text("统一译名暂未完成，稍后自动重试。"):"";
        }
    }
    internal static DateTime NameRetryTime(DateTime now,int failures,DateTime providerDue)
    {
        var due=now.AddSeconds(Math.Min(120,10*(1<<Math.Clamp(failures-1,0,4))));
        return providerDue>due?providerDue:due;
    }
    private void FailedReview(RequestState state,long generation,ApiSettings settings,Exception error)
    {
        int status=error switch
        {
            TranslationHttpException e=>e.StatusCode,
            System.Net.Http.HttpRequestException { StatusCode:{} code }=>(int)code,
            _=>0
        };
        lock(gate)
        {
            if(state.Generation!=generation)return;
            if(status is >=400 and <500 and not (408 or 409 or 423 or 425 or 429) &&
               !TranslationProviderPause.Transient(TranslationAttemptStatus.Http(status,settings)))
                state.BlockedStatus=status;
            else
                state.RetryAfter=NameRetryTime(DateTime.UtcNow,++state.TransientFailures,
                    error is TranslationHttpException provider?provider.RetryAt:default);
        }
    }
    internal int PendingCount(ApiSettings settings)
    {var doc=store.Snapshot();lock(gate)return names.Values.Count(n=>!ignored.Contains(n.Source)&&!doc.RemovedNames.ContainsKey(n.Source)&&!doc.Terms.ContainsKey(n.Source)&&TranslationLanguagePolicy.ShouldTranslate(n.Source,settings));}
    private static bool EligibleName(string value)=>!GameTerminologyClassification.BareTitle(value)&&!GameResourcePath.IsFile(value)&&!string.IsNullOrWhiteSpace(value)&&value.Length is >=2 and <=80&&
        !Regex.IsMatch(value,@"[\r\n\x00\\{}<>\[\]⟦]|(?:https?://)|\.(?:png|ogg|wav|json|exe)$",RegexOptions.IgnoreCase)&&
        !TranslationLanguagePolicy.IsLanguageChoice(value)&&value.Any(char.IsLetter);
    private static Name? Revalidate(Name name)
    {
        bool classified=false,unknown=false;Name? accepted=null;
        foreach(var example in name.Examples)
        {
            if(Regex.IsMatch(example.Sentence,@"(?:^|;)\s*type=")&&Regex.IsMatch(example.Sentence,@"(?:^|;)\s*field="))
            {
                classified=true;int split=example.Location.LastIndexOf(" · ",StringComparison.Ordinal);
                var origin=new CatalogTextOrigin(name.Source,split>=0?example.Location[..split]:"",split>=0?example.Location[(split+3)..]:example.Location,"","wolf-database-string",Context:example.Sentence);
                string kind=GameTerminologyClassification.Kind(origin);
                if(kind.Length>0)accepted??=name with {Kind=kind};
            }
            else unknown=true;
        }
        // Missing historical provenance is not proof of an error. Only known
        // rejected schema/content removes discovery; manual rules stay separate.
        var candidate=accepted??(classified&&!unknown?null:name);
        return candidate is not null&&GameTerminologyClassification.AutomaticKind(candidate.Kind)&&GameTerminologyClassification.AcceptsContent(candidate.Source,candidate.Kind)?candidate:null;
    }
    internal static Name[] Discover(IEnumerable<string> sources,IEnumerable<CatalogTextOrigin>? origins=null)
    {
        var found=new Dictionary<string,Name>(StringComparer.Ordinal);
        void Add(string source,string kind,string sentence,string location,string entityKey="")
        {
            source=source.Trim();if(!EligibleName(source)||kind=="人物"&&!GameTerminologyClassification.SpeakerName(source)||found.Count>=2000)return;
            var evidence=new Evidence(sentence.Length>600?sentence[..600]:sentence,location.Length>220?location[..220]:location);
            if(found.TryGetValue(source,out var old))found[source]=old with {Examples=old.Examples.Append(evidence).Distinct().Take(4).ToArray()};
            else found[source]=new(source,kind,[evidence]){EntityKey=entityKey};
        }
        foreach(var origin in origins??[]){string kind=GameTerminologyClassification.Kind(origin);if(kind.Length>0)Add(origin.Text,kind,origin.Context.Length>0?origin.Context:origin.Text,origin.File+" · "+origin.Location,GameTerminologyClassification.Identity(origin));}
        // Honorifics provide a syntactic person-name boundary. Bare katakana or
        // English capitalisation alone do not make arbitrary prose a fixed term.
        foreach(string sentence in sources.Take(100000))
        {
            if(GameResourcePath.IsFile(sentence))continue;
            foreach(var place in CatalogueNameReview.PlaceNames(sentence))Add(place,"地点",sentence,"对白中的地点");
            foreach(var speaker in CatalogueNameReview.SpeakerNames(sentence))Add(speaker,"人物",sentence,"说话人行");
            foreach(var person in GameTerminologyClassification.RelatedNames(sentence))Add(person,"人物",sentence,"对白中的姓名与称谓");
            foreach (var sender in DisplayNameEvidence.Senders(sentence)) Add(sender,"人物",sentence,"发件人显示名");
            foreach(Match match in Regex.Matches(GameTranslationLiterals.Visible(sentence,EmbeddedTextSyntax.Generic),@"(?<name>[\u30a1-\u30fa\u30fc\uff66-\uff9d]{2,24}(?:[・･][\u30a1-\u30fa\u30fc\uff66-\uff9d]{2,24})?)(?:さん|ちゃん|さま|様|君|くん|殿)",RegexOptions.CultureInvariant))
                Add(match.Groups["name"].Value,"人物",sentence,"对白中的姓名与称谓");
        }
        return found.Values.ToArray();
    }
    internal void Observe(IEnumerable<string> sources,IEnumerable<CatalogTextOrigin>? origins=null)
    {
        if(!readable)return;
        ObserveDiscovered(Discover(sources,origins));
    }

    internal void ObserveDiscovered(Name[] additions)
    {
        if(!readable||additions.Length==0)return;
        lock(gate)
        {
            bool changed=false;
            foreach(var candidate in additions)
            {
                if(ignored.Contains(candidate.Source))continue;
                if(names.TryGetValue(candidate.Source,out var previous))
                {
                    var examples=previous.Examples.Concat(candidate.Examples).Distinct().Take(4).ToArray();
                    string entityKey=candidate.EntityKey.Length>0?candidate.EntityKey:previous.EntityKey;
                    if(!examples.SequenceEqual(previous.Examples)||candidate.Kind!=previous.Kind||entityKey!=previous.EntityKey){names[candidate.Source]=previous with {Examples=examples,Kind=candidate.Kind,EntityKey=entityKey};changed=true;}
                }
                else if(names.Count<2000){names[candidate.Source]=candidate;changed=true;}
            }
            if(changed)Save();
        }
        var legacy=store.Snapshot();
        var inferred=additions.Where(n=>legacy.Terms.ContainsKey(n.Source)&&!legacy.TermRules.ContainsKey(n.Source))
            .ToDictionary(n=>n.Source,n=>new TranslationGlossary.TermRule(GameTerminologyClassification.Scope(n.Kind),"legacy"),StringComparer.Ordinal);
        if(inferred.Count>0)store.InferLegacyTermRules(inferred);
    }
    internal void AdoptReviewed(IEnumerable<CatalogueNameReview.Spellings> spellings)
    {
        lock(gate)
        {
            var current=store.Snapshot(true);
            var accepted=spellings.Where(s=>!ignored.Contains(s.Source) && !current.RemovedNames.ContainsKey(s.Source) && (!current.Terms.ContainsKey(s.Source) ||
                (current.TermRules.GetValueOrDefault(s.Source)?.Origin=="automatic" && current.Terms[s.Source]!=s.Chosen))
                &&TranslationWorkspaceStore.TermValid(s.Source,s.Chosen)).DistinctBy(s=>s.Source)
                .ToArray();
            var automatic=spellings.Where(s=>!current.RemovedNames.ContainsKey(s.Source)&&(!current.Terms.ContainsKey(s.Source)||current.TermRules.GetValueOrDefault(s.Source)?.Origin=="automatic")).ToArray();
            if(!TranslationReviewHistory.WithinAutomaticLimit(store,"自动复查名称",accepted.Where(n=>current.Terms.ContainsKey(n.Source)).Select(n=>n.Source)))return;
            store.RememberReviewedNames(automatic);
            current=store.Snapshot();
            if(accepted.Length==0)return;
            var terms=accepted.ToDictionary(s=>s.Source,s=>current.OriginalPeople&&s.Kind=="人物"?s.Source:s.Chosen,StringComparer.Ordinal);
            var rules=accepted.ToDictionary(s=>s.Source,s=>new TranslationGlossary.TermRule(terms[s.Source]==s.Source?"literal":GameTerminologyClassification.Scope(s.Kind),"automatic"),StringComparer.Ordinal);
            if(!store.AdoptReviewedNames(terms,rules,current.Revision))return;
            foreach(var item in accepted)
                if(!names.ContainsKey(item.Source)&&names.Count<2000)names[item.Source]=new(item.Source,item.Kind,[]);
            Save();
        }
    }
    internal void AllowRestored(string name){lock(gate){if(ignored.Remove(name))Save();}}
    internal void RejectOrdinary(string exe,IEnumerable<string> sources,EmbeddedTextSyntax syntax,bool complete)
    {
        var doc=store.Snapshot();
        var auto=doc.Terms.Where(p=>doc.TermRules.GetValueOrDefault(p.Key)?.Origin=="automatic"&&!doc.Manual.ContainsKey(p.Key)).ToDictionary();
        string[] candidates;
        lock(gate)candidates=auto.Keys.Concat(names.Keys.Where(k=>!doc.Terms.ContainsKey(k)&&!doc.Manual.ContainsKey(k)&&!ignored.Contains(k))).Distinct().ToArray();
        if(candidates.Length==0)return;
        string[] supported;
        lock(gate)supported=names.Values.Where(n=>n.Examples.Length>0&&(n.EntityKey.Length>0||n.Examples.Any(e=>e.Location.Length>0))).Select(n=>n.Source).ToArray();
        var restored=TranslationReviewHistory.Read(store).Where(e=>(e.Action=="从备份恢复名称"||e.Action=="复核名称")&&e.NamesAfter!=null)
            .SelectMany(e=>e.NamesAfter!).Where(p=>p.Value.Text!=null&&doc.Terms.GetValueOrDefault(p.Key)==p.Value.Text).Select(p=>p.Key);
        var protectedNames=restored.ToHashSet(StringComparer.Ordinal);
        Name[] historical;lock(gate)historical=names.Values.Where(n=>n.Kind=="人物"&&n.EntityKey.Length==0&&n.Examples.Length>0
            &&n.Examples.All(e=>e.Location=="说话人行")).ToArray();
        bool checkActors=historical.Length>0;
        if(checkActors){
            foreach(var actor in GameCharacterProfiles.For(exe).Snapshot().Where(a=>!a.CharacterId.StartsWith("term:",StringComparison.Ordinal)||a.Selection!=CharacterGenderSelection.Auto))
            {
                protectedNames.Add(actor.DisplayName);
                if(actor.DisplayNames!=null)protectedNames.UnionWith(actor.DisplayNames);
            }
        }
        var excluded=CatalogueNameReview.OrdinaryNames(sources.Select(s=>CatalogueNameReview.VisibleNameEvidence(s,syntax)),candidates,complete?CatalogueNameReview.CodeNames(sources):null,supported.Concat(restored));
        excluded.UnionWith(candidates.Where(GameTerminologyClassification.BareTitle));
        lock(gate)
        {
            foreach(var n in historical)
            {
                if(protectedNames.Contains(n.Source)
                    || doc.Manual.ContainsKey(n.Source) || doc.ManualBySource.Values.Any(m=>m.Manual.ContainsKey(n.Source))
                    || doc.Requests.ContainsKey(n.Source) || doc.Terms.ContainsKey(n.Source)&&!auto.ContainsKey(n.Source))continue;
                bool Rejected(Evidence e)
                {
                    if(CatalogueNameReview.ObsoleteSpeaker(n.Source,e.Sentence))return true;
                    if(e.Sentence.Length!=600)return false;
                    var full=sources.Where(s=>s.Length>600&&s.StartsWith(e.Sentence,StringComparison.Ordinal)).Take(3).ToArray();
                    return full.Length>0 && full.All(s=>CatalogueNameReview.ObsoleteSpeaker(n.Source,s));
                }
                if(n.Examples.All(Rejected))excluded.Add(n.Source);
            }
        }
        if(complete)excluded.UnionWith(CatalogueNameReview.PrefixFragments(sources,doc.Terms.Keys,
            doc.NameKinds.Where(p=>p.Value=="人物").Select(p=>p.Key),syntax));
        if(excluded.Count==0||!TranslationReviewHistory.WithinAutomaticLimit(store,"自动移除名称",excluded))return;
        TranslationReviewBackup.Create(exe);
        RejectAutomatic(auto.Where(p=>excluded.Contains(p.Key)).ToDictionary());
        lock(gate)
        {
            var current=store.Snapshot(true);
            bool changed=false;
            foreach(string key in excluded.Where(k=>!current.Terms.ContainsKey(k)&&!current.Manual.ContainsKey(k)))
                if(names.Remove(key)){ignored.Add(key);changed=true;}
            if(changed)Save();
        }
    }
    internal void RejectAutomatic(IReadOnlyDictionary<string,string> expected)
    {
        if(expected.Count==0)return;
        lock(gate)
        {
            var before=store.Snapshot(true);
            var rejected=expected.Where(p=>before.Terms.GetValueOrDefault(p.Key)==p.Value &&
                before.TermRules.GetValueOrDefault(p.Key)?.Origin=="automatic").ToDictionary();
            if(rejected.Count==0||!TranslationReviewHistory.WithinAutomaticLimit(store,"自动移除名称",rejected.Keys))return;
            store.RemoveAutomaticTerms(rejected);
            var after=store.Snapshot(true);
            foreach(string key in rejected.Keys.Where(k=>!after.Terms.ContainsKey(k)))
            {
                names.Remove(key);
                ignored.Add(key);
            }
            Save();
        }
    }
    internal void ObserveSavedOrigins(string exe,ApiSettings settings)
    {
        try
        {
            if(TranslationOriginIndex.ReadSaved(exe,settings) is not {} doc)return;
            var origins=doc.Entries.Where(e=>e is not null).Select(e=>new CatalogTextOrigin(e.Source,e.File,e.Location,e.FileHash,e.Kind,e.Encoding,e.Container,e.Language,e.SchemaFile,e.SchemaHash,e.Context)).ToArray();
            Observe(origins.Select(e=>e.Text).Distinct(StringComparer.Ordinal),origins);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
        {AppLog.Write("game-terminology","名称来源暂未读取，现有译文仍可使用",ex);}
    }
    private void Save()
    {
        if(!readable)return;
        try{TranslationStorage.WriteJson(path,new Document(1,names.Values.ToArray(),ignored.ToArray()));}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){AppLog.Write("game-terminology","名称资料暂未保存；译文和人工更正保留",ex);}
    }
    internal void Remove(string source)
    {lock(gate){ignored.Add(source);names.Remove(source);Save();}store.SetTerm(source,null);}
    internal void Set(string source,string translation)
    {string kind;lock(gate)kind=names.GetValueOrDefault(source)?.Kind??"自定义";store.SetTerm(source,translation,GameTerminologyClassification.Scope(kind));lock(gate){ignored.Remove(source);Save();}}
    internal string[] RecognizedPeople()
    {
        lock(gate)return names.Values.Where(n=>GameTerminologyClassification.Category(n.Kind)=="人物").Select(n=>n.Source).ToArray();
    }
    internal View[] Rows(IReadOnlyDictionary<string,string> automatic)
    {
        var doc=store.Snapshot();Name[] snapshot;lock(gate)snapshot=names.Values.ToArray();
        var evidence=snapshot.ToDictionary(n=>n.Source,StringComparer.Ordinal);
        return snapshot.Select(n=>n.Source).Concat(doc.Terms.Keys).Concat(doc.RemovedNames.Keys).Distinct(StringComparer.Ordinal).OrderBy(s=>s,StringComparer.Ordinal).Select(s=>
        {
            string text=doc.Terms.GetValueOrDefault(s,"");var info=evidence.GetValueOrDefault(s);
            // Show source lines for review, never silently rewrite manual edits.
            string[] conflicts=doc.Manual.Where(p=>TranslationGlossary.Contains(p.Key,s)&&text.Length>0&&!p.Value.Contains(text,StringComparison.OrdinalIgnoreCase)).Take(4)
                .Select(p=>"人工更正保留："+p.Key+" → "+p.Value).ToArray();
            if(automatic.TryGetValue(s,out var exact)&&text.Length>0&&!exact.Equals(text,StringComparison.OrdinalIgnoreCase))conflicts=conflicts.Append("旧自动译名："+exact).ToArray();
            if(info is {EntityKey.Length:>0})
            {
                var aliases=snapshot.Where(n=>n.EntityKey==info.EntityKey&&n.Source!=s&&doc.Terms.TryGetValue(n.Source,out var alias)&&alias!=text)
                    .Select(n=>"同一名称的其他语言："+n.Source+" → "+doc.Terms[n.Source]).Take(4);
                conflicts=conflicts.Concat(aliases).ToArray();
            }
            return new View(s,doc.RemovedNames.ContainsKey(s)&&text.Length==0?doc.RemovedNames[s]:text,GameTerminologyClassification.Category(doc.NameKinds.GetValueOrDefault(s)??info?.Kind),info?.Examples??[],conflicts,text.Length>0&&s==text,info is not null);
        }).ToArray();
    }
    private static bool ValidNameResult(string source,string text)=>text!=source&&text.Length<=80&&!Regex.IsMatch(text,@"[，。！？!?;；\r\n]")&&TranslationWorkspaceStore.TermValid(source,text);
    // Callers supply exact, current-profile cache entries with valid receipts.
    // Never extract a name from the translation of a larger sentence, promote a
    // provisional result, or turn a manual correction into an automatic rule.
    internal void ReuseVerifiedTranslations(ApiSettings settings,IReadOnlyDictionary<string,string> verified,
        TranslationWorkspaceStore.Document expected,EmbeddedTextSyntax syntax,CancellationToken token=default)
    {
        if(verified.Count==0)return;
        token.ThrowIfCancellationRequested();var state=State(settings);
        lock(gate)
        {
            var accepted=verified.Where(p=>names.ContainsKey(p.Key)&&!ignored.Contains(p.Key)&&!expected.Terms.ContainsKey(p.Key)
                &&!expected.Manual.ContainsKey(p.Key)&&!expected.Requests.ContainsKey(p.Key)&&TranslationLanguagePolicy.ShouldTranslate(p.Key,settings)
                &&ValidNameResult(p.Key,p.Value)&&AutomaticTranslationQuality.Valid(p.Key,p.Value,settings,expected.Terms,syntax))
                .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
            if(accepted.Count==0)return;
            token.ThrowIfCancellationRequested();
            var rules=accepted.Keys.ToDictionary(s=>s,s=>new TranslationGlossary.TermRule(GameTerminologyClassification.Scope(names[s].Kind),"automatic"),StringComparer.Ordinal);
            if(!store.AddAutomaticTermsIfCurrent(accepted,rules,expected.Revision))return;
            var current=store.Snapshot();
            foreach(var pair in accepted)if(current.Terms.GetValueOrDefault(pair.Key)==pair.Value&&current.TermRules.GetValueOrDefault(pair.Key)?.Origin=="automatic")
            {state.Prepared[pair.Key]=(pair.Value,TranslationGlossary.Stamp(current.Terms,pair.Key));state.Attempted.Add(pair.Key);}
        }
    }
    // Only a name actually prepared under this complete request profile may
    // supply the same standalone source. The global glossary is not a cache.
    internal Dictionary<string,string> PreparedTranslations(ApiSettings settings,IEnumerable<string> sources,TranslationWorkspaceStore.Document document)
    {
        var selected=sources.ToHashSet(StringComparer.Ordinal);
        return PreparedTranslations(settings,selected.Contains,document);
    }
    internal Dictionary<string,string> PreparedTranslations(ApiSettings settings,Func<string,bool> selected,TranslationWorkspaceStore.Document document)
    {
        // Prepared names are bounded by the 2,000-name limit. Polling must not
        // walk a game's potentially 150,000-source catalogue to find a few names.
        var state=State(settings);lock(gate)return state.Prepared.Keys.Where(s=>selected(s)&&names.ContainsKey(s)&&!ignored.Contains(s)
            &&!document.Manual.ContainsKey(s)&&!document.Requests.ContainsKey(s)&&state.Prepared.TryGetValue(s,out var prepared)
            &&document.Terms.GetValueOrDefault(s)==prepared.Text&&document.TermRules.GetValueOrDefault(s)?.Origin=="automatic"
            &&TranslationGlossary.Stamp(document.Terms,s)==prepared.Stamp).ToDictionary(s=>s,s=>state.Prepared[s].Text,StringComparer.Ordinal);
    }
    internal bool CanRebaseExact(string source,string text,ApiSettings settings,TranslationWorkspaceStore.Document previous,
        TranslationWorkspaceStore.Document current,EmbeddedTextSyntax syntax)
    {
        if(!previous.Requests.ContainsKey(source)&&!current.Requests.ContainsKey(source)&&!current.Manual.ContainsKey(source))
        {
            var prior=TranslationGlossary.Applicable(previous.Terms,[source]);
            if(prior.Keys.Any(key=>!current.Terms.ContainsKey(key)))
                return AutomaticGlossaryRemovals.For(store,current).Explains(source,TranslationGlossary.Stamp(previous.Terms,source),current);
            if(TranslationGlossaryCache.Conforms(source,text,current.Terms,settings,syntax,previous.Terms))return true;
        }
        if(previous.Terms.ContainsKey(source)||current.Terms.GetValueOrDefault(source)!=text||current.TermRules.GetValueOrDefault(source)?.Origin!="automatic"
            ||previous.Manual.ContainsKey(source)||current.Manual.ContainsKey(source)||previous.Requests.ContainsKey(source)||current.Requests.ContainsKey(source))return false;
        var changed=TranslationGlossary.Changed(previous.Terms,current.Terms);
        if(changed.Any(key=>key!=source&&TranslationGlossary.Affected(source,[key])))return false;
        return PreparedTranslations(settings,[source],current).GetValueOrDefault(source)==text
            &&AutomaticTranslationQuality.Valid(source,text,settings,previous.Terms,syntax)&&AutomaticTranslationQuality.Valid(source,text,settings,current.Terms,syntax);
    }
    internal async Task PrepareAsync(string exe,EmbeddedTextSyntax syntax,ApiSettings settings,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token,PreparedNameReview.EmptyPages? pages=null,
        bool automatic=true)
    {
        await preparation.WaitAsync(token);
        try
        {
            var state=State(settings);
            long generation;
            lock(gate)
            {
                // A dirty catalogue can schedule a review without HasPending.
                // Re-check after the semaphore, including already queued work.
                if(automatic&&state.Blocked(DateTime.UtcNow))return;
                generation=state.Generation;
            }
            try { await ReviewNamesAsync(exe,syntax,settings,translate,token,pages,state,generation); }
            catch(Exception ex) when(!token.IsCancellationRequested)
            {
                if(automatic)FailedReview(state,generation,settings,ex);
                throw;
            }
        }
        finally{preparation.Release();}
    }
    private async Task ReviewNamesAsync(string exe,EmbeddedTextSyntax syntax,ApiSettings settings,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token,PreparedNameReview.EmptyPages? pages,
        RequestState state,long generation)
    {
        var doc=store.Snapshot(true);
        string[] pending;
        lock(gate)pending=names.Keys.Where(n=>!ignored.Contains(n)&&!state.Attempted.Contains(n)&&!state.OwnedSources.ContainsKey(n)
            &&!doc.Terms.ContainsKey(n)&&!doc.Manual.ContainsKey(n)&&!doc.Requests.ContainsKey(n)).ToArray();
        if(pending.Length==0)return;
        var translations=RpgTranslationCache.Effective(exe,settings,syntax);
        if(CatalogTranslationPreparation.Read(exe,settings) is { } prepared)
            foreach(var pair in prepared.Entries)translations.TryAdd(pair.Key,pair.Value.Translation);
        foreach(var pair in doc.Manual)translations[pair.Key]=pair.Value;
        var majority=GameNameConsistency.MajorityNames(doc,translations);
        if(majority.Count>0)
        {
            store.ReviewAutomaticNames(majority,majority.Keys.ToDictionary(k=>k,k=>(string?)null),"按说话人行沿用多数译名");
            doc=store.Snapshot(true);pending=pending.Where(n=>!doc.Terms.ContainsKey(n)).ToArray();
            if(pending.Length==0)return;
        }
        {
            var requested=pending.ToDictionary(n=>n,_=>"",StringComparer.Ordinal);
            CatalogTextOrigin[] actors;
            lock(gate)actors=pending.Where(k=>names[k].Examples.Any(e=>e.Location.Contains("character-roster",StringComparison.Ordinal)))
                .Select(k=>new CatalogTextOrigin(k,"","character-roster","","speaker")).ToArray();
            string[] examples;
            lock(gate)examples=pending.SelectMany(k=>names[k].Examples.Select(e=>e.Sentence)).Distinct(StringComparer.Ordinal).ToArray();
            bool firstGlossary=translations.Count==0;
            var observed=await CatalogueNameReview.Review(examples.Concat(translations.Keys),actors,translations,doc.Terms,settings,translate,token,
                finishing:firstGlossary?null:requested,syntax:syntax,types:doc.NameKinds,pages:pages,reviewDocument:doc);
            token.ThrowIfCancellationRequested();
            lock(gate)if(state.Generation!=generation)return;
            var current=store.Snapshot(true);
            if(current.Revision!=doc.Revision)return;
            var safe=observed.Where(r=>requested.ContainsKey(r.Source)&&(firstGlossary||r.Variants.Contains(r.Chosen,StringComparer.Ordinal)||actors.Any(a=>a.Text==r.Source))).ToArray();
            AdoptReviewed(safe);
            if(safe.Length>0)await GameTermContextReview.ReviewSaved(exe,settings,syntax,translate,token);
        }
        lock(gate)
        {
            if(state.Generation!=generation)return;
            state.ResetFailures();
            foreach(string n in pending)state.Attempted.Add(n);
        }
    }
    internal static void AlignAliases(Dictionary<string,string> accepted,Name[] evidence,IReadOnlyDictionary<string,string> existing)
    {
        foreach(var group in evidence.Where(n=>n.EntityKey.Length>0).GroupBy(n=>n.EntityKey,StringComparer.Ordinal))
        {
            string[] prior=group.Where(n=>existing.ContainsKey(n.Source)).Select(n=>existing[n.Source]).Distinct(StringComparer.Ordinal).ToArray();
            // Conflicting historical or manually chosen names need review. Do
            // not silently pick a winner or erase a keep-original decision.
            if(prior.Length>1||group.Any(n=>existing.TryGetValue(n.Source,out var text)&&text==n.Source))continue;
            string? canonical=prior.FirstOrDefault()??group.Select(n=>accepted.GetValueOrDefault(n.Source)).FirstOrDefault(t=>!string.IsNullOrEmpty(t));
            if(canonical is null)continue;
            foreach(var name in group)if(accepted.ContainsKey(name.Source))accepted[name.Source]=canonical;
        }
    }
}
