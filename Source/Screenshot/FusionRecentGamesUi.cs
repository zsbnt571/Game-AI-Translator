namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private Task<RecentGameStore>? _recentStoreTask;
    private readonly CancellationTokenSource _desktopLifetime=new();
    private CancellationTokenSource? _mediaSelectionCancellation;
    private RecentGame? _currentRecent;
    private Task _rememberSelectedTask=Task.CompletedTask;
    private bool _manualCoverActive;
    private long _coverRound;
    private Task<RecentGameStore> RecentStore()=>_recentStoreTask??=Task.Run(()=>new RecentGameStore());
    private void InitializeRecentUi()
    {
            FormClosed+=(_,_)=>{_desktopLifetime.Cancel();_mediaSelectionCancellation?.Cancel();ReplaceGameIcon(null);};    }
    private async Task OpenSelectedGameFolderAsync()
    {
        var path=_selectedGame?.ExePath;if(path is null)return;
        try{var folder=Path.GetDirectoryName(path)!;if(!await Task.Run(()=>Directory.Exists(folder)))throw new IOException("游戏目录不可访问，请重新定位。");
            if(!IsDisposed)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true});}
        catch(Exception ex){if(!IsDisposed)SetGameMediaText(SafeDiagnosticOutput.ExceptionSummary(ex));}
    }
    private static void OpenFusionFolder(string? exe)
    {
        if(string.IsNullOrWhiteSpace(exe)||FusionGameFolders.ForExe(exe) is not {} folder||!Directory.Exists(folder))
            throw new IOException(UiLanguage.Text("找不到该游戏的 Fusion 资料夹。"));
        AppDataPaths.RejectReparsePoints(folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true});
    }
    private void UpdateSavedButton(){}
    private void CancelSelectedMedia(bool preserveArtwork=false)
    {
        _mediaSelectionCancellation?.Cancel();_mediaSelectionCancellation?.Dispose();
        _mediaSelectionCancellation=CancellationTokenSource.CreateLinkedTokenSource(_desktopLifetime.Token);
        _libraryDetailEpoch++;
        if(!preserveArtwork){_libraryArtworkSource=null;_libraryArtworkRecord=null;var oldCover=GameCoverImage;GameCoverImage=null;oldCover?.Dispose();GameChineseNameText="";GameNoteText="";}
        Interlocked.Increment(ref _coverRound);_manualCoverActive=false;_currentRecent=null;ReplaceGameIcon(null);SetGameMediaText("");SetGameCoverDetailsText("");UpdateSavedButton();
    }
    private void ReplaceGameIcon(Bitmap? image)
    {
image?.Dispose();    }
    private async Task RememberSelectedGameAsync(GameInfo game,int epoch,string? relinkId,bool recordSelection)
    {
        var token=_mediaSelectionCancellation!.Token;Bitmap? icon=null;
        try
        {
            var store=await RecentStore();token.ThrowIfCancellationRequested();
            var record=await Task.Run(()=>
            {
                if(relinkId==null&&store.AlternateOwner(game.ExePath) is {} owner)return owner;
                return store.Writable&&!LibraryGameAvailability.Missing(game)?store.Select(game.Name,game.ExePath,relinkId,recordSelection):store.Find(game.ExePath);
            },token);
            if(IsDisposed||epoch!=_gameSelectionEpoch||token.IsCancellationRequested)return;
            _currentRecent=record;UpdateSavedButton();SetGameMediaText(store.Notice);
            if(record is null||LibraryGameAvailability.Missing(game))return;
            var usable=_libraryCoverCache.TryGet(store.CoverImageKey(record),out _)
                ||await Task.Run(()=>{using var cover=store.ReadImage(record,true,640);return cover is not null;},token);
            if(IsDisposed||epoch!=_gameSelectionEpoch||token.IsCancellationRequested)return;
            if(store.Notice.Length==0)SetGameMediaText(usable?"已有封面 · 可在游戏标题页更新":"尚未取得有效封面 · 游戏窗口可用时可更新");
            icon=await Task.Run(()=>store.IconFor(record,token),token);
            if(IsDisposed||epoch!=_gameSelectionEpoch||token.IsCancellationRequested)return;
            ReplaceGameIcon(icon);icon=null;_=FillDefaultArtworkAsync([game.ExePath]);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!IsDisposed&&epoch==_gameSelectionEpoch)SetGameMediaText("游戏记录 / 图标："+SafeDiagnosticOutput.ExceptionSummary(ex));}
        finally{icon?.Dispose();if(!IsDisposed&&_librarySubscribedStore is null)ScheduleLibraryRefresh();}
    }
    private async Task RememberLaunchAsync(GameInfo game)
    {
        try{
            await _rememberSelectedTask;var store=await RecentStore();
            if(store.Writable)
            {
                var record=await Task.Run(()=>store.AlternateOwner(game.ExePath) is {} owner
                    ?store.Select(owner.Name,owner.ExePath):store.Select(game.Name,game.ExePath));
                if(SameGame(game.ExePath,_selectedGame?.ExePath))_currentRecent=record;
            }
        }catch(Exception ex){if(!IsDisposed)SetGameMediaText("启动已发起，最近记录保存失败："+SafeDiagnosticOutput.ExceptionSummary(ex));}
    }
}


