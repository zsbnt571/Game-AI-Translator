using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static ScreenshotTranslationUiTester.LibraryComponentInventory;

namespace ScreenshotTranslationUiTester;

// Game-local receipts travel with the game. A temporary session must not
// interpret their presence as proof that this data root owns the files.
internal sealed partial class BorrowedGameComponents
{
    private sealed record Saved(string Path,string Copy,string? Before,string? During);
    private readonly List<Saved> files=[];
    private readonly string directory;
    private readonly bool localLedger;
    private readonly string exe;
    private BorrowedGameComponents(GameInfo game,string lease,bool local)
    {
        exe=game.ExePath;localLedger=local;
        directory=Path.Combine(AppDataPaths.Root,"component-sessions",GameComponentSafety.Key(exe),lease);
    }
    private void Add(string file)
    {
        AppDataPaths.RejectReparsePoints(file);
        if(!File.Exists(file)||files.Any(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Path,file)))return;
        if(files.Count>=1024)throw new InvalidDataException();
        var before=Hash(file);
        string copy=Path.Combine(directory,files.Count.ToString("D4")+".bin");
        AppDataPaths.RejectReparsePoints(copy);
        Directory.CreateDirectory(directory);
        LibraryComponentChanges.VerifiedCopy(file,copy,before);
        files.Add(new(file,copy,before,null));
    }
    private void Folder(string path)
    {
        AppDataPaths.RejectReparsePoints(path);
        if(Directory.Exists(path))foreach(string file in Directory.EnumerateFiles(path))Add(file);
    }
    private void Record(string phase)
    {
        AppDataPaths.RejectReparsePoints(directory);
        Directory.CreateDirectory(directory);
        PortableDataStorage.WriteJson(Path.Combine(directory,phase+".json"),new{exe,files});
    }
    internal static BorrowedGameComponents? Prepare(GameInfo game,string lease)
    {
        string exe=game.ExePath;
        string At(string name)=>GameMakerGameAdapter.InGame(exe,name);
        string? folder=game.AdapterId switch
        {
            "wolf"=>WolfGameAdapter.Folder,"defold"=>DefoldGameAdapter.Folder,"rgss"=>RgssGameAdapter.Folder,_=>null
        };
        bool local=folder!=null&&File.Exists(At(folder+"/install.json")) ||
            game.AdapterId is "unity-mono" or "unity-il2cpp" && UnityEmbeddedAdapter.HasRecord(exe);
        var snapshot=new BorrowedGameComponents(game,lease,local);
        void FileAt(string path)=>snapshot.Add(At(path));
        try{return Collect();}
        catch{snapshot.FailedInstall();throw;}

        BorrowedGameComponents? Collect()
        {
            if(folder!=null)
            {
                if(local)
                {
                    if(game.AdapterId=="wolf")WolfGameAdapter.CheckExisting(exe);
                    return snapshot; // The adapter snapshots only after its no-change check.
                }
                if(!EmbeddedGameAdapters.HasTransferred(game))return null;
                snapshot.Folder(At(folder));
                if(game.AdapterId=="rgss"){FileAt("Game.ini");FileAt("Fonts/Fusion-R1-RGSS.otf");}
            }
            else switch(game.AdapterId)
            {
                case "rpg-maker-mv":case "rpg-maker-mz":
                    if(!RpgMakerDataAdapter.HasTransferred(exe)||RpgMakerDataAdapter.Detect(exe) is not {} r)return null;
                    snapshot.Add(r.Manifest);
                    snapshot.Add(Path.Combine(Path.GetDirectoryName(r.Manifest)!,RpgMakerDataAdapter.ScriptName));break;
                case "renpy":
                    if(!RenpyGameAdapter.HasTransferred(exe))return null;
                    FileAt("game/"+RenpyGameAdapter.ScriptName);FileAt("game/"+RenpyGameAdapter.ScriptName+"c");break;
                case "unity-mono":case "unity-il2cpp":
                    if(UnityEmbeddedAdapter.Detect(exe) is not {} unity)return null;
                    if(local)return snapshot;
                    if(UnityEmbeddedAdapter.HasTransferred(exe))FileAt("BepInEx/plugins/FusionUnityEmbedded/FusionUnityEmbedded.dll");
                    break;
                case "godot3":case "godot4":
                    if(!GodotGameAdapter.HasTransferred(exe))return null;
                    FileAt(GodotGameAdapter.Script);FileAt("override.cfg");break;
                case "gamemaker":
                    if(!GameMakerGameAdapter.HasTransferred(exe))return null;
                    FileAt(GameMakerGameAdapter.Patched);FileAt(".fusion-gamemaker/bridge-font.otf");FileAt(".fusion-gamemaker/catalog.json");break;
                case "unreal":
                    if(UnrealGameAdapter.MovedRecord(exe,saveOwned:snapshot.Add))break;
                    if(!UnrealGameAdapter.HasTransferred(exe)||UnrealGameAdapter.Detect(exe) is not {} ue)return null;
                    snapshot.Folder(Path.Combine(Path.GetDirectoryName(ue.Runtime)!,"ue4ss","Mods","FusionTranslation","Scripts"));break;
                case "yukar-bakin":
                    if(!YukarGameAdapter.HasTransferred(exe))return null;
                    string runner=YukarGameAdapter.Runner(exe);
                    snapshot.Add(runner);snapshot.Add(runner+".config");
                    snapshot.Folder(Path.Combine(Path.GetDirectoryName(runner)!,".fusion-yukar"));break;
                case "visionaire":
                    if(!VisionaireGameAdapter184.HasTransferred(exe))return null;
                    FileAt("game.veb");break;
                case string id when id.StartsWith("web-",StringComparison.Ordinal):
                    if(!WebGameAdapter.CanUpgrade(exe)||WebGameAdapter.Detect(exe) is not {} web)return null;
                    // Electron's complete archive is already its own verified
                    // original.bin rollback unit, including all three old scripts.
                    if(File.Exists(web.Archive))
                    {
                        if(web.Host=="Electron")return null;
                        snapshot.Add(web.Archive);
                    }
                    else
                    {
                        foreach(string name in new[]{"package.json","index.html",web.Main,".fusion-web-start.js",
                            web.Main[..(web.Main.LastIndexOf('/')+1)]+".fusion-web-main.js",web.Prefix+".fusion-web-renderer.js"})
                            snapshot.Add(Path.Combine(web.Archive,name));
                    }
                    break;
            }
            if(snapshot.files.Count==0)return null;
            snapshot.Record("before");
            return snapshot;
        }
    }
    private sealed record ReturnPlan(bool LocalLedger,Saved[] Files);
    // The background cleanup process inherits no in-memory adapter state.
    // Bind its list of permitted writes to this account, data root and lease.
    internal byte[] Installed()
    {
        for(int i=0;i<files.Count;i++)files[i]=files[i] with{During=Digest(files[i].Path)};
        if(files.Count!=0)Record("installed");
        return ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(new ReturnPlan(localLedger,files.ToArray())),
            Encoding.UTF8.GetBytes(directory),DataProtectionScope.CurrentUser);
    }
    internal static BorrowedGameComponents Read(GameComponentSafety.Cleanup ticket)
    {
        if(!Guid.TryParseExact(ticket.Lease,"N",out _)||ticket.ComponentSnapshot is not {Length:>0} payload)
            throw new InvalidDataException();
        var location=new BorrowedGameComponents(ticket.Game,ticket.Lease,false);
        var bytes=ProtectedData.Unprotect(payload,Encoding.UTF8.GetBytes(location.directory),DataProtectionScope.CurrentUser);
        var plan=JsonSerializer.Deserialize<ReturnPlan>(bytes)??throw new InvalidDataException();
        var result=new BorrowedGameComponents(ticket.Game,ticket.Lease,plan.LocalLedger);
        result.files.AddRange(plan.Files);
        return result;
    }
    internal void Return(Action ordinaryCleanup,Func<bool> stopped)
    {
        void Require(bool condition)
        {
            if(!condition)throw new IOException(UiLanguage.Text("翻译组件被其他程序改变，已保留文件。"));
        }
        void CheckStopped()=>Require(stopped());
        CheckStopped();
        foreach(var item in files)
        {
            // Ren'Py legitimately compiles the session script on first use.
            // Its adapter retains the generated file when retiring this session.
            bool compiled=item.During==null&&Path.GetFileName(item.Path)==RenpyGameAdapter.ScriptName+"c";
            Require((compiled||Digest(item.Path)==item.During)&&(item.Before==null||Hash(item.Copy)==item.Before));
        }
        // In-place upgrades of local ledgers have no separate uninstall step.
        // Other adapters must retire their own *new* files and session receipt.
        if(!localLedger)ordinaryCleanup();
        var edits=new List<ComponentUpgrade.Change>();
        foreach(var item in files)
        {
            var current=Digest(item.Path);
            if(current==item.Before)continue;
            AppDataPaths.RejectReparsePoints(item.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(item.Path)!);
            edits.Add(item.Before==null ? ComponentUpgrade.Change.Remove(item.Path,current!)
                : ComponentUpgrade.Change.Copy(item.Path,current,item.Copy));
        }
        ComponentUpgrade.Apply(edits,CheckStopped,()=>files.All(i=>Digest(i.Path)==i.Before));
        if(files.Count!=0)
        {
            Record("returned");
            Prune(exe,null);
        }
    }
}
