namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    internal int NativeReconnectSeconds=>Math.Clamp(_fusion?.State.TranslationReconnectSeconds??10,1,120);
    internal void NativeSetReconnectSeconds(int seconds)=>_fusion!.Change(s=>s.TranslationReconnectSeconds=Math.Clamp(seconds,1,120));
    private Func<GameInfo,GameDataSession,ApiSettings,RpgTranslationSession>? _gameTranslationSessionFactory;
    private RpgTranslationSession CreateCurrentGameTranslationSession(GameInfo game,GameDataSession data,GamePlaybackPlan? playback=null,[System.Runtime.CompilerServices.CallerMemberName]string origin="")
    {
        playback??=TranslationPlayback(game);
        var session=_gameTranslationSessionFactory?.Invoke(game,data,playback.Settings)
            ??new(data.Connection,game.ExePath,playback.Settings,
                async(text,profile,token)=>(await _translationService.TranslatePlainAsync(text,profile,token)).Text,playback.Options(game,data));
        session.TraceOrigin(origin);
        session.ReconnectInterval=()=>NativeReconnectSeconds;
        if(OfflineTranslationCapabilities.Inspect(game).CanPrepare)
        {
            var loader=new CatalogPreviewLoader(cache:(target,settings)=>CatalogPreviewLoader.Saved(target,settings,playback.Edition));
            session.ReadAheadCatalog=token=>loader.LoadAsync(game,playback.Settings,token:token);
        }
        string name=playback.Edition?.Label??_fusion!.Name(_fusion.GameProfileId(game.ExePath));
        session.PublishTranslationFile=()=>GameTranslationFiles.AfterSave(game.ExePath,game.Name,playback.Settings,name);
        return session;
    }
    private void RetrySessionTranslationFailures()
    {
        if(TranslationQuota.Resume()){RenderGameSessionState();return;}
        if(_selectedGame is not { } game||SelectedTranslationSession() is not { } data||!data.Connection.Connected||
            data.Translation is not {Enabled:true,RestorePending:false} translation||translation.FailedCount<=0)return;
        var session=_gameSessions.Get(game);if(session.Busy)return;
        if(translation.Reconnecting){translation.StopReconnect();RenderGameSessionState();return;}
        translation.RetryFailures();
        session.TrackTranslationRetry(translation);
        RenderGameSessionState();
    }

    private async Task ToggleRpgTranslationAsync()
    {
        if(_selectedGame is not { } game||SelectedTranslationSession() is not { } data||!data.Connection.Connected)return;
        var session=_gameSessions.Get(game);if(session.Busy)return;session.Busy=true;session.Feedback="";RenderGameSessionState();
        try
        {
            Task<string>? fontWork=null;
            if(data.Translation is not {Enabled:true} and not {RestorePending:true})
            {
                TranslationPlayback(game);
                fontWork=GameFontLive.ApplyIfSupportedAsync(game,data.Connection);
            }
            // Resolve after the asynchronous preparation, and on every new
            // enable: ordinary launch never freezes a stale profile snapshot.
            bool turningOff=data.Translation is {Enabled:true} or {RestorePending:true};
            if(turningOff)
            {
                if(data.Connection is IResumableTranslationMailbox closing)closing.Mailbox.Forget();
                if(data.Connection is RpgGameDataConnection pipe)pipe.SetTranslationResume(false);
            }
            session.Feedback=await TranslationToggleDispatcher.ToggleAsync(data,()=>CreateCurrentGameTranslationSession(game,data));
            if(!turningOff&&data.Translation?.Enabled==true)
            {
                if(data.Connection is IResumableTranslationMailbox started)started.Remember(game);
                if(data.Connection is RpgGameDataConnection pipe)pipe.SetTranslationResume(true);
            }
            if(fontWork is not null)_=ShowFontResultAsync(fontWork,data.Translation);

            async Task ShowFontResultAsync(Task<string> receipt,RpgTranslationSession? started)
            {
                string warning;
                try{warning=await receipt;}
                catch(Exception ex){warning=SafeDiagnosticOutput.ExceptionSummary(ex);}
                if(warning.Length==0||IsDisposed||started is null||!ReferenceEquals(data.Translation,started))return;
                session.Feedback=warning+(session.Feedback.Length==0?"":" · "+session.Feedback);
                RenderGameSessionState();
            }
        }
        catch(Exception ex)
        {
            string warning=data.Translation?.CacheWarning??"";
            if(data.Translation?.RestorePending!=true){data.Translation?.Dispose();data.Translation=null;}
            session.Feedback=SafeDiagnosticOutput.ExceptionSummary(ex)+(warning.Length==0?"":" · "+warning);
        }
        finally{session.Busy=false;if(!IsDisposed)RenderGameSessionState();}
    }
}
