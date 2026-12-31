using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class GameResourcePath
{
    private static readonly Regex FileName=new(@"^(?:(?=[^\s<>|""*?]+[/\\][^\r\n<>|""*?]+$)|(?!.*\s))[^<>|""*?\x00-\x1f]+\.(?:png|apng|jpe?g|webp|avif|bmp|gif|svg|tiff?|dds|tga|ktx2?|og[agv]|wav|mp[34]|m4[av]|aac|flac|opus|wma|webm|avi|mkv|mov|otf|tt[fc]|woff2?|rpyc?|rb|pyc?|lua|js|gd|cs|shader|hlsl|glsl|unity|tscn|res|tres|anim|atlas|ogg|mid|midi|json|xml|csv|ya?ml|ini|cfg|prefab|asset|assets|bundle|rpgmvp|rpgmvo|rpgmvm|sav|save|rpgsave|rmmzsave|rvdata2?|rxdata)\z",RegexOptions.Compiled|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Shader = new(@"(?m)^\s*(?:shader_type\s+\w+\s*;|(?:float|int|bool|[biu]?vec[234]|mat[234])\s+\w+\s*=\s*(?:texture(?:Lod|Grad)?|smoothstep|normalize|mix|clamp|[biu]?vec[234]|mat[234])\s*\([^\n;]*;|(?:uniform|varying)\s+\w+\s+\w+[^;\n]*;|(?:void|vec[234]|float[234]?)\s+(?:vertex|fragment|light|main)\s*\([^)\n]*\)\s*\{)", RegexOptions.CultureInvariant);
    private static readonly Regex Script = new(@"(?m)^\s*(?:(?:async\s+)?(?:def|func|function)\s+[A-Za-z_]\w*\s*\([^\n)]*\)\s*(?:->[^:\n]+)?\s*[:{]|(?:public|private|internal|static)\s+(?:static\s+)?(?:void|bool|string|int)\s+\w+\s*\([^\n)]*\)\s*\{)", RegexOptions.CultureInvariant);
    internal static bool IsColorLiteral(string text)
    {
        var value=text.AsSpan().Trim();
        if (value.Length is not (7 or 9) || value[0]!='#') return false;
        foreach(char digit in value[1..]) if (!Uri.IsHexDigit(digit)) return false;
        return true;
    }
    internal static bool IsProgram(string text) => Shader.IsMatch(text) || (text.Contains('\n') || text.Contains('}')) && Script.IsMatch(text);
    private static readonly Regex AbbreviatedCaption = new(@"^[A-Z](?:[a-z]{0,3}|[A-Z]{0,2})\.[A-Z][a-z]{2,}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool IsFile(string value) =>
        value.Length is >2 and <=2048 && FileName.IsMatch(value) && !AbbreviatedCaption.IsMatch(value)
        && value is not ("Q.save" or "Q.SAVE");
}
