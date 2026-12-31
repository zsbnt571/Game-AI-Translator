using System.Text.Json;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static partial class GodotScriptCatalog
{
    // Plain GDScript only. Match entire direct assignments to display fields
    // on a node, never expression fragments, identifiers or free literals.
    // Only literal displays. A complete call may wrap its caption in tr().
    // An indexed setter's first argument and any translation context are IDs.
    private const string Receiver = """^\s*(?:[$%][\p{L}_][\w/]*|[a-zA-Z_]\w*|get_node\(\s*"[\w/. %:-]+"\s*\))\s*\.\s*""";
    private const string Caption = """(?<value>"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')""";
    private const string Value = "(?:" + Caption + """|tr\s*\(\s*""" + Caption + """\s*(?:,\s*"(?:\\.|[^"\\])*"\s*)?\))""";
    private const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    private static readonly Regex ReceiverLine=new(Receiver+"""(?<method>[a-z_]+)\s*(?<kind>[=(])\s*(?<body>.+)$""",Options);
    private static readonly Regex Assignment=new("^"+Value+"""\s*(?:#.*)?$""",Options);
    private static readonly Regex Direct=new("^"+Value+"""\s*(?:,\s*(?:-?\d+|true|false)\s*)?\)\s*(?:#.*)?$""",Options);
    private static readonly Regex Indexed=new("""^(?:\d+|[a-zA-Z_]\w*)\s*,\s*"""+Value+"""\s*\)\s*(?:#.*)?$""",Options);
    // CanvasItem's string is argument three. Positions, font paths, colour
    // names and expression fragments are not dialogue. Never execute a script.
    private static readonly Regex Draw=new(
        """^\s*(?:self\.)?draw_(?:multiline_)?string(?:_outline)?\s*\(\s*\w+\s*,\s*(?:\w+(?:\.\w+)?|Vector2i?\(\s*[-\w.]+\s*,\s*[-\w.]+\s*\))\s*,\s*"""+Value+"""\s*(?:,|\)\s*(?:#.*)?$)""",Options);
    private static string? ReadCaption(string line)
    {
        if(line.Contains("draw_",StringComparison.Ordinal)&&Draw.Match(line) is {Success:true} drawn)
            return LiteralValue(drawn.Groups["value"].Value);
        var match=ReceiverLine.Match(line);
        if(!match.Success)return null;
        var name=match.Groups["method"].Value;
        var body=match.Groups["body"].Value;
        if(match.Groups["kind"].Value=="=")
        {
            if(name is not ("text" or "placeholder_text" or "hint_tooltip" or "tooltip_text" or "bbcode_text" or "window_title" or "dialog_text"))return null;
            match=Assignment.Match(body);
        }
        else
        {
            match=name is "set_text" or "set_bbcode" or "append_text" or "add_text" or "set_placeholder_text" or "set_tooltip" or "set_tooltip_text" or "set_dialog_text" or "set_window_title" or "add_item" or "add_check_item" or "add_radio_check_item" or "add_separator" or "add_tab"
                ? Direct.Match(body) : Match.Empty;
            if(!match.Success && name is ("set_text" or "set_tooltip" or "set_tooltip_text" or "set_item_text" or "set_item_tooltip" or "set_tab_title" or "set_tab_tooltip" or "set_column_title"))
                match=Indexed.Match(body);
        }
        return match.Success ? LiteralValue(match.Groups["value"].Value) : null;
    }
    private static string? LiteralValue(string value)
    {
        if(value[0]=='"')return JsonSerializer.Deserialize<string>(value);
        // GDScript allows both delimiters. Retain supported escapes and
        // reject unrecognised ones rather than handing escaped fragments to AI.
        var b=new System.Text.StringBuilder().Append('"');
        for(int i=1;i<value.Length-1;i++)
        {
            char c=value[i];
            if(c=='\\')
            {
                char next=value[++i];
                if(next!='\'')b.Append('\\');
                b.Append(next);
            }
            else {if(c=='"')b.Append('\\');b.Append(c);}
        }
        return JsonSerializer.Deserialize<string>(b.Append('"').ToString());
    }
    internal static void ReadPlain(string script,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken token)
    {
        if(script.Contains("\"\"\"",StringComparison.Ordinal)||script.Contains("\u0027\u0027\u0027",StringComparison.Ordinal))return;
        int n=0;
        using var reader=new StringReader(script);
        while(reader.ReadLine() is {} line)
        {
            n++; token.ThrowIfCancellationRequested();
            if(line.Length is <8 or >12288 || (!line.Contains('=')&&!line.Contains('(')))continue;
            string? text;
            try {text=ReadCaption(line);}
            catch(JsonException){continue;}
            if(text is {Length:>0 and <=6000} && GodotBinaryCatalog.DisplayValue(text) && !GameResourcePath.IsProgram(text) && !GameResourcePath.IsFile(text))
                catalog.Add(text,file,$"line:{n}/text",hash,"godot-script-display");
        }
    }
}
