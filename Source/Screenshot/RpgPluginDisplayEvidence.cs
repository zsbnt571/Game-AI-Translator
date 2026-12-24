using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static partial class RpgPluginLiterals
{
    private static readonly Regex DisplayField = new(
        @"text|message|label|caption|title|dialog|help|choice|description|prompt|^name$|^str_|format|表示|テキスト|説明|台詞|メッセージ",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    internal static bool DeclaredValue(string value)=>Readable(value,true);
    internal static bool PriorityLabel(string value)=>!InternalWords.Contains(value.Trim()) && DeclaredValue(value);
    internal static IEnumerable<string> DeclaredTextParameters(string source)
    {
        foreach(Match header in Regex.Matches(source, @"/\*:[\s\S]*?\*/"))
        {
            string? name=null;
            foreach(string line in header.Value.Split('\n'))
            {
                var tag=Regex.Match(line,@"^\s*\*\s*@(param|type|text|desc)\s+(.+?)\s*$");
                if(!tag.Success)continue;
                var value=tag.Groups[2].Value.Trim();
                if(tag.Groups[1].Value=="param"){name=value;continue;}
                if(name==null||InternalField.IsMatch(name))continue;
                if(tag.Groups[1].Value=="type"&&value=="multiline_string"||
                   tag.Groups[1].Value=="text"&&DisplayField.IsMatch(value))yield return name;
            }
        }
    }
    internal static IEnumerable<string> ConfiguredDisplayText(string script,System.Text.Json.JsonElement configuration,Action check)
    {
        // RPG Maker annotations describe configured values. Never emit defaults or editor labels.
        const string section = @"(?ms)^\s*\*\s*@param[ \t]+(?<key>[^\r\n]+)(?<body>.*?)(?=^\s*\*\s*@param[ \t]|\z)";
        var structures = new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (Match block in Regex.Matches(script, @"/\*~struct~(?<name>\w+):[^*]*?(?<body>[\s\S]*?)\*/"))
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match field in Regex.Matches(block.Groups["body"].Value,section))
                if (Regex.IsMatch(field.Groups["body"].Value,@"@desc[^\r\n]*(?:翻訳データ|translated (?:text|message)|localized text|「%\d+」)",RegexOptions.IgnoreCase)
                    && Regex.IsMatch(field.Groups["body"].Value,@"@type[ \t]+string(?:\[\])?\s*(?:\r?\n|$)"))
                    fields.Add(field.Groups["key"].Value.Trim());
            if(fields.Count>0) structures[block.Groups["name"].Value]=fields;
        }
        foreach (Match header in Regex.Matches(script,@"/\*:[\s\S]*?\*/"))
        foreach (Match field in Regex.Matches(header.Value,section))
        {
            check();
            string key=field.Groups["key"].Value.Trim(), body=field.Groups["body"].Value;
            if(InternalField.IsMatch(key)||!configuration.TryGetProperty(key,out var value)) continue;
            var type=Regex.Match(body,@"@type\s+struct<(\w+)>");
            if (type.Success && structures.TryGetValue(type.Groups[1].Value,out var fields))
            {
                foreach(var text in ReadValue(value,fields,false,0)) yield return text;
            }
            else if (value.ValueKind==System.Text.Json.JsonValueKind.String &&
                Regex.IsMatch(body,@"@desc[ \t]+(?:Text (?:used for|used to categorize\b|displayed when|for (?:the )?[^\r\n.]{1,48} command\b)|String displayed in|This is a window to notify the player|Definição da palavra|Change [^\r\n]{1,50} text\b)",RegexOptions.IgnoreCase)
                && !Regex.IsMatch(body,@"@type\s+(?:file|boolean|number|color|switch|variable|select|combo|note|struct)",RegexOptions.IgnoreCase)
                && Readable(value.GetString()!,true)) yield return value.GetString()!;
        }
        IEnumerable<string> ReadValue(System.Text.Json.JsonElement node,HashSet<string> fields,bool visible,int depth)
        {
            check();
            if(depth>12) yield break;
            if(node.ValueKind==System.Text.Json.JsonValueKind.Object)
            {
                foreach(var property in node.EnumerateObject())
                    if(fields.Contains(property.Name))
                        foreach(var text in ReadValue(property.Value,fields,true,depth+1)) yield return text;
            }
            else if(node.ValueKind==System.Text.Json.JsonValueKind.Array)
            {
                foreach(var item in node.EnumerateArray())
                    foreach(var text in ReadValue(item,fields,visible,depth+1)) yield return text;
            }
            else if(node.ValueKind==System.Text.Json.JsonValueKind.String)
            {
                string text=node.GetString()!;
                if(text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('['))
                {
                    System.Text.Json.JsonDocument decoded;
                    try { decoded=System.Text.Json.JsonDocument.Parse(text); }
                    catch(System.Text.Json.JsonException) { yield break; }
                    using(decoded)
                        foreach(var nested in ReadValue(decoded.RootElement,fields,visible,depth+1)) yield return nested;
                }
                else if(visible && text.Trim() is not ("null" or "true" or "false") && Readable(text,true)) yield return text;
            }
        }
    }
    private static bool DisplayCall(string name) => name is "alert" or "confirm" or "prompt" or "drawText" or
        "drawTextEx" or "drawTextEllipsis" or "addCommand" or "setText" or "setHelpText" or "showText" or "textWidth";

    // Track local names passed to a drawing call or assigned to a DOM text property.
    // Keep this pass bounded even on generated plugins with very large argument lists.
    private static HashSet<string> DisplayInputs(string script,List<Token> tokens, int[] pairs, Action check)
    {
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i + 1 < tokens.Count; i++)
        {
            if ((i & 1023) == 0) check();
            if (tokens[i].Value != "(" || pairs[i] <= i) continue;
            string method = tokens[i - 1].Value;
            if (!DisplayCall(method) && !(method == "add" && i >= 3 && tokens[i - 3].Value == "$gameMessage")) continue;
            for (int j = i + 1; j < Math.Min(i + 48, pairs[i]) && tokens[j].Value != ","; j++)
                if (tokens[j].Kind == 'i') inputs.Add(tokens[j].Value);
        }
        // Capture property names used as visible HTML text or option labels, once per script.
        foreach(string pattern in new[]{
            @"[>]\s*\$\{(?:this\.)?(?<id>[\w$]+)\}\s*<",
            @"(?<id>[\w$]+)\.forEach\(\s*function\s*\([^)]{0,70}\)\s*\{[^}]{0,220}<option",
            @"(?:push|addCommand)\([^\r\n;]{1,120}?(?<=[.\s])(?<id>[\w$]+)\["
        })foreach(Match match in Regex.Matches(script,pattern))inputs.Add(match.Groups["id"].Value);
        return inputs;
    }

    private static bool HasDisplayEvidence(string script, List<Token> tokens, int[] pairs, int index, Frame? frame,
        string slot, string locale, HashSet<string> inputs)
    {
        string At(int i) => i >= 0 && i < tokens.Count ? tokens[i].Value : "";
        if (locale.Length > 0 || DisplayField.IsMatch(slot) || inputs.Contains(slot)) return true;
        int open = frame == null ? -1 : pairs[frame.End];
        string function = frame?.Function ?? "";
        if (At(index-1)=="," && DisplayField.IsMatch(At(index-2)) && function is "str" or "String") return true;
        if (DisplayCall(function) || function == "add" && At(open - 3) == "$gameMessage") return true;

        int offset = tokens[index].Offset;
        string prefix = script.Substring(Math.Max(0, offset - 170), Math.Min(offset,170));
        // A literal fallback inherits the destination field or the displayed parameter it defaults.
        if (At(index - 1) is "||" or "??" or "?" && (
            DisplayField.IsMatch(At(index - 2)) || At(index - 2) == "]" && DisplayField.IsMatch(At(index - 3)) ||
            Regex.IsMatch(prefix, @"\b(?:\w*(?:Name|Text|Label|Format)|name)\s*=\s*[^;{}]{0,100}$",RegexOptions.IgnoreCase))) return true;
        if (open >= 0 && At(open) == "[")
        {
            string array = At(open - 2);
            if (inputs.Contains(array) || DisplayField.IsMatch(array) || At(open - 4) == "Window_NameInput" ||
                At(open - 1) == "||" && array.EndsWith("StringItems",StringComparison.OrdinalIgnoreCase)) return true;
        }
        // HTML contents returned to an element, including locally constructed option labels.
        if (Regex.IsMatch(tokens[index].Value, @"<(?:option|b|span|p)\b[^>]*>\s*[\p{L}\[]",RegexOptions.IgnoreCase)) return true;
        if (open >= 0 && function.Length > 0 && Regex.IsMatch(prefix, @"\.(?:innerHTML|textContent|innerText)\s*=\s*[\w.]+\([^;]*$"))
            return true;
        if (slot.Equals("Value",StringComparison.Ordinal) && Regex.IsMatch(prefix, @"(?:\.|_)label\s*,\s*[""']Value[""']\s*:\s*$")) return true;
        return false;
    }
}
