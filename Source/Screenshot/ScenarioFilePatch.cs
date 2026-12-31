using System.Security.Cryptography;
namespace ScreenshotTranslationUiTester;

// A one-session translation of external, structurally verified text files.
// Every file must match the bytes we actually parsed, including before commit.
internal sealed class ScenarioFilePatch(GameInfo game)
{
    internal const string Payload="scenario-text-v1";
    internal const string Boundary="可预译外置对白。添加补丁后启动游戏，选择目标语言。退出游戏后自动还原。";
    internal static bool Handles(GameInfo game)=>game.Engine is AirLanguageCatalog.Engine or ExternalLocaleCatalog.Cocos or ExternalLocaleCatalog.Love or LcfScenario.Engine or CatSceneCatalog.Engine or "Artemis"||
        game.Engine=="GameMaker"&&game.AdapterId!="gamemaker"||
        game.Engine=="Unity Mono"&&(HasRecord(game)||UnityMenuResource.Supports(game));
    internal static bool CanOffer(GameInfo game)=>Handles(game)&&(HasRecord(game)||
        (game.Engine switch
        {
            ExternalLocaleCatalog.Cocos or ExternalLocaleCatalog.Love=>ExternalLocaleCatalog.Matches(game),
            AirLanguageCatalog.Engine=>AirLanguageCatalog.Matches(game),
            CatSceneCatalog.Engine=>CatSceneCatalog.CanPatch(game),
            LcfScenario.Engine=>LcfScenario.CanPatch(game),
            "Artemis"=>!ArtemisScenario.HasLive(game)&&ArtemisScenario.CanPatch(game),
            "Unity Mono"=>true, // Handles already validated the player profile.
            _=>GameMakerEventText.Detect(game.ExePath)
        }));
    internal static string? Hint(GameInfo? game)
    {
        if(game is null)return null;
        if(game.AdapterId is GalRuntime.Artemis or GalRuntime.Kiri or KiriLivePatch.Id or ArtemisScenario.LiveId)return null;
        if(game.Details is ArtemisScenario.AstNotice or ArtemisScenario.LayoutNotice or KiriScenario.SignatureNotice or KiriScenario.ProtectedNotice)
            return game.Details;
        if(KiriScenario.Supports(game.Engine))return game.Details==ScenarioCatalog.Plain?ScenarioCatalog.Plain:KiriScenario.Boundary;
        return !CanOffer(game)?null:game.Engine switch
        {
            ExternalLocaleCatalog.Cocos or ExternalLocaleCatalog.Love or AirLanguageCatalog.Engine=>ExternalLocaleCatalog.Boundary,
            "GameMaker" when GameMakerFontTable.Detect(game.ExePath)=>ExternalLocaleCatalog.Boundary,
            CatSceneCatalog.Engine=>CatSceneCatalog.Boundary,
            LcfScenario.Engine=>LcfScenario.Boundary,
            "Artemis"=>ArtemisScenario.Boundary,
            "Unity Mono"=>UnityMenuResource.Hint,
            _=>Boundary
        };
    }
    internal static string Record(GameInfo game)=>Path.Combine(WebGameAdapter.Storage(game.ExePath),"scenario-text","install.json");
    internal static bool HasRecord(GameInfo game)=>File.Exists(Record(game));
    internal static Dictionary<string,string> Originals(GameInfo game)=>OwnedGameFiles.ScenarioOriginals(game.ExePath,Record(game));
    private readonly Dictionary<string,byte[]> changes=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> expected=new(StringComparer.OrdinalIgnoreCase);
    private long size;
    private readonly HashSet<string> created=new(StringComparer.OrdinalIgnoreCase);
    internal void Add(string absolute,byte[]? raw,byte[] modified)
    {
        if(raw==null&&(File.Exists(absolute)||Directory.Exists(absolute)))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        if(raw!=null&&raw.AsSpan().SequenceEqual(modified))return;
        string relative=Path.GetRelativePath(Path.GetDirectoryName(game.ExePath)!,absolute);
        int limit=ScenarioCatalog.Limit;
        bool unity=game.Engine=="Unity Mono" && raw!=null && changes.Count==0 &&
            Path.GetFileName(absolute)=="data.unity3d" && UnityEmbeddedAdapter.Detect(game.ExePath) is {} player &&
            Path.Combine(player.DataRoot,"data.unity3d").Equals(absolute,StringComparison.OrdinalIgnoreCase);
        if(unity)limit=UnityMenuResource.MaxSize;
        if(game.Engine=="Artemis"&&raw==null&&relative==Path.Combine("system","fusion-text.otf"))
        {
            var bundled=Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker","bridge-font.otf");
            var originalFont=File.ReadAllBytes(bundled);
            if(!modified.AsSpan().SequenceEqual(originalFont)&&
                !modified.AsSpan().SequenceEqual(ArtemisLegacyFont.Render(originalFont)))throw new InvalidDataException();
            limit=64*1024*1024;
        }
        if(changes.Count>=4096||relative.Length>480||modified.Length==0||modified.Length>limit||
            (size+=modified.Length)>(unity?UnityMenuResource.MaxSize:128*1024*1024)||
            !GameMakerGameAdapter.InGame(game.ExePath,relative).Equals(absolute,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        changes.Add(relative,modified);
        if(raw==null)created.Add(relative);
        else expected.Add(relative,Convert.ToHexString(SHA256.HashData(raw)));
    }
    private static void Stopped(GameInfo game)
    {
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)
            throw new IOException(UiLanguage.Text("请先退出游戏，再准备或恢复翻译。"));
    }
    internal static void Restore(GameInfo game)=>OwnedGameFiles.Restore(game.ExePath,Record(game),()=>Stopped(game));
    internal static void Change(GameInfo game,bool restore,IReadOnlyDictionary<string,string> map,string source,CancellationToken token)
    {
        if(restore){Restore(game);return;}
        Stopped(game);
        if(!CanOffer(game)||HasRecord(game))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        var plan=new ScenarioFilePatch(game);
        if(game.Engine==LcfScenario.Engine)LcfScenario.Prepare(game,map,plan,token);
        else if(game.Engine==CatSceneCatalog.Engine)CatSceneCatalog.Prepare(game,map,plan,token);
        else if(game.Engine=="Artemis")
        {
            if(ArtemisScenario.HasLive(game))throw new InvalidDataException();
            ArtemisScenario.Prepare(game,map,plan,token);
        }
        else if(game.Engine is ExternalLocaleCatalog.Cocos or ExternalLocaleCatalog.Love)ExternalLocaleCatalog.Prepare(game,source,map,plan,token);
        else if(game.Engine==AirLanguageCatalog.Engine)AirLanguageCatalog.Prepare(game,source,map,plan,token);
        else if(game.Engine=="Unity Mono")UnityMenuResource.Prepare(game,map,plan,token);
        else GameMakerEventText.Prepare(game,source,map,plan,token);
        token.ThrowIfCancellationRequested();
        if(plan.changes.Count==0)throw new IOException(UiLanguage.Text("脚本不完整、重名或没有可用译文，未写入。"));
        OwnedGameFiles.Install(game.ExePath,Record(game),Payload,plan.changes,plan.created,()=>
        {
            Stopped(game);
            if(game.Engine==AirLanguageCatalog.Engine&&!AirLanguageCatalog.Unsigned(game.ExePath))throw new InvalidDataException();
        },plan.expected);
    }
}
