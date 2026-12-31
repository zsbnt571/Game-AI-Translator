using System.Diagnostics;

namespace ScreenshotTranslationUiTester;

// The boundary allows exercising interleaved UI actions without starting games,
// writing into real installations, taking screenshots or using translation APIs.
internal interface IGameLaunchOperations
{
    FusionGameProcessState ProcessState(GameInfo game);
    void PrepareOrdinary(GameInfo game);
    void Install(GameInfo game,ApiSettings settings,string key);
    void Restore(GameInfo game);
    int Launch(GameInfo game);
    int Launch(GameInfo game,bool explicitModification)=>Launch(game);
    Task<int> LaunchSteamAsync(GameInfo game,string appId,CancellationToken token)=>throw new NotSupportedException();
    bool AutomaticCover { get; }
}
internal sealed class DesktopGameLaunchOperations : IGameLaunchOperations
{
    public bool AutomaticCover=>true;
    public Task<int> LaunchSteamAsync(GameInfo game,string appId,CancellationToken token)=>
        SteamOrdinaryLaunch.LaunchAsync(game,appId,token);
    public FusionGameProcessState ProcessState(GameInfo game)=>FusionAdapterInstaller.ProcessState(game);
    public void PrepareOrdinary(GameInfo game)=>GameComponentSafety.PrepareBare(game,()=>new FusionAdapterInstaller().PrepareOrdinaryLaunch(game));
    public void Install(GameInfo game,ApiSettings settings,string key)=>new FusionAdapterInstaller().Install(game,settings,key);
    public void Restore(GameInfo game)=>new FusionAdapterInstaller().Restore(game);
    public int Launch(GameInfo game)=>Launch(game,false);
    public int Launch(GameInfo game,bool explicitModification)
    {
        var start=GameLaunchEnvironment.Ordinary(game.ExePath);
        bool prepared=DefoldSpeedLaunch.Prepare(game,start,explicitModification);
        bool browser=game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz" ||
            (game.AdapterId?.StartsWith("web-",StringComparison.Ordinal)==true && Path.GetExtension(game.ExePath).Equals(".exe",StringComparison.OrdinalIgnoreCase));
        GameTestCopyEnvironment.Apply(start,game.AdapterId=="renpy",browser);
        using var process=Process.Start(start);
        if(process is null)throw new InvalidOperationException("未能确认启动请求。");
        DefoldSpeedLaunch.Launched(game,process,prepared);
        if(ScenarioFilePatch.Handles(game))GameComponentSafety.ArmTextPatch(game,process);
        return process.Id;
    }
}

public sealed partial class MainForm
{
    private IGameLaunchOperations _gameLaunchOperations = new DesktopGameLaunchOperations();
    private void ShowSteamLaunchProgress(GameWorkspaceSession session)
    {
        session.Feedback="正在等待 Steam 启动游戏… 如果 Steam 弹出启动选项，请在该窗口选择并确认。";
        if(!IsDisposed&&!Disposing&&SameGame(session.Game.ExePath,_selectedGame?.ExePath))RenderGameSessionState();
    }

    private Task RunGameActionAsync(string action,bool viaSteam=false)
    {
        if(_gameDetecting||_selectedGame is not {} game)return Task.CompletedTask;
        return action=="restore"?CleanGameAsync(game,GameCleanupAction.Component):RunGameActionForAsync(game,action,viaSteam);
    }
    private Task LaunchOrdinaryGameSessionAsyncFor(GameInfo game,bool explicitModification=false)=>RunGameActionForCoreAsync(game,"plain",explicitModification);
    private Task RunGameActionForAsync(GameInfo game,string action,bool viaSteam=false)=>RunGameActionForCoreAsync(game,action,false,viaSteam);
    private async Task RunGameActionForCoreAsync(GameInfo game,string action,bool explicitModification,bool viaSteam=false,string? ordinarySteamId=null,
        SteamSaveOwnership.Change? confirmedOwner=null)
    {
        if(ordinarySteamId!=null&&(action!="plain-bare"||viaSteam||explicitModification))
            throw new ArgumentException("单独的 Steam 启动不使用翻译或修改组件。");
        if(viaSteam&&(action!="launch"||!GameCapabilities.EmbeddedTranslation(game)
            ||!SteamTranslationLaunch.Available(game,_fusion?.GameOverrides(game.ExePath).WolfSteamLauncher,refresh:true)))
            throw new IOException(SteamTranslationLaunch.Unavailable);
        if((viaSteam||ordinarySteamId!=null)&&!ConfirmSteamSaveOwner(SteamSaveOwnership.Detect(game.ExePath),confirmedOwner))return;
        if(action=="screen"){await ToggleScreenTranslationForAsync(game);return;}
        if(action=="plain"&&GameCapabilities.DormantTranslationRuntime(game)
            &&await Task.Run(()=>GameComponentSafety.MayPreload(GameComponentSafety.Inspect(game).State)))
        {await LaunchDormantGameRuntimeAsyncFor(game);return;}
        bool ordinary=action is "plain" or "plain-bare";
        // Bare launch deliberately removes this app's bridge. Normal launch
        // retains an idle bridge only when the adapter has a live host channel.
        if(!ordinary&&RpgMakerDataAdapter.Detect(game.ExePath) is not null)
        {await LaunchRpgSessionAsyncFor(game,action,viaSteam);return;}
        if(!ordinary&&game.AdapterId=="renpy"){await LaunchScriptTranslationSessionAsyncFor(game,action,viaSteam);return;}
        if(!ordinary&&EmbeddedGameAdapters.Handles(game)){await LaunchEmbeddedTranslationSessionAsyncFor(game,action,viaSteam);return;}
        if(viaSteam)throw new IOException(SteamTranslationLaunch.Unavailable);
        var session=_gameSessions.Get(game);
        if(session.Busy||session.LaunchPending)return;
        var root=RecentGameStore.Normalize(Path.GetDirectoryName(game.ExePath)!);
        if(_gameRootOperations.ContainsKey(root)){session.Feedback="此游戏目录正在处理，请稍后重试。";RenderGameState();return;}
        if(action is not ("plain" or "plain-bare" or "launch" or "install" or "restore"))throw new ArgumentOutOfRangeException(nameof(action));
        var operations=_gameLaunchOperations;
        var key=_fusion!.State.EmbeddedToggleKey;
        var profileId=_fusion.GameProfileId(game.ExePath);
        var profileName=_fusion.Name(profileId);
        ApiSettings? settings=action is "launch" or "install"?_fusion.GameSettings(UiSettings,game.ExePath):null;
        bool Current()=>!IsDisposed&&!Disposing&&SameGame(game.ExePath,_selectedGame?.ExePath);
        if(action=="restore"&&AppDialog.Show(this,"恢复安装前状态","按此游戏的安装记录恢复原文件。缓存与备份保留，游戏须已退出。",AppDialogKind.Confirmation)!=DialogResult.Yes)return;
        if(IsDisposed)return;
        long startedAt=System.Diagnostics.Stopwatch.GetTimestamp();
        session.Busy=true; _gameRootOperations[root]=session; _gameQueryEpoch++;RenderGameState();
        try
        {
            // Validate before the first await: the plan and configuration below
            // belong to this game even if the user changes profiles while we work.
            if(action=="launch")_fusion.RequireGameReady(game.ExePath);
            // A second executable in the same installation must not restore files
            // currently used by a different session in that directory.
            var shared=_gameSessions.Snapshot().Where(x=>!ReferenceEquals(x,session)&&StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(x.Game.ExePath),Path.GetDirectoryName(game.ExePath))).Select(x=>x.Game).ToArray();
            foreach(var other in shared)if(await Task.Run(()=>operations.ProcessState(other))!=FusionGameProcessState.Stopped)
                throw new InvalidOperationException("此目录中的另一个游戏仍在运行，未更改共享插件文件。");
            var process=await Task.Run(()=>operations.ProcessState(game));
            session.Observe(process);
            if(process!=FusionGameProcessState.Stopped)throw new InvalidOperationException(process==FusionGameProcessState.Running?"此游戏已经运行，未重复启动或更改其插件。":"尚不能确认此游戏的进程路径，未执行操作。");
            if(action=="restore")
            {
                await Task.Run(()=>operations.Restore(game));session.Feedback="已恢复此游戏的安装前状态，缓存与备份保留。";
            }
            else
            {
                if(ordinary)
                {
                    if(ordinarySteamId!=null)await Task.Run(()=>SteamOrdinaryLaunch.Validate(game.ExePath,ordinarySteamId));
                    foreach(var sessions in new[]{_dataSessions,_scriptTranslationSessions,_embeddedTranslationSessions})
                        if(sessions.Remove(game.ExePath,out var previous)){ResetNovelSpeed(previous.Connection);previous.Dispose();}
                    await Task.Run(()=>operations.PrepareOrdinary(game));
                }
                else await Task.Run(()=>operations.Install(game,settings!,key));
                if(action=="install")session.Feedback="翻译组件已准备，可选择“普通启动”或“翻译并启动”。";
                else
                {
                    if(await Task.Run(()=>operations.ProcessState(game))!=FusionGameProcessState.Stopped)throw new InvalidOperationException("启动前此游戏的进程状态已改变，未重复启动。");
                    if(ordinarySteamId!=null)ShowSteamLaunchProgress(session);
                    int processId=ordinarySteamId!=null
                        ?await Task.Run(()=>operations.LaunchSteamAsync(game,ordinarySteamId,_desktopLifetime.Token))
                        :await Task.Run(()=>operations.Launch(game,explicitModification));
                    session.Launched(action=="launch"?GameLaunchMode.Translation:GameLaunchMode.Ordinary,action=="launch"?profileId:null,action=="launch"?profileName:null,settings is null?null:FusionConfiguration.EditIdentity(settings),startedAt:startedAt,bare:action=="plain-bare",ordinarySteamId:ordinarySteamId);
                    session.LaunchedWithoutBridge=ordinary;
                    
                    // Completion belongs to the captured game even after browsing elsewhere.
                    // Launch does not navigate. Details are entered explicitly by
                    // double-click/menu, so returning to the library stays there.
                    if(Current())RenderGameSessionState();
                    await RecordGameStartedAsync(game,processId);
                }
            }
        }
        catch(Exception ex)
        {
            session.Feedback=SafeDiagnosticOutput.ExceptionSummary(ex);
            if(Current())ShowFusionError(ex);
        }
        finally
        {
            session.Busy=false;_gameRootOperations.Remove(root);
            if(Current()){_gameOperationResult=session.Feedback;InvalidateGameState();}
            if(!IsDisposed){ScheduleLibraryRefresh();RenderGameSessionState();}
        }
    }
}
