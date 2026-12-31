using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationLocalRepair
{
    // Never invent a marker, number, or position. A verbatim numeric literal can
    // stand in for exactly one token if it occurs only in that token in the input.
    private static readonly Regex marker=new(@"⟦[ \t]*RPG[ \t]*([0-9０-９]{1,5})[ \t]*⟧",RegexOptions.CultureInvariant);
    private static readonly Regex numeric=new(@"^[0-9]+(?:[.,][0-9]+)*(?:%)?\z",RegexOptions.CultureInvariant);
    private static string NumericWidth(string v)=>TranslationGlossary.FoldWidth(v).Replace('％','%').Replace('．','.').Replace('，',',');
    internal static string Markers(string prompt,string text,string[] codes)
    {
        if(codes.Length==0||text.Length>12000)return text;
        text=marker.Replace(text,m=>{
            string id=TranslationGlossary.FoldWidth(m.Groups[1].Value);
            string token="⟦RPG"+id+"⟧";
            return prompt.Contains(token,StringComparison.Ordinal)?token:m.Value;
        });
        if(!text.Any(char.IsDigit)||codes.Length>128)return text;
        var plain=marker.Replace(prompt," ");
        for(int i=0;i<codes.Length;i++)
        {
            var token="⟦RPG"+i+"⟧";
            if(text.Contains(token,StringComparison.Ordinal)||!prompt.Contains(token,StringComparison.Ordinal))continue;
            var number=NumericWidth(codes[i]);
            if(!numeric.IsMatch(number)||codes.Count(c=>NumericWidth(c)==number)!=1)continue;
            var pattern=@"(?<![0-9A-Za-z_.,+\-])"+Regex.Escape(number)+@"(?![0-9A-Za-z_%]|[.,][0-9])";
            var folded=NumericWidth(text);
            if(folded.Length!=text.Length||Regex.IsMatch(NumericWidth(plain),pattern))continue;
            var hits=Regex.Matches(folded,pattern);
            if(hits.Count!=1)continue;
            var hit=hits[0];
            if(text[..hit.Index].LastIndexOf('⟦')>text[..hit.Index].LastIndexOf('⟧'))continue;
            text=text.Remove(hit.Index,hit.Length).Insert(hit.Index,token);
        }
        return text;
    }

    internal static string? LanguageMenu(string source,ApiSettings settings)
    {
        if(source.Length>100||!source.StartsWith("言語",StringComparison.Ordinal))return null;
        var m=Regex.Match(source,@"^言語([ \t]*[:：][ \t]*)([^\r\n:：]+)\z");
        if(!m.Success||!LanguageOptionNames.IsChoice(m.Groups[2].Value)||
           !TranslationLanguagePolicy.ShouldTranslate(source,settings))return null;
        var label=TranslationLanguagePolicy.ChineseTargetScript(settings.TargetLanguage) switch
        {"Hans"=>"语言","Hant"=>"語言",_=>null};
        return label==null?null:label+source[2..];
    }

    // Already scoped to terms applicable to this row. Do not guess a synonym,
    // alter variables/tags, or run replacements on replacements.
    internal static string Terms(string text,string prompt,IReadOnlyDictionary<string,string>? row,string locale)
    {
        if(row==null||TranslationLanguagePolicy.Canonical(locale)!="zh"||text.Length>12000||!Regex.IsMatch(text,@"[\u3400-\u9fff]")||
           text.IndexOfAny(['\\','{','}','[',']','<','>','%','$','⟦','⟧'])>=0)return text;
        var edits=new List<(int Start,int Length,string Value)>();
        foreach(var (key,value) in row)
        {
            if(!Regex.IsMatch(key,@"^[A-Za-z][A-Za-z ]{2,48}\z")||!Regex.IsMatch(value,@"^[\u3400-\u9fff·]{1,32}\z")||
                TargetNameGrammar.CountInNewTranslation(text,value,locale)>0)continue;
            var rule=@"(?<![A-Za-z0-9_])"+Regex.Escape(key)+@"(?![A-Za-z0-9_])";
            var hits=Regex.Matches(text,rule);
            if(hits.Count==1&&Regex.Matches(prompt,rule).Count==1)edits.Add((hits[0].Index,key.Length,value));
        }
        int end=text.Length;
        foreach(var edit in edits.OrderByDescending(e=>e.Start))
        {
            if(edit.Start+edit.Length>end)continue;
            text=text.Remove(edit.Start,edit.Length).Insert(edit.Start,edit.Value);
            end=edit.Start;
        }
        return text;
    }
}
