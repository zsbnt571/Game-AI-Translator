using W = System.Windows;
using WC = System.Windows.Controls;
namespace ScreenshotTranslationUiTester;
internal sealed class NativeExperimentalCatalog : NativeDetailToolWindow
{
    private readonly WpfCatalogPreparation pane;
    internal Task<bool> PreparationFinished=>pane.PreparationFinished;
    internal NativeExperimentalCatalog(GameInfo game,ApiSettings settings,ApiSettings translationSettings,Func<string,ApiSettings,CancellationToken,Task<string>>? translate,ExperimentalRpgCatalog.Result? initial=null,bool beforeLaunch=false,CatalogPreviewLoader? previewLoader=null):base("读取文本与准备译文 · "+game.Name,1140,790)
    {
        MinWidth=760;MinHeight=560;
        pane=new(this,Close,game,settings,translationSettings,translate,initial,beforeLaunch,previewLoader);
        Host(pane);
    }
}

internal sealed class WpfCatalogPreparation : WpfDetailTool
{
    private bool confirmWhenReady;
    private Action? tryConfirm;
    internal void RequestPreparation()
    {
        confirmWhenReady=true;
        Dispatcher.BeginInvoke((Action)(()=>tryConfirm?.Invoke()));
    }
    private double availableHeight=double.NaN;
    private int visibleRows;
    internal void SetAvailableHeight(double height)
    {
        availableHeight=height;
        Height=visibleRows>0&&double.IsFinite(height)?Math.Min(Math.Max(240,height),200+34d*visibleRows):double.NaN;
    }
    private readonly CancellationTokenSource cancellation=new();
    private ExperimentalRpgCatalog.Result? result;
    // Keep the source template and its opaque values, not a previously rendered
    // sentence. A language change must not reload files, cache entries or rows.
    private readonly NativeLocalizedTextBlock status = new() { Localize=false, TextWrapping=W.TextWrapping.Wrap, Margin=new(0,4,0,12) };
    private readonly NativeLocalizedTextBlock summary=new(){Localize=false,TextWrapping=W.TextWrapping.Wrap,Margin=new(0,3,0,8)};
    private Func<string> briefText=()=>UiLanguage.Text("正在读取原文…");
    private void Brief(Func<string> message){briefText=message;summary.Text=message();}
    private Func<string> statusText=()=>UiLanguage.Text("正在读取资源，请稍候…");
    private void SetStatus(Func<string> render){statusText=render;status.Text=render();}
    private void ShowProgress(CatalogTranslationPreparation.Progress progress,bool complete=false)
    {
        if(progress.CountingPending)
        {
            Brief(()=>UiLanguage.Text(progress.Status));
            SetStatus(()=>UiLanguage.Text(progress.Status));
            return;
        }
        Brief(()=>UiLanguage.Format($"已准备 {progress.Ready:N0} / {progress.Total:N0} 条")+(progress.Failed==0?"":" · "+UiLanguage.Format($"失败 {progress.Failed:N0} 条")));
        SetStatus(()=>complete
            ?UiLanguage.Format($"已准备 {progress.Ready:N0} / {progress.Total:N0} 条 · ")+UiLanguage.Text(progress.Status)
            :UiLanguage.Format($"已准备 {progress.Ready:N0} / {progress.Total:N0} 条 · 本次保存 {progress.Added:N0} 条 · 本次失败 {progress.Failed:N0} 条\n")+UiLanguage.Text(progress.Status));
    }
    private void ShowFailure(string prefix,Exception error)
    {
        string type=error.GetType().Name;
        string diagnostic=SafeDiagnosticOutput.Redact(error.Message);
        Brief(()=>UiLanguage.Text("操作未完成，展开更多可查看原因。"));
        SetStatus(()=>UiLanguage.Text(prefix)+type+": "+UiLanguage.Exact(diagnostic));
    }
    private CancellationTokenSource? preparation;
    internal override bool RetainWork=>preparation is not null;
    private readonly TaskCompletionSource<bool> preparationFinished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<bool> PreparationFinished=>preparationFinished.Task;
    internal WpfCatalogPreparation(IWin32Window owner,Action dismiss,GameInfo game,ApiSettings settings,ApiSettings translationSettings,Func<string,ApiSettings,CancellationToken,Task<string>>? translate,ExperimentalRpgCatalog.Result? initial=null,bool beforeLaunch=false,CatalogPreviewLoader? previewLoader=null,EditionPlayback? playback=null,string? providerModel=null,Action? publishFiles=null,Func<TranslationCoverage?>? liveCoverage=null):base(owner,dismiss)
    {
        bool textPatch=ScenarioFilePatch.CanOffer(game);
        bool offline=textPatch||OfflineResourceCatalog181.Supports(game)||(VisionaireCatalog183.Supports(game)&&game.AdapterId!="visionaire");bool readOnly=game.Engine=="raylib"||offline;if(readOnly)beforeLaunch=false;
        string[] eligibleSources=[];
        HashSet<string> inScope=new(StringComparer.Ordinal);
        var original=NativeDialogControls.Text("游戏原文");
        original.ToolTip=UiLanguage.Text("当前资源没有可切换的原文语言。");
        original.Visibility=W.Visibility.Collapsed;
        var profile=ApiSettingsSnapshot.Copy(translationSettings);Dictionary<string,string> cached=new(StringComparer.Ordinal);CancellationTokenSource? reading=null;
        previewLoader??=new(cache:(target,snapshot)=>CatalogPreviewLoader.Saved(target,snapshot,playback));bool started=false,refreshingSaved=false;int sourceCount=0,refreshRevision=0;
        var resourceLanguage=NativeDialogControls.Choice([]);
        resourceLanguage.Visibility=W.Visibility.Collapsed;
        W.Automation.AutomationProperties.SetAutomationId(resourceLanguage,"CatalogResourceLanguage");
        string[] locales=[];string requestedResourceLanguage="";bool updatingLocales=false;int readyCount=0;
        bool gameMaker = game.Engine == "GameMaker";
        var fileGrid=new NativeRecordGrid(("文件",28),("结果",14),("原文数",10),("说明",48));
        var textGrid = gameMaker
            ? new NativeRecordGrid(("文件",10),("脚本 / 事件",30),("原文",32),("译文",28))
            : new NativeRecordGrid(("文件",18),("字段 / 行",18),("原文",32),("译文",32));
        fileGrid.LocalizeColumns(1,3);
        foreach(var grid in new[]{fileGrid.View,textGrid.View})
        {
            grid.SetResourceReference(WC.DataGrid.ColumnHeaderStyleProperty,typeof(WC.Primitives.DataGridColumnHeader));
            grid.BorderThickness=new(1);
            grid.RowHeight=34;grid.MinColumnWidth=40;
            grid.EnableRowVirtualization=true;
            foreach(var column in grid.Columns.OfType<WC.DataGridTextColumn>())
            {
                var style=new W.Style(typeof(WC.TextBlock),column.ElementStyle);
                style.Setters.Add(new W.Setter(W.FrameworkElement.ToolTipProperty,
                    new W.Data.Binding("Text"){RelativeSource=W.Data.RelativeSource.Self}));
                column.ElementStyle=style;
            }
        }
        var translatedColumn=(WC.DataGridTextColumn)textGrid.View.Columns[3];
        var translationStyle=new W.Style(typeof(WC.TextBlock),translatedColumn.ElementStyle);
        var pending=new W.DataTrigger{Binding=new W.Data.Binding("Cells[3].IsHint"),Value=true};
        pending.Setters.Add(new W.Setter(WC.TextBlock.ForegroundProperty,new W.DynamicResourceExtension("Fusion.Muted")));
        translationStyle.Triggers.Add(pending);translatedColumn.ElementStyle=translationStyle;
        void ShowTranslation(NativeRecordRow row,string source)
        {
            if(cached.TryGetValue(source,out var value)&&!string.IsNullOrEmpty(value))row.Cells[3].Value=value;
            else row.Cells[3].SetHint(inScope.Contains(source)?"待预译":"未纳入本次预译");
        }
        ExperimentalRpgCatalog.Entry[] displayedEntries=[];
        int textPage182=0;const int textPageSize182=200;
        var pageLabel182=NativeDialogControls.Text("");var previous182=NativeDialogControls.Button("上一页",()=>{});var next182=NativeDialogControls.Button("下一页",()=>{});
        var textPanel182=new WC.DockPanel();var paging182=NativeDialogControls.Row(previous182,pageLabel182,next182);paging182.Margin=new(0,6,0,0);paging182.HorizontalAlignment=W.HorizontalAlignment.Right;WC.DockPanel.SetDock(paging182,WC.Dock.Bottom);textPanel182.Children.Add(paging182);textPanel182.Children.Add(textGrid.View);
        var tabs=new WC.TabControl{BorderThickness=new(0),Padding=new(0)};tabs.SetResourceReference(W.FrameworkElement.StyleProperty,"Fusion.CatalogTabs");tabs.Items.Add(new WC.TabItem{Header="文件读取结果",Content=fileGrid.View});tabs.Items.Add(new WC.TabItem{Header="原文与译文",Content=textPanel182});
        void Page182()
        {
            var entries=displayedEntries;int count=Math.Max(1,(entries.Length+textPageSize182-1)/textPageSize182);textPage182=Math.Clamp(textPage182,0,count-1);
            textGrid.Rows.Replace(entries.Skip(textPage182*textPageSize182).Take(textPageSize182).Select(e=>
            {var row=new NativeRecordRow(4){Tag=e.Text};string[] values=[gameMaker ? Path.GetFileName(e.File) : e.File,e.Location,e.Text];for(int i=0;i<3;i++)row.Cells[i].Value=values[i];ShowTranslation(row,e.Text);return row;}));
            pageLabel182.Text=$"{textPage182+1} / {count} · {entries.Length:N0} 处";previous182.IsEnabled=textPage182>0;next182.IsEnabled=textPage182+1<count;
        }
        previous182.Click+=(_,_)=>{textPage182--;Page182();};next182.Click+=(_,_)=>{textPage182++;Page182();};
        W.Automation.AutomationProperties.SetAutomationId(fileGrid.View,"CatalogFiles");W.Automation.AutomationProperties.SetAutomationId(textGrid.View,"CatalogTexts");W.Automation.AutomationProperties.SetAutomationId(tabs,"CatalogTabs");
        status.Text=statusText();W.Automation.AutomationProperties.SetAutomationId(status,"CatalogStatus");var export=NativeDialogControls.Button("导出完整提取结果",()=>{});export.IsEnabled=false;var prepare=WpfThemeResources.Button("准备译文","translate",()=>{},true);prepare.IsEnabled=false;var cancel=NativeDialogControls.Button("暂停",()=>{});cancel.IsEnabled=false;
        var incremental=NativeDialogControls.Button("只预译新增",()=>{});
        incremental.Height=36;
        incremental.Visibility=W.Visibility.Collapsed;
        W.Automation.AutomationProperties.SetAutomationId(incremental,"CatalogPrepareNew");
        WC.ToolTipService.SetShowOnDisabled(incremental,true);
        WpfUiLanguage.Property(incremental,W.FrameworkElement.ToolTipProperty,"只处理上次对比中新出现且尚无译文的句子。已翻译的原文和手工更正会保留。");
        string[] incrementalSources=[];
        void CountIncrement()
        {
            incrementalSources=result is null||beforeLaunch?[]:CatalogIncrement.Pending(result,inScope,cached);
            if(result?.NewRows is {Length:>0} changed&&!beforeLaunch)
                incremental.ToolTip=UiLanguage.Format($"新增或改动 {changed.Length} 条，本次范围内尚待翻译 {incrementalSources.Length} 条。已译和手动更正会保留。");
            incremental.Visibility=!beforeLaunch&&result?.NewRows is {Length:>0}?W.Visibility.Visible:W.Visibility.Collapsed;
            incremental.IsEnabled=prepare.IsEnabled&&incrementalSources.Length>0;
        }
        var supplement=NativeDialogControls.Button("继续读取 / 重试",()=>{});
        var rescan182=NativeDialogControls.Button("重新检查全部资源",()=>{});
        var versions182=NativeDialogControls.Button("来源与译文版本",()=>new NativeCatalogVersions182(game,profile).Show(DialogOwner));
        var diagnose182=NativeDialogControls.Button("漏词诊断",()=>{if(result is not null)new NativeCatalogDiagnostics182(game,profile,result,cached,textGrid.CurrentRow?.Tag as string??"").Show(DialogOwner);});
        W.Automation.AutomationProperties.SetAutomationId(rescan182,"CatalogRescan182");W.Automation.AutomationProperties.SetAutomationId(versions182,"CatalogVersionsButton182");W.Automation.AutomationProperties.SetAutomationId(diagnose182,"CatalogDiagnosisButton182");
        W.Automation.AutomationProperties.SetAutomationId(supplement,"CatalogSupplement");W.Automation.AutomationProperties.SetAutomationId(prepare,"CatalogPrepare");W.Automation.AutomationProperties.SetAutomationId(cancel,"CatalogCancel");
        supplement.ToolTip=UiLanguage.Text("补充读取可能需要较长时间；可以暂停，已有目录和译文会保留。");
        var identity=new NativeLocalizedTextBlock{Localize=false,Text=game.Name+" · "+LibraryDisplayText.Engine(game.Engine),TextWrapping=W.TextWrapping.Wrap,Margin=new(0,4,0,4)};
        W.Automation.AutomationProperties.SetAutomationId(identity,"CatalogIdentity");
        var boundary=NativeDialogControls.Text(ScenarioFilePatch.Hint(game)??(OfflineTranslationCapabilities.TracksOfflineResource(game)?OfflineTranslationCapabilities.TextBoundary(game):ChoiceBook.IsBook(game)?ChoiceBook.Output(game.ExePath):offline?(KiriScenario.Supports(game.Engine)?KiriScenario.Boundary:OfflineResourceCatalog181.Boundary):readOnly?BenxStoryCatalog180.Boundary:"读取原文免费。准备译文前会单独确认方案和范围。"));
        var mode=new NativeLocalizedTextBlock{Localize=false,Margin=new(0,0,0,6),TextWrapping=W.TextWrapping.Wrap};
        mode.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        W.Automation.AutomationProperties.SetAutomationId(summary,"CatalogOverview");
        W.Automation.AutomationProperties.SetAutomationId(mode,"CatalogProfile");
        summary.FontSize=15;summary.FontWeight=W.FontWeights.SemiBold;
        var advanced=new WC.StackPanel{Visibility=W.Visibility.Collapsed,Margin=new(0,8,0,0)};
        tabs.Margin=new(0,8,0,0);tabs.SelectedIndex=1;
        var more=WpfThemeResources.Button("读取工具","down",()=>{});
        more.Click+=(_,_)=>{
            bool open=advanced.Visibility!=W.Visibility.Visible;
            advanced.Visibility=open?W.Visibility.Visible:W.Visibility.Collapsed;
            WpfThemeResources.SetButton(more,open?"收起":"读取工具",open?"up":"down");
        };
        W.Automation.AutomationProperties.SetAutomationId(more,"CatalogMore");
        advanced.Children.Add(NativeDialogControls.Row(supplement,rescan182,export,versions182,diagnose182));
        var patch=NativeDialogControls.Button("添加译文补丁",()=>{});
        var undo=NativeDialogControls.Button("移除译文补丁",()=>{});
        ChoiceBookLive? bookLive=null;
        var connect=NativeDialogControls.Button("浏览器内嵌",()=>{});
        var disconnect=NativeDialogControls.Button("停止内嵌",()=>{});
        var browserHint=new NativeLocalizedTextBlock{Localize=false,TextWrapping=W.TextWrapping.Wrap,Margin=new(0,4,0,6)};
        void LiveHint()
        {
            if(!ChoiceBook.IsBook(game))return;
            browserHint.Text=bookLive==null?UiLanguage.Text("连接后只同步本页已准备的译文。关闭本页会移除临时文件。"):
                UiLanguage.Text("请保持本页打开，在浏览器中打开游戏旁边的文件。")+" "+ChoiceBookLive.Output(game.ExePath);
        }
        if(ChoiceBook.IsBook(game))
        {
            W.Automation.AutomationProperties.SetAutomationId(connect,"CatalogBookConnect");
            W.Automation.AutomationProperties.SetAutomationId(disconnect,"CatalogBookDisconnect");
            advanced.Children.Add(NativeDialogControls.Row(connect,disconnect));
            advanced.Children.Add(browserHint);
            LiveHint();
            connect.Click+=async(_,_)=>{
                if(bookLive!=null||preparation!=null||reading!=null||refreshingSaved||IsDisposed)return;
                preparation=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                var token=preparation.Token;
                UpdateActions();
                try
                {
                    var map=BookEntries();
                    var session=await Task.Run(()=>ChoiceBookLive.Start(game,map,token),token);
                    if(IsDisposed||token.IsCancellationRequested)session.Dispose();
                    else bookLive=session;
                }
                catch(OperationCanceledException){ }
                catch(Exception ex){if(!IsDisposed)ShowFailure("",ex);}
                finally{preparation.Dispose();preparation=null;if(!IsDisposed){LiveHint();UpdateActions();}}
            };
            disconnect.Click+=(_,_)=>{StopBook();LiveHint();UpdateActions();};
            Released+=StopBook;
        }
        Dictionary<string,string> BookEntries()=>cached.Where(p=>inScope.Contains(p.Key))
            .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        void StopBook()
        {
            var active=bookLive;bookLive=null;
            try{active?.Dispose();}
            catch(Exception ex)
            {
                if(IsDisposed)AppLog.Write("choice-book",SafeDiagnosticOutput.ExceptionSummary(ex));
                else ShowFailure("",ex);
            }
        }
        void SyncBook()
        {
            if(bookLive==null)return;
            try{bookLive.Publish(BookEntries());}
            catch{StopBook();LiveHint();throw;}
        }
        if(textPatch || KiriScenario.Supports(game.Engine) || ChoiceBook.IsBook(game))
        {
            W.Automation.AutomationProperties.SetAutomationId(patch,"CatalogAddKag");
            W.Automation.AutomationProperties.SetAutomationId(undo,"CatalogUndoKag");
            advanced.Children.Add(NativeDialogControls.Row(patch,undo));
            patch.Click+=async(_,_)=>await ChangePatch(false);
            undo.Click+=async(_,_)=>await ChangePatch(true);
        }
        async Task ChangePatch(bool restore)
        {
            if(preparation!=null || reading!=null || refreshingSaved || IsDisposed)return;
            var map=cached.Where(x=>inScope.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal);
            preparation=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            var token=preparation.Token;
            UpdateActions();
            try
            {
                await Task.Run(()=>{
                    if(ChoiceBook.IsBook(game))ChoiceBook.Change(game,restore,map,token);
                    else if(textPatch)ScenarioFilePatch.Change(game,restore,map,result?.SourceCatalog?.SelectedLanguage??"",token);
                    else if(restore)KiriScenario.Restore(game);
                    else KiriScenario.Install(game,map,token);
                },token);
                if(!IsDisposed)SetStatus(()=>UiLanguage.Text(restore?"已移除译文补丁。":"已添加译文补丁。")+(ChoiceBook.IsBook(game)?" "+ChoiceBook.Output(game.ExePath):""));
            }
            catch(OperationCanceledException){ }
            catch(Exception ex){if(!IsDisposed)ShowFailure("",ex);}
            finally{preparation.Dispose();preparation=null;UpdateActions();}
        }
        advanced.Children.Add(status);if(offline||readOnly||OfflineTranslationCapabilities.TracksOfflineResource(game))advanced.Children.Add(boundary);
        foreach(var (button,hint) in new[]{(rescan182,"从头重新检查游戏资源"),(export,"保存原文、译文与文件位置"),(versions182,"查看历次读取的资源和译文版本"),(diagnose182,"查看所选原文的来源与译文匹配情况")})
            WpfUiLanguage.Property(button,W.FrameworkElement.ToolTipProperty,hint);
        string preferredLocale="";
        void RefreshResourceLanguages()
        {
            updatingLocales=true;
            try
            {
                resourceLanguage.ItemsSource=UiTargetLanguageDisplay.ResourceChoices(locales,preferredLocale,
                    game.AdapterId=="renpy" || game.Engine=="Unreal Engine");
                resourceLanguage.SelectedIndex=Array.FindIndex(locales,l=>l.Equals(requestedResourceLanguage,StringComparison.OrdinalIgnoreCase))+1;
                resourceLanguage.Visibility=locales.Length>0?W.Visibility.Visible:W.Visibility.Collapsed;
                original.Visibility=locales.Length==0?W.Visibility.Visible:W.Visibility.Collapsed;
            }
            finally { updatingLocales=false; }
        }
        void RefreshLanguage(object? sender,EventArgs e)
        {
            if(IsDisposed)return;
            if(DialogOwner is NativeExperimentalCatalog window)window.Title=UiLanguage.Text("离线预译")+" · "+game.Name;
            if(locales.Length>0)RefreshResourceLanguages();
            LiveHint();status.Text=statusText();summary.Text=briefText();
            mode.Text=(providerModel??profile.Model)+" → "+UiLanguage.Text(UiTargetLanguageDisplay.DisplayFromCode(profile.TargetLanguage));
            supplement.ToolTip=UiLanguage.Text("补充读取可能需要较长时间；可以暂停，已有目录和译文会保留。");
        }
        UiLanguage.LanguageChanged+=RefreshLanguage;Loaded+=RefreshLanguage;Released+=()=>UiLanguage.LanguageChanged-=RefreshLanguage;
        RefreshLanguage(null,EventArgs.Empty);
        if(liveCoverage!=null)
        {
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            timer.Tick+=(_,_)=>{if(IsVisible && preparation is null && reading is null)summary.Text=briefText();};
            Loaded+=(_,_)=>timer.Start();Unloaded+=(_,_)=>timer.Stop();Released+=timer.Stop;
        }
        bool launchSavedRequested=false;var launchSaved=NativeDialogControls.Button("使用已保存译文并启动",()=>{});
        launchSaved.Visibility=beforeLaunch?W.Visibility.Visible:W.Visibility.Collapsed;
        void FinishSavedLaunch(){preparationFinished.TrySetResult(true);Dismiss();}
        launchSaved.Click+=(_,_)=>{launchSavedRequested=true;launchSaved.IsEnabled=false;if(preparation is null)FinishSavedLaunch();else preparation.Cancel();};
        var main=new WC.StackPanel();
        if(owner is NativeExperimentalCatalog)main.Children.Add(identity);
        main.Children.Add(WpfActionLayout.Row(summary,mode));
        resourceLanguage.MaxWidth=340;
        foreach(var button in new[]{prepare,cancel,more,launchSaved})button.Height=36;
        main.Children.Add(WpfActionLayout.Row(prepare,incremental,cancel,resourceLanguage,original,more,launchSaved));main.Children.Add(advanced);
        var layout=new WC.Grid{Margin=owner is NativeExperimentalCatalog?new(18):new(0)};
        layout.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        layout.RowDefinitions.Add(new(){Height=new(1,W.GridUnitType.Star),MinHeight=150});
        layout.Children.Add(main);WC.Grid.SetRow(tabs,1);layout.Children.Add(tabs);
        Content=layout;
        bool embedded=owner is not NativeExperimentalCatalog;
        void SizeTable()
        {
            if(!embedded)return;
            bool ready=result!=null;
            tabs.Visibility=ready?W.Visibility.Visible:W.Visibility.Collapsed;
            layout.RowDefinitions[1].MinHeight=ready?120:0;
            visibleRows=ready?Math.Max(1,tabs.SelectedIndex==0?fileGrid.Rows.Count:textGrid.Rows.Count):0;
            SetAvailableHeight(availableHeight);
        }
        SizeTable();
        tabs.SelectionChanged+=(_,e)=>{if(e.OriginalSource==tabs)SizeTable();};
        void UpdateActions()
        {
            if(IsDisposed)return;bool busy=preparation is not null||reading is not null;
            var capability=OfflineTranslationCapabilities.Inspect(game);
            if(textPatch || KiriScenario.Supports(game.Engine) || ChoiceBook.IsBook(game))
            {
                bool installed=textPatch?ScenarioFilePatch.HasRecord(game):ChoiceBook.IsBook(game)?ChoiceBook.HasRecord(game):KiriScenario.HasRecord(game);
                connect.IsEnabled=!busy&&bookLive==null&&readyCount>0;
                disconnect.IsEnabled=bookLive!=null;
                patch.IsEnabled=!busy&&!installed&&readyCount>0&&(!KiriScenario.Supports(game.Engine)||KiriScenario.AllowStatic(game));
                undo.IsEnabled=!busy&&installed;
            }
            resourceLanguage.IsEnabled=!busy;
            prepare.IsEnabled=capability.CanPrepare&&!busy&&result is not null&&translate is not null&&sourceCount>0;
            prepare.ToolTip=UiLanguage.Text(!capability.CanPrepare?capability.Reason:busy?"正在读取或准备译文。":
                result==null?"正在读取原文…":sourceCount==0?"当前范围没有可预译的原文。":"准备译文前会确认范围和方案。");
            incremental.IsEnabled=prepare.IsEnabled&&incrementalSources.Length>0;
            WC.ToolTipService.SetShowOnDisabled(prepare,true);
            export.IsEnabled=capability.CanExport&&!busy&&result is not null;supplement.IsEnabled=capability.CanRead&&!busy;cancel.IsEnabled=busy;rescan182.IsEnabled=capability.CanRead&&!busy;diagnose182.IsEnabled=result is not null;versions182.IsEnabled=!busy;
            cancel.Visibility=busy?W.Visibility.Visible:W.Visibility.Collapsed;
            if(!busy&&!capability.CanRead){SetStatus(()=>UiLanguage.Exact(capability.Reason));Brief(()=>UiLanguage.Exact(capability.Reason));}
        }
        async Task ReadPreview(bool collect,ExperimentalRpgCatalog.Result? supplied=null,bool force182=false)
        {
            if(reading is not null||preparation is not null||IsDisposed)return;
            var capability=OfflineTranslationCapabilities.Inspect(game);if(!capability.CanRead){UpdateActions();return;}
            refreshRevision++;
            reading=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);var token=reading.Token;UpdateActions();
            Brief(()=>UiLanguage.Text(collect?"正在补充读取…":"正在读取原文…"));
            SetStatus(()=>UiLanguage.Text(collect?"正在补充读取资源；可暂停，已有目录和译文会保留。":"正在读取已有资源并检查译文缓存…"));
            try
            {
                using var scan182=new CatalogScan182(game.ExePath,p=>
                {
                    if(IsDisposed||Dispatcher.HasShutdownStarted||token.IsCancellationRequested)return;
                    Dispatcher.BeginInvoke((Action)(()=>{if(reading is not null&&!IsDisposed&&!token.IsCancellationRequested)SetStatus(()=>$"{p.Resource}\n已处理资源 {p.Completed} · 复用 {p.Reused} · {p.Seconds:F1} 秒 · {p.Reason}");}));
                },force182);
                var preview=await previewLoader.LoadAsync(game,profile,supplied,collect,token,requestedResourceLanguage);
                var files = await Task.Run(() => preview.Catalog.Files.Select(file =>
                {
                    token.ThrowIfCancellationRequested();
                    var row = new NativeRecordRow(4);
                    object?[] values = [file.File, file.Status, file.Texts, file.Detail];
                    for (int i = 0; i < 4; i++)
                    {
                        row.Cells[i].Value = values[i];
                        row.Cells[i].Localized = i is 1 or 3 || (i == 0 && file.File is ("资源目录（汇总）" or "游戏目录"));
                    }
                    return row;
                }).ToArray(), token);
                token.ThrowIfCancellationRequested();if(IsDisposed)return;
                result=preview.Catalog;displayedEntries=preview.DisplayEntries;cached=preview.Cached;eligibleSources=preview.Sources;inScope=eligibleSources.ToHashSet(StringComparer.Ordinal);sourceCount=eligibleSources.Length;readyCount=preview.Ready;CountIncrement();SyncBook();
                {
                    bool unreal=game.Engine=="Unreal Engine";
                    var available=unreal ? await Task.Run(()=>UnrealPreparationCatalog.AvailableLocales(game.ExePath),token) :
                        result.SourceCatalog?.AvailableLanguages ?? [];
                    token.ThrowIfCancellationRequested();if(IsDisposed)return;
                    var allowed=TranslationLanguagePolicy.Selected(profile);
                    locales=available.Where(l=>allowed.Length==0||allowed.Contains(TranslationLanguagePolicy.Canonical(l))).ToArray();
                    preferredLocale=unreal ? UnrealPreparationCatalog.PreferredLocale(game.ExePath,profile) : result.SourceCatalog?.SelectedLanguage ?? "";
                    RefreshResourceLanguages();
                }
                fileGrid.Rows.Replace(files);textPage182=0;Page182();SizeTable();
                var read=preview.Catalog;
                Brief(()=>CatalogSummary());

                SetStatus(()=>UiLanguage.FormatTemplate("本次离线目录有 {0} 处原文，去重后 {1} 句。",read.Entries.Length.ToString("N0"),preview.Unique.ToString("N0"))
                    +(read.Complete?"":"\n"+UiLanguage.Text("仍有未读取内容，请查看文件结果。")));
            }
            catch(OperationCanceledException){if(!IsDisposed&&!cancellation.IsCancellationRequested){Brief(()=>UiLanguage.Text("已暂停读取"));SetStatus(()=>UiLanguage.Text("已暂停读取。已有目录和译文保留，可继续准备或重试。"));}}
            catch(Exception ex){if(!IsDisposed)ShowFailure("读取未完成：",ex);}
            finally{reading.Dispose();reading=null;UpdateActions();tryConfirm?.Invoke();}
        }
        supplement.Click+=async(_,_)=>await ReadPreview(game.Engine=="WOLF RPG Editor");
        rescan182.Click+=async(_,_)=>await ReadPreview(false,force182:true);
        string CatalogSummary()
        {
            var overview=liveCoverage?.Invoke()?.Summary??new TranslationCoverage(sourceCount,readyCount,0,Math.Max(0,sourceCount-readyCount),0,0,0).Summary;
            return incrementalSources.Length==0?overview:overview+" · "+UiLanguage.FormatTemplate("新增待译 {0} 句",incrementalSources.Length.ToString("N0"));
        }
        async Task RefreshTranslations(bool reopening=false)
        {
            int revision=++refreshRevision;var snapshot=ApiSettingsSnapshot.Copy(profile);
            var loaded=await Task.Run(()=>CatalogPreviewLoader.Saved(game,snapshot,playback));
            if(IsDisposed||refreshRevision!=revision||reopening&&(reading!=null||preparation!=null))return;
            if(reopening&&cached.Count==loaded.Count&&cached.All(p=>loaded.TryGetValue(p.Key,out var text)&&text==p.Value))return;
            cached=loaded;readyCount=eligibleSources.Count(cached.ContainsKey);CountIncrement();SyncBook();
            if(reopening){Brief(()=>CatalogSummary());status.Text=statusText();}
            foreach(NativeRecordRow row in textGrid.Rows)if(row.Tag is string source)ShowTranslation(row,source);
        }
        resourceLanguage.SelectionChanged+=async(_,_)=>{
            if(updatingLocales||reading is not null||preparation is not null||resourceLanguage.SelectedIndex<0)return;
            requestedResourceLanguage=resourceLanguage.SelectedIndex==0?"":locales[resourceLanguage.SelectedIndex-1];
            profile.CatalogLanguageHint=requestedResourceLanguage.Length>0?requestedResourceLanguage:game.AdapterId is "renpy" or "unreal"?"native":"";
            await ReadPreview(false);
        };
        cancel.Click+=(_,_)=>{preparation?.Cancel();reading?.Cancel();cancel.IsEnabled=false;Brief(()=>UiLanguage.Text("正在暂停…"));SetStatus(()=>UiLanguage.Text("正在暂停；已完成的译文会保留。"));};
        tryConfirm=()=>{
            if(!confirmWhenReady||!IsLoaded||!IsVisible||reading!=null||refreshingSaved)return;
            confirmWhenReady=false;
            if(prepare.IsEnabled && sourceCount>readyCount && preparation==null)
                prepare.RaiseEvent(new W.RoutedEventArgs(WC.Primitives.ButtonBase.ClickEvent));
        };
        Unloaded+=(_,_)=>confirmWhenReady=false;
        bool confirmingPreparation=false;
        prepare.Click+=async(_,_)=>await PrepareScope(false);
        incremental.Click+=async(_,_)=>await PrepareScope(true);
        async Task PrepareScope(bool incrementalOnly)
        {
            if(confirmingPreparation||result is null||translate is null||preparation is not null||reading is not null)return;
            var capability=OfflineTranslationCapabilities.Inspect(game);if(!capability.CanPrepare){UpdateActions();return;}
            var snapshot=result;
            var selected=incrementalOnly?incrementalSources:null;
            if(selected is {Length:0})return;
            int total=selected?.Length??sourceCount,ready=incrementalOnly?0:readyCount;
            bool free=FreeTranslationProfiles.IsFree(profile.TranslationProviderKind);
            int remaining=Math.Max(0,total-ready);
            string scope=free
                ? UiLanguage.FormatTemplate("当前已发现的文字：{0} 句，已翻 {1} 句，待翻 {2} 句。",total.ToString("N0"),ready.ToString("N0"),remaining.ToString("N0"))
                : string.Format(UiLanguage.Text("已选 {0:N0} 条，已有译文 {1:N0} 条，预计补译 {2:N0} 条。接口可能收费。"),total,ready,remaining);
            if(incrementalOnly)scope=UiLanguage.Text("只预译新增")+"\n"+scope;
            scope+=CatSceneCatalog.Warning(game,profile,remaining);
            // The modal dialog pumps events before the preparation token exists.
            confirmingPreparation=true;
            try
            {
                var title=free?"准备译文":"开始付费接口预译？";
                if(AppDialog.Show(DialogOwner,title,$"{game.Name}\n{mode.Text}\n{scope}",AppDialogKind.Confirmation)!=System.Windows.Forms.DialogResult.Yes)return;
            }
            finally { confirmingPreparation=false; }
            if(result!=snapshot||incrementalOnly&&!ReferenceEquals(selected,incrementalSources))return;
            if(IsDisposed||cancellation.IsCancellationRequested||reading is not null||preparation is not null)return;
            preparation=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);Brief(()=>UiLanguage.Text("正在准备译文…"));UpdateActions();
            bool finished=false;
            long lastProgress182=0;
            void Progress(CatalogTranslationPreparation.Progress p)
            {
                long now=Environment.TickCount64;if(now-Interlocked.Read(ref lastProgress182)<250)return;Interlocked.Exchange(ref lastProgress182,now);
                // Reports arrive from a worker. IsLoaded and other dependency
                // properties belong to the UI dispatcher, including in guards.
                if(IsDisposed||cancellation.IsCancellationRequested||Dispatcher.HasShutdownStarted)return;
                try{Dispatcher.BeginInvoke((Action)(()=>{if(!finished&&!IsDisposed&&!cancellation.IsCancellationRequested)ShowProgress(p);}));}
                catch(InvalidOperationException)when(IsDisposed||cancellation.IsCancellationRequested||Dispatcher.HasShutdownStarted){}
            }
            try
            {
                var final=await Task.Run(async()=>
                {
                    if(profile.TextProfileName.Length>0)
                    {
                        var selected=MixedGameTranslation.ForGame(game.ExePath,profile,profile.TextProfileId,profile.TextProfileName,true);
                        if(profile.TranslationEditionId.Length>0&&selected.TranslationEditionId!=profile.TranslationEditionId)
                            throw new IOException("当前译文文本已更改，请重新确认预译。");
                        profile=selected;
                    }
                    CatalogVersions182.Capture(game,profile,result,"预译前");
                    var hashes=selected?.Select(CatalogPersistence182.Hash).ToHashSet(StringComparer.Ordinal);
                    var complete=await CatalogTranslationPreparation.PrepareAsync(game.ExePath,result,profile,translate,Progress,preparation.Token,selectedSourceHashes:hashes,requestedResourceLanguage:requestedResourceLanguage,playback:playback,gameTitle:game.Name);
                    CatalogVersions182.Capture(game,profile,result,"预译后");publishFiles?.Invoke();return complete;
                });
                finished=true;
                if(!IsDisposed){await RefreshTranslations();ShowProgress(final,true);}
                if(beforeLaunch&&final.Ready==final.Total&&final.Failed==0&&!cancellation.IsCancellationRequested&&!IsDisposed){preparationFinished.TrySetResult(true);Dismiss();}
            }
            catch(OperationCanceledException){finished=true;if(!IsDisposed&&!cancellation.IsCancellationRequested){try{await RefreshTranslations();if(!IsDisposed){Brief(()=>string.Format(UiLanguage.Text("已暂停 · 已有译文 {0:N0} 条"),readyCount));SetStatus(()=>UiLanguage.Text("已暂停。完成的译文已保存，再次准备会复用缓存。"));}}catch(Exception ex){if(!IsDisposed)ShowFailure("已暂停；刷新译文失败：",ex);}}}
            catch(Exception ex){finished=true;if(!IsDisposed)ShowFailure("准备未完成：",ex);}
            finally{preparation.Dispose();preparation=null;UpdateActions();if(!IsDisposed&&launchSavedRequested)FinishSavedLaunch();}
        }
        export.Click+=(_,_)=>{if(result is null)return;if(!OfflineTranslationCapabilities.Inspect(game).CanExport){UpdateActions();return;}using var dialog=new SaveFileDialog{Filter=UiLanguage.Text("文本与译文记录 (*.json)|*.json"),FileName="Fusion-文本与译文.json"};if(dialog.ShowDialog(DialogOwner)!=System.Windows.Forms.DialogResult.OK)return;try{CatalogTranslationPreparation.Export(game,dialog.FileName,result,profile,cached);string boundary=result.Boundary;SetStatus(()=>UiLanguage.Text("已导出。")+UiLanguage.Text(boundary));}catch(Exception ex){ShowFailure("",ex);}};
        W.Automation.AutomationProperties.SetAutomationId(export,"CatalogExport");
        IsVisibleChanged+=(_,_)=>{if(IsVisible)UpdateActions();};
        Loaded+=async(_,_)=>
        {
            if(!started){started=true;await ReadPreview(false,initial);tryConfirm?.Invoke();return;}
            if(result==null||reading!=null||preparation!=null||refreshingSaved)return;
            refreshingSaved=true;
            try{await RefreshTranslations(reopening:true);}
            catch(Exception ex){if(!IsDisposed)SetStatus(()=>UiLanguage.Text("刷新译文失败：")+SafeDiagnosticOutput.ExceptionSummary(ex));}
            finally{refreshingSaved=false;tryConfirm?.Invoke();}
        };
        Released+=()=>{cancellation.Cancel();preparationFinished.TrySetResult(false);};
    }
}
