using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal static class RpgLocalizedMigration
{
    internal sealed record Result(Dictionary<string,string> Additions,int Wrapped,int Mapped,int Conflicts);

    internal static IEnumerable<JsonObject> StartupRows(IReadOnlyDictionary<string,string> cache,TranslationGlossaryCache receipts,TranslationWorkspaceStore.Document workspace,IReadOnlySet<string>? skipped,bool exclusions)
    {
        var eligible=cache.Where(p=>RpgLocalizedText.Wrapped(p.Key)&&receipts.Matches(p.Key,p.Value,workspace.Terms)).ToDictionary();
        var overrides=eligible.SelectMany(p=>RpgLocalizedText.LegacyPairs(p.Key,p.Value)).Select(p=>p.Source).Where(workspace.Manual.ContainsKey).ToHashSet(StringComparer.Ordinal);
        foreach(var pair in workspace.Manual)
            if((overrides.Contains(pair.Key)||RpgLocalizedText.Wrapped(pair.Key))&&TranslationWorkspaceStore.Valid(pair.Key,pair.Value,EmbeddedTextSyntax.Rpg))eligible[pair.Key]=pair.Value;
        foreach(var pair in eligible)
            yield return new JsonObject(){["source"]=pair.Key,["text"]=pair.Value,["manual"]=overrides.Contains(pair.Key)};
        if(exclusions)
        {
            var keep=workspace.Terms.Where(p=>p.Key==p.Value).Select(p=>p.Key).Concat(skipped??new HashSet<string>()).Distinct(StringComparer.Ordinal);
            foreach(string source in keep)yield return new JsonObject(){["source"]=source,["keepOriginal"]=true};
        }
    }
    internal static async Task PrimeAsync(JsonElement prepare,IReadOnlyDictionary<string,string> cache,TranslationGlossaryCache receipts,
        TranslationWorkspaceStore.Document workspace,Func<JsonObject,Task<JsonElement>> send,CancellationToken token,IReadOnlySet<string>? skipped=null)
    {
        if(prepare.ValueKind!=JsonValueKind.Object||!prepare.TryGetProperty("localizedShells",out var support)||support.ValueKind!=JsonValueKind.True||
            !prepare.TryGetProperty("epoch",out var generation)||!generation.TryGetInt32(out var epoch))return;
        bool exclusions=prepare.TryGetProperty("lineExclusions",out var flag)&&flag.ValueKind==JsonValueKind.True;
        await SendAsync(epoch,StartupRows(cache,receipts,workspace,skipped,exclusions),send,token);
    }
    internal static string Signature(IEnumerable<JsonObject> rows)
    {
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach(var row in rows)hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(row));
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal static async Task SendAsync(int epoch,IEnumerable<JsonObject> rows,Func<JsonObject,Task<JsonElement>> send,CancellationToken token)
    {
        JsonArray page=[];int bytes=0;
        async Task Flush()
        {
            var result=await send(new(){["op"]="translationLocalizedShells",["epoch"]=epoch,["entries"]=page});
            if(!result.TryGetProperty("epoch",out var remote)||remote.GetInt32()!=epoch)throw new IOException("游戏翻译连接已更换。");
            page=[];bytes=0;
        }
        async Task Add(JsonObject row)
        {
            token.ThrowIfCancellationRequested();
            int length=System.Text.Encoding.UTF8.GetByteCount(row.ToJsonString());
            if(length>58000)return;
            if(page.Count>=128||page.Count>0&&bytes+length>58000)await Flush();
            page.Add(row);bytes+=length;
        }
        foreach(var row in rows)await Add(row);
        if(page.Count>0)await Flush();
    }
    // Different ids can display exactly the same original. Keep every raw pair;
    // only the unqualified display lookup needs a deterministic representative.
    // Prefer an authored key without trailing layout before another spelling.
    internal static Result Plan(IReadOnlyDictionary<string,string> translations,RpgLocalizedText index,Func<string,string,bool>? accepts=null)
    {
        var candidates=new Dictionary<string,string>(StringComparer.Ordinal);
        var conflicts=new HashSet<string>(StringComparer.Ordinal);
        int wrapped=0,mapped=0;
        index.ObserveWrappers(translations.Keys);
        foreach(var pair in translations.Where(p=>RpgLocalizedText.Wrapped(p.Key)).OrderBy(p=>p.Key.Length).ThenBy(p=>p.Key,StringComparer.Ordinal))
        {
            if(!index.HasDataWrapper(pair.Key))continue;
            wrapped++;
            if(accepts is not null&&!accepts(pair.Key,pair.Value))continue;
            var rows=RpgLocalizedText.LegacyPairs(pair.Key,pair.Value).ToArray();
            if(rows.Length==0)continue;
            mapped++;
            foreach(var (source,target) in rows)
            {
                if(translations.ContainsKey(source)||!TranslationWorkspaceStore.Valid(source,target,EmbeddedTextSyntax.Rpg))continue;
                if(candidates.TryGetValue(source,out var old)&&old!=target){conflicts.Add(source);continue;}
                candidates[source]=target;
            }
        }
        return new(candidates,wrapped,mapped,conflicts.Count);
    }
    internal static RpgTranslationCache.Loaded Reuse(string exe,ApiSettings settings,RpgTranslationCache.Loaded loaded)
    {
        if(!loaded.Entries.Keys.Any(RpgLocalizedText.Wrapped))return loaded;
        if(RpgLocalizedText.ForGame(exe) is not {Enabled:true} index)return loaded;
        var workspace=TranslationLibrary.WithPacks(TranslationWorkspaceStore.For(exe,settings).Snapshot(),settings);
        var receipts=TranslationGlossaryCache.Load(loaded.Path,loaded.Receipts);
        var plan=Plan(loaded.Entries,index,(s,t)=>receipts.Matches(s,t,workspace.Terms));
        if(plan.Additions.Count==0)return loaded;
        var result=new Dictionary<string,string>(loaded.Entries,StringComparer.Ordinal);
        foreach(var p in plan.Additions)
        {
            if(workspace.Manual.ContainsKey(p.Key)||!AutomaticTranslationQuality.Displayable(p.Key,p.Value,settings,workspace.Terms,EmbeddedTextSyntax.Rpg))continue;
            result[p.Key]=p.Value;receipts.Accept(p.Key,p.Value,workspace.Terms);
        }
        return loaded with{Entries=result,Receipts=receipts.ForSources(result)};
    }
    internal static Result Migrate(string exe,ApiSettings settings,bool write)
    {
        var local=RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native);
        var prepared=CatalogTranslationPreparation.Merge(exe,settings,local);
        var workspace=TranslationLibrary.WithPacks(TranslationWorkspaceStore.For(exe,settings).Snapshot(),settings);
        var receipts=TranslationGlossaryCache.Load(local.Path,prepared.Receipts);
        if(RpgLocalizedText.ForGame(exe) is not {Enabled:true} index)return new(new(),0,0,0);
        var plan=Plan(prepared.Entries,index,(s,t)=>receipts.Matches(s,t,workspace.Terms));
        var saved=CatalogTranslationPreparation.Read(exe,settings);
        foreach(var p in plan.Additions.ToArray())
            if(workspace.Manual.ContainsKey(p.Key)||saved?.Entries.ContainsKey(p.Key)==true||
                !AutomaticTranslationQuality.Displayable(p.Key,p.Value,settings,workspace.Terms,EmbeddedTextSyntax.Rpg))
                plan.Additions.Remove(p.Key);
        if(write)CatalogTranslationPreparation.AddRecovered(exe,settings,EmbeddedTextSyntax.Rpg,plan.Additions,"沿用语言插件处理前已翻好的整句");
        return plan;
    }
}
