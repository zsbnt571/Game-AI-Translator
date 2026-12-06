namespace ScreenshotTranslationUiTester;
using Entry=TranslationReviewHistory.Entry;
using Line=TranslationReviewHistory.Line;
using NameValue=TranslationReviewHistory.NameValue;

internal sealed partial class TranslationWorkspaceStore
{
    private string PeoplePreference=>Path.Combine(TranslationRoute.DataRoot(exe),"translation-workspace","preferences","people.json");
    private void WritePeoplePreference(bool value)=>TranslationStorage.WriteJson(PeoplePreference,value);
    internal async Task FollowPeoplePreference(ApiSettings settings,EmbeddedTextSyntax syntax)
    {
        if(!File.Exists(PeoplePreference))return;
        bool use=System.Text.Json.JsonSerializer.Deserialize<bool>(File.ReadAllBytes(PeoplePreference));
        var doc=Snapshot(true);if(use==doc.OriginalPeople)return;
        var automatic=RpgTranslationCache.Load(exe,settings).Entries;
        foreach(var p in RpgTranslationCache.LoadDisplay(exe,settings).Entries)automatic.TryAdd(p.Key,p.Value);
        if(CatalogTranslationPreparation.Read(exe,settings) is {} prep)foreach(var p in prep.Entries)automatic.TryAdd(p.Key,p.Value.Translation);
        var choices=GameTerminology.For(this).Rows(automatic).Where(r=>r.Kind=="人物"&&doc.Terms.ContainsKey(r.Source)).ToDictionary(r=>r.Source,r=>(r.Kind,doc.LocalizedNames.GetValueOrDefault(r.Source)??r.Translation,use));
        await ApplyNames(settings,syntax,automatic,choices,use,publishPreference:false);
    }

    internal void RememberReviewedNames(IEnumerable<CatalogueNameReview.Spellings> spellings)
    {
        var doc=Snapshot();
        var changed=spellings.Where(p=>!doc.NameKinds.ContainsKey(p.Source)||p.Variants.Except(doc.NameAliases.GetValueOrDefault(p.Source)??[]).Any()).ToArray();
        if(changed.Length==0)return;
        Mutate(d=>{foreach(var p in changed){
            d.NameKinds.TryAdd(p.Source,p.Kind);
            d.LocalizedNames.TryAdd(p.Source,p.Chosen);
            d.NameAliases[p.Source]=(d.NameAliases.GetValueOrDefault(p.Source)??[]).Concat(p.Variants).Append(p.Chosen).Where(s=>s.Length>0).Distinct().ToArray();
        }},trackRetired:false,automaticNameAction:"自动复查名称");
    }
    internal void RestoreReviewedNames(IReadOnlyDictionary<string,NameValue> previous)
    {
        if(previous.Count==0)return;
        if(!TranslationReviewHistory.WithinAutomaticLimit(this,"从备份恢复名称",previous.Keys))throw new IOException("本次名称恢复超过上限。");
        Mutate(d=>{
            foreach(var (key,value) in previous)
            {
                if(value.Origin!="automatic"||value.Text==null||d.Terms.ContainsKey(key)||d.Manual.ContainsKey(key)||
                    d.RemovedNames.GetValueOrDefault(key)!=value.Text)throw new IOException("名称状态已经变化："+key);
                Assign(d,key,value);
            }
        },trackRetired:false,automaticNameAction:"从备份恢复名称");
        foreach(var key in previous.Keys)GameTerminology.For(this).AllowRestored(key);
    }
    internal void ReviewAutomaticNames(IReadOnlyDictionary<string,NameValue> changes,IReadOnlyDictionary<string,string?> expected,string ruleName="复核名称")
    {
        if(changes.Count==0)return;
        if(!TranslationReviewHistory.WithinAutomaticLimit(this,"复核名称",changes.Where(p=>expected[p.Key]!=null&&p.Value.Text!=expected[p.Key]).Select(p=>p.Key)))throw new IOException("名称变更超过上限。");
        Mutate(doc=>{
            foreach(var (key,value) in changes){
                if(doc.Terms.GetValueOrDefault(key)!=expected[key]||doc.Manual.ContainsKey(key)||
                    doc.TermRules.TryGetValue(key,out var rule)&&rule.Origin!="automatic"||value.Origin!="automatic")
                    throw new IOException("名称已被修改："+key);
                Assign(doc,key,value);
            }
        },trackRetired:false,automaticNameAction:ruleName);
        foreach(var (key,value) in changes)if(value.Text!=null)GameTerminology.For(this).AllowRestored(key);
    }
    private static NameValue State(Document doc,string key,string? kind)=>new(doc.Terms.GetValueOrDefault(key),doc.NameKinds.GetValueOrDefault(key)??kind,doc.LocalizedNames.GetValueOrDefault(key),doc.Terms.GetValueOrDefault(key)==key,doc.TermRules.GetValueOrDefault(key)?.Scope,doc.TermRules.GetValueOrDefault(key)?.Origin,doc.RemovedNames.GetValueOrDefault(key));
    private static void Assign(Document doc,string key,NameValue state)
    {
        if(state.Kind!=null)doc.NameKinds[key]=state.Kind;else doc.NameKinds.Remove(key);
        if(state.Localized!=null)doc.LocalizedNames[key]=state.Localized;else doc.LocalizedNames.Remove(key);
        if(state.Removed!=null)doc.RemovedNames[key]=state.Removed;
        if(state.Text==null){doc.Terms.Remove(key);doc.TermRules.Remove(key);return;}
        doc.Terms[key]=state.Text;
        doc.TermRules[key]=new(state.Scope??(state.Keep?"literal":GameTerminologyClassification.Scope(state.Kind??"自定义")),state.Origin??"manual");
        doc.RemovedNames.Remove(key);
    }
    internal HashSet<string> ProtectedCorrections(Document document)
    {
        var protectedLines=document.Manual.Keys.ToHashSet(StringComparer.Ordinal);
        if(protectedLines.Count==0)return protectedLines;
        var latestUserEdits=document.History.SelectMany(edit=>edit.Changes.Select(change=>(change.Source,edit.At)))
            .GroupBy(p=>p.Source,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Max(p=>p.At),StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in TranslationReviewHistory.Read(this).OrderByDescending(e=>e.At))
        foreach(var line in entry.Lines){
            if(!protectedLines.Contains(line.Source)||!seen.Add(line.Source))continue;
            if(entry.Action is not ("人名使用原文" or "修改统一译名后的替换" or "按新性别重翻相关句子" or "整句重译"))continue;
            if(document.Manual[line.Source]==line.After && latestUserEdits.GetValueOrDefault(line.Source)<entry.At)
                protectedLines.Remove(line.Source);
        }
        return protectedLines;
    }
    internal Dictionary<string,string> ReadAutomaticForNames(ApiSettings settings,EmbeddedTextSyntax syntax)
    {
        var native=RpgTranslationCache.Load(exe,settings);
        var entries=native.Entries;
        foreach(var pair in RpgTranslationCache.LoadDisplay(exe,settings).Entries) entries.TryAdd(pair.Key,pair.Value);
        if(CatalogTranslationPreparation.Read(exe,settings) is {} prepared)
            foreach(var pair in prepared.Entries) entries.TryAdd(pair.Key,pair.Value.Translation);
        if(syntax==EmbeddedTextSyntax.Renpy)
            foreach(var pair in GameDialogueContextCache.Load(native.Path+".dialogue-context-v1.json").ForEditor(settings,Snapshot().Terms))
                entries[pair.Key]=pair.Value;
        return entries;
    }

    internal sealed record ImpactLine(string Source, string Before, string After, string Status);
    internal sealed record NamePlan(IReadOnlyList<ImpactLine> Impact, Func<Entry> Commit);

    internal Task<Entry> ApplyNames(ApiSettings settings,EmbeddedTextSyntax syntax,IReadOnlyDictionary<string,string> automatic,
        IReadOnlyDictionary<string,(string Kind,string Localized,bool Keep)> changes,bool? toggle,
        Func<string,ApiSettings,CancellationToken,Task<string>>? translate=null,bool publishPreference=true)
        => Task.FromResult(PrepareNames(settings,syntax,automatic,changes,toggle,publishPreference).Commit());

    internal NamePlan PrepareNames(ApiSettings settings,EmbeddedTextSyntax syntax,IReadOnlyDictionary<string,string> automatic,
        IReadOnlyDictionary<string,(string Kind,string Localized,bool Keep)> changes,bool? toggle,
        bool publishPreference=true,bool preview=false)
    {
        using var gameScope=GameTranslationLiterals.ForGame(exe);
        using var renpy=RenpyTranslationText.ForGame(exe);
        var doc=Snapshot(true);var data=new Dictionary<string,string>(automatic);
        foreach(var p in doc.Manual)data[p.Key]=p.Value;
        var known=TranslationNameBody.Known(this,doc);
        var nameHistory=TranslationReviewHistory.Read(this);
        var before=new Dictionary<string,NameValue>();var after=new Dictionary<string,NameValue>();
        var specs=new Dictionary<string,CatalogueNameReview.Spellings>();
        var protectedLines=ProtectedCorrections(doc);
        bool Protected(string source)=>protectedLines.Contains(source);
        foreach(var (n,choice) in changes)
        {
            string target=choice.Keep?n:choice.Localized;
            if(!TermValid(n,target)||!GameTerminologyClassification.Categories.Contains(choice.Kind)||choice.Kind=="全部")throw new IOException("名称或类型无效。");
            var b=State(doc,n,null);var a=new NameValue(target,choice.Kind,choice.Localized,choice.Keep,choice.Keep?"literal":GameTerminologyClassification.Scope(choice.Kind),"manual");
            before[n]=b;after[n]=a;
            specs[n]=new(n,choice.Kind,target,(known.GetValueOrDefault(n)??[]).Append(b.Text??"").Append(n).Append(target).Where(v=>v.Length>0).Distinct().OrderByDescending(v=>v.Length).ToArray()){Standalone=TranslationNameDecisions.IsolatedSpellings(doc,nameHistory,n)};
        }
        var names=specs.Where(p=>before[p.Key].Text!=after[p.Key].Text).ToDictionary(p=>p.Key,p=>p.Value.Chosen);
        TranslationGlossary.Register(names,names.Keys.ToDictionary(k=>k,k=>new TranslationGlossary.TermRule("entity","manual")));
        var fixes=new Dictionary<string,CatalogTranslationPreparation.RevisionPair>();

        var pendingNames=new HashSet<string>();
        var checkedNames=new HashSet<string>();
        TranslationGlossary.RegisterNames(names,doc);
        var ambiguous=TranslationNameBody.AmbiguousAliases(data,specs.Values,syntax,settings.TargetLanguage);
        var localizedOwners=doc.Terms.Keys.Where(k=>doc.NameKinds.GetValueOrDefault(k)=="人物")
            .GroupBy(k=>doc.LocalizedNames.GetValueOrDefault(k)??doc.Terms[k],StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var localizedPeople=toggle==true ? changes.Where(p=>p.Value.Keep && p.Value.Kind=="人物")
            .ToDictionary(p=>p.Key,p=>p.Value.Localized,StringComparer.Ordinal) : new Dictionary<string,string>();
        foreach(var (s,t) in data)
        {
            if(Protected(s))continue;
            var relevant=TranslationGlossary.Applicable(names,[CatalogueNameReview.VisibleNameEvidence(s,syntax)]);
            if(relevant.Count==0)continue;
            checkedNames.Add(s);
            bool uncertain=false;
            string candidate=t;
            if(TargetNameGrammar.Language(settings.TargetLanguage)!="zh")
            {
                if(toggle==true)candidate=TranslationNameBody.ToggleJoinedNames(s,candidate,syntax,localizedPeople,settings.TargetLanguage);
                foreach(var (person,destination) in relevant.OrderByDescending(p=>p.Key.Length))
                {
                    string prior=before[person].Text??person;
                    if(prior==destination)continue;
                    if(localizedOwners.TryGetValue(prior,out var owners) && owners.Any(k=>k!=person && TranslationGlossary.Contains(TranslationNameBody.Editable(s,syntax),k)))
                    { uncertain=true;break; }
                    string visible=TranslationNameBody.Editable(candidate,syntax);
                    string[] alternatives=specs[person].Variants.Where(alias=>alias!=destination &&
                        TargetNameGrammar.Count(visible,alias,settings.TargetLanguage)>0).ToArray();
                    if(alternatives.Length==1)prior=alternatives[0];
                    if(ambiguous.Contains((person,prior)) || alternatives.Length>1)
                    { uncertain=true;break; }
                    candidate=TargetNameGrammar.Change(s,candidate,syntax,person,prior,destination,settings.TargetLanguage,out bool ambiguousForm);
                    if(ambiguousForm){uncertain=true;break;}
                }
                if(uncertain)candidate=t;
            }
            else
            {
                string initial=toggle==true && (t.Contains('·') || t.Contains('・'))
                    ?TranslationNameBody.ToggleJoinedNames(s,t,syntax,localizedPeople):t;
                candidate=TranslationNameBody.Replace(s,initial,syntax,relevant.Keys.Select(n=>specs[n]),out uncertain,ambiguous);
                if(toggle==true)
                {
                    foreach(var person in relevant.Keys)
                    {
                        string? localized=before[person].Text;
                        if(localized==null || localized.Length==0 || !TranslationNameSafety.Chinese(localized) ||
                            TranslationNameSafety.CommonWord(localized) || !localizedOwners.TryGetValue(localized,out var owners))continue;
                        if(owners.Length>1 && owners.Count(owner=>TranslationGlossary.Contains(TranslationNameBody.Editable(s,syntax),owner))!=1)
                        {
                            candidate=TranslationNameBody.ToggleSharedInSegments(s,candidate,syntax,person,localized,owners);
                            continue;
                        }
                        // A complete author-supplied name must align with exactly one occurrence
                        // of the person's current localized spelling on the same authored line.
                        candidate=TranslationNameBody.ToggleLocalized(s,candidate,syntax,person,localized,doc.Terms);
                    }
                    uncertain=relevant.Keys.Any(n=>before[n].Text is {Length:>0} old && old!=n &&
                        TranslationNameBody.Editable(candidate,syntax).Contains(old,StringComparison.Ordinal));
                }
            }
            if(uncertain)pendingNames.Add(s);
            if(candidate!=t && TranslationWorkspaceStore.Valid(s,candidate,syntax) &&
                !TranslationNameSafety.NewRepetitionOutsideNames(s,t,candidate,relevant.Values) &&
                !TranslationNameSafety.ExtendsPartialAlias(t,candidate,relevant.Keys.Select(k=>specs[k])))
                fixes[s]=new(t,candidate);
            else if(candidate!=t)pendingNames.Add(s);

        }
        if(toggle==false)
        {
            var last=TranslationReviewHistory.Read(this).FirstOrDefault(r=>r.SwitchAfter==true);
            if(last!=null)foreach(var line in last.Lines)
                if(!Protected(line.Source)&&data.GetValueOrDefault(line.Source)==line.After && line.Before!=null&&line.After!=null &&
                    TranslationGlossary.Applicable(names,[CatalogueNameReview.VisibleNameEvidence(line.Source,syntax)]).All(p=>last.NamesBefore?.GetValueOrDefault(p.Key)?.Text==p.Value))
                    fixes[line.Source]=new(line.After,line.Before);
        }
        var entry=TranslationReviewHistory.New(toggle.HasValue?"人名使用原文":"修改统一译名后的替换",
            fixes.Select(p=>new Line(p.Key,p.Value.Old,p.Value.New,doc.Manual.GetValueOrDefault(p.Key),p.Value.New)).ToArray()) with
            {NamesBefore=before,NamesAfter=after,SwitchBefore=toggle.HasValue?doc.OriginalPeople:null,SwitchAfter=toggle};
        var impact = new List<ImpactLine>();
        if (preview)
        {
            foreach (var (source, text) in data)
            {
                if (fixes.TryGetValue(source, out var fix))
                    impact.Add(new(source,text,fix.New,"将更新译名"));
                else if (checkedNames.Contains(source))
                    impact.Add(new(source,text,text,pendingNames.Contains(source) ? "名字位置待核对" : "保留现有译文"));
                else if (Protected(source) && Related(source))
                    impact.Add(new(source,text,text,"保留手动更正"));
            }
            var originals = TranslationOriginIndex.ReadSaved(exe,settings)?.Entries.Select(row => row.Source) ?? [];
            foreach (var source in originals.Concat(doc.Requests.Keys).Distinct(StringComparer.Ordinal))
                if (!data.ContainsKey(source) && Related(source))
                    impact.Add(new(source,"","","下次翻译时使用"));
        }
        bool Related(string source) => TranslationGlossary.Applicable(names,[CatalogueNameReview.VisibleNameEvidence(source,syntax)]).Count > 0;
        return new(impact, Commit);

        Entry Commit()
        {
            if (preview && Snapshot(true).Revision != doc.Revision)
                throw new IOException("名称或译文已更新，请刷新再试。");
            TranslationReviewBackup.Create(exe);
            Mutate(d=>{
                if(d.Revision!=doc.Revision)throw new IOException("名称或译文已更新，请刷新再试。");
                foreach(var p in after){
                    Assign(d,p.Key,p.Value);
                    d.NameAliases[p.Key]=specs[p.Key].Variants;
                }
                foreach(var l in entry.Lines)d.Manual[l.Source]=l.After!;
                if(toggle.HasValue)d.OriginalPeople=toggle.Value;
                d.PendingReview=entry;
            },trackRetired:false);
            var skipped=UserSkippedSources();
            var resolved=Issues().Where(i=>i.Code==TargetNameGrammar.PendingIssue &&
                checkedNames.Contains(i.Source) && (!pendingNames.Contains(i.Source) || fixes.ContainsKey(i.Source))).Select(i=>i.Source).ToArray();
            pendingNames.ExceptWith(fixes.Keys);
            RecordIssues(pendingNames.Where(s=>!skipped.Contains(s)).Select(s=>new Issue(s,"名字位置待核对",DateTime.Now){Code=TargetNameGrammar.PendingIssue}),resolved);
            if(toggle.HasValue&&publishPreference)WritePeoplePreference(toggle.Value);
            foreach(string k in changes.Keys)GameTerminology.For(this).AllowRestored(k);
            var conflicted=Issues().Where(i=>i.Code==TranslationNameDecisions.ConflictCode&&changes.ContainsKey(i.Source)).Select(i=>i.Source).ToArray();
            if(conflicted.Length>0)RecordIssues([],conflicted);
            return entry;
        }
    }
    internal string[] SentencesToReview(string term,IEnumerable<string> sources,EmbeddedTextSyntax syntax)
    {
        var protectedLines=ProtectedCorrections(Snapshot(true));
        var pending=Issues().Where(i=>i.Code==TargetNameGrammar.PendingIssue || i.Code=="term-mismatch")
            .Select(i=>i.Source).ToHashSet(StringComparer.Ordinal);
        return sources.Where(s=>pending.Contains(s) && !protectedLines.Contains(s) &&
            TranslationGlossary.Contains(CatalogueNameReview.VisibleNameEvidence(s,syntax),term))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    internal async Task RetranslateSelectedNames(ApiSettings settings,EmbeddedTextSyntax syntax,string term,
        string[] selection,Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        using var literals=GameTranslationLiterals.ForGame(exe);
        using var renpy=RenpyTranslationText.ForGame(exe);
        foreach(var batch in selection.Chunk(10))
        {
            token.ThrowIfCancellationRequested();
            var group=SentencesToReview(term,batch,syntax);
            if(group.Length==0)continue;
            var doc=Snapshot(true);
            var automatic=GamePeoplePanel.Automatic(exe,settings);
            var single=ApiSettingsSnapshot.Copy(settings);
            var multiple=ApiSettingsSnapshot.Copy(settings);
            RpgTranslationPrompts.Configure(settings,single,multiple);
            var profiles=WithTerms(doc,group,single,multiple,syntax);
            var contexts=GameCharacterAgreement.Combine(GameCharacterProfiles.For(exe),settings,group,new Dictionary<string,GameDialogueContext>(),allowCatalog:true);
            var translated=await RpgTranslationBatch.Translate(group,profiles.Single,profiles.Batch,translate,token,syntax:syntax,terms:doc.Terms,dialogueContexts:contexts);
            var latest=GamePeoplePanel.Automatic(exe,settings);
            var fixes=new Dictionary<string,CatalogTranslationPreparation.RevisionPair>();
            var resolved=new List<string>();
            foreach(var (source,text) in translated)
            {
                string? old=doc.Manual.GetValueOrDefault(source)??automatic.GetValueOrDefault(source);
                if(old==null || old!=(doc.Manual.GetValueOrDefault(source)??latest.GetValueOrDefault(source)) ||
                    !Valid(source,text,syntax) || !TranslationLineLayout.PreservesAuthoredLines(source,text,null) ||
                    doc.Terms.TryGetValue(term,out string? chosen) && TargetNameGrammar.Count(TranslationNameBody.Editable(text,syntax),chosen,settings.TargetLanguage)==0 ||
                    TranslationGlossary.MissingTranslation(source,text,doc.Terms,settings,syntax))continue;
                if(text!=old)fixes[source]=new(old,text);
                resolved.Add(source);
            }
            ApplyRequestedRevisions(doc,fixes,"整句重译");
            if(resolved.Count>0)RecordIssues([],resolved);
        }
    }
    internal void ApplyRequestedRevisions(Document before,IReadOnlyDictionary<string,CatalogTranslationPreparation.RevisionPair> fixes,string reason)
        =>ApplyRequestedRevisions(before,fixes,reason,true);
    internal bool TryApplyGenderRevisions(Document before,IReadOnlyDictionary<string,CatalogTranslationPreparation.RevisionPair> fixes,bool createBackup)
    {
        lock(gate){
            if(Snapshot(true).Revision!=before.Revision)return false;
            ApplyRequestedRevisions(before,fixes,"按新性别重翻相关句子",createBackup);
            return true;
        }
    }
    private void ApplyRequestedRevisions(Document before,IReadOnlyDictionary<string,CatalogTranslationPreparation.RevisionPair> fixes,string reason,bool createBackup)
    {
        if(fixes.Count==0)return;
        var protectedLines=ProtectedCorrections(before);
        if(createBackup)TranslationReviewBackup.Create(exe);
        Mutate(d=>{
            if(d.Revision!=before.Revision||fixes.Keys.Any(protectedLines.Contains))throw new IOException("译文已经更新，请刷新。");
            var lines=fixes.Select(p=>new Line(p.Key,p.Value.Old,p.Value.New,d.Manual.GetValueOrDefault(p.Key),p.Value.New)).ToArray();
            foreach(var l in lines)d.Manual[l.Source]=l.After!;
            d.PendingReview=TranslationReviewHistory.New(reason,lines);
        },trackRetired:false);
    }
    internal Entry UndoReview(Entry entry,string? sentence,IReadOnlyDictionary<string,string> automatic,ApiSettings settings)
    {
        using var rg=GameTranslationLiterals.ForGame(exe);
        using var ren=RenpyTranslationText.ForGame(exe);
        var selected=entry.Lines.Where(l=>sentence==null||sentence==l.Source).ToArray();
        if(entry.NameCache is "native" or "display" or "export")
        {
            var lines=selected.Where(l=>l.Before!=null&&l.After!=null).Select(l=>new TranslationReviewHistory.Line(l.Source,l.After,l.Before)).ToArray();
            TranslationReviewBackup.Create(exe);
            if(entry.NameCache=="export")return GameTranslationFiles.ReviewNames(exe,settings,this,lines,"撤销 · "+entry.Action);
            return GameNameCacheReview.Write(exe,settings,this,entry.NameCache,lines,"撤销 · "+entry.Action);
        }
        if(entry.Prepared)
        {
            var changes=selected.Where(l=>l.Before!=null&&l.After!=null).ToDictionary(l=>l.Source,l=>new CatalogTranslationPreparation.RevisionPair(l.After!,l.Before!));
            TranslationReviewBackup.Create(exe);
            var d=Snapshot(true);int n=CatalogTranslationPreparation.ReconcilePrepared(exe,settings,changes,d,d,"撤销 · "+entry.Action).Updated;
            if(n==0)throw new IOException("译文已变化，未覆盖后续修改。");
            return entry;
        }
        Entry? undo=null;
        TranslationReviewBackup.Create(exe);
        Mutate(d=>{
            bool whole=sentence==null;
            var names=whole?entry.NamesBefore:null;
            if(whole&&entry.AliasesAfter?.Any(p=>!(d.NameAliases.GetValueOrDefault(p.Key)??[]).SequenceEqual(p.Value))==true)throw new IOException("名称的其他译法已变化，请先核对更新。");
            if(names!=null && entry.NamesAfter!.Any(p=>State(d,p.Key,null)!=p.Value))throw new IOException("名称已变化，请先撤销后续修改。");
            foreach(var l in selected)if((d.Manual.GetValueOrDefault(l.Source)??automatic.GetValueOrDefault(l.Source))!=l.After && d.Manual.GetValueOrDefault(l.Source)!=l.ManualBefore)
                throw new IOException("译文已变化，请先撤销后续修改。");
            var reversed=new List<Line>();
            foreach(var l in selected)
            {
                if((d.Manual.GetValueOrDefault(l.Source)??automatic.GetValueOrDefault(l.Source))!=l.After)continue;
                if(l.ManualBefore==null)d.Manual.Remove(l.Source);else d.Manual[l.Source]=l.ManualBefore;
                reversed.Add(new(l.Source,l.After,l.Before,l.ManualAfter,l.ManualBefore));
            }
            if(names!=null)foreach(var p in names)Assign(d,p.Key,p.Value);
            if(whole&&entry.AliasesBefore!=null)foreach(var p in entry.AliasesBefore){if(p.Value.Length>0)d.NameAliases[p.Key]=p.Value;else d.NameAliases.Remove(p.Key);}
            if(whole&&entry.SwitchBefore.HasValue)d.OriginalPeople=entry.SwitchBefore.Value;
            if(reversed.Count==0&&(names==null||names.Count==0)&&entry.SwitchBefore==null)throw new IOException("此项已经撤销。");
            undo=TranslationReviewHistory.New("撤销 · "+entry.Action,reversed.ToArray()) with{NamesAfter=names,NamesBefore=whole?entry.NamesAfter:null,AliasesBefore=whole?entry.AliasesAfter:null,AliasesAfter=whole?entry.AliasesBefore:null,SwitchBefore=whole?entry.SwitchAfter:null,SwitchAfter=whole?entry.SwitchBefore:null};
            d.PendingReview=undo;
        },trackRetired:false);
        if(sentence==null&&entry.SwitchBefore.HasValue)WritePeoplePreference(entry.SwitchBefore.Value);
        return undo!;
    }
}
