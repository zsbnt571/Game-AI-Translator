using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal static class TranslationReviewHistory
{
    internal sealed record Line(string Source,string? Before,string? After,string? ManualBefore=null,string? ManualAfter=null,string? Reason=null);
    internal sealed record NameValue(string? Text,string? Kind,string? Localized,bool Keep,string? Scope=null,string? Origin=null,string? Removed=null);
    internal sealed record Entry(string Id,DateTime At,string Action,Line[] Lines)
    {
        public Dictionary<string,string[]>? AliasesBefore {get;init;}
        public Dictionary<string,string[]>? AliasesAfter {get;init;}
        public bool Runtime {get;init;}
        public string? NameCache {get;init;}
        public bool Prepared {get;init;}
        public bool? SwitchBefore {get;init;}
        public bool? SwitchAfter {get;init;}
        public Dictionary<string,NameValue>? NamesBefore {get;init;}
        public Dictionary<string,NameValue>? NamesAfter {get;init;}
    }
    internal static bool WithinAutomaticLimit(TranslationWorkspaceStore store,string action,IEnumerable<string> proposed)
    {
        string[] keys=proposed.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if(keys.Length<=50)return true;
        string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(action+"\\0"+string.Join("\\0",keys))));
        string folder=Path.Combine(Path.GetDirectoryName(store.FilePath)!,"review-pending",Path.GetFileNameWithoutExtension(store.FilePath));
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,digest+".json");
        if(!File.Exists(path))TranslationStorage.WriteJson(path,new {Action=action,At=DateTime.UtcNow,Count=keys.Length,Sources=keys});
        return false;
    }
    internal static string Folder(TranslationWorkspaceStore store)=>Path.Combine(Path.GetDirectoryName(store.FilePath)!,"review-history",Path.GetFileNameWithoutExtension(store.FilePath));
    internal static void Write(TranslationWorkspaceStore store,Entry entry)
    {
        var folder=Folder(store);Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,entry.Id+".json");if(!File.Exists(path))TranslationStorage.WriteJson(path,entry);
    }
    internal static Entry[] Read(TranslationWorkspaceStore store)
    {
        string folder=Folder(store);
        return Directory.Exists(folder)?Directory.EnumerateFiles(folder,"*.json").Select(p=>JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(p))??throw new IOException("修改记录无法读取。")).OrderByDescending(x=>x.At).ToArray():[];
    }
    internal static void SaveRuntime(TranslationWorkspaceStore store,string path,Dictionary<string,string> snapshot)
    {
        var previous=File.Exists(path)?JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(path)):null;
        var changed=previous==null?[]:snapshot.Where(p=>previous.TryGetValue(p.Key,out var value)&&value!=p.Value)
            .Select(p=>new Line(p.Key,previous[p.Key],p.Value,previous[p.Key],null)).ToArray();
        string pending=path+".pending-edit.json";
        if(File.Exists(pending))
        {
            var waiting=JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(pending))!;
            if(previous!=null&&waiting.Lines.All(l=>previous.GetValueOrDefault(l.Source)==l.After))Write(store,waiting);
            File.Delete(pending);
        }
        var entry=changed.Length>0?New("整句重译",changed) with{Runtime=true}:null;
        if(entry!=null)TranslationStorage.WriteJson(pending,entry);
        TranslationStorage.WriteJson(path,snapshot);
        if(entry!=null){Write(store,entry);File.Delete(pending);}
    }
    internal static Entry New(string reason,Line[] lines)=>new(Guid.NewGuid().ToString("N"),DateTime.UtcNow,reason,lines);
}
