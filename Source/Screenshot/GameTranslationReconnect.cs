namespace ScreenshotTranslationUiTester;

internal sealed class GameReconnectDelay
{
    private int failures;
    internal long Due {get;private set;}
    internal GameReconnectDelay(long now)=>Due=now+2000;
    internal void Failed(long now)
    {
        failures=Math.Min(failures+1,5);
        Due=now+Math.Min(60,2<<failures)*1000;
    }
}

public sealed partial class MainForm
{
    private readonly Dictionary<string,GameReconnectDelay> reconnectDelays=new(StringComparer.OrdinalIgnoreCase);
    private bool reconnectScanning,reconnectLibraryRead;
    private static bool PipePeer(GameInfo game)=>game.AdapterId is "renpy" or "rpg-maker-mv" or "rpg-maker-mz";
    private static bool Reconnectable(GameInfo game)=>PipePeer(game)||EmbeddedGameAdapters.HasMailbox(game);
    private readonly HashSet<string> availableReconnect=new(StringComparer.OrdinalIgnoreCase);
    private static bool HasResumePeer(GameInfo game)=>PipePeer(game)
        ?RenpyReconnect.Peer(game.ExePath,game.AdapterId!="renpy")!=null
        :EmbeddedGameAdapters.HasMailbox(game)&&TranslationMailbox.HasPeer(game.ExePath);
    private bool ReconnectStopping=>_trueExit||IsDisposed||Disposing||_desktopLifetime.IsCancellationRequested;
    private GameDataSession? ReconnectSession(GameInfo game)=>_scriptTranslationSessions.GetValueOrDefault(game.ExePath)
        ??_dataSessions.GetValueOrDefault(game.ExePath)??_embeddedTranslationSessions.GetValueOrDefault(game.ExePath);
    private bool BridgeConnected(GameInfo game)=>ReconnectSession(game) is {} data&&data.Connection.Connected&&data.Translation?.TransportLost!=true;

    private async Task PollTranslationReconnect()
    {
        if(reconnectScanning||ReconnectStopping||!_desktopReady)return;
        reconnectScanning=true;
        try
        {
            if(!reconnectLibraryRead)
            {
                var store=await RecentStore();
                var recovered=await Task.Run(()=>store.SnapshotAll().Where(row=>
                    File.Exists(RenpyReconnect.PathFor(row.ExePath))||File.Exists(RenpyReconnect.PathFor(row.ExePath,true))||File.Exists(TranslationMailbox.PathFor(row.ExePath)))
                    .Select(row=>GameDetector.Detect(row.ExePath)).Where(HasResumePeer).ToArray(),_desktopLifetime.Token);
                if(ReconnectStopping)return;
                foreach(var game in recovered){_gameSessions.Get(game);availableReconnect.Add(game.ExePath);}
                reconnectLibraryRead=true;
            }
            var candidates=_gameSessions.Snapshot().Where(session=>session.Process!=FusionGameProcessState.Stopped&&(Reconnectable(session.Game)||ReconnectSession(session.Game)?.Translation?.TransportLost==true)&&!session.Busy&&!session.LaunchPending&&
                !_gameRestartRequests.ContainsKey(session.Game.ExePath)&&!BridgeConnected(session.Game)).ToArray();
            foreach(var session in candidates)
            {
                if(ReconnectStopping)return;
                var game=session.Game;string path=game.ExePath;
                if(!reconnectDelays.TryGetValue(path,out var retry))reconnectDelays[path]=retry=new(Environment.TickCount64);
                if(Environment.TickCount64<retry.Due)continue;
                var data=ReconnectSession(game);
                if(data?.Connection.Connected==true&&data.Translation is {TransportLost:true,Enabled:false}&&
                    data.Connection is not RpgGameDataConnection&&data.Connection is not IResumableTranslationMailbox {Mailbox.Armed:true})
                {
                    if(await Task.Run(()=>_gameLaunchOperations.ProcessState(game),_desktopLifetime.Token)!=FusionGameProcessState.Running||ReconnectStopping)
                    {reconnectDelays.Remove(path);continue;}
                    if(!session.Busy&&!session.LaunchPending&&!_gameRestartRequests.ContainsKey(path))_=ResumeCooperativeSession(session,data,retry);
                    continue;
                }
                if(!Reconnectable(game)||session.Process==FusionGameProcessState.Stopped){availableReconnect.Remove(path);reconnectDelays.Remove(path);continue;}
                bool peer=await Task.Run(()=>HasResumePeer(game),_desktopLifetime.Token);
                if(ReconnectStopping)return;
                if(!peer)
                {
                    availableReconnect.Remove(path);reconnectDelays.Remove(path);
                    if(data?.Connection.Connected==true&&data.Translation is {TransportLost:true,Enabled:false}&&data.Connection is not RpgGameDataConnection)
                        _=ResumeCooperativeSession(session,data,retry);
                    continue;
                }
                availableReconnect.Add(path);
                if(session.Busy||session.LaunchPending||_gameRestartRequests.ContainsKey(path)||BridgeConnected(game))continue;
                _=TryReconnect(game,retry);
            }
        }
        catch(OperationCanceledException)when(ReconnectStopping){}
        catch(Exception error){AppLog.Write("translation-reconnect",SafeDiagnosticOutput.ExceptionSummary(error));}
        finally{reconnectScanning=false;}
    }
    private async Task ResumeCooperativeSession(GameWorkspaceSession session,GameDataSession data,GameReconnectDelay retry)
    {
        var previous=data.Translation;
        if(ReconnectStopping||session.Busy||previous is not {TransportLost:true,Enabled:false}||!data.Connection.Connected)return;
        session.Busy=true;
        RpgTranslationSession? next=null;
        try
        {
            next=CreateCurrentGameTranslationSession(session.Game,data);
            await next.StartAsync();
            if(ReconnectStopping){next.Dispose();return;}
            previous.Dispose();data.Translation=next;
            reconnectDelays.Remove(session.Game.ExePath);session.Feedback=next.CacheWarning;
        }
        catch(Exception error)
        {
            next?.Dispose();retry.Failed(Environment.TickCount64);
            session.Feedback=SafeDiagnosticOutput.ExceptionSummary(error);
        }
        finally{session.Busy=false;if(!ReconnectStopping)RenderGameSessionState();}
    }
    private async Task ReconnectMailboxAsync(GameInfo game)
    {
        var session=_gameSessions.Get(game);
        if(ReconnectStopping||session.Busy)return;
        session.Busy=true;session.TranslationRuntimePending=true;
        IResumableTranslationMailbox? connection=null;
        TranslationMailbox? lease=null;
        GameDataSession? next=null;
        try
        {
            var playback=TranslationPlayback(game);
            if(_embeddedTranslationSessions.TryGetValue(game.ExePath,out var old))
            {
                if(old.Connection.Connected&&old.Translation?.TransportLost!=true)return;
                if(old.Connection is IResumableTranslationMailbox mailbox)mailbox.Mailbox.Detach();
                _embeddedTranslationSessions.Remove(game.ExePath);old.Dispose();
            }
            lease=await Task.Run(()=>TranslationMailbox.Open(game),_desktopLifetime.Token);
            if(ReconnectStopping)return;
            connection=EmbeddedGameAdapters.Resume(game,lease);
            if(connection is not RpgGameDataConnection)connection.Launched(lease.ResumeRecord.Pid);
            await connection.AcceptAsync(_desktopLifetime.Token);
            if(ReconnectStopping)return;
            next=new GameDataSession(connection){TranslationOptions=EmbeddedGameAdapters.Options(game)};
            next.Translation=CreateCurrentGameTranslationSession(game,next,playback);
            await next.Translation.StartAsync();
            if(ReconnectStopping)return;
            _embeddedTranslationSessions[game.ExePath]=next;next=null;connection=null;lease=null;
            session.TranslationBlockedReason="";session.Feedback="";
        }
        catch(Exception e){session.Feedback=SafeDiagnosticOutput.ExceptionSummary(e);}
        finally
        {
            lease?.Detach();
            next?.Translation?.Dispose();connection?.Dispose();lease?.Dispose();
            session.Busy=false;session.TranslationRuntimePending=false;
            if(!ReconnectStopping){InvalidateGameState();RenderGameSessionState();}
        }
    }

    private async Task TryReconnect(GameInfo game,GameReconnectDelay retry)
    {
        try
        {
            if(PipePeer(game))await ReconnectTranslationPeerAsync(game);
            else await ReconnectMailboxAsync(game);
        }
        finally
        {
            if(ReconnectStopping||BridgeConnected(game))reconnectDelays.Remove(game.ExePath);
            else retry.Failed(Environment.TickCount64);
        }
    }
}
