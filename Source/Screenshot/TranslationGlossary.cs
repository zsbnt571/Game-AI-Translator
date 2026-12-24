using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;

namespace ScreenshotTranslationUiTester;

internal static class TranslationGlossary
{
    private static readonly ConditionalWeakTable<object,Matcher> matchers=new();
    private static readonly ConditionalWeakTable<object,Matcher> contextualMatchers=new();
    // Keep exact source spellings, including retired labels as boundaries. A shared
    // target is perfectly usable in the forward direction.
    private sealed class SourceNames
    {
        internal readonly HashSet<string> Active;
        private readonly LiteralTermMatcher? pattern;
        internal SourceNames(IEnumerable<string> active,IEnumerable<string> removed)
        {
            Active=active.ToHashSet(StringComparer.Ordinal);
            var keys=Active.Concat(removed).Where(k=>k.Length>0).Distinct(StringComparer.Ordinal)
                .OrderByDescending(k=>k.Length).ThenBy(k=>k,StringComparer.Ordinal).ToArray();
            if(keys.Length>0)pattern=new LiteralTermMatcher(string.Join("|",keys.Select(PatternFor)),RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        }
        internal IEnumerable<Match> Matches(string text,IReadOnlyDictionary<string,string> terms)
        {
            if(pattern==null)yield break;
            foreach(Match m in pattern.Matches(text))
            {
                if(!Active.Contains(m.Value)||!terms.ContainsKey(m.Value))continue;
                // A joined capitalized surname can make an unknown longer name.
                // A possessive or an in-game title field has an explicit boundary.
                var following=text.AsSpan(m.Index+m.Length);
                bool possessive=following.StartsWith("'s",StringComparison.Ordinal)||following.StartsWith("’s",StringComparison.Ordinal);
                if(!CompatibleMatch(terms,text,m,m.Value) && !(possessive && Regex.IsMatch(text[..m.Index],@"(?:^|\W)(?:Near|Inside|Outside|Beside|Under|From|At|To|Behind|With|Before|After)\s+$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)))continue;
                if(Regex.IsMatch(m.Value,@"^(?:Will|May|Can|Would|Shall|Might)$") &&
                   Regex.IsMatch(text[(m.Index+m.Length)..],@"^\s+(?:i|we|you|they|it|he|she)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))continue;
                yield return m;
            }
        }
    }
    private static readonly ConditionalWeakTable<object,SourceNames> sourceNames=new();
    internal static void RegisterNames(IReadOnlyDictionary<string,string> terms,TranslationWorkspaceStore.Document doc)
        =>sourceNames.GetValue(terms,_=>new(doc.NameKinds.Where(p=>(GameNameConsistency.Proper(p.Value)||p.Value=="作品")&&doc.Terms.ContainsKey(p.Key)&&!doc.RemovedNames.ContainsKey(p.Key)).Select(p=>p.Key),doc.RemovedNames.Keys));
    internal static void CopyNames(IReadOnlyDictionary<string,string> from,IReadOnlyDictionary<string,string> to)
    {
        if(sourceNames.TryGetValue(from,out var names))sourceNames.GetValue(to,_=>names);
    }
    internal static Dictionary<string,int> NameOccurrences(IReadOnlyDictionary<string,string> terms,string visible)
        =>sourceNames.GetValue(terms,_=>new(terms.Keys,[])).Matches(visible,terms)
            .GroupBy(m=>m.Value,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.Ordinal);
    internal sealed record TermRule(string Scope,string Origin)
    {
        // Opt in only for curated UI labels. Old rule receipts must remain byte-for-byte stable.
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool MenuLabel { get; init; }
    }
    private static readonly IReadOnlyDictionary<string,TermRule> noRules=new Dictionary<string,TermRule>();
    private static readonly ConditionalWeakTable<object,IReadOnlyDictionary<string,TermRule>> rules=new();
    internal static void Register(IReadOnlyDictionary<string,string> terms,IReadOnlyDictionary<string,TermRule> metadata)
    {
        var registered=rules.GetValue(terms,_=>metadata);
        if(registered.Values.Any(rule=>rule.MenuLabel))
            menuLabels.GetValue(terms,_=>new MenuIndex(terms,registered));
    }
    private static readonly ConditionalWeakTable<object,MenuIndex> menuLabels=new();
    private sealed class MenuIndex
    {
        internal readonly Dictionary<string,string> Labels;
        private readonly HashSet<string> explicitFields=new(StringComparer.OrdinalIgnoreCase);
        internal MenuIndex(IReadOnlyDictionary<string,string> terms,IReadOnlyDictionary<string,TermRule> metadata)
        {
            Labels=metadata.Where(p=>p.Value is {MenuLabel:true, Scope:"label", Origin:"imported"} && terms.ContainsKey(p.Key))
                .ToDictionary(p=>p.Key,p=>p.Key,StringComparer.OrdinalIgnoreCase);
            foreach(var key in terms.Keys)
            {
                var field=key.Trim();
                if(field.Length>0 && field[^1] is ':' or '：')explicitFields.Add(FoldWidth(field));
            }
        }
        // A single final separator may be supplied by a UI control. Never strip
        // a value, internal whitespace, markup or the punctuation of a sentence.
        internal bool TryMatch(string field,out string key,out bool addColon)
        {
            addColon=false;
            if(Labels.TryGetValue(field,out key!))return true;
            if(field.Length<2 || field[^1] is not (':' or '：') || !char.IsLetterOrDigit(field[^2])
                || explicitFields.Contains(field) || !Labels.TryGetValue(field[..^1],out key!))return false;
            addColon=true;
            return true;
        }
    }
    internal static IReadOnlyDictionary<string,TermRule> Rules(IReadOnlyDictionary<string,string> terms)
        =>rules.TryGetValue(terms,out var value)?value:noRules;
    private static TermRule Rule(IReadOnlyDictionary<string,string> terms,string key)
        =>Rules(terms).GetValueOrDefault(key)??new(terms.TryGetValue(key,out var value)&&value.Equals(key,StringComparison.OrdinalIgnoreCase)?"literal":"label","legacy");
    private static bool Applies(IReadOnlyDictionary<string,string> terms,string source,string key)
    {
        if(Rule(terms,key).Scope is "entity" or "literal")return true;
        // Old dictionaries did not record whether a phrase was a task title or
        // an ordinary clause. Retain its spelling, but do not impose that whole
        // title on a naturally inflected sentence containing the same words.
        string plain=TranslationLanguagePolicy.Plain(source).Trim();
        return plain.Trim(' ','.','。','!','！','?','？',':','：','"','\'','“','”','「','」','『','』')
            .Equals(key,StringComparison.OrdinalIgnoreCase)||
            Regex.IsMatch(plain,"[\\\"“「『]"+Regex.Escape(key)+"[\\\"”」』]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    internal static bool CompleteNameAt(string text,int start,int length)
    {
        // A word boundary doesn't establish an entity boundary in "G Port" or "Kinfolk Key".
        var left=text.AsSpan(0,start).TrimEnd(' ');
        var right=text.AsSpan(start+length).TrimStart(' ');
        if(left.Length<start && left.Length>0)
        {
            int first=left.Length;
            while(first>0 && (char.IsLetterOrDigit(left[first-1]) || left[first-1]=='-'))first--;
            if(first<left.Length && char.IsUpper(left[first]))return false;
        }
        if(right.Length<text.Length-start-length && !right.IsEmpty && (char.IsUpper(right[0]) || char.IsDigit(right[0])))return false;
        return true;
    }
    private static bool CompatibleMatch(IReadOnlyDictionary<string,string> terms,string source,Match match,string key)
    {
        if (Rule(terms,key).Origin != "automatic" || CompleteNameAt(source,match.Index,match.Length)) return true;
        bool possessive = match.Value.EndsWith("'s", StringComparison.OrdinalIgnoreCase) ||
            match.Value.EndsWith("’s", StringComparison.OrdinalIgnoreCase);
        bool leftBoundary = CompleteNameAt(source[..(match.Index+match.Length)], match.Index, match.Length);
        if (possessive && leftBoundary) return true;
        if (!possessive && !CompleteNameAt(source[match.Index..], 0, match.Length)) return false;
        var prefix = Regex.Match(source[..match.Index], @"\b([A-Za-z]+)\.?\s+$");
        if (!prefix.Success) return false;
        string word = prefix.Groups[1].Value;
        if (possessive && Regex.IsMatch(word, @"^(?:Unlike|Like|After|Before|Without|With|From)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
        return GameTerminologyClassification.BareTitle(word) ||
            // Greetings, conjunctions and sentence adverbs do not form part of the following name.
            Regex.IsMatch(word, @"^(?:Hi|Hey|Heya|Hello|Bonjour|Ciao|Hola|Dear|Only|Even|Unlike|Like|After|Before|Without|With|From|But|And|If|So|When|Where|Ask|Tell|Thank)$",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) ||
            Regex.IsMatch(word, @"^(?:Officer|Inspector|Magister|Professor)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            key.Contains(' ') && Regex.IsMatch(word, @"^(?:Hi|Hey|Hello|Dear|The)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
    // Menu entries are whole fields only. Keep them out of name, inflection and phrase matching.
    private static Matcher PhraseMatcher(IReadOnlyDictionary<string,string> terms)
        =>matchers.GetValue(terms,_=>new(menuLabels.TryGetValue(terms,out var menu)
            ?terms.Keys.Where(k=>!menu.Labels.ContainsKey(k)):terms.Keys));
    private sealed class Matcher
    {
        internal readonly Dictionary<string,string> Keys=new(StringComparer.OrdinalIgnoreCase);
        internal readonly LiteralTermMatcher? Pattern;
        internal Matcher(IEnumerable<string> keys)
        {
            foreach(string key in keys.OrderByDescending(k=>k.Length).ThenBy(k=>k,StringComparer.Ordinal))if(key.Length>0)Keys.TryAdd(key,key);
            foreach(string key in Keys.Keys.ToArray())
                foreach(string form in Inflections(key))Keys.TryAdd(form,key);
            if(Keys.Count>0)
            {
                var blocks=Keys.Keys.OrderByDescending(k=>k.Length).GroupBy(k=>(Left:Left(k[0]),Right:Right(k[^1])));
                var pattern=string.Join("|",blocks.Select(group=>group.Key.Left+"(?:"+string.Join("|",group.Select(Regex.Escape))+")"+group.Key.Right));
                // Per-game dictionaries can produce thousands of alternatives. On Windows
                // their first JIT compilation alone can exceed the match timeout on "Buy".
                Pattern=new(pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
            }
        }
    }
    // If an unaccepted title ("Officer John") overlaps an established full name
    // ("John Smith"), allow the matcher to start again at the second word.
    private static IEnumerable<Match> ApplicableMatches(Matcher matcher, IReadOnlyDictionary<string,string> terms, string text)
    {
        if (matcher.Pattern is not { } pattern) yield break;
        for (Match match = pattern.Find(text); match.Success;)
        {
            string key = matcher.Keys[match.Value];
            if (Applies(terms, text, key) && CompatibleMatch(terms, text, match, key))
            {
                yield return match;
                match = pattern.Find(text, match.Index + match.Length);
            }
            else
            {
                int space = match.Value.IndexOf(' ');
                match = space < 0 ? pattern.Find(text, match.Index + match.Length) : pattern.Find(text, match.Index + space + 1);
            }
        }
    }
    internal static bool ExpandsPronounToName(string original, string translation, IReadOnlyDictionary<string,string> terms, string targetLanguage="zh-CN")
    {
        bool chineseTarget=TargetNameGrammar.Language(targetLanguage)=="zh";
        bool pronoun=Regex.IsMatch(original,@"\b(?:who|he|she|him|her|his|they|them|their)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!pronoun && !chineseTarget)
            pronoun=Regex.IsMatch(original,@"彼女|彼ら|彼は|彼が|彼を|她|他|그녀|그는|\b(?:elle|il|ils|elles|él|ella|ellos|ellas|er|sie|ihm|ihr|он|она|они|его|её)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!pronoun)return false;
        var matched = Applicable(terms, [original]);
        foreach (var pair in matched)
        {
            if (Rule(terms, pair.Key).Scope != "entity" || pair.Key.Length == 0 || (chineseTarget ? !char.IsUpper(pair.Key[0]) : char.IsLower(pair.Key[0]))) continue;
            if (pair.Value.Length < 2 || !TargetNameGrammar.IsSpelling(pair.Value,targetLanguage) || TranslationNameSafety.CommonWord(pair.Value)) continue;
            if (matched.Any(p => p.Key != pair.Key && p.Value.Contains(pair.Value, StringComparison.Ordinal))) continue;
            int translatedCount = TargetNameGrammar.Count(translation,pair.Value,targetLanguage);
            if (translatedCount < 2) continue;
            var forms = Inflections(pair.Key).Prepend(pair.Key).OrderByDescending(n => n.Length);
            string pattern = string.Join("|", forms.Select(n => Left(n[0]) + Regex.Escape(n) + Right(n[^1])));
            int originalCount = Regex.Matches(original, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count;
            if (originalCount > 0 && translatedCount > originalCount) return true;
        }
        return false;
    }

    internal static IEnumerable<string> Inflections(string name)
    {
        if(name.Length<2||!char.IsAsciiLetter(name[^1]))yield break;
        string plural=name.EndsWith("y",StringComparison.OrdinalIgnoreCase)&&!"aeiou".Contains(char.ToLowerInvariant(name[^2]))?name[..^1]+"ies":
            Regex.IsMatch(name,"(?:s|x|z|ch|sh)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)?name+"es":name+"s";
        yield return plural;
        foreach(string quote in new[]{"'","’"}){yield return name+quote+"s";yield return plural+quote;if(name.EndsWith("s",StringComparison.OrdinalIgnoreCase))yield return name+quote;}
    }
    private const string SpacedWord=@"[\p{L}\p{N}_-[\u3040-\u30ff\u3400-\u9fff\uff66-\uff9d]]";
    private const string Katakana=@"[\u30a1-\u30fa\u30fc\uff66-\uff9d]";
    private static bool IsKatakana(char c)=>c is >= '\u30a1' and <= '\u30fa' or '\u30fc' or >= '\uff66' and <= '\uff9d';
    private static string Left(char c)=>IsWord(c)?"(?<!"+SpacedWord+")":IsKatakana(c)?"(?<!"+Katakana+")":"";
    private static string Right(char c)=>IsWord(c)?"(?!"+SpacedWord+")":IsKatakana(c)?"(?!"+Katakana+")":"";
    internal static string PatternFor(string term)=>(IsWord(term[0])?"(?<!"+SpacedWord+")":IsKatakana(term[0])?"(?<!"+Katakana+")":"")+Regex.Escape(term)+(IsWord(term[^1])?"(?!"+SpacedWord+")":IsKatakana(term[^1])?"(?!"+Katakana+")":"");
    // Western names must be whole words (Ann is not part of manner). CJK
    // phrases have no word separators. Longest phrases take precedence.
    internal static bool Contains(string source,string term)
    {
        if(term.Length==0)return false;
        return Inflections(term).Prepend(term).Any(form=>source.Contains(form,StringComparison.OrdinalIgnoreCase)&&
            LiteralTermMatcher.Contains(source,form,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)));
    }
    internal static readonly Regex ProgramField=new(@"\\[A-Za-z_]+\[(?:[^\[\]]|\[[^\[\]]*\])*\]|\\[A-Za-z_]+<[^<>\r\n]*>|\[(?:[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)+(?:![a-z]+)?|[A-Za-z_]\w*\([^\]\r\n]*\)(?:![a-z]+)?|[A-Za-z_]\w*(?:![a-z]+|:[A-Za-z0-9_.-]+)|/?(?:r|l|p|br))\]|\{[^{}\r\n]*\}|</?[A-Za-z][^<>\r\n]*>",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    private static readonly Regex DrawnOutName = new(@"(?<![\p{L}\p{N}_])\p{Lu}[a-zA-Z]{2,}(?<v>[aeiouAEIOU])\k<v>+(?![\p{L}\p{N}_])",RegexOptions.CultureInvariant);
    internal static string UnstretchedName(string value)
    {
        var match=DrawnOutName.Match(value);
        if(!match.Success||match.Length!=value.Length)return value;
        int end=value.Length;
        while(end>1 && value[end-1]==value[end-2])end--;
        return value[..end];
    }
    internal static string MatchDrawnOutNames(string source,IReadOnlyDictionary<string,string> terms)
        => DrawnOutName.Replace(source,match=>{
            if(terms.ContainsKey(match.Value))return match.Value;
            var basis=UnstretchedName(match.Value);
            return terms.ContainsKey(basis) && Rule(terms,basis).Scope=="entity" &&
                (!sourceNames.TryGetValue(terms,out var exact)||!exact.Active.Contains(basis))?basis:match.Value;
        });
    private static string MaskProgramFields(string input)=>ProgramField.Replace(input," ");
    private static bool IsWord(char c)=>(char.IsLetterOrDigit(c)||c=='_')&&!(c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uff66' and <= '\uff9d');
    internal static Dictionary<string,string> Applicable(IReadOnlyDictionary<string,string> terms,IEnumerable<string> sources)
    {
        // Published workspace dictionaries are immutable. Build the matcher
        // once per snapshot, not once per term per catalogue entry.
        sourceNames.TryGetValue(terms,out var exact);
        var matcher=PhraseMatcher(terms);var found=new HashSet<string>(StringComparer.Ordinal);
        menuLabels.TryGetValue(terms,out var menu);
        var contextual=contextualMatchers.GetValue(terms,_=>new(terms.Keys.Where(k=>Rule(terms,k).Scope is "entity" or "literal")));
        if(matcher.Pattern is not null || menu is not null)foreach(string input in sources)
        {
            // Use the original string before masking markup or interpreting any dialogue.
            if(menu is not null && menu.TryMatch(FoldWidth(input.Trim()),out var label,out _))found.Add(label);
            if(matcher.Pattern is null)continue;
            // Callers that only have strings (e.g. persisted receipts) still exclude
            // expression paths and markup arguments. Engine-aware callers pass visible text.
            string source=input.IndexOfAny(['[','{','<','\\'])<0?input:MaskProgramFields(input);
            if(exact!=null)foreach(var hit in exact.Matches(source,terms))found.Add(hit.Value);
            source=MatchDrawnOutNames(source,terms);
            var accepted=new List<(int Start,int End)>();
            foreach(Match match in ApplicableMatches(matcher, terms, source))
            {
                string key=matcher.Keys[match.Value];
                if(exact?.Active.Contains(key)!=true)found.Add(key);accepted.Add((match.Index,match.Index+match.Length));
            }
            // An inapplicable long event label must not consume the shorter
            // entity inside it. An applicable complete title still takes priority.
            if(contextual.Pattern is not null)foreach(Match match in ApplicableMatches(contextual, terms, source))
                if(!accepted.Any(span=>match.Index<span.End&&match.Index+match.Length>span.Start))
                    if(exact?.Active.Contains(contextual.Keys[match.Value])!=true)found.Add(contextual.Keys[match.Value]);
        }
        return found.OrderByDescending(k=>k.Length).ThenBy(k=>k,StringComparer.Ordinal).ToDictionary(k=>k,k=>terms[k],StringComparer.Ordinal);
    }
    private static readonly string emptyStamp=Convert.ToHexString(SHA256.HashData("{}"u8));
    private static readonly AsyncLocal<StampScope?> launchStamps=new();
    internal sealed class StampScope : IDisposable
    {
        private readonly StampScope? parent=launchStamps.Value;
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<(IReadOnlyDictionary<string,string>,string),string> Values=new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<IReadOnlyDictionary<string,string>,IReadOnlyDictionary<string,string>> aliases=new(ReferenceEqualityComparer.Instance);
        internal static void Share(IReadOnlyDictionary<string,string> equivalent,IReadOnlyDictionary<string,string> canonical)
        {
            if(launchStamps.Value is {} scope)scope.aliases[equivalent]=canonical;
        }
        internal static void Remember(IReadOnlyDictionary<string,string> terms,string source,string stamp)
        {
            if(launchStamps.Value is {} scope)scope.Values.TryAdd((scope.Canonical(terms),source),stamp);
        }
        internal IReadOnlyDictionary<string,string> Canonical(IReadOnlyDictionary<string,string> terms)=>aliases.TryGetValue(terms,out var canonical)?canonical:terms;
        internal StampScope()=>launchStamps.Value=this;
        public void Dispose()=>launchStamps.Value=parent;
    }
    internal static string Stamp(IReadOnlyDictionary<string,string> terms,string source)
    {
        if(terms.Count==0)return emptyStamp;
        if(launchStamps.Value is {} scope)return scope.Values.GetOrAdd((scope.Canonical(terms),source),p=>ComputeStamp(p.Item1,p.Item2));
        return ComputeStamp(terms,source);
    }
    // Before 1.1.254 punctuation inside visible brackets was masked as a program field.
    // Require both the former receipt and evidence for every newly visible term.
    private static readonly Regex HistoricalBracket = new(@"\[(?=[^\]\r\n]*[.(!:=])[^\]\r\n]*\]",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    internal static bool PreparedStampMatches(IReadOnlyDictionary<string,string> terms,string source,string translation,string locale,string receipt)
    {
        if (Stamp(terms,source)==receipt) return true;
        if (!source.Contains('[')) return false;
        string masked=HistoricalBracket.Replace(source," ");
        if (masked==source || Stamp(terms,masked)!=receipt) return false;
        var before=Applicable(terms,[masked]);
        var added=Applicable(terms,[source]).Where(term=>!before.ContainsKey(term.Key)).ToArray();
        return added.Length>0 && added.All(term=>TargetNameGrammar.CountInNewTranslation(translation,term.Value,locale)>0);
    }
    private static string ComputeStamp(IReadOnlyDictionary<string,string> terms,string source)
    {
        var applicable=Applicable(terms,[source]);
        if(applicable.Count==0)return emptyStamp;
        string value=JsonSerializer.Serialize(applicable);
        var metadata=applicable.Keys.Where(k=>Rules(terms).ContainsKey(k)).ToDictionary(k=>k,k=>Rule(terms,k),StringComparer.Ordinal);
        if(metadata.Count>0)value+="\n"+JsonSerializer.Serialize(metadata);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
    internal static string ProtectEstablishedNames(string source,IReadOnlyDictionary<string,string> terms,Func<string,string> replace,IReadOnlySet<string>? names=null,bool displayTitle=false,string targetLanguage="zh-CN")
    {
        var matcher=PhraseMatcher(terms);
        var result = new StringBuilder();
        int position = 0;
        string evidence=displayTitle?GameNameConsistency.TitleEvidence(source):source;
        sourceNames.TryGetValue(terms,out var exact);
        var legacy=ApplicableMatches(matcher,terms,evidence).Where(m=>exact?.Active.Contains(matcher.Keys[m.Value])!=true);
        var hits=legacy.Select(m=>(Match:m,Key:matcher.Keys[m.Value],Exact:false));
        if(exact!=null)hits=hits.Concat(exact.Matches(evidence,terms).Select(m=>(Match:m,Key:m.Value,Exact:true)));
        foreach (var hit in hits.OrderBy(x=>x.Match.Index).ThenByDescending(x=>x.Match.Length))
        {
            var match=hit.Match; if(match.Index<position)continue;
            string key=hit.Key;
            bool named=hit.Exact || names?.Contains(key)==true && match.Value==key;
            if(named && Regex.IsMatch(key,@"^(?:Will|May|Can|Would|Shall|Might)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                Regex.IsMatch(source[(match.Index+match.Length)..],@"^\s+(?:i|we|you|they|it|he|she)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))continue;
            if (!named && Rule(terms, key) is not {Scope:"entity",Origin:"automatic"}) continue;
            bool exactLabel = source.Trim().Equals(key, StringComparison.Ordinal) && match.Value == key;
            string possessive = match.Value.EndsWith("'s", StringComparison.OrdinalIgnoreCase) ||
                match.Value.EndsWith("’s", StringComparison.OrdinalIgnoreCase) ? match.Value[^2..] : "";
            bool fixedPhrase = key.Any(char.IsWhiteSpace) && TargetNameGrammar.IsSpelling(terms[key],targetLanguage) &&
                key.Equals(match.Value[..(match.Length-possessive.Length)], StringComparison.OrdinalIgnoreCase);
            if (!exactLabel && !fixedPhrase && !named) continue;
            // In prose the provider needs the spelling itself to decline it or select a particle.
            // Explicit keep-as-written terms still go through ProtectIdentity.
            if (!exactLabel && named && terms[key]!=key &&
                TargetNameGrammar.Language(targetLanguage) is "ko" or "ru" or "de" or "es" or "fr") continue;
            result.Append(source, position, match.Index-position).Append(replace(terms[key]));
            if (!exactLabel && !hit.Exact) result.Append(possessive);
            position = match.Index + match.Length;
        }
        return position == 0 ? source : result.Append(source, position, source.Length-position).ToString();
    }
    internal static string ProtectIdentity(string source,IReadOnlyDictionary<string,string> terms,Func<string,string> replace,Func<string,bool>? include=null)
    {
        var matcher=PhraseMatcher(terms);
        return matcher.Pattern is null?source:matcher.Pattern.Replace(source,match=>
            (!sourceNames.TryGetValue(terms,out var exact)||!exact.Active.Contains(matcher.Keys[match.Value]))&&(include?.Invoke(matcher.Keys[match.Value])??true)&&terms[matcher.Keys[match.Value]].Equals(match.Value,StringComparison.OrdinalIgnoreCase)?replace(match.Value):match.Value);
    }
    // A keep-as-written glossary may cover a complete phrase followed by
    // punctuation. Use the same whole-word, longest-match rules as the request;
    // an identity term inside a larger untranslated sentence is not an exemption.
    internal static bool IdentityCovers(string source,IReadOnlyDictionary<string,string> terms)
    {
        string plain=TranslationLanguagePolicy.Plain(source);
        var matcher=PhraseMatcher(terms);
        if(matcher.Pattern is null)return false;
        int end=0;bool any=false;
        foreach(Match match in matcher.Pattern.Matches(plain))
        {
            if(plain[end..match.Index].Any(char.IsLetterOrDigit)||
                !terms[matcher.Keys[match.Value]].Equals(match.Value,StringComparison.OrdinalIgnoreCase))return false;
            end=match.Index+match.Length;any=true;
        }
        return any&&!plain[end..].Any(char.IsLetterOrDigit);
    }
    internal static string[] Changed(IReadOnlyDictionary<string,string> before,IReadOnlyDictionary<string,string> after)
        =>before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal).Where(k=>before.GetValueOrDefault(k)!=after.GetValueOrDefault(k)||Rule(before,k)!=Rule(after,k)).ToArray();
    internal static bool Affected(string source,string[] changed)=>matchers.GetValue(changed,_=>new(changed)).Pattern?.IsMatch(source)==true;

    private static bool TranslationPresent(IReadOnlyDictionary<string,string> terms,string key,string translated)
    {
        string expected=terms[key];
        if(translated.Contains(expected,StringComparison.OrdinalIgnoreCase))return true;
        // Historical automatic name preparation sometimes stored full-width
        // digits. Source-number protection restores the original ASCII digits,
        // making both requirements impossible to satisfy literally. Accept
        // only this width difference for automatic names; manual/imported and
        // keep-original spellings remain exact, and numeric fidelity is still
        // checked independently before glossary quality admission.
        if(Rule(terms,key).Origin!="automatic"||Rule(terms,key).Scope=="literal"||!expected.Any(c=>c is >= '\uff10' and <= '\uff19'))return false;
        string compatible=AsciiDigits(expected);
        return translated.Contains(compatible,StringComparison.OrdinalIgnoreCase);
    }
    private static string AsciiDigits(string text)=>string.Concat(text.Select(c=>c is >= '\uff10' and <= '\uff19'?(char)('0'+c-'\uff10'):c));
    internal static string? ProtectedAutomaticDigitTerm(string source,IReadOnlyDictionary<string,string>? terms,string[] codes,ApiSettings settings,EmbeddedTextSyntax syntax)
    {
        if(terms is null||!terms.TryGetValue(source,out var expected)||codes.Length==0||!settings.PreserveNumbers||
           Rule(terms,source).Origin!="automatic"||Rule(terms,source).Scope=="literal"||!expected.Any(c=>c is >= '\uff10' and <= '\uff19'))return null;
        string projected=AsciiDigits(expected);
        if(projected.Contains("⟦RPG",StringComparison.Ordinal)||!AutomaticTranslationQuality.Valid(source,projected,settings,terms,syntax))return null;
        // This is guidance for one exact automatic label, never a replacement
        // in arbitrary prose. Ambiguous/repeated literals keep the old path.
        var spans=new List<(int Start,int Length,int Index)>();
        for(int i=0;i<codes.Length;i++)
        {
            string literal=codes[i];if(literal.Length==0)return null;
            int at=projected.IndexOf(literal,StringComparison.Ordinal);
            if(at<0||projected.IndexOf(literal,at+literal.Length,StringComparison.Ordinal)>=0)return null;
            if(spans.Any(s=>at<s.Start+s.Length&&at+literal.Length>s.Start))return null;
            spans.Add((at,literal.Length,i));
        }
        var result=new StringBuilder();int position=0;
        foreach(var span in spans.OrderBy(s=>s.Start))
        {result.Append(projected[position..span.Start]).Append("⟦RPG").Append(span.Index).Append('⟧');position=span.Start+span.Length;}
        return result.Append(projected[position..]).ToString();
    }

    internal static string FoldWidth(string value)
    {
        static bool Full(char c)=>c is >= '０' and <= '９' or >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ';
        if(!value.Any(Full))return value;
        return string.Create(value.Length,value,(output,input)=>{
            for(int i=0;i<input.Length;i++)output[i]=Full(input[i])?(char)(input[i]-0xfee0):input[i];
        });
    }
    private static readonly ConditionalWeakTable<object,Dictionary<string,string[]>> exactKeys=new();
    internal static string? Exact(string source,IReadOnlyDictionary<string,string>? terms)
    {
        if(terms is not {Count:>0})return null;
        var folded=FoldWidth(source);
        if(menuLabels.TryGetValue(terms,out var menu) && menu.TryMatch(folded.Trim(),out var label,out var addColon)
            && terms.TryGetValue(label,out var target))
        {
            var field=folded.Trim();
            target=RpgTranslationText.PreserveMenuAbbreviations(label,addColon?field[..^1]:field,target);
            if(addColon && !target.EndsWith('：') && !target.EndsWith(':'))target+="：";
            // Preserve padding used by the game for alignment, including line endings.
            var span=source.AsSpan();
            int start=span.Length-span.TrimStart().Length;
            int end=span.TrimEnd().Length;
            return start==0 && end==span.Length ? target : string.Concat(span[..start],target.AsSpan(),span[end..]);
        }
        var keys=exactKeys.GetValue(terms,_=>terms.Keys.GroupBy(FoldWidth,StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal));
        if(!keys.TryGetValue(folded,out var candidates))return null;
        var key=candidates.Where(terms.ContainsKey).OrderByDescending(k=>Rule(terms,k).Origin=="manual")
            .ThenByDescending(k=>k==source).FirstOrDefault();
        return key==null?null:terms[key];
    }
    internal static bool MissingTranslation(string source,string translated,IReadOnlyDictionary<string,string>? terms,ApiSettings settings,EmbeddedTextSyntax syntax)
        =>Exact(source,terms) is {} exact && FoldWidth(translated)!=FoldWidth(exact);
}
