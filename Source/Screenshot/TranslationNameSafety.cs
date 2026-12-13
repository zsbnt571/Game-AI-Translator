using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationNameSafety
{
    private static readonly Regex Repetition = new(@"([\u3400-\u9fff]{1,4})\1", RegexOptions.Compiled);

    private static readonly Regex RepeatedName = new(
        @"(?<![\p{L}\p{M}])(?<name>\p{Lu}[\p{Ll}\p{M}]{1,60})[ \t]*\k<name>(?![\p{L}\p{M}])|(?<kana>[\u30A1-\u30FF\u3041-\u3096\uAC00-\uD7A3]{2,24})[ \t]*\k<kana>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string TidyName(string text,string chosen,IEnumerable<string> spellings)
    {
        if(chosen.Length==0)return text;
        const string han=@"[\u3400-\u9fff]";
        if(Regex.IsMatch(chosen, "^"+han) && Regex.IsMatch(chosen,han+"$"))
        {
            string name=Regex.Escape(chosen);
            text=Regex.Replace(text,@"(?<="+han+@") +(?="+name+")|(?<="+name+@") +(?="+han+")","");
        }
        foreach(string old in spellings.Where(v=>v.Length>0&&v!=chosen).Distinct().OrderByDescending(s=>s.Length))
        {
            for(int n=Math.Min(old.Length,3);n>0;n--)
            {
                var prefix=old[..n];
                if(prefix==chosen[..Math.Min(n,chosen.Length)])continue;
                const string pause=@"(?:、|…+|\.{2,}|[-－—]+)";
                string unit=Regex.Escape(prefix)+pause;
                text=Regex.Replace(text,@"(?<![\p{L}\p{N}_])(?:"+unit+")+(?="+Regex.Escape(chosen)+")",
                    m=>Regex.Replace(m.Value,Regex.Escape(prefix)+"(?="+pause+")",_=>chosen[..Math.Min(n,chosen.Length)]));
            }
        }
        return text;
    }

    internal static bool NewRepetition(string source, string old, string candidate)
    {
        foreach (Match repeat in Repetition.Matches(candidate).Concat(RepeatedName.Matches(candidate)))
        {
            string unit = repeat.Value;
            int Count(string value) => (value.Length - value.Replace(unit, "", StringComparison.Ordinal).Length) / unit.Length;
            if (Count(candidate) > Math.Max(Count(old), Count(source))) return true;
        }
        return false;
    }

    internal static bool NewRepetitionOutsideNames(string source,string old,string candidate,IEnumerable<string> chosen)
    {
        var literalNames=chosen.Where(n=>n.Length>0).Distinct(StringComparer.Ordinal).OrderByDescending(n=>n.Length).ToArray();
        string Mask(string value)
        {
            foreach(string name in literalNames)value=value.Replace(name,"|",StringComparison.Ordinal);
            return value;
        }
        // A name such as 星星 may itself repeat. Only the whole-sentence retry
        // arrives here. Adjacent duplicate full names remain independently invalid.
        foreach (string name in literalNames)
        {
            string literal = Regex.Escape(name);
            string pattern = literal + @"[ \t]*" + literal;
            int occurrences = Regex.Matches(candidate, pattern).Count;
            if (occurrences > Math.Max(Regex.Matches(old, pattern).Count, Regex.Matches(source, pattern).Count))
                return true;
        }
        if(!NewRepetition(source,old,candidate))return false;
        foreach(string name in literalNames.Where(n=>n.Length>1))
        {
            foreach(string seam in new[]{name[0]+name,name+name[^1]})
                if(candidate.Contains(seam,StringComparison.Ordinal) && !source.Contains(seam,StringComparison.Ordinal) && !old.Contains(seam,StringComparison.Ordinal))return true;
        }
        return NewRepetition(Mask(source),Mask(old),Mask(candidate));
    }

    // Adjacent Han characters carry no explicit word boundary. Defer that span
    // to whole-sentence translation instead of guessing where the name ends.
    internal static bool Isolated(string text, int start, int length)
    {
        static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
        return (start == 0 || !Word(text[start - 1])) &&
               (start + length == text.Length || !Word(text[start + length]));
    }

    internal static bool ExtendsPartialAlias(string old,string candidate,IEnumerable<CatalogueNameReview.Spellings> terms)
    {
        foreach(var term in terms)
        {
            foreach(string longer in term.Variants.Where(v=>v!=term.Chosen && old.Contains(v,StringComparison.Ordinal)))
            {
                foreach(string shorter in term.Variants.Where(s=>s.Length>0 && s!=term.Chosen && s.Length<longer.Length))
                {
                    if(longer.StartsWith(shorter,StringComparison.Ordinal) && candidate.Contains(term.Chosen+longer[shorter.Length..],StringComparison.Ordinal))return true;
                    if(longer.EndsWith(shorter,StringComparison.Ordinal) && candidate.Contains(longer[..^shorter.Length]+term.Chosen,StringComparison.Ordinal))return true;
                }
            }
        }
        return false;
    }

    private static readonly HashSet<string> CommonAliases=new(StringComparer.Ordinal){"先生","小姐","女士","老师","夫人","老大","主人","老爷","少爷","少女","女人","女孩","男人","爸爸","妈妈","孩子","宝贝","姐姐","哥哥","玫瑰","黎明","深红","星星","骨头","等待","等级","我也是","恶魔","睡眠","沉默","混乱","挑战","金钱","心脏"};
    internal static bool CommonWord(string value)=>CommonAliases.Contains(value);
    private static readonly Regex ClauseBreak=new(@"(?:[。！？!?;；]+|(?<!\bMr)(?<!\bMrs)(?<!\bMs)(?<!\bDr)(?<!\bSt)\.(?=\s+[A-Z]|\s*$)|\r?\n)+",RegexOptions.CultureInvariant);
    internal static bool AlignedClause(string source,string target,string name,int position)
    {
        var s=ClauseBreak.Split(source);var cuts=ClauseBreak.Matches(target);
        if(s.Length!=cuts.Count+1)return s.Count(v=>!string.IsNullOrWhiteSpace(v))==1 && ClauseBreak.Split(target).Count(v=>!string.IsNullOrWhiteSpace(v))==1;
        int part=0;while(part<cuts.Count&&cuts[part].Index<position)part++;
        return TranslationGlossary.Contains(s[part],name);
    }

    internal static bool Chinese(string value) => value.Any(c => c is >= '\u3400' and <= '\u9fff');

    internal static string? Choose(string source, string? existing, IReadOnlyDictionary<string,int> votes, bool chinese)
    {
        var ranked = votes.Where(p => p.Value > 0 && CatalogueNameReview.Good(p.Key))
            .OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            if (chinese && source.Equals(existing,StringComparison.OrdinalIgnoreCase) && !Chinese(existing))
                return ranked.FirstOrDefault(p => Chinese(p.Key)).Key ?? existing;
            return existing;
        }
        return chinese ? ranked.FirstOrDefault(p => Chinese(p.Key)).Key : ranked.FirstOrDefault().Key;
    }
}
