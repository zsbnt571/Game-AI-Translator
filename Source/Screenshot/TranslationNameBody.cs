using System.Text.Json;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class TranslationNameBody
{
    internal sealed record Use(string Source,string Text,string[] Spellings,bool Conflict,bool Verified=false)
    {
        public bool Unresolved => !Verified&&Spellings.Length==0;
        public string Display => (Conflict?"【冲突】 ":Unresolved?"【待核对】 ":"")+(Spellings.Length>0?string.Join("、",Spellings):Verified?"此句未直接写出名字":"未识别译名")+"\n"+Source+"\n"+Text;
    }
    internal sealed record Usage(Use[] Lines)
    {
        internal string Summary
        {
            get
            {
                if(Lines.Any(l=>l.Conflict))return "冲突："+string.Join(" · ",Lines.SelectMany(l=>l.Spellings.Distinct()).GroupBy(s=>s).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key).Select(g=>g.Key+" "+g.Count()));
                int unknown=Lines.Count(l=>!l.Verified&&l.Spellings.Length==0);
                return unknown>0?$"待核对 · {unknown} / {Lines.Length} 句":$"一致 · {Lines.Length} 句";
            }
        }
    }
    internal static Dictionary<string,string[]> Known(TranslationWorkspaceStore store,TranslationWorkspaceStore.Document doc)
    {
        string evidence=store.FilePath+".aliases.json";
        var aliases=File.Exists(evidence)?JsonSerializer.Deserialize<Dictionary<string,string[]>>(File.ReadAllBytes(evidence))??new():new();
        foreach(string k in doc.Terms.Keys)
            aliases[k]=(aliases.GetValueOrDefault(k)??[]).Concat(doc.NameAliases.GetValueOrDefault(k)??[]).Concat(doc.RetiredTerms.GetValueOrDefault(k)??[])
                .Append(doc.LocalizedNames.GetValueOrDefault(k)??"").Append(doc.Terms[k]).Append(k).Where(s=>s.Length>0).Distinct().OrderByDescending(s=>s.Length).ToArray();
        return aliases;
    }
    internal static Dictionary<string,Usage> Index(IReadOnlyDictionary<string,string> rows,TranslationWorkspaceStore.Document doc,Dictionary<string,string[]> aliases,EmbeddedTextSyntax syntax,IReadOnlyDictionary<string,string[]>? evidence=null)
    {
        var result=new Dictionary<string,List<Use>>(StringComparer.Ordinal);
        var names=doc.Terms.ToDictionary(k=>k.Key,k=>k.Value);
        TranslationGlossary.Register(names,names.Keys.ToDictionary(k=>k,k=>new TranslationGlossary.TermRule("entity","manual")));
        TranslationGlossary.RegisterNames(names,doc);
        foreach(var key in names.Keys)
        {
            // A standalone original is strong evidence even if its translation
            // predates the name table. Keep complete labels, never fragments of a title.
            if(rows.TryGetValue(key,out var direct)&&TranslationWorkspaceStore.TermValid(key,direct))
                aliases[key]=aliases[key].Append(direct).Distinct().OrderByDescending(v=>v.Length).ToArray();
        }
        if(syntax==EmbeddedTextSyntax.Renpy){
            var exposed=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
            foreach(var (source,target) in rows)
                foreach(var field in RenpyTranslationText.NameFields(source,target))
                    if(names.ContainsKey(field.Key)&&TranslationWorkspaceStore.TermValid(field.Key,field.Value)){
                        if(!exposed.TryGetValue(field.Key,out var values))exposed[field.Key]=values=new(StringComparer.Ordinal);
                        values.Add(field.Value);
                    }
            foreach(var (name,values) in exposed)aliases[name]=aliases[name].Concat(values).Distinct().ToArray();
        }
        var patterns=names.Keys.ToDictionary(k=>k,k=>new Regex(string.Join("|",aliases[k].OrderByDescending(s=>s.Length).Select(Pattern)),RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(150)));
        foreach(var (source,text) in rows)
        {
            string visible=CatalogueNameReview.VisibleNameEvidence(text,syntax);
            foreach(var (name,wanted) in TranslationGlossary.Applicable(names,[CatalogueNameReview.VisibleNameEvidence(source,syntax)]))
            {
                var found=patterns[name].Matches(visible).Select(m=>m.Value).Distinct().ToArray();
                if(!result.TryGetValue(name,out var list))result[name]=list=[];
                bool verified=false;
                if(evidence?.TryGetValue(Key(name,source,text),out var accepted)==true){
                    var displayed=syntax==EmbeddedTextSyntax.Renpy?RenpyTranslationText.NameFields(source,text)
                        .Where(p=>p.Key==name).Select(p=>p.Value).Distinct().ToArray():[];
                    found=displayed.Length>0?accepted.Concat(displayed).Distinct().ToArray():accepted;verified=true;
                }
                list.Add(new(source,text,found,found.Any(v=>v!=wanted),verified));
            }
        }
        return result.ToDictionary(k=>k.Key,k=>new Usage(k.Value.ToArray()));
    }
    internal static string Key(string name,string source,string text)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(name+"\0"+source+"\0"+text)));
    internal static Dictionary<string,string[]> Evidence(TranslationWorkspaceStore store)
    {
        string p=store.FilePath+".usage.json";return File.Exists(p)?JsonSerializer.Deserialize<Dictionary<string,string[]>>(File.ReadAllBytes(p))??new():new();
    }
    internal static void RecordEvidence(TranslationWorkspaceStore store,Dictionary<string,string[]> batch)
    {
        string path=store.FilePath+".usage.json";using var gate=new Mutex(false,@"Local\Fusion.TermUse."+Key("",path.ToUpperInvariant(),""));
        try{gate.WaitOne();}catch(AbandonedMutexException){}
        try{var records=Evidence(store);foreach(var p in batch)records[p.Key]=p.Value;TranslationStorage.WriteJson(path,records);}
        finally{gate.ReleaseMutex();}
    }
    private static string Pattern(string s)=>(char.IsAsciiLetterOrDigit(s[0])?@"(?<![a-zA-Z0-9_])":"")+Regex.Escape(s)+(char.IsAsciiLetterOrDigit(s[^1])?@"(?![a-zA-Z0-9_])":"");
    // Name-window commands are interpreted by the game. Match against the body
    // only; keep the exact authored argument (including nested actor references).
    private static readonly Regex Box=new(@"\\(?:name\s*\[(?:[^\[\]\r\n]|\[(?<b>)|\](?<-b>))*(?(b)(?!))\]|n(?:[td][clr1-5]?|[clr1-5])?\s*\\?<[^<>\r\n]*>)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex WolfHeader=new(@"(?m)^[^\S\r\n]*(?:[/@][^\r\n]*|[^\r\n：:]{1,80}[：:][^\S\r\n]*(?:[\d０-９]+(?:[,，][\d０-９]+)*)?)[^\S\r\n]*(?=\r?$)",RegexOptions.CultureInvariant);
    internal static string Transform(string raw,EmbeddedTextSyntax syntax,Func<string,string> change)
    {
        var held=new List<string>();
        string Hold(Match m){held.Add(m.Value);return "\u0001"+(held.Count-1)+"\u0002";}
        if(raw.Contains('\u0001')||raw.Contains('\u0002'))return raw;
        var input=GameNameConsistency.Resources.Replace(raw,Hold);
        input=syntax==EmbeddedTextSyntax.Rpg?Box.Replace(input,Hold):syntax==EmbeddedTextSyntax.Wolf?WolfHeader.Replace(input,Hold):input;
        var protectedText=GameTranslationLiterals.ProtectForNames(input,syntax);
        var protectedBody=TranslationGlossary.ProgramField.Replace(protectedText.Text,m=>Marker.IsMatch(m.Value)?m.Value:Hold(m));
        var value=change(protectedBody);
        if(syntax==EmbeddedTextSyntax.Rpg && value!=protectedBody)
        {
            // Keep an adjacent Latin name from becoming part of a bare RPG control word.
            value=Regex.Replace(value,@"⟦RPG(\d+)⟧(?=[A-Za-z])",match=>
            {
                if(!int.TryParse(match.Groups[1].Value,out int index) || (uint)index>=(uint)protectedText.Codes.Length)return match.Value;
                if(!Regex.IsMatch(protectedText.Codes[index],@"^(?:\\|\x1b)[A-Za-z]+$"))return match.Value;
                int prior=protectedText.Text.IndexOf(match.Value,StringComparison.Ordinal)+match.Length;
                return prior<protectedText.Text.Length && char.IsAsciiLetter(protectedText.Text[prior])?match.Value:match.Value+" ";
            });
        }
        return Regex.Replace(RpgTranslationText.Restore(value,protectedText.Codes),@"\x01(\d+)\x02",m=>held[int.Parse(m.Groups[1].Value)]);
    }
    internal static string ReviewTemplate(string value,EmbeddedTextSyntax syntax)
    {
        string result="";
        Transform(value,syntax,visible=>{
            int id=0;result=Regex.Replace(visible,Marker.ToString(),m=>"⟪K"+(id++)+"⟫");
            return visible;
        });return result;
    }
    internal static bool RestoreReview(string previous,EmbeddedTextSyntax syntax,string[] translated,out string result)
    {
        result=previous;
        string template=ReviewTemplate(previous,syntax);
        var prior=Regex.Split(template,@"\r\n|\n|\r");
        if(prior.Length!=translated.Length||translated.Any(l=>l==null||l.Contains('\r')||l.Contains('\n')))return false;
        const string tag=@"⟪K\d+⟫";
        for(int i=0;i<prior.Length;i++){
            if(string.IsNullOrWhiteSpace(prior[i])!=string.IsNullOrWhiteSpace(translated[i])||
                !Regex.Matches(prior[i],tag).Select(m=>m.Value).SequenceEqual(Regex.Matches(translated[i],tag).Select(m=>m.Value)))return false;
            if(Regex.Replace(prior[i],tag,"").Trim().Length==0&&prior[i].Trim()!=translated[i].Trim())return false;
        }
        var separators=Regex.Matches(template,@"\r\n|\n|\r").Select(m=>m.Value).ToArray();
        var joined=string.Concat(translated.Select((line,i)=>line+(i<separators.Length?separators[i]:"")));
        result=Transform(previous,syntax,visible=>{
            var markers=Marker.Matches(visible).Select(m=>m.Value).ToArray();
            return Regex.Replace(joined,tag,m=>markers[int.Parse(m.Value[2..^1])]);
        });
        return true;
    }

    internal static string Editable(string source,EmbeddedTextSyntax syntax)
    {
        source=GameNameConsistency.Resources.Replace(source," ");
        if(syntax==EmbeddedTextSyntax.Rpg)source=Box.Replace(source," ");
        if(syntax==EmbeddedTextSyntax.Wolf)source=WolfHeader.Replace(source," ");
        return TranslationGlossary.ProgramField.Replace(Regex.Replace(GameTranslationLiterals.ProtectForNames(source,syntax).Text,@"⟦RPG\d+⟧"," ")," ");
    }
    private static readonly Regex Marker=new(@"⟦RPG\d+⟧|\x01\d+\x02");
    // A spelling used in unrelated lines is poor evidence of a name, even if
    // this game's glossary once recorded it as an alias.
    internal static HashSet<(string Name,string Alias)> AmbiguousAliases(
        IReadOnlyDictionary<string,string> rows,IEnumerable<CatalogueNameReview.Spellings> entries,EmbeddedTextSyntax syntax,string targetLanguage="zh-CN")
    {
        var specs=entries.ToArray();
        var aliases=specs.SelectMany(t=>t.Variants.Where(a=>a.Length>=2 && a!=t.Source && a!=t.Chosen && TargetNameGrammar.IsSpelling(a,targetLanguage))
            .Distinct().Select(a=>(Alias:a,Name:t.Source))).GroupBy(x=>x.Alias,StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.Select(x=>x.Name).Distinct().ToArray(),StringComparer.Ordinal);
        var ambiguous=new HashSet<(string,string)>();
        if(TargetNameGrammar.Language(targetLanguage)!="zh")
        {
            var owners=specs.SelectMany(t=>t.Variants.Append(t.Chosen).Distinct().Select(v=>(Value:v,t.Source)))
                .GroupBy(p=>p.Value,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Select(p=>p.Source).Distinct().Count());
            foreach(var (alias,names) in aliases.Where(p=>owners.GetValueOrDefault(p.Key)>1))
                foreach(var name in names)ambiguous.Add((name,alias));
        }
        if(aliases.Count==0)return ambiguous;
        var seen=new HashSet<(string,string)>();
        var pattern=new Regex(string.Join("|",aliases.Keys.OrderByDescending(x=>x.Length).Select(Regex.Escape)),RegexOptions.CultureInvariant);
        foreach(var (source,target) in rows){
            var visible=Editable(target,syntax);
            var found=pattern.Matches(visible).Select(m=>m.Value).Distinct().ToArray();
            if(found.Length==0)continue;
            string original=Editable(source,syntax);
            // Camel-case labels such as a named route contain the person's name,
            // even though they are not eligible prose spans for replacement.
            // Count them as evidence only; the editable source stays unchanged.
            original=Regex.Replace(original,@"(?<=[\p{Ll}\d])(?=\p{Lu})|(?<=\p{Lu})(?=\p{Lu}\p{Ll})"," ");
            if(syntax==EmbeddedTextSyntax.Rpg)
                foreach(Match box in Box.Matches(source))original+=" "+Regex.Replace(box.Value,@"^\\[a-z]+\s*\\?[\[<]|[\]>]$","",RegexOptions.IgnoreCase);
            if(syntax==EmbeddedTextSyntax.Wolf)
                foreach(Match header in WolfHeader.Matches(source))
                    if(!header.Value.TrimStart().StartsWith('/')&&!header.Value.TrimStart().StartsWith('@'))original+=" "+header.Value;
            foreach(string alias in found)foreach(string name in aliases[alias]){
                var key=(name,alias);
                if(!ambiguous.Contains(key)&&!TranslationGlossary.Contains(original,name)&&!seen.Add(key))ambiguous.Add(key);
            }
        }
        return ambiguous;
    }
    internal static bool TryAlignedContext(string source,string text,EmbeddedTextSyntax syntax,string key,string before,string after,out string output)
    {
        output=text;
        if(before==after||before.Length<2||string.IsNullOrWhiteSpace(key))return false;
        var original=Editable(source,syntax);var current=Editable(text,syntax);
        // Verify a unique aligned occurrence on the same authored line. This also
        // works when a speaker line is protected or punctuation differs by language.
        var forms=TranslationGlossary.Inflections(key).Prepend(key).Distinct().OrderByDescending(s=>s.Length);
        var pattern=string.Join("|",forms.Select(Pattern));
        var a=Regex.Matches(original,pattern,RegexOptions.CultureInvariant);
        var b=Regex.Matches(current,Pattern(before),RegexOptions.CultureInvariant);
        if(a.Count!=1||b.Count!=1||current.Contains(after,StringComparison.Ordinal))return false;
        // Translators can move a trailing control-only line without changing which
        // visible dialogue line contains the person. Ignore purely structural rows.
        static int VisibleLineCount(string value)=>value.Split('\n').Count(line=>!string.IsNullOrWhiteSpace(line));
        static int PriorLines(string value,int position)
        {
            int start=value.LastIndexOf('\n',position);
            return start<0?0:VisibleLineCount(value[..start]);
        }
        if(PriorLines(original,a[0].Index)!=PriorLines(current,b[0].Index) ||
            VisibleLineCount(original)!=VisibleLineCount(current))return false;
        if(TranslationNameSafety.CommonWord(before)&&!key.Equals(a[0].Value,StringComparison.Ordinal))return false;
        if(Regex.IsMatch(key,@"^[A-Za-z]")&&!char.IsUpper(a[0].Value[0]))return false;
        var candidate=Transform(text,syntax,part=>Regex.Replace(part,Pattern(before),_=>after));
        if(TranslationNameSafety.NewRepetitionOutsideNames(source,text,candidate,[after]))return false;
        output=TranslationNameSafety.TidyName(candidate,after,[before,after]);return output!=text;
    }
    private static readonly Regex NumberedFormatTag = new(@"(<[A-Za-z]+\d+>)",RegexOptions.CultureInvariant);
    internal static string ToggleSharedInSegments(string source,string text,EmbeddedTextSyntax syntax,string name,string localized,string[] owners)
    {
        // Numbered pause tags split both versions into the same authored pieces.
        // Match within a piece only when exactly one owner of this spelling occurs there.
        if(localized.Length<2 || TranslationNameSafety.CommonWord(localized))return text;
        var original=NumberedFormatTag.Split(source);
        if(original.Length<3)return text;
        var target=NumberedFormatTag.Split(text);
        if(target.Length!=original.Length)return text;
        for(int i=1;i<original.Length;i+=2)if(original[i]!=target[i])return text;
        for(int i=0;i<target.Length;i+=2)
        {
            var visible=Editable(original[i],syntax);
            var present=owners.Where(o=>Regex.IsMatch(visible,Pattern(o),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).ToArray();
            if(present.Length!=1 || present[0]!=name || Regex.Matches(visible,Pattern(name),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Count!=1)continue;
            target[i]=Transform(target[i],syntax,part=>Regex.Matches(part,Regex.Escape(localized)).Count==1 &&
                !Regex.IsMatch(part,Pattern(name),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
                    ?part.Replace(localized,name,StringComparison.Ordinal):part);
        }
        return string.Concat(target);
    }
    // Some localizations render a given name and a full name on either side
    // of a middle dot. Resolve the entire attested span before its components.
    internal static string ToggleJoinedNames(string source,string text,EmbeddedTextSyntax syntax,
        IReadOnlyDictionary<string,string> people,string targetLanguage="zh-CN")
    {
        string visible=Editable(source,syntax);
        foreach(var (full,localized) in people)
        {
            var words=full.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(words.Length!=2 || !words.All(p=>people.ContainsKey(p)) || !full.Contains(' ') ||
                !visible.Contains(full,StringComparison.Ordinal) || Regex.Matches(visible,Pattern(full)).Count!=1)continue;
            var head=people[words[0]];
            var last=people[words[1]];
            if(!TargetNameGrammar.IsSpelling(head,targetLanguage)||!TargetNameGrammar.IsSpelling(last,targetLanguage)||!TargetNameGrammar.IsSpelling(localized,targetLanguage))continue;
            // Beyond the separator, accept only a registered whole translation.
            // A one-character surname has no safe boundary inside surrounding Han.
            string tail=last.Length>=2 ? "(?:"+Regex.Escape(localized)+"|"+Regex.Escape(last)+")":Regex.Escape(localized);
            string separator=TargetNameGrammar.Language(targetLanguage) is "zh" or "ja"?@"[·・]":@"(?:[·・]|[ \t]+)";
            string pattern=Regex.Escape(head)+separator+tail;
            if(TargetNameGrammar.Language(targetLanguage)!="zh")
                pattern=TranslationGlossary.PatternFor(head)+separator+
                    "(?:"+TranslationGlossary.PatternFor(localized)+"|"+TranslationGlossary.PatternFor(last)+")";
            var joined=new Regex(pattern,RegexOptions.CultureInvariant);
            if(joined.Matches(Editable(text,syntax)).Count!=1)continue;
            text=Transform(text,syntax,part=>joined.Replace(part,_=>full));
        }
        return text;
    }
    internal static string ToggleLocalized(string source,string text,EmbeddedTextSyntax syntax,string name,string localized,IReadOnlyDictionary<string,string>? terms=null)
    {
        if(syntax==EmbeddedTextSyntax.Renpy)
            text=RenpyTranslationText.SetNameFields(source,text,name,localized,name);
        string original=Editable(source,syntax);
        if(terms is not null)original=TranslationGlossary.MatchDrawnOutNames(original,terms);
        var forms=TranslationGlossary.Inflections(name).Prepend(name).Distinct().OrderByDescending(s=>s.Length);
        // A descriptive title can be lower-case in dialogue while the personal
        // name still carries its original capitalization. Keep that distinction.
        static string DisplayPattern(string form)
        {
            string pattern = Pattern(form);
            var title = Regex.Match(form, @"^[A-Z][a-z]+\.? (?=[A-Z])");
            if (!title.Success)
            {
                if(form.Length>=2 && form.All(char.IsAsciiLetter) && char.IsUpper(form[0]) && form.Any(char.IsLower))
                    return "(?:"+pattern+"|"+Pattern(form.ToUpperInvariant())+")";
                return pattern;
            }
            string escaped = Regex.Escape(title.Value);
            int start = pattern.IndexOf(escaped, StringComparison.Ordinal);
            return start < 0 ? pattern : pattern[..start] + "(?i:" + escaped + ")" + pattern[(start + escaped.Length)..];
        }
        var pattern="(?:"+string.Join("|",forms.Select(DisplayPattern))+")";
        var sourceHits=Regex.Matches(original,pattern,RegexOptions.CultureInvariant);
        if(sourceHits.Count==0)return text;
        // A vocative stands alone between the start of the line and its comma. This
        // structural anchor also works for a one-character translation of a name.
        if(sourceHits.Count==1 && Regex.IsMatch(original,@"^\s*(?:"+pattern+@")\s*[,，:：!！]",RegexOptions.CultureInvariant))
        {
            string anchored=Transform(text,syntax,part=>Regex.Replace(part,
                @"^(?<prefix>(?:\s|⟦RPG\d+⟧|\x01\d+\x02)*)"+Regex.Escape(localized)+@"(?=\s*[,，:：!！])",m=>m.Groups["prefix"].Value+name));
            if(anchored!=text)return anchored;
        }
        if(sourceHits.Count==1 && Regex.IsMatch(original,@"\b(?:please|hey|look|listen|sorry)\s+(?:"+pattern+@")\s*,",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        {
            var vocative=new Regex(@"(?<=[，,])\s*"+Regex.Escape(localized)+@"\s*(?=[，,])",RegexOptions.CultureInvariant);
            string addressed=Transform(text,syntax,part=>vocative.Matches(part).Count==1?vocative.Replace(part,_=>name):part);
            if(addressed!=text)return addressed;
        }
        if(localized.Length==1 && !TranslationNameSafety.CommonWord(localized) && sourceHits.Count==1 &&
            Regex.IsMatch(original,@"^\s*(?:"+pattern+@")\s+(?:was|is|has|had|kept|said|told)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        {
            string subject=Transform(text,syntax,part=>
                Regex.Matches(part,Regex.Escape(localized)).Count!=1?part:Regex.Replace(part,
                @"^(?<prefix>(?:\s|⟦RPG\d+⟧|\x01\d+\x02)*)"+Regex.Escape(localized)+@"(?=还是|仍然|已经|正在|曾经|说过|告诉)",m=>m.Groups["prefix"].Value+name));
            if(subject!=text)return subject;
        }
        if(sourceHits.Count==1 && Regex.IsMatch(original,@"\b(?:lady|lord|sir|miss|mister|magister|officer|inspector|mrs?\.?|ms\.?|doctor|dr\.?)\s+(?:"+pattern+@")(?=[\s,.:;!?]|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        {
            // A title may follow the localized name after an authored line break.
            var honorific=new Regex(Regex.Escape(localized)+@"(?=\s*(?:大人|阁下|女士|小姐|夫人|先生|爵士|博士|医生|长官|执法官|督察)(?:[\s,，、。.!！?？：:；;]|$))",RegexOptions.CultureInvariant);
            string addressed=Transform(text,syntax,part=>
                Regex.Matches(part,Regex.Escape(localized)).Count==1 && honorific.IsMatch(part)?honorific.Replace(part,_=>name,1):part);
            if(addressed!=text)return addressed;
        }
        if (localized.Length == 1 && sourceHits.Count == 1 &&
            Regex.IsMatch(original[(sourceHits[0].Index+sourceHits[0].Length)..], @"^[.!?。！？\s]*$"))
        {
            var surname = new Regex("(?<=姓)" + Regex.Escape(localized) + @"(?=的[了啦]?[。！？!?\s]*$)", RegexOptions.CultureInvariant);
            if (surname.IsMatch(Editable(text,syntax)) && Regex.Matches(Editable(text,syntax), Regex.Escape(localized)).Count == 1)
            {
                string named = Transform(text, syntax, part => surname.Replace(part, _ => name, 1));
                if (named != text) return named;
            }
        }
        if (localized.Length == 1 && terms is not null && sourceHits.Count == 1)
        {
            var hit = sourceHits[0];
            if (hit.Value.EndsWith("'s", StringComparison.OrdinalIgnoreCase) || hit.Value.EndsWith("’s", StringComparison.OrdinalIgnoreCase))
            {
                string rest = original[(hit.Index+hit.Length)..].TrimStart();
                var item = terms.Where(p => p.Key.Length > 0 && rest.StartsWith(p.Key,StringComparison.Ordinal) &&
                    (rest.Length == p.Key.Length || !char.IsLetterOrDigit(rest[p.Key.Length])))
                    .OrderByDescending(p => p.Key.Length).FirstOrDefault();
                if (item.Value is {Length: >= 2} && TranslationNameSafety.Chinese(item.Value))
                {
                    string phrase = localized + "的" + item.Value;
                    if (Regex.Matches(Editable(text,syntax),Regex.Escape(phrase)).Count == 1)
                        return Transform(text,syntax,part => part.Replace(phrase, name+"的"+item.Value, StringComparison.Ordinal));
                }
            }
        }
        // Count isolated forms of address in both languages. Delimiters matter
        // for short names: a character inside another Chinese word is ineligible.
        if(sourceHits.Count>0 && localized.Length>0 && localized.All(Han))
        {
            var address=new Regex(@"(?:^|[\s,…，。!?！？:：;；“‘「『*])(?<n>"+Regex.Escape(localized)+@")(?=[\s,…，。!?！？:：;；”’」』*]|$)",RegexOptions.CultureInvariant);
            static bool Boundary(string s,int index)=>index<0||index>=s.Length||char.IsWhiteSpace(s[index])||char.IsPunctuation(s[index]);
            int called=sourceHits.Count(h=>Boundary(original,h.Index-1)&&Boundary(original,h.Index+h.Length)
                && Regex.IsMatch(original[(h.Index+h.Length)..],@"^\s*(?:[,.:;!?…*]|$)"));
            if(called>0 && called==sourceHits.Count && (terms is null || !terms.Any(p=>p.Key!=name && p.Value==localized)))
            {
                string addressed=Transform(text,syntax,part=>{
                    string mask=Marker.Replace(part,m=>new string(' ',m.Length));
                    var hits=address.Matches(mask).Select(m=>m.Groups["n"]).ToArray();
                    if(hits.Length!=called || hits.Length+Regex.Matches(part,Pattern(name)).Count>sourceHits.Count)return part;
                    var result=new System.Text.StringBuilder(part);
                    foreach(var hit in hits.Reverse())result.Remove(hit.Index,hit.Length).Insert(hit.Index,name);
                    return result.ToString();
                });
                if(addressed!=text)return addressed;
            }
        }
        if(localized.Length==1 && sourceHits.Count==1 && (terms is null || !terms.Any(p=>p.Key!=name && p.Value==localized)))
        {
            // Single-character names need an independent grammatical anchor in both languages.
            string n=Regex.Escape(localized);
            string? anchored=null;
            if(Regex.IsMatch(original,@"\b(?:this is|that is|my name is)\s+"+pattern+@"(?=\s|[.,!?…]|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                anchored=@"(?<=这是|那是|我叫)"+n+@"(?=[\s，。！？…,.!?]|$)";
            else if(Regex.IsMatch(original,@"^\s*"+pattern+@"\s+[A-Z][a-z]+\s*$",RegexOptions.CultureInvariant))
                anchored=@"^"+n+@"(?=的[\u3400-\u9fff])";
            else if(Regex.IsMatch(original,pattern+@"['’]s\s+\p{L}",RegexOptions.CultureInvariant))
                anchored=@"(?<![\p{L}\p{N}])"+n+@"(?=的[\u3400-\u9fff])";
            else if(Regex.IsMatch(original,@"\b(?:oh|hey),?\s+"+pattern+@"\s+(?:dear|darling)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                anchored=@"(?<=亲爱的)"+n+@"(?=[\s，。！？…,.!?]|$)";
            if(anchored is not null)
            {
                var keyed=Transform(text,syntax,part=>{
                    if(part.Contains(name,StringComparison.OrdinalIgnoreCase) || Regex.Matches(part,n).Count!=1)return part;
                    var match=Regex.Match(part,anchored,RegexOptions.CultureInvariant);
                    return match.Success?part.Remove(match.Index,match.Length).Insert(match.Index,name):part;
                });
                if(keyed!=text)return keyed;
            }
        }
        if(localized.Length<2||TranslationNameSafety.CommonWord(localized))return text;
        if(TryAlignedContext(source,text,syntax,name,localized,name,out string aligned))return aligned;
        if(sourceHits.Count==1 && terms!=null && localized.Length>=3 && localized.All(Han))
        {
            // A translated sentence may invert its clauses and wrap on different lines.
            // Bind a unique, complete glossary name within the same authored paragraph.
            const string paragraphBreak=@"(?:\r?\n[ \t]*){2,}";
            string[] originalParagraphs=Regex.Split(original,paragraphBreak);
            string matched=Transform(text,syntax,part=>{
                if(Regex.Matches(part,Regex.Escape(localized)).Count!=1 || Regex.IsMatch(part,Pattern(name)))return part;
                if(terms.Any(p=>p.Key!=name && (p.Value==localized && TranslationGlossary.Contains(original,p.Key)
                    || p.Value.Length>localized.Length && p.Value.Contains(localized,StringComparison.Ordinal) && part.Contains(p.Value,StringComparison.Ordinal))))return part;
                var targetParagraphs=Regex.Split(part,paragraphBreak);
                if(originalParagraphs.Length!=targetParagraphs.Length)return part;
                int index=Array.FindIndex(originalParagraphs,line=>Regex.IsMatch(line,pattern,RegexOptions.CultureInvariant));
                if(index<0||!targetParagraphs[index].Contains(localized,StringComparison.Ordinal))return part;
                return part.Replace(localized,name,StringComparison.Ordinal);
            });
            if(matched!=text)return matched;
        }
        return Transform(text,syntax,part=>{
            var hits=Regex.Matches(part,Pattern(localized),RegexOptions.CultureInvariant);
            int converted=Regex.Matches(part,Pattern(name),RegexOptions.CultureInvariant).Count;
            if(hits.Count==0||hits.Count+converted!=sourceHits.Count)return part;
            var sourceLines=original.Replace("\r\n","\n").Split('\n');
            var targetLines=part.Replace("\r\n","\n").Split('\n');
            bool lineMatch=sourceLines.Length==targetLines.Length && sourceLines.Zip(targetLines).All(pair=>
                Regex.Matches(pair.First,pattern).Count==Regex.Matches(pair.Second,Pattern(localized)).Count+Regex.Matches(pair.Second,Pattern(name)).Count);
            if(!lineMatch && !hits.All(m=>TranslationNameSafety.AlignedClause(original,part,name,m.Index)))return part;
            return Regex.Replace(part,Pattern(localized),_=>name);
        });
    }
    private static bool Han(char c)=>c is >= '\u3400' and <= '\u9fff';
    // Budget is per original entity and per bilingual sentence, including hits
    // already correctly translated. Never consume another entity's original span.
    internal static string Replace(string source,string text,EmbeddedTextSyntax syntax,IEnumerable<CatalogueNameReview.Spellings> applicable,out bool uncertain,IReadOnlySet<(string Name,string Alias)>? ambiguous=null,
        IReadOnlySet<(string Name,string Alias)>? attested=null,IReadOnlyDictionary<string,int>? sourceCounts=null,IReadOnlyDictionary<string,int>? targetCounts=null,string targetLanguage="zh-CN")
    {
        var body=Editable(source,syntax);
        var terms=applicable.Where(t=>t.Source.Length>0&&t.Chosen.Length>0).DistinctBy(t=>t.Source).ToDictionary(t=>t.Source);
        bool exactSource=sourceCounts!=null;
        var budget=sourceCounts?.ToDictionary()??new Dictionary<string,int>();
        if(!exactSource)
        {
            var forms=terms.Values.SelectMany(t=>TranslationGlossary.Inflections(t.Source).Prepend(t.Source).Select(f=>(f,t.Source)))
                .GroupBy(p=>p.f,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Source,StringComparer.OrdinalIgnoreCase);
            if(forms.Count>0)foreach(Match m in Regex.Matches(body,string.Join("|",forms.Keys.OrderByDescending(s=>s.Length).Select(Pattern)),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                budget[forms[m.Value]]=budget.GetValueOrDefault(forms[m.Value])+1;
        }
        var relevant=terms.Values.Where(t=>budget.ContainsKey(t.Source)).ToArray();
        if(relevant.Length==0){uncertain=false;return text;}
        var owners=relevant.SelectMany(t=>t.Variants.Append(t.Chosen).Where(s=>s.Length>0).Distinct().Select(s=>(s,t.Source))).GroupBy(p=>p.s).ToDictionary(g=>g.Key,g=>g.Select(p=>p.Source).Distinct().ToArray());
        if(TargetNameGrammar.Language(targetLanguage)!="zh")
        {
            string result=text;
            foreach(var term in relevant)
            {
                string visible=Editable(result,syntax);
                if(TargetNameGrammar.Count(visible,term.Chosen,targetLanguage)==budget[term.Source])continue;
                var matches=term.Variants.Append(term.Source).Where(v=>v!=term.Chosen && v.Length>0 &&
                    TargetNameGrammar.Count(visible,v,targetLanguage)>0).Distinct().ToArray();
                if(matches.Length!=1 || ambiguous?.Contains((term.Source,matches[0]))==true ||
                    owners.TryGetValue(matches[0],out var claimants) && claimants.Length>1)
                { uncertain=true;return text; }
                result=TargetNameGrammar.Change(source,result,syntax,term.Source,matches[0],term.Chosen,targetLanguage,out uncertain);
                if(uncertain)return text;
            }
            uncertain=false;
            return result;
        }
        var globalHits=new Dictionary<string,int>(StringComparer.Ordinal);
        var wrongHits=new Dictionary<string,int>(StringComparer.Ordinal);
        var labelHits=new Dictionary<string,int>(StringComparer.Ordinal);
        var namePattern=Marker+"|"+string.Join("|",owners.Keys.OrderByDescending(k=>k.Length).Select(Pattern));
        Transform(text,syntax,visible=>{
            foreach(Match hit in Regex.Matches(visible,namePattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(350)))
                if(owners.TryGetValue(hit.Value,out var keys)){
                    foreach(string key in keys){
                        globalHits[key]=globalHits.GetValueOrDefault(key)+1;
                        if(hit.Value!=terms[key].Chosen)wrongHits[key]=wrongHits.GetValueOrDefault(key)+1;
                    }
                    foreach(string label in keys.Select(k=>terms[k].Chosen).Distinct(StringComparer.Ordinal))
                        labelHits[label]=labelHits.GetValueOrDefault(label)+1;
                }
            return visible;
        });
        bool pending=false;
        var output=Transform(text,syntax,visible=>{
            var hits=Regex.Matches(visible,namePattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(350)).Cast<Match>().Where(m=>owners.ContainsKey(m.Value)).ToArray();
            var edits=new Dictionary<int,string>();
            foreach(var term in relevant){
                var matches=hits.Where(m=>owners[m.Value].Contains(term.Source)).ToArray();
                var alternatives=matches.Where(m=>m.Value!=term.Chosen).ToArray();
                if(alternatives.Length==0)continue;
                // A correct shared target can belong to either exact source. Charge it
                // once to their combined count; incorrect aliases still have one owner.
                bool tooMany=targetCounts==null?globalHits.GetValueOrDefault(term.Source)>budget[term.Source]:
                    wrongHits.GetValueOrDefault(term.Source)>budget[term.Source] || labelHits.GetValueOrDefault(term.Chosen)>targetCounts.GetValueOrDefault(term.Chosen);
                if(tooMany||alternatives.Any(m=>owners[m.Value].Length!=1)){pending=true;continue;}
                foreach(var hit in alternatives){
                    if(term.Standalone!=null && hit.Value!=term.Source && !term.Standalone.Contains(hit.Value,StringComparer.Ordinal)&&
                        !body.Trim().Equals(term.Source,StringComparison.OrdinalIgnoreCase)){
                        pending=true;continue;
                    }
                    // A longer candidate that envelops another attested spelling may
                    // include an independent word. Defer it rather than consuming either span.
                    if(term.Variants.Any(v=>v!=term.Chosen&&v.Length>=2&&v.Length<hit.Length&&hit.Value.Contains(v,StringComparison.Ordinal))){
                        pending=true;continue;
                    }
                    // A renderer may already supply the same honorific just outside the alias.
                    if(new[]{"先生","女士","小姐","老师","博士","大人"}.Any(title=>term.Chosen.EndsWith(title,StringComparison.Ordinal)
                        &&!hit.Value.EndsWith(title,StringComparison.Ordinal)&&visible.AsSpan(hit.Index+hit.Length).StartsWith(title,StringComparison.Ordinal))){pending=true;continue;}
                    bool alignedName=budget[term.Source]==1 && alternatives.Length==1 && (matches.Length==1 || targetCounts?.GetValueOrDefault(term.Chosen)>1) &&
                        attested?.Contains((term.Source,hit.Value))==true && hit.Length>=2 &&
                        !TranslationNameSafety.CommonWord(hit.Value) &&
                        (!Regex.IsMatch(body,Pattern(term.Source)+@"[ \t]+\p{Lu}\p{Ll}",RegexOptions.CultureInvariant) ||
                         hit.Index+hit.Length<visible.Length && visible[hit.Index+hit.Length] is '·' or '・');
                    if(!alignedName && term.Kind=="人物" && Regex.IsMatch(body,Pattern(term.Source)+@"[ \t]+[A-Z][a-z]{2,}\b",RegexOptions.CultureInvariant)
                        && !body.Trim().Equals(term.Source,StringComparison.OrdinalIgnoreCase)){pending=true;continue;}
                    // An explicit name window corroborates a unique attested spelling in this speaker's own dialogue.
                    // The independently counted body occurrence and the clause alignment below still have to match.
                    bool speakerEvidence=syntax==EmbeddedTextSyntax.Rpg && term.Kind=="人物" && budget[term.Source]==1 &&
                        matches.Length==1 && term.Standalone?.Contains(hit.Value,StringComparer.Ordinal)==true &&
                        Box.Matches(source).Any(box=>box.Value.EndsWith("<"+term.Source+">",StringComparison.Ordinal)||
                            box.Value.EndsWith("["+term.Source+"]",StringComparison.Ordinal));
                    bool addressed=alignedName && relevant.Length==1 &&
                        Regex.IsMatch(body,@"\b(?:Heya?|Hi|Hello|Bonjour|Ciao|Hola|Dear|Even)\s+"+Pattern(term.Source),RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
                    bool shortWord=hit.Length==1 || TranslationNameSafety.CommonWord(hit.Value) ||
                        !speakerEvidence && !addressed && ambiguous?.Contains((term.Source,hit.Value))==true &&
                        !(alignedName && hit.Length>=3 && hit.Length==term.Chosen.Length &&
                          hit.Value.Zip(term.Chosen).Count(chars=>chars.First!=chars.Second)==1);
                    // An isolated ambiguous word still needs a complete aligned
                    // label. Punctuation or matching sentence counts alone do not establish ownership.
                    if(shortWord && !(body.Trim().Equals(term.Source,StringComparison.OrdinalIgnoreCase)&&visible.Trim()==hit.Value)){pending=true;continue;}
                    bool unchangedOriginal=hit.Value.Equals(term.Source,StringComparison.OrdinalIgnoreCase)&&term.Source.Any(char.IsAsciiLetter);
                    bool titled=term.Kind=="人物" && hit.Value.EndsWith("先生",StringComparison.Ordinal)
                        && Regex.IsMatch(body,@"\b(?:Mr\.?|Mister)\s+"+Pattern(term.Source),RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                    if(!alignedName&&!unchangedOriginal&&!titled&&!TranslationNameSafety.AlignedClause(body,visible,term.Source,hit.Index)){pending=true;continue;}
                    edits[hit.Index]=term.Chosen;
                }
            }
            string replaced=visible;
            foreach(var hit in hits.Reverse()){
                if(!edits.TryGetValue(hit.Index,out var replacement))continue;
                int start=hit.Index,end=start+hit.Length;
                if(!exactSource&&Han(replacement[0])){int left=start;while(left>0&&replaced[left-1]==' ')left--;if(left>0&&Han(replaced[left-1]))start=left;}
                if(!exactSource&&Han(replacement[^1])){int right=end;while(right<replaced.Length&&replaced[right]==' ')right++;if(right<replaced.Length&&Han(replaced[right]))end=right;}
                replaced=replaced[..start]+replacement+replaced[end..];
            }
            if(exactSource)return replaced;
            foreach(var t in relevant){
                // Ambiguous single-character names can also occur in ordinary Chinese.
                if(t.Chosen.Length<2 || TranslationNameSafety.CommonWord(t.Chosen))continue;
                if(replaced.Contains(t.Chosen,StringComparison.Ordinal)&&Regex.Matches(replaced,Regex.Escape(t.Chosen)).Count<=budget[t.Source])
                    replaced=TranslationNameSafety.TidyName(replaced,t.Chosen,t.Variants);
            }
            return replaced;
        });
        uncertain=pending;
        if(TranslationNameSafety.NewRepetitionOutsideNames(source,text,output,relevant.Select(t=>t.Chosen))||TranslationNameSafety.ExtendsPartialAlias(text,output,relevant)){uncertain=true;return text;}
        return output;
    }
}
