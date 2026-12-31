using System.Text;

namespace ScreenshotTranslationUiTester;

internal enum OfflineResourceState { Ready, Unsupported, Missing, Unavailable }

// Describes the selected resource format, not extraction coverage or in-game
// verification. Consumers use this same result before offering or doing work.
internal sealed record OfflineTranslationCapability(OfflineResourceState State, string ResourcePath, string Format, string Reason)
{
    public bool CanRead => State == OfflineResourceState.Ready;
    public bool CanPrepare => CanRead;
    public bool SupportsEmbeddedAsset => CanRead && CanAttach;
    internal bool CanAttach { get; init; }=true;
    internal string OfflineUse => Format == "VIS3" && CanRead
        ? "老版 Visionaire 仅在通过 Fusion 启动翻译时显示游戏内译文。"
        : "可读取文本并准备译文。游玩时可使用屏幕翻译。";
    public bool CanExport => CanRead;
    public string Summary => CanRead && ResourcePath.Length > 0
        ? $"{Format} 主资源：{ResourcePath}" : Reason;
    internal void RequireReadable()
    {
        if (!CanRead) throw new IOException(Reason);
    }
}

internal static class OfflineTranslationCapabilities
{
    internal const string RuntimeScan = "可以扫描原文。能否预译取决于实际读到的文本。";
    internal const string NoReader = "此引擎暂无离线读取接入；该任务不会启动游戏或自动切换屏幕翻译。";
    internal static bool TracksMainResource(string engine) => engine is "Visionaire Studio" or "GameMaker";

    internal static bool TracksOfflineResource(GameInfo game) => TracksMainResource(game.Engine) || game.AdapterId is "renpy" or "godot3" or "godot4";

    internal static OfflineTranslationCapability Inspect(GameInfo game)
    {
        // The optional player reads the current page. An independent reader
        // can still find loose scenarios next to packaged or signed data.
        // Neither the player nor an available scan permits an asset patch.
        if(game.NeedsGalComponent||
           (game.AdapterId==GalRuntime.Kiri&&KiriScenario.Supports(game.Engine))||
           (game.AdapterId==GalRuntime.Artemis&&game.Engine=="Artemis"))
            return new(OfflineResourceState.Ready,"","",RuntimeScan){CanAttach=false};
        if(game.Engine==ScenarioCatalog.LegacyTyrano && game.AdapterId==null)
            return new(OfflineResourceState.Ready,game.ExePath,"TyranoScript",ScenarioCatalog.Plain){CanAttach=false};
        if(game.Engine==PygameDisplayCatalog.Engine)
            return new(OfflineResourceState.Ready,game.ExePath,"Pygame",ScenarioCatalog.Plain){CanAttach=false};
        if (game.Engine == "Visionaire Studio") return InspectVisionaire(game.ExePath);
        if (game.Engine == "GameMaker") return InspectGameMaker(game.ExePath);
        if (game.AdapterId == "renpy") return RenpyOfflineCatalog.Inspect(game.ExePath);
        if (game.AdapterId is "godot3" or "godot4") return GodotOfflineCatalog.Inspect(game.ExePath);
        if(KiriScenario.Supports(game.Engine)&&game.Details==ScenarioCatalog.Plain)
            return new(OfflineResourceState.Ready,game.ExePath,"TJS",ScenarioCatalog.Plain){CanAttach=false};
        if(KiriScenario.Supports(game.Engine)&&game.Details==KiriScenario.ProtectedNotice)
            return new(OfflineResourceState.Unavailable,"","XP3",KiriScenario.ProtectedNotice){CanAttach=false};
        if(game.Details is KiriScenario.SignatureNotice or ArtemisScenario.AstNotice or ArtemisScenario.LayoutNotice &&
           (KiriScenario.Supports(game.Engine)||game.Engine=="Artemis"))
            return new(OfflineResourceState.Ready,"","","已接入离线读取；提取范围以读取回执为准。"){CanAttach=false};
        bool supported = CatalogTranslationPreparation.RegisteredReader(game);
        return new(supported ? OfflineResourceState.Ready : OfflineResourceState.Unsupported, "", "",
            supported ? "已接入离线读取；提取范围以读取回执为准。" : NoReader);
    }

    internal static string TextBoundary(GameInfo game)
    {
        var capability = Inspect(game);
        return capability.CanRead && game.Engine == "Visionaire Studio" ? VisionaireCatalog183.Boundary : capability.Reason;
    }

    // A bounded header probe does not extract text, load old catalogues, write
    // caches or call translation providers. Re-run at each action boundary so
    // a cached engine identification cannot grant access to a changed resource.
    internal static OfflineTranslationCapability InspectVisionaire(string exe)
    {
        string path = "", format = "";
        try
        {
            path = VisionaireCatalog183.ArchivePath(exe);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[14];
            int count = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            format = count >= 4 && header[..4].ToArray().All(b => b is >= 32 and <= 126)
                ? Encoding.ASCII.GetString(header[..4]) : "未知格式";
            int directoryEnd = VisionaireCatalog183.ValidateHeader(header[..count], stream.Length);
            if (format == "VIS3")
                VisionaireCatalog183.LocatePlainVis3(stream, directoryEnd, CancellationToken.None);
            return new(OfflineResourceState.Ready, path, format, $"支持 {format} 离线读取、预译和导出，文本范围以读取结果为准。");
        }
        catch (FileNotFoundException e)
        {
            path = e.FileName ?? path;
            return new(OfflineResourceState.Missing, path, format, "找不到主资源文件：" + path);
        }
        catch (DirectoryNotFoundException)
        {
            return new(OfflineResourceState.Missing, path, format, "找不到游戏资源目录：" + Path.GetDirectoryName(exe));
        }
        catch (InvalidDataException e)
        {
            return new(OfflineResourceState.Unsupported, path, format,
                e.Message + (path.Length > 0 ? $"\n主资源：{path} · {format}" : ""));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return new(OfflineResourceState.Unavailable, path, format,
                "无法检查主资源：" + (path.Length > 0 ? path + "\n" : "") + e.Message);
        }
    }

    internal static OfflineTranslationCapability InspectGameMaker(string exe)
    {
        string path = "";
        try
        {
            path = GameMakerGameAdapter.InGame(exe, "data.win");
            var engine = GameMakerGameAdapter.ProbeResource(path);
            if(engine.CustomDrawing)
                return new(OfflineResourceState.Ready,path,$"GameMaker FORM / VM 字节码 {engine.Bytecode}",GameMakerGameAdapter.CustomDrawing){CanAttach=false};
            if (engine.Candidate)
                return new(OfflineResourceState.Ready, path, $"GameMaker FORM / VM 字节码 {engine.Bytecode}", GameMakerGameAdapter.CatalogBoundary);
            if(!engine.HasVmCode&&GameMakerEventText.Detect(exe))
                return GameMakerFontTable.Detect(exe)
                    ?new(OfflineResourceState.Ready,path,"GameMaker FORM / CSV",ExternalLocaleCatalog.Boundary){CanAttach=false}
                    :new(OfflineResourceState.Ready,path,"GameMaker FORM / TXT",ScenarioFilePatch.Boundary){CanAttach=false};
            if(GameMakerLocaleJson.HasExternalTable(path))
                return new(OfflineResourceState.Ready,path,GameMakerLocaleJson.Format,GameMakerGameAdapter.CatalogBoundary){CanAttach=false};
            string format = $"GameMaker FORM（字节码 {engine.Bytecode}）";
            string reason = engine.HasVmCode
                ? "当前 GameMaker 读取器支持 2.3+ 的 VM 字节码 17。"
                : "主资源中没有 VM 脚本（CODE），无法离线读取原文。";
            return new(OfflineResourceState.Unsupported, path, format, reason + "\n主资源：" + path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(OfflineResourceState.Missing, path, "", "找不到主资源文件：" + path);
        }
        catch (InvalidDataException e)
        {
            return new(OfflineResourceState.Unsupported, path, "", e.Message + "\n主资源：" + path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return new(OfflineResourceState.Unavailable, path, "", "无法检查 GameMaker 主资源：" + path + "\n" + e.Message);
        }
    }

    internal static void RequireResource(string exe, string engine)
    {
        if (engine == "Visionaire Studio") InspectVisionaire(exe).RequireReadable();
        if (engine == "GameMaker") InspectGameMaker(exe).RequireReadable();
    }
}
