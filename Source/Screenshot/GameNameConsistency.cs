using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class GameNameConsistency
{
    // A dotted nickname is valid prose. Protect actual resource extensions and URI/path syntax.
    internal static readonly Regex Resources=new(
        @"(?:[A-Za-z][A-Za-z0-9+.-]*://|www\.)[A-Za-z0-9~/.:?#@!$&'()*+,%=_-]+|(?:[\p{L}\p{N}_.-]+[/\\])*[\p{L}\p{N}_.-]+\.(?:png|webp|jpe?g|gif|ogg|mp3|wav|ttf|otf|json|gd|rpyc?|js|dll|exe)\b|(?<![\w.])(?:[A-Za-z0-9_.-]+[/\\])+[A-Za-z0-9_.-]+\.[A-Za-z0-9]+|(?:[A-Za-z_]\w*\.)+[A-Za-z_]\w*(?=\s*\()(?!\(\p{Lu}[\p{L}\p{M} ’.-]{0,40}\)[ \t]+\p{L}{2,}(?:[ \t]+\p{L}{2,}){2}[ \t]+(?:\[(?:url|color|b)[=\]]|⟦RPG\d+⟧))",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
    internal static string OutsideResources(string text,Func<string,string> transform)
    {
        if(!Resources.IsMatch(text))return transform(text);
        var result=new System.Text.StringBuilder();int at=0;
        foreach(Match m in Resources.Matches(text)){result.Append(transform(text[at..m.Index])).Append(m.Value);at=m.Index+m.Length;}
        return result.Append(transform(text[at..])).ToString();
    }
    internal sealed record Change(string Source,string Before,string After,string[] Names);
    internal sealed record Finding(string Source,string Name,string Reason);
    internal sealed record Inspection(List<Change> Changes,List<Finding> Pending);
    private static readonly Regex Clauses=new(@"[,.!?，。！？：:…\r\n]+",RegexOptions.Compiled);
    private static string[] Breadcrumb(string text)=>text.TrimStart().StartsWith('>')?
        text.Split('>',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries):[];
    private sealed record TitleIndex(long Modified,IReadOnlySet<string> Sources);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,TitleIndex> titles=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex TitleField=new(@"(?:^|[;:/ ])(?:field\s*=\s*)?(?:title|タイトル|標題|标题|titre|título)(?:$|[ ;:/])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static IReadOnlySet<string> TitleSources(string exe,ApiSettings profile)
    {
        string path=TranslationOriginIndex.PathFor(exe,profile);
        long modified=File.GetLastWriteTimeUtc(path).Ticks;
        if(titles.TryGetValue(path,out var cached)&&cached.Modified==modified)return cached.Sources;
        var saved=TranslationOriginIndex.ReadSaved(exe,profile);
        var found=(saved?.Entries??[]).Where(r=>r.Source.Contains('_')&&!GameResourcePath.IsFile(r.Source)&&
            (TitleField.IsMatch(r.Context)||TitleField.IsMatch(r.Kind)||TitleField.IsMatch(r.Location)))
            .Select(r=>r.Source).ToHashSet(StringComparer.Ordinal);
        titles[path]=new(modified,found);return found;
    }
    // Preserve offsets for literal substitution. Only a verified display-title field
    // can treat underscores as separators; program identifiers keep their boundaries.
    internal static string TitleEvidence(string text)=>Regex.Replace(text,@"(?<=_[\p{L}\p{M}]{1,40})[ \t](?=\p{Lu})","|").Replace('_','|');
    internal static bool Proper(string? kind)=>kind is "人物" or "地点";

    private static readonly Regex Family=new(@"\b(?<given>\p{Lu}\p{Ll}{1,30})[ \t]+(?<surname>\p{Lu}\p{Ll}{1,30})\b",RegexOptions.Compiled);
    private static readonly Regex TransliterationSeparator=new(@"(?<given>[\p{L}\p{M}]+)[·・](?<surname>[\p{L}\p{M}]{1,16})(?=[，。！？、：:;!?.,\s]|$)",RegexOptions.Compiled);
    internal static Dictionary<string,TranslationReviewHistory.NameValue> MajorityNames(
        TranslationWorkspaceStore.Document doc,IReadOnlyDictionary<string,string> rows)
    {
        var votes=new Dictionary<string,Dictionary<string,int>>(StringComparer.Ordinal);
        var field=new Regex(@"^\s*(?:【(?<n>[^【】\r\n]+)】|(?<n>[\p{L}\p{M}][\p{L}\p{M} .’'-]{0,48})[：:])\s*$");
        foreach(var (source,target) in rows)
        {
            var s=source.Split('\n');var t=target.Split('\n');
            if(s.Length<2||t.Length<2)continue;
            var left=field.Match(s[0]);var right=field.Match(t[0]);
            if(!left.Success||!right.Success)continue;
            string name=left.Groups["n"].Value.Trim(),label=right.Groups["n"].Value.Trim();
            if(!CatalogueNameReview.SpeakerNames(source).Contains(name,StringComparer.Ordinal)||
                !GameTerminologyClassification.SpeakerName(name)||!GameTerminologyClassification.SpeakerName(label)||
                doc.Terms.ContainsKey(name)||doc.Manual.ContainsKey(name)||doc.RemovedNames.ContainsKey(name)||
                name==label||!TranslationWorkspaceStore.TermValid(name,label))continue;
            if(!votes.TryGetValue(name,out var counts))votes[name]=counts=new(StringComparer.Ordinal);
            counts[label]=counts.GetValueOrDefault(label)+1;
        }
        // A repeated complete name with an independently translated given name
        // and an explicit transliteration separator can be recognized on future
        // requests, including ones where the given name was ambiguous in isolation.
        foreach(var (source,target) in rows)
        {
            if(!target.Contains('·')&&!target.Contains('・')||GameResourcePath.IsFile(source))continue;
            var spans=Family.Matches(source).Where(m=>doc.NameKinds.GetValueOrDefault(m.Groups["given"].Value)=="人物").ToArray();
            if(spans.Length!=1)continue;
            var span=spans[0];string name=span.Value;
            if(doc.Terms.ContainsKey(name)||doc.Manual.ContainsKey(name)||doc.RemovedNames.ContainsKey(name))continue;
            string given=doc.Terms[span.Groups["given"].Value];
            var fields=TransliterationSeparator.Matches(target).Where(m=>m.Groups["given"].Value.EndsWith(given,StringComparison.Ordinal)).ToArray();
            if(fields.Length!=1)continue;
            string label=given+target[fields[0].Groups["surname"].Index-1]+fields[0].Groups["surname"].Value;
            if(!TranslationWorkspaceStore.TermValid(name,label))continue;
            if(!votes.TryGetValue(name,out var counts))votes[name]=counts=new(StringComparer.Ordinal);
            counts[label]=counts.GetValueOrDefault(label)+1;
        }
        var result=new Dictionary<string,TranslationReviewHistory.NameValue>(StringComparer.Ordinal);
        foreach(var (name,counts) in votes)
        {
            var sorted=counts.OrderByDescending(p=>p.Value).ToArray();var first=sorted[0];
            if(first.Value<2||first.Value*2<=counts.Values.Sum())continue;
            result[name]=new(doc.OriginalPeople?name:first.Key,"人物",first.Key,doc.OriginalPeople,"entity","automatic");
        }
        return result;
    }

    // Each dictionary belongs to one game, edition and target language. Only attach
    // spellings to a source that is itself a typed person or place in this edition.
    internal static CatalogueNameReview.Spellings[] Spellings(TranslationWorkspaceStore store,
        TranslationWorkspaceStore.Document doc,IEnumerable<KeyValuePair<string,string>> rows,
        IReadOnlyDictionary<string,string[]>? reviewed=null)
    {
        var known=TranslationNameBody.Known(store,doc);
        var candidates=doc.Terms.Where(p=>Proper(doc.NameKinds.GetValueOrDefault(p.Key)) && p.Value.Length>0)
            .ToDictionary(p=>p.Key,p=>new HashSet<string>(StringComparer.Ordinal){p.Key,p.Value},StringComparer.Ordinal);
        void Add(string name,string alias)
        {
            alias=alias.Trim();
            if(!candidates.TryGetValue(name,out var values))return;
            string chosen=doc.Terms[name];
            // A name already complete inside a longer label has no spelling
            // error there. Its neighbors may be titles, verbs or common nouns.
            if(alias!=chosen && (alias.Contains(chosen,StringComparison.Ordinal) ||
                name.Split(' ',StringSplitOptions.RemoveEmptyEntries).Length>=3 && alias.Length>chosen.Length+1))return;
            if(alias.Length>=2 && alias.Length<=64 &&
               !Resources.IsMatch(alias) && !GameResourcePath.IsFile(alias) && CatalogueNameReview.Good(alias))values.Add(alias);
        }
        foreach(var k in candidates.Keys){
            foreach(var a in doc.NameAliases.GetValueOrDefault(k)??[])Add(k,a);
            if(reviewed?.TryGetValue(k,out var confirmed)==true)foreach(string a in confirmed)Add(k,a);
        }
        var aligned=new Dictionary<(string,string),HashSet<string>>();
        foreach(var (source,target) in rows){
            if(candidates.ContainsKey(source.Trim()))Add(source.Trim(),target);
            var left=Breadcrumb(source);var right=Breadcrumb(target);
            if(left.Length>=2 && left.Length==right.Length && candidates.ContainsKey(left[^1]))Add(left[^1],right[^1]);
            // Historic candidate lists also contain fragments and ordinary words. A
            // parallel, stand-alone vocative provides independent local evidence.
            var a=Clauses.Split(source);var b=Clauses.Split(target);
            if(a.Length==b.Length)for(int i=0;i<a.Length;i++){
                string original=a[i].Trim(),localized=b[i].Trim();
                if(!candidates.ContainsKey(original)||!Regex.IsMatch(localized,@"^[\p{L}\p{M}][\p{L}\p{M}’'·・-]{1,24}$")||
                    TranslationNameSafety.CommonWord(localized))continue;
                if(known.TryGetValue(original,out var aliases) && aliases.Contains(localized,StringComparer.Ordinal))Add(original,localized);
                if(!aligned.TryGetValue((original,localized),out var examples))aligned[(original,localized)]=examples=new(StringComparer.Ordinal);
                examples.Add(source);
            }
        }
        foreach(var (key,examples) in aligned)
            if(examples.Count>=2)Add(key.Item1,key.Item2);
        foreach(var n in DisplayNameEvidence.Collect(rows.GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.First().Value),doc))
            foreach(var a in n.Variants)Add(n.Source,a);
        return candidates.Select(p=>new CatalogueNameReview.Spellings(p.Key,doc.NameKinds[p.Key],doc.Terms[p.Key],p.Value.ToArray())).ToArray();
    }

    internal static Inspection Inspect(IReadOnlyDictionary<string,string> rows,TranslationWorkspaceStore.Document doc,
        CatalogueNameReview.Spellings[] names,EmbeddedTextSyntax syntax,IReadOnlyDictionary<string,string[]>? confirmed=null,IReadOnlySet<string>? titleSources=null,bool onlyShared=false,IReadOnlySet<string>? limitNames=null,string targetLanguage="zh-CN")
    {
        var identity=WrongPersonReview.For(doc).Inspect(rows,doc,syntax,limitNames);
        var repaired=identity.Changes.ToDictionary(c=>c.Source,StringComparer.Ordinal);
        var remaining=repaired.Count==0?rows:rows.ToDictionary(p=>p.Key,p=>repaired.TryGetValue(p.Key,out var fix)?fix.After:p.Value,StringComparer.Ordinal);
        var spelling=InspectSpellings(remaining,doc,names,syntax,confirmed,titleSources,onlyShared,limitNames,targetLanguage);
        foreach(var fix in spelling.Changes)
            repaired[fix.Source]=repaired.TryGetValue(fix.Source,out var earlier)?
                new(fix.Source,earlier.Before,fix.After,earlier.Names.Concat(fix.Names).Distinct(StringComparer.Ordinal).ToArray()):fix;
        return new(repaired.Values.ToList(),identity.Pending.Concat(spelling.Pending).Distinct().ToList());
    }

    private static Inspection InspectSpellings(IReadOnlyDictionary<string,string> rows,TranslationWorkspaceStore.Document doc,
        CatalogueNameReview.Spellings[] names,EmbeddedTextSyntax syntax,IReadOnlyDictionary<string,string[]>? confirmed,IReadOnlySet<string>? titleSources,bool onlyShared,IReadOnlySet<string>? limitNames,string targetLanguage)
    {
        var changes=new List<Change>();var pending=new List<Finding>();
        if(names.Length==0)return new(changes,pending);
        var specs=names.ToDictionary(n=>n.Source,StringComparer.Ordinal);
        var mapping=names.ToDictionary(n=>n.Source,n=>n.Chosen,StringComparer.Ordinal);
        TranslationGlossary.Register(mapping,doc.TermRules);
        TranslationGlossary.RegisterNames(mapping,doc);
        var attested=(confirmed??new Dictionary<string,string[]>()).SelectMany(p=>p.Value.Select(alias=>(p.Key,alias))).ToHashSet();
        var collisions=names.GroupBy(n=>n.Chosen,StringComparer.Ordinal).Where(g=>g.Skip(1).Any()).Select(g=>g.Key).ToHashSet();
        var shared=names.SelectMany(n=>n.Variants.Distinct().Select(a=>(a,n.Source))).GroupBy(x=>x.a)
            .Where(g=>g.Select(p=>p.Source).Distinct().Skip(1).Any()).Select(g=>g.Key).ToHashSet();
        var canonical=names.ToLookup(n=>n.Chosen,n=>n.Source,StringComparer.Ordinal);
        var ambiguous=TranslationNameBody.AmbiguousAliases(rows,names,syntax,targetLanguage);
        bool hasSpelling(string text,string spelling)=>TargetNameGrammar.Language(targetLanguage)=="zh"?
            text.Contains(spelling,StringComparison.Ordinal):TargetNameGrammar.Count(text,spelling,targetLanguage)>0;
        foreach(var (source,text) in rows){
            if(doc.Manual.ContainsKey(source)||GameResourcePath.IsFile(source))continue;
            string original=TranslationNameBody.Editable(source,syntax);
            bool title=titleSources?.Contains(source)==true;
            if(title)original=TitleEvidence(original);
            var occurrences=TranslationGlossary.NameOccurrences(mapping,original);
            var applied=occurrences.Keys.ToDictionary(k=>k,k=>mapping[k],StringComparer.Ordinal);
            var visible=TranslationNameBody.Editable(text,syntax);
            if(applied.Count==0)continue;
            var relevant=new List<CatalogueNameReview.Spellings>();
            foreach(var (name,chosen) in applied){
                if((onlyShared&&!collisions.Contains(chosen)) || (limitNames!=null&&!limitNames.Contains(name)))continue;
                var spec=specs[name];
                // Do not mistake part of a correct, longer target name for an alias.
                var rest=visible.Replace(chosen,"\u0000",StringComparison.Ordinal);
                var alternatives=spec.Variants.Where(a=>a.Length>0&&a!=chosen&&hasSpelling(rest,a)).ToArray();
                // A translated full name is an indivisible span, even when it
                // contains a shorter spelling we would otherwise replace.
                if(alternatives.Any(a=>names.Any(n=>n.Source!=name && n.Chosen.Length>a.Length &&
                    n.Chosen.Contains(a,StringComparison.Ordinal) && rest.Contains(n.Chosen,StringComparison.Ordinal)))){
                    pending.Add(new(source,name,"候选译法与另一个名字的完整译文重叠"));continue;
                }
                if(alternatives.Any(a=>a!=name && (canonical.Contains(a)||specs.ContainsKey(a)||doc.RemovedNames.ContainsKey(a)))){
                    pending.Add(new(source,name,"译文可能指向另一个名字"));continue;
                }
                if(alternatives.Length==0){
                    if(!hasSpelling(visible,chosen)){
                        bool other=names.Any(n=>n.Chosen!=chosen && n.Chosen.Length>=2 && rest.Contains(n.Chosen,StringComparison.Ordinal)
                            && !canonical[n.Chosen].Any(applied.ContainsKey));
                        pending.Add(new(source,name,other?"译文可能指向另一个名字":"未能定位译名"));
                    }
                    continue;
                }
                if(alternatives.Any(a=>shared.Contains(a) && a!=name && names.Count(n=>applied.ContainsKey(n.Source)&&n.Variants.Contains(a,StringComparer.Ordinal))>1)){pending.Add(new(source,name,"其他人物或地点也使用这个译法"));continue;}
                relevant.Add(spec);
            }
            if(relevant.Count==0)continue;
            IReadOnlySet<(string Name,string Alias)> blocked=ambiguous;
            if(title && source.Count(c=>c=='_')==1 && text.Count(c=>c=='_')==1)
            {
                string Slot(string s)=>s[(s.IndexOf('_')+1)..].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"";
                string originalSlot=Slot(source),translatedSlot=Slot(text);
                if(attested.Contains((originalSlot,translatedSlot))&&translatedSlot.Length>=2&&!TranslationNameSafety.CommonWord(translatedSlot))
                    blocked=ambiguous.Where(pair=>pair!=(originalSlot,translatedSlot)).ToHashSet();
            }
            var expectedByLabel=occurrences.GroupBy(p=>mapping[p.Key],StringComparer.Ordinal)
                .ToDictionary(g=>g.Key,g=>g.Sum(p=>p.Value),StringComparer.Ordinal);
            string proposal=TranslationNameBody.Replace(title?TitleEvidence(source):source,text,syntax,relevant,out bool uncertain,blocked,attested,
                sourceCounts:occurrences,targetCounts:expectedByLabel,targetLanguage:targetLanguage);
            if(!uncertain && proposal!=text && TranslationWorkspaceStore.Valid(source,proposal,syntax))
                changes.Add(new(source,text,proposal,relevant.Select(n=>n.Source).ToArray()));
            else if(uncertain || relevant.Any(n=>!hasSpelling(visible,n.Chosen)))
                foreach(var n in relevant)pending.Add(new(source,n.Source,"同句位置、相邻词或译名有歧义"));
        }
        return new(changes,pending);
    }
}
