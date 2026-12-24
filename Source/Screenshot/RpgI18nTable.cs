using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// DisplayI18NTexts refers to array positions, not to event identifiers.
// Resolve the exact language columns declared by the active plugin and fail
// closed on ambiguous ids. Never enqueue plugin keys or execute plugin scripts.
internal sealed class RpgI18nTable
{
    private static readonly Regex Reference=new(@"[\\\x1b]I18N\[([0-9]+)\]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private readonly Dictionary<string,Dictionary<int,string>> columns=new(StringComparer.Ordinal);
    internal string[] Locales {get;}
    private RpgI18nTable(string[] locales)
    {
        Locales=locales;
        foreach(string locale in locales)columns.Add(locale,new());
    }
    internal static bool Referenced(string s)=>s.Contains("I18N[",StringComparison.OrdinalIgnoreCase)&&Reference.IsMatch(s);
    internal static RpgI18nTable? Load(string declared,string json,CancellationToken token)
    {
        using var names=JsonDocument.Parse(declared);
        if(names.RootElement.ValueKind!=JsonValueKind.Array||names.RootElement.GetArrayLength() is <1 or >64)return null;
        string[] keys=names.RootElement.EnumerateArray().Select(k=>k.ValueKind==JsonValueKind.String?k.GetString()!:"").ToArray();
        if(keys.Any(k=>!Regex.IsMatch(k,@"^[a-zA-Z]{2,3}(?:[_-][a-zA-Z0-9]{2,8})*$")))return null;
        string[] locales=keys.Select(GameNativeLocalization.Locale).ToArray();
        if(locales.Any(x=>x is "" or "und-declared")||locales.Distinct().Count()!=keys.Length)return null;
        var result=new RpgI18nTable(locales);
        using var table=JsonDocument.Parse(json);
        if(table.RootElement.ValueKind!=JsonValueKind.Array||table.RootElement.GetArrayLength()>100000)return null;
        int position=0;
        foreach(var row in table.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            int index=position++;
            if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("id",out var id)||
                id.ValueKind!=JsonValueKind.Number||!id.TryGetInt32(out int actual)||actual!=index)continue;
            for(int i=0;i<keys.Length;i++)
            {
                if(!row.TryGetProperty(keys[i],out var cell)||cell.ValueKind!=JsonValueKind.String)continue;
                string value=cell.GetString()!;
                if(value.Length is 0 or >6000||Referenced(value)||value=="temp"+index)continue;
                result.columns[locales[i]][index]=value;
            }
        }
        return result;
    }

    internal string? Expand(string source,string locale)
    {
        if(!columns.TryGetValue(locale,out var column))return null;
        var text=new StringBuilder();
        int offset=0;
        foreach(Match m in Reference.Matches(source))
        {
            if(!int.TryParse(m.Groups[1].Value,out int index)||!column.TryGetValue(index,out string? cell)
                ||text.Length+m.Index-offset+cell.Length>6000)return null;
            text.Append(source,offset,m.Index-offset).Append(cell);
            offset=m.Index+m.Length;
        }
        string value=RpgLocalizedText.Boundary(text.Append(source,offset,source.Length-offset).ToString());
        return RpgTextCatalog.IsText(value)?value:null;
    }
}
