using System.Text;
using System.Text.RegularExpressions;
using ScreenshotTranslationUiTester.CorePipelineV2;

namespace ScreenshotTranslationUiTester;

// Request-time literal protection and cache admission share the same engine
// syntax. Only visible numeric literals and explicit keep-as-written glossary
// terms qualify; this never infers character names or evaluates game variables.
internal static class GameTranslationLiterals
{
    private sealed class Scope(IDisposable wolf,IDisposable rgss):IDisposable
    {public void Dispose(){rgss.Dispose();wolf.Dispose();}}
    internal static IDisposable ForGame(string exe)=>new Scope(WolfInterpreterRules.ForGame(exe),RgssMessageEscapes.ForGame(exe));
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
    internal static (string Text,string[] Codes) Protect(string text,string[] codes,ApiSettings settings,IReadOnlyDictionary<string,string>? terms,bool displayTitle,RequestNameLocks? names)
    {
        var all=new List<string>(codes);
        string Add(string literal){string marker="⟦RPG"+all.Count+"⟧";all.Add(literal);return marker;}
        string Number(string literal)
        {
            // Natural-language range connectors still need localization. Keep
            // endpoint spellings, while leaving "to/through/至/到" as prose.
            var connectors=Regex.Matches(literal,@"(?<=[0-9%％])\s*(?:to|through|至|到)\s*(?=[+\-−±]?[0-9])",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(connectors.Count==0)return Add(literal);
            var result=new StringBuilder();int position=0;
            foreach(Match connector in connectors){result.Append(Add(literal[position..connector.Index])).Append(connector.Value);position=connector.Index+connector.Length;}
            return result.Append(Add(literal[position..])).ToString();
        }
        text=OutsideTokens(text,part=>TranslationGlossary.ProgramField.Replace(part,m=>Add(m.Value)));
        text=OutsideTokens(text,part=>GameNameConsistency.Resources.Replace(part,m=>Add(m.Value)));
        if(!GameBrandNames.Whole(text)||GameBrandNames.Keep(text,settings))text=GameBrandNames.Protect(text,Add);
        if(terms is {Count:>0})text=OutsideTokens(text,part=>GameNameConsistency.OutsideResources(part,chunk=>TranslationGlossary.ProtectIdentity(chunk,terms,Add,key=>names==null || !(settings.RequestNames?.Contains(key)==true || TranslationGlossary.Rules(terms).GetValueOrDefault(key)?.Scope=="entity"))));
        if(settings.PreserveNumbers)text=OutsideTokens(text,part=>
        {
            var result=new StringBuilder();int position=0;
            foreach(var token in NumericFidelityV2.Tokens(part,"",true))
            {
                // Surrounding spaces follow sentence grammar; protect only the
                // numeric spelling, including its internal separators/signs.
                int leading=token.Token.Length-token.Token.TrimStart().Length;
                string literal=token.Token.Trim();int start=token.Start+leading;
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
    internal static bool NumbersPreserved(string source,string translated,ApiSettings settings,EmbeddedTextSyntax syntax)
        =>NumbersPreservedForRequest(source,translated,settings,syntax)||NumericFidelityV2.Matches(
            RangeWords.Replace(Visible(source,syntax),"~"),RangeWords.Replace(Visible(translated,syntax),"~"));
    internal static bool NumbersPreservedForRequest(string source,string translated,ApiSettings settings,EmbeddedTextSyntax syntax)
        =>!settings.PreserveNumbers||NumericFidelityV2.Matches(RangeWords.Replace(TranslationGlossary.FoldWidth(Visible(source,syntax)),"~"),RangeWords.Replace(TranslationGlossary.FoldWidth(Visible(translated,syntax)),"~"));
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
                return Regex.Matches(visible,pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)).Count>=group.Count();
            });
    }
}
