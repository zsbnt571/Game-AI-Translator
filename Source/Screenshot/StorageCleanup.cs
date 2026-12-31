using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static partial class FusionGameFolders
{
    // Confirmations bind a fixed set of bytes to one card in one library.
    // No path for erasure is ever accepted from a queue record or from the UI.
    private static string Signature(string home,FolderContents contents,DataPart parts)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var root in contents.Roots.Where(r=>(Classify(r)&parts)!=0).Order(StringComparer.Ordinal))
            hash.AppendData(Encoding.UTF8.GetBytes("D"+root+"\0"));
        foreach(var file in contents.Files.Where(f=>(f.Part&parts)!=0).OrderBy(f=>f.Name,StringComparer.Ordinal))
        {
            string path=Path.Combine(home,file.Name);
            SafePath(path);
            using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            hash.AppendData(Encoding.UTF8.GetBytes("F"+file.Name+"\0"));
            hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static ErasePlan Preview(StorageRow row,DataPart parts)
    {
        if(row.Game==null||row.Contents.Unsafe||parts==0||(parts&~DataPart.All)!=0||
            (row.Blocked&parts)!=0||parts.HasFlag(DataPart.Card)&&parts!=DataPart.All||
            ForId(row.Id)!=row.Home||!SameOwner(row.Home,row.Id))throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
        var now=Measure(row.Home,row.Id);
        if(now.Unsafe||!now.Files.OrderBy(x=>x.Name).SequenceEqual(row.Contents.Files.OrderBy(x=>x.Name)))
            throw new IOException("游戏库已有更新，请刷新后再保存。");
        if(!now.Roots.Any(r=>(Classify(r)&parts)!=0))throw new IOException("没有可清理的资料。");
        return new(parts,Signature(row.Home,now,parts),now.Size(parts));
    }

    internal static void Erase(RecentGameStore store,RecentGame game,ErasePlan plan,FusionConfiguration config,
        LibraryMetadata metadata,Action commit)
    {
        lock(Gate)
        {
            var view=Active??throw new IOException(FusionPortableLayout.Incompatible);
            var id=game.Id;
            string home=At(view.Index,id);
            var parts=plan.Parts;
            bool full=parts==DataPart.All;
            var disk=LoadIndex(false);
            if(disk.LastNumber!=view.Index.LastNumber||view.Games.ContainsKey(id)||!disk.Homes.OrderBy(p=>p.Key).SequenceEqual(view.Index.Homes.OrderBy(p=>p.Key))||
               !disk.TextOwners.OrderBy(p=>p.Key).SequenceEqual(view.Index.TextOwners.OrderBy(p=>p.Key)))
                throw new IOException("游戏库已有更新，请刷新后再保存。");
            var all=store.SnapshotAll().Concat(store.Imports.Removed.Select(x=>x.Game)).Concat(store.HistoricalCards()).ToArray();
            if(!all.Select(x=>x.Id).ToHashSet().SetEquals(disk.Homes.Keys)||all.Length!=disk.Homes.Count||
               all.SelectMany(KeysFor).Any(p=>p.StartsWith(home+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
            var links=LinkedIds();
            var blocked=Protection(game,all,view,links);
            foreach(var other in all)
            {
                var otherHome=At(disk,other.Id);
                if(!SameOwner(otherHome,other.Id))throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
                using var doc=JsonDocument.Parse(AtomicDataRead.SnapshotText(Path.Combine(otherHome,"game.json")));
                var data=doc.RootElement;
                if(!IgnoreCase.Equals(data.GetProperty("ExePath").GetString(),other.ExePath)||
                    !disk.TextOwners.TryGetValue(Key(Origin(other)),out var owner)||
                    !IgnoreCase.Equals(data.GetProperty("TranslationFolder").GetString(),disk.Homes[owner]))
                    throw new IOException("译文归属记录无效。");
            }
            var before=Measure(home,id);
            if(Preview(new(game,home,"",5,before,blocked),parts)!=plan)
                throw new IOException("游戏库已有更新，请刷新后再保存。");
            var roots=before.Roots.Where(r=>(Classify(r)&parts)!=0).ToArray();
            string stage=Path.Combine(RecoveryRoot,Guid.NewGuid().ToString("N"));
            AppDataPaths.RejectReparsePoints(stage);
            if(Directory.Exists(stage))throw new IOException("游戏资料夹中已有不同的文件，两个文件均已保留。");
            Directory.CreateDirectory(stage);
            var moved=new List<string>();
            static void Transfer(string from,string to)
            {
                SafePath(from);AppDataPaths.RejectReparsePoints(to);
                if(Directory.Exists(from))Directory.Move(from,to);else File.Move(from,to,false);
            }
            var original=config.State;
            var annotation=metadata.Get(id);
            bool options=false,info=false;
            try
            {
                foreach(string leaf in roots)
                {
                    Transfer(Path.Combine(home,leaf),Path.Combine(stage,leaf));
                    moved.Add(leaf);
                }
                var checkedFiles=Measure(stage,id);
                if(checkedFiles.Unsafe||Signature(stage,checkedFiles,parts)!=plan.Signature||
                    full&&Directory.EnumerateFileSystemEntries(home).Any())throw new IOException("游戏库已有更新，请刷新后再保存。");
                if((parts&DataPart.Options)!=0)
                {
                    var keys=KeysFor(game).SelectMany(k=>new[]{k,k+"|GENERIC-TEST"}).ToHashSet(IgnoreCase);
                    if(original.GameProfiles.Keys.Concat(original.GameContent.Keys).Any(keys.Contains))
                    {
                        config.Change(s=>{
                            foreach(var k in s.GameProfiles.Keys.Where(keys.Contains).ToArray())s.GameProfiles.Remove(k);
                            foreach(var k in s.GameContent.Keys.Where(keys.Contains).ToArray())s.GameContent.Remove(k);
                        });
                        options=true;
                    }
                    localSettings.Remove(id);
                }
                if(full)
                {
                    metadata.UpdateMany([id],_=>new());info=true;
                }
                commit();
            }
            catch
            {
                foreach(var leaf in moved.AsEnumerable().Reverse())
                    Transfer(Path.Combine(stage,leaf),Path.Combine(home,leaf));
                if(info)metadata.UpdateMany([id],_=>annotation);
                if(options)config.Change(s=>{s.GameProfiles=original.GameProfiles;s.GameContent=original.GameContent;});
                throw;
            }
            if(full)
            {
                // Reserve even the highest retired suffix. Nothing on a subsequent
                // import may redirect to the erased owner's text directory.
                var next=new Index(2,new(view.Index.Homes),new(view.Index.TextOwners),
                    Math.Max(view.Index.LastNumber,int.Parse(FolderNumber(Path.GetFileName(home)),System.Globalization.CultureInfo.InvariantCulture)));
                next.Homes.Remove(id);
                foreach(var k in next.TextOwners.Where(p=>p.Value==id).Select(p=>p.Key).ToArray())next.TextOwners.Remove(k);
                TranslationStorage.WriteJson(FolderIndex,next);
                current=new(view.Root,next,view.Games,view.ByExe,view.ByOrigin);
                Directory.Delete(home,false);
            }
            // Never recursively delete a directory. Only the exact confirmed files
            // in private staging are eligible, including on a partial I/O failure.
            var final=Measure(stage,id);
            if(final.Unsafe||Signature(stage,final,parts)!=plan.Signature)throw new IOException("游戏库已有更新，请刷新后再保存。");
            foreach(var file in final.Files)
            {
                if((file.Part&parts)==0)throw new InvalidDataException();
                string path=Path.Combine(stage,file.Name);
                SafePath(path);
                File.Delete(path);
            }
            RemoveEmptyStage(stage);
        }
    }

    private static void RemoveEmptyStage(string dir)
    {
        SafePath(dir);
        foreach(var child in Directory.EnumerateDirectories(dir))RemoveEmptyStage(child);
        Directory.Delete(dir,false);
    }

    // Only downloaded artwork thumbnails are disposable. Exclude browser state,
    // game files, temporary work, model files and translation caches.
    internal static FileInfo[] ThumbnailCache()
    {
        string folder=Path.Combine(AppDataPaths.Root,"cache","artwork-images");
        AppDataPaths.RejectReparsePoints(folder);
        return !Directory.Exists(folder)?[]:new DirectoryInfo(folder).EnumerateFiles("*.img")
            .Where(f=>f.Name.Length==68&&f.Name[..64].All(Uri.IsHexDigit)&&!f.Attributes.HasFlag(FileAttributes.ReparsePoint)).ToArray();
    }

    internal static void ClearThumbnailCache(FileInfo[] confirmed)
    {
        var allowed=ThumbnailCache().ToDictionary(f=>f.FullName);
        foreach(var entry in confirmed)
        {
            if(!allowed.TryGetValue(entry.FullName,out var f)||f.Length!=entry.Length||f.LastWriteTimeUtc!=entry.LastWriteTimeUtc)continue;
            SafePath(f.FullName);File.Delete(f.FullName);
        }
    }
}

