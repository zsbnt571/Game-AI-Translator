using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class AuthoredMessage
{
    private static readonly Regex breaks=new(@"\r\n|[\r\n]",RegexOptions.Compiled);
    private static readonly Regex end=new(@"[.!?。！？؟।॥…][""'”’»」』】）)\]]*$",RegexOptions.Compiled);
    private static readonly Regex label=new(@"^(?:【[^】]+】|[\p{L}\p{M}\p{N} .’'\-]{1,70}[:：]|(?:\\[a-z]+(?:\[[^\]]*\]|<[^>]*>)?|<[^>]+>|\s)+)$",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex list=new(@"^\s*(?:[•●◆]\s*|[-*]\s+|\d+[.)、]\s*)\S",RegexOptions.Compiled);
    // Short UI headings and parallel clauses can be complete without final punctuation.
    // Require evidence on both sides; an initial capital alone is common in wrapped prose.
    private static readonly Regex titleJoin=new(@"^[A-Z][A-Za-z’'-]*(?: [A-Z][A-Za-z’'-]*){0,3} (?:and|or|of|per|for|to|in|at|with) [A-Z][A-Za-z’'-]*(?: [A-Z][A-Za-z’'-]*){0,3}$",RegexOptions.Compiled);
    private static readonly Regex secondTitle=new(@"^[A-Z][A-Za-z’'-]+(?: (?:[A-Z][A-Za-z’'-]+|and|or|of|per|for|to|in|at|with)){1,6}$",RegexOptions.Compiled);
    private static readonly Regex parallelTitle=new(@"^(To|From|For|With|Without) [A-Z][A-Za-z’' -]+$",RegexOptions.Compiled);
    private static readonly Regex clause=new(@"^(?:it|he|she|we|they|you|i)(?:['’](?:s|re|m|ve)| (?:is|are|was|were|have|has|will|can))\b",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex newClause=new(@"^[a-z][a-z'’ -]{0,35} (?:doesn['’]t|don['’]t|didn['’]t|isn['’]t|aren['’]t|cannot|can['’]t) [a-z]",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    internal static bool Independent(string a,string b)
    {
        if(a.Length>80 || b.Length>180)return false;
        if(titleJoin.IsMatch(a) && (secondTitle.IsMatch(b)||Regex.IsMatch(b,@"^[A-Z][a-z]+(?: [a-z]+){0,3} to [a-z]+\b")))return true;
        var parallel=parallelTitle.Match(a);
        if(parallel.Success && b.StartsWith(parallel.Groups[1].Value+" ",StringComparison.Ordinal)&&parallelTitle.IsMatch(b))return true;
        if(Regex.IsMatch(a,@"^[A-Z]{2,}(?: [A-Z]{2,}){1,6}$")&&Regex.IsMatch(b,@"^[A-Z][a-z]")&&end.IsMatch(b))return true;
        return clause.IsMatch(a)&&newClause.IsMatch(b);
    }
    internal static bool Boundary(string before,string after,IReadOnlyDictionary<string,string>? terms=null,bool wolf=false)
    {
        string left=before.Trim(),right=after.Trim();
        return left.Length==0 || right.Length==0 || end.IsMatch(left) || label.IsMatch(left) || label.IsMatch(right)
            || wolf && (WolfTranslationText.IsEventLine(left,true)||WolfTranslationText.IsEventLine(right,true))
            || Independent(left,right) || list.IsMatch(left) || list.IsMatch(right) || terms?.ContainsKey(left)==true;
    }
    // Alternating translatable spans and exact authored separators.
    internal static string[] Parts(string source,IReadOnlyDictionary<string,string>? terms=null,bool wolf=false)
    {
        var physical=Regex.Split(source,@"(\r\n|[\r\n])");
        var parts=new List<string>();int start=0;
        for(int i=1;i<physical.Length;i+=2)
        {
            if(!Boundary(physical[i-1],physical[i+1],terms,wolf))continue;
            parts.Add(string.Concat(physical[start..i]));parts.Add(physical[i]);start=i+1;
        }
        parts.Add(string.Concat(physical[start..]));return parts.ToArray();
    }
    internal static string Fold(string span)=>breaks.Replace(span,m=>{
        int a=m.Index-1,b=m.Index+m.Length;
        if(a<0 || b==span.Length || char.IsWhiteSpace(span[a]) || char.IsWhiteSpace(span[b]))return "";
        static bool Cjk(char c)=>c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff';
        return Cjk(span[a])&&Cjk(span[b])?"":" ";
    });
    internal static string DisplayWithSkippedLines(string source,string target,IReadOnlySet<string> skipped,Func<string,string?> lookup)
    {
        if(skipped.Count==0)return target;
        if(skipped.Contains(source))return source;
        if(!source.Contains('\n')&&!source.Contains('\r'))return target;
        var original=Regex.Split(source,@"(\r\n|[\r\n])");
        if(!original.Where((_,i)=>i%2==0).Any(skipped.Contains))return target;
        var shown=Regex.Split(target,@"(\r\n|[\r\n])");
        if(original.Length==shown.Length)
        {
            for(int i=0;i<original.Length;i+=2)if(skipped.Contains(original[i]))shown[i]=original[i];
            return string.Concat(shown);
        }
        // A merged translation has no reliable per-line alignment. Use only
        // independently known lines; keep the saved whole-page entry intact.
        for(int i=0;i<original.Length;i+=2)
            if(!skipped.Contains(original[i]))original[i]=lookup(original[i])??original[i];
        return string.Concat(original);
    }

    // New provider replies have source context. Existing translations retain
    // their original acceptance contract, including legitimate reflow.
    internal static bool IncompleteReply(string source,string reply,ApiSettings settings,EmbeddedTextSyntax syntax,IReadOnlyDictionary<string,string>? terms)
    {
        if(!source.Contains('\n') || source==reply)return false;
        var groups=Parts(source,terms,syntax==EmbeddedTextSyntax.Wolf).Where((p,i)=>i%2==0 && !string.IsNullOrWhiteSpace(p)).ToArray();
        string[] rows=breaks.Split(reply).Where(r=>!string.IsNullOrWhiteSpace(r)).ToArray();
        if(groups.Length>rows.Length)return true;
        if(groups.Length<=1 || groups.Length!=rows.Length)return false;
        for(int i=0;i<groups.Length;i++)
        {
            string part=groups[i].Trim();
            if(part!=rows[i].Trim())continue;
            var visible=GameTranslationLiterals.Visible(part,syntax).Trim();
            if(visible.Length==0 || syntax==EmbeddedTextSyntax.Wolf && i==0 && WolfTranslationText.Protect(source,true).Codes.Contains(groups[i]))continue;
            if(TranslationLanguagePolicy.NeedsProvider(part,settings,visible,terms) &&
                TranslationLanguageSpans.UnchangedEligibleText(visible,visible,settings,terms:terms??settings.RequestTerms))return true;
        }
        return false;
    }
}