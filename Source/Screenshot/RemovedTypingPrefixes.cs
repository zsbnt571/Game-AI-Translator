using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A per-cache journal is committed before changing the runtime dictionary.
// Reapplying its projection also handles interrupted moves and stale session saves.
internal static class RemovedTypingPrefixes
{
    internal sealed record Journal(Dictionary<string,string> Entries,bool Restored=false,Dictionary<string,string>? Kept=null);
    // The potentially large review index is read only by the background reviewer.
    private sealed record Review(long Modified,long Bytes,Dictionary<string,string> Fingerprints);
    private static string ReviewPath(string path,bool partial)=>path+(partial?".prefix-review-partial-v3.json":".prefix-review-v3.json");
    private static string Fingerprint(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static Journal? Current(string path)
    {
        var journal=Read(path);
        return journal is {Restored:true}?new Journal(new(StringComparer.Ordinal),Kept:journal.Entries):journal;
    }
    private static readonly DateTime FirstAffectedBuild=new(2026,12,2,11,8,47,DateTimeKind.Utc);
    private static string JournalPath(string path)=>path+".removed-prefixes-v1.json";
    private static Journal? Read(string path)=>CatalogPersistence182.Read<Journal>(JournalPath(path));
    internal static string[] Paths(string exe,ApiSettings settings,TranslationCacheScope scope)
    {
        string root=TranslationCacheReset.DirectoryFor(exe,scope);
        string stem=RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl));
        return new[]{stem+".json",stem+".display.json"}.Select(file=>{
            string path=Path.Combine(root,file);
            return File.Exists(path+".recovered.json")?path+".recovered.json":path;
        }).ToArray();
    }
    internal static Dictionary<string,string> Select(Dictionary<string,string> runtime,HashSet<string> authored,
        HashSet<string> protectedSources,DateTime modified,IEnumerable<string>? candidates=null)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        // A file predating 1.1.246 cannot contain a later write. Runtime dictionaries
        // have no per-row dates; a later file date alone does not date any individual row.
        if(modified<FirstAffectedBuild)return result;
        var sources=authored.Concat(runtime.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        foreach(string key in candidates??runtime.Keys)
        {
            int i=Array.BinarySearch(sources,key,StringComparer.Ordinal);
            if(i<0||i+1>=sources.Length)continue;
            if(key.Length!=0&&!protectedSources.Contains(key)&&!authored.Contains(key)&&
                sources[i+1].StartsWith(key,StringComparison.Ordinal)&&runtime.TryGetValue(key,out var value))result[key]=value;
        }
        return result;
    }
    private static void Locked(string path,Action action)
    {
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\FusionR1.TranslationStorage."+id);
        bool held=false;
        try
        {
            try{held=mutex.WaitOne(TimeSpan.FromSeconds(5));}catch(AbandonedMutexException){held=true;}
            if(!held)throw new IOException("Translation cache is busy.");
            action();
        }
        finally{if(held)mutex.ReleaseMutex();}
    }
    internal static int Inspect(string path,HashSet<string> authored,HashSet<string> protectedSources,bool partial=false)
    {
        if(!File.Exists(path)||authored.Count==0)return 0;
        int checkedRows=0;
        Locked(path,()=>{
            var info=new FileInfo(path);
            var old=CatalogPersistence182.Read<Review>(ReviewPath(path,partial));
            if(old?.Modified==info.LastWriteTimeUtc.Ticks&&old.Bytes==info.Length)return;
            var current=RpgTranslationCache.Read(path);
            if(current is null)return;
            var journal=Current(path)??new(new(StringComparer.Ordinal));
            var stamps=current.ToDictionary(p=>p.Key,p=>Fingerprint(p.Value),StringComparer.Ordinal);
            var added=stamps.Where(p=>old?.Fingerprints.GetValueOrDefault(p.Key)!=p.Value).Select(p=>p.Key).ToArray();
            checkedRows=added.Length;
            var protect=new HashSet<string>(protectedSources,StringComparer.Ordinal);
            if(journal.Kept is not null)protect.UnionWith(journal.Kept.Keys);
            // With an incomplete catalogue, absence is not proof. Only archive
            // line-wrapped fragments ending inside an authored word. Never remove
            // a prepared, manually corrected, or previously restored literal.
            Dictionary<string,string> removed=partial||added.Length==0?new(StringComparer.Ordinal):Select(current,authored,protect,info.LastWriteTimeUtc,added);
            if(info.LastWriteTimeUtc>=FirstAffectedBuild&&added.Length>0)
            {
                var lines=authored.Order(StringComparer.Ordinal).ToArray();
                foreach(string raw in added)
                {
                    string key=DisplayBoundaryAliases.Key(raw);
                    if(raw==key||!key.Contains('\n')||protect.Contains(raw)||protect.Contains(key)||authored.Contains(raw))continue;
                    int index=Array.BinarySearch(lines,key,StringComparer.Ordinal);
                    if(index<0&&~index<lines.Length&&DisplayDecorationIndex.CutWord(key,lines[~index]))removed[raw]=current[raw];
                }
            }
            foreach(var pair in removed)journal.Entries[pair.Key]=pair.Value;
            if(removed.Count!=0)CatalogPersistence182.Write(JournalPath(path),journal);
            if(Apply(journal,current)||removed.Count!=0){
                TranslationStorage.WriteJson(path,current);info.Refresh();
                stamps=current.ToDictionary(p=>p.Key,p=>Fingerprint(p.Value),StringComparer.Ordinal);
            }
            CatalogPersistence182.Write(ReviewPath(path,partial),new Review(info.LastWriteTimeUtc.Ticks,info.Length,stamps));
        });
        return checkedRows;
    }
    internal static RpgTranslationCache.Loaded Project(RpgTranslationCache.Loaded loaded)
    {
        var journal=Current(loaded.Path);
        if(journal is not null)Apply(journal,loaded.Entries);
        return loaded;
    }
    private static bool Apply(Journal journal,Dictionary<string,string> entries)
    {
        bool changed=false;
        if(journal.Kept is not null)
            foreach(var pair in journal.Kept)changed|=entries.TryAdd(pair.Key,pair.Value);
        foreach(var pair in journal.Entries)
            if(entries.GetValueOrDefault(pair.Key)==pair.Value)changed|=entries.Remove(pair.Key);
        return changed;
    }
    internal static void Save(string path,Dictionary<string,string> entries,Action write)
    {
        Locked(path,()=>{if(Current(path) is {} journal)Apply(journal,entries);write();});
    }
    internal static bool NeedsInspection(string path)=>File.Exists(path);
    internal static IReadOnlyDictionary<string,string>? Archived(string path,bool restored)=>
        Current(path) is {} journal?(restored?journal.Kept:journal.Entries):null;
    internal static int Count(IEnumerable<string> paths)=>paths.Sum(path=>Current(path) is {} j?j.Entries.Count:0);
    internal static void Restore(IEnumerable<string> paths)
    {
        foreach(string path in paths)Locked(path,()=>{
            var journal=Current(path);
            if(journal is null||journal.Entries.Count==0)return;
            var values=File.Exists(path)?RpgTranslationCache.Read(path)??throw new IOException("Cannot read translation cache."):new(StringComparer.Ordinal);
            // The restored journal supplies missing values even if the second write fails.
            var kept=journal.Kept??new(StringComparer.Ordinal);
            foreach(var pair in journal.Entries)kept[pair.Key]=pair.Value;
            var restored=new Journal(new(StringComparer.Ordinal),Kept:kept);
            CatalogPersistence182.Write(JournalPath(path),restored);
            Apply(restored,values);TranslationStorage.WriteJson(path,values);
        });
    }
}