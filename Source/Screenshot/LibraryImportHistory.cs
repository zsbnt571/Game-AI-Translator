using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal sealed record ImportIdentity(string Id,string Exe);
internal sealed record RemovedImport(RecentGame Game,string Operation,ErasePlan? Plan=null);
internal sealed record ImportHistory(string Batch,ImportIdentity[] NewCards,ImportSidecar[] Filtered,
    RemovedImport[] Removed,ImportSidecar[] Alternates)
{
    internal static readonly ImportHistory Empty=new("",[],[],[],[]);
}
internal sealed record ImportCandidate(RecentGame Game,ImportSidecar Sidecar,string Batch);
internal sealed partial class RecentGameStore
{
    private ImportHistory imports=ImportHistory.Empty;
    internal ImportHistory Imports {get{lock(gate)return imports;}}
    // Alternate launchers share the main card. Recheck the evidence after
    // a folder update, and always let an explicit hand import win.
    internal RecentGame? AlternateOwner(string path)
    {
        if(Find(path)!=null)return null;
        var row=Imports.Alternates.FirstOrDefault(x=>SamePath(x.Exe,path));
        if(row==null||!row.Alternate||Find(row.Main) is not {Saved:true} owner)return null;
        var paths=SnapshotAll().Where(g=>g.Saved).Select(g=>g.ExePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        paths.Add(path);
        return ImportStructure.Identify(path,paths)==row?owner:null;
    }
    internal RecentGame? AddImport(string name,string path,bool explicitFile)
    {
        lock(gate)
        {
            path=Normalize(path);
            var existing=Find(path);
            if(existing!=null)
            {
                if(explicitFile&&imports.NewCards.Any(x=>x.Id==existing.Id))
                    Commit(games,nextImports:imports with{NewCards=imports.NewCards.Where(x=>x.Id!=existing.Id).ToArray()});
                return null;
            }
            if(!File.Exists(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||LibraryImport.IsMacMetadata(path))
                throw new IOException(UiLanguage.Text("请选择游戏 EXE 文件。"));
            if(games.Count>=10000)throw new InvalidOperationException("游戏身份记录已达安全上限，原有记录仍保留。");
            var previous=PriorCard(path);
            var game=previous!=null?previous with{Saved=true,SavedAt=previous.SavedAt??DateTimeOffset.UtcNow}:new RecentGame(Guid.NewGuid().ToString("N"),name,path,default,Saved:true,SavedAt:DateTimeOffset.UtcNow);
            if(games.Any(g=>g.Id==game.Id))throw new IOException("游戏库已有更新，请刷新后再保存。");
            var history=imports with{Removed=imports.Removed.Where(x=>x.Game.Id!=game.Id).ToArray(),
                Filtered=imports.Filtered.Where(x=>!SamePath(x.Exe,path)).ToArray(),
                Alternates=imports.Alternates.Where(x=>!SamePath(x.Exe,path)).ToArray()};
            Commit([..games,game],nextImports:history);
            Changed?.Invoke();
            return game;
        }
    }
    private static bool SamePath(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    internal void FinishBatch(List<RecentGame> created,ImportSidecar[] sidecars)
    {
        lock(gate)
        {
            var cards=created.Where(x=>Find(x.ExePath)?.Id==x.Id).Select(x=>new ImportIdentity(x.Id,x.ExePath)).ToArray();
            var filtered=sidecars.Where(x=>Find(x.Exe)==null&&Find(x.Main)!=null).ToArray();
            var alt=filtered.Where(x=>x.Alternate).Concat(imports.Alternates)
                .Where(x=>Find(x.Main)!=null&&Find(x.Exe)==null)
                .DistinctBy(x=>x.Exe,StringComparer.OrdinalIgnoreCase).ToArray();
            Commit(games,nextImports:new(Guid.NewGuid().ToString("N"),cards,filtered,imports.Removed,alt));
        }
    }
    internal ImportCandidate[] PreviewCleanup(Func<RecentGame,bool> available)
    {
        if(!Writable)return [];
        var batch=Imports;
        var all=SnapshotAll().Where(x=>x.Saved).ToDictionary(g=>g.ExePath,StringComparer.OrdinalIgnoreCase);
        var paths=all.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list=new List<ImportCandidate>();
        foreach(var entry in batch.NewCards)
        {
            if(!all.TryGetValue(entry.Exe,out var game)||entry.Id!=game.Id||
                ImportStructure.Identify(game.ExePath,paths) is not {} side)continue;
            if(Blank(game,available))list.Add(new(game,side,batch.Batch));
        }
        return list.ToArray();
    }

    // Never infer ownership from time, icon presence, an empty language or a missing cover file.
    private static bool Blank(RecentGame game,Func<RecentGame,bool> available)
    {
        try
        {
            if(!game.Saved||game.Cover!=null||game.CoverFrame!=null||game.CoverSourceUrl!=null||
               game.CoverPreference!=null||game.IconPreference!=null||game.ArtworkVersion!=0||
               game.SelectedAt!=default||game.NameSource!="file"||!BatchRelocation.Empty(game))return false;
            var meta=new LibraryMetadata();
            var n=meta.Get(game.Id);
            if(meta.Notice.Length!=0||n.ChineseName.Length>0&&n.ChineseNameSource!="generated"||
                n.LocalizedNames?.Values.Any(x=>x.Source!="generated")==true)return false;
            var file=Path.Combine(AppDataPaths.Root,"translation-version-links.json");
            if(File.Exists(file))
            {
                var links=JsonSerializer.Deserialize<TranslationVersionLinks.Link[]>(AtomicDataRead.SnapshotText(file));
                if(links==null||links.Any(l=>l.A.GameId==game.Id||l.B.GameId==game.Id))return false;
            }
            if(HasArtifacts(GameFontSettings.Storage(game.ExePath))||HasArtifacts(TranslationGameLocation.Storage(game.ExePath)))return false;
            if(File.Exists(LibraryPreferencesStore.FilePath))
            {
                var prefs=AtomicDataRead.SnapshotText(LibraryPreferencesStore.FilePath);
                using var parsed=JsonDocument.Parse(prefs);
                if(prefs.Contains(game.Id,StringComparison.OrdinalIgnoreCase))return false;
            }
            return available(game);
        }
        catch(Exception){return false;}
    }
    private static bool HasArtifacts(string root)
    {
        AppDataPaths.RejectReparsePoints(root);
        try{return Directory.EnumerateFileSystemEntries(root).Any();}
        catch(DirectoryNotFoundException){return false;}
        // Access errors propagate to Blank, which must never assume empty.
    }
    internal int CleanBatch(IEnumerable<ImportCandidate> selected,Func<RecentGame,bool> available)
    {
        lock(gate)
        {
            if(!Writable)return 0;
            var ids=imports.NewCards.ToDictionary(x=>x.Id);
            var paths=games.Where(x=>x.Saved).Select(x=>x.ExePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var valid=selected.DistinctBy(x=>x.Game.Id).Where(x=>x.Batch==imports.Batch&&ids.TryGetValue(x.Game.Id,out var id)
                && SamePath(id.Exe,x.Game.ExePath)&&Find(id.Exe)==x.Game&&paths.Contains(x.Sidecar.Main)&&
                ImportStructure.Identify(id.Exe,paths)==x.Sidecar&&Blank(x.Game,available)).ToArray();
            var owners=valid.Select(x=>x.Sidecar.Main).ToHashSet(StringComparer.OrdinalIgnoreCase);
            valid=valid.Where(x=>!owners.Contains(x.Game.ExePath)).ToArray();
            if(valid.Length==0)return 0;
            var key=Guid.NewGuid().ToString("N");
            var remove=valid.Select(x=>x.Game.Id).ToHashSet();
            var history=imports with{
                Removed=[..imports.Removed,..valid.Select(x=>new RemovedImport(x.Game,key))],
                NewCards=imports.NewCards.Where(x=>!remove.Contains(x.Id)).ToArray(),
                Alternates=[..imports.Alternates,..valid.Where(x=>x.Sidecar.Alternate).Select(x=>x.Sidecar)]};
            Commit(games.Where(x=>!remove.Contains(x.Id)).ToList(),nextImports:history);
            Changed?.Invoke();return valid.Length;
        }
    }
    internal int RestoreBatch(IEnumerable<string> ids)
    {
        lock(gate)
        {
            var requested=ids.ToHashSet();
            var restore=imports.Removed.Select(x=>x.Game).Where(g=>requested.Contains(g.Id)&&Find(g.ExePath)==null
                &&!games.Any(x=>x.Id==g.Id)).ToArray();
            if(restore.Length==0)return 0;
            if(restore.Select(g=>g.ExePath).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=restore.Length)
                throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
            if(games.Count+restore.Length>10000)throw new InvalidOperationException("游戏身份记录已达安全上限，原有记录仍保留。");
            var paths=restore.Select(x=>x.ExePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Commit([..games,..restore],nextImports:imports with{
                Removed=imports.Removed.Where(x=>!restore.Any(g=>g.Id==x.Game.Id)).ToArray(),
                Filtered=imports.Filtered.Where(x=>!paths.Contains(x.Exe)).ToArray(),
                Alternates=imports.Alternates.Where(x=>!paths.Contains(x.Exe)).ToArray()});
            Changed?.Invoke();return restore.Length;
        }
    }
}
