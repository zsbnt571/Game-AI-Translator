namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private string lastRemoval="";
    internal bool CanUndoRemoval=>lastRemoval.Length>0;
    private bool storageOpen;

    internal async Task UndoLastRemoval()
    {
        var key=lastRemoval;
        var store=await RecentStore();
        if(IsDisposed||lastRemoval!=key||key.Length==0)return;
        var n=store.UndoRemoval(key);
        lastRemoval="";
        RefreshLibraryImmediately();ScheduleLibraryRefresh();
        DesktopStatus=UiLanguage.Text("已恢复")+" "+n;
        WpfStatusChanged?.Invoke();
    }

    private bool StorageIdle(RecentGame game)
    {
        var session=_gameSessions.Find(game.ExePath);
        if(session?.Busy==true||session?.Process==FusionGameProcessState.Running||
            _mediaController is {Recording:true} or {Busy:true}||_gameActionRunning||
            OfflineJobs().Snapshot().Any(j=>SameGame(j.Game.ExePath,game.ExePath)&&j.State is
                CatalogJobState182.Queued or CatalogJobState182.Running or CatalogJobState182.Pausing or CatalogJobState182.Paused))
            return false;
        return !File.Exists(game.ExePath)||!FusionAdapterInstaller.IsRunning(GameDetector.Detect(game.ExePath));
    }

    private async Task<bool> StageData(RecentGameStore store,StorageRow[] rows)
    {
        if(rows.Length==0||rows.Any(r=>r.Game==null||r.Section is not (0 or 1 or 2)))return false;
        using var choose=new StoragePlanWindow(rows);
        if(choose.ShowDialog(this)!=DialogResult.OK)return false;
        var parts=choose.Selected;
        var picked=rows.Where(row=>row.Contents.Roots.Any(name=>(FusionGameFolders.Classify(name)&parts)!=0)).ToArray();
        if(picked.Length==0)return false;
        if(picked.Any(row=>!StorageIdle(row.Game!)))throw new IOException("请先退出此游戏目录中的所有程序。");
        var plans=await Task.Run(()=>picked.ToDictionary(r=>r.Id,r=>FusionGameFolders.Preview(r,parts)));
        if(IsDisposed)return false;
        if(picked.Any(row=>!StorageIdle(row.Game!)))throw new IOException("请先退出此游戏目录中的所有程序。");
        lastRemoval=store.Recycle(plans.Keys.ToHashSet(),plans);
        FinishLibraryRemoval(picked.Select(r=>r.Game!).ToArray());
        DesktopStatus=UiLanguage.Text("回收站")+" · "+picked.Length+"    "+FusionGameFolders.Amount(plans.Values.Sum(p=>p.Bytes));
        return true;
    }

    private void PurgeData(RecentGameStore store,StorageRow[] rows)
    {
        if(rows.Length==0||rows.Any(r=>r.Removed?.Plan==null)||_fusion==null||_libraryMetadata==null)return;
        using var confirm=new StoragePurgeWindow(rows);
        if(confirm.ShowDialog(this)!=DialogResult.Yes)return;
        if(rows.Any(r=>!StorageIdle(r.Game!)))throw new IOException("请先退出此游戏目录中的所有程序。");
        foreach(var row in rows)
        {
            if(!StorageIdle(row.Game!))throw new IOException("请先退出此游戏目录中的所有程序。");
            var item=row.Removed!;
            using var wait=new NativeDialogWindow("存储管理",440,180);
            wait.Content=NativeDialogControls.Column(NativeDialogControls.Text(row.Label,localize:false),
                new System.Windows.Controls.ProgressBar{IsIndeterminate=true,Height=6});
            bool done=false;
            Exception? error=null;
            wait.Closing+=(_,e)=>e.Cancel=!done;
            wait.Loaded+=async (_,_)=>
            {
                try
                {
                    if(!StorageIdle(item.Game))throw new IOException("请先退出此游戏目录中的所有程序。");
                    await Task.Run(()=>store.FinalizeCleanup(item,_fusion,_libraryMetadata,
                        game=>!File.Exists(game.ExePath)||!FusionAdapterInstaller.IsRunning(GameDetector.Detect(game.ExePath))));
                }
                catch(Exception ex){error=ex;}
                finally{done=true;wait.Close();}
            };
            wait.ShowDialog(this);
            if(error!=null)throw error;
            lastRemoval="";
            if(IsDisposed)return;
        }
        DesktopStatus=UiLanguage.Text("已清理")+" "+rows.Length;
    }

    internal async Task ManageStorage(int section=0,RecentGame[]? initial=null)
    {
        if(!FusionGameFolders.Enabled||storageOpen)return;
        storageOpen=true;
        try
        {
            await _rememberSelectedTask;
            var store=await RecentStore();
            while(!IsDisposed)
            {
                var rows=await Task.Run(()=>FusionGameFolders.Inspect(store));
                if(IsDisposed)return;
                if(initial!=null)
                {
                    var ids=initial.Select(x=>x.Id).ToHashSet();
                    var selected=rows.Where(r=>ids.Contains(r.Id)).ToArray();
                    if(selected.Length!=ids.Count||selected.Any(r=>r.Blocked==DataPart.All))
                        throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
                    initial=null;
                    if(!await StageData(store,selected))return;
                    section=5;continue;
                }
                using var browser=new StorageManagerWindow(rows,section);
                if(browser.ShowDialog(this)!=DialogResult.OK)return;
                section=browser.Section;
                var chosen=browser.Chosen;
                switch(browser.Command)
                {
                    case StorageCommand.Open:
                        var home=chosen.Single().Home;
                        AppDataPaths.RejectReparsePoints(home);
                        if(!Directory.Exists(home))throw new IOException("找不到该游戏的 Fusion 资料夹。");
                        NativeOpenFolder(home);return;
                    case StorageCommand.Restore:
                        var historical=chosen.Where(r=>r.Section==3).Select(r=>r.Id).ToArray();
                        int count=store.RestoreHistorical(historical)+store.RestoreBatch(chosen.Where(r=>r.Section!=3).Select(r=>r.Id));
                        lastRemoval="";
                        DesktopStatus=UiLanguage.Text("已恢复")+" "+count+" / "+chosen.Length;
                        RefreshLibraryImmediately();ScheduleLibraryRefresh();break;
                    case StorageCommand.Relocate:
                        var selected=chosen.Single().Game!;
                        using(var file=new OpenFileDialog{Title=UiLanguage.Text("重新定位")+" · "+selected.Name,Filter=UiLanguage.Text("游戏程序 (*.exe)|*.exe"),CheckFileExists=true})
                        {
                            if(file.ShowDialog(this)==DialogResult.OK){await RelocateLibraryRecordAsync(selected.Id,file.FileName);return;}
                        }
                        break;
                    case StorageCommand.LocateMany: await MoveLibraryAsync();break;
                    case StorageCommand.Stage:if(await StageData(store,chosen))section=5;break;
                    case StorageCommand.Purge:PurgeData(store,chosen);break;
                    case StorageCommand.Cache:
                        var files=FusionGameFolders.ThumbnailCache();
                        if(files.Length==0){AppDialog.Show(this,"清理封面缓存","没有可清理的资料。");break;}
                        var summary=UiLanguage.Text("只清理可重新下载的封面缓存。")+"\n"+FusionGameFolders.Amount(files.Sum(f=>f.Length));
                        if(AppDialog.Show(this,"清理封面缓存",summary,AppDialogKind.DestructiveConfirmation)==DialogResult.Yes)
                            await Task.Run(()=>FusionGameFolders.ClearThumbnailCache(files));
                        break;
                    case StorageCommand.Compress:await CompressLibraryCacheAsync();break;
                }
            }
        }
        catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
        finally{storageOpen=false;if(!IsDisposed){ScheduleLibraryRefresh();WpfStatusChanged?.Invoke();}}
    }
}
