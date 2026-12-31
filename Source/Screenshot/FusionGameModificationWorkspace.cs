using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed class GameDataSession(IGameDataConnection connection) : IDisposable
{
    internal IGameDataConnection Connection {get;}=connection;
    internal bool Enabled,Ready,InBattle;
    internal int Generation,Locks;
    internal RpgTranslationSession? Translation;
    internal EmbeddedTranslationOptions? TranslationOptions;
    internal RpgLabelTranslations? Labels;
    internal string LabelIdentity="";
    internal string Feedback="";
    public void Dispose(){Translation?.Dispose();Labels?.Dispose();Connection.Dispose();}
}

public sealed partial class MainForm
{
    private readonly Dictionary<string,GameDataSession> _dataSessions=new(StringComparer.OrdinalIgnoreCase);
    private GameDataSession? SelectedDataSession()=>_selectedGame is { } g&&_dataSessions.TryGetValue(g.ExePath,out var s)?s:null;
    private void RenderGameModificationState()
    {
nativeRpg?.Render();    }

    private async Task RefreshGameDataStatusAsync()
    {
        if (nativeRpg is not null) await nativeRpg.RefreshStatus();
    }
    private Task LaunchRpgSessionAsync(string action)=>!_gameDetecting&&_selectedGame is {} game?LaunchRpgSessionAsyncFor(game,action):Task.CompletedTask;
    private async Task LaunchRpgSessionAsyncFor(GameInfo game,string action,bool viaSteam=false)
    {
        if(action=="plain"){await LaunchOrdinaryGameSessionAsyncFor(game);return;}
        var session=_gameSessions.Get(game);var root=RecentGameStore.Normalize(Path.GetDirectoryName(game.ExePath)!);
        if(session.Busy||session.LaunchPending||_gameRootOperations.ContainsKey(root))return;
        long startedAt=System.Diagnostics.Stopwatch.GetTimestamp();
        GameComponentSafety.Cleanup? ticket=null;bool launched=false;
        session.Busy=true;session.TranslationRuntimePending=action is "launch" or "modify";_gameRootOperations[root]=session;RenderGameSessionState();RpgGameDataConnection? connection=null;
        try
        {
            var playback=action=="launch"?TranslationPlayback(game):null;
            foreach(var other in _gameSessions.Snapshot().Where(s=>!SameGame(s.Game.ExePath,game.ExePath)&&SameGame(Path.GetDirectoryName(s.Game.ExePath),Path.GetDirectoryName(game.ExePath))))
                if(await Task.Run(()=>_gameLaunchOperations.ProcessState(other.Game))!=FusionGameProcessState.Stopped)throw new InvalidOperationException("同一目录的另一游戏仍在运行，未改动组件。");
            if(await Task.Run(()=>_gameLaunchOperations.ProcessState(game))!=FusionGameProcessState.Stopped)throw new InvalidOperationException("请先退出此游戏，再操作修改组件。");
            if(_dataSessions.Remove(game.ExePath,out var old))old.Dispose();
            if(action=="restore"){await Task.Run(()=>GameComponentSafety.PrepareBare(game,()=>RpgMakerDataAdapter.Restore(game.ExePath)));session.Feedback="连接组件已恢复，原始备份保留。";return;}
            ticket=await PrepareGameComponent(game,action,()=>RpgMakerDataAdapter.Install(game.ExePath));if(ticket is null)return;
            if(action=="install"){session.Feedback="RPG 连接组件已安装。翻译和修改可分别开启。";return;}
            if(await Task.Run(()=>_gameLaunchOperations.ProcessState(game))!=FusionGameProcessState.Stopped)throw new InvalidOperationException("游戏状态已改变，未重复启动。");
            connection=new(game.ExePath);var data=new GameDataSession(connection);_dataSessions[game.ExePath]=data;
            if(playback is not null)
            {
                var clock=Stopwatch.StartNew();
                data.Translation=CreateCurrentGameTranslationSession(game,data,playback);
                AppLog.Write("rpg-session",$"step=create-session stageMs={clock.ElapsedMilliseconds}");
                await Task.Run(()=>data.Translation.WarmRpgStartup(connection));
            }
            var observation=new GameComponentObservation(ticket!);
            connection.SteamLaunch=viaSteam;
            if(viaSteam)ShowSteamLaunchProgress(session);
            using var process=await connection.LaunchAsync(action=="launch",_desktopLifetime.Token);
            session.Launched(action=="launch"?GameLaunchMode.Translation:action=="plain"?GameLaunchMode.Ordinary:GameLaunchMode.Modification,null,null,null,startedAt:startedAt,viaSteam:viaSteam);data.Feedback="正在等待此游戏的数据连接…";
            launched=true;GameComponentSafety.Arm(ticket!,process);
            AppLog.Write("rpg-session","launched; accepting game connection");RenderGameSessionState();await RecordGameStartedAsync(game,process.Id);
            await EmbeddedLaunchWait.AcceptAsync(connection,process,_desktopLifetime.Token,progress=>
            {if(!IsDisposed&&!Disposing){session.Feedback=progress;RenderGameSessionState();}},observation:observation);
            AppLog.Write("rpg-session","game connection authenticated");
            var authenticated=Stopwatch.StartNew();
            ObserveConnectedComponent(ticket!,observation);
            AppLog.Write("rpg-session",$"step=observe stageMs={authenticated.ElapsedMilliseconds}");
            var fontClock=Stopwatch.StartNew();
            session.Timing?.BridgeConnected();
            string fontWarning=await GameFontLive.ReconcileIndependentAsync(game,connection);
            AppLog.Write("rpg-session",$"step=font stageMs={fontClock.ElapsedMilliseconds}");
            if(action=="modify"){await connection.RequestAsync(new(){["op"]="enable"});data.Enabled=true;}
            if(playback is not null)
            {
                if(data.Translation!.WarmFilesChanged())
                {
                    data.Translation.Dispose();
                    data.Translation=CreateCurrentGameTranslationSession(game,data,playback);
                }
                await data.Translation.StartAsync();session.Timing?.TranslationReady();AppLog.Write("rpg-session",$"translation started authenticatedMs={authenticated.ElapsedMilliseconds}");
            }
            else
            {
                await connection.RequestAsync(new(){["op"]="translationDisable"});
                session.Feedback="";
            }
            data.Feedback=data.Enabled?"已连接。进入游戏或读取存档后，点击“刷新”读取数据。":"";
            session.Feedback=EmbeddedStartupTail.Feedback(connection,fontWarning);
            if(data.Enabled&&SameGame(game.ExePath,_selectedGame?.ExePath))await RefreshGameDataAsync();
        }
        catch(Exception ex)
        {
            await RecoverGameComponent(ticket,ex,launched);
            if(ex is EmbeddedLaunchExitedException)session.LaunchExited();
            connection?.Dispose();
            if(connection is not null&&_dataSessions.TryGetValue(game.ExePath,out var failed)&&ReferenceEquals(failed.Connection,connection))
            {_dataSessions.Remove(game.ExePath);failed.Dispose();}
            session.Feedback=ex is OperationCanceledException?"游戏连接已取消，可重新启动。":SafeDiagnosticOutput.ExceptionSummary(ex);
            AppLog.Write("rpg-session",session.Feedback);
        }
        finally{session.TranslationRuntimePending=false;session.Busy=false;_gameRootOperations.Remove(root);if(!IsDisposed){InvalidateGameState();RenderGameSessionState();}}
    }

    private async Task RefreshGameDataAsync()
    {
        if (nativeRpg is not null) await nativeRpg.Refresh();
    }

}

