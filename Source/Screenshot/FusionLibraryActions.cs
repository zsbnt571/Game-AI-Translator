namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private readonly WorkspaceMenu _libraryContextMenu = new();
    private int _libraryCapabilityMenuEpoch;
    private Func<string,CancellationToken,Task<GameInfo>> _libraryCapabilityDetector =
        (path,token)=>Task.Run(()=>GameDetector.Detect(path),token);

    private async Task OpenLibraryGameAsync(string path)
    {
        WpfFluencyRecorder.Navigate(new(FluencyPage.Details), FluencyAction.OpenDetails);
        int navigation=++_libraryNavigationEpoch;
        await SelectFusionGameAsync(path,recordSelection:false);
        if(IsDisposed||navigation!=_libraryNavigationEpoch||_gameDetecting||!SameGame(path,_selectedGame?.ExePath))return;
        OpenGameSession(_selectedGame!);
    }

    private void UpdateTranslationMenuItem(ToolStripItem item,GameInfo game,bool stopped,bool busy)
    {
        bool supported=GameCapabilities.EmbeddedTranslation(game),ready=GameTranslationReady(game);
        item.Text=!supported?"翻译并启动（暂不支持）":!ready?"翻译并启动（先设置方案）":"翻译并启动";
        item.Enabled=supported&&ready&&stopped&&!busy;
        item.ToolTipText=!supported?"当前游戏尚无内嵌翻译适配，可使用普通启动。":!ready?"请先在游戏详情页设置翻译方案。":"使用此游戏的翻译方案启动。";
    }

    private async Task ResolveLibraryTranslationMenuAsync(string path,ToolStripItem item,int epoch)
    {
        try
        {
            // Cached sidebar engine names are not evidence of an available adapter.
            var game=await _libraryCapabilityDetector(path,_desktopLifetime.Token);
            if(IsDisposed||epoch!=_libraryCapabilityMenuEpoch||!_libraryContextMenu.Items.Contains(item))return;
            var operations=_gameLaunchOperations;
            var process=await Task.Run(()=>operations.ProcessState(game),_desktopLifetime.Token);
            if(IsDisposed||epoch!=_libraryCapabilityMenuEpoch||!_libraryContextMenu.Items.Contains(item))return;
            var session=_gameSessions.Find(path);
            UpdateTranslationMenuItem(item,game,process==FusionGameProcessState.Stopped,session?.Busy==true||session?.LaunchPending==true);
        }
        catch(OperationCanceledException){}
        catch(Exception)
        {
            if(IsDisposed||epoch!=_libraryCapabilityMenuEpoch||!_libraryContextMenu.Items.Contains(item))return;
            item.Enabled=false;item.Text="翻译并启动（无法核对）";item.ToolTipText="请打开游戏详情页重新识别游戏。";
        }
    }

    private void ShowLibraryGameContextMenu(RecentGame game,Point point,Control? anchor,bool single,System.Windows.FrameworkElement? nativeAnchor=null)
    {
        _libraryContextMenu.ClearActions(); _libraryContextMenu.Font=Font;int capabilityEpoch=++_libraryCapabilityMenuEpoch;
        bool running=_gameSessions.Find(game.ExePath)?.Process==FusionGameProcessState.Running;
        bool busy=_gameSessions.Find(game.ExePath)?.Busy==true;
        ToolStripItem Add(string label,string action,string icon,bool enabled=true)
        {
            var item=_libraryContextMenu.AddAction(label,icon,async(_,_)=>await RunLibraryActionAsync(game.ExePath,action));
            item.Enabled=enabled;return item;
        }
        var source=_libraryContextSource??_libraryGrid;
        var selected=source.SelectedGames;
        var games=!single&&selected.Any(x=>x.Id==game.Id)?selected:[game];
        _libraryContextMenu.AddAction("后台读取 / 预译…","list",async(_,_)=>await OpenCatalogJobs182(games));
        if(games.Length==1)
        {
            bool available=File.Exists(game.ExePath);
            Add(running?"返回游戏":"普通启动",running?"return":"plain","play",!busy&&(running||available));
            if(_recentStoreTask is {IsCompletedSuccessfully:true} loaded)
                foreach(var row in loaded.Result.Imports.Alternates.Where(x=>SameGame(x.Main,game.ExePath)))
                    _libraryContextMenu.AddAction(UiLanguage.Text("其他启动方式")+" · "+UiLanguage.Text(row.Reason),"play",
                        async(_,_)=>await DesktopActionErrors.Run(()=>UseAlternateAsync(row)),!running&&!busy&&available);
            var translation=Add("翻译并启动（核对适配中）","launch","translate",false);
            var known=SameGame(_selectedGame?.ExePath,game.ExePath)?_selectedGame:_gameSessions.Find(game.ExePath)?.Game;
            if(!available){translation.Text="翻译并启动（需重新定位）";translation.Enabled=false;}
            else if(known is not null)
            {
                var session=_gameSessions.Find(game.ExePath);
                bool isSelected=SameGame(_desktopGameState?.Game.ExePath,game.ExePath);
                var process=isSelected?_desktopGameState!.Process:session?.Process;
                UpdateTranslationMenuItem(translation,known,process==FusionGameProcessState.Stopped,busy||session?.LaunchPending==true||isSelected&&_gameDetecting);
                if((process is null or FusionGameProcessState.Unknown)&&session?.LaunchPending!=true)
                    _=ResolveLibraryTranslationMenuAsync(game.ExePath,translation,capabilityEpoch);
            }
            else _=ResolveLibraryTranslationMenuAsync(game.ExePath,translation,capabilityEpoch);
            Add("查看游戏详情","detail","game");
            _libraryContextMenu.Items.Add(new ToolStripSeparator());
        }
        AddLibraryOrganizingMenu(_libraryContextMenu,games,source);
        if(games.Length==1)
        {
            _libraryContextMenu.Items.Add(new ToolStripSeparator());
            Add("编辑游戏资料","note","edit");
            Add("打开游戏文件夹","folder","folder");
            if(FusionGameFolders.Enabled)Add("打开 Fusion 资料夹","fusion-folder","folder");
            var manage=_libraryContextMenu.AddGroup("管理游戏","settings");
            manage.AddAction("更换图片","image",async(_,_)=>await RunLibraryActionAsync(game.ExePath,"cover"),!busy);
            manage.AddAction("重新定位","folder",async(_,_)=>await RunLibraryActionAsync(game.ExePath,"relink"),!busy);
            manage.Items.Add(new ToolStripSeparator());
            manage.AddAction("从游戏库移除","trash",async(_,_)=>await RemoveLibraryGamesAsync(games));
            if(FusionGameFolders.Enabled)manage.AddAction("删除游戏资料","trash",async(_,_)=>await ManageStorage(initial:games),!busy&&!running);
        }
        else
        {
            _libraryContextMenu.Items.Add(new ToolStripSeparator());
            _libraryContextMenu.AddAction($"从游戏库移除 {games.Length} 个游戏","trash",async(_,_)=>await RemoveLibraryGamesAsync(games));
            if(FusionGameFolders.Enabled)_libraryContextMenu.AddAction("删除游戏资料","trash",async(_,_)=>await ManageStorage(initial:games));
        }
        if(nativeAnchor is not null)WpfNativeMenus.Show(_libraryContextMenu,point:point,nativeAnchor:nativeAnchor);else if(anchor is not null)_libraryContextMenu.Show(anchor,point);
    }

    private async Task RunLibraryActionAsync(string path,string action)
    {
        try
        {
            if(action=="fusion-folder"){OpenFusionFolder(path);return;}
            await SelectFusionGameAsync(path,recordSelection:false);
            if(IsDisposed||_gameDetecting||!SameGame(path,_selectedGame?.ExePath))return;
            switch(action)
            {
                case "detail":OpenGameSession(_selectedGame!);break;
                case "relink":await RelocateSelectedLibraryGameAsync();break;
                case "plain":case "plain-bare":await RunGameActionAsync(action);break;
                case "launch":
                    if(!GameCapabilities.EmbeddedTranslation(_selectedGame))
                    {
                        _gameSessions.Get(_selectedGame!).Feedback="当前游戏尚无内嵌翻译适配，请使用普通启动。";RenderGameSessionState();return;
                    }
                    await RunGameActionAsync(action);break;
                case "return":await ReturnToSelectedGameAsync();break;
                case "note":case "name":await EditLibraryNoteAsync();break;
                case "folder":await OpenSelectedGameFolderAsync();break;
                case "cover":await EditGameArtworkAsync();break;
                case "remove":await RemoveSelectedLibraryGameAsync();break;
            }
        }
        catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
    }

    private async Task RelocateSelectedLibraryGameAsync()
    {
        if(_selectedGame is not { } game||_gameActionRunning||_gameDetecting)return;
        await _rememberSelectedTask;
        var store=await RecentStore();
        if(store.Find(game.ExePath) is not { } record)return;
        using var dialog=new OpenFileDialog{Title="重新定位："+record.Name,Filter=UiLanguage.Text("游戏程序 (*.exe)|*.exe"),CheckFileExists=true,Multiselect=false};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        await RelocateLibraryRecordAsync(record.Id,dialog.FileName);
    }
    private async Task RelocateLibraryRecordAsync(string id,string path,RecentGame? missing=null,LibraryRelocationTarget? selection=null)
    {
        // Detect before altering the stored identity. This does not launch or
        // install anything into the selected game.
        var target=selection??LibraryRelocationTarget.Capture(path);
        path=target.Exe;
        var game=await Task.Run(()=>{target.Verify();return GameDetector.Detect(path);});
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)
            throw new IOException(UiLanguage.Text("请先退出此游戏目录中的所有程序。"));
        var store=await RecentStore();
        var previous=store.SnapshotAll().First(g=>g.Id==id);
        if(missing!=null&&(missing.ExePath!=previous.ExePath||File.Exists(previous.ExePath)))
            throw new IOException(UiLanguage.Text("程序或记录已变化，请重新查找。"));
        if(SameGame(previous.ExePath,path))return;
        var expected=new LibraryMetadata().Get(previous.Id).Engine;
        bool verify=target.NeedsConfirmation(previous.ExePath,expected,game.Engine);
        string details=previous.Name+"\n"+previous.ExePath+"   "+UiLanguage.Text(expected)+"\n→ "+path+"   "+UiLanguage.Text(game.Engine);
        if(verify)details=UiLanguage.Text("请确认这是同一款游戏。原记录和译文将关联到所选程序。")+"\n\n"+details;
        var jobs=OfflineJobs();
        var duplicate=store.Find(path);
        string? merge=null;
        if(duplicate!=null&&duplicate.Id!=previous.Id)
        {
            if(!BatchRelocation.Empty(duplicate)||jobs.Snapshot().Any(j=>SameGame(j.Game.ExePath,path)))
                throw new IOException(UiLanguage.Text("新记录已有数据，跳过"));
            if(AppDialog.Show(this,"合并空记录",details,AppDialogKind.Confirmation)!=DialogResult.Yes)return;
            merge=duplicate.Id;
        }
        else if(verify&&AppDialog.Show(this,"使用所选路径",details,AppDialogKind.Confirmation)!=DialogResult.Yes)return;
        var moved=await Task.Run(()=>jobs.Move(previous,game,()=>store.RelocateExisting(id,path,merge,previous.ExePath,target,missing!=null)));
        await SelectFusionGameAsync(moved.ExePath,recordSelection:false);
        await _rememberSelectedTask;
        if(!IsDisposed&&SameGame(moved.ExePath,_selectedGame?.ExePath))
        {
            OpenGameSession(_selectedGame!);
            _gameSessions.Get(_selectedGame!).Feedback="已重新定位，笔记和游戏库资料已保留。";
            RenderGameState();
        }
    }

    private async Task RemoveSelectedLibraryGameAsync()
    {
        if(_selectedGame is not { } game||_gameActionRunning)return;
        var epoch=_gameSelectionEpoch;
        await _rememberSelectedTask;
        var store=await RecentStore();
        if(IsDisposed||epoch!=_gameSelectionEpoch||!SameGame(game.ExePath,_selectedGame?.ExePath))return;
        if(store.Find(game.ExePath) is not { } record)return;
        await RemoveLibraryGamesAsync([record]);
    }
}
