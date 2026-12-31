using System.Diagnostics;

namespace ScreenshotTranslationUiTester;

// Resolve again on launch. The short cache is for WPF refreshes only.
internal static class SteamTranslationLaunch
{
    internal const string Unavailable="当前游戏没有可用的 Steam 翻译启动方式，请检查安装位置和组件。";
    private sealed record Probe(string Path,string? Adapter,long Until,string? Id,string? WolfOption);
    private static Probe? last;
    internal static string RequireId(string exe)=>File.Exists(exe)&&NativeGameSessionFiles.SteamAppIdFor(exe) is {} app?app:throw new IOException(Unavailable);
    private static Probe Inspect(GameInfo game,bool refresh)
    {
        var path=game.ExePath;
        if(!refresh&&last is {} saved&&saved.Path==path&&saved.Adapter==game.AdapterId&&Environment.TickCount64<saved.Until)return saved;
        string? id=null,option=null;
        try
        {
            if(File.Exists(path)&&NativeGameSessionFiles.SteamAppIdFor(path) is {} app)
            {
                bool valid=game.AdapterId switch
                {
                    "unity-mono"=>UnityEmbeddedAdapter.Detect(path) is { Backend:"Mono" } mono&& !UnityMonoLaunchPath.NeedsAlias(mono),
                    "unity-il2cpp"=>UnityEmbeddedAdapter.Detect(path) is { Backend:"IL2CPP" } il2cpp&&UnityEmbeddedPayload.Supports(il2cpp),
                    "godot3" or "godot4"=>GodotGameAdapter.Detect(path)?.AdapterId==game.AdapterId,
                    "unreal"=>UnrealGameAdapter.Detect(path) is {} ue&&UnrealGameAdapter.Candidate(ue)
                        &&File.Exists(ue.Runtime)&&NativeGameSessionFiles.SteamAppIdFor(ue.Runtime)==app,
                    GalRuntime.Artemis or GalRuntime.Kiri=>GalRuntime.Available()&&GalRuntime.Family(game)==game.AdapterId,
                    KiriLivePatch.Id=>KiriLivePatch.HasRecord(game)?KiriLivePatch.IsInstalled(game):KiriLivePatch.Candidate(game)&&KiriDrawing.Read(path)==null,
                    ArtemisScenario.LiveId=>ArtemisScenario.HasLive(game)?ArtemisScenario.Installed(game):ArtemisScenario.CanLive(game),
                    "wolf"=>WolfGameAdapter.Candidate(path)&&(option=WolfSteamLaunch.Option(app))!=null,
                    "renpy"=>RenpyGameAdapter.Detect(path)!=null,
                    "web-construct" or "web-construct2" or "web-gdevelop" or "web-tyrano" or "web-vnmaker" or "web-choicescript" or "web-rpg" =>
                        WebGameAdapter.Detect(path) is {Candidate:true,Host:"NW.js"} web&&WebGameAdapter.AdapterId(web)==game.AdapterId,
                    "rpg-maker-mv" or "rpg-maker-mz"=>RpgMakerDataAdapter.Detect(path)!=null,
                    "gamemaker"=>GameMakerGameAdapter.Detect(path) is { Candidate:true },
                    "defold"=>DefoldTextCatalog.Detect(path)!=null&&DefoldGameAdapter.Candidate(path),
                    _=>false
                };
                if(valid)id=app;
            }
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        return last=new(path,game.AdapterId,Environment.TickCount64+3000,id,option);
    }
    internal static string? WolfOption(GameInfo game)=>game.AdapterId=="wolf"?Inspect(game,false).WolfOption:null;
    internal static bool Available(GameInfo game,string? configured=null,bool refresh=false)
    {
        if(game.Support!=SupportLevel.Candidate&&game.AdapterId is not ("renpy" or "rpg-maker-mv" or "rpg-maker-mz"))return false;
        var probe=Inspect(game,refresh);
        return probe.Id!=null&&(probe.WolfOption is null||probe.WolfOption==configured);
    }

    internal static void Configure(IEmbeddedTranslationConnection connection,bool viaSteam)
    {
        switch(connection)
        {
            case RpgGameDataConnection pipe:pipe.SteamLaunch=viaSteam;break;
            case GameMakerTranslationConnection maker:maker.SteamLaunch=viaSteam;break;
            case DefoldTranslationConnection defold:defold.SteamLaunch=viaSteam;break;
            case GodotTranslationConnection godot:godot.SteamLaunch=viaSteam;break;
            case WebTranslationConnection web:web.SteamLaunch=viaSteam;break;
            case UnrealTranslationConnection unreal:unreal.SteamLaunch=viaSteam;break;
            case ArtemisLiveConnection artemis:artemis.SteamLaunch=viaSteam;break;
            case GalRuntimeConnection gal:gal.SteamLaunch=viaSteam;break;
            case KiriLiveConnection kag:kag.SteamLaunch=viaSteam;break;
            case WolfTranslationConnection wolf:wolf.SteamLaunch=viaSteam;break;
            default:if(viaSteam)throw new IOException(Unavailable);break;
        }
    }

    // Steam must launch Defold with the component's project file. Never pass
    // per-session credentials, change launch preferences or replace game.projectc.
    internal static ProcessStartInfo ProjectStart(string client,string appId,string project)
    {
        if(!uint.TryParse(appId,out var id)||id==0||appId!=id.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ||!Path.IsPathFullyQualified(project)||Path.GetFileName(project)!="game.projectc"||!File.Exists(project))
            throw new IOException("翻译资源不完整或游戏已更新，请重新应用翻译。");
        var start=new ProcessStartInfo(client){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(client)};
        start.ArgumentList.Add("-applaunch");
        start.ArgumentList.Add(appId);
        start.ArgumentList.Add(project);
        return start;
    }
    internal static ProcessStartInfo GameMakerStart(string client,string appId,string exe,string session)
    {
        if(!Guid.TryParseExact(session,"N",out var nonce)||nonce.ToString("N")!=session||
            !Path.IsPathFullyQualified(exe)||!File.Exists(exe)||NativeGameSessionFiles.SteamAppIdFor(exe)!=appId)
            throw new IOException("无法通过 Steam 启动游戏。请确认 Steam 已安装并登录，然后重试。");
        string resource=GameMakerGameAdapter.InGame(exe,GameMakerGameAdapter.Patched);
        if(!File.Exists(resource))throw new IOException("翻译资源不完整或游戏已更新，请重新应用翻译。");
        var start=new ProcessStartInfo(client){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(client)};
        start.ArgumentList.Add("-applaunch");
        start.ArgumentList.Add(appId);
        start.ArgumentList.Add("-game");
        start.ArgumentList.Add(resource);
        // This is an opaque directory identifier. No bridge secret, cache or
        // provider settings are passed through Steam or its launch history.
        start.ArgumentList.Add("--fusion-session="+session);
        return start;
    }
    internal static void LaunchGameMaker(string appId,string exe,string session)
    {
        using var started=Process.Start(GameMakerStart(Client(),appId,exe,session))??throw new IOException("未能启动游戏。");
    }
    internal static void LaunchProject(string appId,string project)
    {
        using var started=Process.Start(ProjectStart(Client(),appId,project))??throw new IOException("未能启动游戏。");
    }
    private static string Client()
    {
        const string failed="无法通过 Steam 启动游戏。请确认 Steam 已安装并登录，然后重试。";
        string? client=Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamExe",null) as string;
        if(string.IsNullOrEmpty(client)||!Path.IsPathFullyQualified(client)
            ||!Path.GetFileName(client).Equals("steam.exe",StringComparison.OrdinalIgnoreCase)
            ||!UnitySteamLaunch175.HasRuntime(Path.GetFullPath(client),DateTime.MinValue,-1))throw new IOException(failed);
        return Path.GetFullPath(client);
    }

    internal static string[] ScriptKeys(bool renpy)
    {
        string prefix=renpy?"FUSION_RENPY_":"FUSION_RPG_";
        string[] specific=renpy?["CURSOR_LOG","DATA_LOG"]:["DATA_ROOT","LOG"];
        return new[]{"PIPE","SECRET","RECONNECT","TRANSLATION_START","STARTUP_FILE"}.Concat(specific)
            .Select(v=>prefix+v).Concat(["FUSION_GAME_FONT_PATH","FUSION_GAME_FONT_FAMILY","FUSION_GAME_FONT_INDEPENDENT"]).ToArray();
    }
}
