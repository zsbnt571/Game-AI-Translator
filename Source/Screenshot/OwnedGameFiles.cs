using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace ScreenshotTranslationUiTester;

// Durable journal before mutation, all-file preflight before restore. Used by
// script adapters; foreign changes are never silently overwritten.
internal static class OwnedGameFiles
{
    internal sealed record Item(string Path,string? Before,string After,string Backup);
    internal sealed record Ledger(int Version,string Exe,string Payload,Item[] Files)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string[]? CreatedFolders {get;init;}
    }
    internal static string Digest(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s));}
    private static string Target(string exe,string name)=>GameMakerGameAdapter.InGame(exe,name);
    private static string BackupName(string path,string? before,int version)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))+(version==1?"":"-"+(before??"new"))+".bin";
    private static void RecordPath(string record)
    {
        for(string? p=Path.GetFullPath(record);p is not null;p=Path.GetDirectoryName(p))
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("组件记录目录包含链接，未修改文件。");
    }
    private static Ledger Read(string exe,string record)
    {
        RecordPath(record);
        if(new FileInfo(record).Length>4*1024*1024)throw new IOException("组件记录过大。");
        var r=JsonSerializer.Deserialize<Ledger>(File.ReadAllText(record))??throw new IOException("组件记录无效。");
        bool Hash(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
        int maximum=r.Payload==ScenarioFilePatch.Payload?4096:32;
        if(maximum==32&&new FileInfo(record).Length>65536)throw new IOException("组件记录过大。");
        if(r.Version is not (1 or 2)||!String.Equals(r.Exe,Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)||r.Files is null||r.Files.Length<1||r.Files.Length>maximum||r.Files.Any(f=>f is null)||r.Files.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=r.Files.Length)throw new IOException("组件记录不属于当前游戏。");
        foreach(var f in r.Files){Target(exe,f.Path);if(!Hash(f.After)||f.Before is not null&&!Hash(f.Before)||f.Backup!=BackupName(f.Path,f.Before,r.Version))throw new IOException("组件备份记录无效。");}
        if(r.CreatedFolders is {} folders)
        {
            if(r.Payload!=ScenarioFilePatch.Payload||folders.Length>4096)throw new IOException("组件记录无效。");
            var owned=Parents(r.Files);
            foreach(string folder in folders)
            {
                if(string.IsNullOrEmpty(folder)||!owned.Contains(folder)||folder.Split(Path.DirectorySeparatorChar).Any(x=>x is "" or "." or ".."))
                    throw new IOException("组件记录无效。");
                Target(exe,folder);
            }
        }
        return r;
    }
    static HashSet<string> Parents(IEnumerable<Item> files)
    {
        var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in files.Where(f=>f.Before is null))
            for(string? folder=Path.GetDirectoryName(f.Path);!string.IsNullOrEmpty(folder);folder=Path.GetDirectoryName(folder))
                if(!folders.Add(folder))break;
        return folders;
    }
    // A prior restore journal contains hashes for both sides of each original edit.
    private static Ledger? Prior(string exe,string record)
    {
        RecordPath(record);
        string directory=Path.GetDirectoryName(record)!;
        if(File.Exists(record)||!Directory.Exists(directory))return null;
        foreach(string path in Directory.EnumerateFiles(directory,Path.GetFileName(record)+".restored-*").OrderDescending())
        {
            var prior=Read(exe,path);
            bool Matches(Item item)
            {
                string current=Target(exe,item.Path),backup=Path.Combine(directory,item.Backup);
                RecordPath(backup);
                return File.Exists(current)&&Digest(current)==item.After&&
                    (item.Before==null||File.Exists(backup)&&Digest(backup)==item.Before);
            }
            if(prior.Files.All(Matches))return prior;
        }
        return null;
    }
    private static Ledger? Moved(string exe,string record,bool copy=false)
    {
        if(File.Exists(record))return null;
        (string Folder,Ledger Receipt)? candidate=null;
        foreach(var (file,item) in GameRelocation.Receipts<Ledger>(record,v=>v.Exe))
        {
            var original=Read(item.Exe,file);
            var dir=Path.GetDirectoryName(file)!;
            bool Verified(Item f)
            {
                var current=Target(exe,f.Path);
                var backup=Path.Combine(dir,f.Backup);RecordPath(backup);
                return File.Exists(current)&&Digest(current)==f.After&&
                    (f.Before==null||File.Exists(backup)&&Digest(backup)==f.Before);
            }
            if(!original.Files.All(Verified))continue;
            if(candidate!=null&&!candidate.Value.Receipt.Files.SequenceEqual(original.Files))
                throw new IOException(UiLanguage.Text("有冲突"));
            candidate=(dir,original);
        }
        if(candidate is not {} found)return null;
        if(copy)
        {
            string destination=Path.GetDirectoryName(record)!;
            RecordPath(destination);Directory.CreateDirectory(destination);
            foreach(var f in found.Receipt.Files.Where(f=>f.Before!=null))
            {
                var path=Path.Combine(destination,f.Backup);RecordPath(path);
                if(!File.Exists(path))LibraryComponentChanges.VerifiedCopy(Path.Combine(found.Folder,f.Backup),path,f.Before!);
                if(Digest(path)!=f.Before)throw new IOException(LibraryComponentInventory.Conflict(path));
            }
        }
        return found.Receipt with{Exe=Path.GetFullPath(exe)};
    }
    internal static bool HasPrior(string exe,string record)
    {
        try{return Prior(exe,record)!=null||Moved(exe,record)!=null;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or JsonException){return false;}
    }
    internal static void RecoverPrior(string exe,string record)
    {
        if((Prior(exe,record)??Moved(exe,record,true)) is not {} prior)return;
        using var gate=new FileStream(record+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if((Prior(exe,record)??Moved(exe,record)) is not {} verified || verified.Payload!=prior.Payload)return;
        BackupComponents(exe,verified.Files.ToDictionary(f=>f.Path,f=>f.After));
        using var output=new FileStream(record,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(output,verified);output.Flush(true);
    }
    internal static void BackupComponents(string exe,IReadOnlyDictionary<string,string> hashes)
    {
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant())));
        string destination=Path.Combine(AppDataPaths.Root,"component-backups",key,Guid.NewGuid().ToString("N"));
        foreach(var (relative,hash) in hashes)
        {
            string source=Target(exe,relative),copy=Path.Combine(destination,Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(exe))!,source));
            RecordPath(copy);Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(source,copy);
            if(Digest(copy)!=hash||Digest(source)!=hash)throw new IOException("组件备份失败，未安装。");
        }
    }
    internal static string? CreatedFile(string exe,string record,string payload)
    {
        if(!File.Exists(record))return null;
        try
        {
            var r=Read(exe,record);
            if(r.Payload==payload&&r.Files is [{Before:null} single]&&
                File.Exists(Target(exe,single.Path))&&Digest(Target(exe,single.Path))==single.After)return single.Path;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){}
        return null;
    }
    internal static bool Installed(string exe,string record,string payload)
    {
        try{var r=Read(exe,record);return r.Payload==payload&&r.Files.All(f=>File.Exists(Target(exe,f.Path))&&Digest(Target(exe,f.Path))==f.After);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){return false;}
    }
    // Only a verified, currently applied translation is read from its backup.
    // Never translate the output again or treat an independently changed file as ours.
    internal static Dictionary<string,string> ScenarioOriginals(string exe,string record)
    {
        var originals=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(!File.Exists(record))return originals;
        var r=Read(exe,record);
        if(r.Payload!=ScenarioFilePatch.Payload)throw new IOException("组件备份记录无效。");
        foreach(var item in r.Files)
        {
            string path=Target(exe,item.Path),backup=Path.Combine(Path.GetDirectoryName(record)!,item.Backup);
            RecordPath(backup);
            if(item.Before==null&&File.Exists(path)&&Digest(path)==item.After)continue;
            if(item.Before==null||!File.Exists(path)||Digest(path)!=item.After||Digest(backup)!=item.Before)
                throw new IOException("原始文件备份校验失败。");
            originals.Add(path,backup);
        }
        return originals;
    }
    internal static void Install(string exe,string record,string payload,IReadOnlyDictionary<string,byte[]> changes,ISet<string> created,Action stopped,
        IReadOnlyDictionary<string,string>? expected=null)
    {
        stopped();RecordPath(record);if(File.Exists(record))throw new IOException("已有组件记录，请先恢复后再更新。");
        if(changes.Count<1||changes.Count>(payload==ScenarioFilePatch.Payload?4096:32)||changes.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=changes.Count||created.Any(n=>!changes.ContainsKey(n)))throw new IOException("组件文件范围无效。");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);var files=new List<Item>();
        using var gate=new FileStream(record+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(File.Exists(record))throw new IOException("已有组件记录，请先恢复后再更新。");
        foreach(var p in changes)
        {
            string path=Target(exe,p.Key);bool exists=File.Exists(path);
            if(created.Contains(p.Key)&&exists)throw new IOException("游戏已有同名文件，未覆盖："+p.Key);
            if(!created.Contains(p.Key)&&!exists)throw new IOException("待接入的原文件不存在："+p.Key);
            string? before=exists?Digest(path):null;
            if(expected!=null&&exists&&(!expected.TryGetValue(p.Key,out var hash)||hash!=before))
                throw new IOException("准备期间游戏文件发生变化。");
            string backup=BackupName(p.Key,before,2);
            string backupPath=Path.Combine(Path.GetDirectoryName(record)!,backup);
            RecordPath(backupPath);
            if(exists){if(!File.Exists(backupPath))File.Copy(path,backupPath);if(Digest(backupPath)!=before)throw new IOException("已有不同版本的备份，未覆盖。");}
            files.Add(new(p.Key,before,Convert.ToHexString(SHA256.HashData(p.Value)),backup));
        }
        stopped();
        foreach(var f in files)if(f.Before is null?File.Exists(Target(exe,f.Path)):!File.Exists(Target(exe,f.Path))||Digest(Target(exe,f.Path))!=f.Before)throw new IOException("准备期间游戏文件发生变化。");
        var ledger=new Ledger(2,Path.GetFullPath(exe),payload,files.ToArray());
        if(payload==ScenarioFilePatch.Payload&&created.Count>0)
        {
            var missing=Parents(files).Where(d=>!Directory.Exists(Target(exe,d))).OrderBy(d=>d.Length).ToArray();
            if(missing.Length>4096||missing.Any(d=>File.Exists(Target(exe,d))))throw new IOException("组件文件范围无效。");
            ledger=ledger with{CreatedFolders=missing};
        }
        if(payload==ScenarioFilePatch.Payload&&JsonSerializer.SerializeToUtf8Bytes(ledger).Length>3*1024*1024)
            throw new IOException("组件记录过大。");
        PortableDataStorage.WriteJson(record,ledger);
        if(ledger.CreatedFolders!=null)foreach(var dir in ledger.CreatedFolders)Directory.CreateDirectory(Target(exe,dir));
        foreach(var f in files)
        {
            string path=Target(exe,f.Path),temp=path+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";
            try{
                if(f.Before is null?File.Exists(path):!File.Exists(path)||Digest(path)!=f.Before)throw new IOException("游戏文件发生变化，已保留组件记录以供恢复。");
                File.WriteAllBytes(temp,changes[f.Path]);if(Digest(temp)!=f.After)throw new IOException("组件写入校验失败。");File.Move(temp,path,f.Before is not null);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
    internal static void Restore(string exe,string record,Action stopped)
    {
        stopped();RecordPath(record);if(!File.Exists(record))RecoverPrior(exe,record);if(!File.Exists(record))return;
        using var gate=new FileStream(record+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var r=Read(exe,record);
        foreach(var f in r.Files)
        {
            string path=Target(exe,f.Path);string? now=File.Exists(path)?Digest(path):null;
            if(now!=f.Before&&now!=f.After)throw new IOException("组件文件已被其他程序修改，未覆盖："+f.Path);
            string backupPath=Path.Combine(Path.GetDirectoryName(record)!,f.Backup);RecordPath(backupPath);
            if(f.Before is not null&&Digest(backupPath)!=f.Before)throw new IOException("原始文件备份校验失败。");
        }
        stopped();
        foreach(var f in r.Files)
        {
            string path=Target(exe,f.Path);string? now=File.Exists(path)?Digest(path):null;if(now==f.Before)continue;
            if(now!=f.After)throw new IOException("恢复期间文件发生变化，停止恢复。");
            if(f.Before is null){File.Delete(path);continue;}
            string temp=path+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";
            try{File.Copy(Path.Combine(Path.GetDirectoryName(record)!,f.Backup),temp);if(Digest(path)!=f.After||Digest(temp)!=f.Before)throw new IOException("恢复校验失败。");File.Move(temp,path,true);}finally{if(File.Exists(temp))File.Delete(temp);}
        }
        if(r.CreatedFolders!=null)foreach(string dir in r.CreatedFolders.OrderByDescending(d=>d.Length))
        {
            string path=Target(exe,dir);
            if(Directory.Exists(path)&&!Directory.EnumerateFileSystemEntries(path).Any())Directory.Delete(path,false);
        }
        File.Move(record,record+".restored-"+DateTime.UtcNow.Ticks);
    }
}
