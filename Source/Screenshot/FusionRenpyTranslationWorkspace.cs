using System.Diagnostics;
namespace ScreenshotTranslationUiTester;
public sealed partial class MainForm
{
    private readonly Dictionary<string,GameDataSession> _scriptTranslationSessions=new(StringComparer.OrdinalIgnoreCase);
    private GameDataSession? SelectedScriptTranslationSession()=>_selectedGame is {} game&&_scriptTranslationSessions.TryGetValue(game.ExePath,out var session)?session:null;
    private Task LaunchScriptTranslationSessionAsync(string action)=>!_gameDetecting&&_selectedGame is {} game?LaunchScriptTranslationSessionAsyncFor(game,action):Task.CompletedTask;
    private async Task ReconnectTranslationPeerAsync(GameInfo game)
    {
        var session=_gameSessions.Get(game);if(session.Busy)return;
        session.Busy=true;session.TranslationRuntimePending=true;session.Feedback="正在重新连接，游戏可继续运行…";RenderGameSessionState();
        RpgGameDataConnection? pipe=null;
        try
        {
            var playback=TranslationPlayback(game);
            bool rpg=game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz";
            var sessions=rpg?_dataSessions:_scriptTranslationSessions;
            if(sessions.TryGetValue(game.ExePath,out var existing)&&existing.Connection.Connected&&existing.Translation?.TransportLost!=true)return;
            if(sessions.Remove(game.ExePath,out var old))old.Dispose();
            pipe=new(game.ExePath);pipe.PrepareRenpyReconnect(rpg);
            await pipe.AcceptAsync(_desktopLifetime.Token);
            await pipe.RequestAsync(new(){["op"]="dataDisable"});
            var data=new GameDataSession(pipe);sessions[game.ExePath]=data;
            data.Translation=CreateCurrentGameTranslationSession(game,data,playback);
            string fontWarning=await GameFontLive.ReconcileIndependentAsync(game,pipe);
            await data.Translation.StartAsync();session.TranslationBlockedReason="";session.Feedback=fontWarning;
        }
        catch(Exception error){pipe?.Dispose();session.Feedback=SafeDiagnosticOutput.ExceptionSummary(error);}
        finally{session.TranslationRuntimePending=false;session.Busy=false;if(!IsDisposed){InvalidateGameState();RenderGameSessionState();}}
    }
    private async Task LaunchScriptTranslationSessionAsyncFor(GameInfo game,string action,bool viaSteam=false)
    {
        if(action is not ("plain" or "launch" or "modify" or "install" or "restore"))throw new ArgumentOutOfRangeException(nameof(action));
        if(action=="plain"){await LaunchOrdinaryGameSessionAsyncFor(game);return;}
        var session=_gameSessions.Get(game);string root=RecentGameStore.Normalize(Path.GetDirectoryName(game.ExePath)!);
        if(session.Busy||session.LaunchPending||_gameRootOperations.ContainsKey(root))return;
        long startedAt=System.Diagnostics.Stopwatch.GetTimestamp();
        session.Busy=true;session.TranslationRuntimePending=action is "launch" or "modify";_gameRootOperations[root]=session;RenderGameSessionState();IGameDataConnection? connection=null;
        string engine="Ren’Py";
        GameComponentSafety.Cleanup? ticket=null;bool launched=false;
        try
        {
            var playback=action=="launch"?TranslationPlayback(game):null;
            var settings=playback?.Settings;
            string profileId=_fusion!.GameProfileId(game.ExePath),profileName=_fusion.Name(profileId);
            if(await Task.Run(()=>_gameLaunchOperations.ProcessState(game))!=FusionGameProcessState.Stopped)throw new InvalidOperationException("请先退出此游戏，再切换翻译启动方式。");
            if(_scriptTranslationSessions.Remove(game.ExePath,out var old))old.Dispose();
            if(action=="restore")await Task.Run(()=>{GameComponentSafety.PrepareBare(game,()=>RenpyGameAdapter.Restore(game.ExePath));});
            else {ticket=await PrepareGameComponent(game,action,()=>RenpyGameAdapter.Install(game.ExePath));if(ticket is null)return;}
            if(action=="restore"){session.Feedback=engine+" 翻译组件已移出游戏，译文缓存保留。";return;}
            if(action=="install"){session.Feedback="翻译组件已准备，下次选择“翻译并启动”连接。";return;}
            if(await Task.Run(()=>_gameLaunchOperations.ProcessState(game))!=FusionGameProcessState.Stopped)throw new InvalidOperationException("游戏状态已改变，未重复启动。");
            var pipe=new RpgGameDataConnection(game.ExePath);
            connection=pipe;var data=new GameDataSession(connection);_scriptTranslationSessions[game.ExePath]=data;
            if(playback is not null)
            {
                session.Feedback="正在准备已有译文…";RenderGameSessionState();
                await Task.Run(()=>{pipe.ConfigureSpeakerLabels(playback.Settings);pipe.PrimeStartup(EmbeddedStartupCache.Select(
                    playback.Startup(game,playback.Options(game,data)).Native,SourceLanguageMode.Auto));},_desktopLifetime.Token);
            }
            var observation=new GameComponentObservation(ticket!);
            pipe.SteamLaunch=viaSteam;
            if(viaSteam)ShowSteamLaunchProgress(session);
            using var process=await pipe.LaunchAsync(action=="launch",_desktopLifetime.Token);
            session.Launched(action=="launch"?GameLaunchMode.Translation:action=="modify"?GameLaunchMode.Modification:GameLaunchMode.Ordinary,settings is null?null:profileId,settings is null?null:profileName,settings is null?null:FusionConfiguration.EditIdentity(playback?.Edition?.CurrentProfile??settings),startedAt:startedAt,viaSteam:viaSteam);
            launched=true;GameComponentSafety.Arm(ticket!,process);
            session.Feedback="正在等待 "+engine+" 连接…";RenderGameSessionState();await RecordGameStartedAsync(game,process.Id);
            // Ren'Py can replace its launcher with an authenticated runtime child.
            // Keep the process identity checks in the transport without treating
            // the launcher exiting as proof that the runtime has failed.
            await EmbeddedLaunchWait.AcceptAsync(pipe,process,_desktopLifetime.Token,progress=>
            {if(!IsDisposed&&!Disposing){session.Feedback=progress;RenderGameSessionState();}},observeLaunchedProcessExit:false,observation:observation);
            string startupLog="renpy-session";
            var launchClock=System.Diagnostics.Stopwatch.StartNew();
            AppLog.Write(startupLog,"game connection authenticated");
            ObserveConnectedComponent(ticket!,observation);
            session.Timing?.BridgeConnected();
            var stage=System.Diagnostics.Stopwatch.StartNew();
            string fontWarning=await GameFontLive.ReconcileIndependentAsync(game,connection);
            AppLog.Write(startupLog,$"step=font stageMs={stage.ElapsedMilliseconds}");
            if(action=="modify")
            {
                await connection.RequestAsync(new(){["op"]="translationDisable"});
                await connection.RequestAsync(new(){["op"]="dataEnable"});data.Enabled=true;
                session.Feedback=EmbeddedStartupTail.Feedback(connection,fontWarning);
                return;
            }
            stage.Restart();
            data.Translation=CreateCurrentGameTranslationSession(game,data,playback);
            AppLog.Write(startupLog,$"step=create-session stageMs={stage.ElapsedMilliseconds}");
            await data.Translation.StartAsync();AppLog.Write(startupLog,$"translation started authenticatedMs={launchClock.ElapsedMilliseconds}");session.Timing?.TranslationReady();session.TranslationBlockedReason="";session.Feedback=EmbeddedStartupTail.Feedback(connection,fontWarning);
        }
        catch(Exception ex)
        {
            await RecoverGameComponent(ticket,ex,launched);
            connection?.Dispose();session.Feedback=ex is OperationCanceledException?"未收到翻译连接；游戏保持原样运行。":SafeDiagnosticOutput.ExceptionSummary(ex);
        }
        finally{session.TranslationRuntimePending=false;session.Busy=false;_gameRootOperations.Remove(root);if(!IsDisposed){InvalidateGameState();RenderGameSessionState();}}
    }
}
