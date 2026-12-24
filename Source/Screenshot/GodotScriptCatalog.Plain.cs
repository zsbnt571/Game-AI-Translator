using System.Text.Json;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static partial class GodotScriptCatalog
{
    // Plain GDScript only. Match entire direct assignments to display fields
    // on a node, never expression fragments, identifiers or free literals.
    private static readonly Regex NodeLiteral=new(
        """^\s*(?:[$%][\p{L}_][\w/]*|[a-zA-Z_]\w*)\s*\.\s*(?:text|placeholder_text|hint_tooltip|tooltip_text|bbcode_text)\s*=\s*(?<value>"(?:\\.|[^"\\])*")\s*(?:#.*)?$""",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static void ReadPlain(string script,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken token)
    {
        if(script.Contains("\"\"\"",StringComparison.Ordinal)||script.Contains("\u0027\u0027\u0027",StringComparison.Ordinal))return;
        int n=0;
        using var reader=new StringReader(script);
        while(reader.ReadLine() is {} line)
        {
            n++; token.ThrowIfCancellationRequested();
            if(line.Length is <8 or >12288 || !line.Contains('='))continue;
            var match=NodeLiteral.Match(line);
            if(!match.Success)continue;
            string? text;
            try {text=JsonSerializer.Deserialize<string>(match.Groups["value"].Value);}
            catch(JsonException){continue;}
            if(text is {Length:>0 and <=6000} && GodotBinaryCatalog.DisplayValue(text) && !GameResourcePath.IsProgram(text) && !GameResourcePath.IsFile(text))
                catalog.Add(text,file,$"line:{n}/text",hash,"godot-script-display");
        }
    }
}
