namespace ScreenshotTranslationUiTester;

// Registered adapters share the desktop translation queue and lifecycle.
internal static class EmbeddedGameAdapters
{
    internal static EmbeddedTextSyntax TextSyntax(GameInfo game)=>game.AdapterId=="renpy"?EmbeddedTextSyntax.Renpy:Handles(game)?Options(game).Syntax:
        game.AdapterId?.StartsWith("rpg-maker-",StringComparison.Ordinal)==true?EmbeddedTextSyntax.Rpg:(OfflineResourceCatalog181.Supports(game)||VisionaireCatalog183.Supports(game))?EmbeddedTextSyntax.Resource:EmbeddedTextSyntax.Generic;
    internal static bool Handles(GameInfo? game)=>game?.AdapterId is GalRuntime.Artemis or GalRuntime.Kiri or ArtemisScenario.LiveId or KiriLivePatch.Id or "visionaire" or "godot3" or "godot4" or "unity-mono" or "unity-il2cpp" or "unreal" or "gamemaker" or "web-rpg" or "web-construct" or "web-construct2" or "web-gdevelop" or "web-tyrano" or "web-vnmaker" or "web-choicescript" or ElectronDialogueCatalog.Id or "defold" or "wolf" or "yukar-bakin" or "rgss";
    private static bool Web(GameInfo game)=>game.AdapterId is "web-rpg" or "web-construct" or "web-construct2" or "web-gdevelop" or "web-tyrano" or "web-vnmaker" or "web-choicescript" or ElectronDialogueCatalog.Id;
    private static bool Unity(GameInfo game)=>game.AdapterId is "unity-mono" or "unity-il2cpp";
    private static NotSupportedException Unsupported(GameInfo game,string operation)=>
        new(UiLanguage.FormatTemplate("引擎 {0} 不支持此操作（{1}）。",game.AdapterId??game.Engine,operation));
    internal static bool HasTransferred(GameInfo game)=>game.AdapterId switch
    {
        GalRuntime.Artemis or GalRuntime.Kiri or ArtemisScenario.LiveId or KiriLivePatch.Id=>false,
        "godot3" or "godot4"=>GodotGameAdapter.HasTransferred(game.ExePath),
        _ when Web(game)=>WebGameAdapter.HasTransferred(game.ExePath),
        "wolf"=>WolfGameAdapter.HasTransferred(game.ExePath),
        "defold"=>DefoldGameAdapter.HasTransferred(game.ExePath),
        "rgss"=>RgssGameAdapter.HasTransferred(game.ExePath),
        "yukar-bakin"=>YukarGameAdapter.HasTransferred(game.ExePath),
        "visionaire"=>VisionaireGameAdapter184.HasTransferred(game.ExePath),
        "gamemaker"=>GameMakerGameAdapter.HasTransferred(game.ExePath),
        "unreal"=>UnrealGameAdapter.HasTransferred(game.ExePath),
        "unity-mono" or "unity-il2cpp"=>UnityEmbeddedAdapter.HasTransferred(game.ExePath),
        _=>throw Unsupported(game,nameof(HasTransferred))
    };
    internal static bool Godot(GameInfo game)=>game.AdapterId is "godot3" or "godot4";
    internal static bool HasRecord(GameInfo game)=>GalRuntime.Handles(game.AdapterId)?false:game.AdapterId==ArtemisScenario.LiveId?ArtemisScenario.HasLive(game):game.AdapterId==KiriLivePatch.Id?KiriLivePatch.HasRecord(game):game.AdapterId=="visionaire"?VisionaireGameAdapter184.HasRecord(game.ExePath):game.AdapterId=="rgss"?RgssGameAdapter.HasRecord(game.ExePath):game.AdapterId=="yukar-bakin"?YukarGameAdapter.HasRecord(game.ExePath):game.AdapterId=="wolf"?WolfGameAdapter.HasRecord(game.ExePath):game.AdapterId=="defold"?DefoldGameAdapter.HasRecord(game.ExePath):game.AdapterId==ElectronDialogueCatalog.Id?ElectronDialogueCatalog.Registered(game.ExePath):Web(game)?WebGameAdapter.HasRecord(game.ExePath):game.AdapterId=="gamemaker"?GameMakerGameAdapter.HasRecord(game.ExePath):game.AdapterId=="unreal"?UnrealGameAdapter.HasRecord(game.ExePath):Godot(game)?GodotGameAdapter.HasRecord(game.ExePath):Unity(game)?UnityEmbeddedAdapter.HasRecord(game.ExePath):throw Unsupported(game,nameof(HasRecord));
    internal static bool IsInstalled(GameInfo game)=>GalRuntime.Handles(game.AdapterId)?GalRuntime.Available():game.AdapterId==ArtemisScenario.LiveId?ArtemisScenario.Installed(game):game.AdapterId==KiriLivePatch.Id?KiriLivePatch.IsInstalled(game):game.AdapterId=="visionaire"?VisionaireGameAdapter184.IsInstalled(game.ExePath):game.AdapterId=="rgss"?RgssGameAdapter.IsInstalled(game.ExePath):game.AdapterId=="yukar-bakin"?YukarGameAdapter.IsInstalled(game.ExePath):game.AdapterId=="wolf"?WolfGameAdapter.IsInstalled(game.ExePath):game.AdapterId=="defold"?DefoldGameAdapter.IsInstalled(game.ExePath):game.AdapterId==ElectronDialogueCatalog.Id?ElectronDialogueCatalog.Registered(game.ExePath):Web(game)?WebGameAdapter.IsInstalled(game.ExePath):game.AdapterId=="gamemaker"?GameMakerGameAdapter.IsInstalled(game.ExePath):game.AdapterId=="unreal"?UnrealGameAdapter.IsInstalled(game.ExePath):Godot(game)?GodotGameAdapter.IsInstalled(game.ExePath):Unity(game)?UnityEmbeddedAdapter.IsInstalled(game.ExePath):throw Unsupported(game,nameof(IsInstalled));
    internal static string InspectionStamp(GameInfo game)
    {
        if(GalRuntime.Handles(game.AdapterId))return game.AdapterId+"|"+GalRuntime.Available();
        if(game.AdapterId==ArtemisScenario.LiveId)return ArtemisScenario.LiveStamp(game);
        if(game.AdapterId==KiriLivePatch.Id)return KiriLivePatch.Stamp(game);
        if(game.AdapterId=="visionaire")return VisionaireGameAdapter184.InspectionStamp(game.ExePath);
        if(game.AdapterId=="rgss")return RgssGameAdapter.InspectionStamp(game.ExePath);
        if(game.AdapterId=="yukar-bakin")return YukarGameAdapter.InspectionStamp(game.ExePath);
        if(game.AdapterId=="wolf")return WolfGameAdapter.InspectionStamp(game.ExePath);
        if(game.AdapterId=="defold")return DefoldGameAdapter.InspectionStamp(game.ExePath);
        if(Web(game))return WebGameAdapter.InspectionStamp(game.ExePath);
        if(game.AdapterId=="gamemaker")return GameMakerGameAdapter.InspectionStamp(game.ExePath);
        if(game.AdapterId=="unreal")return UnrealGameAdapter.InspectionStamp(game.ExePath);
        if(Unity(game))return UnityEmbeddedAdapter.InspectionStamp(game.ExePath);
        if(!Godot(game))throw Unsupported(game,nameof(InspectionStamp));
        string root=Path.GetDirectoryName(game.ExePath)!;
        return game.ExePath+"|"+string.Join("|",new[]{Path.Combine(GodotGameAdapter.Storage(game.ExePath),"install.json"),Path.Combine(root,GodotGameAdapter.Script),Path.Combine(root,"override.cfg")}
            .Select(path=>{var f=new FileInfo(path);return f.Exists?f.Length+":"+f.LastWriteTimeUtc.Ticks:"missing";}));
    }
    internal static void Install(GameInfo game,bool prepareUnrealCatalog=true){if(GalRuntime.Handles(game.AdapterId))GalRuntime.Check(game);else if(game.AdapterId==ArtemisScenario.LiveId)ArtemisScenario.InstallLive(game);else if(game.AdapterId==KiriLivePatch.Id)KiriLivePatch.Install(game);else if(game.AdapterId=="visionaire")VisionaireGameAdapter184.Install(game.ExePath);else if(game.AdapterId=="rgss")RgssGameAdapter.Install(game.ExePath);else if(game.AdapterId=="yukar-bakin")YukarGameAdapter.Install(game.ExePath);else if(game.AdapterId=="wolf")WolfGameAdapter.Install(game.ExePath);else if(game.AdapterId=="defold")DefoldGameAdapter.Install(game.ExePath);else if(game.AdapterId==ElectronDialogueCatalog.Id)ElectronDialogueCatalog.Register(game.ExePath);else if(Web(game))WebGameAdapter.Install(game.ExePath);else if(game.AdapterId=="gamemaker")GameMakerGameAdapter.Install(game.ExePath);else if(game.AdapterId=="unreal")UnrealGameAdapter.Install(game.ExePath,prepareUnrealCatalog);else if(Godot(game))GodotGameAdapter.Install(game.ExePath);else if(Unity(game))UnityEmbeddedAdapter.Install(game.ExePath);else throw Unsupported(game,nameof(Install));}
    internal static void Restore(GameInfo game){if(GalRuntime.Handles(game.AdapterId))return;if(game.AdapterId==ArtemisScenario.LiveId)ArtemisScenario.RemoveLive(game);else if(game.AdapterId==KiriLivePatch.Id)KiriLivePatch.Restore(game);else if(game.AdapterId=="visionaire")VisionaireGameAdapter184.Restore(game.ExePath);else if(game.AdapterId=="rgss")RgssGameAdapter.Restore(game.ExePath);else if(game.AdapterId=="yukar-bakin")YukarGameAdapter.Restore(game.ExePath);else if(game.AdapterId=="wolf")WolfGameAdapter.Restore(game.ExePath);else if(game.AdapterId=="defold")DefoldGameAdapter.Restore(game.ExePath);else if(game.AdapterId==ElectronDialogueCatalog.Id)ElectronDialogueCatalog.Forget(game.ExePath);else if(Web(game))WebGameAdapter.Restore(game.ExePath);else if(game.AdapterId=="gamemaker")GameMakerGameAdapter.Restore(game.ExePath);else if(game.AdapterId=="unreal")UnrealGameAdapter.Restore(game.ExePath);else if(Godot(game))GodotGameAdapter.Restore(game.ExePath);else if(Unity(game))UnityEmbeddedAdapter.Restore(game.ExePath);else throw Unsupported(game,nameof(Restore));}
    internal static IEmbeddedTranslationConnection Connect(GameInfo game,bool deferUnrealCatalog=false)=>GalRuntime.Handles(game.AdapterId)?new GalRuntimeConnection(game):game.AdapterId==ArtemisScenario.LiveId?new ArtemisLiveConnection(game):game.AdapterId==KiriLivePatch.Id?new KiriLiveConnection(game):game.AdapterId=="visionaire"?new VisionaireTranslationConnection184(game.ExePath):game.AdapterId=="rgss"?new RgssTranslationConnection(game.ExePath):game.AdapterId=="yukar-bakin"?new YukarTranslationConnection(game.ExePath):game.AdapterId=="wolf"?new WolfTranslationConnection(game.ExePath):game.AdapterId=="defold"?new DefoldTranslationConnection(game.ExePath):game.AdapterId==ElectronDialogueCatalog.Id?new ElectronDisplaySession(game.ExePath):Web(game)?new WebTranslationConnection(game.ExePath):game.AdapterId=="gamemaker"?new GameMakerTranslationConnection(game.ExePath):game.AdapterId=="unreal"?new UnrealTranslationConnection(game.ExePath,deferUnrealCatalog):Godot(game)?new GodotTranslationConnection(game.ExePath):Unity(game)?new RpgGameDataConnection(game.ExePath,"UNITY"):throw Unsupported(game,nameof(Connect));
    internal static bool HasMailbox(GameInfo game)=>Handles(game)&&game.AdapterId is not (GalRuntime.Artemis or GalRuntime.Kiri or ElectronDialogueCatalog.Id or ArtemisScenario.LiveId or KiriLivePatch.Id);
    internal static IResumableTranslationMailbox Resume(GameInfo game,TranslationMailbox resume)=>game.AdapterId switch
    {
        "unity-mono" or "unity-il2cpp"=>new RpgGameDataConnection(game.ExePath,"UNITY",resume),
        "visionaire"=>new VisionaireTranslationConnection184(game.ExePath,resume),
        "rgss"=>new RgssTranslationConnection(game.ExePath,resume:resume),
        "yukar-bakin"=>new YukarTranslationConnection(game.ExePath,resume),
        "wolf"=>new WolfTranslationConnection(game.ExePath,resume),
        "defold"=>new DefoldTranslationConnection(game.ExePath,resume),
        "gamemaker"=>new GameMakerTranslationConnection(game.ExePath,resume),
        "unreal"=>new UnrealTranslationConnection(game.ExePath,true,resume),
        _ when Web(game)&&game.AdapterId!=ElectronDialogueCatalog.Id=>new WebTranslationConnection(game.ExePath,resume),
        _ when Godot(game)=>new GodotTranslationConnection(game.ExePath,resume),
        _=>throw Unsupported(game,nameof(Resume))
    };
    internal static EmbeddedTranslationOptions Options(GameInfo game)=>Handles(game)?BuildOptions(game) with {Adapter=game.AdapterId!}:throw Unsupported(game,nameof(Options));
    private static EmbeddedTranslationOptions BuildOptions(GameInfo game)=>GalRuntime.Handles(game.AdapterId)?new(EmbeddedTextSyntax.Resource,false,ForegroundBatchSize:1){SupportsDormantHost=false}:game.AdapterId is ArtemisScenario.LiveId or KiriLivePatch.Id?new(EmbeddedTextSyntax.Resource,false,DesktopCatalog:token=>Task.Run(()=>ScenarioCatalog.Read(game,token,default,""),token),StartupCache:true):game.AdapterId=="visionaire"?VisionaireTranslationConnection184.SessionOptions(game):game.AdapterId=="rgss"?new(EmbeddedTextSyntax.Rpg,false,DesktopCatalog:token=>Task.Run(()=>RgssTextCatalog.Read(game.ExePath,token),token),StartupCache:true):game.AdapterId=="yukar-bakin"?YukarTranslationConnection.SessionOptions():game.AdapterId=="wolf"?new(EmbeddedTextSyntax.Wolf,false,DesktopCatalog:token=>Task.Run(()=>WolfGameAdapter.ReadCatalog(game.ExePath,token),token),StartupCache:true){DisplayBoundaryWhitespace=true,SupplementalDesktopCatalog=token=>Task.Run(()=>WolfGameAdapter.ReadCatalog(game.ExePath,token,collect:true),token)}:game.AdapterId=="defold"?new(EmbeddedTextSyntax.Generic,false,DesktopCatalog:token=>Task.Run(()=>DefoldGameAdapter.ReadCatalog(game.ExePath,token),token),StartupCache:true):Web(game)?new(game.AdapterId=="web-rpg"?EmbeddedTextSyntax.Rpg:EmbeddedTextSyntax.Generic,false,ConfiguredDesktopCatalog:(settings,token)=>Task.Run(()=>WebTextCatalog.Read(game.ExePath,token,settings.SourceLanguage,preferredLanguage:settings.CatalogLanguageHint),token),StartupCache:true){SupportsDormantHost=game.AdapterId!=ElectronDialogueCatalog.Id}:game.AdapterId=="gamemaker"?new(EmbeddedTextSyntax.Generic,false,DesktopCatalog:token=>Task.Run(()=>GameMakerGameAdapter.ReadCatalog(game.ExePath,token),token),StartupCache:true):new(EmbeddedTextSyntax.Generic,true,
        CatalogBoundOnly:game.AdapterId=="unreal",
        ConfiguredDesktopCatalog:Godot(game)||game.AdapterId=="unreal"?null:
            (settings,token)=>Task.Run(()=>UnityEmbeddedCatalog.Read(game.ExePath,token,settings),token),
        StartupCache:true){RemoteActiveSources=Godot(game)};
}

