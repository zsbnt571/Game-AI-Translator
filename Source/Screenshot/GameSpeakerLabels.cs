using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class GameSpeakerLabels
{
    private static readonly Regex Connector=new(@"(?:\s+(?:and|＆|&)\s+|\s*[、＆&]\s*|\s*,\s*)",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal static bool Group(string label)=>label.Length is >2 and <=100 && label.All(c=>char.IsLetterOrDigit(c)||" ,、&＆.'’-".Contains(c))
        && (label.Contains('&')||label.Contains('＆')||label.Contains('、')||label.Contains(" and ",StringComparison.OrdinalIgnoreCase));

    internal static string[] Members(string label,IReadOnlySet<string> known)
    {
        if(!Group(label))return [];
        var names=new List<string>();
        foreach(string piece in Connector.Split(label.Trim())){
            string part=piece.Trim();
            if(known.Contains(part)){names.Add(part);continue;}
            var words=part.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(words.Length>1&&words.All(known.Contains))names.AddRange(words);
            else if(part.Length>0)names.Add(part);
        }
        return names.ToArray();
    }

    // Non-person role labels belong only to an actual speaker widget. They never
    // become terms, sentence substitutions or hints for the translation provider.
    internal static Dictionary<string,string> Roles(TranslationWorkspaceStore store)
    {
        string path=store.FilePath+".speaker-labels.json";
        if(!File.Exists(path)||new FileInfo(path).Length>2*1024*1024)return new(StringComparer.Ordinal);
        var values=CatalogPersistence182.Read<Dictionary<string,System.Text.Json.JsonElement>>(path);
        var doc=store.Snapshot();
        var labels=new Dictionary<string,string>(StringComparer.Ordinal);
        if(values is null)return labels;
        foreach(var (name,value) in values){
            string? text=null;
            if(value.ValueKind==System.Text.Json.JsonValueKind.String)text=value.GetString();
            else if(value.ValueKind==System.Text.Json.JsonValueKind.Object && value.TryGetProperty("text",out var shown)
                && shown.ValueKind==System.Text.Json.JsonValueKind.String){
                bool named=value.TryGetProperty("person",out var person)&&person.ValueKind==System.Text.Json.JsonValueKind.True;
                text=named&&doc.OriginalPeople?name:shown.GetString();
            }
            if(TranslationWorkspaceStore.TermValid(name,text))labels[name]=text!;
        }
        foreach(string label in labels.Keys.ToArray()){
            if(TryLabel(doc,label,out string current)){labels[label]=current;continue;}
            if(!doc.OriginalPeople)continue;
            foreach(var person in doc.LocalizedNames.Where(p=>p.Value.Length>0&&doc.NameKinds.GetValueOrDefault(p.Key)=="人物"
                &&doc.Terms.GetValueOrDefault(p.Key)==p.Key&&TranslationGlossary.Contains(label,p.Key)))
                labels[label]=labels[label].Replace(person.Value,person.Key,StringComparison.Ordinal);
        }
        return labels;
    }

    internal static void Project(TranslationWorkspaceStore.Document doc,Dictionary<string,string> output)
    {
        foreach(string label in doc.NameKinds.Where(p=>p.Value=="人物").Select(p=>p.Key)
            .Concat(doc.RemovedNames.Keys.Where(Group)).Distinct(StringComparer.Ordinal))
            if(!doc.Manual.ContainsKey(label)&&TryLabel(doc,label,out string shown))output[label]=shown;
    }

    internal static bool TryLabel(TranslationWorkspaceStore.Document doc,string source,out string text)
    {
        string label=source.Trim();text="";
        if(label.Length==0||label.Length>200||source.Contains('\n'))return false;
        string? localized=null;
        if(doc.NameKinds.GetValueOrDefault(label)=="人物")
            localized=doc.Terms.GetValueOrDefault(label);
        if(localized==null&&Group(label)){
            var known=doc.Terms.Keys.Where(k=>doc.NameKinds.GetValueOrDefault(k)=="人物").ToHashSet(StringComparer.Ordinal);
            var parts=Members(label,known);
            if(parts.Length<2||!parts.All(known.Contains))return false;
            localized=parts.All(p=>doc.Terms[p]==p)?label:string.Join("、",parts.Select(p=>doc.Terms[p]));
        }
        if(string.IsNullOrWhiteSpace(localized))return false;
        int at=source.IndexOf(label,StringComparison.Ordinal);
        text=source[..at]+localized+source[(at+label.Length)..];return true;
    }
}
