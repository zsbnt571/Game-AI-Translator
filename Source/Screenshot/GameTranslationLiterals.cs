using System.Text;
using System.Text.RegularExpressions;
using ScreenshotTranslationUiTester.CorePipelineV2;

namespace ScreenshotTranslationUiTester;

// Request-time literal protection and cache admission share the same engine
// syntax. Only visible numeric literals and explicit keep-as-written glossary
// terms qualify; this never infers character names or evaluates game variables.
internal static class GameTranslationLiterals
{
    private sealed record Dialect(string Exe,bool Godot);
    private static readonly AsyncLocal<Dialect?> current=new();
    internal static bool GodotText=>current.Value?.Godot==true;
    private sealed class Scope(IDisposable wolf,IDisposable rgss,Dialect? previous):IDisposable
    {public void Dispose(){current.Value=previous;rgss.Dispose();wolf.Dispose();}}
    internal static IDisposable ForGame(string exe)
    {
        var previous=current.Value;
        var scope=new Scope(WolfInterpreterRules.ForGame(exe),RgssMessageEscapes.ForGame(exe),previous);
        if(previous is null||!string.Equals(previous.Exe,exe,StringComparison.OrdinalIgnoreCase))
            current.Value=new(exe,GodotGameAdapter.Detect(exe) is not null);
        return scope;
    }
    private static readonly Regex Token=new(@"⟦RPG\d+⟧",RegexOptions.Compiled);
    // Normalize only explicit numeric range connectors. This preserves the
    // existing compact date/time/fraction checks and lets target grammar use
    // common connectors instead of copying an English "to" literally.
    private static readonly Regex RangeWords=new(@"(?<=[0-9%％])(?:\s+(?:to|through|bis|à|au|a|até)\s+|\s*(?:至|到|до|по|から|まで|부터|에서)\s*)(?=[+\-−±]?[0-9])",RegexOptions.Compiled|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
    internal static (string Text,string[] Codes) Syntax(string source,EmbeddedTextSyntax syntax,bool lineBreaks=false)=>syntax switch
    {
        EmbeddedTextSyntax.Renpy=>RenpyTranslationText.Protect(source),
        EmbeddedTextSyntax.Wolf=>WolfTranslationText.Protect(source,lineBreaks),
        EmbeddedTextSyntax.Generic=>EmbeddedTranslationText.Protect(source,lineBreaks:lineBreaks),
        EmbeddedTextSyntax.Resource=>EmbeddedTranslationText.Protect(source,lineBreaks:lineBreaks,resource:true),
        EmbeddedTextSyntax.Yukar=>EmbeddedTranslationText.Protect(source,lineBreaks:lineBreaks,yukar:true),
        _=>RpgTranslationText.Protect(source)
    };
    private static string OutsideTokens(string text,Func<string,string> transform)
    {
        var result=new StringBuilder();int position=0;
        foreach(Match token in Token.Matches(text)){result.Append(transform(text[position..token.Index]));result.Append(token.Value);position=token.Index+token.Length;}
        return result.Append(transform(text[position..])).ToString();
    }
    internal static (string Text,string[] Codes) Protect(string text,string[] codes,ApiSettings settings,IReadOnlyDictionary<string,string>? terms,bool displayTitle=false)
        =>Protect(text,codes,settings,terms,displayTitle,null);
    // Ren'Py's interpolation and brace tags have already been tokenized. A bare
    // multiword stage direction is visible prose, unlike attributes or paired tags.
    private static readonly Regex Direction=new(@"^<(?!/?(?:a|abbr|b|br|center|class|color|div|em|font|i|img|input|label|link|meta|p|ruby|script|size|span|sprite|style|table|text|u)\b)\p{L}[\p{L}\p{M}'’\-]*(?:[ \t]+[\p{L}\p{M}'’\-]+)+[.!?…]*>$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    internal static (string Text,string[] Codes) Protect(string text,string[] codes,ApiSettings settings,IReadOnlyDictionary<string,string>? terms,bool displayTitle,RequestNameLocks? names,EmbeddedTextSyntax syntax=EmbeddedTextSyntax.Generic)
    {
        var all=new List<string>(codes);
        string Add(string literal){string marker="⟦RPG"+all.Count+"⟧";all.Add(literal);return marker;}
        string Number(string literal)
        {
            // Natural-language range connectors still need localization. Keep
            // endpoint spellings, while leaving "to/through/至/到" as prose.
            Match[] connectors;
            try { connectors=Regex.Matches(literal,@"(?<=[0-9%％])\s*(?:to|through|至|到)\s*(?=[+\-−±]?[0-9])",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)).ToArray(); }
            catch(RegexMatchTimeoutException) { return Add(literal); }
            if(connectors.Length==0)return Add(literal);
            var result=new StringBuilder();int position=0;
            foreach(Match connector in connectors){result.Append(Add(literal[position..connector.Index])).Append(connector.Value);position=connector.Index+connector.Length;}
            return result.Append(Add(literal[position..])).ToString();
        }
        text=OutsideTokens(text,part=>TranslationGlossary.ProgramField.Replace(part,m=>
            syntax==EmbeddedTextSyntax.Renpy&&IsDirection(m.Value)&&!text.Contains("</"+m.Value[1..].Split(' ','\t')[0]+">",StringComparison.OrdinalIgnoreCase)
                ?m.Value:Add(m.Value)));
        text=OutsideTokens(text,part=>GameNameConsistency.Resources.Replace(part,m=>Add(m.Value)));
        if(!GameBrandNames.Whole(text)||GameBrandNames.Keep(text,settings))text=GameBrandNames.Protect(text,Add);
        if(terms is {Count:>0})text=OutsideTokens(text,part=>GameNameConsistency.OutsideResources(part,chunk=>TranslationGlossary.ProtectIdentity(chunk,terms,Add,key=>names==null || !(settings.RequestNames?.Contains(key)==true || TranslationGlossary.Rules(terms).GetValueOrDefault(key)?.Scope=="entity"))));
        if(settings.PreserveNumbers)text=OutsideTokens(text,part=>
        {
            var result=new StringBuilder();int position=0;
            // Match the same width forms as request validation. Width folding
            // preserves UTF-16 offsets; put the exact original spelling back.
            foreach(var token in NumericFidelityV2.Tokens(TranslationGlossary.FoldWidth(part),"",true))
            {
                // Surrounding spaces follow sentence grammar; protect only the
                // numeric spelling, including its internal separators/signs.
                int leading=token.Token.Length-token.Token.TrimStart().Length;
                int start=token.Start+leading;
                string literal=part.Substring(start,token.Token.Trim().Length);
                result.Append(part[position..start]).Append(Number(literal));position=start+literal.Length;
            }
            return result.Append(part[position..]).ToString();
        });
        if(names!=null && terms!=null)text=OutsideTokens(text,part=>names.Protect(part,terms,settings.RequestNames));
        return(text,all.ToArray());
    }
    internal static (string Text,string[] Codes) ProtectForNames(string value,EmbeddedTextSyntax syntax)=>
        Syntax(value,syntax);

    internal static string Visible(string text,EmbeddedTextSyntax syntax)=>Token.Replace(Syntax(text,syntax).Text," ");
    private static readonly Regex RatioWords=new(
        @"(?<![\d./:])(?<left>0|[1-9]\d*)\s*(?:out\s+of|of|sur|von(?:\s+insgesamt)?|aus|de(?:\s+un\s+total\s+de)?|из|изо|のうち|中(?:的)?|개\s*중|중|van|av|di|din|dari|من)\s*(?<right>0|[1-9]\d*)(?!\d|[./:]\d)",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(200));
    private static readonly Regex SlashRatio=new(@"(?<![\d./:])(?:0|[1-9]\d*)\s*/\s*(?:0|[1-9]\d*)(?!\d|[./:]\d)",RegexOptions.CultureInvariant);
    private static readonly Regex DateLabel=new(@"(?:\b(?:date|datum|fecha|data|дата)\b|日期|日付|날짜)\s*[:：]?\s*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool EquivalentRatio(string source,string translated)
    {
        // A ratio connector must be explicit on one side. Keep a slash date,
        // clock, leading zero or range intact and compare every number in order.
        bool changed=false;
        string Canonical(string input)=>RatioWords.Replace(input,m=>{
            changed=true;return m.Groups["left"].Value+"/"+m.Groups["right"].Value;
        });
        bool EligibleSlash(string input)=>SlashRatio.Matches(input).Any(m=>!DateLabel.IsMatch(input[..m.Index]));
        if(!(source.Contains('/')&&EligibleSlash(source)||translated.Contains('/')&&EligibleSlash(translated)))return false;
        if(SlashRatio.Matches(source).Any(m=>DateLabel.IsMatch(source[..m.Index]))||
            SlashRatio.Matches(translated).Any(m=>DateLabel.IsMatch(translated[..m.Index])))return false;
        string left,right;
        try { left=Canonical(source);right=Canonical(translated); }
        catch(RegexMatchTimeoutException) { return false; }
        if(!changed)return false;
        var a=NumericFidelityV2.Tokens(left,right,true).Select(t=>t.Value);
        var b=NumericFidelityV2.Tokens(right,left,false).Select(t=>t.Value);
        return a.SequenceEqual(b,StringComparer.Ordinal);
    }

    private static string NormalizeRange(string input,string replacement)
    {
        try { return RangeWords.Replace(input,replacement); }
        catch(RegexMatchTimeoutException) { return input; }
    }
    private static bool IsDirection(string value)
    {
        try { return Direction.IsMatch(value); }
        catch(RegexMatchTimeoutException) { return false; }
    }
    private static bool MatchesNumbers(string source,string target)=>NumericFidelityV2.Matches(source,target)||EquivalentRatio(source,target);
    internal static bool NumbersPreserved(string source,string translated,ApiSettings settings,EmbeddedTextSyntax syntax)
        =>NumbersPreservedForRequest(source,translated,settings,syntax)||MatchesNumbers(
            NormalizeRange(Visible(source,syntax),"~"),NormalizeRange(Visible(translated,syntax),"~"));
    internal static bool NumbersPreservedForRequest(string source,string translated,ApiSettings settings,EmbeddedTextSyntax syntax)
        =>!settings.PreserveNumbers||MatchesNumbers(NormalizeRange(TranslationGlossary.FoldWidth(Visible(source,syntax)),"~"),NormalizeRange(TranslationGlossary.FoldWidth(Visible(translated,syntax)),"~"));
    internal static bool RecoveredRatio(TranslationWorkspaceStore.Issue issue,TranslationWorkspaceStore.Document document,ApiSettings settings,EmbeddedTextSyntax syntax)
    {
        if(issue.Code!="numeric-mismatch"||issue.Soft||issue.Reply.Length==0||issue.TextHash!=TranslationAttemptStatus.TextHash(issue.Reply)
            ||document.Requests.ContainsKey(issue.Source)||document.Manual.ContainsKey(issue.Source)
            ||issue.TermStamp!=TranslationGlossary.Stamp(document.Terms,issue.Source))return false;
        return EquivalentRatio(Visible(issue.Source,syntax),Visible(issue.Reply,syntax))
            &&TranslationWorkspaceStore.Valid(issue.Source,issue.Reply,syntax)
            &&AutomaticTranslationQuality.Valid(issue.Source,issue.Reply,settings,document.Terms,syntax);
    }
    internal static string[] IdentityPassages(string source,IReadOnlyDictionary<string,string>? terms,EmbeddedTextSyntax syntax)
    {
        if(terms is not {Count:>0})return [];
        var values=new List<string>();
        var rules=TranslationGlossary.Rules(terms);
        OutsideTokens(Syntax(source,syntax).Text,part=>
        {
            TranslationGlossary.ProtectIdentity(part,terms,value=>{values.Add(value);return value;},
                key=>rules.GetValueOrDefault(key) is not {Origin:"automatic",Scope:"entity"});
            return part;
        });
        return values.ToArray();
    }
    internal static bool IdentityPreserved(string source,string translated,IReadOnlyDictionary<string,string>? terms,EmbeddedTextSyntax syntax)
    {
        string visible=TranslationGlossary.FoldWidth(Visible(translated,syntax));
        var perGame=IdentityPassages(source,terms,syntax);
        var required=new List<string>();
        if(!GameBrandNames.Whole(source))GameBrandNames.Protect(Syntax(source,syntax).Text,token=>{required.Add(token);return token;});
        return required.Concat(perGame.Where(v=>!required.Contains(v,StringComparer.Ordinal))).GroupBy(s=>s,StringComparer.Ordinal)
            .All(group=>
            {
                static bool Word(char value)=>value<128&&(char.IsLetterOrDigit(value)||value=='_');
                string pattern=(Word(group.Key[0])?@"(?<![A-Za-z0-9_])":"")+Regex.Escape(TranslationGlossary.FoldWidth(group.Key))+(Word(group.Key[^1])?@"(?![A-Za-z0-9_])":"");
                return new LiteralTermMatcher(pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)).Matches(visible).Take(group.Count()).Count()>=group.Count();
            });
    }
}
