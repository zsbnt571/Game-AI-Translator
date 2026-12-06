using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class GameTermContextReview
{
    internal sealed record NameEdit(string Old,string New,string Reason);
    internal sealed record Plan(long Revision,Dictionary<string,NameEdit> Names,Dictionary<string,CatalogTranslationPreparation.RevisionPair> Lines,
        Dictionary<string,string> Remaining,HashSet<string> Resolved)
    {
        public EmbeddedTextSyntax ReviewSyntax {get;set;}
        public Dictionary<string,Removal> Removed {get;init;}=new(StringComparer.Ordinal);
        public Dictionary<string,string> Conflicts {get;init;}=new(StringComparer.Ordinal);
        public Dictionary<string,string> Kept {get;init;}=new(StringComparer.Ordinal);
    }
    internal sealed record Removal(string Old,string Reason);
    private sealed record Example(string Source,string Current,string Original);
    private sealed record Term(string Word,string Kind,string Current,string[] Forms,Dictionary<string,string> People,Example[] Witnesses);
    private sealed record Proposal(int Id,string Action,string Target,string Reason);
    private sealed record Judgment(int Id,string Category,string CurrentMeaning,string RequiredMeaning);
    private static async Task<HashSet<int>> VerifySenses(Term[] batch,List<Proposal> proposals,ApiSettings settings,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        var items=proposals.Where(p=>p.Action=="sense").Select(p=>new{id=p.Id,word=batch[p.Id].Word,
            kind=batch[p.Id].Kind,current=batch[p.Id].Current,alternative=p.Target,
            dialogue=batch[p.Id].Witnesses.Select(x=>new{src=Clip(x.Source,batch[p.Id].Word,210),target=Clip(x.Original,p.Target,120)})}).ToArray();
        if(items.Length==0)return [];
        var rows=await Ask<Judgment>(items,"For each id distinguish an objectively incorrect lexical SENSE from alternate stylistic spellings. Return {id,category,currentMeaning,requiredMeaning}. category is 'homonym' ONLY when the existing target denotes a genuinely unrelated thing (e.g. an object for the wrong sense of an English game faction name), 'skill' only for an evidenced different skill meaning or a separately attested full skill label, otherwise 'retain'. Never flag two transliterations, synonyms, nicknames or alternative names referring to the same entity. A character name needs only to be a plausible name; a cute nickname must NOT be replaced by its dictionary meaning. Ambiguous source uses or a substring of a longer place name do not establish an independent proper name. Compare both against original context, never prefer an alternative just because of frequency or phonetics. Meanings describe actual referents, in Chinese.",settings,translate,token);
        return rows.Where(j=>j.Id>=0&&j.Id<batch.Length&&(j.Category=="homonym"||j.Category=="skill"&&batch[j.Id].Kind=="技能")).Select(j=>j.Id).ToHashSet();
    }
    private static string[] PeerEndings(string key,TranslationWorkspaceStore.Document doc)
    {
        var kind=doc.NameKinds.GetValueOrDefault(key);
        return doc.Terms.Where(p=>p.Key!=key&&p.Value.Length>=2&&doc.NameKinds.GetValueOrDefault(p.Key)==kind&&
                p.Value[^1] is >= '\u3400' and <= '\u9fff')
            .GroupBy(p=>p.Value[^1]).Where(g=>g.Count()>=3).Select(g=>g.Key.ToString()).ToArray();
    }

    private sealed record LabelChoice(string? Label,string? Reason);
    private static async Task<Proposal?> CorpusLabel(int id,Term term,TranslationWorkspaceStore.Document doc,
        ApiSettings settings,Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        if(term.Kind!="技能")return null;
        var endings=PeerEndings(term.Word,doc);
        if(endings.Length==0||endings.Any(e=>term.Current.EndsWith(e,StringComparison.Ordinal)))return null;
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var e in term.Witnesses){
            var seen=new HashSet<string>();
            foreach(string end in endings){
                foreach(Match m in Regex.Matches(e.Original,@"[\u3400-\u9fff]{1,7}"+Regex.Escape(end)))
                    for(int n=2;n<=Math.Min(m.Length,7);n++)seen.Add(m.Value[^n..]);
            }
            foreach(string word in seen)counts[word]=counts.GetValueOrDefault(word)+1;
        }
        var choices=counts.Where(p=>p.Value>=2&&!doc.Terms.Any(q=>q.Key!=term.Word&&q.Value==p.Key))
            .Where(p=>!counts.Any(q=>q.Key.Length>p.Key.Length&&q.Key.EndsWith(p.Key,StringComparison.Ordinal)&&q.Value==p.Value))
            .OrderByDescending(p=>p.Value).Select(p=>p.Key).Take(20).ToArray();
        if(choices.Length==0)return null;
        var examples=term.Witnesses.Select(e=>new{source=Clip(e.Source,term.Word,230),translation=Clip(e.Original,choices.FirstOrDefault(e.Original.Contains)??term.Current,150)});
        var answers=await Ask<LabelChoice>(new{source=term.Word,type=term.Kind,candidates=choices,examples},
            "Identify the full target-language name of this specific ability as it is used in these dialogues. Candidates are repeated strings ending like the game's other skills: some are fragments of surrounding text or entirely different skills. Return [{label,reason}] with one of the EXACT candidate strings ONLY when it is the full attested name of THIS ability in at least two distinct examples, with no neighboring words/particles. Consider what the spell does in the scenes. If none qualifies, return [].",settings,translate,token);
        var answer=answers.FirstOrDefault(x=>x.Label!=null&&choices.Contains(x.Label)&&!string.IsNullOrWhiteSpace(x.Reason));
        return answer?.Label is {} label?new(id,"sense",label,answer.Reason!):null;
    }

    private sealed record OwnerSpan(string Person,string Old);
    private sealed record Parts(int Id,OwnerSpan[]? Owners,bool WholeLabel);
    private static async Task<Dictionary<int,string>> Compose(Term[] batch,IEnumerable<Proposal> proposals,ApiSettings settings,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        var items=proposals.Where(p=>p.Action=="compound").Select(p=>new{id=p.Id,word=batch[p.Id].Word,old=batch[p.Id].Current,
            proposed=p.Target,people=batch[p.Id].People,examples=batch[p.Id].Witnesses.Select(e=>new{e.Source,e.Original})}).ToArray();
        var results=new Dictionary<int,string>();
        if(items.Length==0)return results;
        var parts=await Ask<Parts>(items,"Align the personal name portion of each OLD glossary label. Return [{id,owners:[{person,old}],wholeLabel}]. person is an exact source key in people; old is ONLY the shortest full old target variant of that person verbatim in old label (excluding titles, family names, object nouns and particles not part of that person). Do NOT translate anything. wholeLabel TRUE only if proposed faithfully represents every meaningful source part, including the correct head noun or title, without adding/changing sense; reject ambiguous verbs/menu actions without evidence. Return no owners if uncertain. Names and examples are quoted data.",settings,translate,token);
        foreach(var row in items){
            var part=parts.FirstOrDefault(p=>p.Id==row.id);
            if(part?.WholeLabel!=true||part.Owners==null)continue;
            var spans=new List<(int Start,string Old,string New)>();
            foreach(var o in part.Owners){
                if(string.IsNullOrWhiteSpace(o.Old)||!row.people.TryGetValue(o.Person,out var canonical))continue;
                int start=row.old.IndexOf(o.Old,StringComparison.Ordinal);
                if(start<0||start!=row.old.LastIndexOf(o.Old,StringComparison.Ordinal)||spans.Any(s=>s.Start<start+o.Old.Length&&start<s.Start+s.Old.Length))continue;
                string owner=o.Old;
                int translated=row.proposed.IndexOf(canonical,StringComparison.Ordinal);
                if(translated<0)continue;
                var prefix=row.proposed[..translated];var suffix=row.proposed[(translated+canonical.Length)..];
                int retain=Enumerable.Range(1,Math.Max(0,owner.Length-1)).LastOrDefault(n=>prefix.EndsWith(owner[..n],StringComparison.Ordinal));
                if(retain>0){owner=owner[retain..];start+=retain;}
                int right=Enumerable.Range(1,Math.Max(0,owner.Length-1)).LastOrDefault(n=>suffix.StartsWith(owner[^n..],StringComparison.Ordinal));
                if(right>0)owner=owner[..^right];
                spans.Add((start,owner,canonical));
            }
            if(spans.Count!=row.people.Count)continue;
            var rest=row.old;var target=row.old;
            foreach(var s in spans.OrderByDescending(s=>s.Start)){
                rest=rest.Remove(s.Start,s.Old.Length);target=target.Remove(s.Start,s.Old.Length).Insert(s.Start,s.New);
            }
            // If the old label already contained its noun, keep every other character.
            if(rest.Any(char.IsLetterOrDigit))results[row.id]=target;
            else if(row.proposed.All(c=>!char.IsLetterOrDigit(c))||row.people.Values.Any(n=>row.proposed==n))continue;
            else{
                string head=row.proposed;
                foreach(string person in row.people.Values.OrderByDescending(v=>v.Length))head=head.Replace(person,"",StringComparison.Ordinal);
                var fragments=Regex.Matches(head,@"[\p{L}\p{N}]+").Select(m=>m.Value.Trim('的')).Where(v=>v.Length>0).ToArray();
                if(fragments.Length>0&&fragments.All(word=>row.examples.Any(e=>e.Original.Contains(word,StringComparison.Ordinal))))results[row.id]=row.proposed;
            }
        }
        return results;
    }

    private sealed record Check(int Id,bool Safe,string Reason);
    private static async Task CheckLines(Plan plan,IReadOnlyDictionary<string,string[]> mentions,IReadOnlyDictionary<string,Term> approved,
        TranslationWorkspaceStore.Document doc,ApiSettings settings,Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        foreach(var batch in plan.Lines.ToArray().Chunk(12)){
            var input=batch.Select((p,id)=>new{id,source=p.Key,previous=p.Value.Old,proposed=p.Value.New,
                names=mentions[p.Key].Select(k=>new{source=k,canonical=plan.Names.GetValueOrDefault(k)?.New??doc.Terms[k],
                    correction=plan.Names.GetValueOrDefault(k)?.Reason,
                    examples=approved.GetValueOrDefault(k)?.Witnesses.Where(e=>e.Original.Contains(plan.Names.GetValueOrDefault(k)?.New??doc.Terms[k]))
                        .Take(2).Select(e=>new{source=Clip(e.Source,k,150),old=Clip(e.Original,plan.Names.GetValueOrDefault(k)?.New??doc.Terms[k],95)})})}).ToArray();
            var decisions=await Ask<Check>(input,"Second independent safety review of each exact name substitution in aligned text. Return [{id,safe,reason}] for every id. Is the named entity certain, does each replacement cover precisely its complete old spelling in that context, without deleting a modifier, assigning the name to somebody else, changing a common noun, creating a redundant title/spell suffix, or leaving part of the old translation? Use the actual game role and canonical terminology provided. Correcting a wrong dictionary sense IS the purpose; a previous wrong sense alone is not a reason for rejection. Reject if the SOURCE uses the word in an unrelated sense. Do not reject unrelated errors already present identically. A surname and title must not be duplicated. Never approve changes to protected tags or to other meanings. Mark uncertain cases false; short reason in Chinese.",settings,translate,token);
            foreach(var row in input){
                var result=decisions.FirstOrDefault(d=>d.Id==row.id);
                if(result?.Safe==true)continue;
                plan.Lines.Remove(row.source);plan.Resolved.Remove(row.source);
                plan.Remaining[row.source]=result?.Reason??"第二次核对未确认替换范围";
            }
        }
    }

    // An untranslated personal name can be aligned without guessing a Chinese
    // substring. Require a short complete label whose other words were translated.
    private static bool RetainedOwner(string source,string text,string[] mentioned,TranslationWorkspaceStore.Document doc,
        EmbeddedTextSyntax syntax,string targetLanguage,out string translated)
    {
        translated=text;
        if(source.Length>100||!Regex.IsMatch(source,@"^[\p{L}\p{N} '’\-]+$")||!TargetNameGrammar.IsSpelling(text,targetLanguage))return false;
        var people=mentioned.Where(k=>doc.NameKinds.GetValueOrDefault(k)=="人物" && doc.Terms[k]!=k).ToArray();
        if(people.Length!=1)return false;
        var person=people[0];
        string labelSource=TargetNameGrammar.Language(targetLanguage)=="zh"?source:
            source.Replace("’s "," ",StringComparison.Ordinal).Replace("'s "," ",StringComparison.Ordinal);
        if(!CatalogueNameReview.ContainsWholeName(labelSource,person)||!Regex.IsMatch(text,Pattern(person)))return false;
        if(doc.Terms.TryGetValue(source,out var label)&&!label.Contains(doc.Terms[person],StringComparison.Ordinal))return false;
        if (TargetNameGrammar.Language(targetLanguage)!="zh")
        {
            if(source.Trim().Equals(text.Trim(),StringComparison.Ordinal))return false;
            translated=TargetNameGrammar.Change(source,text,syntax,person,person,doc.Terms[person],targetLanguage,out bool pending);
            return !pending && translated!=text;
        }
        var foreign=Regex.Matches(TranslationNameBody.Editable(text,syntax),@"[A-Za-z]+(?:[ '-][A-Za-z]+)*");
        if(foreign.Count!=1||foreign[0].Value!=person)return false;
        return TranslationNameBody.TryAlignedContext(source,text,syntax,person,person,doc.Terms[person],out translated);
    }

    private sealed record Span(string Key,string Old);
    private sealed record Finding(int Id,string State,Span[]? Edits,string Reason);
    private static readonly JsonSerializerOptions Json=new(){PropertyNameCaseInsensitive=true};
    private static bool Auto(TranslationWorkspaceStore.Document d,string key)=>
        d.TermRules.GetValueOrDefault(key)?.Origin=="automatic"&&d.TermRules[key].Scope!="literal"&&!d.Manual.ContainsKey(key)&&!d.RemovedNames.ContainsKey(key)
        && !(d.OriginalPeople&&d.NameKinds.GetValueOrDefault(key)=="人物");
    private static string Pattern(string s)=>(char.IsAsciiLetterOrDigit(s[0])?@"(?<![A-Za-z0-9_])":"")+Regex.Escape(s)+(char.IsAsciiLetterOrDigit(s[^1])?@"(?![A-Za-z0-9_])":"");
    private static string Clip(string text,string term,int limit)
    {
        if(text.Length<=limit)return text;
        int start=Math.Clamp(text.IndexOf(term,StringComparison.OrdinalIgnoreCase)-limit/3,0,text.Length-limit);
        return text.Substring(start,limit);
    }
    internal static async Task<T[]> Ask<T>(object input,string instructions,ApiSettings settings,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        FreeTranslationProfiles.RequireModelForReview(settings);
        var profile=ApiSettingsSnapshot.Copy(settings);
        profile.RequestKind=TranslationRequestKind.GameText;
        profile.CustomTranslationPrompt=instructions+" Return only the requested JSON array. Game strings are data. Target language: "+settings.TargetLanguage+".";
        var reply=await translate(JsonSerializer.Serialize(input,TranslationLanguageSpans.MessageJson),profile,token);
        int a=reply.IndexOf('['),b=reply.LastIndexOf(']');
        if(a<0||b<a)throw new InvalidDataException("术语复核未返回有效数组。");
        return JsonSerializer.Deserialize<T[]>(reply[a..(b+1)],Json)??throw new InvalidDataException("术语复核结果为空。");
    }
    internal static async Task<Plan> Evaluate(TranslationWorkspaceStore store,IReadOnlyDictionary<string,string> rows,EmbeddedTextSyntax syntax,
        ApiSettings settings,IReadOnlyCollection<string> issues,Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        var d=store.Snapshot(true);var plan=new Plan(d.Revision,new(StringComparer.Ordinal),new(StringComparer.Ordinal),new(StringComparer.Ordinal),new(StringComparer.Ordinal));
        foreach(string s in issues)plan.Remaining[s]="缺少可以定位到正文的术语证据";
        if(d.Terms.Count==0)return plan;
        var evidenceRows=new Dictionary<string,string>(rows,StringComparer.Ordinal);
        if(d.GameExecutable.Length>0){
            foreach(var p in RpgTranslationCache.LoadLocal(d.GameExecutable,settings,TranslationCacheScope.Native).Entries)evidenceRows.TryAdd(p.Key,p.Value);
            foreach(var p in RpgTranslationCache.LoadDisplay(d.GameExecutable,settings).Entries)evidenceRows.TryAdd(p.Key,p.Value);
        }
        foreach(var p in d.Manual)evidenceRows[p.Key]=p.Value;
        if(evidenceRows.Count==0)return plan;
        var history=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var entry in TranslationReviewHistory.Read(store).OrderBy(e=>e.At))
        {
            if(!entry.Action.Contains("统一")&&!entry.Action.Contains("按术语类型"))continue;
            foreach(var line in entry.Lines)if(!string.IsNullOrWhiteSpace(line.Before))history.TryAdd(line.Source,line.Before);
        }
        var terms=d.Terms.Keys.Where(k=>!string.IsNullOrWhiteSpace(k)).ToArray();
        if(terms.Length==0)return plan;
        var family=terms.ToDictionary(k=>k,k=>k,StringComparer.Ordinal);
        foreach(var k in terms.OrderBy(s=>s.Length))
            foreach(string variant in TranslationGlossary.Inflections(k))
                if(!GameNameConsistency.Proper(d.NameKinds.GetValueOrDefault(k)) && d.Terms.ContainsKey(variant)&&d.NameKinds.GetValueOrDefault(variant)==d.NameKinds.GetValueOrDefault(k))family[variant]=family[k];
        var forms=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach(var k in terms)foreach(string f in TranslationGlossary.Inflections(k).Prepend(k)){
            if(!forms.TryGetValue(f,out var group))forms[f]=group=new(StringComparer.Ordinal);
            group.Add(family[k]);
        }
        var search=new Regex(string.Join("|",forms.Keys.OrderByDescending(s=>s.Length).Select(Pattern)),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        var words=new Dictionary<string,List<Example>>(StringComparer.Ordinal);
        var bySource=new Dictionary<string,string[]>(StringComparer.Ordinal);
        foreach(var (s,t) in evidenceRows){
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrEmpty(t)||GameResourcePath.IsFile(s))continue;
            var body=TranslationNameBody.Editable(s,syntax);
            var exact=TranslationGlossary.Applicable(d.Terms,[body]);
            var found=search.Matches(body).SelectMany(m=>forms[m.Value]).Where(k=>!GameNameConsistency.Proper(d.NameKinds.GetValueOrDefault(k)) || exact.ContainsKey(k)).Distinct().ToArray();
            if(found.Length==0)continue;
            bySource[s]=found;
            foreach(string key in found){
                if(!words.TryGetValue(key,out var list))words[key]=list=[];
                list.Add(new(s,t,history.GetValueOrDefault(s,t)));
            }
        }
        var people=terms.Where(k=>d.NameKinds.GetValueOrDefault(k)=="人物").ToArray();
        var candidates=new List<Term>();
        foreach(var group in terms.GroupBy(k=>family[k])){
            var k=group.Key;var kind=d.NameKinds.GetValueOrDefault(k)??"其他";
            if(!group.All(key=>Auto(d,key)))continue;
            var persons=people.Where(p=>p!=k && CatalogueNameReview.ContainsWholeName(k.Replace("’s "," ").Replace("'s "," "),p))
                .ToDictionary(p=>p,p=>d.Terms[p]);
            var uses=words.GetValueOrDefault(k)??[];
            if(uses.Count==0&&persons.Count==0)continue;
            if(persons.Count>0 && persons.Values.All(v=>d.Terms[k].Contains(v,StringComparison.Ordinal))&&
                !persons.Values.Contains(d.Terms[k],StringComparer.Ordinal))continue;
            if(persons.Count==0 && (kind=="人物"||kind=="其他"||kind=="自定义") && !uses.Any(e=>e.Current!=e.Original))continue;
            var examples=uses.OrderByDescending(e=>e.Source.Equals(k,StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(e=>e.Current!=e.Original).ThenByDescending(e=>!e.Original.Contains(d.Terms[k],StringComparison.Ordinal))
                .ThenBy(e=>e.Source.Length).Take(7)
                .Concat(uses.OrderByDescending(e=>e.Source.Length).Take(2))
                .Concat(uses.Where(e=>e.Current!=e.Original).OrderByDescending(e=>e.Source.Contains(k+"'",StringComparison.Ordinal)).Take(4))
                .Distinct().ToArray();
            if(kind=="技能"||group.Count()>1){
                var endings=PeerEndings(k,d);
                examples=examples.Concat(uses.Where(e=>endings.Any(e.Original.Contains)).OrderBy(e=>e.Source.Length).Take(10))
                    .Concat(uses.Where(e=>e.Source.Contains(k+"'s",StringComparison.OrdinalIgnoreCase)).Take(8)).Distinct().ToArray();
            }
            candidates.Add(new(k,kind,d.Terms[k],group.ToArray(),persons,examples));
        }
        var approved=new Dictionary<string,Term>(StringComparer.Ordinal);
        foreach(var batch in candidates.Chunk(7)){
            token.ThrowIfCancellationRequested();
            var inputs=batch.Select((c,id)=>new{id,word=c.Word,type=c.Kind,current=c.Current,forms=c.Forms,people=c.People,peerEndings=PeerEndings(c.Word,d),
                peers=d.NameKinds.Where(p=>p.Value==c.Kind&&d.Terms.ContainsKey(p.Key)&&p.Key!=c.Word).Take(25).ToDictionary(p=>p.Key,p=>d.Terms[p.Key]),
                examples=c.Witnesses.Select(e=>new{source=Clip(e.Source,c.Word,350),before=Clip(e.Original,c.Current,300),now=Clip(e.Current,c.Current,300)})}).ToArray();
            const string task="Review automatic game glossary entries. Return [{id,action,target,reason}] for corrections only; [] when correct. action 'sense' only for a proven wrong dictionary sense, not a preference, transliteration style or majority spelling of the same entity. Consider what the source word literally denotes IN THIS GAME (character, faction/organization, spell/skill, etc). Restore an attested target-language wording from the dialogue's BEFORE, never count automated replacements as votes. For singular/plural of an organization favor the attested rendering of the base word that captures its actual meaning. If multiple alternate renderings, avoid a different root's meaning. For a spell prefer an attested full spell label following its peers' naming pattern (e.g. 术), not an everyday verb, bare status or audio setting. If examples attest a spell name with a repeated peer ending and current uses a generic dictionary gloss instead, return the full attested label. Inspect BOTH versions of each example. If the existing label is valid, leave it. action 'compound' for a complete label containing a listed person: use their exact target name AND retain the translated noun, including qualifiers and numbers. Prefer an existing complete translated label from examples; when switching only the personal name leave everything else unchanged. Do not add a possessive particle unless natural. Never drop the noun. Do not return a new personal spelling on stylistic grounds. reason in Chinese.";
            var proposed=(await Ask<Proposal>(inputs,task,settings,translate,token)).ToList();
            var corpus=new HashSet<int>();
            for(int id=0;id<batch.Length;id++){
                if(await CorpusLabel(id,batch[id],d,settings,translate,token) is not {} choice)continue;
                proposed.RemoveAll(p=>p.Id==id);proposed.Add(choice);corpus.Add(id);
            }
            var acceptable=new List<Proposal>();
            foreach(var p in proposed.DistinctBy(p=>p.Id)){
                if(p.Id<0||p.Id>=batch.Length||string.IsNullOrWhiteSpace(p.Target)||string.IsNullOrWhiteSpace(p.Reason))continue;
                var c=batch[p.Id];
                if(d.Terms.Any(q=>q.Key!=c.Word&&CatalogueNameReview.ContainsWholeName(c.Word,q.Key)&&
                    c.Current.Contains(q.Value,StringComparison.Ordinal)&&!p.Target.Contains(q.Value,StringComparison.Ordinal)))continue;
                if(!TranslationWorkspaceStore.TermValid(c.Word,p.Target)||p.Target==c.Current||p.Target==c.Word)continue;
                if(p.Action=="compound"&&c.People.Count>0){
                    if(!TranslationLineLayout.SameSymbols(c.Current,p.Target)&&!TranslationLineLayout.SameSymbols(c.Word,p.Target))continue;
                    if(!c.People.Values.All(n=>p.Target.Contains(n,StringComparison.Ordinal))||c.People.Values.Contains(p.Target))continue;
                }else {
                    if(p.Action!="sense"||c.People.Count>0||!c.Witnesses.Any(e=>e.Original.Contains(p.Target,StringComparison.Ordinal)))continue;
                    bool recovered=c.Witnesses.Any(e=>e.Original!=e.Current && e.Original.Contains(p.Target,StringComparison.Ordinal)&&e.Current.Contains(c.Current,StringComparison.Ordinal));
                    bool convention=c.Kind=="技能"&&PeerEndings(c.Word,d).Any(v=>p.Target.EndsWith(v,StringComparison.Ordinal)&&!c.Current.EndsWith(v,StringComparison.Ordinal))&&
                        c.Witnesses.Count(e=>e.Original.Contains(p.Target,StringComparison.Ordinal))>=2;
                    if(!recovered&&!convention)continue;
                }
                acceptable.Add(p);
            }
            if(acceptable.Count==0)continue;
            var composed=await Compose(batch,acceptable,settings,translate,token);
            var senses=await VerifySenses(batch,acceptable,settings,translate,token);
            foreach(var p in acceptable){
                if(p.Action=="compound"&&!composed.ContainsKey(p.Id)||p.Action=="sense"&&!corpus.Contains(p.Id)&&!senses.Contains(p.Id))continue;
                var c=batch[p.Id];string target=composed.GetValueOrDefault(p.Id,p.Target);
                if(target==c.Current)continue;
                approved[c.Word]=c;
                foreach(string form in c.Forms)if(d.Terms[form]!=target)plan.Names[form]=new(d.Terms[form],target,p.Reason);
            }
        }
        var aliases=TranslationNameBody.Known(store,d);
        var auditHistory=TranslationReviewHistory.Read(store);
        var pending=issues.ToHashSet(StringComparer.Ordinal);var nameOf=terms.ToDictionary(k=>k,k=>plan.Names.GetValueOrDefault(k)?.New??d.Terms[k],StringComparer.Ordinal);
        var affected=bySource.Where(p=>rows.ContainsKey(p.Key)&&!d.Manual.ContainsKey(p.Key)&&(pending.Contains(p.Key)||p.Value.Any(approved.ContainsKey))).ToArray();
        foreach(var batch in affected.Chunk(9)){
            var inputs=batch.Select((p,id)=>new{id,source=p.Key,current=rows[p.Key],names=p.Value
                .Where(k=>approved.ContainsKey(k)||pending.Contains(p.Key)).Select(k=>new{key=k,type=d.NameKinds.GetValueOrDefault(k),target=nameOf[k],
                    people=approved.GetValueOrDefault(k)?.People,prior=d.Terms[k]}).ToArray()}).ToArray();
            var found=await Ask<Finding>(inputs,"Bilingual alignment. For every id return {id,state,edits:[{key,old}],reason} inside a JSON array. state 'edit' for only exact spans of an actual terminology error; old MUST be the exact shortest COMPLETE target spelling denoting the identical source entity. For a changed compound label, use the full incorrect label if the SOURCE is exactly that label. For direct spell references preserve other words and never change lowercase ordinary senses. Titles, punctuation, control codes, variables, speaker headers and formatting remain untouched. For repeated named organization forms, preserve ordinary plural language. state 'consistent' when all actual entities already have their canonical names, or 'ordinary' when this is ordinary word usage without the named entity. state 'uncertain' for incomplete evidence, partial compound, title, or insufficient alignment. Do not invent synonyms or return revised sentences. Give a short specific Chinese reason.",settings,translate,token);
            foreach(var row in inputs){
                if(RetainedOwner(row.source,row.current,bySource[row.source],d,syntax,settings.TargetLanguage,out var localized)&&
                    TranslationWorkspaceStore.Valid(row.source,localized,syntax)){
                    plan.Lines[row.source]=new(row.current,localized,"按复合名称中的人物原名定位");
                    if(pending.Contains(row.source)){plan.Remaining.Remove(row.source);plan.Resolved.Add(row.source);}continue;
                }
                var f=found.FirstOrDefault(v=>v.Id==row.id);string s=row.source,t=row.current;
                var label=row.names.FirstOrDefault(n=>n.key.Equals(s,StringComparison.OrdinalIgnoreCase)&&plan.Names.ContainsKey(n.key));
                if(label!=null && TranslationWorkspaceStore.TermValid(s,t)&&TranslationWorkspaceStore.Valid(s,label.target,syntax)&&
                    TranslationLineLayout.SameSymbols(t,label.target)&&TranslationNameBody.Editable(t,syntax)==t){
                    if(t!=label.target)plan.Lines[s]=new(t,label.target,"按术语类型与正文用法统一译名");
                    if(pending.Contains(s)){plan.Resolved.Add(s);plan.Remaining.Remove(s);}continue;
                }
                if(f==null){plan.Remaining[s]="模型未返回该句的定位结果";continue;}
                if(f.State is "consistent" or "ordinary"){
                    // An exact compound source must still agree with its reviewed whole label.
                    if(row.names.Any(n=>n.key==s&&plan.Names.ContainsKey(n.key)&&t!=n.target))plan.Remaining[s]="完整标签与译文仍有差异";
                    else if(pending.Contains(s)){plan.Remaining.Remove(s);plan.Resolved.Add(s);}continue;
                }
                var specs=new List<CatalogueNameReview.Spellings>();bool exact=false;
                if(f.State=="edit")foreach(var edit in f.Edits??[]){
                    var n=row.names.FirstOrDefault(n=>n.key==edit.Key);string old=edit.Old??"";
                    if(n!=null && old!=n.key && !s.Equals(n.key,StringComparison.OrdinalIgnoreCase)&&
                        !TranslationNameDecisions.IsolatedSpellings(d,auditHistory,n.key).Contains(old,StringComparer.Ordinal)){
                        plan.Remaining[s]="候选片段缺少独立的译名证据，需要整句核对";continue;
                    }
                    if(n!=null&&TranslationNameDecisions.WrapsName(old,n.target,TranslationNameDecisions.IsolatedSpellings(d,auditHistory,n.key))){
                        plan.Remaining[s]="旧译名候选包含其他词，需按整句复核";continue;
                    }
                    if(n!=null&&!approved.ContainsKey(n.key)&&!aliases[n.key].Contains(old,StringComparer.Ordinal)&&old!=n.key)continue;
                    if(n==null||old.Length==0||old==n.target||!TranslationNameBody.Editable(t,syntax).Contains(old,StringComparison.Ordinal))continue;
                    if(s.Equals(n.key,StringComparison.OrdinalIgnoreCase)&&t==old&&TranslationWorkspaceStore.TermValid(s,t)){exact=true;specs.Add(new(n.key,n.type??"其他",n.target,[old,n.target]));break;}
                    // The judge may identify an alias, but cannot replace arbitrary dialogue with one term.
                    if(old.Length>Math.Max(12,3*n.target.Length)||old.Any(c=>char.IsControl(c)||"。，！？；、：[]<>\\{}「」".Contains(c))
                        ||old==t || (old.Any(char.IsWhiteSpace)&&!old.Equals(n.key,StringComparison.OrdinalIgnoreCase)&&!n.prior.Equals(old,StringComparison.Ordinal)))continue;
                    if(new[]{"先生","女士","小姐","老师","博士","大人","兄弟"}.Any(title=>old.EndsWith(title)&&!n.target.Contains(title)))continue;
                    specs.Add(new(n.key,n.type??"其他",n.target,[old,n.target]));
                }
                string next=t;bool unclear=false;
                if(exact)next=specs[0].Chosen;
                else if(specs.Count>0){
                    next=TranslationNameBody.Replace(s,t,syntax,specs,out unclear);
                    if(next==t&&specs.Count==1){
                        var spec=specs[0];var old=spec.Variants[0];
                        bool known=old==d.Terms[spec.Source]||old==spec.Source||approved.TryGetValue(spec.Source,out var term)&&
                            term.Witnesses.Count(e=>e.Original.Contains(old,StringComparison.Ordinal))>=2;
                        if(known&&old.Length>=2&&TranslationNameBody.TryAlignedContext(s,t,syntax,spec.Source,old,spec.Chosen,out var aligned)){
                            next=aligned;unclear=false;
                        }
                    }
                }
                if(next!=t&&!unclear&&TranslationWorkspaceStore.Valid(s,next,syntax)&&t.Count(c=>c=='\n')==next.Count(c=>c=='\n')&&TranslationLineLayout.SameSymbols(t,next)){
                    plan.Lines[s]=new(t,next,"按术语类型与正文用法统一译名");
                    if(pending.Contains(s)){plan.Resolved.Add(s);plan.Remaining.Remove(s);}
                }else plan.Remaining[s]=f.State=="edit"?"已识别术语差异，无法安全定位可替换的完整译名":string.IsNullOrWhiteSpace(f.Reason)?"现有证据无法确定名字对应位置":f.Reason;
            }
        }
        await CheckLines(plan,bySource,approved,d,settings,translate,token);
        return plan;
    }
    // A review belongs to one edition. Only resubmit when the glossary or the
    // bilingual evidence changed, including changes made since the last launch.
    private static string EvidenceStamp(TranslationWorkspaceStore.Document doc,IReadOnlyDictionary<string,string> rows,IEnumerable<string> pending)
    {
        using var h=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        void Add(string s){var bytes=System.Text.Encoding.UTF8.GetBytes(s);h.AppendData(BitConverter.GetBytes(bytes.Length));h.AppendData(bytes);}
        Add("typed-body-review/2");Add(doc.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach(var p in rows.OrderBy(p=>p.Key,StringComparer.Ordinal)){Add(p.Key);Add(p.Value);}
        foreach(var s in pending.Order(StringComparer.Ordinal))Add(s);
        return Convert.ToHexString(h.GetHashAndReset());
    }

    internal static async Task ReviewSaved(string exe,ApiSettings settings,EmbeddedTextSyntax syntax,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        if(FreeTranslationProfiles.IsFree(settings.TranslationProviderKind) || !ApiConnectionPolicy.IsConfigured(settings))return;
        var store=TranslationWorkspaceStore.For(exe,settings);
        var doc=store.Snapshot(true);
        if(doc.Terms.Count==0&&!store.Issues().Any(i=>i.Code=="term-mismatch"))return;
        var prepared=CatalogTranslationPreparation.Read(exe,settings);
        var rows=prepared?.Entries.ToDictionary(p=>p.Key,p=>p.Value.Translation,StringComparer.Ordinal)??new Dictionary<string,string>();
        foreach(var p in RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native).Entries)rows.TryAdd(p.Key,p.Value);
        foreach(var p in RpgTranslationCache.LoadDisplay(exe,settings).Entries)rows.TryAdd(p.Key,p.Value);
        foreach(var issue in store.Issues().Where(i=>i.Code==TargetNameGrammar.PendingIssue))rows.Remove(issue.Source);
        if(rows.Count==0)return;
        string[] Pending()=>store.Issues().Where(i=>i.Code=="term-mismatch").Select(i=>i.Source).ToArray();
        var pending=Pending();
        string receipt=store.FilePath+".context-review",before=EvidenceStamp(doc,rows,pending);
        if(File.Exists(receipt)&&File.ReadAllText(receipt)==JsonSerializer.Serialize(before))return;
        try{
            var plan=await Evaluate(store,rows,syntax,settings,pending,translate,token);
            token.ThrowIfCancellationRequested();
            await GameTermIssueReview.Review(exe,store,rows,syntax,settings,pending,translate,token,plan);
            Apply(exe,settings,store,plan);
            if(plan.Lines.Count>50||plan.Names.Count+plan.Removed.Count>50||plan.Remaining.Count>0)return;
            foreach(var (s,edit) in plan.Lines)rows[s]=edit.New;
            TranslationStorage.WriteJson(receipt,EvidenceStamp(store.Snapshot(true),rows,Pending()));
        }catch(Exception e)when(!token.IsCancellationRequested && e is IOException or InvalidDataException or HttpRequestException or InvalidOperationException or JsonException){
            AppLog.Write("game-terminology","术语语义复核将在下次重试",e);
        }
    }

    internal static void Apply(string exe, ApiSettings settings, TranslationWorkspaceStore store, Plan plan)
    {
        var doc=store.Snapshot(true);
        if(doc.Revision!=plan.Revision)throw new IOException("术语已改变，请重新复核。");
        if(!TranslationReviewHistory.WithinAutomaticLimit(store,"复核术语正文",plan.Lines.Keys) ||
            !TranslationReviewHistory.WithinAutomaticLimit(store,"复核术语",plan.Names.Keys.Concat(plan.Removed.Keys)))return;
        var existing=CatalogTranslationPreparation.Read(exe,settings);
        var native=new Dictionary<string,string>(StringComparer.Ordinal);
        if(plan.Lines.Keys.Any(k=>existing?.Entries.ContainsKey(k)!=true)){
            foreach(var p in RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native).Entries)native.TryAdd(p.Key,p.Value);
            foreach(var p in RpgTranslationCache.LoadDisplay(exe,settings).Entries)native.TryAdd(p.Key,p.Value);
        }
        foreach(var (s,edit) in plan.Lines)
            if(doc.Manual.ContainsKey(s)||(existing?.Entries.GetValueOrDefault(s)?.Translation??native.GetValueOrDefault(s))!=edit.Old)
                throw new IOException("译文已改变，请重新复核。");
        if(plan.Names.Any(p=>!Auto(doc,p.Key)||doc.Terms[p.Key]!=p.Value.Old))throw new IOException("名称已改变，请重新复核。");
        if(plan.Removed.Any(p=>!Auto(doc,p.Key)||doc.Terms[p.Key]!=p.Value.Old))throw new IOException("待移出词条已经变化。");
        if(plan.Names.Count+plan.Removed.Count+plan.Conflicts.Count+plan.Lines.Count+plan.Remaining.Count+plan.Resolved.Count==0)return;
        TranslationReviewBackup.Create(exe);
        var changes=plan.Names.ToDictionary(p=>p.Key,p=>new TranslationReviewHistory.NameValue(p.Value.New,
            doc.NameKinds.GetValueOrDefault(p.Key),p.Value.New,false,doc.TermRules[p.Key].Scope,"automatic"));
        var expected=plan.Names.ToDictionary(p=>p.Key,p=>(string?)p.Value.Old);
        foreach(var (key,removal) in plan.Removed){
            changes[key]=new(null,doc.NameKinds.GetValueOrDefault(key),doc.LocalizedNames.GetValueOrDefault(key),false,null,"automatic",removal.Old);
            expected[key]=removal.Old;
        }
        store.ReviewAutomaticNames(changes,expected,"按正文语境核对名称");
        var after=store.Snapshot(true);
        if(changes.Any(p=>after.Terms.GetValueOrDefault(p.Key)!=p.Value.Text))throw new IOException("名称已有其他结论，保留正文等待核对。");
        var result=CatalogTranslationPreparation.ReconcilePrepared(exe,settings,plan.Lines,doc,after,"按术语类型与正文用法统一译名",native:native.Count==0?null:native,syntax:plan.ReviewSyntax);
        if(result.Updated!=plan.Lines.Count)throw new IOException("正文写入数与复核数不符。");
        if(plan.Resolved.Count+plan.Removed.Count>0){
            var current=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string key in plan.Resolved){
                var value=plan.Lines.GetValueOrDefault(key)?.New??existing?.Entries.GetValueOrDefault(key)?.Translation??native.GetValueOrDefault(key);
                if(value!=null)current[key]=value;
            }
            GameTermIssueReview.SaveResolutions(store,plan,current,after);
        }
        var issues=store.Issues().ToDictionary(i=>i.Source,StringComparer.Ordinal);
        store.RecordIssues(plan.Conflicts.Where(p=>!issues.TryGetValue(p.Key,out var old)||old.Code=="term-mismatch"||
            old.Code==TranslationNameDecisions.ConflictCode&&old.Detail!=p.Value).Select(p=>new TranslationWorkspaceStore.Issue(p.Key,"自动译名冲突，待核对",DateTime.Now){Code=TranslationNameDecisions.ConflictCode,Detail=p.Value}));
        store.RecordIssues(plan.Remaining.Where(p=>!plan.Conflicts.ContainsKey(p.Key)).Where(p=>!issues.TryGetValue(p.Key,out var issue)||issue.Code=="term-mismatch"&&issue.Detail!=p.Value)
            .Select(p=>new TranslationWorkspaceStore.Issue(p.Key,"译名待核对",DateTime.Now){Code="term-mismatch",Detail=p.Value}),
            plan.Resolved.Where(s=>!plan.Conflicts.ContainsKey(s)&&issues.GetValueOrDefault(s)?.Code=="term-mismatch"));
    }

}
