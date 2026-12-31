namespace ScreenshotTranslationUiTester;

internal sealed record GamePlaybackPlan(ApiSettings Settings,EditionPlayback? Edition)
{
    internal static GamePlaybackPlan Resolve(FusionConfiguration configuration,ApiSettings basis,GameInfo game,bool create=true)
    {
        var settings=configuration.GameSettings(basis,game.ExePath);
        string profileId=configuration.GameProfileId(game.ExePath);
        var missing=FusionConfiguration.Missing(settings);
        var text=MixedGameTranslation.ForGame(game.ExePath,settings,profileId,configuration.Name(profileId),create&&missing.Count==0);
        if(create)TranslationVersionLinks.CatchUp(game.ExePath,text);
        if(missing.Count>0&&text.TranslationEditionId.Length==0)
            throw new InvalidOperationException("翻译方案尚缺："+string.Join("、",missing));
        var edition=text.TranslationEditionId.Length==0?null:MixedGameTranslation.Find(game.ExePath,text.TranslationEditionId);
        return new(text,edition==null?null:new(text,missing.Count==0,edition.Name,settings)
        {
            SameProfile=EditionPlayback.OwnsLabels(edition,text)
        });
    }

    internal EmbeddedTranslationOptions Options(GameInfo game,GameDataSession data)=>
        (data.TranslationOptions??EmbeddedTranslationOptions.ForLegacy(game.ExePath)) with{EditionPlayback=Edition};

    internal EditionTranslationCache Startup(GameInfo game,EmbeddedTranslationOptions options)
    {
        var cache=MixedGameTranslation.Load(game.ExePath,options.Syntax,Settings,options.CatalogBoundOnly,options.DisplayBoundaryWhitespace);
        var policy=new EmbeddedSourceLanguagePolicy(Settings,game.ExePath)
        {NativeTargetVisible=GameNativeLocalization.TargetOnScreen(game.ExePath,Settings,"")};
        var scopes=SourceLocaleTranslations.For(game.ExePath,Settings);
        var manual=TranslationWorkspaceStore.For(game.ExePath,Settings).Snapshot().Manual;
        Dictionary<string,string> Select(Dictionary<string,string> pairs,bool display=false)
        {
            var result=new Dictionary<string,string>(pairs,StringComparer.Ordinal);
            scopes.Apply(scopes.Active,result,manual,display);
            return EmbeddedStartupCache.InCatalogOrder(game.ExePath,Settings,result.Where(p=>policy.AllowsVisibleText(p.Key)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal));
        }
        return new(Select(cache.Native),Select(cache.Display,true));
    }
}

public sealed partial class MainForm
{
    private GamePlaybackPlan TranslationPlayback(GameInfo game)=>GamePlaybackPlan.Resolve(_fusion!,UiSettings,game);

    private GameDataSession? TranslationSessionFor(GameInfo game)=>
        _dataSessions.GetValueOrDefault(game.ExePath)??_scriptTranslationSessions.GetValueOrDefault(game.ExePath)??
        _embeddedTranslationSessions.GetValueOrDefault(game.ExePath);

    private async Task ApplyTranslationView(GameInfo game,GameTranslationMix? choice)
    {
        var state=MixedGameTranslation.Read(game.ExePath);
        if(state.Mix==choice&&choice!=null)return;
        var session=_gameSessions.Get(game);
        if(session.Busy||session.LaunchPending)throw new IOException("游戏正在连接，请在连接完成后切换译文。");
        if(choice is not null&&!MixedGameTranslation.SameLanguage(MixedGameTranslation.ValidateMix(state,choice).Settings,_fusion!.GameSettings(UiSettings,game.ExePath)))throw new IOException("目标语言不同。");
        var data=TranslationSessionFor(game);
        if(data?.Translation?.RestorePending==true)throw new IOException("原文恢复尚未确认，请先使用游戏详情里的恢复按钮。");
        bool running=data?.Translation?.Enabled==true&&data.Connection.Connected;
        if(choice==null&&running)throw new IOException("请先结束翻译，再删除最后一份文本。");
        if(!running)
        {
            MixedGameTranslation.Select(game.ExePath,choice);
            RenderGameSessionState();
            return;
        }

        // Validate the next view before ending the current session. Keep the
        // same game connection and let Disable restore its current bindings.
        if(choice is null)_fusion!.RequireGameReady(game.ExePath);
        session.Busy=true;
        try
        {
            var previous=data!.Translation!;
            await previous.StopForReplacementAsync("switch-edition");
            previous.Dispose();
            data.Translation=null;
            MixedGameTranslation.Select(game.ExePath,choice);
            data.Translation=CreateCurrentGameTranslationSession(game,data);
            await data.Translation.StartAsync();
            session.Feedback="已切换游戏内译文。";
        }
        catch
        {
            MixedGameTranslation.Select(game.ExePath,state.Mix);
            if(data!.Translation?.RestorePending!=true)
            {
                data.Translation?.Dispose();
                data.Translation=null;
                if(data.Connection.Connected)
                {
                    try
                    {
                        data.Translation=CreateCurrentGameTranslationSession(game,data);
                        await data.Translation.StartAsync();
                    }
                    catch(Exception recovery){AppLog.Write("edition-playback","恢复上一译文视图失败",recovery);}
                }
            }
            throw;
        }
        finally
        {
            session.Busy=false;
            if(!IsDisposed)RenderGameSessionState();
        }
    }
}
