using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Windows menu captions only. The selected local label pack supplies these
// translations. Never send window text to the provider or use a menu entry
// as a dialogue pair. Keep the row order, the action and its key binding.
internal static class KiriMenuLabels
{
    // These are target-language game labels, not strings in Fusion's UI.
    private static readonly Dictionary<string,Dictionary<string,string>> Data=Load();
    private static Dictionary<string,string> English=>Data["menu-labels-en-zh"];
    private static Dictionary<string,string> Japanese=>Data["menu-labels-ja-zh"];

    private static Dictionary<string,Dictionary<string,string>> Load()
    {
        using var stream=typeof(KiriMenuLabels).Assembly.GetManifestResourceStream("Fusion.KiriMenuLabels.json")
            ?? throw new InvalidDataException(nameof(KiriMenuLabels));
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>>>(stream)
            ?? throw new InvalidDataException(nameof(KiriMenuLabels));
    }

    internal static Dictionary<string,string> Select(ApiSettings settings,TranslationWorkspaceStore.Document doc,
        IReadOnlySet<string> skipped)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var pack in settings.LibraryPacks??TranslationLibrary.Resolve(settings))
        {
            if(pack.Scope!="label"||!TranslationLibrary.Compatible(pack,settings))continue;
            var source=pack.Id switch {"menu-labels-en-zh"=>English,"menu-labels-ja-zh"=>Japanese,_=>null};
            if(source is null)continue;
            foreach(var (key,value) in source)if(key!=value)result.TryAdd(key,value);
        }
        if(result.Count==0)return result;
        foreach(var item in doc.Terms.Keys.Concat(doc.Requests.Keys).Concat(doc.Manual.Keys).Concat(skipped))
            if(item.Length<=128)
            {
                result.Remove(Key(item.Trim()));
                if(Split(item,out var key,out _))result.Remove(key);
            }
        return result;
    }

    // Never accept an arbitrary string as a native caption. Both columns
    // must match a label in the selected, in-process table.
    internal static Dictionary<string,string> Read(JsonObject? labels)
    {
        var table=new Dictionary<string,string>(StringComparer.Ordinal);
        if(labels is null||labels.Count>English.Count+Japanese.Count)return table;
        foreach(var (key,node) in labels)
            if(node is JsonValue item&&item.TryGetValue<string>(out var got)&&!string.IsNullOrEmpty(got)&&key!=got&&
                (English.GetValueOrDefault(key)==got||Japanese.GetValueOrDefault(key)==got))
                table[key]=got;
        return table;
    }
    private static string Key(string s)=>TranslationGlossary.FoldWidth(s).Replace('：',':').ToLowerInvariant();
    private static readonly Regex End=new(
        @"(?<tail> *(?:(?:\.{3}|…) *)?(?:\((?:&[a-zA-Z0-9]|F[0-9]{1,2})\)|（&[a-zA-Z0-9]）)? *(?:\.{3}|…)?(?:\t(?:(?:Ctrl|Alt|Shift)\+){0,3}(?:[a-zA-Z0-9]|F[0-9]{1,2}|Del|Home|End|Enter|Space|Esc|Tab))?)\z",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    // Descend only into static option groups. A dynamic save slot may have
    // exactly the name of a common command. Leave its entire submenu alone.
    internal static bool IsOptionGroup(string key)=>key is "window resolution" or "full screen resolution"
        or "draw thread division number" or "maximum frame rate" or "display speed" or "auto wait time"
        or "troubleshooting" or "表示速度" or "自動的に読み進むウェイト" or "最大フレームレート"
        or "ウィンドウ解像度" or "フルスクリーン解像度" or "トラブルシューティング";
    private static readonly Regex Resolution=new(@"^fixed at ([1-9][0-9]{1,4}) x ([1-9][0-9]{1,4})\z",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    private static readonly Regex Threads=new(@"^([1-9][0-9]{0,2}) threads\z",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    internal static bool Split(string raw,out string key,out string tail)
        =>Split(raw,out key,out tail,out _);

    internal static string Render(string original,IReadOnlyDictionary<string,string> table,string group)
    {
        if(!Split(original,out var key,out var tail,out var args)||!table.TryGetValue(key,out var caption))
            return original;
        if(args!=null)
        {
            if(group!=(key=="@fixed"?"window resolution":"draw thread division number"))return original;
            caption=caption.Replace("{0}",args.Groups[1].Value).Replace("{1}",args.Groups[2].Value);
        }
        return caption.Length+tail.Length<=128?caption+tail:original;
    }
    private static bool Split(string raw,out string key,out string tail,out Match? args)
    {
        args=null;
        key=tail="";
        if(raw.Length is 0 or >128||raw[0]==' '||raw.Count(c=>c=='&')>1)return false;
        var m=End.Match(raw);
        var caption=raw[..m.Index];
        tail=raw[m.Index..];
        int i=caption.IndexOf('&');
        if(i>=0)
        {
            if(i+1==caption.Length||!char.IsAsciiLetterOrDigit(caption[i+1]))return false;
            tail=" (&"+caption[i+1]+")"+tail;
            caption=caption.Remove(i,1);
        }
        if(caption.Length==0||caption.Any(char.IsControl))return false;
        key=Key(caption);
        if(key.StartsWith('@'))return false;
        if(English.ContainsKey(key)||Japanese.ContainsKey(key))return true;
        var dimension=Resolution.Match(key);
        if(dimension.Success){args=dimension;key="@fixed";return true;}
        var count=Threads.Match(key);
        if(count.Success){args=count;key="@threads";return true;}
        return false;
    }
}
