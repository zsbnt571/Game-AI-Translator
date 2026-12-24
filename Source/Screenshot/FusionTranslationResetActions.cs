namespace ScreenshotTranslationUiTester;

internal enum GameCleanupAction { Text, Component, Both }

internal static class GameCleanup
{
    internal static string Label(GameCleanupAction action)=>action switch {
        GameCleanupAction.Text=>"删除译文",
        GameCleanupAction.Component=>"删除软件注入（保留译文）",
        GameCleanupAction.Both=>"删除软件注入（删除译文）",
        _=>throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal static string Prompt(GameInfo game,GameCleanupAction action,RecentGame[]? copies=null)
    {
        var lines=new List<string>{game.Name};
        if(action!=GameCleanupAction.Text)
            lines.Add(UiLanguage.Text("将从游戏中移除 Fusion 的翻译组件。"));
        if(action==GameCleanupAction.Component)
            lines.Add(UiLanguage.Text("所有译文和已保存版本都会保留。"));
        else
        {
            lines.Add(UiLanguage.Text("将删除此游戏所有语言的机器译文、手改译文、导入译文，以及「译文文本」中的全部已保存版本。"));
            lines.Add(UiLanguage.Text("删除后无法在 Fusion 中撤销。请先导出需要保留的译文。"));
            lines.Add(UiLanguage.Text("只想删除一个版本，请取消并前往「译文文本」。"));
            if(copies is {Length:>0})
            {
                lines.Add(UiLanguage.Text("以下游戏库条目共用这份译文，删除将同时生效。"));
                lines.AddRange(copies.Select(g=>g.Name+"  "+g.ExePath));
            }
            if(action==GameCleanupAction.Text)lines.Add(UiLanguage.Text("已安装的翻译组件会保留。"));
        }
        lines.Add(UiLanguage.Text("术语、游戏设置和存档都会保留。确定继续吗？"));
        return string.Join("\n",lines);
    }

    internal static bool CanRemove(GameInfo game)
    {
        if(game.AdapterId is "godot3" or "godot4" &&
            File.Exists(Path.Combine(Path.GetDirectoryName(game.ExePath)!,GodotGameAdapter.Script)))return true;
        if(game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz")return true;
        if(game.AdapterId=="visionaire"&&VisionaireGameAdapter184.MovedRecord(game.ExePath))return true;
        if(game.AdapterId=="gamemaker"&&GameMakerGameAdapter.MovedRecord(game.ExePath))return true;
        if(game.AdapterId=="yukar-bakin"&&YukarGameAdapter.HasTransferred(game.ExePath))return true;
        if(game.AdapterId?.StartsWith("web-",StringComparison.Ordinal)==true&&
            (WebGameAdapter.MovedRecord(game.ExePath)||LooseElectronGameAdapter.HasTransferred(game.ExePath)))return true;
        if(game.AdapterId=="renpy"&&RenpyGameAdapter.HasTransferred(game.ExePath))return true;
        if(game.AdapterId=="unreal"&&UnrealGameAdapter.MovedRecord(game.ExePath))return true;
        return new FusionAdapterInstaller().HasRecord(game);
    }

    internal static void Execute(GameInfo game,GameCleanupAction action)
    {
        void Remove()
        {
            GameComponentSafety.PrepareBare(game,()=>
            {
                if(game.AdapterId is "godot3" or "godot4")GodotGameAdapter.RemoveFromMenu(game.ExePath);
                else if(game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz")RpgMakerDataAdapter.Restore(game.ExePath);
                else new FusionAdapterInstaller().Restore(game);
            });
        }
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)
            throw new IOException("请先退出此游戏目录中的所有程序。");
        if(action==GameCleanupAction.Component){Remove();return;}
        MixedGameTranslation.DeleteAllTexts(game.ExePath,action==GameCleanupAction.Both?Remove:null);
    }
}

public sealed partial class MainForm
{
    private async Task CleanGameAsync(GameInfo game,GameCleanupAction action)
    {
        var session=_gameSessions.Get(game);
        string root=RecentGameStore.Normalize(Path.GetDirectoryName(game.ExePath)!);
        bool Busy()=>session.Busy||session.LaunchPending||_gameRootOperations.ContainsKey(root);
        if(Busy()||IsDisposed)return;
        RecentGame[] copies=[];
        if(action!=GameCleanupAction.Component)
        {
            try
            {
                var library=await RecentStore();
                string origin=TranslationGameLocation.Origin(game.ExePath);
                copies=library.SnapshotAll().Where(g=>!SameGame(g.ExePath,game.ExePath)&&SameGame(g.TranslationOrigin??g.ExePath,origin)).ToArray();
            }
            catch(Exception ex){session.Feedback=SafeDiagnosticOutput.ExceptionSummary(ex);if(!IsDisposed)RenderGameSessionState();return;}
        }
        if(IsDisposed||Busy()||!SameGame(_selectedGame?.ExePath,game.ExePath))return;
        if(AppDialog.Show(this,UiLanguage.Text(GameCleanup.Label(action)),GameCleanup.Prompt(game,action,copies),
            AppDialogKind.DestructiveConfirmation,actionLabel:action==GameCleanupAction.Component?"移除连接组件":"删除译文")!=DialogResult.Yes)
        {
            if(!IsDisposed){session.Feedback=UiLanguage.Text("没有删除。");RenderGameSessionState();}
            return;
        }
        if(IsDisposed||Busy()||!SameGame(_selectedGame?.ExePath,game.ExePath))return;

        session.Busy=true;
        _gameRootOperations[root]=session;
        RenderGameSessionState();
        try
        {
            var siblings=_gameSessions.Snapshot().Where(x=>SameGame(Path.GetDirectoryName(x.Game.ExePath),root)).Select(x=>x.Game)
                .Concat(copies.Select(copy=>game with{ExePath=copy.ExePath})).ToArray();
            if(action!=GameCleanupAction.Component && _catalogJobs182?.Snapshot().Any(j=>(SameGame(j.Game.ExePath,game.ExePath)||copies.Any(c=>SameGame(c.ExePath,j.Game.ExePath)))
                &&j.State is CatalogJobState182.Queued or CatalogJobState182.Running or CatalogJobState182.Pausing)==true)
                throw new IOException("请先暂停正在执行的预译，再切换或删除文本。");
            await Task.Run(()=>
            {
                if(siblings.Any(other=>_gameLaunchOperations.ProcessState(other)!=FusionGameProcessState.Stopped))
                    throw new IOException("请先退出此游戏目录中的所有程序。");
                GameCleanup.Execute(game,action);
            });
            session.Feedback=UiLanguage.Text(action switch{
                GameCleanupAction.Text=>"已删除此游戏的全部译文。",
                GameCleanupAction.Component=>"已移除翻译组件，全部译文已保留。",
                _=>"已移除翻译组件并删除此游戏的全部译文。"
            });
        }
        catch(Exception ex){session.Feedback=SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally
        {
            session.Busy=false;
            _gameRootOperations.Remove(root);
            if(!IsDisposed){InvalidateGameState();RenderGameSessionState();}
        }
    }
}
