namespace ScreenshotTranslationUiTester;

// State consumed by the native game workspace. These values never hold HWNDs
// or perform layout while a game status/translation task is being updated.
internal class DesktopLabelState
{
    internal string Text { get; set; } = "";
    internal bool Visible { get; set; } = true;
    internal Color ForeColor { get; set; }
}
internal sealed class DesktopActionState(string text) : DesktopLabelState
{
    internal bool Enabled { get; set; } = true;
    internal bool Primary { get; set; }
    internal string InitialText { get; } = text;
}
internal sealed class GameDetailPresentation
{
    internal DesktopLabelState EntryCoverage {get;}=new();
    internal DesktopActionState PrepareRemaining {get;}=new("提前补译…"){Text="提前补译…",Visible=false};
    internal bool SelectionPending, ScreenTranslationPrimary, TextPatchAvailable;
    internal bool Notes, Modifying, RpgModification, RenpyModification, NovelModification, UnsupportedModification, FileDetails;
    internal DesktopActionState Launch { get; } = new("启动游戏") { Text = "启动游戏" };
    internal DesktopActionState Return { get; } = new("返回游戏") { Text = "返回游戏" };
    internal DesktopActionState Restart { get; } = new("重启游戏") { Text = "重启游戏" };
    internal DesktopActionState Exit { get; } = new("退出游戏") { Text = "退出游戏", Visible = false, Enabled = false };
    internal DesktopActionState Rename { get; } = new("编辑名称") { Text = "编辑名称" };
    internal DesktopActionState CoverEdit { get; } = new("更换封面") { Text = "更换封面" };
    internal DesktopActionState Relink { get; } = new("重新定位") { Text="重新定位", Visible=false };
    internal DesktopLabelState MissingPath { get; } = new() { Visible=false };
    internal DesktopActionState FolderOpen { get; } = new("打开游戏文件夹") { Text = "打开游戏文件夹" };
    internal DesktopActionState NotesTab { get; } = new("游戏笔记") { Text = "游戏笔记" };
    internal int Section { get; set; } = 1;
    internal DesktopActionState TranslationTab { get; } = new("游戏翻译") { Text = "游戏翻译" };
    internal DesktopActionState ModificationTab { get; } = new("游戏修改") { Text = "游戏修改" };
    internal DesktopActionState CompactReturn { get; } = new("返回游戏") { Text = "返回游戏" };
    internal DesktopActionState CompactLaunch { get; } = new("启动游戏") { Text = "启动游戏" };
    internal DesktopActionState CompactRestart { get; } = new("重启游戏") { Text = "重启游戏" };
    internal DesktopActionState CompactExit { get; } = new("退出游戏") { Text = "退出游戏", Visible = false, Enabled = false };
    internal DesktopActionState CompactRename { get; } = new("编辑名称") { Text = "编辑名称" };
    internal DesktopActionState CompactMore { get; } = new("···") { Text = "···" };
    internal DesktopActionState ToggleTranslation { get; } = new("开启翻译") { Text = "开启翻译" };
    internal string? WolfSteamOption {get;set;}
    internal bool CanUseJapaneseLocale {get;set;}
    internal DesktopActionState SteamLaunch { get; } = new("Steam 启动") { Text = "Steam 启动", Visible=false };
    internal DesktopActionState SteamTranslateLaunch { get; } = new("Steam 翻译启动") { Text = "Steam 翻译启动", Visible=false };
    internal DesktopActionState TranslateLaunch { get; } = new("翻译并启动") { Text = "翻译并启动" };
    internal DesktopActionState MissingText { get; } = new("还没翻的") { Text = "还没翻的" };
    internal DesktopActionState PrepareText { get; } = new("离线预译") { Text = "离线预译" };
    internal DesktopActionState Restore { get; } = new(GameCleanup.Label(GameCleanupAction.Component)) { Text = GameCleanup.Label(GameCleanupAction.Component) };
    internal DesktopActionState Install { get; } = new("安装翻译组件") { Text = "安装翻译组件" };
    internal DesktopActionState Retry { get; } = new("重试失败项") { Text = "重试失败项" };
    internal DesktopActionState ScanKeyEdit { get; } = new("编辑") { Text = "编辑" };
    internal DesktopActionState ScreenTranslation { get; } = new("屏幕翻译并启动") { Text = "屏幕翻译并启动" };
    internal DesktopLabelState Badge { get; } = new();
    internal string? SourceNotice { get; set; }
    internal DesktopLabelState FontCapability { get; } = new();
    internal DesktopLabelState FontPreference { get; } = new();
    internal DesktopActionState FontEdit { get; } = new("更换字体") { Text = "更换字体" };
    internal DesktopLabelState RenderingCapability { get; } = new();
    internal DesktopLabelState SelectionLabel { get; } = new();
    internal DesktopLabelState Status { get; } = new();
    internal DesktopLabelState CompactTitle { get; } = new();
    internal DesktopLabelState TranslationStatus { get; } = new();
    internal DesktopLabelState LaunchTiming { get; } = new();
    internal DesktopLabelState ActionFeedback { get; } = new();
    internal DesktopActionState LoaderFolder { get; }=new("打开加载日志所在文件夹"){Text="打开加载日志所在文件夹",Visible=false};
    internal DesktopLabelState ScanKey { get; } = new();
    internal DesktopLabelState ScreenStatus { get; } = new();
    internal DesktopLabelState Diagnostic { get; } = new();
    internal readonly DesktopLabelState Info = new(), FileStatus = new(), Media = new(), CoverDetails = new(), Query = new(), Feedback = new(), Configuration = new(), Hint = new();
    internal bool CanOpenDiagnostic;
}

public sealed partial class MainForm
{
    internal GameDetailPresentation GameDetail { get; } = new();
    private static void SetLabelText(DesktopLabelState label,string value) => label.Text=value;
    private void RenderNativeGameSessionState()
    {
        if(_gameDetecting){GameDetail.SelectionPending=true;NotifyNativeGameDetailChanged();return;}
        GameDetail.SelectionPending=false;
        _ = PollIndependentGameSpeedAsync();
        var game=_selectedGame; var state=_desktopGameState;
        GameDetail.Install.Text=state?.Action??"安装翻译组件";
        var session=game is null?null:_gameSessions.Get(game);
        bool missing=LibraryGameAvailability.Missing(game);
        GameDetail.MissingPath.Visible=missing;GameDetail.MissingPath.Text=LibraryGameAvailability.Hint;
        GameDetail.Relink.Visible=missing;GameDetail.Relink.Enabled=missing&&!_gameActionRunning;
        bool current=SameGame(game?.ExePath,state?.Game.ExePath);
        if(current)session!.Observe(state!.Process);
        RenderCommonModificationAuthorization();
        bool running=current&&state!.Process==FusionGameProcessState.Running;
        bool stopped=current&&state!.Process==FusionGameProcessState.Stopped&&session?.LaunchPending!=true;
        bool busy=_gameActionRunning||_gameDetecting;
        bool rpg=game?.AdapterId is "rpg-maker-mv" or "rpg-maker-mz";
        bool renpy=game?.AdapterId=="renpy";
        bool embedded=EmbeddedGameAdapters.Handles(game);
        
        bool supported=GameCapabilities.EmbeddedTranslation(game);
        string? patchHint=supported||game?.NeedsGalComponent==true?null:ScenarioFilePatch.Hint(game);
        GameDetail.TextPatchAvailable=patchHint is not null;
        GameDetail.ScreenTranslationPrimary=game is not null&&!supported;
        var translationPresentation=TranslationPresentation(game);
        GameDetail.SourceNotice=missing?null:translationPresentation.SourceNotice;
        SetLabelText(GameDetail.Badge,stopped&&state?.Plugin=="旧版翻译组件"?"旧版翻译组件":patchHint!=null?UiLanguage.Text("译文补丁"):translationPresentation.Badge);
        if(GameDetail.FontCapability is not null)SetLabelText(GameDetail.FontCapability,translationPresentation.Font);
        GameDetail.FontEdit.Enabled=supported&&game is not null&&GameFontSettings.Supports(game)&&!busy;
        GameDetail.FontPreference.Text=game is null?"":GameFontSettings.Supports(game)?GameFontSettings.Describe(game.ExePath):"此游戏暂不支持自定义内嵌字体。";
        if(GameDetail.RenderingCapability is not null)SetLabelText(GameDetail.RenderingCapability,translationPresentation.Rendering);
        bool ready=GameTranslationReady(game);
        RenderNativeScreenTranslationState(game,running,stopped,busy,ready);
        if(_wpfDetails&&game is not null)_sessionGamePath=game.ExePath;
        GameDetail.Launch.Text="普通启动";
        GameDetail.Launch.Visible=!running; GameDetail.Launch.Enabled=game is not null&&stopped&&!busy;
        GameDetail.SteamLaunch.Visible=current&&!missing&&!running&&state?.SteamAppId!=null;
        GameDetail.SteamLaunch.Enabled=GameDetail.SteamLaunch.Visible&&GameDetail.Launch.Enabled;
        bool restarting=IsGameRestartPending(game);
        GameDetail.Return!.Visible=running; GameDetail.Return.Enabled=!busy||restarting;
        GameDetail.Restart!.Visible=running||restarting;GameDetail.Restart.Enabled=restarting||running&&!busy;GameDetail.Restart.Text=restarting?"取消重启":"重启游戏";
        GameDetail.Exit.Visible=running||session?.TranslationRuntimePending==true;GameDetail.Exit.Enabled=GameDetail.Exit.Visible;
        foreach(var button in new[]{GameDetail.Rename,GameDetail.CoverEdit,GameDetail.FolderOpen})if(button is not null)button.Enabled=game is not null&&!busy;
        GameDetail.SelectionLabel.Text=game is null?"双击游戏进入详细主页":game.Name+(GameChineseNameText.Length>0?" · "+GameChineseNameText:"");
        GameDetail.Status.Text=_gameDetecting?"正在识别游戏…":busy?"正在处理此游戏…":session?.LaunchPending==true?"正在等待游戏启动…":running?"游戏运行中":stopped?"游戏未运行":"正在核对游戏状态…";
        if(missing){GameDetail.Status.Text="游戏路径失效";GameDetail.Badge.Text="资料已保留";}
        if(!busy&&!current&&_gameQueryError.Length>0) GameDetail.Status.Text=_gameQueryError;
        GameDetail.Status.ForeColor=running?Color.SeaGreen:UiTheme.Current.SecondaryText;
        GameDetail.NotesTab.Enabled=GameDetail.TranslationTab!.Enabled=GameDetail.ModificationTab!.Enabled=game is not null&&!_gameDetecting;
        int section=session?.Section??1;
        GameDetail.Section=section;
        var modifying=section==2;
        GameDetail.Notes=section==0;GameDetail.NotesTab.Primary=section==0;
        GameDetail.Modifying=modifying;
        GameDetail.CompactTitle.Visible=modifying;GameDetail.CompactTitle.Text=game?.Name??"";
        GameDetail.CompactLaunch.Visible=modifying&&GameDetail.Launch.Visible;GameDetail.CompactLaunch.Enabled=GameDetail.Launch.Enabled;GameDetail.CompactLaunch.Text=GameDetail.Launch.Text;
        GameDetail.CompactReturn.Visible=modifying&&running;GameDetail.CompactReturn.Enabled=!busy||restarting;
        GameDetail.CompactRestart.Visible=modifying&&(running||restarting);GameDetail.CompactRestart.Enabled=restarting||running&&!busy;GameDetail.CompactRestart.Text=restarting?"取消重启":"重启游戏";
        GameDetail.CompactExit.Visible=modifying&&running;GameDetail.CompactExit.Enabled=GameDetail.Exit.Enabled;
        GameDetail.CompactRename.Visible=modifying;GameDetail.CompactRename.Enabled=game is not null&&!busy;
        GameDetail.CompactMore.Visible=modifying;
        GameDetail.TranslationTab.Primary=section==1;GameDetail.ModificationTab.Primary=section==2;
        GameDetail.RpgModification=modifying&&rpg;GameDetail.RenpyModification=modifying&&renpy;
        GameDetail.NovelModification=modifying&&NovelModification(game);GameDetail.UnsupportedModification=modifying&&!rpg&&!renpy&&!NovelModification(game);
        bool prepared=session?.LaunchMode==GameLaunchMode.Translation;
        bool requested=session?.TranslationRequested==true;
        if(!rpg&&!renpy&&!embedded)
        {
        var activation=GameTranslationActivation.Resolve(false,false,ready,busy,restarting,null);
        GameDetail.ToggleTranslation!.Visible=running&&!prepared||restarting;
        GameDetail.ToggleTranslation.Enabled=supported&&activation.Enabled;
        GameDetail.ToggleTranslation.Text=activation.Text;
        GameDetail.TranslationStatus.Text=!supported?(game?.Engine==ConstructAssetBundle.Engine?UiLanguage.Text(ConstructAssetBundle.Detail):game?.Details==UnrealGameAdapter.UnknownCustomVersion?UiLanguage.Text(UnrealGameAdapter.UnknownCustomVersion):"此游戏暂不支持内嵌翻译。"):prepared&&(running||session?.LaunchPending==true)?
            "已随本次启动配置翻译 · 实际效果以游戏内文字为准。":requested?
            (running?"当前适配需要重启才能启用。请保存并自行退出游戏，再点击“翻译并启动”。":"已保留开启翻译的选择，可以翻译并启动。"):
            running?activation.Hint:
            "按需选择翻译方案，普通启动不会开启翻译。";
        if(prepared&&(running||session?.LaunchPending==true)&&session!.AppliedProfileName is { } applied)
        {
            GameDetail.TranslationStatus.Text="本次启动方案："+applied+" · 实际效果以游戏内文字为准。";
            if(session.AppliedSettingsIdentity!=FusionConfiguration.EditIdentity(EmbeddedSettings))
                GameDetail.TranslationStatus.Text+="\n当前所选方案将在下次翻译启动时应用。";
        }
        }
        GameDetail.TranslateLaunch!.Visible=!running; GameDetail.TranslateLaunch.Enabled=stopped&&supported&&ready&&!busy;
        GameDetail.CanUseJapaneseLocale=supported&&game is not null&&KiriJapaneseLaunch.Offer(game);
        GameDetail.WolfSteamOption=supported&&game is not null?SteamTranslationLaunch.WolfOption(game):null;
        GameDetail.SteamTranslateLaunch.Visible=stopped&&supported&&!GameDetail.ScreenTranslationPrimary&&game is not null
            &&SteamTranslationLaunch.Available(game,_fusion?.GameOverrides(game.ExePath).WolfSteamLauncher);
        GameDetail.SteamTranslateLaunch.Enabled=GameDetail.SteamTranslateLaunch.Visible&&GameDetail.TranslateLaunch.Enabled;
        var offlineCapability=game is null?null:OfflineTranslationCapabilities.Inspect(game);
        bool canPrepare=offlineCapability?.CanRead==true;
        GameDetail.EntryCoverage.Text="";
        GameDetail.PrepareRemaining.Visible=false;
        if(GameDetail.PrepareText is not null){GameDetail.PrepareText.Visible=canPrepare;GameDetail.PrepareText.Enabled=canPrepare&&!busy;}
        GameDetail.MissingText.Visible=canPrepare;GameDetail.MissingText.Enabled=canPrepare&&!busy;
        if(canPrepare&&!supported&&game is not null){GameDetail.TranslateLaunch.Visible=false;GameDetail.ToggleTranslation!.Visible=false;GameDetail.TranslationStatus!.Text=GameDetail.SourceNotice is {} sourceNotice?UiLanguage.Text(sourceNotice):patchHint!=null?UiLanguage.Text(patchHint):offlineCapability!.OfflineUse;}
        GameDetail.Restore!.Enabled=(rpg||current&&state?.HasRecord==true)&&stopped&&!busy;
        GameDetail.Install!.Enabled=supported&&stopped&&!busy;
        GameDetail.Install.Visible=supported&&stopped;
        GameDetail.Retry!.Visible=rpg&&SelectedDataSession()?.Translation?.Enabled==true&&SelectedDataSession()?.Translation?.FailedCount>0;
        if(rpg||renpy||embedded)
        {
            var data=SelectedTranslationSession();bool connected=running&&data?.Connection.Connected==true;
            GameDetail.ToggleTranslation!.Visible=running||restarting;
            bool restorePending=data?.Translation?.RestorePending==true;
            bool reconnect=game!=null&&running&&!connected&&availableReconnect.Contains(game.ExePath);
            var activation=GameTranslationActivation.Resolve(connected,reconnect,ready,busy,restarting,data?.Translation,session?.TranslationRuntimePending==true);
            GameDetail.ToggleTranslation.Enabled=activation.Enabled;
            GameDetail.ToggleTranslation.Text=activation.Text;
            GameDetail.TranslationStatus.Text=restorePending?data!.Translation!.Status:connected?(data!.Translation?.Status??TranslationFrameCommands.OffStatus(data.Connection)):
                running?(restarting?activation.Hint:(!string.IsNullOrEmpty(session?.TranslationBlockedReason)?"本次翻译未接入："+session.TranslationBlockedReason+"\n":"")+(busy?"正在连接游戏…":activation.Hint)):
                translationPresentation.PendingVerification?"已识别到适配方式。点击“翻译并启动”，连接后会自动开启翻译；首次使用请进入菜单或对话查看效果。":
                "点击“翻译并启动”可连接游戏并开启翻译；普通启动后，也可在连接成功时手动开启。";
            if(connected&&data?.Translation is {Enabled:true,RestorePending:false} activeTranslation)
            {
                GameDetail.PrepareRemaining.Visible=offlineCapability?.CanPrepare==true && activeTranslation.Snapshot.Coverage?.Prepare>0;
                GameDetail.PrepareRemaining.Enabled=!busy;
                GameDetail.TranslationStatus.Text=GameDetail.SourceNotice is {} notice
                    ?UiLanguage.Text(notice):TranslationProgressPresentation.Overview(activeTranslation.Snapshot);
                if(activeTranslation.CacheWarning.Length>0)GameDetail.TranslationStatus.Text+="\n"+activeTranslation.CacheWarning;
                if(activeTranslation.Snapshot.RuntimeNote.Length>0)GameDetail.TranslationStatus.Text+="\n"+ComponentDiagnostic.Runtime(activeTranslation.Snapshot.RuntimeNote);
            }
            if(!ready&&data?.Translation?.Enabled!=true)
                GameDetail.TranslationStatus.Text="翻译方案尚未配置完整。请点击方案旁的“编辑”，补齐提示的必填项。\n"+GameDetail.TranslationStatus.Text;
            GameDetail.Retry!.Visible=connected&&data?.Translation?.Enabled==true&&(data.Translation.FailedCount>0||data.Translation.Reconnecting||data.Translation.ReconnectStopped);
            GameDetail.Retry.Enabled=!busy&&data?.Translation?.RestorePending!=true;
            var runtime=data?.Translation;
            if(session?.LoaderLog!=null&&session.Feedback==session.TranslationBlockedReason&&!connected&&!busy&&!restorePending)
                GameDetail.TranslationStatus.Text=UiLanguage.Text("接入失败，请先检查游戏目录中的加载日志。");
            GameDetail.Retry.Text=runtime?.Reconnecting==true?"停止重连":runtime?.ReconnectStopped==true?"继续重连":"重试失败项";
            if(connected&&runtime?.Enabled==true&&(runtime.Reconnecting||runtime.ReconnectStopped) && !GameDetail.TranslationStatus.Text.Contains(runtime.ReconnectStatus,StringComparison.Ordinal))
                GameDetail.TranslationStatus.Text+="\n"+runtime.ReconnectStatus;
            GameDetail.Restore!.Enabled=stopped&&!busy&&(embedded?state?.HasRecord==true:!renpy||RenpyGameAdapter.HasRecord(game!.ExePath));
        }
        if(game is not null&&OfflineTranslationCapabilities.TracksMainResource(game.Engine)&&offlineCapability is not null)
            GameDetail.TranslationStatus.Text=offlineCapability.CanRead?GameDetail.TranslationStatus.Text+"\n"+offlineCapability.Summary:offlineCapability.Reason;
        if(game is not null && !missing && offlineCapability is not null)
            GameDetail.EntryCoverage.Text=GameCapabilities.TranslationSummary(game,supported,offlineCapability,_fusion?.State.TranslationContent?.TargetLanguage??UiSettings.TargetLanguage);
        if(state?.Action==GameComponentSafety.RetryLabel)GameDetail.TranslationStatus.Text=UiLanguage.Text(GameComponentSafety.BlockedHint)+"\n"+GameDetail.TranslationStatus.Text;
        if(game is not null && TranslationQuota.IsPaused)
        {
            GameDetail.TranslationStatus.Text=UiLanguage.Text(TranslationQuota.Message)+"\n"+GameDetail.TranslationStatus.Text;
            GameDetail.Retry.Visible=true;GameDetail.Retry.Enabled=true;GameDetail.Retry.Text="继续";
        }
        if(missing)GameDetail.TranslationStatus.Text="重新定位游戏程序后可核对翻译适配；当前可以查看和编辑笔记。";
        GameDetail.LaunchTiming.Text=session?.LaunchTimingText??"";
        GameDetail.LaunchTiming.Visible=GameDetail.LaunchTiming.Text.Length>0;
        GameDetail.LoaderFolder.Visible=game!=null&&session?.LoaderLog!=null&&session.Feedback==session.TranslationBlockedReason;
        GameDetail.LoaderFolder.Enabled=GameDetail.LoaderFolder.Visible&&!busy;
        GameDetail.ActionFeedback.Text=session?.Feedback??""; GameDetail.ActionFeedback.Visible=GameDetail.ActionFeedback.Text.Length>0;
        if(GameDetail.ScanKey is not null)GameDetail.ScanKey.Text=rpg||renpy||embedded?
            translationPresentation.CanToggle?"使用本页翻译开关":translationPresentation.Blocked?"当前无法开关翻译":translationPresentation.OrdinaryLaunch?"翻译开启后可用":"接入后可用":
            GameCapabilities.TranslationToggleKey(game)?_fusion?.State.EmbeddedToggleKey??"F8":"当前引擎尚无内嵌翻译开关";
        if(GameDetail.ScanKeyEdit is not null)GameDetail.ScanKeyEdit.Visible=GameCapabilities.TranslationToggleKey(game);
        var runningPaths=_gameSessions.Snapshot().Where(x=>x.Process==FusionGameProcessState.Running).Select(x=>x.Game.ExePath).ToArray();
        var screens=_manualScreenSessions.Where(x=>x.Value.Data.Translation?.Enabled==true).Select(x=>x.Key).ToArray();
        if(_libraryGrid is NativeGameLibraryGrid grid)grid.UpdateScreens(screens);
        if(_recentShelf is NativeGameLibraryGrid shelf)shelf.UpdateScreens(screens);
        if(_libraryNavigation is NativeLibraryNavigation nav)nav.UpdateScreens(screens);
        _libraryGrid.UpdateRunning(runningPaths);_recentShelf.UpdateRunning(runningPaths);_libraryNavigation.UpdateRunning(runningPaths);
        RenderGameModificationState();
        RenderNovelModificationState();
        RenderRenpyModificationState();
        RenderNativeGameDiagnosticState();
        NotifyNativeGameDetailChanged();
    }

    private void RenderNativeScreenTranslationState(GameInfo? game,bool running,bool stopped,bool busy,bool ready)
    {
        if(GameDetail.ScreenTranslation is null)return;
        var active=game is null?null:_manualScreenSessions.GetValueOrDefault(game.ExePath);
        bool changing=game is not null&&_manualScreenOperations.Contains(game.ExePath);
        GameDetail.ScreenTranslation.Visible=game is not null;
        GameDetail.ScreenTranslation.Enabled=game is not null&&!changing&&(active is not null||!busy&&ready&&(running||stopped));
        GameDetail.ScreenTranslation.Text=active is not null?"关闭屏幕翻译":running?"开启屏幕翻译":"启动游戏并开屏幕翻译";
        string message=game is null?"":_manualScreenFeedback.GetValueOrDefault(game.ExePath,"手动开启后，在游戏画面上显示译文。");
        if(active is not null)
        {
            var translation=active.Data.Translation!;
            message=translation.Enabled?"屏幕翻译已开启 · "+active.ProfileName+" · "+((ScreenTranslationConnection)active.Data.Connection).Status:translation.Status;
            if(translation.Enabled&&translation.FailedCount>0)message+=$" · {translation.FailedCount} 条翻译失败，可关闭后重新开启重试";
            if(translation.Enabled)message+=" · "+UiLanguage.Text("Windows 截取游戏窗口时可能显示黄框。");
            if(translation.CacheWarning.Length>0)message+=" · "+translation.CacheWarning;
        }
        SetLabelText(GameDetail.ScreenStatus,message);
    }
    private void RenderNativeGameDiagnosticState()
    {
        if(_selectedGame is not { } game) { GameDetail.Diagnostic.Text=""; GameDetail.CanOpenDiagnostic=false; return; }
        try
        {
            var report=CrashMonitor.Latest(game.ExePath);bool tracking=CrashMonitor.IsTracking(game.ExePath);
            GameDetail.Diagnostic.Text=(tracking?"退出监测中。 ":"")+(report is null ? tracking?"退出后自动保存诊断报告。":"从本软件启动游戏后，自动监测退出并保存诊断报告。" : "最近报告："+report.Summary);
            GameDetail.CanOpenDiagnostic=report is not null;
        }
        catch { GameDetail.Diagnostic.Text="诊断记录暂不可读取。";GameDetail.CanOpenDiagnostic=false; }
    }
}
