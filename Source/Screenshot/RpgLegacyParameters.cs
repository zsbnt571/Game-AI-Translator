using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// An older RPG formatter saved the index of a %n argument as a digit.
// This is a read projection of automatic rows. There is no such fallback
// for a new provider reply, a manual edit or a game containing real amounts.
internal static class RpgLegacyParameters
{
    private static readonly Regex Parameter=new(@"%([1-9][0-9]*)",RegexOptions.CultureInvariant);
    private static readonly Regex Number=new(@"[0-9]+",RegexOptions.CultureInvariant);
    internal static string Read(string source,string value,EmbeddedTextSyntax syntax)
    {
        if(syntax!=EmbeddedTextSyntax.Rpg||!source.Contains('%')||source.Length>6000||
            value.Length>12000||value.Contains('％')||value.Contains("⟦RPG")||value.Contains('\0'))return value;
        var args=Parameter.Matches(source);
        if(args.Count==0||args.Count>32||Parameter.Replace(source,"").Any(c=>c=='%'||char.IsDigit(c)))return value;
        var indices=args.Select(m=>m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        if(indices.Distinct(StringComparer.Ordinal).Count()!=indices.Length||
            !indices.SequenceEqual(Number.Matches(value).Select(m=>m.Value).Order(StringComparer.Ordinal)))return value;
        // Do not reinterpret a working row or an arithmetic expression.
        if(RpgTranslationText.ValidCachedPair(source,value,syntax)||value.Any(c=>char.IsDigit(c)&&!char.IsAsciiDigit(c)))return value;
        if(Regex.IsMatch(value,@"[0-9]\s*[+\-*/=×÷:：.]\s*%?[0-9]",RegexOptions.CultureInvariant))return value;
        var inputCodes=RpgTranslationText.Protect(source).Codes.Where(c=>c.StartsWith('%')).Order(StringComparer.Ordinal);
        if(!inputCodes.SequenceEqual(indices.Select(i=>"%"+i)))return value;
        string candidate=Regex.Replace(value,@"%%(?=[1-9])","%");
        if(source.Contains(@"\G",StringComparison.Ordinal))
            candidate=Regex.Replace(candidate,@"%\\G([1-9][0-9]*)",@"%$1\G");
        candidate=Regex.Replace(candidate,@"%的(?=[1-9])","的%");
        if(Parameter.Replace(candidate,"").Contains('%'))return value;
        candidate=Number.Replace(candidate,m=>m.Index>0&&candidate[m.Index-1]=='%'?m.Value:"%"+m.Value);
        return TranslationWorkspaceStore.Valid(source,candidate,syntax)?candidate:value;
    }
}
