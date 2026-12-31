using System.Diagnostics;
namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private readonly Dictionary<string,GameDataSession> _embeddedTranslationSessions=new(StringComparer.OrdinalIgnoreCase);
    private GameDataSession? SelectedTranslationSession()=>SelectedDataSession()??SelectedScriptTranslationSession()
        ??(_selectedGame is {} game?_embeddedTranslationSessions.GetValueOrDefault(game.ExePath):null);

    private async Task LaunchEmbeddedTranslationSessionAsyncFor(GameInfo game,string action,bool viaSteam=false)
    {
        if(action is not ("plain" or "plain-bare" or "launch" or "install" or "restore" or "modify" or "speed" or "gallery")||action=="modify"&&!NovelModification(game)||action=="speed"&&!EngineTimeSpeed(game)||action=="gallery"&&game.AdapterId!="unreal")throw new ArgumentOutOfRangeException(nameof(action));
        if(action is "plain" or "plain-bare"){await RunGameActionForAsync(game,action);return;}
        var session=_gameSessions.Get(game);string root=RecentGameStore.Normalize(Path.GetDirectoryName(game.ExePath)!);
        if(session.Busy||session.LaunchPending||_gameRootOperations.ContainsKey(root))return;
        long startedAt=System.Diagnostics.Stopwatch.GetTimestamp();
        session.Busy=true;session.TranslationRuntimePending=action is "launch" or "modify" or "speed" or "gallery";_gameRootOperations[root]=session;RenderGameSessionState();IEmbeddedTranslationConnection? connection=null;
        session.TranslationBlockedReason="";
        GameComponentSafety.Cleanup? ticket=null;bool launched=false;
        try
        {
            var playback=action=="launch"?TranslationPlayback(game):null;
            var settings=playback?.Settings;
            string profileId=_fusion!.GameProfileId(game.ExePath),profileName=_fusion.Name(profileId);
            foreach(var sibling in _gameSessions.Snapshot().Where(x=>SameGame(Path.GetDirectoryName(x.Game.ExePath),root)).Select(x=>x.Game))
                if(await Task.Run(()=>_gameLaunchOperations.ProcessState(sibling))!=FusionGameProcessState.Stopped)
                    throw new IOException("此游戏目录中的程序仍在运行，请先退出后再安装或恢复翻译。");
            if(await Task.Run(()=>_gameLaunchOperations.ProcessState(game))!=FusionGameProcessState.Stopped)throw new IOException("请先退出此游戏，再切换启动方式。");
            // Static and engine-assisted collection are scheduled by the running
            // translation session. Preparation details are an optional view.
            if(_embeddedTranslationSessions.Remove(game.ExePath,out var old)){ResetNovelSpeed(old.Connection);old.Dispose();}
            if(game.AdapterId=="unreal"&&action!="restore"){session.Feedback=action=="gallery"?"正在准备游戏画廊连接…":"正在准备游戏文本，完成后继续启动…";RenderGameSessionState();}
            if(game.AdapterId is ArtemisScenario.LiveId or KiriLivePatch.Id or "visionaire" or "defold" or "wolf"&&action!="restore"){session.Feedback=game.AdapterId=="defold"?"正在准备翻译字库，完成后自动启动游戏…":"正在准备游戏内翻译，完成后继续启动…";RenderGameSessionState();}
            if(action=="restore")await Task.Run(()=>GameComponentSafety.PrepareBare(game,()=>EmbeddedGameAdapters.Restore(game)));
            else {ticket=await PrepareGameComponent(game,action,()=>EmbeddedGameAdapters.Install(game,prepareUnrealCatalog:action is not ("launch" or "gallery")));if(ticket is null)return;}
            if(action=="restore"){session.Feedback="翻译组件已恢复，译文缓存保留。";return;}
            if(action=="install"){session.Feedback="翻译组件已准备，可选择“普通启动”或“翻译并启动”。";return;}
            connection=EmbeddedGameAdapters.Connect(game,deferUnrealCatalog:action is "launch" or "gallery");
            var options=EmbeddedGameAdapters.Options(game);
            if(playback is not null&&options.StartupCache)
            {
                // Prime before Process.Start, so early UI hooks already have the
                // saved translations. Auto entries are exact-only in the bridge;
                // an explicit source selection filters the old cache here too.
                session.Feedback="正在准备已有译文…";RenderGameSessionState();
                await Task.Run(()=>
                {
                    var cache=playback.Startup(game,options);
                    var saved=EmbeddedStartupCache.Select(cache.Native,SourceLanguageMode.Auto);
                    if(connection is WolfTranslationConnection wolf){wolf.ConfigureDisplay(playback.Settings);wolf.NumericSettings=playback.Settings;}
                    if(connection is GameMakerTranslationConnection maker)maker.NumericSettings=playback.Settings;
                    if(connection is UnrealTranslationConnection unreal)
                        unreal.PrimeGameStartup(game.ExePath,playback.Settings,saved,EmbeddedStartupCache.Select(cache.Display,SourceLanguageMode.Auto));
                    else connection.PrimeStartup(saved);
                },_desktopLifetime.Token);
            }
            if(await Task.Run(()=>_gameLaunchOperations.ProcessState(game))!=FusionGameProcessState.Stopped)throw new IOException("游戏状态已改变，未重复启动。");
            var data=new GameDataSession(connection){TranslationOptions=options};
            _embeddedTranslationSessions[game.ExePath]=data;
            var observation=new GameComponentObservation(ticket!);
            SteamTranslationLaunch.Configure(connection,viaSteam);
            if(connection is GalRuntimeConnection locale&&game.AdapterId==GalRuntime.Kiri&&!viaSteam)
                locale.JapaneseLocale=_fusion?.GameOverrides(game.ExePath).JapaneseLocale;
            if(connection is KiriLiveConnection kag&&game.AdapterId==KiriLivePatch.Id&&game.Engine=="KiriKiri 2"&&!viaSteam)
                kag.JapaneseLocale=_fusion?.GameOverrides(game.ExePath).JapaneseLocale;
            if(viaSteam)ShowSteamLaunchProgress(session);
            else if(connection is GalRuntimeConnection&&action=="launch")
            {
                session.Feedback="正在准备游戏内翻译，完成后继续启动…";
                RenderGameSessionState();
            }
            using var process=await connection.LaunchAsync(action=="launch",_desktopLifetime.Token);
            launched=true;GameComponentSafety.Arm(ticket!,process);
            connection.Launched(process.Id);
            session.Launched(action=="launch"?GameLaunchMode.Translation:action is "modify" or "speed" or "gallery"?GameLaunchMode.Modification:GameLaunchMode.Ordinary,settings is null?null:profileId,settings is null?null:profileName,settings is null?null:FusionConfiguration.EditIdentity(playback?.Edition?.CurrentProfile??settings),startedAt:startedAt,viaSteam:viaSteam);
            session.Feedback="正在等待游戏翻译连接…";RenderGameSessionState();await RecordGameStartedAsync(game,process.Id);
            await EmbeddedLaunchWait.AcceptAsync(connection,process,_desktopLifetime.Token,progress=>
            {if(!IsDisposed&&!Disposing){session.Feedback=progress;RenderGameSessionState();}},observation:observation);
            string startupLog=connection.GetType().Name+"-session";
            var launchClock=System.Diagnostics.Stopwatch.StartNew();
            AppLog.Write(startupLog,"game connection authenticated");
            ObserveConnectedComponent(ticket!,observation);
            session.Timing?.BridgeConnected();
            var stage=System.Diagnostics.Stopwatch.StartNew();
            string fontWarning=await GameFontLive.ReconcileIndependentAsync(game,connection);
            AppLog.Write(startupLog,$"step=font stageMs={stage.ElapsedMilliseconds}");
            if(action is "speed" or "gallery"){session.Feedback=EmbeddedStartupTail.Feedback(connection,fontWarning);return;}
            if(action=="modify"){await connection.RequestAsync(new(){["op"]="dataEnable"});data.Enabled=true;session.Feedback=EmbeddedStartupTail.Feedback(connection,fontWarning);return;}
            stage.Restart();
            data.Translation=CreateCurrentGameTranslationSession(game,data,playback);
            AppLog.Write(startupLog,$"step=create-session stageMs={stage.ElapsedMilliseconds}");
            await data.Translation.StartAsync();
            if(connection is IResumableTranslationMailbox mailbox)mailbox.Remember(game);
            AppLog.Write(startupLog,$"translation started authenticatedMs={launchClock.ElapsedMilliseconds}");session.Timing?.TranslationReady();session.TranslationBlockedReason="";session.Feedback=EmbeddedStartupTail.Feedback(connection,fontWarning);
        }
        catch(Exception ex)
        {
            await RecoverGameComponent(ticket,ex,launched);
            if(ex is EmbeddedLaunchExitedException)session.LaunchExited();
            // A launched Unity bridge may already own startup text/font changes.
            // Keep its failed session so the same UI Close action can retry its
            // unconfirmed restoration rather than enabling a new profile.
            bool restorePending=_embeddedTranslationSessions.TryGetValue(game.ExePath,out var pending)
                &&pending.Translation?.RestorePending==true&&ReferenceEquals(pending.Connection,connection);
            if(!restorePending)
            {
                connection?.Dispose();
                if(_embeddedTranslationSessions.Remove(game.ExePath,out var failed))failed.Dispose();
            }
            session.ConnectionFailed(ex,"翻译连接已取消。");
        }
        finally{session.TranslationRuntimePending=false;session.Busy=false;_gameRootOperations.Remove(root);if(!IsDisposed){InvalidateGameState();RenderGameSessionState();}}
    }

}
