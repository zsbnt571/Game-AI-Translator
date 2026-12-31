using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// Accept two explicit schemas only when the VM references the author tables.
// The common string pool is used as evidence, never as a translation source.
internal static class GameMakerLocaleJson
{
    internal const string Kind="gamemaker-locale-json";
    private static readonly Regex Name=new(@"^(?<name>[a-z]{2,24})_(?<code>[a-z]{2})_language_file\.json$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Key=new(@"^[a-zA-Z0-9_][a-zA-Z0-9_.:/ -]{0,199}$",RegexOptions.CultureInvariant);
    internal static bool Possible(string root)=>Folder(Path.Combine(root,"localizations")) ||
        Folder(Path.Combine(root,"Localization"))&&Regular(Path.Combine(root,"Localization","l10n.json"));
    internal const string Format="GameMaker FORM / JSON";

    internal static bool HasExternalTable(string resource)
    {
        var root=Path.GetDirectoryName(resource)!;
        if(!Possible(root))return false;
        try
        {
            using var input=File.OpenRead(resource);
            var refs=GameMakerLanguageTables.References(input,default).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(refs.Contains("localization/english.json")&&refs.Contains("localization/l10n.json")&&
               Allowed(root,Path.Combine(root,"Localization","english.json"))&&Allowed(root,Path.Combine(root,"Localization","l10n.json")))return true;
            if(!refs.Contains("english_en_language_file.json"))return false;
            var dir=Path.Combine(root,"localizations");
            if(!Folder(dir))return false;
            return Regular(Path.Combine(dir,"english_en_language_file.json"))&&Find(dir,"*.json").Take(65)
                .Any(f=>Name.IsMatch(Path.GetFileName(f))&&refs.Contains(Path.GetFileName(f))&&
                        !Path.GetFileName(f).Equals("english_en_language_file.json",StringComparison.OrdinalIgnoreCase));
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }
    internal static bool Allowed(string root,string path)
    {
        var parent=Path.GetDirectoryName(path)!;
        bool In(string dir)=>string.Equals(parent,Path.Combine(root,dir),StringComparison.OrdinalIgnoreCase);
        var file=Path.GetFileName(path);
        return Folder(parent)&&Regular(path)&&(In("localizations")&&Name.IsMatch(file)||
            In("Localization")&&(file.Equals("english.json",StringComparison.OrdinalIgnoreCase)||file.Equals("l10n.json",StringComparison.OrdinalIgnoreCase)));
    }

    private sealed record Pack(string File,string Hash,string Locale,Dictionary<string,string> Rows);
    internal static void Read(string root,HashSet<string> refs,ScriptOfflineCatalog output,CancellationToken token)
    {
        if(!Possible(root))return;
        bool duplicate=false;
        int budget=24*1024*1024,rows=0;
        var evidence=refs.ToHashSet(StringComparer.OrdinalIgnoreCase);
        JsonDocument Open(string path,out string hash)
        {
            if(!Allowed(root,path))throw new InvalidDataException();
            using var stream=File.OpenRead(path);
            if(stream.Length is <=0 or >10485760||stream.Length>budget)throw new InvalidDataException();
            budget-=(int)stream.Length;
            var bytes=Bytes(stream,stream.Length,10485760);
            hash=Convert.ToHexString(SHA256.HashData(bytes));
            var doc=JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith("\uFEFF"u8)?3:0),new(){MaxDepth=12,CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
            if(doc.RootElement.ValueKind==JsonValueKind.Object)return doc;
            doc.Dispose();throw new InvalidDataException();
        }
        void Add(Dictionary<string,string> entries,string key,JsonElement value)
        {
            token.ThrowIfCancellationRequested();
            if(++rows>160000)throw new InvalidDataException();
            if(!Key.IsMatch(key)||key.Equals("language_name",StringComparison.OrdinalIgnoreCase)||value.ValueKind!=JsonValueKind.String)return;
            // A repeated key has no unique origin. Exclude just that key.
            if(!entries.TryAdd(key,value.GetString()!)){entries[key]="";duplicate=true;}
        }
        void Commit(List<Pack> packs)
        {
            if(duplicate)output.Issue(root,GameMakerGameAdapter.CatalogBoundary);
            var source=packs.SingleOrDefault(p=>p.Locale=="en");
            if(source==null||!packs.Any(p=>p!=source&&p.Rows.Keys.Where(k=>p.Rows[k].Length>0&&source.Rows.GetValueOrDefault(k)?.Length>0).Take(3).Count()==3))return;
            foreach(var pack in packs)
            {
                output.ReadFile(pack.File);
                foreach(var (key,text) in pack.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    if(!source.Rows.TryGetValue(key,out var original)||string.IsNullOrWhiteSpace(original)||!UnityLocaleFiles.Display(text)||!RpgTextCatalog.IsText(text)||!text.Any(char.IsLetter))continue;
                    if(key==text&&key.Contains('_'))continue;
                    output.Add(text,pack.File,"/"+key,pack.Hash,Kind,pack.Locale);
                }
            }
        }
        string one=Path.Combine(root,"localizations");
        if(Folder(one))
        {
            var packs=new List<Pack>();
            foreach(string file in Find(one,"*.json").Take(65))
            {
                string name=Path.GetFileName(file);
                var m=Name.Match(name);
                if(!m.Success||!evidence.Contains(name))continue;
                string code=m.Groups["name"].Value.ToLowerInvariant() switch{
                    "chinesetw"=>"zh-Hant","chinesecn"=>"zh",
                    _=>UnityTextResourceLanguageSelection.Locale(m.Groups["code"].Value)??""
                };
                if(code=="")continue;
                if(packs.Any(p=>p.Locale==code))throw new InvalidDataException();
                using var doc=Open(file,out string hash);
                if(!doc.RootElement.TryGetProperty("language_name",out var title)||title.ValueKind!=JsonValueKind.String)continue;
                var values=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var p in doc.RootElement.EnumerateObject())Add(values,p.Name,p.Value);
                packs.Add(new(file,hash,code,values));
            }
            Commit(packs);
        }
        string folder=Path.Combine(root,"Localization");
        if(!Folder(folder)||!evidence.Contains("Localization/english.json")||!evidence.Contains("Localization/l10n.json"))return;
        var en=Path.Combine(folder,"english.json");var other=Path.Combine(folder,"l10n.json");
        using var original=Open(en,out var enHash);
        using var translations=Open(other,out var trHash);
        if(!original.RootElement.TryGetProperty("strings",out var strings)||strings.ValueKind!=JsonValueKind.Array||
            !translations.RootElement.TryGetProperty("translations",out var cultures)||cultures.ValueKind!=JsonValueKind.Object)return;
        var english=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var row in strings.EnumerateArray())
        {
            if(row.ValueKind==JsonValueKind.Object&&row.TryGetProperty("key",out var key)&&key.ValueKind==JsonValueKind.String&&row.TryGetProperty("text",out var txt))
                Add(english,key.GetString()!,txt);
        }
        List<Pack> local=[new(en,enHash,"en",english)];
        var sets=cultures.EnumerateObject().Where(p=>p.Value.ValueKind==JsonValueKind.Object)
            .GroupBy(p=>UnityTextResourceLanguageSelection.Locale(p.Name));
        foreach(var set in sets)
        {
            if(set.Key is null or "en"||set.Count()!=1)continue;
            var fields=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var p in set.First().Value.EnumerateObject())Add(fields,p.Name,p.Value);
            local.Add(new(other,trHash,set.Key,fields));
        }
        Commit(local);
    }
}
