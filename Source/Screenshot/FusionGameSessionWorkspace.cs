using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private readonly GameWorkspaceSessions _gameSessions = new();
    private string? _sessionGamePath;
    private bool _sessionPolling;
    private readonly Dictionary<string, GameWorkspaceSession> _gameRootOperations = new(StringComparer.OrdinalIgnoreCase);

    private void BuildGameSessionWorkspace(Panel page)
    {
        FormClosed+=(_,_)=>_independentSpeedRuntime?.Dispose();
        FormClosed+=(_,_)=>{foreach(var session in _scriptTranslationSessions.Values)session.Dispose();};
        FormClosed+=(_,_)=>{
            foreach(var session in _embeddedTranslationSessions.Values)
            {
                if(!session.Enabled&&session.Locks==0&&session.Translation is ({Enabled:true} or {TransportLost:true})&&session.Connection is IResumableTranslationMailbox mailbox)
                    mailbox.Mailbox.Detach();
                session.Dispose();
            }
        };
        FormClosed+=(_,_)=>DisposeManualScreenSessions();
        {
            nativeRpg=new(this);
            FormClosed+=(_,_)=>{nativeRpg.Dispose();foreach(var session in _dataSessions.Values)session.Dispose();};
            FormClosed+=(_,_)=>_gameCrashMonitor?.Dispose();
            return;
        }

    }
    private void OpenTextPreparation(GameInfo game)
    {
        try
        {
            OfflineTranslationCapabilities.Inspect(game).RequireReadable();
            var profile=_fusion?.GameSettings(UiSettings,game.ExePath)??EmbeddedSettings;
            new NativeExperimentalCatalog(game,UiSettings,profile,async(text,settings,token)=>(await _translationService.TranslatePlainAsync(text,settings,token)).Text).Show(this);
        }
        catch(Exception ex){SetGameTranslationFeedback(SafeDiagnosticOutput.ExceptionSummary(ex));}
    }
    private void OpenKeysSettings(){ShowPage("设置");NativeSelectSettings(2);}
    private void ShowSessionMenu(Control? anchor,System.Windows.FrameworkElement? nativeAnchor=null)
    {
        _libraryContextMenu.ClearActions();_libraryContextMenu.Font=Font;
        if(_selectedGame is {} game)
        {
            bool ready=!_gameDetecting&&!_gameSessions.Get(game).Busy&&!_gameSessions.Get(game).LaunchPending
                &&SameGame(_desktopGameState?.Game.ExePath,game.ExePath)&&_desktopGameState!.Process==FusionGameProcessState.Stopped;
            bool component=ready&&GameCleanup.CanRemove(game);
            foreach(var action in new[]{GameCleanupAction.Text,GameCleanupAction.Component,GameCleanupAction.Both})
                _libraryContextMenu.AddAction(GameCleanup.Label(action),"trash",async(_,_)=>await CleanGameAsync(game,action),
                    action==GameCleanupAction.Text?ready:component);
        }
        _libraryContextMenu.AddAction("查看最近诊断报告","",(_,_)=>ShowGameDiagnosticReport(),_selectedGame is not null);
        _libraryContextMenu.AddAction("打开诊断报告目录","folder",(_,_)=>OpenGameDiagnosticsFolder(),_selectedGame is not null);
        if(_selectedGame is {} selected&&CatalogTranslationPreparation.Supports(selected))
            _libraryContextMenu.AddAction("离线预译","translate",(_,_)=>OpenTextPreparation(selected));
        if(nativeAnchor is not null)WpfNativeMenus.Show(_libraryContextMenu,nativeAnchor:nativeAnchor);else if(anchor is not null)_libraryContextMenu.Show(anchor,new Point(0,anchor.Height));
    }
    private async Task StartLibraryGameAsync()
    {
        if(_selectedGame is not { } game||_gameDetecting||_gameActionRunning)return;
        if(SameGame(_desktopGameState?.Game.ExePath,game.ExePath)&&_desktopGameState!.Process==FusionGameProcessState.Running){await ReturnToSelectedGameAsync();return;}
        await RunGameActionAsync("plain");
    }

    private void OpenGameSession(GameInfo game,bool withTranslation=false,bool observed=false)
    {
        if(!SameGame(game.ExePath,_selectedGame?.ExePath))return;
        var session=_gameSessions.Get(game);
        if(observed)session.Observe(FusionGameProcessState.Running);
        // Navigation never resets another game or implies a launch/activation.
        _sessionGamePath=game.ExePath;
        _libraryHomePending=false;
        if(_libraryNavigation is NativeLibraryNavigation navigation)navigation.SelectGame(game.ExePath);
        _libraryGrid.SelectPath(game.ExePath);if(_recentShelf is NativeGameLibraryGrid shelf)shelf.ClearSelection();
        _wpfDetails=true;_wpfWindow?.RefreshWorkspace();
        if(LibraryGameAvailability.Missing(game))session.Section=0;
        else if(withTranslation)session.Section=1;
        SelectGameSessionSection(session.Section);RecordPageLocation();
    }

    private static bool SameGame(string? a,string? b)=>a is not null&&b is not null&&StringComparer.OrdinalIgnoreCase.Equals(a,b);
    private void ShowLibraryHome()
    {
        if (_wpfDetails) WpfFluencyRecorder.Navigate(new(FluencyPage.Library), FluencyAction.ReturnToLibrary);
        _libraryNavigationEpoch++;
        _libraryHomePending=false;_wpfDetails=false;_wpfWindow?.RefreshWorkspace();
        {RecordPageLocation();return;}
    }

    private void SelectGameSessionSection(int section)
    {
        if(_selectedGame is not { } game)return;
        _gameSessions.Get(game).Section=(section is >=0 and <=4)?section:section==2?2:1;RecordPageLocation();
        RenderGameSessionState();
        {if(section==2)_=EnterGameModificationPageAsync(game);return;}
    }
    private async Task RequestGameSessionTranslationAsync()
    {
        if(_selectedGame is not { } game||!SameGame(game.ExePath,_sessionGamePath)||!GameCapabilities.EmbeddedTranslation(game))return;
        if(_gameRestartRequests.TryGetValue(game.ExePath,out var pending)){pending.Cancel();return;}
        var session=_gameSessions.Get(game);if(_gameActionRunning||session.Busy||session.LaunchPending)return;
        if(SelectedTranslationSession()?.Connection.Connected==true){await ToggleRpgTranslationAsync();return;}
        if(availableReconnect.Contains(game.ExePath))return;
        if(session.Process!=FusionGameProcessState.Running)return;
        try
        {
            // Validate this game's profile before asking it to exit. The captured
            // game remains the target even if the user browses to another one.
            TranslationPlayback(game);
            if(AppDialog.Show(this,GameTranslationActivation.RestartTitle,GameTranslationActivation.RestartConfirmation,AppDialogKind.Confirmation)!=DialogResult.Yes)return;
            if(IsDisposed||Disposing||session.Busy||session.LaunchPending)return;
            await RestartGameAsync(game,enableTranslation:true);
        }
        catch(Exception error){session.Feedback=SafeDiagnosticOutput.ExceptionSummary(error);if(!IsDisposed)RenderGameSessionState();}
    }

    private GameTranslationPresentation TranslationPresentation(GameInfo? game)
    {
        bool selected=SameGame(game?.ExePath,_selectedGame?.ExePath);
        bool running=SameGame(game?.ExePath,_desktopGameState?.Game.ExePath)&&_desktopGameState?.Process==FusionGameProcessState.Running;
        var live=selected&&running?SelectedTranslationSession():null;
        bool connected=live?.Connection.Connected==true;
        var session=game is null?null:_gameSessions.Get(game);
        var result=GameTranslationPresentation.Resolve(game,connected,session?.TranslationBlockedReason,selected&&running&&session?.LaunchMode==GameLaunchMode.Ordinary&&session.LaunchedWithoutBridge,selected&&session?.TranslationRuntimePending==true);
        if(connected&&live?.Translation is {Enabled:true,RestorePending:false}&&live.Connection is GalRuntimeConnection gal)
        {
            var state=result.WithTextAccess(gal.TextAccess);
            if(!gal.LocaleSuggested||game==null||_fusion?.GameOverrides(game.ExePath).JapaneseLocale is not null)return state;
            return state with{SourceNotice=(state.SourceNotice==null?"":state.SourceNotice+"\n")+
                "检测到日文标题乱码。下次从此窗口启动游戏并开启翻译时会使用日文环境，可在本游戏设置中关闭。"};
        }
        return result;
    }

    private void RenderGameSessionState()
    {
RenderNativeGameSessionState();    }

    private async Task RefreshOtherGameSessionsAsync()
    {
        if(_sessionPolling||!_desktopReady||IsDisposed)return;
        _sessionPolling=true;
        var snapshots=_gameSessions.Snapshot().Where(x=>!x.Busy&&!SameGame(x.Game.ExePath,_selectedGame?.ExePath)).Select(x=>(Session:x,Revision:x.Revision,Game:x.Game)).ToArray();
        try
        {
            var states=await Task.Run(()=>snapshots.Select(x=>(x.Session,x.Revision,State:FusionAdapterInstaller.ProcessState(x.Game))).ToArray());
            if(IsDisposed||Disposing)return;
            foreach(var item in states)if(!item.Session.Busy&&item.Revision==item.Session.Revision)item.Session.Observe(item.State);
            RenderGameSessionState();
        }
        catch(Exception ex){if(!IsDisposed)AppLog.Write("game-session",SafeDiagnosticOutput.ExceptionSummary(ex));}
        finally{_sessionPolling=false;}
    }

    private async Task ReturnToSelectedGameAsync()
    {
        if(_selectedGame is not { } game)return;
        try
        {
            var found=await Task.Run(()=>GameLibraryWindowIdentity.Find(game.ExePath,forControl:true));
            if(IsDisposed)return;
            if(found.Target is not { } target||!GameLibraryWindowIdentity.Matches(target,forControl:true))throw new InvalidOperationException("尚未找到此游戏的可用窗口，请从任务栏切回。"+found.Message);
            var window=target.Window;
            if(IsIconic(window))ShowWindow(window,9);
            if(!SetForegroundWindow(window))DesktopStatus="游戏窗口已找到，请从任务栏切回。";
        }
        catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
    }
    [DllImport("user32.dll")]private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]private static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")]private static extern bool IsIconic(IntPtr window);
}
