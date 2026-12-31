using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class LibraryComponentInventory
{
    internal const string Update="建议更新", Restore="建议还原", Leave="不动";
    internal const string ConnectionEvidence="已核对 Fusion 连接代码";
    internal const string Recorded="有安装记录", Unknown="带有 Fusion 私有标志，历史发布文件未匹配";
    internal const string Other="未确认归属，保留现有文件", CrashHint="加载器可能与游戏不兼容。可还原组件，或改用截图翻译。";
    internal sealed record Entry(GameInfo Game,string Action,string Evidence,string[] Files,bool Verified=false,bool CanRestore=false)
    {
        internal string Snapshot {get;init;}="";
        internal bool Batch=>Verified && (Action==Update || Action==Restore && CanRestore);
    }
    internal sealed record Change(string Path,string? Before,byte[]? Next);
    internal static string Hash(string file)
    {
        AppDataPaths.RejectReparsePoints(file);
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    internal static string? Digest(string path)=>File.Exists(path)?Hash(path):null;
    internal static byte[] Resource(string name,bool text=false)
    {
        using var input=typeof(LibraryComponentInventory).Assembly.GetManifestResourceStream(name)??throw new InvalidDataException(name);
        if(text){using var reader=new StreamReader(input);return Encoding.UTF8.GetBytes(reader.ReadToEnd());}
        using var output=new MemoryStream();input.CopyTo(output);return output.ToArray();
    }
    internal static readonly (string File,string Resource)[] Lua=[
        ("main.lua","Fusion.UnrealMain.lua"),("runtime.lua","Fusion.UnrealRuntime.lua"),
        ("fonts.lua","Fusion.UnrealFonts.lua"),("text_stream.lua","Fusion.UnrealTextStream.lua"),
        ("widget_text.lua","Fusion.UnrealWidgetText.lua"),("option_labels.lua","Fusion.UnrealOptionLabels.lua")];
    internal static Entry? Inspect(GameInfo game)
    {
        string exe=game.ExePath,root=Path.GetDirectoryName(exe)!;
        AppDataPaths.RejectReparsePoints(exe);
        string Here(string path)=>UnrealGameAdapter.SafePath(root,path);
        Entry Keep(string why,params string[] files)=>new(game,Leave,why,files);
        string? privateFile=null;
        bool record=false;
        switch(game.AdapterId)
        {
            case "renpy":
                privateFile=Here(Path.Combine("game",RenpyGameAdapter.ScriptName));record=RenpyGameAdapter.HasRecord(exe);break;
            case "unreal":
                if(UnrealGameAdapter.Detect(exe) is {} ue)
                    privateFile=Here(Path.GetRelativePath(root,Path.Combine(Path.GetDirectoryName(ue.Runtime)!,"ue4ss","Mods","FusionTranslation","Scripts","main.lua")));
                record=UnrealGameAdapter.HasRecord(exe);break;
            case "godot3":case "godot4":
                privateFile=Here(GodotGameAdapter.Script);record=GodotGameAdapter.HasRecord(exe);break;
            case "rpg-maker-mv":case "rpg-maker-mz":
                if(RpgMakerDataAdapter.Detect(exe) is {} rpg)
                    privateFile=Here(Path.GetRelativePath(root,Path.Combine(Path.GetDirectoryName(rpg.Manifest)!,RpgMakerDataAdapter.ScriptName)));
                record=File.Exists(Path.Combine(RpgMakerDataAdapter.Storage(exe),"install.json"));break;
            case "unity-mono":case "unity-il2cpp":
                string ledger=Here(".fusion-unity-embedded-install.json");
                if(File.Exists(ledger)&&UnityEmbeddedAdapter.Detect(exe) is {} unity&&UnityEmbeddedAdapter.ReadLedger(unity) is {} doc)
                {
                    string[] owned=doc.Files.Where(x=>x.Owned).Select(x=>Here(x.Path)).Append(ledger).ToArray();
                    if(owned.Length>1 && HasCrashHint(game))
                        return new(game,Restore,CrashHint,owned,true,true){Snapshot=Hash(ledger)};
                    return new(game,Leave,Recorded,owned,true,owned.Length>1);
                }
                if(File.Exists(Here(".fusion-translator-install.json")))return Keep(Other,Here(".fusion-translator-install.json"));
                string plugin=Here(@"BepInEx\plugins\FusionUnityEmbedded.dll");
                if(File.Exists(plugin))return Keep(UnityEmbeddedAdapter.HasTransferred(exe)?"SHA-256 · Fusion":Other,plugin);
                if(Directory.Exists(Here("BepInEx")))return Keep(Other,Here("BepInEx"));
                return null;
        }
        if(privateFile!=null && File.Exists(privateFile))
        {
            if(record)return new(game,Leave,Recorded,[privateFile],true,true);
            var info=new FileInfo(privateFile);
            if(info.Length>2*1024*1024)return Keep(Other,privateFile);
            string name=info.Name,hash=Hash(privateFile);
            string? release=ArchivedTranslationComponents.Release(name,hash);
            if(name==RpgMakerDataAdapter.ScriptName&&ArchivedTranslationComponents.RpgMaker.Contains(hash))release??="Fusion";
            var original=File.ReadAllBytes(privateFile);
            var latest=Latest(game,name);
            bool authenticated=PrivateComponentEvidence.Matches(name,original);
            bool known=release!=null || authenticated || original.AsSpan().SequenceEqual(latest);
            // Transferred RPG Maker games also need the matching launch entry.
            // A known script next to an unrelated custom launcher must be preserved.
            if(!known || name==RenpyGameAdapter.ScriptName && !RenpyGameAdapter.HasTransferred(exe)
                || name==RpgMakerDataAdapter.ScriptName && !RpgMakerDataAdapter.HasTransferred(exe))
                return Keep(Other,privateFile);
            if(original.AsSpan().SequenceEqual(latest))return new(game,Leave,"SHA-256 · Fusion",[privateFile],true);
            string[] files=[privateFile];
            if(name=="main.lua")
            {
                files=Lua.Select(x=>Path.Combine(info.DirectoryName!,x.File)).Where(File.Exists).ToArray();
                foreach(var file in files.Where(f=>f!=privateFile))
                {
                    var current=Latest(game,Path.GetFileName(file));
                    if(!UnrealGameAdapter.KnownPrivateModule(file,Hash(file),current))return Keep(Other,files);
                }
            }
            if(name==RenpyGameAdapter.ScriptName&&File.Exists(privateFile+"c"))files=[privateFile,privateFile+"c"];
            // Archive and field hashes prove identity, but do not identify
            // a shipped release. Prefer the independently verified protocol.
            if(authenticated && release?.Contains(" / ",StringComparison.Ordinal)==true)release=null;
            return new(game,Update,release!=null?"SHA-256 · "+release:ConnectionEvidence,files,true,
                name==RenpyGameAdapter.ScriptName && RenpyGameAdapter.HasTransferred(exe))
                {Snapshot=string.Join("|",files.Select(Hash))};
        }
        if(privateFile!=null&&record)return Keep(Recorded,privateFile);
        string[] conventional=game.AdapterId switch {
            "defold"=>[DefoldGameAdapter.Folder], "wolf"=>[WolfGameAdapter.Folder],
            "rgss"=>["Game.ini",RgssGameAdapter.Folder], "gamemaker"=>[GameMakerGameAdapter.Patched,".fusion-gamemaker"],
            _=>[@"resources\app.asar",".fusion-native-runtime"]};
        if(EmbeddedGameAdapters.Handles(game))
        {
            bool recorded=EmbeddedGameAdapters.HasRecord(game);
            if(!recorded&&game.AdapterId=="web-rpg"&&WebGameAdapter.Detect(exe) is {Host:"Electron",Candidate:true} web&&File.Exists(web.Archive))
            {
                using var archive=new WebGameArchive(web.Archive);
                if(WebGameAdapter.ExistingElectronBridge(web,archive))
                    return new(game,Leave,"SHA-256 · Fusion",[web.Archive],true,false);
            }
            bool verified=recorded||EmbeddedGameAdapters.HasTransferred(game);
            if(verified)return new(game,Leave,recorded?Recorded:game.AdapterId=="gamemaker"?Other:"SHA-256 · Fusion",conventional.Select(Here).Where(p=>File.Exists(p)||Directory.Exists(p)).ToArray(),recorded,recorded);
        }
        if(File.Exists(Here(".fusion-translator-install.json")))return Keep(Other,Here(".fusion-translator-install.json"));
        if(File.Exists(Here(@"resources\app.asar")) && game.AdapterId?.StartsWith("web-")==true)
        {
            string file=Here(@"resources\app.asar");
            using var archive=new WebGameArchive(file);
            var scripts=archive.Names.Where(p=>Path.GetFileName(p) is ".fusion-web-renderer.js" or ".fusion-web-preload.js" or ".fusion-web-main.js").ToArray();
            if(scripts.Length>0)return Keep(Other,scripts.Select(p=>file+" / "+p).ToArray());
        }
        return null;
    }
    internal static string Conflict(string file)=>UiLanguage.Text("现有组件内容无法核对，已保留：")+file+
        " · "+UiLanguage.Text("先备份并核对，再处理所列文件。")+" · "+UiLanguage.Text("旧组件清单");
    internal static string Refusal(string reason)=>UiLanguage.Text(reason)+" · "+UiLanguage.Text("旧组件清单");
    internal static string? IndividualUpdateHint(string exe)
    {
        if(Inspect(GameDetector.Detect(exe)) is not { Action: Update } entry)return null;
        return UiLanguage.Text(entry.Evidence)+" · "+UiLanguage.Text("旧组件清单")+" → "+UiLanguage.Text("备份后更新");
    }
    internal static void NoteExit(GameInfo game,GameExitReport report)
    {
        if(report.ExitCode is not <0 && (report.Expected || report.ExitCode is null or 0))return;
        var last=report.Timeline.LastOrDefault();
        bool active=last?.Connected==true || report.Timeline.Any(e=>e.Connected && e.AtUtc<=report.EndedUtc &&
            report.EndedUtc-e.AtUtc<=TimeSpan.FromSeconds(5)) || last==null&&report.ComponentConnected;
        if(!active)return;
        string key=ProblemRecordStore.GameKey(game.ExePath);
        var record=new{reason="loader-exit",gameKey=key,game=game.Name,session=report.SessionId,
            code=report.ExitCodeHex,at=report.EndedUtc,build=GameComponentSafety.Inspect(game).Build};
        PortableDataStorage.WriteJson(CrashReceipt(game),record);
        if(ProblemRecordStore.Wants(key,"loader-exit"))
            ProblemRecordStore.Queue(key,game.ExePath,new DateTimeOffset(report.EndedUtc).ToUnixTimeMilliseconds(),
                record,[],()=>[],false);
    }
    // Game builds and translation components have independent lifetimes.
    // Only an actual install/update advances the component's installation
    // receipt. A successful handshake or an ordinary restart must not do so.
    internal static bool CurrentInstallation(GameInfo game,DateTime crashUtc)
    {
        string exe=game.ExePath,root=Path.GetDirectoryName(exe)!;
        string? folder=game.AdapterId switch
        {
            "renpy"=>RenpyGameAdapter.Storage(exe),
            "rpg-maker-mv" or "rpg-maker-mz"=>RpgMakerDataAdapter.Storage(exe),
            "unreal"=>UnrealGameAdapter.Storage(exe),
            "godot3" or "godot4"=>GodotGameAdapter.Storage(exe),
            "wolf"=>Path.Combine(root,WolfGameAdapter.Folder),
            "defold"=>Path.Combine(root,DefoldGameAdapter.Folder),
            "rgss"=>Path.Combine(root,RgssGameAdapter.Folder),
            "gamemaker"=>GameMakerGameAdapter.Storage(exe),
            "visionaire"=>VisionaireGameAdapter184.Storage(exe),
            "yukar-bakin"=>YukarGameAdapter.Storage(exe),
            string id when id.StartsWith("web-",StringComparison.Ordinal)=>WebGameAdapter.Storage(exe),
            _=>null
        };
        if(game.AdapterId is "unity-mono" or "unity-il2cpp")
            return Current(Path.Combine(root,".fusion-unity-embedded-install.json"));
        if(folder==null)return true;
        if(game.AdapterId?.StartsWith("web-",StringComparison.Ordinal)==true&&LooseElectronGameAdapter.HasRecord(exe))
            return Current(Path.Combine(folder,"electron-loose","install.json"));
        return Current(Path.Combine(folder,"install.json"));

        bool Current(string path)=>!File.Exists(path)||crashUtc>=File.GetLastWriteTimeUtc(path);
    }

    internal static bool HasCrashHint(GameInfo game)
    {
        var receipt=CrashReceipt(game);
        if(WindowsLoaderCrashHistory.HasCrash(game))return true;
        if(!File.Exists(receipt))return false;
        try
        {
            using var doc=JsonDocument.Parse(File.ReadAllBytes(receipt));
            if(!doc.RootElement.TryGetProperty("build",out var build)||build.GetString()!=GameComponentSafety.Inspect(game).Build)return false;
            var when=doc.RootElement.TryGetProperty("at",out var at)&&at.ValueKind==JsonValueKind.String&&at.TryGetDateTimeOffset(out var end)
                ?end.UtcDateTime:File.GetLastWriteTimeUtc(receipt);
            return CurrentInstallation(game,when);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return false;}
    }
    internal static string CrashReceipt(GameInfo game)=>Path.Combine(AppDataPaths.Root,"diagnostics","component-exits",GameComponentSafety.Key(game.ExePath)+".json");
    internal static byte[] Latest(GameInfo game,string name)=>name switch {
        RenpyGameAdapter.ScriptName=>Encoding.UTF8.GetBytes(RenpyGameAdapter.Payload()),
        RpgMakerDataAdapter.ScriptName=>Encoding.UTF8.GetBytes(RpgMakerDataAdapter.Payload()),
        GodotGameAdapter.Script=>Resource(game.AdapterId=="godot3"?"Fusion.GodotTranslationBridge.gd":"Fusion.Godot4TranslationBridge.gd",true),
        _=>Resource(Lua.Single(x=>x.File==name).Resource)};
}
