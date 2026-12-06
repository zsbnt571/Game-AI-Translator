using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal static class CatalogVersions182
{
    internal sealed record Row(string File,string Location,string Text,string Kind,string Language);
    internal sealed record Revision(string Id,DateTime At,string Reason,string Engine,bool Complete,string Digest,Row[] Sources,
        Dictionary<string,string> Manual,Dictionary<string,string> Terms,Dictionary<string,TranslationGlossary.TermRule> TermRules,string? Prepared)
    {public Dictionary<string,string> ContextCaches {get;init;}=new();}
    internal sealed record Header(string Id,DateTime At,string Reason,bool Complete,int Sources,string Digest);
    internal sealed record Difference(string State,string File,string Location,string Before,string After);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,object> gates=new(StringComparer.OrdinalIgnoreCase);
    internal static string Root(GameInfo game,ApiSettings settings)=>Path.Combine(TranslationCacheReset.TextRoot(game.ExePath),"catalog-versions-182",CatalogPersistence182.Hash(RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl))));
    internal static Header[] Headers(GameInfo game,ApiSettings settings)
    {
        string root=Root(game,settings);lock(gates.GetOrAdd(root,_=>new()))
        {
            if(!Directory.Exists(root))return [];
            return Directory.EnumerateFiles(root,"*.meta.json").OrderByDescending(Path.GetFileName,StringComparer.Ordinal).Take(24)
                .Select(p=>CatalogPersistence182.Read<Header>(p,16384)).Where(r=>r is not null).Cast<Header>().ToArray();
        }
    }
    internal static Revision Read(GameInfo game,ApiSettings settings,string id)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(id,@"^\d{21}-[a-f0-9]{32}$"))throw new IOException("版本标识无效。");
        return CatalogPersistence182.Read<Revision>(Path.Combine(Root(game,settings),id+".version.json"))??throw new IOException("版本记录不存在，请刷新。");
    }
    internal static Revision[] List(GameInfo game,ApiSettings settings)=>Headers(game,settings).Select(h=>Read(game,settings,h.Id)).ToArray();
    internal static readonly string[] ContextSuffixes=[".dialogue-roles-v2.json",".characters-v1.json",".choice-context-v1.json"];
    internal static string PreparedStamp(string exe,ApiSettings settings)
    {
        string path=CatalogTranslationPreparation.PathFor(exe,settings);
        return CatalogPersistence182.Hash(string.Join("",new[]{""}.Concat(ContextSuffixes).Select(s=>File.Exists(path+s)?s+File.ReadAllText(path+s):"")));
    }
    internal static Revision Capture(GameInfo game,ApiSettings settings,ExperimentalRpgCatalog.Result? catalog,string reason)
    {
        string root=Root(game,settings);lock(gates.GetOrAdd(root,_=>new()))
        {
            var head=Headers(game,settings).FirstOrDefault();var previous=head is null?null:Read(game,settings,head.Id);
            var rows=catalog is null?previous?.Sources??[]:catalog.Entries.Select(e=>new Row(e.File,e.Location,e.Text,e.Kind,e.Language)).Distinct().ToArray();
            var workspace=TranslationWorkspaceStore.For(game.ExePath,settings).Snapshot(true);
            string path=CatalogTranslationPreparation.PathFor(game.ExePath,settings);
            string? CacheText(string file)
            {if(!File.Exists(file))return null;if(new FileInfo(file).Length>64L*1024*1024)throw new IOException("预译缓存超过版本快照上限，当前缓存和既有版本均保留。");return File.ReadAllText(file);}
            string? prepared=CacheText(path);
            var contextCaches=ContextSuffixes.Select(s=>(Suffix:s,Text:CacheText(path+s))).Where(p=>p.Text is not null).ToDictionary(p=>p.Suffix,p=>p.Text!);
            string digest=CatalogPersistence182.Hash(JsonSerializer.Serialize(new{Rows=rows.OrderBy(r=>r.File,StringComparer.Ordinal).ThenBy(r=>r.Location,StringComparer.Ordinal).ThenBy(r=>r.Text,StringComparer.Ordinal),workspace.Manual,workspace.Terms,workspace.TermRules,prepared,contextCaches,Complete=catalog?.Complete??previous?.Complete??false},CatalogPersistence182.Json));
            if(previous?.Digest==digest)return previous;
            string id=DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff")+"-"+Guid.NewGuid().ToString("N");
            var revision=new Revision(id,DateTime.UtcNow,reason,game.Engine,catalog?.Complete??previous?.Complete??false,digest,rows,new(workspace.Manual,StringComparer.Ordinal),new(workspace.Terms,StringComparer.Ordinal),new(workspace.TermRules,StringComparer.Ordinal),prepared){ContextCaches=contextCaches};
            CatalogPersistence182.Write(Path.Combine(root,id+".version.json"),revision);
            CatalogPersistence182.Write(Path.Combine(root,id+".meta.json"),new Header(id,revision.At,reason,revision.Complete,rows.Length,digest));
            // A bounded local history, separate from current translations and the
            // user's exports. Only this feature's own oldest revisions are pruned.
            foreach(string old in Directory.EnumerateFiles(root,"*.meta.json").OrderByDescending(Path.GetFileName,StringComparer.Ordinal).Skip(24))
            {File.Delete(Path.Combine(root,Path.GetFileName(old).Replace(".meta.json",".version.json")));File.Delete(old);}
            return revision;
        }
    }
    internal static Difference[] Compare(Revision before,Revision after)
    {
        string Key(Row r)=>string.Join('\0',r.File,r.Location,r.Kind,r.Language);
        var a=before.Sources.GroupBy(Key).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var b=after.Sources.GroupBy(Key).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var result=new List<Difference>();
        foreach(string key in a.Keys.Union(b.Keys,StringComparer.Ordinal))
        {
            var old=a.GetValueOrDefault(key)??[];var next=b.GetValueOrDefault(key)??[];
            var removed=old.Where(o=>!next.Any(n=>n.Text==o.Text)).ToArray();var added=next.Where(n=>!old.Any(o=>o.Text==n.Text)).ToArray();
            bool located=old.Concat(next).All(r=>r.File!="catalog"&&r.Location!="display");
            if(located&&removed.Length==1&&added.Length==1){result.Add(new("原文变化",added[0].File,added[0].Location,removed[0].Text,added[0].Text));continue;}
            foreach(var r in added)result.Add(new("新增",r.File,r.Location,"",r.Text));
            foreach(var r in removed)result.Add(new(after.Complete?"本次目录不再出现":"本次未读到（扫描未完成）",r.File,r.Location,r.Text,""));
        }
        return result.ToArray();
    }
    internal static async Task RestoreAsync(GameInfo game,ApiSettings settings,Revision revision,long expectedRevision,string expectedPrepared,CancellationToken token=default)
    {
        if(!Headers(game,settings).Any(r=>r.Id==revision.Id&&r.Digest==revision.Digest))throw new IOException("选择的版本已变化，请刷新后重试。");
        // The same gate as preparation prevents an API batch saving over rollback.
        await CatalogTranslationPreparation.Restore182Async(game.ExePath,settings,revision,expectedRevision,expectedPrepared,token);
        Capture(game,settings,null,"回退译文到 "+revision.At.ToLocalTime().ToString("g"));
    }
}
