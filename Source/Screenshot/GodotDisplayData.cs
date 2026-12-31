using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class GodotDisplayData
{
    private static readonly Regex DisplayField=new(@"(?:^|_)(?:title|description|desc|caption|dialogue|message|summary|label|tooltip|text|dialog|prompt|question|choice|hint|objective|instruction|response|reply|subtitle)$|^(?:name|(?:full|display|character|speaker|player|npc|item|object|location|stage|level|quest|enemy|skill|contact)_name)$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal static bool Field(string key)
    {
        string normalized=Regex.Replace(key,@"(?<=[a-z])(?=[A-Z])","_").ToLowerInvariant();
        return normalized.Length<=80 && normalized is not ("resource_name" or "node_name" or "class_name" or "file_name" or "animation_name" or "script_name" or "property_name" or "method_name" or "signal_name")
            && !normalized.Contains('/') && DisplayField.IsMatch(normalized);
    }
    internal static bool NamedValue(string key,string s)
    {
        // Engine identifiers in custom name/label fields commonly mirror node
        // or animation names. Keep typed text/description properties unchanged.
        if(!Value(s))return false;
        return !Regex.IsMatch(key,@"(?:name|label)$",RegexOptions.IgnoreCase)
            || !Regex.IsMatch(s,@"^(?=[A-Za-z0-9]+$)(?:[A-Za-z0-9]*[a-z][A-Z]|[A-Za-z]+[0-9]+$)");
    }
    internal static bool Value(string s)=>s.Length is >=2 and <=6000 && GodotBinaryCatalog.DisplayValue(s) &&
        !GameResourcePath.IsFile(s.Replace(" ","",StringComparison.Ordinal)) && !s.Contains("://",StringComparison.Ordinal) && !s.Contains('\\') &&
        !Regex.IsMatch(s,@"^(?:\S+/\S+|#[0-9a-fA-F]{3,8}|[A-Za-z_][\w.:]*\([^)]*\))$");
    internal sealed record Branch(string Locale,string Family);
    private static readonly HashSet<string> languageCodes=System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .SelectMany(c=>new[]{c.TwoLetterISOLanguageName,c.ThreeLetterISOLanguageName}).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static string Code(string name)
    {
        if(!Regex.IsMatch(name,@"^[a-zA-Z]{2,3}(?:[-_](?:[a-zA-Z]{2}|[a-zA-Z]{4}|[0-9]{3})){0,2}$")||
            !languageCodes.Contains(name.Split('-','_')[0]))return "";
        return ScriptOfflineCatalog.Locale(name);
    }
    internal static Dictionary<string,Branch> LanguageBranches(IEnumerable<string> files)
    {
        var candidates=new List<(string File,string Group,string Family,string Locale)>();
        foreach(string file in files.Where(p=>p.EndsWith(".json",StringComparison.OrdinalIgnoreCase))){
            string[] parts=file.Replace('\\','/').Split('/');
            for(int i=0;i<parts.Length-1;i++){
                string locale=Code(parts[i]);if(locale.Length==0)continue;
                string group=string.Join("/",parts.Take(i))+"/{locale}/";
                candidates.Add((file,group,group+string.Join("/",parts.Skip(i+1)),locale));
            }
            string stem=Path.GetFileNameWithoutExtension(parts[^1]);
            for(int pos=-1;pos<stem.Length;pos++){
                if(pos>=0&&stem[pos] is not ('.' or '_' or '-'))continue;
                string locale=Code(stem[(pos+1)..]);if(locale.Length==0)continue;
                string family=string.Join("/",parts.SkipLast(1))+"/"+stem[..(pos+1)]+"{locale}.json";
                candidates.Add((file,family,family,locale));break;
            }
        }
        var result=new Dictionary<string,Branch>(StringComparer.Ordinal);
        foreach(var family in candidates.GroupBy(c=>c.Group,StringComparer.Ordinal)){
            if(family.Select(c=>c.Locale).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count()<2)continue;
            foreach(var item in family)result[item.File]=new(item.Locale,item.Family);
        }
        return result;
    }
    internal static void ReadJson(byte[] bytes,string file,string digest,ScriptOfflineCatalog catalog,CancellationToken token,Branch? branch=null)
    {
        using var doc=GodotDialogueJson.Parse(bytes,token);
        if(doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.EnumerateObject().Any(p=>p.Name is "$schema" or "configurePresets" or "file_format_version" or "skeleton" or "bones" or "animations"))return;
        var segments=file.Replace('\\','/').Split('/');
        bool saveFolder=segments.SkipLast(1).Any(part=>Regex.IsMatch(part,@"^(?:(?:bundled|default|sample|auto|quick)[_ -]?)?save(?:s|games?)?$",RegexOptions.IgnoreCase));
        if(saveFolder&&doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.EnumerateObject()
            .Any(p=>Regex.IsMatch(p.Name,@"^(?:game|player|world)[_ -]?state$|^save[_ -]?(?:data|version|slot)$",RegexOptions.IgnoreCase)))return;
        string locale=branch?.Locale??"";
        for(int i=0;i+1<segments.Length;i++)
            if(segments[i] is "locales" or "translations" or "tl" or "i18n" or "locale")
                locale=ScriptOfflineCatalog.Locale(segments[i+1].Split('.')[0]);
        // Some exporters place parallel locale dictionaries in a single file.
        // A shared string key across real locale codes is required. Do not
        // fall through to the unlocalized pass for other language siblings.
        if(branch==null && locale.Length==0 && doc.RootElement.ValueKind==JsonValueKind.Object)
        {
            var tables=doc.RootElement.EnumerateObject().Take(65).ToArray();
            if(tables.Length is >=2 and <=64 && tables.All(p=>p.Value.ValueKind==JsonValueKind.Object))
            {
                var languages=tables.Select(t=>(Table:t,Lang:Code(t.Name))).Where(t=>t.Lang.Length>0)
                    .GroupBy(t=>t.Lang,StringComparer.OrdinalIgnoreCase)
                    .SelectMany(group=>group.Count()==1?group:group.Where(t=>t.Table.Name.Equals(t.Lang,StringComparison.OrdinalIgnoreCase))).ToArray();
                if(languages.Length>=2 && languages.Select(t=>t.Lang).Distinct(StringComparer.OrdinalIgnoreCase).Count()==languages.Length)
                {
                    var keys=new Dictionary<string,string?>(StringComparer.Ordinal);
                    int visited=0;
                    foreach(var (table,lang) in languages)
                    foreach(var pair in table.Value.EnumerateObject())
                    {
                        if((++visited&255)==0)token.ThrowIfCancellationRequested();
                        if(visited>100000){catalog.Issue(file,"超过本次资源读取上限。");return;}
                        if(pair.Value.ValueKind!=JsonValueKind.String||pair.Name.Length>256)continue;
                        if(!keys.TryAdd(pair.Name,lang)&&keys[pair.Name]!=lang)keys[pair.Name]=null;
                    }
                    if(keys.Values.Contains(null))
                    {
                        foreach(var (table,lang) in languages)
                        foreach(var pair in table.Value.EnumerateObject())
                        {
                            token.ThrowIfCancellationRequested();
                            if(pair.Value.ValueKind!=JsonValueKind.String||pair.Name.Length>256||
                               pair.Value.GetString() is not {} text||!Value(text))continue;
                            string id=pair.Name.Replace("~","~0").Replace("/","~1");
                            catalog.Add(text,file,"/"+table.Name+"/"+id,digest,"godot-json",lang);
                            catalog.Localized(lang,file+"#/"+id,text);
                        }
                        return;
                    }
                }
            }
        }
        int remaining=100000;
        void Walk(JsonElement element,string location,bool field)
        {
            if(--remaining<0)return;
            if((remaining&127)==0)token.ThrowIfCancellationRequested();
            if(element.ValueKind==JsonValueKind.String)
            {
                if(field&&element.GetString() is {} text&&Value(text)){
                    catalog.Add(text,file,location,digest,"godot-json",locale);
                    if(branch!=null)catalog.Localized(locale,branch.Family+"#"+location,text);
                }
                return;
            }
            if(element.ValueKind==JsonValueKind.Array)
            {
                int i=0;foreach(var item in element.EnumerateArray()){if(remaining<=0)break;Walk(item,location+"["+(i++)+"]",field);}
            }
            if(element.ValueKind!=JsonValueKind.Object)return;
            // A dictionary of descriptions has human-readable sentences as its values.
            // Mixed configuration objects require an explicit display field.
            var properties=element.EnumerateObject();
            bool dictionary=properties.Take(2).Count()==2&&properties.All(p=>p.Value.ValueKind==JsonValueKind.String&&
                p.Value.GetString() is {} s&&Value(s)&&s.Length>=8&&Regex.IsMatch(s,@"[\p{L}][.!?。！？]\s*$"));
            bool spoken=element.TryGetProperty("speech",out var speech)&&speech.ValueKind is JsonValueKind.Array or JsonValueKind.String &&
                (element.TryGetProperty("charswitch",out _)||element.TryGetProperty("speaker",out _)||element.TryGetProperty("optionsjump",out _));
            foreach(var p in element.EnumerateObject())
            {
                if(remaining<=0)break;
                bool named=p.Name.Equals("name",StringComparison.OrdinalIgnoreCase);
                bool hasContent=!named||properties.Any(sibling=>sibling.Name!=p.Name&&Field(sibling.Name));
                Walk(p.Value,location+"/"+p.Name.Replace("~","~0").Replace("/","~1"),(Field(p.Name)&&hasContent)||dictionary||spoken&&p.Name is ("speech" or "options" or "nameoverride"));
            }
        }
        Walk(doc.RootElement,"$",false);
    }
}
