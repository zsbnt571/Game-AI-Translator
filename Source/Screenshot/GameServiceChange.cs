namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    // Keep the captured game and connection even if the player opens another card.
    private async Task SelectGameServiceAsync(GameInfo game,string id)
    {
        var state=_gameSessions.Get(game);
        bool acquired=false;
        try
        {
            var config=_fusion!;
            string old=config.GameProfileId(game.ExePath);
            if(old==id)return;
            if(state.Busy||state.LaunchPending||_gameActionRunning)
                throw new IOException("游戏正在连接，请在连接完成后切换译文。");
            var data=TranslationSessionFor(game);
            if(data?.Translation?.RestorePending==true)
                throw new IOException("原文恢复尚未确认，请先使用游戏详情里的恢复按钮。");
            bool live=data?.Translation?.Enabled==true&&data.Connection.Connected;
            config.SelectGameProfile(game.ExePath,id);
            if(live)
            {
                GamePlaybackPlan playback;
                try
                {
                    config.RequireGameReady(game.ExePath);
                    playback=TranslationPlayback(game);
                }
                catch
                {
                    config.SelectGameProfile(game.ExePath,old);
                    throw;
                }
                acquired=state.Busy=true;
                RenderGameSessionState();
                await GameServiceChange.ReplaceAsync(data!,
                    ()=>!IsDisposed&&ReferenceEquals(TranslationSessionFor(game),data),
                    ()=>CreateCurrentGameTranslationSession(game,data!,playback));
            }
            state.Feedback=live?UiLanguage.Text("已切换翻译服务，已有译文保留。"):"";
            if(!IsDisposed)DesktopStatus=live?state.Feedback:UiLanguage.Text("设置已保存");
        }
        catch(Exception ex)
        {
            state.Feedback=SafeDiagnosticOutput.ExceptionSummary(ex);
            if(!IsDisposed)DesktopStatus=state.Feedback;
        }
        finally
        {
            if(acquired)state.Busy=false;
            if(!IsDisposed)
            {
                PopulateProfiles();RefreshFusionChrome();ProfileEdited();RenderGameSessionState();
            }
        }
    }
}

internal static class GameServiceChange
{
    internal static async Task ReplaceAsync(GameDataSession data,Func<bool> current,Func<RpgTranslationSession> create)
    {
        var previous=data.Translation;
        if(previous is not {Enabled:true,RestorePending:false}||!data.Connection.Connected)return;
        // Flush the old edition before constructing its next writer. Do not forget
        // reconnect ownership and do not re-launch the game or the bridge.
        await previous.StopForReplacementAsync("switch-service");
        if(!current()||!ReferenceEquals(data.Translation,previous))return;
        previous.Dispose();
        data.Translation=null;
        if(!data.Connection.Connected)return;
        var next=create();
        data.Translation=next;
        try { await next.StartAsync(); }
        catch
        {
            if(!next.RestorePending&&ReferenceEquals(data.Translation,next))
            {
                next.Dispose();
                data.Translation=null;
            }
            throw;
        }
    }
}
