using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class RpgTranslationText
{
    // Compact counters such as 7.3K are quantities, not foreign words. Keep
    // this whole-string rule narrow: names such as 2B, versions and sentences
    // containing a quantity still need normal language handling.
    // A "v" on a complete build number or the "x" between resolution
    // dimensions is not a word. Never drop an accompanying UI label.
    private static readonly Regex NumericLabel=new(
        @"\A(?:[vV][0-9]{1,6}(?:\.[0-9]{1,6}){2,4}|[1-9][0-9]{2,4}[ \t]*[xX×][ \t]*[1-9][0-9]{2,4})\z",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static bool IsNumericLabel(string value)=>value.Length is >=5 and <=48&&NumericLabel.IsMatch(value.Trim());

    private static readonly Regex CompactQuantity = new(
        @"^[+\-−]?\s*\p{Sc}?\s*(?:\d+(?:[.,]\d+)?[kKmM]|\d+[.,]\d+[bBtT])\s*\p{Sc}?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static string LiteralKey(string code)=>code.All(char.IsLetterOrDigit)?TranslationGlossary.FoldWidth(code):code;
    internal static bool ValidCachedPair(string source,string text,EmbeddedTextSyntax syntax)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>12000||text.Contains('\0')||text.Contains("⟦RPG"))return false;
        string[] CodesOf(string value,bool legacy=false)=>syntax switch
        {
            EmbeddedTextSyntax.Renpy=>RenpyTranslationText.Protect(value,groupArguments:true).Codes,
            EmbeddedTextSyntax.Wolf=>WolfTranslationText.Protect(value).Codes,
            EmbeddedTextSyntax.Generic=>EmbeddedTranslationText.Protect(value).Codes,
            EmbeddedTextSyntax.Resource=>EmbeddedTranslationText.Protect(value,resource:true).Codes,
            EmbeddedTextSyntax.Yukar=>EmbeddedTranslationText.Protect(value,yukar:true).Codes,
            _=>ProtectCore(value,!legacy).Codes
        };
        if(Matches(false))return true;
        return syntax==EmbeddedTextSyntax.Rpg && (TranslationGlossary.FoldWidth(source)!=source || TranslationGlossary.FoldWidth(text)!=text) && Matches(true);
        bool Matches(bool legacy){
        var originalCodes=CodesOf(source,legacy).Select(LiteralKey).ToArray();var translatedCodes=CodesOf(text,legacy).Select(LiteralKey).ToArray();
        if(originalCodes.Length==0)return translatedCodes.Length==0;
        if(!originalCodes.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(translatedCodes.OrderBy(x=>x,StringComparer.Ordinal),StringComparer.Ordinal))return false;
        bool Variable(string code)=>syntax switch
        {
            EmbeddedTextSyntax.Renpy=>RenpyTranslationText.Variable(code),
            EmbeddedTextSyntax.Wolf=>WolfTranslationText.Variable(code),
            EmbeddedTextSyntax.Generic or EmbeddedTextSyntax.Yukar or EmbeddedTextSyntax.Resource=>Regex.IsMatch(code,@"^\{(?:[A-Za-z_][A-Za-z_0-9]*|\d+)(?:[, :][^{}]*)?\}$")
                ||syntax==EmbeddedTextSyntax.Resource&&Regex.IsMatch(code,@"^(?:![A-Z][A-Z_0-9:]{0,63}!|%[A-Za-z][0-9]+)$")
                ||Fusion.UnityEmbedded.DisplayTemplateTokens.IsSquareVariable(code)
                ||Regex.IsMatch(code,@"^%\([A-Za-z_][A-Za-z_0-9]*\)"),
            _=>Regex.IsMatch(code,@"^(?:(?:\\|\x1b)[VN]\[\d+\]|%[1-9][0-9]*)$",RegexOptions.IgnoreCase)
        };
        // Variables may move with the translated sentence; formatting/control
        // instructions must retain their relative order, including closing tags.
        return originalCodes.Where(x=>!Variable(x)).SequenceEqual(translatedCodes.Where(x=>!Variable(x)),StringComparer.Ordinal);
        }
    }
    internal static bool HasTranslatableText(string value,EmbeddedTextSyntax syntax)
    {
        if(syntax==EmbeddedTextSyntax.Renpy&&RenpyTranslationText.IsDiagnostic(value))return false;
        if(IsNumericLabel(value)||GameResourcePath.IsColorLiteral(value)||GameResourcePath.IsFile(value)||GameResourcePath.IsProgram(value))return false;
        var protectedText=syntax switch
        {
            EmbeddedTextSyntax.Renpy=>RenpyTranslationText.Protect(value).Text,
            EmbeddedTextSyntax.Wolf=>WolfTranslationText.Protect(value).Text,
            EmbeddedTextSyntax.Generic=>EmbeddedTranslationText.Protect(value).Text,
            EmbeddedTextSyntax.Resource=>EmbeddedTranslationText.Protect(value,resource:true).Text,
            EmbeddedTextSyntax.Yukar=>EmbeddedTranslationText.Protect(value,yukar:true).Text,
            _=>Protect(value).Text
        };
        string plain=Regex.Replace(protectedText,@"⟦RPG\d+⟧","").Trim();
        return !CompactQuantity.IsMatch(plain)&&Regex.IsMatch(plain,@"\p{L}");
    }
    // Chinese words need no separating spaces. Unicode word boundaries treated
    // "BGM音量" as missing BGM, invalidating an otherwise reusable cached pair.
    // ASCII boundaries still avoid matching inside identifiers such as MAX_HP.
    // MV and MZ format positional parameters before rendering. They are
    // indivisible variables, even adjacent to each other in a translation.
    // Chinese status displays often join a stat abbreviation directly to
    // its amount. Retain the same stat token without splitting identifiers
    // such as MAX_HP, Player10HP or 10HPMax.
    private static readonly Regex Codes=new(@"(?:(?<![0-9%])|(?<=%[1-9])|(?<=%[1-9][0-9]))%[1-9][0-9]*|</?[A-Za-z][^>\r\n]{0,160}>|(?:\\|\x1b)(?:(?i:N(?:T|D)?(?:C|R|[1-5])?)<[^<>\r\n]{1,200}>|(?i:NAME)\[(?:[^\[\]\r\n]|\[[^\[\]\r\n]*\]){1,200}\]|(?i:RESETSHAKE|SHAKE|WAVE|SLIDE|CIRCLE)(?:<[^>\r\n]{0,160}>)?|[A-Za-z]+(?:\[[^\]\r\n]*\])?|[.!|><^{}$\\])|(?<![A-Za-z0-9_])(?:HP|MP|TP|ATK|DEF|MAT|MDF|EXP|FPS)(?=[0-9]{1,12}(?![A-Za-z0-9_]))|(?<=(?<![A-Za-z0-9_])[0-9]{1,12})(?:HP|MP|TP|ATK|DEF|MAT|MDF|EXP|FPS)(?![A-Za-z0-9_])|(?<![A-Za-z0-9_])(?:BGM|BGS|ME|SE|HP|MP|TP|ATK|DEF|MAT|MDF|EXP|LV|FPS)(?![A-Za-z0-9_])",RegexOptions.Compiled);
    // An all-caps stat is a protected token. A menu written as "max hp" has no such
    // token, so its translation must not introduce one or it will fail validation.
    internal static string PreserveMenuAbbreviations(string label, string spelling, string translation)
    {
        if (label == spelling || label.Length != spelling.Length) return translation;
        foreach (Match code in Codes.Matches(label))
        {
            if (!code.Value.All(char.IsAsciiLetterUpper)) continue;
            var original = spelling.AsSpan(code.Index, code.Length);
            if (original.SequenceEqual(code.Value)) continue;
            var slot = Codes.Matches(translation).FirstOrDefault(m => m.Value == code.Value);
            if (slot is not null)
                translation = string.Concat(translation.AsSpan(0,slot.Index), original, translation.AsSpan(slot.Index + slot.Length));
        }
        return translation;
    }
    internal static (string Text,string[] Codes) Protect(string value)=>ProtectCore(value,true);
    private static (string Text,string[] Codes) ProtectCore(string value,bool normalize)
    {
        string matchText=normalize?TranslationGlossary.FoldWidth(value):value;
        if(!Codes.IsMatch(matchText))return (value,Array.Empty<string>());
        var codes=new List<string>();var text=new System.Text.StringBuilder();int cursor=0;
        foreach(Match m in Codes.Matches(matchText))
        {
            var matched=m.Value;
            if((matched[0]=='\\'||matched[0]=='\u001b'||matched[0]=='<'||matched[0]=='%') && !value.AsSpan(m.Index,m.Length).SequenceEqual(matched)){
                var actual=Codes.Match(value,m.Index);
                if(!actual.Success||actual.Index!=m.Index)continue;
                matched=actual.Value;
            }
            int length=matched==m.Value?RgssMessageEscapes.Length(m,matchText):matched.Length;
            text.Append(value,cursor,m.Index-cursor).Append("⟦RPG").Append(codes.Count).Append('⟧');
            codes.Add(value.Substring(m.Index,length));cursor=m.Index+length;
        }
        return(text.Append(value,cursor,value.Length-cursor).ToString(),codes.ToArray());
    }
    internal static string Restore(string value,string[] codes)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>12000)throw new InvalidDataException("译文长度无效。");
        for(int i=0;i<codes.Length;i++){var token="⟦RPG"+i+"⟧";if(!value.Contains(token,StringComparison.Ordinal)&&codes[i].All(char.IsLetterOrDigit)){
            var literal=TranslationGlossary.FoldWidth(codes[i]);
            if(literal.All(char.IsAsciiLetterOrDigit)&&literal.Length>0){
                var pattern=@"(?<![A-Za-z0-9_])"+Regex.Escape(literal)+@"(?![A-Za-z0-9_])";
                var matches=Regex.Matches(TranslationGlossary.FoldWidth(value),pattern);
                if(matches.Count==1){var hit=matches[0];value=value.Remove(hit.Index,hit.Length).Insert(hit.Index,token);}
            }
        }if(value.Split(token,StringSplitOptions.None).Length!=2)throw new InvalidDataException("译文没有保留游戏控制符，已保留原文。");value=value.Replace(token,codes[i]);}
        if(value.Contains("⟦RPG"))throw new InvalidDataException("译文包含未知控制符。");return value;
    }
}

