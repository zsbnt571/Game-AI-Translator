using System.Text.Json;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private static bool RpgGallery(GameInfo game) =>
        game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz" or "web-rpg";

    private static bool HasGalleryAdapter(GameInfo game) => RpgGallery(game) || game.AdapterId is "renpy" or "unreal" or "godot4";

    private GameDataSession? GallerySession(GameInfo game)
    {
        if (game.AdapterId=="unreal") return UnrealGallerySession(game);
        if (!ModificationAuthorized(game)) return null;
        var session = game.AdapterId is "web-rpg" or "godot4"
            ? _embeddedTranslationSessions.GetValueOrDefault(game.ExePath)
            : ModificationSession(game);
        return session?.Connection.Connected == true ? session : null;
    }

    private bool GalleryCanStart(GameInfo game) =>
        CompactCurrent(game) && !_gameActionRunning && !_gameSessions.Get(game).Busy &&
        !_gameSessions.Get(game).LaunchPending && _desktopGameState?.Process == FusionGameProcessState.Stopped &&
        SameGame(_desktopGameState.Game.ExePath,game.ExePath);

    private async Task<string> ApplyGameGalleryAsync(bool open)
    {
        if (_selectedGame is not {} game || !CompactCurrent(game) || !HasGalleryAdapter(game)) return "";
        if (open && GallerySession(game) is null && GalleryCanStart(game))
        {
            if (game.AdapterId == "renpy") await LaunchScriptTranslationSessionAsync("modify");
            else if (game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz") await LaunchRpgSessionAsync("modify");
            else if (game.AdapterId=="unreal") await LaunchEmbeddedTranslationSessionAsyncFor(game,"gallery");
            else await ToggleCommonModificationAsync();
        }
        if (!CompactCurrent(game)) return "";
        if (GallerySession(game) is not {} session) return "请从 Fusion 开启修改并启动游戏，然后进入游戏自带的画廊或回想屋。";
        if (game.AdapterId == "unreal") return open ? await OpenUnrealGalleryAsync() : "";
        if (game.AdapterId == "renpy")
        {
            if (!open) return "";
            await RefreshRenpyDataAsync();
            if (!CompactCurrent(game) || !ReferenceEquals(session, GallerySession(game))) return "";
            if (NativeRenpy.GalleryRecords == 0) return "请打开游戏里的画廊，然后再点“全开画廊 / 回想”。当前尚未识别到登记的回想。";
            if (NativeRenpy.GalleryLocked == 0) return "已识别的画廊条目均已开启。";
            await WriteRenpyBatchAsync(true, gallery:true);
            return CompactCurrent(game) && ReferenceEquals(session, GallerySession(game)) ? RenpyHint : "";
        }
        var result = await session.Connection.RequestAsync(new(){["op"]="gallerySet",["value"]=open});
        if (!CompactCurrent(game) || !ReferenceEquals(session, GallerySession(game))) return "";
        if (result.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new IOException(error.GetString());
        if (!result.TryGetProperty("enabled",out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return "游戏组件尚未确认画廊状态。请保存并退出游戏，再从新版 Fusion 启动。";
        if (!open && !enabled.GetBoolean()) return "已恢复游戏原有的画廊条件。";
        if (game.AdapterId == "godot4" && enabled.GetBoolean())
        {
            int count = result.TryGetProperty("matched", out var matches) && matches.TryGetInt32(out var number) ? number : 0;
            return count > 0 ? UiLanguage.Format($"本页识别到 {count} 个画廊按钮，可以在游戏里点开。")
                : UiLanguage.Text("已开启本次画廊识别。进入游戏的画廊或回想页后，会自动开启识别到的条目。");
        }
        return enabled.GetBoolean() ? "本次游戏已开启画廊和回想。可在游戏内选择条目。" :
            "请进入游戏自带的画廊或回想屋，再点“全开画廊 / 回想”。当前画面尚未识别到支持的回想结构。";
    }
}
