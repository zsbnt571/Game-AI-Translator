using W=System.Windows;
using WC=System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal sealed class NativeCatalogJobs182:NativeDialogWindow
{
    private readonly CatalogJobs182 jobs;
    private readonly NativeRecordGrid records=new(("任务",1));
    private readonly OfflineLibraryPicker library;
    private readonly Func<string,string,Task>? openGame;
    private readonly WC.Button readGames, prepareGames, detailGame, launchGame, missingGames, editionsGame;
    private readonly WC.WrapPanel pages;
    private readonly WC.TextBox taskSearch=NativeDialogControls.Input();
    private readonly WC.ComboBox taskState=NativeDialogControls.Choice(["全部状态","进行中","已暂停","需处理","已完成"]);
    private readonly WC.TextBlock taskCount=NativeDialogControls.Text("");
    private readonly WC.Button resetFilters;
    private bool resettingFilters;
    private readonly WC.TextBlock empty=NativeDialogControls.Text("暂无预译任务");
    private readonly Dictionary<string,NativeRecordRow> taskRows = new();
    private RecentGame[] games;
    private RecentGame[] initialSelection;
    private bool catalogLoaded;
    private readonly WC.TextBlock status=NativeDialogControls.Text("选择游戏后可开始预译，也可以免费预览原文。"),pageText=NativeDialogControls.Text("");
    private readonly Func<RecentGame,Task<(GameInfo Game,ApiSettings Settings,string Profile)>> resolve;
    private readonly Func<GameInfo,(ApiSettings Settings,string Profile)> settingsFor;
    private readonly Func<CatalogJob182,ApiSettings>? resolveEdition;
    private readonly Func<string,ApiSettings,CancellationToken,Task<string>> translate;
    private readonly System.Windows.Threading.DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private readonly WC.TabControl tabs=new();
    private bool busy;
    private int page;
    private string shown="",capabilityStatus="";
    internal static void ShowMissing(IWin32Window owner, RecentGame game, Func<ApiSettings> profile,
        Func<GameInfo,ApiSettings,string[],bool> confirm, Action showTasks, IReadOnlySet<string>? encountered=null)
    {
        var window=new NativeDialogWindow("还没翻的",680,500);
        using var samples=new WpfGameTextSamples(()=>Task.FromResult(new[]{game}),_=>profile(),
            ()=>game.ExePath,(_,_)=>{},_=>{},confirm,()=>{window.Close();showTasks();},focusMissing:true,encountered:encountered);
        window.Content=new WC.ScrollViewer{Content=samples,Padding=new(18),VerticalScrollBarVisibility=WC.ScrollBarVisibility.Auto};
        window.ShowDialog(owner);
    }
    internal NativeCatalogJobs182(CatalogJobs182 jobs,RecentGame[] games,RecentGame[] selected,
        Func<RecentGame,Task<(GameInfo Game,ApiSettings Settings,string Profile)>> resolve,
        Func<GameInfo,(ApiSettings Settings,string Profile)> settingsFor,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,
        Func<RecentGame,Task<GameInfo>>? detect=null, Func<string,string,Task>? openGame=null, bool showRecords=false, Func<RecentGame,string>? displayName=null, Func<GameInfo,ApiSettings,string[],bool>? confirmMissing=null,
        Action<GameInfo,IWin32Window>? editEditions=null,Func<CatalogJob182,ApiSettings>? resolveEdition=null):base("离线预译",1080,720)
    {
        this.jobs=jobs;this.resolve=resolve;this.settingsFor=settingsFor;this.translate=translate;this.openGame=openGame;
        this.resolveEdition=resolveEdition;
        this.games=games;initialSelection=selected;
        W.Automation.AutomationProperties.SetAutomationId(this,"CatalogJobs182");
        readGames=Button("预览原文",()=>Add(CatalogJobKind182.Read),"QueueRead182");
        prepareGames=Button("开始预译…",()=>Add(CatalogJobKind182.Prepare),"QueuePrepare182");
        launchGame=Button("翻译并启动",()=>Open(false,true),"OfflineLaunchGame");
        detailGame=Button("游戏详情",()=>Open(false,false),"OfflineGameDetail");
        prepareGames.SetResourceReference(WC.Control.BackgroundProperty,"Fusion.Accent");
        prepareGames.Foreground=System.Windows.Media.Brushes.White;
        readGames.ToolTip=UiLanguage.Text("免费查看游戏中的原文和来源");
        missingGames=Button("补漏译",async()=>{
            if(confirmMissing is null||library.Selection is not [var choice])return;
            var record=choice.Record;var resolved=await resolve(record);
            ShowMissing(this,record,()=>settingsFor(resolved.Game).Settings,confirmMissing,()=>tabs.SelectedIndex=1);
        },"OfflineMissingSources");
        missingGames.Visibility=confirmMissing is null?W.Visibility.Collapsed:W.Visibility.Visible;
        editionsGame=Button("译文版本…",async()=>
        {
            if(editEditions is null||library.Selection is not [var item])return;
            var resolved=await resolve(item.Record);
            if(!IsDisposed)editEditions(resolved.Game,this);
        },"OfflineTranslationEditions");
        editionsGame.Visibility=editEditions is null?W.Visibility.Collapsed:W.Visibility.Visible;
        library=new(detect,NativeDialogControls.Row(prepareGames,editionsGame,missingGames,readGames,launchGame,detailGame),displayName);
        library.View.SelectionChanged+=(_,_)=>UpdateActions();
        tabs.Items.Add(new WC.TabItem{Header="游戏库",Content=library.Content});
        var tasks=new WC.DockPanel();
        var filters=new WC.Grid {Margin=new(0,0,0,8)};
        filters.ColumnDefinitions.Add(new());
        filters.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        filters.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        W.Automation.AutomationProperties.SetAutomationId(taskSearch,"OfflineTaskSearch");
        W.Automation.AutomationProperties.SetAutomationId(taskState,"OfflineTaskStateFilter");
        filters.Children.Add(WpfModificationLayout.Search(taskSearch,"搜索游戏、引擎或模型"));
        taskState.SelectedIndex=0;
        taskState.MinWidth=100; taskState.Margin=new(10,0,0,0);
        WpfUiLanguage.Property(taskState,W.Automation.AutomationProperties.NameProperty,"任务状态");
        WC.Grid.SetColumn(taskState,1);filters.Children.Add(taskState);
        taskCount.VerticalAlignment=W.VerticalAlignment.Center;taskCount.Margin=new(12,0,0,0);
        WC.Grid.SetColumn(taskCount,2);filters.Children.Add(taskCount);
        WC.DockPanel.SetDock(filters,WC.Dock.Top);tasks.Children.Add(filters);
        WpfSearchInteraction.EnableFind(tasks,taskSearch);
        resetFilters=Button("清除筛选",()=>{ResetTaskFilters();taskSearch.Focus();return Task.CompletedTask;},"OfflineResetFilters");
        taskSearch.TextChanged+=(_,_)=>FilterTasks();taskState.SelectionChanged+=(_,_)=>FilterTasks();
        records.View.HeadersVisibility=WC.DataGridHeadersVisibility.None;
        records.View.RowHeight=double.NaN;
        records.View.CanUserResizeRows=false;
        records.View.Columns.Clear();
        var presenter=new W.FrameworkElementFactory(typeof(WC.ContentPresenter));
        presenter.SetBinding(WC.ContentPresenter.ContentProperty,new System.Windows.Data.Binding(nameof(NativeRecordRow.Presentation)));
        records.View.Columns.Add(new WC.DataGridTemplateColumn {
            Width=new WC.DataGridLength(1,WC.DataGridLengthUnitType.Star),
            CellTemplate=new W.DataTemplate {VisualTree=presenter} });
        W.Automation.AutomationProperties.SetAutomationId(records.View,"OfflineTaskQueue");
        pages=NativeDialogControls.Row(Button("上一页",()=>{page--;shown="";Refresh();return Task.CompletedTask;}),pageText,
            Button("下一页",()=>{page++;shown="";Refresh();return Task.CompletedTask;}));
        WC.DockPanel.SetDock(pages,WC.Dock.Bottom);tasks.Children.Add(pages);
        var list=new WC.Grid();list.Children.Add(records.View);
        empty.HorizontalAlignment=W.HorizontalAlignment.Center;empty.VerticalAlignment=W.VerticalAlignment.Center;
        var noResults=new WC.StackPanel{HorizontalAlignment=W.HorizontalAlignment.Center,VerticalAlignment=W.VerticalAlignment.Center};
        noResults.Children.Add(empty);noResults.Children.Add(resetFilters);list.Children.Add(noResults);tasks.Children.Add(list);
        tabs.Items.Add(new WC.TabItem{Header="任务队列",Content=tasks});
        Content=NativeDialogControls.Layout(tabs,status,false);
        tabs.SelectedIndex=showRecords?1:0;
        tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,tabs)&&IsLoaded)LoadPicker();};
        records.SelectionChanged+=(_,_)=>UpdateActions();
        timer.Tick+=(_,_)=>Refresh();
        Loaded+=(_,_)=>{LoadPicker();Refresh();UpdateActions();timer.Start();};
        Closed+=(_,_)=>timer.Stop();
    }
    internal void Navigate(RecentGame[] current, RecentGame[] selected, bool showRecords)
    {
        if(!games.SequenceEqual(current)){games=current;catalogLoaded=false;}
        initialSelection=selected;
        tabs.SelectedIndex=showRecords?1:0;
        LoadPicker();
        if(selected.Length>0 && catalogLoaded)library.Select(selected);
        if(WindowState==W.WindowState.Minimized)WindowState=W.WindowState.Normal;
        Activate();
    }
    private async void LoadPicker()
    {
        if(catalogLoaded||tabs.SelectedIndex!=0)return;
        catalogLoaded=true;
        try {await library.Load(games,initialSelection,()=>IsDisposed);if(!IsDisposed)UpdateActions();}
        catch(Exception e){if(!IsDisposed)status.Text=UiOperationText.Error(e);}
    }
    private void UpdateActions()
    {
        if (busy)
        {
            readGames.IsEnabled = prepareGames.IsEnabled = missingGames.IsEnabled = false;
            launchGame.IsEnabled = detailGame.IsEnabled = false;
            return;
        }
        var selected=library.Selection;
        bool offline=selected.Length>0 && selected.All(i=>i.Route is OfflineRoute.InGame or OfflineRoute.Export);
        readGames.IsEnabled=prepareGames.IsEnabled=offline;
        missingGames.IsEnabled=offline&&selected.Length==1;
        launchGame.IsEnabled=openGame is not null && selected is [{Route:OfflineRoute.InGame or OfflineRoute.Live}];
        detailGame.IsEnabled=openGame is not null && selected.Length==1;
        editionsGame.IsEnabled=!busy&&selected is [{Route:OfflineRoute.InGame or OfflineRoute.Export}];
        var blocked=selected.FirstOrDefault(i=>i.Route is OfflineRoute.Unsupported or OfflineRoute.Error or OfflineRoute.Missing);
        string reason=tabs.SelectedIndex==0 && blocked is not null ? blocked.Record.Name+" · "+blocked.Reason : "";
        if(reason.Length>0)status.Text=reason;
        else if(capabilityStatus.Length>0&&status.Text==capabilityStatus)status.Text="选择游戏后可开始预译，也可以免费预览原文。";
        capabilityStatus=reason;
    }
    private async Task Open(bool fromJob,bool launch,CatalogJob182? job=null)
    {
        if(openGame is null)return;
        string? path=fromJob?job?.Game.ExePath:library.Selection.SingleOrDefault()?.Record.ExePath;
        if(path is null)return;
        var record=games.FirstOrDefault(g=>string.Equals(path,g.ExePath,StringComparison.OrdinalIgnoreCase));
        if(record is null || !File.Exists(path)){status.Text="请在游戏库重新定位游戏程序。";return;}
        if(launch)
        {
            var current=await resolve(record);
            if(!GameCapabilities.EmbeddedTranslation(current.Game)){var capability=OfflineTranslationCapabilities.Inspect(current.Game);status.Text=capability.CanRead?"此游戏当前仅可读取与导出。":capability.Reason;return;}
            if(job?.EditionScope is null && job is not null && CatalogJobs182.ProfileStamp(current.Settings)!=job.ProfileStamp)
            {status.Text="翻译方案已变更。请核对游戏详情中的方案，或按当前方案重新准备译文。";return;}
            if(job?.EditionScope is null && FusionConfiguration.Missing(current.Settings).Count>0)
            {Close();await openGame(path,"detail");return;}
        }
        Close();
        await openGame(path,launch?(job?.EditionScope is {} scope?"edition:"+scope.EditionId:"launch"):"detail");
    }
    private WC.Button Button(string title,Func<Task> work,string id="")
    {
        var button=NativeDialogControls.Button(title,()=>{});if(id.Length>0)W.Automation.AutomationProperties.SetAutomationId(button,id);
        button.Click += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            button.IsEnabled = false;
            UpdateActions();
            try { await work(); }
            catch (Exception e) { if (!IsDisposed) status.Text = UiOperationText.Error(e); }
            finally
            {
                busy = false;
                if (!IsDisposed) { button.IsEnabled = true; shown = ""; Refresh(); }
            }
        };
        return button;
    }
    private async Task Add(CatalogJobKind182 kind,string? jobPath=null)
    {
        var chosen=jobPath is null ? library.Selection.Select(i=>i.Record).ToArray() : games.Where(g=>string.Equals(g.ExePath,jobPath,StringComparison.OrdinalIgnoreCase)).ToArray();if(chosen.Length==0){status.Text="请先选择游戏，可按 Ctrl 或 Shift 多选。";return;}
        int added=0;
        var skipped=new List<string>();
        async Task<CatalogSelection> ResolveSelection(RecentGame record,CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var item=await resolve(record);
                token.ThrowIfCancellationRequested();
                string? reason=await Task.Run(()=>
                {
                    var capability=OfflineTranslationCapabilities.Inspect(item.Game);
                    if(!capability.CanRead)return capability.Reason;
                    if(kind==CatalogJobKind182.Prepare&&FusionConfiguration.Missing(item.Settings).Count>0)return "请先在游戏详情中设置翻译方案。";
                    if(kind==CatalogJobKind182.Prepare&&GameNativeLocalization.OnlyVisible(item.Game.ExePath,item.Settings))
                        return GameNativeLocalization.Notice(item.Settings.TargetLanguage);
                    return null;
                },token);
                return new(record,item.Game,item.Settings,item.Profile,reason);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
            catch(Exception error){return new(record,null,null,"",UiOperationText.Error(error));}
        }

        void Enqueue(CatalogSelection item)
        {
            if(item.Reason!=null){skipped.Add(item.Record.Name+" · "+UiLanguage.Text(item.Reason));return;}
            try
            {
                jobs.Enqueue(item.Game!,item.Settings!,item.Profile,kind,manuallyRequested:true,estimate:item.Estimate);
                added++;
            }
            catch(Exception error){skipped.Add(item.Record.Name+" · "+UiOperationText.Error(error));}
        }
        if(kind==CatalogJobKind182.Prepare)
        {
            using var dialog=new CatalogEstimateDialog(chosen,ResolveSelection);
            if(dialog.ShowDialog(this)!=System.Windows.Forms.DialogResult.Yes)return;
            foreach(var task in dialog.Selections)
            {
                var item=await task;
                if(IsDisposed)return;
                // A batch may be accepted while discovery is still running.
                // For CP932 wait for the estimate before this title can be queued.
                if(item is {Game.Engine:CatSceneCatalog.Engine,Settings:not null,Reason:null,Estimate:not null})
                {
                    await item.Estimate.Amount;
                    if(IsDisposed)return;
                    var warning=CatSceneCatalog.Warning(item.Game,item.Settings,item.Estimate.PendingCount);
                    if(warning.Length>0&&AppDialog.Show(this,"准备译文",item.Record.Name+warning,AppDialogKind.Confirmation)!=System.Windows.Forms.DialogResult.Yes)
                    {skipped.Add(item.Record.Name);continue;}
                }
                Enqueue(item);
            }
        }
        else foreach(var record in chosen)
        {
            var item=await ResolveSelection(record,CancellationToken.None);
            if(IsDisposed)return;
            Enqueue(item);
        }
        status.Text=UiLanguage.Format($"已加入 {added} 个{UiLanguage.Text(kind==CatalogJobKind182.Read?"读取":"预译")}任务。")
            +(skipped.Count>0?UiLanguage.Text("\n未加入：")+string.Join(Environment.NewLine,skipped):"");
        if(added>0){ResetTaskFilters();tabs.SelectedIndex=1;}
    }
    private Task Resume(CatalogJob182 job)
    {
        var capability=OfflineTranslationCapabilities.Inspect(job.Game);if(!capability.CanRead){status.Text=capability.Reason;return Task.CompletedTask;}
        var (settings,profileId)=settingsFor(job.Game);
        if(job.Kind==CatalogJobKind182.Prepare && FusionConfiguration.Missing(settings).Count>0){status.Text="请先在游戏详情中设置翻译方案。";return Task.CompletedTask;}
        if(job.Kind==CatalogJobKind182.Prepare&&AppDialog.Show(this,"继续预译？",$"{job.Game.Name}\n模型：{settings.Model}\n目标语言：{settings.TargetLanguage}\n继续可能调用收费接口；已经保存的合格译文会复用。"+CatSceneCatalog.Warning(job.Game,settings),AppDialogKind.Confirmation)!=System.Windows.Forms.DialogResult.Yes)return Task.CompletedTask;
        jobs.Resume(job.Id,settings,profileId,acceptProfileChange:job.Kind==CatalogJobKind182.Prepare&&job.EditionScope is null);return Task.CompletedTask;
    }
    private async Task TaskAction(CatalogJob182 displayed,string action)
    {
        if(busy)return;
        var job=jobs.Snapshot().FirstOrDefault(item=>item.Id==displayed.Id);
        if(job is null)return;
        busy=true;
        UpdateActions();
        try
        {
            switch(action)
            {
                case "pause": jobs.Pause(job.Id);break;
                case "resume": await Resume(job);break;
                case "prepare": await Add(CatalogJobKind182.Prepare,job.Game.ExePath);break;
                case "launch": await Open(true,true,job);break;
                case "inspect":
                    var p=job.EditionScope is {} edition
                        ? settingsFor(job.Game).Settings
                        : settingsFor(job.Game).Settings;
                    new NativeExperimentalCatalog(job.Game,p,p,translate).Show(this);
                    break;
                case "remove":
                    jobs.Remove(job.Id);
                    status.Text=UiLanguage.Text("任务已删除，已保存的译文可继续使用。");
                    break;
            }
        }
        catch(Exception error){if(!IsDisposed)status.Text=UiOperationText.Error(error);}
        finally{busy=false;if(!IsDisposed){shown="";Refresh();}}
    }
    internal static string State(CatalogJobState182 state)=>state switch{CatalogJobState182.Queued=>"排队中",CatalogJobState182.Running=>"执行中",CatalogJobState182.Pausing=>"正在暂停",CatalogJobState182.Paused=>"已暂停",CatalogJobState182.Completed=>"本次完成",CatalogJobState182.Partial=>"部分完成",_=>"失败"};
    private void FilterTasks()
    {
        if(resettingFilters)return;
        page=0;
        shown="";
        if(IsLoaded)Refresh();
    }
    private void ResetTaskFilters()
    {
        resettingFilters=true;
        try{taskSearch.Clear();taskState.SelectedIndex=0;}
        finally{resettingFilters=false;}
        FilterTasks();
    }
    private bool MatchesTask(CatalogJob182 job,string query)
    {
        bool stateMatches=taskState.SelectedIndex switch
        {
            1=>job.State is CatalogJobState182.Queued or CatalogJobState182.Running or CatalogJobState182.Pausing,
            2=>job.State==CatalogJobState182.Paused,
            3=>job.State is CatalogJobState182.Partial or CatalogJobState182.Failed,
            4=>job.State==CatalogJobState182.Completed,
            _=>true
        };
        return stateMatches && (query.Length==0 || job.Game.Name.Contains(query,StringComparison.OrdinalIgnoreCase)
            || job.Game.Engine.Contains(query,StringComparison.OrdinalIgnoreCase)
            || (job.Model??"").Contains(query,StringComparison.OrdinalIgnoreCase));
    }
    private ApplicationLanguage? lastLanguage;
    private void Refresh()
    {
        if(IsDisposed)return;
        if(tabs.SelectedIndex==0)library.RefreshCapabilities();
        UpdateActions();
        var all=jobs.Snapshot().Reverse().ToArray();
        string query=taskSearch.Text.Trim();
        bool filtered=query.Length>0||taskState.SelectedIndex>0;
        var matches=filtered?all.Where(job=>MatchesTask(job,query)).ToArray():all;
        int pageCount=Math.Max(1,(matches.Length+49)/50);
        page=Math.Clamp(page,0,pageCount-1);
        var visible=matches.Skip(page*50).Take(50).ToArray();
        var capabilities=visible.ToDictionary(j=>j.Id,j=>OfflineTranslationCapabilities.TracksMainResource(j.Game.Engine) || j.Capability is null
            ? OfflineTranslationCapabilities.Inspect(j.Game) : j.Capability);
        string signature=string.Join('|',all.Select(j=>j.Id+":"+j.Updated.Ticks))+":"+page+":"+UiLanguage.Current
            +string.Join('|',capabilities.Values.Select(c=>c.State+":"+c.Summary));
        if(signature==shown)return;
        shown=signature;
        library.SetHistory(all);
        var ids=visible.Select(j=>j.Id).ToHashSet();
        foreach(string id in taskRows.Keys.Where(id=>!ids.Contains(id)).ToArray())taskRows.Remove(id);
        var ordered=new List<NativeRecordRow>();
        foreach(var job in visible)
        {
            if(!taskRows.TryGetValue(job.Id,out var row))
            {
                row=new NativeRecordRow(1){Presentation=new OfflineTaskCard(job,TaskAction)};
                taskRows.Add(job.Id,row);
            }
            var card=(OfflineTaskCard)row.Presentation!;
            var capability=capabilities[job.Id];
            if(!ReferenceEquals(row.Tag,job)||lastLanguage!=UiLanguage.Current||card.Capability!=capability)
            {
                row.Tag=job;
                card.Update(job,openGame is not null,capability);
            }
            ordered.Add(row);
        }
        lastLanguage=UiLanguage.Current;
        if(!records.Rows.SequenceEqual(ordered))
        {
            var selected=records.View.SelectedItem as NativeRecordRow;
            records.Rows.Replace(ordered);
            if(selected is not null && ordered.Contains(selected))records.View.SelectedItem=selected;
        }
        pages.Visibility=pageCount>1?W.Visibility.Visible:W.Visibility.Collapsed;
        taskCount.Text=filtered?$"{matches.Length} / {all.Length}":UiLanguage.Format($"{all.Length} 项");
        empty.Text=UiLanguage.Text(filtered?"没有符合条件的任务":"暂无预译任务");
        empty.Visibility=matches.Length==0?W.Visibility.Visible:W.Visibility.Collapsed;
        resetFilters.Visibility=filtered && matches.Length==0?W.Visibility.Visible:W.Visibility.Collapsed;
        pageText.Text=$"{page+1} / {pageCount}";
        if(jobs.Notice.Length>0)status.Text=jobs.Notice;

    }
}

public sealed partial class MainForm
{
    private CatalogJobs182? _catalogJobs182;
    private NativeCatalogJobs182? _offlineCenter;
    private CatalogJobs182 OfflineJobs()
    {
        if(_catalogJobs182 is not null)return _catalogJobs182;
        _catalogJobs182=new(Path.Combine(AppDataPaths.Root,"catalog-jobs-182.json"),
            async(text,settings,token)=>(await _translationService.TranslatePlainAsync(text,settings,token)).Text);
        FormClosed+=(_,_)=>_catalogJobs182.Dispose();
        return _catalogJobs182;
    }
    private async Task OpenCurrentMissing(GameInfo game)
    {
        var store=await RecentStore();
        if(!CompactCurrent(game))return;
        var record=store.Find(game.ExePath)??new RecentGame("",game.Name,game.ExePath,DateTimeOffset.UtcNow);
        var encountered=CompactRecentSources(game,NativeGameTextProfile(game.ExePath)).ToHashSet(StringComparer.Ordinal);
        NativeCatalogJobs182.ShowMissing(this,record,()=>NativeGameTextProfile(game.ExePath),ConfirmMissingTranslation,
            ()=>_=OpenCatalogJobs182([record],showRecords:true),encountered);
    }
    internal bool ConfirmMissingTranslation(GameInfo game, ApiSettings scanned, string[] chosen)
    {
        var active=W.Application.Current?.Windows.OfType<NativeDialogWindow>().FirstOrDefault(w=>w.IsActive);
        return ConfirmMissingSelection((IWin32Window?)active??this,game,scanned,chosen,()=>NativeGameTextProfile(game.ExePath),
            current=>OfflineJobs().Enqueue(game,current,_fusion?.GameProfileId(game.ExePath)??"",CatalogJobKind182.Prepare,chosen,
                runtimeSession:CompactTranslation(game)));
    }
    internal static bool ConfirmMissingSelection(IWin32Window? owner,GameInfo game,ApiSettings scanned,string[] chosen,Func<ApiSettings> currentProfile,Action<ApiSettings> enqueue)
    {
        var current=currentProfile();
        string stamp=CatalogJobs182.ProfileStamp(scanned);
        if(CatalogJobs182.ProfileStamp(current)!=stamp)
            throw new IOException(UiLanguage.Text("翻译方案已变化，请重新读取原文。"));
        if(FusionConfiguration.Missing(current).Count>0)
            throw new IOException(UiLanguage.Text("请先在游戏详情设置翻译方案。"));
        string preview=string.Join("\n",chosen.Take(5).Select(s=>s.Length>100?s[..100]+"…":s));
        string prompt=string.Join("\n",game.Name,current.Model+" → "+UiLanguage.Text(UiTargetLanguageDisplay.DisplayFromCode(current.TargetLanguage)),
            string.Format(UiLanguage.Text("仅准备选中的 {0} 条原文，接口可能收费。"),chosen.Length),"",preview);
        prompt+=CatSceneCatalog.Warning(game,current,chosen.Length);
        if(AppDialog.Show(owner,"准备所选译文？",prompt,AppDialogKind.Confirmation)!=DialogResult.Yes)return false;
        if(CatalogJobs182.ProfileStamp(currentProfile())!=stamp)
            throw new IOException(UiLanguage.Text("翻译方案已变化，请重新读取原文。"));
        var allowed=GameBrandNames.AllowSelected(current,chosen);
        try{enqueue(current);}
        catch{GameBrandNames.SetExceptions(current.TranslationEditionId,allowed,false);throw;}
        return true;
    }
    internal async Task OpenCatalogJobs182(RecentGame[]? selected=null,bool showRecords=false)
    {
        try
        {
            var jobs=OfflineJobs();
            var store=await RecentStore();var all=await Task.Run(store.SnapshotAll);if(IsDisposed)return;
            if(_offlineCenter is {IsDisposed:false} existing){existing.Navigate(all.ToArray(),selected??[],showRecords);return;}
            (ApiSettings,string) Profile(GameInfo game)=>(NativeGameTextProfile(game.ExePath),_fusion?.GameProfileId(game.ExePath)??"");
            async Task<(GameInfo,ApiSettings,string)> Resolve(RecentGame record){var game=await Task.Run(()=>GameDetector.Detect(record.ExePath));var p=Profile(game);return(game,p.Item1,p.Item2);}
            async Task Open(string path,string action)
            {
                await OpenLibraryGameAsync(path);
                if(IsDisposed || !SameGame(path,_selectedGame?.ExePath)) return;
                OpenGameSession(_selectedGame!,withTranslation:true);
                if(action.StartsWith("edition:",StringComparison.Ordinal)&&GameCapabilities.EmbeddedTranslation(_selectedGame))
                {
                    if(_gameSessions.Get(_selectedGame!).Process==FusionGameProcessState.Stopped)
                        await RunGameActionAsync("launch");
                }
                if(action=="launch" && GameCapabilities.EmbeddedTranslation(_selectedGame))
                    await RunGameActionAsync("launch");
            }
            _offlineCenter=new(jobs,all.ToArray(),selected??[],Resolve,Profile,
                async(text,settings,token)=>(await _translationService.TranslatePlainAsync(text,settings,token)).Text,
                record=>_libraryCapabilityDetector(record.ExePath,_desktopLifetime.Token),Open,showRecords,record=>_libraryMetadata?.Get(record.Id).DisplayName??"",ConfirmMissingTranslation,
                OpenTranslationEditions,job=>NativeGameTextProfile(job.Game.ExePath));
            _offlineCenter.Show(this);
        }
        catch(Exception error){ShowFusionError(error);}
    }
}
