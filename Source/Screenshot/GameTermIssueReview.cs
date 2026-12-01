using System.Text;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class GameTermIssueReview
{
    private sealed record Lost(string Source,string Previous,string Current,string Corrected,string Name,string Overlong,string Isolated,string Extra);
    private sealed record Proof(int Id,bool Independent,string OriginalWord,string Reason);
    private sealed record Verdict(int Id,string State,string Reason);
    private sealed record Verification(int Id,string State,string Reason,string[]? Correction);
    private sealed record Paraphrase(string Meaning,Dictionary<string,string>? Expressions);
    private sealed record Residue(int Id,string[]? WrongSpans);
    private sealed record Reading(int Id,string[]? Named,string[]? Neighbors,string Meaning);
    private sealed record Sense(bool Named,string Evidence);
    private sealed record Fidelity(bool Faithful,string Error);
    private sealed record Draft(int Id,string[] Lines);
    private static bool RetainsSymbols(string previous,string source,string target)
    {
        if(TranslationLineLayout.SameSymbols(previous,target))return true;
        if(!TranslationLineLayout.SameSymbols(source,target))return false;
        static IEnumerable<int> Marks(string text)=>text.EnumerateRunes().Where(r=>Rune.GetUnicodeCategory(r) is
            System.Globalization.UnicodeCategory.OtherSymbol or System.Globalization.UnicodeCategory.MathSymbol or
            System.Globalization.UnicodeCategory.CurrencySymbol).Select(r=>r.Value);
        var counts=Marks(target).GroupBy(c=>c).ToDictionary(group=>group.Key,group=>group.Count());
        return Marks(previous).GroupBy(c=>c).All(group=>counts.GetValueOrDefault(group.Key)>=group.Count());
    }
    private static string ResolutionStamp(string source,string target,IReadOnlyDictionary<string,string> names,IReadOnlyDictionary<string,string> kinds)
    {
        var evidence=names.Where(p=>TranslationGlossary.Contains(source,p.Key)).OrderBy(p=>p.Key,StringComparer.Ordinal)
            .Select(p=>new[]{p.Key,p.Value,kinds.GetValueOrDefault(p.Key)??""});
        var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{source,target,evidence});
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }
    private static Dictionary<string,string> ReadResolutions(TranslationWorkspaceStore store)=>ReadMap(store.FilePath+".term-resolutions.json");
    private static Dictionary<string,string> ReadMap(string path)
    {
        return File.Exists(path)?System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(path))??new():new();
    }
    internal static void SaveResolutions(TranslationWorkspaceStore store,GameTermContextReview.Plan plan,
        Dictionary<string,string> current,TranslationWorkspaceStore.Document document)
    {
        if(plan.Removed.Count>0){
            string path=store.FilePath+".removed-term-context.json";
            var meanings=ReadMap(path);
            foreach(var p in plan.Removed)meanings[p.Key]=p.Value.Reason;
            TranslationStorage.WriteJson(path,meanings);
        }
        if(plan.Resolved.Count==0)return;
        var records=ReadResolutions(store);bool dirty=false;
        foreach(string s in plan.Resolved){
            if(!current.TryGetValue(s,out var text)||plan.Conflicts.ContainsKey(s)||document.Manual.ContainsKey(s))continue;
            string stamp=ResolutionStamp(s,text,document.Terms,document.NameKinds);
            if(records.GetValueOrDefault(s)==stamp)continue;
            records[s]=stamp;dirty=true;
        }
        if(dirty)TranslationStorage.WriteJson(store.FilePath+".term-resolutions.json",records);
    }
    private static IEnumerable<Lost> LostNeighbors(TranslationWorkspaceStore.Document doc,TranslationReviewHistory.Entry[] history,
        IReadOnlyDictionary<string,string> rows,EmbeddedTextSyntax syntax)
    {
        var known=new Dictionary<string,string[]>(StringComparer.Ordinal);
        foreach(var entry in history.Where(TranslationNameDecisions.AutomaticLine))
        foreach(var l in entry.Lines){
            if(l.Before is not {} before||l.After is not {} after||before==after||!rows.TryGetValue(l.Source,out var current)||
                doc.Manual.ContainsKey(l.Source)||GameResourcePath.IsFile(l.Source))continue;
            foreach(var (key,name) in TranslationGlossary.Applicable(doc.Terms,[TranslationNameBody.Editable(l.Source,syntax)])){
                if(name.Length==0)continue;
                if(!known.TryGetValue(key,out var isolated))known[key]=isolated=TranslationNameDecisions.IsolatedSpellings(doc,history,key);
                foreach(Match hit in Regex.Matches(after,Regex.Escape(name))){
                    string left=after[..hit.Index],right=after[(hit.Index+name.Length)..];
                    if(before.Length<=left.Length+right.Length||!before.StartsWith(left,StringComparison.Ordinal)||!before.EndsWith(right,StringComparison.Ordinal))continue;
                    string removed=before.Substring(left.Length,before.Length-left.Length-right.Length);
                    if(removed.Length>36||!TranslationNameDecisions.WrapsName(removed,name,isolated))continue;
                    string old=isolated.Where(v=>v.Length>=2&&v!=name&&removed.Contains(v,StringComparison.Ordinal)).MaxBy(v=>v.Length)!;
                    if(removed.IndexOf(old,StringComparison.Ordinal)!=removed.LastIndexOf(old,StringComparison.Ordinal))continue;
                    string restored=removed.Replace(old,name,StringComparison.Ordinal);
                    string probe=(left.Length>10?left[^10..]:left)+name+(right.Length>10?right[..10]:right);
                    int at=current.IndexOf(probe,StringComparison.Ordinal);
                    if(at<0||at!=current.LastIndexOf(probe,StringComparison.Ordinal))continue;
                    int pos=at+Math.Min(left.Length,10);
                    string candidate=current.Remove(pos,name.Length).Insert(pos,restored);
                    if(!TranslationWorkspaceStore.Valid(l.Source,candidate,syntax)||TranslationNameBody.ReviewTemplate(current,syntax).Count(c=>c=='\n')!=TranslationNameBody.ReviewTemplate(candidate,syntax).Count(c=>c=='\n'))continue;
                    yield return new(l.Source,before,current,candidate,key,removed,old,removed.Replace(old,"",StringComparison.Ordinal));
                }
            }
        }
    }

    internal static async Task<GameTermContextReview.Plan> Review(string exe,TranslationWorkspaceStore store,IReadOnlyDictionary<string,string> rows,
        EmbeddedTextSyntax syntax,ApiSettings settings,IEnumerable<string> requested,Func<string,ApiSettings,CancellationToken,Task<string>> translate,
        CancellationToken token,GameTermContextReview.Plan? previous=null)
    {
        var doc=store.Snapshot(true);
        var plan=previous??new(doc.Revision,new(StringComparer.Ordinal),new(StringComparer.Ordinal),new(StringComparer.Ordinal),new(StringComparer.Ordinal));
        plan.ReviewSyntax=syntax;
        var history=TranslationReviewHistory.Read(store);
        var conflicts=TranslationNameDecisions.HistoricalConflicts(doc,history);
        foreach(var p in conflicts){plan.Conflicts[p.Key]=p.Value;plan.Lines.Remove(p.Key);}
        foreach(var (key,edit) in plan.Names.ToArray()){
            var objection=TranslationNameDecisions.Objection(key,edit.New,"按正文语境核对名称",TranslationNameDecisions.Evidence(key,doc,rows.Keys),doc,history);
            if(objection==null&&!conflicts.ContainsKey(key))continue;
            plan.Conflicts[key]=objection??conflicts[key];plan.Names.Remove(key);
            foreach(var s in plan.Lines.Keys.Where(s=>TranslationGlossary.Contains(s,key)).ToArray())plan.Lines.Remove(s);
        }
        var candidates=LostNeighbors(doc,history,rows,syntax).DistinctBy(c=>(c.Source,c.Corrected)).ToArray();
        foreach(var batch in candidates.Chunk(10)){
            var evidence=batch.Select((p,id)=>new{id,p.Source,p.Name,p.Previous,p.Current,p.Corrected,p.Overlong,p.Isolated,p.Extra});
            var answers=await GameTermContextReview.Ask<Proof>(evidence,"Did the old automatic name substitution remove a neighboring independently translated source word? Return [{id,independent,originalWord,reason}] for each row. independent=true ONLY if Extra corresponds to literal word(s) in Source OUTSIDE Name, Corrected exactly restores that meaning and makes fluent sense. originalWord must be copied verbatim from source. Reject spelling variants, suffixes inherent to a name, duplicates, inflection, explanatory additions and style changes. Give reasons in Chinese.",settings,translate,token);
            for(int i=0;i<batch.Length;i++){
                var p=batch[i];var proof=answers.FirstOrDefault(v=>v.Id==i);
                if(proof?.Independent!=true||string.IsNullOrWhiteSpace(proof.OriginalWord)||
                    !Regex.Replace(p.Source,Regex.Escape(p.Name),"",RegexOptions.IgnoreCase).Contains(proof.OriginalWord,StringComparison.OrdinalIgnoreCase))continue;
                plan.Lines[p.Source]=new(p.Current,p.Corrected,"恢复名字旁被吞掉的词 · "+proof.OriginalWord);
            }
        }
        var pending=requested.Concat(plan.Remaining.Keys).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var active=doc.Terms.ToDictionary(StringComparer.Ordinal);
        foreach(var p in plan.Names)active[p.Key]=p.Value.New;
        TranslationGlossary.Register(active,doc.TermRules);
        TranslationGlossary.RegisterNames(active,doc);
        var matches=new Dictionary<string,string[]>(StringComparer.Ordinal);
        string[] Names(string s){
            if(matches.TryGetValue(s,out var ks))return ks;
            var body=TranslationNameBody.Editable(s,syntax);
            var exact=TranslationGlossary.Applicable(active,[body]);
            return matches[s]=active.Keys.Where(k=>GameNameConsistency.Proper(doc.NameKinds.GetValueOrDefault(k))?exact.ContainsKey(k):TranslationGlossary.Contains(body,k)||plan.Removed.ContainsKey(k)&&DialectPlural(body,k)).OrderByDescending(k=>k.Length).ToArray();
        }
        var settled=ReadResolutions(store);
        foreach(string source in pending.ToArray()){
            if(!rows.TryGetValue(source,out var text)||!settled.TryGetValue(source,out var stamp)||
                stamp!=ResolutionStamp(source,text,active,doc.NameKinds))continue;
            pending.Remove(source);plan.Remaining.Remove(source);plan.Lines.Remove(source);plan.Resolved.Add(source);
            plan.Kept[source]="本句、实际译文与相关词条相同，沿用已核实的结果";
        }
        var suspect=pending.SelectMany(Names).Distinct().Where(k=>doc.TermRules.GetValueOrDefault(k)?.Origin=="automatic"&&!doc.Manual.ContainsKey(k)&&!plan.Conflicts.ContainsKey(k)).ToArray();
        var examples=new Dictionary<string,string[]>(StringComparer.Ordinal);
        foreach(var key in suspect)examples[key]=rows.Keys.Where(s=>TranslationGlossary.Contains(TranslationNameBody.Editable(s,syntax),key))
                .OrderBy(s=>s.Length).ToArray();
        var origin=pending.Count==0?null:TranslationOriginIndex.ReadSaved(exe,settings);
        var locations=origin?.Entries.DistinctBy(o=>o.Source).ToDictionary(o=>o.Source,StringComparer.Ordinal);
        foreach(var batch in suspect.Chunk(8)){
            // A wrong automatic translation and a wrong kind must not prime either examiner.
            var inputs=batch.Select((key,id)=>new{id,key,examples=examples[key]
                .OrderByDescending(line=>Regex.IsMatch(line,@"\b(?:whereas|unlike|instead|but|just grow|I.m stuck with|we call|they call)\b",RegexOptions.IgnoreCase))
                .ThenByDescending(line=>line.Length).Take(36).Select(line=>new{source=line,origin=locations?.GetValueOrDefault(line)?.Context})}).ToArray();
            var result=await GameTermContextReview.Ask<Verdict>(inputs,
                "Infer each expression's referent from the original dialogue. Return [{id,state,reason}]. state 'common' for a descriptive form of address for interchangeable customers or members of a class, even when repeatedly used as a shopkeeper's pet word. A descriptive nickname for ANY visitor is not a personal name. 'keep' for a named individual, geographic location, proper faction, named skill or item, or for uncertain cases. Distinguish what the SPEAKER is from what the ADDRESSEE is. Pay particular attention to contrastive clauses: which feature does the speaker have that the addressees lack? For a descriptive vocative, quote the strongest contrast in the original, explain its meaning in Chinese and give a consistent Chinese equivalent faithful to that distinction. Frequency or capitalization alone proves nothing.",settings,translate,token);
            foreach(var v in result.Where(v=>v.State=="common"&&v.Id>=0&&v.Id<batch.Length)){
                var key=batch[v.Id];if(examples[key].Length<2||string.IsNullOrWhiteSpace(v.Reason))continue;
                var check=await GameTermContextReview.Ask<Verdict>(new[]{new{id=v.Id,item=inputs[v.Id],interpretation=v.Reason}},
                    "Verify class versus individual using the quoted dialogue. Return [{id,state,reason}]. Repeated vocatives for the player, other customers and third parties who share a trait count as 'common'. Confirm a trait by locating an actual contrast between speaker and listener in the dialogue; distinguish the speaker's attributes from the listeners'. 'keep' for an official named people or individual, an actual named skill/item, or if evidence is uncertain. Give the faithful ordinary target-language expression and its evidenced meaning. Do not invent a species, named organization, proper place, personal name, or assume the speaker belongs to the group they describe.",settings,translate,token);
                var agree=check.FirstOrDefault(r=>r.Id==v.Id&&r.State=="common"&&!string.IsNullOrWhiteSpace(r.Reason));
                if(agree==null)continue;
                plan.Removed[key]=new(doc.Terms[key],agree.Reason+" "+v.Reason);plan.Names.Remove(key);
                foreach(string s in examples[key])pending.Add(s);
            }
        }
        static bool DialectPlural(string body,string key)=>key.EndsWith("y",StringComparison.OrdinalIgnoreCase)&&
            TranslationGlossary.Contains(body,key+"s");
        foreach(var key in plan.Removed.Keys)
            foreach(var line in rows.Keys.Where(s=>DialectPlural(TranslationNameBody.Editable(s,syntax),key))){
                matches.Remove(line);pending.Add(line);
            }
        var priorRemovals=ReadMap(store.FilePath+".removed-term-context.json")
            .Where(p=>doc.RemovedNames.ContainsKey(p.Key)&&!active.ContainsKey(p.Key)).ToArray();
        Dictionary<string,string> RemovedMeanings(string source){
            var result=Names(source).Where(plan.Removed.ContainsKey).ToDictionary(k=>k,k=>plan.Removed[k].Reason);
            if(priorRemovals.Length>0){
                string visible=TranslationNameBody.Editable(source,syntax);
                foreach(var p in priorRemovals)
                    if(TranslationGlossary.Contains(visible,p.Key)||DialectPlural(visible,p.Key))result.TryAdd(p.Key,p.Value);
            }
            return result;
        }
        var labels=new Dictionary<string,string>(active,StringComparer.Ordinal);
        foreach(string k in plan.Removed.Keys)labels.Remove(k);
        var eligible=pending.Where(s=>rows.ContainsKey(s)&&!doc.Manual.ContainsKey(s)&&!GameResourcePath.IsFile(s)).ToArray();
        foreach(string s in pending.Except(eligible)){
            plan.Remaining.Remove(s);if(doc.Manual.ContainsKey(s)||GameResourcePath.IsFile(s)){plan.Kept[s]="沿用手动译文或资源标识";plan.Resolved.Add(s);}else plan.Remaining[s]="当前文本没有可核对的自动译文";
        }
        var locationGroups=origin?.Entries.GroupBy(o=>o.File).ToDictionary(g=>g.Key,g=>g.ToArray());
        object Context(string s){
            var loc=locations?.GetValueOrDefault(s);
            var nearby=Array.Empty<string>();
            if(loc!=null&&locationGroups!.TryGetValue(loc.File,out var group)){
                int at=Array.FindIndex(group,o=>o.Id==loc.Id);
                nearby=group.Skip(Math.Max(0,at-2)).Take(5).Select(o=>o.Source).Where(x=>x!=s).Take(4).ToArray();
            }
            return new{origin=loc?.Context,nearby,related=Names(s).SelectMany(k=>examples.GetValueOrDefault(k)??[]).Where(x=>x!=s).Distinct().Take(3)};
        }
        foreach(var batch in eligible.Chunk(6)){
            var inputs=batch.Select((s,id)=>new{id,source=s,previous=rows[s],context=Context(s),
                names=Names(s).Where(labels.ContainsKey).ToDictionary(k=>k,k=>labels[k]),
                removed=RemovedMeanings(s)}).ToArray();
            var answers=await GameTermContextReview.Ask<Verdict>(inputs,"For every sentence decide, from the original, whether a glossary issue affects its translation. Return [{id,state,reason}] in Chinese. 'ordinary' when the word is not that named term and the PREVIOUS translation expresses the ordinary meaning correctly (e.g. an imperative asking for quiet); 'correct' for an already correct rendering; 'rewrite' for a wrong/incomplete use, or a mistranslated common word. Where a term was removed, judge its real meaning from context: do not retain incorrect proper/place/character names. When the source actually means that named entity or skill, its canonical target must appear intact (ignore line wraps). Shortening a skill name or using a synonym for the proper name is a rewrite. For an inflected ordinary verb or description of an effect rather than the named skill, keep the correct ordinary reading. A complete-label entry takes priority over its constituent parts. An unrelated ordinary word already translated correctly must remain untouched. Do not force canonical names into casual uses. Explain particularly why a sentence should stay as it is.",settings,translate,token);
            var unremoved=inputs.Where(p=>p.removed.Count==0&&p.names.Count>0&&!labels.ContainsKey(p.source)).ToArray();
            var readings=unremoved.Length==0?[]:await GameTermContextReview.Ask<Reading>(unremoved,
                "Read the source and the previous translation before revising anything. Return [{id,named,neighbors,meaning}]. named contains exact keys from names ONLY for an actual mention of the canonical named entity, named magic/skill or organization. Prefer the complete term over nested shorter keys. A normal verb, ordinary command or description of what a spell does is NOT a use of its name. neighbors contains one or two verbatim short fragments of the previous target prose for independent, correctly translated MEANINGS beside that name which must survive (e.g. an adjacent common noun, or an action performed by the named people). Never include an old name, pronoun, honorific, or incidental style. Be careful: an English verb following a person's name can be the action, not a surname, even if capitalized. meaning summarizes the actual action in Chinese. For absent evidence use empty arrays.",settings,translate,token);
            foreach(var row in inputs){
                var reading=readings.FirstOrDefault(q=>q.Id==row.id);
                var required=(reading?.Named??[]).Where(row.names.ContainsKey).ToDictionary(k=>k,k=>row.names[k]);
                var neighbors=(reading?.Neighbors??[]).Where(v=>!string.IsNullOrWhiteSpace(v)&&row.previous.Contains(v,StringComparison.Ordinal)&&v.Length<=30).ToArray();
                static string Joined(string value)=>Regex.Replace(value,@"\s+","");
                bool Covers(string value)=>required.Values.All(v=>Joined(value).Contains(Joined(v),StringComparison.OrdinalIgnoreCase));
                // A term candidate in the classifier's list is not affirmative evidence when
                // its independent paraphrase and the contextual translation both describe an ordinary action.
                if(reading!=null)foreach(var p in required.ToArray()){
                    if(doc.NameKinds.GetValueOrDefault(p.Key)=="技能"&&!Joined(reading.Meaning??"").Contains(Joined(p.Value),StringComparison.Ordinal)&&
                        reading.Neighbors?.Any(n=>row.previous.Contains(n,StringComparison.Ordinal))==true)
                    {
                        var senses=await GameTermContextReview.Ask<Sense>(new{source=row.source,context=row.context,term=p.Key},
                            "Does this speaker refer to or cast THIS NAMED ability? Return [{named:true/false,evidence}] from the source. True when it is cast, referred to by its name, or contrasted with other spells. False for an ordinary command addressed to the listener or an inflected verb describing an effect (asking someone to be quiet, binding an object, etc.). The glossary's existence does not establish casting. Cite the source action or context, not the previous translation.",settings,translate,token);
                        if(senses.FirstOrDefault()?.Named!=true)required.Remove(p.Key);
                    }
                }
                var v=answers.FirstOrDefault(a=>a.Id==row.id);
                bool exact=labels.TryGetValue(row.source,out var exactName)&&!plan.Conflicts.ContainsKey(row.source);
                if(plan.Conflicts.ContainsKey(row.source)){plan.Kept[row.source]="两条自动规则有分歧，沿用现译等待用户选择";plan.Resolved.Add(row.source);plan.Remaining.Remove(row.source);continue;}
                if((v?.State is "ordinary" or "correct")&&(!exact||row.previous==exactName)&&Covers(row.previous)){
                    plan.Kept[row.source]=v.Reason;plan.Resolved.Add(row.source);plan.Remaining.Remove(row.source);continue;
                }
                if(exact&&exactName!=null&&TranslationWorkspaceStore.Valid(row.source,exactName,syntax)&&
                    TranslationNameBody.ReviewTemplate(row.previous,syntax)==row.previous&&
                    !row.previous.Contains('\n')&&!row.previous.Contains('\r')&&
                    GameTranslationLiterals.NumbersPreserved(row.source,exactName,settings,syntax)&&TranslationLineLayout.SameSymbols(row.previous,exactName)){
                    if(row.previous!=exactName)plan.Lines[row.source]=new(row.previous,exactName,"完整原文匹配同名词条，优先使用完整标签的译名");
                    plan.Resolved.Add(row.source);plan.Remaining.Remove(row.source);continue;
                }
                string t=row.previous;var hint=(v?.Reason??"核对未解决的译名")+" "+reading?.Meaning;var template=TranslationNameBody.ReviewTemplate(t,syntax);
                bool accepted=false;
                for(int attempt=0;attempt<6&&!accepted;attempt++){
                    if(attempt>=3){
                        var exactInstructions=new{sourceLayout=TranslationNameBody.ReviewTemplate(row.source,syntax),layout=template,
                            required,neighbors,previous=row.previous,removed=row.removed,meaning=reading?.Meaning,latestFailure=hint};
                        hint="Return only a full sentence translation of the original. Reuse the valid old phrasing and preserve independently aligned words and predicates, numbers, symbols and all layout tokens exactly. A literal ⟪K0⟫ in layout stands for the matching original control/variable: output the marker once instead of the raw control. Apply 'removed' as verified evidence about a colloquial expression. If the original sense is ordinary and the stored sentence already renders it, reproduce the previous lines. There is no requirement to use a skill name in casual speech. This is verification attempt "+attempt+". Evidence: "+System.Text.Json.JsonSerializer.Serialize(exactInstructions,TranslationLanguageSpans.MessageJson);
                    }
                    var data=new[]{new{row.id,row.source,row.previous,row.context,row.names,row.removed,required,neighbors,hint,exactLabel=exact?exactName:null,layout=Regex.Split(template,@"\r\n|\r|\n")}};
                    var sentenceProfile=TranslationWorkspaceStore.WithTerms(doc,[row.source],settings,settings,syntax).Single;
                    var drafts=await GameTermContextReview.Ask<Draft>(data,"Translate the ENTIRE source sentence in CONTEXT into the requested target language. Return [{id,lines:[...]}]. Each line maps to exactly one line of layout in order. Preserve each numbered ⟪K…⟫ marker in the same line, every control, symbol, speaker, intentional blank line, number and all meaning. Preserve existing correct phrasing. Keep words together, avoid orphan closing punctuation. Respect authored boundaries; within a paragraph distribute the text across its existing lines with natural breakpoints. Use the attached names only for the named entity. Use every required canonical value verbatim and preserve the independently aligned neighboring fragments in neighbors. Do not turn an action verb into an invented surname. If exactLabel is provided this is a fixed label: output exactly that canonical translation for the complete label. Where a removed term is slang or ordinary address, use the independently established meaning in removed, preserving the characteristic or wordplay of the expression across uses. Do not erase it by substituting an incidental role, a bare pronoun, pet or shop name. Never translate context lines. "+(attempt>0?"Previous verification failed: ":"")+hint,sentenceProfile,translate,token);
                    var draft=drafts.FirstOrDefault(q=>q.Id==row.id);
                    string target=t;
                    string? failure=draft?.Lines==null?"Missing lines array":
                        !TranslationNameBody.RestoreReview(t,syntax,draft.Lines,out target)?"Preserve exactly the line array and all ⟪K…⟫ markers shown in layout":
                        !Covers(target)?"Missing required exact spelling: "+string.Join(", ",required.Values.Where(n=>!Joined(target).Contains(Joined(n)))):
                        neighbors.Any(n=>!Joined(target).Contains(Joined(n),StringComparison.Ordinal))?"Preserve these missing independent words verbatim: "+string.Join(", ",neighbors.Where(n=>!Joined(target).Contains(Joined(n)))):
                        !TranslationWorkspaceStore.Valid(row.source,target,syntax)?"Keep the source variables and control codes unchanged":
                        exact&&target!=exactName?"Use the complete label "+exactName:
                        !GameTranslationLiterals.NumbersPreserved(row.source,target,settings,syntax)?"Keep the original numeric values":
                        !RetainsSymbols(t,row.source,target)?"Keep exactly this multiset of symbols from the previous translation: "+string.Concat(t.EnumerateRunes().Where(r=>System.Text.Rune.GetUnicodeCategory(r) is System.Globalization.UnicodeCategory.OtherSymbol or System.Globalization.UnicodeCategory.MathSymbol or System.Globalization.UnicodeCategory.CurrencySymbol)):
                        !TranslationLineLayout.PreservesAuthoredLines(t,target,labels)?"Keep authored line boundaries and speaker labels":null;
                    if(failure!=null){hint=failure+" Prior rejected draft: "+System.Text.Json.JsonSerializer.Serialize(draft?.Lines,TranslationLanguageSpans.MessageJson);continue;}
                    if(target==t && row.removed.Count==0 && Covers(t) && 
                        (v?.State is "correct" or "ordinary" || reading?.Meaning!=null&&required.Count==0)){
                        plan.Kept[row.source]=reading?.Meaning??v!.Reason;plan.Resolved.Add(row.source);plan.Remaining.Remove(row.source);accepted=true;continue;
                    }
                    var proof=await GameTermContextReview.Ask<Verification>(new[]{new{row.id,row.source,row.previous,proposed=target,required,neighbors,meaning=reading?.Meaning,layout=draft.Lines,row.context,row.names,row.removed,exactLabel=exact?exactName:null}},
                        "Verify the full translation against the ORIGINAL. Return [{id,state,reason,correction:[]}]. Only on a concrete error, express the minimally corrected FULL translation as one string per line in correction, preserving layout markers. If your correction would be identical to the proposed translation, return pass. Treat the contextual meaning in removed as independently established; do not reclassify or reinstate the discarded glossary entry. State 'pass' for faithful complete target language, correct named/ordinary sense, all meanings, neighbors and speaker labels preserved, and no untranslated prose or new errors. The complete exactLabel, when supplied, overrides component names. If the entire label is exactly correct, pass it. Do not reject a correct proposal just because the previous translation was wrong. Only state fail for an actual error in proposed. If it fails, specify the exact correction in Chinese.",settings,translate,token);
                    var ok=proof.FirstOrDefault(p=>p.Id==row.id);
                    if(ok==null||ok.State!="pass"&&!(ok.Correction?.SequenceEqual(draft.Lines)==true)){
                        hint=(ok?.Reason??hint)+(ok?.Correction is {Length:>0} fix?" Suggested complete lines for verification: "+System.Text.Json.JsonSerializer.Serialize(fix):"");
                        continue;
                    }
                    if(t!=target)plan.Lines[row.source]=new(t,target,"待核对整句重译 · "+(v?.Reason??ok.Reason));else plan.Kept[row.source]=ok.Reason;
                    plan.Resolved.Add(row.source);plan.Remaining.Remove(row.source);accepted=true;
                }
                // For a discarded common noun, double-check who owns or addresses whom;
                // mistranslating possessive "my X" as "I, X" reverses the participants.
                bool possessive=row.removed.Keys.Any(k=>Regex.IsMatch(row.source,@"\b(?:my|your|his|her|our|their)\s+"+Regex.Escape(k)+@"\b",RegexOptions.IgnoreCase));
                if(accepted&&possessive&&plan.Lines.TryGetValue(row.source,out var changed)&&
                    !(Regex.IsMatch(row.source,@"^My\s",RegexOptions.IgnoreCase)&&changed.New.StartsWith("我的",StringComparison.Ordinal))){
                    var checks=await GameTermContextReview.Ask<Fidelity>(new{row.source,proposed=changed.New},
                        "Independently compare participants in the source and target. Return [{faithful:true/false,error}]. In particular, distinguish 'my friend did X' from 'I did X' or 'I, the friend, did X'. If the target changes who performed an action, faithful=false. Do not judge terms, style or unrelated matters in this check.",settings,translate,token);
                    if(checks.FirstOrDefault() is not {Faithful:true}){accepted=false;hint=checks.FirstOrDefault()?.Error??"Verify the referent of the possessive";plan.Lines.Remove(row.source);plan.Resolved.Remove(row.source);}
                }
                if(!accepted){
                    // An independent source-first pass avoids repeating a verifier's contradictory feedback.
                    for(int retry=0;retry<4&&!accepted;retry++){
                        var inputs2=new[]{new{row.id,row.source,context=row.context,meaning=row.removed,required,neighbors,
                            sourceLayout=TranslationNameBody.ReviewTemplate(row.source,syntax),previousLayout=Regex.Split(template,@"\r\n|\r|\n"),feedback=hint}};
                        object fallbackInput=inputs2;
                        if(retry>=2){
                            // Remove erroneous old prose from the prompt, keeping only the immutable layout.
                            var skeleton=Regex.Split(template,@"\r\n|\r|\n").Select(l=>new{empty=l.Length==0,markers=Regex.Matches(l,@"⟪K\d+⟫").Select(m=>m.Value)});
                            fallbackInput=new[]{new{row.id,source=TranslationNameBody.ReviewTemplate(row.source,syntax),
                                context=row.context,verifiedGloss=row.removed,required,neighbors,skeleton,attempt=retry,
                                instruction="Translate the original, including wordplay and modified nouns. Do not copy a previous draft. Every marker stands for an immutable variable."}};
                        }
                        var back=await GameTermContextReview.Ask<Draft>(fallbackInput,"Translate this entire game line afresh into the requested target language. Return [{id,lines}]. Use the verified common-word meaning and preserve speaker versus addressee, grammatical ownership, verbs, controls and play on words. Match the shape of previousLayout exactly. Render every variable as its numbered marker. Required names and neighbors must remain. A previous reviewer's feedback may contradict itself; use original meaning to adjudicate it.",settings,translate,token);
                        if(back.FirstOrDefault(q=>q.Id==row.id)?.Lines is not {} lines||!TranslationNameBody.RestoreReview(t,syntax,lines,out var target)||
                            !Covers(target)||neighbors.Any(n=>!Joined(target).Contains(Joined(n)))||!TranslationWorkspaceStore.Valid(row.source,target,syntax)||
                            !GameTranslationLiterals.NumbersPreserved(row.source,target,settings,syntax)||!RetainsSymbols(t,row.source,target)||
                            !TranslationLineLayout.PreservesAuthoredLines(t,target,labels)||exact&&target!=exactName){hint="Ensure marker sequence, numbers, glyphs, names, adjacent words and line boundaries are all preserved.";continue;}
                        var second=await GameTermContextReview.Ask<Fidelity>(new{row.source,translation=target,verifiedMeaning=row.removed,required,neighbors},
                            "Compare only original and translation, given the independent word meanings. Return [{faithful:true/false,error}]. Check actor, object, action and meaning. A possessive is not an appositive. Allow idiomatic target wording. Set false ONLY for a specific source fact that changed, citing it; otherwise true. Do not reinstate a discarded term.",settings,translate,token);
                        if(second.FirstOrDefault() is not {Faithful:true}){hint=second.FirstOrDefault()?.Error??hint;continue;}
                        if(target!=t)plan.Lines[row.source]=new(t,target,"整句重译 · 按上下文复核行动者、称呼及相邻词");else plan.Kept[row.source]="逐句核对语境和行动者后沿用现译";
                        plan.Resolved.Add(row.source);plan.Remaining.Remove(row.source);accepted=true;
                    }
                }
                if(!accepted)plan.Remaining[row.source]="整句重译校验未通过："+hint;
            }
        }
        var replacements=plan.Lines.Where(p=>RemovedMeanings(p.Key).Count>0).ToArray();
        foreach(var batch in replacements.Chunk(8)){
            var oldReadings=batch.Select((p,id)=>new{id,source=p.Key,oldText=p.Value.Old,meaning=RemovedMeanings(p.Key)});
            var rejected=await GameTermContextReview.Ask<Residue>(oldReadings,"For each original sentence align the discarded glossary word with the PREVIOUS translation. Return [{id,wrongSpans:[]}]. Return only the shortest literal old target substring which positively expresses a wrong sense for that particular word, including a wrong interpretation as a physical state or place instead of a person. Do not include verbs or adjacent meanings that actually appear elsewhere in the original. If unclear, return an empty list. Fragments must be verbatim.",settings,translate,token);
            foreach(var row in rejected.Where(x=>x.Id>=0&&x.Id<batch.Length)){
                var (source,edit)=batch[row.Id];
                var forbidden=(row.WrongSpans??[]).Where(v=>!string.IsNullOrWhiteSpace(v)&&v.Length>=2&&edit.Old.Contains(v)&&edit.New.Contains(v)).Distinct().ToArray();
                if(forbidden.Length==0)continue;
                bool ok=false;var layout=TranslationNameBody.ReviewTemplate(edit.New,syntax);string hint="";
                var words=Regex.Matches(source,@"(?<![A-Za-z])[A-Za-z]{2,}(?:-[A-Za-z]{2,})+(?![A-Za-z])").Select(m=>m.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var parallels=words.ToDictionary(word=>word,word=>rows.Where(p=>p.Key!=source&&p.Key.Contains(word,StringComparison.OrdinalIgnoreCase))
                    .Take(5).Select(p=>new{original=p.Key,prior=p.Value}).ToArray());
                var explains=await GameTermContextReview.Ask<Paraphrase>(new{source,parallels,verifiedMeaning=RemovedMeanings(source)},
                    "Paraphrase the WHOLE original in plain standard English, including informal verbs, idioms and deliberate comic mispronunciations. Use parallel occurrences to decode each distorted word. Return [{meaning,expressions:{}}]. For any word in parallels with independent corpus support, expressions maps its verbatim source spelling to the short, ordinary target-language head word that conveys the same underlying meaning. Do not translate sounds literally or invent anatomy or actions. Do not use earlier mistranslations of the discarded term. Return empty expressions if there are no attested equivalents.",settings,translate,token);
                var paraphrase=explains.FirstOrDefault();
                var anchors=(paraphrase?.Expressions??new()).Where(p=>parallels.TryGetValue(p.Key,out var pairs)&&
                    !string.IsNullOrWhiteSpace(p.Value)&&pairs.Any(q=>q.prior.Contains(p.Value,StringComparison.Ordinal))).ToDictionary();
                for(int attempt=0;attempt<3&&!ok;attempt++){
                    var skeleton=Regex.Split(layout,@"\r\n|\r|\n").Select(line=>new{empty=line.Length==0,markers=Regex.Matches(line,@"⟪K\d+⟫").Select(m=>m.Value)});
                    var drafts=await GameTermContextReview.Ask<Draft>(new[]{new{id=0,original=TranslationNameBody.ReviewTemplate(source,syntax),targetLineStructure=skeleton,plainMeaning=paraphrase?.Meaning,requiredWording=anchors,names=Names(source).Where(labels.ContainsKey).ToDictionary(k=>k,k=>labels[k]),meaning=RemovedMeanings(source),feedback=hint}},
                        "Translate the entire ORIGINAL in your own words. Return [{id,lines}]. Reconstruct the subject, action and the noun that each descriptive modifier qualifies. Use the plain meaning to decode dialect and use each independently attested target word in requiredWording. Use the verified term interpretation exactly once per occurrence. Do not invent an additional unrelated action or state performed by the speaker or subject. Ignore all examples in the gloss except to interpret the word. Retain all numbered markers in their required lines.",settings,translate,token);
                    if(drafts.FirstOrDefault()?.Lines is not {} fresh||!TranslationNameBody.RestoreReview(edit.New,syntax,fresh,out var value)||
                        forbidden.Any(value.Contains)||anchors.Values.Any(word=>!value.Contains(word,StringComparison.Ordinal))||!TranslationWorkspaceStore.Valid(source,value,syntax)||!RetainsSymbols(edit.Old,source,value)||
                        !GameTranslationLiterals.NumbersPreserved(source,value,settings,syntax)||!TranslationLineLayout.PreservesAuthoredLines(edit.Old,value,labels)){
                        hint="Omit unsupported fragments; preserve all protected parts in layout. Attempt "+(attempt+1);continue;
                    }
                    var residue=await GameTermContextReview.Ask<Residue>(new[]{new{id=0,original=source,translation=value,discardedMeanings=forbidden}},
                        "The discardedMeanings are wrong readings of one word in this source. Does the translation STILL state any discarded meaning, even using synonyms or different characters? Return [{id,wrongSpans:[]}]. When it does, quote the part of the translation asserting that wrong extra fact. Return empty if the translation describes only what the original actually asserts.",settings,translate,token);
                    if(residue.FirstOrDefault()?.WrongSpans is not {Length:0}){
                        hint="The translation still asserts an extra fact that the original does not. Keep only its supported action and referents.";continue;
                    }
                    var verified=await GameTermContextReview.Ask<Fidelity>(new{source,proposed=value,meaning=RemovedMeanings(source)},
                        "Return [{faithful:true/false,error}]. Does proposed preserve the original actions and referents without keeping a second unsupported interpretation? Ignore harmless differences in style.",settings,translate,token);
                    if(verified.FirstOrDefault()?.Faithful!=true){hint=verified.FirstOrDefault()?.Error??"Check original meaning";continue;}
                    plan.Lines[source]=new(edit.Old,value,"整句重译 · 清除仍夹带的旧词义并复核上下文");ok=true;
                }
                if(!ok){plan.Lines.Remove(source);plan.Resolved.Remove(source);plan.Remaining[source]="重译仍夹带旧词义，暂保留原值："+string.Join("、",forbidden);}
            }
        }
        return plan;
    }
}
