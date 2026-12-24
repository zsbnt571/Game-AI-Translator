namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private readonly ILibraryGridSession _libraryGrid=new NativeGameLibraryGrid();
    private readonly DesktopUiTimer _libraryRefreshTimer=new(){Interval=180};
    private readonly Dictionary<string,string> _libraryEngines=new(StringComparer.OrdinalIgnoreCase);
    private LibraryMetadata? _libraryMetadata;
    private Task<LibraryMetadata>? _libraryMetadataTask;
    private bool _libraryLoading,_libraryRefreshPending,_libraryFiltersLoading;
    private bool _libraryIdentifying;
    private readonly SemaphoreSlim _libraryImportGate = new(1, 1);
    private int _libraryDetailEpoch,_libraryViewRevision;
    private string _libraryScrollScope="";
    private bool _libraryHomePending;
    private int _libraryNavigationEpoch;
    private string _libraryNavigationImageStamp="";
    private readonly Dictionary<string,Point> _libraryScrollPositions=new(StringComparer.Ordinal);
    private RecentGameStore? _librarySubscribedStore;
    private async void ChooseLibraryGame()
    {
        using var dialog=new OpenFileDialog{Filter=UiLanguage.Text("游戏程序|*.exe")+";*.html|ChoiceScript HTML|*.html",Title=UiLanguage.Text("导入游戏 · 支持多选"),Multiselect=true};
        if(dialog.ShowDialog(this)==DialogResult.OK)await ImportLibraryPathsAsync(dialog.FileNames,false);
    }
    private void LibraryStoreChanged()
    {
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        try{BeginInvoke((Action)ScheduleLibraryRefresh);}catch(InvalidOperationException){}
    }
    private void ScheduleLibraryRefresh(){if(IsDisposed||Disposing||!IsHandleCreated)return;_libraryViewRevision++;_libraryRefreshTimer.Stop();_libraryRefreshTimer.Start();}
    private void RefreshLibraryImmediately(){if(IsDisposed||Disposing||!IsHandleCreated)return;_libraryViewRevision++;_libraryRefreshTimer.Stop();_=RefreshLibraryAsync();}
    private async Task RefreshTranslationFiles(RecentGameStore store)
    {
        if(_fusion is null)return;
        var token=_desktopLifetime.Token;
        foreach(var game in store.SnapshotAll())
        {
            if(IsDisposed||token.IsCancellationRequested)return;
            try
            {
                var settings=_fusion.GameSettings(UiSettings,game.ExePath);
                string label=_fusion.Name(_fusion.GameProfileId(game.ExePath));
                await Task.Run(()=>{
                    string folder=TranslationRoute.DataRoot(game.ExePath);
                    if(Directory.Exists(Path.Combine(folder,"translations"))||
                        File.Exists(Path.Combine(TranslationCacheReset.TextRoot(game.ExePath),"mixed-translation.json"))||
                        Directory.Exists(Path.Combine(TranslationCacheReset.TextRoot(game.ExePath),"translation-workspace")))
                    {
                        MixedGameTranslation.ForGame(game.ExePath,settings,_fusion.GameProfileId(game.ExePath),label);
                        GameTranslationFiles.SaveGame(game.ExePath,game.Name,settings,label);
                    }
                },token);
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){return;}
            catch(Exception ex){AppLog.Write("translation-files",SafeDiagnosticOutput.ExceptionSummary(ex));}
        }
    }

    private async Task RefreshLibraryAsync()
    {
        if(IsDisposed||Disposing)return;if(_libraryLoading){_libraryRefreshPending=true;return;}
        _libraryLoading=true;int revision=_libraryViewRevision;
        LibraryTile[]? tiles=null,recentTiles=null;Dictionary<string,Bitmap>? navIcons=null;
        bool Stale()=>IsDisposed||Disposing||revision!=_libraryViewRevision;
        try
        {
            var store=await RecentStore();_libraryMetadata=await (_libraryMetadataTask??=Task.Run(()=>new LibraryMetadata()));if(IsDisposed)return;
            _libraryMetadata.Reload();if(Stale())return;
            if(_librarySubscribedStore is null)
            {
                _librarySubscribedStore=store;store.Changed+=LibraryStoreChanged;
                _=RefreshTranslationFiles(store);
            }
            LibraryRetentionText=$"保留 {store.RecentLimit} 项";            var all=await Task.Run(store.SnapshotAll);if(Stale())return;
            foreach(var entry in all){var engine=_libraryMetadata.Get(entry.Id).Engine;_libraryEngines.TryAdd(entry.ExePath,string.IsNullOrWhiteSpace(engine)?"待识别":engine);}
            if(_selectedGame is { } selected)_libraryEngines[selected.ExePath]=selected.Engine;
            RefreshLibraryTagState(all);
            var query=LibrarySearchText.Trim();IEnumerable<RecentGame> filtered=all;
            bool homeSections=!_libraryTagBrowser&&_libraryTagSelections.Count==0&&_libraryCollection.Length==0&&_libraryScope=="home"&&_libraryTag.Length==0&&query.Length==0&&LibraryFilterIndex==0&&LibraryEngineIndex<=0&&LibraryFolderIndex<=0;
            if(homeSections)filtered=LibrarySections.Select(filtered,_libraryPreferences.MainSection,_libraryMetadata,_libraryEngines,store.RecentLimit,_libraryPreferences);
            var sectionTitle=homeSections?LibrarySections.Title(_libraryPreferences.MainSection,_libraryPreferences):query.Length>0?"搜索结果":"筛选结果";
            var running=_gameSessions.Snapshot().Where(x=>x.Process==FusionGameProcessState.Running).Select(x=>x.Game.ExePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(_libraryScope=="recent")filtered=filtered.Where(x=>x.RecentAt.HasValue);
            if(_libraryScope=="running")filtered=filtered.Where(x=>running.Contains(x.ExePath));
            if(_libraryScope=="favorite")filtered=filtered.Where(x=>_libraryMetadata.Get(x.Id).Bookmark);
            if(_libraryCollection.Length>0)filtered=LibrarySections.Select(filtered,"collection:"+_libraryCollection,_libraryMetadata,_libraryEngines,store.RecentLimit,_libraryPreferences);
            if(_libraryTag.Length>0)filtered=filtered.Where(x=>LibraryCategories.Contains(_libraryPreferences,x,_libraryMetadata.Get(x.Id),_libraryTag));
            if(LibraryFilterIndex==1)filtered=filtered.Where(x=>x.Saved);
            if(LibraryFilterIndex==2){var recent=store.Snapshot().Select(x=>x.Id).ToHashSet();filtered=filtered.Where(x=>recent.Contains(x.Id));}
            if(LibraryFilterIndex==3)filtered=filtered.Where(x=>_libraryMetadata.Get(x.Id).Bookmark);
            if(LibraryEngineIndex>0)filtered=filtered.Where(x=>_libraryEngines.GetValueOrDefault(x.ExePath)==LibraryEngineChoice);
            if(LibraryFolderIndex>0)filtered=filtered.Where(x=>LibraryFolders.Contains(LibraryFolderChoice,x.ExePath));
            if(_libraryTagSelections.Count>0)filtered=filtered.Where(x=>_libraryTagSelections.GroupBy(tag=>tag.Group).All(group=>group.Any(tag=>LibraryTagStore.Matches(LibraryTags.Snapshot,x,_libraryMetadata.Get(x.Id),_libraryEngines.GetValueOrDefault(x.ExePath)??"待识别",tag,_libraryPreferences))));
            if(query.Length>0)
            {
                var noteMatches=await Task.Run(()=>new GameNotesStore().Search(all.Select(x=>x.Id),query));if(Stale())return;
                filtered=filtered.Where(x=>noteMatches.Contains(x.Id)||LibraryTagStore.Search(LibraryTags.Snapshot,x.Id,query)||(x.Name+" "+_libraryMetadata.Get(x.Id).DisplayName+" "+_libraryMetadata.Get(x.Id).Note+" "+_libraryMetadata.Get(x.Id).Tags).Contains(query,StringComparison.OrdinalIgnoreCase));
            }
            var found=filtered.ToArray();
            LibraryTile Tile(RecentGame game,LibraryAnnotation note,string engine)=>new(game,note,engine,null,null){DisplayTags=LibraryTagPresentation.ForGame(LibraryTags.Snapshot,game,note,engine,_libraryPreferences)};
            tiles=found.Select(x=>Tile(x,_libraryMetadata.Get(x.Id),_libraryEngines.GetValueOrDefault(x.ExePath)??"待识别")).ToArray();
            if(Stale())return;
            bool showShelf=all.Length>0&&homeSections;
            string navigationKey=_libraryCollection.Length>0?"collection:"+_libraryCollection:_libraryTag.Length>0?"tag:"+_libraryTag:LibraryEngineIndex>0?"engine:"+LibraryEngineChoice:LibraryFolderIndex>0?"folder:"+LibraryFolderChoice:_libraryScope;
            if(_libraryTagBrowser||_libraryTagSelections.Count>0)navigationKey=LibraryTagNavigationKey;
            string scrollScope=string.Join("\0",navigationKey,_libraryPreferences.MainSection,LibraryFilterIndex.ToString(),LibraryEngineChoice,LibraryFolderChoice,query,string.Join("|",_libraryTagSelections.Select(t=>t.Key)));
            var desiredScroll=_libraryGrid is NativeGameLibraryGrid visibleGrid&&_libraryScrollScope==scrollScope?visibleGrid.ScrollOffset:_libraryScrollPositions.GetValueOrDefault(scrollScope);
            Func<RecentGame,(Bitmap? Cover,Bitmap? Icon)> imageLoader=game=>(store.ReadImage(game,true,640),store.ReadImage(game,false));
            if(_libraryGrid is NativeGameLibraryGrid nativeGrid)await nativeGrid.PrepareVisibleImagesAsync(tiles,imageLoader,desiredScroll);
            if(Stale())return;
            var sectionRecords=showShelf?LibrarySections.Select(all,_libraryPreferences.RecentSection,_libraryMetadata,_libraryEngines,store.RecentLimit,_libraryPreferences).ToArray():[];
            var recentRecords=sectionRecords.Take(24).Select(x=>(Game:x,Note:_libraryMetadata.Get(x.Id),Engine:_libraryEngines.GetValueOrDefault(x.ExePath)??"")).ToArray();
            if(showShelf)
            {
                if(_recentShelf is NativeGameLibraryGrid nativeShelf)
                {recentTiles=recentRecords.Select(x=>Tile(x.Game,x.Note,x.Engine)).ToArray();await nativeShelf.PrepareVisibleImagesAsync(recentTiles,imageLoader,nativeShelf.ScrollOffset);}
                else recentTiles=await Task.Run(()=>recentRecords.Select(x=>new LibraryTile(x.Game,x.Note,x.Engine,store.ReadImage(x.Game,true,640),store.ReadImage(x.Game,false))).ToArray());
            }
            if(Stale())return;
            string navigationImageStamp=string.Join("\n",all.Take(200).Select(x=>string.Join("\0",x.ExePath,x.Icon,x.IconStamp,x.ArtworkVersion)));
            if(_libraryNavigationImageStamp!=navigationImageStamp)
                navIcons=await Task.Run(()=>all.Take(200).Select(x=>(x.ExePath,Image:store.ReadImage(x,false))).Where(x=>x.Image is not null).ToDictionary(x=>x.ExePath,x=>x.Image!,StringComparer.OrdinalIgnoreCase));
            if(Stale())return;
            // Commit a complete view without yielding between its heading, cards and navigation.
            string? selectedPath=((_wpfDetails&&!_libraryHomePending))?_selectedGame?.ExePath:null;
            using(null)
            {
                LibraryLowerSectionText=sectionTitle;
                _libraryGrid.EmptyText=all.Length>0?"这个范围内暂无游戏\n可切换栏目、筛选或搜索":"把游戏拖到这里\n或点击右上角“导入游戏”";
                if(_libraryScrollScope!=scrollScope&&_libraryGrid is NativeGameLibraryGrid previousGrid)
                {if(_libraryScrollPositions.Count>=128)_libraryScrollPositions.Remove(_libraryScrollPositions.Keys.First());_libraryScrollPositions[_libraryScrollScope]=previousGrid.ScrollOffset;}
                _libraryGrid.SetTiles(tiles,_selectedGame?.ExePath,imageLoader);tiles=null;_libraryGrid.UpdateRunning(running);
                if(_libraryScrollScope!=scrollScope){if(_libraryGrid is NativeGameLibraryGrid scrollGrid)scrollGrid.RestoreScroll(desiredScroll);else _libraryGrid.ScrollToStart();_libraryScrollScope=scrollScope;}
                _showRecentShelf=showShelf;
                _recentSectionTotal=sectionRecords.Length;LibraryUpperSectionText=LibrarySections.Title(_libraryPreferences.RecentSection,_libraryPreferences)+(sectionRecords.Length>24?$"  24 / {sectionRecords.Length}":"");
                _recentShelf.EmptyText="这个范围内暂无游戏，可点击标题切换";
                if(recentTiles is not null){_recentShelf.SetTiles(recentTiles,_selectedGame?.ExePath,_recentShelf is NativeGameLibraryGrid?imageLoader:null);recentTiles=null;}
                _recentShelf.UpdateRunning(running);
                _libraryNavigation.UpdateEntries(all,_libraryMetadata,_libraryEngines,running,selectedPath,navigationKey,_libraryPreferences,navIcons,LibraryTags.Snapshot);navIcons=null;_libraryNavigationImageStamp=navigationImageStamp;
                LibraryHeadingText=_libraryCollection.Length>0?LibrarySections.Title("collection:"+_libraryCollection,_libraryPreferences):_libraryTag.Length>0?_libraryTag:LibraryEngineIndex>0?LibraryDisplayText.Engine(LibraryEngineChoice):LibraryFolderIndex>0?Path.GetFileName(LibraryFolderChoice):_libraryScope switch{"recent"=>"最近使用","running"=>"正在运行","favorite"=>"收藏",_=>"游戏库"};
                if(_libraryTagBrowser)LibraryHeadingText="标签浏览";
                else if(_libraryTagSelections.Count>0)LibraryHeadingText=LibraryTagFilterTitle;
                LibraryCountText=$"{found.Length} 款游戏";
                }
            if(_libraryHomePending){_libraryHomePending=false;_wpfDetails=false;RecordPageLocation();}
            _wpfWindow?.RefreshWorkspace();
            if(_libraryMetadata.Notice.Length>0)DesktopStatus=_libraryMetadata.Notice;
            if(_selectedGame is { } game&&store.Find(game.ExePath) is { } record)await RefreshLibraryDetailAsync(store,record);
            if(!IsDisposed){_=IdentifyLibraryEnginesAsync(all);_=FillLibraryChineseNamesAsync(all);}
        }
        catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
        finally{if(tiles is not null)foreach(var tile in tiles)tile.Dispose();if(recentTiles is not null)foreach(var tile in recentTiles)tile.Dispose();if(navIcons is not null)foreach(var image in navIcons.Values)image.Dispose();_libraryLoading=false;if(_libraryRefreshPending&&!IsDisposed){_libraryRefreshPending=false;RefreshLibraryImmediately();}}
    }
    private async Task RefreshLibraryDetailAsync(RecentGameStore store,RecentGame record)
    {
        int epoch=++_libraryDetailEpoch;
        record=store.Find(record.ExePath)??record;
        Bitmap? cover=null;
        System.Windows.Media.Imaging.BitmapSource? source=null;
        {
            source=await LoadLibraryArtworkAsync(store,record);
        }
        if(IsDisposed||epoch!=_libraryDetailEpoch||!StringComparer.OrdinalIgnoreCase.Equals(record.ExePath,_selectedGame?.ExePath)){cover?.Dispose();return;}
        // Store reads use the current image. If an image/crop changed while
        // decoding, retain the previous complete pair until the next refresh.
        var live=store.Find(record.ExePath);
        if(live is null||live.Cover!=record.Cover||live.CoverFrame!=record.CoverFrame)
        {cover?.Dispose();ScheduleLibraryRefresh();return;}
        ApplyLibraryDetail(record,source,cover);
    }
    private Task<System.Windows.Media.Imaging.BitmapSource?> LoadLibraryArtworkAsync(RecentGameStore store,RecentGame record)
    {
        var key=store.CoverImageKey(record);
        return _libraryCoverCache.GetAsync(key,()=>
        {
            using var bitmap=store.ReadImage(record,true);
            return bitmap is null||store.CoverImageKey(record)!=key?null:WpfDrawing.Image(bitmap);
        });
    }
    private void ApplyLibraryDetail(RecentGame record,System.Windows.Media.Imaging.BitmapSource? source,Bitmap? cover)
    {
        _tagDetailRecord=record;
        var note=_libraryMetadata?.Get(record.Id)??new();
        if(_libraryMetadata is not null&&_libraryMetadata.Notice.Length==0&&_selectedGame is { } active&&!LibraryGameAvailability.Missing(active)&&note.Engine!=active.Engine){_libraryMetadata.Save(record.Id,note with{Engine=active.Engine});note=_libraryMetadata.Get(record.Id);}
        GameChineseNameText=note.DisplayName;GameNoteText=note.Note;        _libraryArtworkSource=source;_libraryArtworkRecord=record;
        var old=GameCoverImage;GameCoverImage=cover;old?.Dispose();RenderGameSessionState();
    }
    private async Task EditLibraryNoteAsync()
    {
        if(_selectedGame is not { } game)return;await _rememberSelectedTask;var store=await RecentStore();if(IsDisposed)return;
        var record=store.Find(game.ExePath);if(record is null)return;
        _libraryMetadata=await (_libraryMetadataTask??=Task.Run(()=>new LibraryMetadata()));if(IsDisposed)return;
        var note=_libraryMetadata.Get(record.Id);
        {await EditNativeLibraryNoteAsync(store,record,game,note);return;}
    }
    private async Task ImportLibraryFolderAsync(string? selectedFolder=null)
    {
        using var folder=new FolderBrowserDialog{Description=UiLanguage.Text("选择游戏库文件夹，自动识别并导入游戏主程序")};
        if(selectedFolder is null){if(folder.ShowDialog(this)!=DialogResult.OK)return;selectedFolder=folder.SelectedPath;}
        await ImportLibraryPathsAsync([selectedFolder],true);
    }
    private async Task ImportLibraryPathsAsync(string[] paths,bool review)
    {
        var token = _desktopLifetime.Token;
        try { await _libraryImportGate.WaitAsync(token); }
        catch (OperationCanceledException) { return; }
        try
        {
            if(paths.Length==1 && paths[0].EndsWith(".html",StringComparison.OrdinalIgnoreCase))
            {
                var book=await Task.Run(()=>ChoiceBook.Detect(paths[0]),token);
                if(IsDisposed || token.IsCancellationRequested)return;
                if(book is null)DesktopStatus=UiLanguage.Text("未找到游戏主程序");
                else OpenTextPreparation(book);
                return;
            }
            DesktopStatus = UiLanguage.Format($"正在扫描文件夹…已找到 {0} 个入口");
            var scanning = true;
            IProgress<int> progress = new Progress<int>(count =>
            {
                if (scanning && !IsDisposed && !token.IsCancellationRequested)
                    DesktopStatus = UiLanguage.Format($"正在扫描文件夹…已找到 {count} 个入口");
            });
            var scan = await Task.Run(() => LibraryImport.Scan(paths, progress.Report, token), token);
            scanning = false;
            if (IsDisposed || token.IsCancellationRequested) return;
            var chosen=scan.Games;
            if(chosen.Length==0){DesktopStatus="未找到游戏主程序"+(scan.Skipped>0?$" · 已过滤 {scan.Skipped} 个辅助或重复程序":"")+"。";return;}
            var store=await RecentStore();int added=0,duplicates=0;var errors=new List<string>();
            var imported = new List<GameInfo>();
            var created=new List<RecentGame>();
            bool batch=paths.Any(Directory.Exists);
            var manual=paths.Where(File.Exists).Select(RecentGameStore.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < chosen.Length; i++)
            {
                string path = chosen[i];
                if(IsDisposed||token.IsCancellationRequested)return;
                DesktopStatus = UiLanguage.Format($"正在导入 {i+1}/{chosen.Length}：{Path.GetFileNameWithoutExtension(path)}");
                if(store.Find(path) is {} exists)
                {
                    if(manual.Contains(path))store.AddImport(exists.Name,path,true);
                    duplicates++;continue;
                }
                try
                {
                    var game = await Task.Run(() => {
                        var detected=GameDetector.Detect(path);
                        return detected with{Name=GameWindowNames.Fallback(path,detected.DataDirectory)};
                    }, token);
                    bool restored=store.Imports.Removed.Any(x=>SameGame(x.Game.ExePath,path));
                    var record=await Task.Run(()=>store.AddImport(game.Name,game.ExePath,manual.Contains(path)),token);
                    if(record==null){duplicates++;continue;}
                    if(batch&&!restored&&!manual.Contains(path))created.Add(record);
                    _libraryEngines[game.ExePath] = game.Engine;
                    if(!restored)imported.Add(game);
                    added++;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch(Exception ex){errors.Add(Path.GetFileName(path)+"："+SafeDiagnosticOutput.ExceptionSummary(ex));}
            }
            if(batch)await Task.Run(()=>store.FinishBatch(created,scan.Sidecars),token);
            RegisterLibraryRoots(paths.Where(Directory.Exists));
            RefreshLibraryImmediately();
            if(!IsDisposed){DesktopStatus=$"已导入 {added} 个游戏"+(scan.Skipped>0?$" · 过滤 {scan.Skipped} 个辅助或重复入口":"")+(duplicates>0?$" · 跳过 {duplicates} 个已有记录":"")+(errors.Count>0?$" · {errors.Count} 项失败：{errors[0]}":"")+(scan.Limited?" · 已达到本次扫描上限，其余游戏可分批导入":"");ScheduleLibraryRefresh();_=ReviewThenFillAsync(imported,chosen,token);
                if(batch&&scan.Sidecars.Length!=0)DesktopStatus+=" · "+UiLanguage.Text("导入检查与恢复")+" ↓";
                if(!batch&&chosen.Length==1&&duplicates==1)await OpenLibraryGameAsync(chosen[0]);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
        finally { _libraryImportGate.Release(); }
    }
    private async Task ReviewThenFillAsync(List<GameInfo> imported,string[] chosen,CancellationToken token)
    {
        await ReviewImportedGamesAsync(imported,token);
        if(!token.IsCancellationRequested&&!IsDisposed)await FillDefaultArtworkAsync(chosen);
    }
    private readonly SemaphoreSlim versionReviewGate=new(1,1);
    private async Task ReviewImportedGamesAsync(List<GameInfo> imported,CancellationToken token)
    {
        // The library is usable immediately. Serialize only the optional prompts,
        // never the next folder import, and recheck ownership before offering one.
        if(imported.Count==0)return;
        await Task.Yield();
        try { await versionReviewGate.WaitAsync(token); }
        catch(OperationCanceledException)when(token.IsCancellationRequested){return;}
        try
        {
            var store=await RecentStore();
            var candidates = store.SnapshotAll();
            var comparison = new TranslationVersionSuggestions.ImportComparison();
            foreach (var game in imported)
            {
                if(IsDisposed||token.IsCancellationRequested)return;
                try
                {
                    var record = store.Find(game.ExePath);
                    if(record==null||!File.Exists(record.ExePath))continue;
                    async Task<bool> StillEmpty()
                    {
                        var current=store.Find(game.ExePath);
                        return current?.Id==record.Id&&await Task.Run(()=>BatchRelocation.Empty(current),token)&&
                            !IsDisposed&&!token.IsCancellationRequested&&store.Find(game.ExePath)==current;
                    }
                    var basis=_fusion?.GameSettings(UiSettings,game.ExePath)??new ApiSettings();
                    comparison.Begin(game,basis,token);
                    await Task.Run(() => { using var icon = store.IconFor(record,token); },token);
                    var source=await Task.Run(()=>TranslationVersionSuggestions.Copy(game,candidates,token,comparison),token);
                    if(source==null&&_fusion is {} configForVersion)
                    {
                        var match=await Task.Run(()=>TranslationVersionSuggestions.NewVersion(game,record,candidates,basis,token,comparison),token);
                        var prior=match?.Prior??await Task.Run(()=>VersionMaterials.Find(game,record,candidates,configForVersion.State,comparison,basis,token),token);
                        if(prior!=null&&await StillEmpty()&&VersionMaterials.CanReceive(record,configForVersion.State))
                        {
                            using var choice=match==null?new ImportVersionWindow(record,prior):new ImportVersionWindow(record,match);
                            var result=choice.ShowDialog(this);
                            if(result is not (DialogResult.Yes or DialogResult.No)||!await StillEmpty()||
                               store.Find(prior.ExePath)?.Id!=prior.Id||store.Find(game.ExePath) is not {} receiving||
                               !VersionMaterials.CanReceive(receiving,configForVersion.State))continue;
                            if(result==DialogResult.Yes)
                            {
                                if(FusionAdapterInstaller.ProcessState(GameDetector.Detect(prior.ExePath))!=FusionGameProcessState.Stopped)
                                    throw new IOException(UiLanguage.Text("请先退出此游戏目录中的所有程序。"));
                                var jobs=OfflineJobs();
                                await Task.Run(()=>jobs.Move(prior,game,()=>store.RelocateExisting(prior.Id,game.ExePath,record.Id,prior.ExePath)),token);
                                candidates=store.SnapshotAll();
                            }
                            else if(result==DialogResult.No)
                            {
                                bool copyProfile=match==null||MixedGameTranslation.SameLanguage(configForVersion.GameSettings(UiSettings,prior.ExePath),basis);
                                VersionMaterials.Apply(store,prior,record,configForVersion,game,token,copyProfile);
                                _libraryMetadata?.Reload();
                                ScheduleLibraryRefresh();
                                if(match==null)continue;
                                string profile=configForVersion.GameProfileId(game.ExePath);
                                var linkSettings=configForVersion.GameSettings(UiSettings,game.ExePath);
                                await Task.Run(()=>TranslationVersionLinks.Connect(new(match.Prior.Id,match.Edition.Id),new(record.Id,""),linkSettings,profile,path=>comparison.Confirm(path,token)),token);
                            }
                        }
                    }
                    if(source!=null&&await StillEmpty()&&AppDialog.Show(this,UiLanguage.Text("可能是同一款游戏，要使用原来的译文吗？"),source.Name+"\n"+source.ExePath+"\n"+game.ExePath,AppDialogKind.Confirmation)==DialogResult.Yes){
                        if(!await StillEmpty()||store.Find(source.ExePath)?.Id!=source.Id)continue;
                        if(_fusion is not {} config||store.Find(game.ExePath) is not {} target||
                           !VersionMaterials.CanReceive(target,config.State))continue;
                        VersionMaterials.Apply(store,source,target,config,game,token);
                        store.UseTranslationLocation(record.Id,source);
                        _libraryMetadata?.Reload();
                        ScheduleLibraryRefresh();
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch(Exception ex){AppLog.Write("import-version",SafeDiagnosticOutput.ExceptionSummary(ex));}
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error){AppLog.Write("import-version",SafeDiagnosticOutput.ExceptionSummary(error));}
        finally {versionReviewGate.Release();}
    }
    private async Task IdentifyLibraryEnginesAsync(RecentGame[] records)
    {
        if(_libraryIdentifying||_libraryMetadata is null||_libraryMetadata.Notice.Length>0)return;
        _libraryIdentifying=true;bool changed=false;
        try
        {
            foreach(var record in records)
            {
                if(IsDisposed||_desktopLifetime.IsCancellationRequested)return;
                if(!EngineStructureDetection.NeedsRefresh(_libraryMetadata.Get(record.Id).Engine)&&!(ToolStructureDetection.IsKnownHelper(record.ExePath)&&_libraryMetadata.Get(record.Id).Engine!="辅助工具"))continue;
                string engine;
                try{engine=await Task.Run(()=>GameDetector.Detect(record.ExePath).Engine,_desktopLifetime.Token);}
                catch(OperationCanceledException){return;}
                catch{engine="待重新定位";}
                if(IsDisposed||_desktopLifetime.IsCancellationRequested)return;
                if(_libraryEngines.GetValueOrDefault(record.ExePath)!=engine){_libraryEngines[record.ExePath]=engine;changed=true;}
                // Re-read after awaiting detection: names, notes and categories may
                // have changed meanwhile. An unchanged unknown result must not start
                // another save/refresh cycle.
                var latest=_libraryMetadata.Get(record.Id);
                if(latest.Engine!=engine){_libraryMetadata.Save(record.Id,latest with{Engine=engine});changed=true;}
            }
        }
        catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
        finally{_libraryIdentifying=false;if(changed&&!IsDisposed)ScheduleLibraryRefresh();}
    }
    private async Task EditLibraryRetentionAsync()
    {
        try
        {
            var store=await RecentStore();if(IsDisposed)return;
            {await EditNativeLibraryRetentionAsync(store);return;}
        }
        catch(Exception ex) when(DesktopActionErrors.Recoverable(ex)){if(!IsDisposed)DesktopActionErrors.Report(ex);}
    }
}
