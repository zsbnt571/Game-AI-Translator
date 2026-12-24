using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed partial class BorrowedGameComponents
{
    // Install delegates and the adapter's commit run synchronously under the
    // per-game mutex. Never flow this scope to an asynchronous cleanup worker.
    [ThreadStatic] private static BorrowedGameComponents? installing;

    internal byte[] RunInstall(Action install)
    {
        var previous=installing;
        installing=this;
        try
        {
            install();
            var payload=Installed();
            if(files.Count>0)Prune(exe,Path.GetFileName(directory));
            return payload;
        }
        finally{installing=previous;}
    }

    internal static void BeforeReplace(string path,IEnumerable<string> destinations)
    {
        if(installing is not {localLedger:true} session)return;
        if(!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(path),Path.GetFullPath(session.exe)))
            throw new InvalidDataException();
        foreach(var file in destinations)session.Add(file);
        if(session.files.Count!=0)session.Record("before");
    }

    internal static void BeforeUnityUpdate(UnityEmbeddedGame game,
        UnityEmbeddedAdapter.InstallLedger previous,UnityEmbeddedAdapter.InstallLedger next)
    {
        if(installing is not {localLedger:true} session)return;
        var proposed=next.Files.ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);
        string At(string name)=>GameMakerGameAdapter.InGame(game.ExePath,name);
        var changed=previous.Files.Where(f=>f.Owned&&
            (!proposed.TryGetValue(f.Path,out var target)||target.Hash!=f.Hash));
        BeforeReplace(game.ExePath,changed.Select(f=>At(f.Path)).Append(At(".fusion-unity-embedded-install.json")));
        // New owned files must disappear on rollback. Never remove a dependency
        // that was already present when this session began.
        BeforeAdd(game.ExePath,next.Files.Where(f=>f.Owned).Select(f=>At(f.Path)));
    }

    internal static void BeforeAdd(string path,IEnumerable<string> additions)
    {
        if(!LocalUpdate(path))return;
        foreach(var file in additions)
            if(!File.Exists(file))installing!.files.Add(new(file,"",null,null));
    }

    internal static bool LocalUpdate(string path)=>installing is {localLedger:true} current&&
        StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(path),Path.GetFullPath(current.exe));

    internal void FailedInstall()
    {
        TryCleanup(()=>
        {
            if(!Directory.Exists(directory))return;
            if(files.All(f=>LibraryComponentInventory.Digest(f.Path)==f.Before))DiscardSession(directory);
            else Prune(exe,Path.GetFileName(directory));
        });
    }

    private static string Sessions=>Path.Combine(AppDataPaths.Root,"component-sessions");
    private static void TryCleanup(Action action)
    {
        try{action();}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or JsonException or NotSupportedException)
        {AppLog.Write("component-recovery","Backup cleanup deferred: "+e.GetType().Name);}
    }
    // Legacy 1.4.3 folders identify the executable in before.json. Only ever
    // delete files inside our own hash/lease folder, never paths from a receipt.
    private static string? Owner(string dir)
    {
        if(!Guid.TryParseExact(Path.GetFileName(dir),"N",out _))return null;
        var info=new FileInfo(Path.Combine(dir,"before.json"));
        AppDataPaths.RejectReparsePoints(info.FullName);
        if(!info.Exists||info.Length>8*1024*1024)return null;
        using var doc=JsonDocument.Parse(File.ReadAllBytes(info.FullName));
        if(!doc.RootElement.TryGetProperty("exe",out var value)||
           !doc.RootElement.TryGetProperty("files",out var list)||list.ValueKind!=JsonValueKind.Array)return null;
        var path=value.GetString();
        return path!=null&&Path.IsPathFullyQualified(path)&&
            GameComponentSafety.Key(path)==info.Directory?.Parent?.Name ? path : null;
    }
    internal static void PruneStartup()
    {
        TryCleanup(()=>
        {
            AppDataPaths.RejectReparsePoints(Sessions);
            if(!Directory.Exists(Sessions))return;
            foreach(string group in Directory.EnumerateDirectories(Sessions))
                TryCleanup(()=>
                {
                    string key=Path.GetFileName(group);
                    if(key.Length!=64||!key.All(Uri.IsHexDigit))return;
                    AppDataPaths.RejectReparsePoints(group);
                    foreach(var dir in Directory.EnumerateDirectories(group))
                    {
                        string? owner=null;
                        TryCleanup(()=>owner=Owner(dir));
                        if(owner==null)continue;
                        GameComponentSafety.PruneSessionGroup(key,owner);
                        break;
                    }
                });
        });
    }
    internal static void Prune(string path,string? active)
    {
        TryCleanup(()=>
        {
            var parent=Path.Combine(Sessions,GameComponentSafety.Key(path));
            AppDataPaths.RejectReparsePoints(parent);
            if(!Directory.Exists(parent))return;
            var leases=new List<DirectoryInfo>();
            foreach(var dir in new DirectoryInfo(parent).EnumerateDirectories())
                TryCleanup(()=>
                {
                    if(Owner(dir.FullName)==null)return;
                    if(File.Exists(Path.Combine(dir.FullName,"returned.json")))DiscardSession(dir.FullName);
                    else leases.Add(dir);
                });
            // The active lease wins even if the clock was reset.
            foreach(var old in leases.OrderByDescending(x=>x.Name==active).ThenByDescending(x=>x.LastWriteTimeUtc).Skip(1))
                TryCleanup(()=>DiscardSession(old.FullName));
            if(!Directory.EnumerateFileSystemEntries(parent).Any())Directory.Delete(parent);
        });
    }
    private static void DiscardSession(string dir)
    {
        AppDataPaths.RejectReparsePoints(dir);
        if(!Guid.TryParseExact(Path.GetFileName(dir),"N",out _))return;
        var entries=new DirectoryInfo(dir).GetFileSystemInfos();
        foreach(var file in entries)
        {
            if((file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)return;
            var name=file.Name;
            if(name is "before.json" or "installed.json" or "returned.json")continue;
            if(name.Length!=8||!name.EndsWith(".bin",StringComparison.Ordinal)||!name[..4].All(char.IsAsciiDigit))return;
        }
        // Keep ownership and completion markers until payload removal succeeds.
        foreach(var file in entries.OrderBy(f=>f.Name=="before.json"?2:f.Name=="returned.json"?1:0))file.Delete();
        Directory.Delete(dir);
    }
}
