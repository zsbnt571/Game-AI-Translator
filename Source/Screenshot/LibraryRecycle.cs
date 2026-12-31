using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenshotTranslationUiTester;

[Flags]
internal enum DataPart
{
    None=0, Text=1, Art=2, Options=4, Notes=8, Media=16, Card=32,
    All=Text|Art|Options|Notes|Media|Card
}
internal sealed record ErasePlan(DataPart Parts,string Signature,long Bytes);

internal sealed partial class RecentGameStore
{
    // The card and its cleanup request are saved in one atomic library commit.
    // Until the second confirmation, no payload is ever moved or deleted.
    internal void RemoveFromLibrary(string id)=>RemoveFromLibrary([id]);
    internal void RemoveFromLibrary(IEnumerable<string> ids)
        =>Recycle(ids.ToHashSet(),null);

    internal string Recycle(HashSet<string> ids,Dictionary<string,ErasePlan>? plans)
    {
        lock(gate)
        {
            var batch="trash-"+Guid.NewGuid().ToString("N");
            var selected=games.Where(g=>ids.Contains(g.Id)).ToArray();
            var prior=imports.Removed.Where(x=>ids.Contains(x.Game.Id)).ToArray();
            var known=selected.Concat(prior.Select(x=>x.Game)).ToArray();
            if(known.Length==0)return "";
            if(known.Select(g=>g.Id).Distinct().Count()!=ids.Count||known.Length!=ids.Count||
                plans==null&&prior.Length>0||plans!=null&&!ids.SetEquals(plans.Keys))
                throw new IOException("游戏库已有更新，请刷新后再保存。");
            var records=known.Select(g=>new RemovedImport(g,batch,plans?.GetValueOrDefault(g.Id))).ToArray();
            Commit(games.Where(g=>!ids.Contains(g.Id)).ToList(),nextImports:imports with{
                Removed=[..imports.Removed.Where(x=>!ids.Contains(x.Game.Id)),..records],
                NewCards=imports.NewCards.Where(c=>!ids.Contains(c.Id)).ToArray()
            });
            foreach(var id in ids)identityVersions[id]=identityVersions.GetValueOrDefault(id)+1;
            Changed?.Invoke();return batch;
        }
    }

    internal int UndoRemoval(string operation)
    {
        lock(gate)
        {
            if(string.IsNullOrEmpty(operation))return 0;
            return RestoreBatch(imports.Removed.Where(x=>x.Operation==operation).Select(x=>x.Game.Id));
        }
    }

    // Old, manually unregistered cards can be recovered only with an exact
    // index + card identity. Never match a title or an EXE filename alone.
    internal RecentGame[] HistoricalCards()
    {
        lock(gate)
        {
            var known=games.Select(g=>g.Id).Concat(imports.Removed.Select(x=>x.Game.Id)).ToHashSet();
            return FusionGameFolders.Historical(known).Where(g=>ValidImageName(g.Id,g.Icon,false)&&
                ValidImageName(g.Id,g.Cover,true)).ToArray();
        }
    }

    internal int RestoreHistorical(IEnumerable<string> ids)
    {
        lock(gate)
        {
            var wanted=ids.ToHashSet();
            var restore=HistoricalCards().Where(g=>wanted.Contains(g.Id)).ToArray();
            if(restore.Length==0)return 0;
            if(restore.Length!=wanted.Count||restore.Any(g=>Find(g.ExePath)!=null||
                imports.Removed.Any(r=>SamePath(g.ExePath,r.Game.ExePath)))||
                restore.Select(g=>g.ExePath).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=restore.Length)
                throw new IOException("该程序已属于另一个游戏记录，请选择本游戏的程序；两份笔记均已保留。");
            Commit([..games,..restore.Select(g=>g with {Saved=true,SavedAt=g.SavedAt??DateTimeOffset.UtcNow})]);
            Changed?.Invoke();return restore.Length;
        }
    }

    private RecentGame? PriorCard(string path)
    {
        var match=imports.Removed.Where(x=>SamePath(x.Game.ExePath,path)).Select(x=>x.Game).ToArray();
        if(match.Length==0&&FusionGameFolders.Enabled)match=HistoricalCards().Where(g=>SamePath(g.ExePath,path)).ToArray();
        if(match.Length>1||match.Length==1&&games.Any(g=>g.Id==match[0].Id))
            throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
        return match.FirstOrDefault();
    }

    internal void CheckSnapshot()
    {
        if(!Writable||File.Exists(file)!=(loadedDocument!=null)||loadedDocument!=null&&AtomicDataRead.Text(file)!=loadedDocument)
            throw new IOException("游戏库已有更新，请刷新后再保存。");
    }

    internal void FinalizeCleanup(RemovedImport removed,FusionConfiguration config,LibraryMetadata metadata,Func<RecentGame,bool> available)
    {
        lock(gate)
        {
            using var writer=new Mutex(false,@"Local\Fusion.GameLibrary."+CatalogPersistence182.Hash(Path.GetFullPath(file).ToUpperInvariant()));
            bool acquired;
            try { acquired=writer.WaitOne(350); } catch(AbandonedMutexException) { acquired=true; }
            if(!acquired)throw new IOException("另一进程正在保存游戏库，请稍后重试。");
            try { FinalizeUnderLock(removed,config,metadata,available); }
            finally { writer.ReleaseMutex(); }
        }
    }

    private void FinalizeUnderLock(RemovedImport removed,FusionConfiguration config,LibraryMetadata metadata,Func<RecentGame,bool> available)
    {
            CheckSnapshot();
            var card=removed.Game;
            if(removed.Plan is not {} plan || !imports.Removed.Any(x=>ReferenceEquals(x,removed)) ||
                games.Any(g=>g.Id==card.Id)||!available(card))
                throw new IOException("游戏库已有更新，请刷新后再保存。");
            var id=card.Id;
            bool complete=plan.Parts==DataPart.All;
            var keep=(plan.Parts&DataPart.Art)==0?card:card with {
                Icon=null,Cover=null,IconManual=false,CoverManual=false,IconStamp=null,CoverFrame=null,
                IconPreference=null,CoverPreference=null,IconSourceUrl=null,CoverSourceUrl=null,
                IconOrigin="automatic",CoverOrigin="automatic",ArtworkVersion=0};
            var rest=imports.Removed.Where(r=>r.Game.Id!=id).ToList();
            if(!complete)rest.Add(new RemovedImport(keep,removed.Operation));
            FusionGameFolders.Erase(this,card,plan,config,metadata,()=>
            {
                Commit(games,nextImports:imports with{Removed=rest.ToArray()});
            });
            Changed?.Invoke();
    }
}

internal static partial class FusionGameFolders
{
    internal static RecentGame[] Historical(HashSet<string> registered)
    {
        var view=Active;
        if(view==null)return [];
        var rows=new List<RecentGame>();
        foreach(var (id,name) in view.Index.Homes)
        {
            if(registered.Contains(id))continue;
            try
            {
                var path=At(view.Index,id);
                if(!SameOwner(path,id))continue;
                var game=JsonSerializer.Deserialize<RecentGame>(AtomicDataRead.SnapshotText(Path.Combine(path,"game.json")));
                if(game!=null&&game.Id==id&&!string.IsNullOrWhiteSpace(game.Name)&&
                   Path.IsPathFullyQualified(game.ExePath)&&game.ExePath.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                    rows.Add(game);
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidDataException)
            { AppLog.Write("game-folders","Unreadable historical card",e); }
        }
        return rows.ToArray();
    }
}

