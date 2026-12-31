using System.Text.Json;
using W = System.Windows;
using WC = System.Windows.Controls;
using WI = System.Windows.Input;
namespace ScreenshotTranslationUiTester;
internal sealed class NativeTranslationWorkspace : NativeDetailToolWindow
{
    internal NativeTranslationWorkspace(GameInfo game,ApiSettings settings):base("译文管理 · "+game.Name,1120,820)
    {
        MinWidth=800;MinHeight=640;
        Host(new WpfTranslationManager(this,Close,game,settings));
    }
}

internal sealed partial class WpfTranslationManager : WpfDetailTool
{
    private sealed record Row(string Source,string Text,string State,string Problem);
    private readonly GameInfo game;
    private readonly ApiSettings settings;
    private readonly TranslationWorkspaceStore store;
    private readonly EmbeddedTextSyntax syntax;
    private readonly bool unreal;
    private readonly NativeRecordGrid grid=new(("原文",43),("当前译文",43),("状态",14)),terms=new(("原词",26),("统一译名",26),("类型",12),("状态",36)),history=new(("时间",32),("操作",50),("原句数量",18));
    private readonly WC.TextBox search=NativeDialogControls.Input(),original=NativeDialogControls.Input("",true,true),translated=NativeDialogControls.Input("",true),termSource=NativeDialogControls.Input(),termText=NativeDialogControls.Input();
    private readonly WC.ComboBox filter=NativeDialogControls.Choice(["全部译文","手动更正","待处理问题","等待重译"]);
    private readonly WC.ComboBox termKind=NativeDialogControls.Choice(new[]{"全部","只看有冲突","已移除"}.Concat(GameTerminologyClassification.Categories.Skip(1)));
    private readonly WC.TextBlock termCount=NativeDialogControls.Text("");
    private readonly WC.CheckBox keepTerm=new(){Content="保留原文（不翻译这个名称）",VerticalAlignment=W.VerticalAlignment.Center};
    private readonly WC.TextBox termEvidence=NativeDialogControls.Input("选择名称可查看出现位置、原句与译名冲突。",true,true),termSearch=NativeDialogControls.Input();
    private readonly WC.ComboBox editKind=NativeDialogControls.Choice(GameTerminologyClassification.Categories.Skip(1).ToArray());
    private readonly WC.ListBox evidenceRows=new();
    private WC.Button originalPeople=null!,restoreName=null!;
    private readonly NativeRecordGrid historyLines=new(("原文",30),("改前",28),("改后",28),("原因",14));
    private Dictionary<string,string> ruleConflicts=new(StringComparer.Ordinal);
    private Dictionary<string,TranslationNameBody.Usage> usages=new();
    private ILookup<string,TranslationNameSightings.Row>? sightings;
    private TranslationReviewHistory.Entry[] journals=[];
    private TranslationWorkspaceStore.Document termDocument=new();
    private string savedKind="";
    private GameTerminology.View[] termRows=[];
    private readonly GameCharacterProfiles characterProfiles;
    private readonly NativeCharacterPanel termCharacter;
    private readonly WC.TextBlock termCharacterNote=NativeDialogControls.Text("人名按术语表翻译。手动选男或女对所有目标语言都有效。要让 Fusion 自动判断性别，请打开“使用角色性别”。改性别不会自动重翻已有译文。在游戏详情页打开“角色性别”，选中人物，点“按新性别重翻相关句子（N 句）”可分批重翻。也可以在这里选中一句，点“重译所选”。手改过的译文会保留。");
    private GameCharacterWorkspaceRows.Row[] nameRows=[];
    private string selectedNameKey="";
    private bool onlyUnresolved;
    private int characterRefreshQueued;
    private readonly WC.TextBlock feedback=NativeDialogControls.Text("正在读取译文…"),pageLabel=NativeDialogControls.Text(""),entryLabel=NativeDialogControls.Text("选择一条译文进行更正");
    private readonly System.Windows.Threading.DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(250)};
    private readonly WC.TabControl tabs=new();
    private readonly WC.Button previous,next,save,restore;
    private readonly WC.MenuItem retry,retryNow;
    private HashSet<string> manualSources=new(StringComparer.Ordinal);
    private bool hasHistory,hasReadRows;
    private string appliedQuery="";
    private int appliedFilter;
    private readonly WC.Button cancelPreparation=WpfThemeResources.Button("停止补译","close",()=>{});
    private CancellationTokenSource? preparation;
    private Dictionary<string,string> automatic=new(StringComparer.Ordinal);
    private Row[] rows=[],filtered=[];
    private int page,lastTab;
    private Task? initialRead;
    private bool busy,selecting,refreshing,changingTab;
    private string selectedSource="",savedEditor="";
    private string savedTermSource="",savedTermText="";
    private bool savedKeepTerm,selectingTerm;
    private bool TermDirty=>(editKind.SelectedItem as string??"")!=savedKind||termSource.Text!=savedTermSource||termText.Text!=savedTermText||(keepTerm.IsChecked==true)!=savedKeepTerm;
    private void RememberTermEdit(){savedKind=editKind.SelectedItem as string??"";savedTermSource=termSource.Text;savedTermText=termText.Text;savedKeepTerm=keepTerm.IsChecked==true;}
    private const int PageSize=200;
    internal WpfTranslationManager(IWin32Window owner,Action dismiss,GameInfo game,ApiSettings settings):base(owner,dismiss)
    {
        this.game=game;this.settings=ApiSettingsSnapshot.Copy(settings);store=TranslationWorkspaceStore.For(game.ExePath,settings);
        characterProfiles=GameCharacterProfiles.For(game.ExePath);termCharacter=new(game.ExePath){Visibility=W.Visibility.Collapsed};
        grid.LocalizeColumns(2);terms.LocalizeColumns(2);history.LocalizeColumns(1);
        syntax=EmbeddedGameAdapters.TextSyntax(game);unreal=game.AdapterId=="unreal";
        previous=Action("上一页",()=>{if(page>0&&DiscardEdit()){page--;RenderPage();}return Task.CompletedTask;},"back");
        next=Action("下一页",()=>{if((page+1)*PageSize<filtered.Length&&DiscardEdit()){page++;RenderPage();}return Task.CompletedTask;},"next");
        save=Action("保存更正",SaveAsync,"check",true);restore=Action("恢复自动译文",RestoreAsync,"refresh");retry=MenuAction("重译所选","TranslationQueueSelected",RetryAsync);
        retryNow=MenuAction("立即补译所选","TranslationRetrySelectedNow",RetryNowAsync);retryNow.Visibility=CatalogTranslationPreparation.SupportsSelection(game)?W.Visibility.Visible:W.Visibility.Collapsed;
        cancelPreparation.Visibility=W.Visibility.Collapsed;cancelPreparation.Click+=(_,_)=>preparation?.Cancel();
        BuildWorkspace();
        grid.SelectionChanged+=(_,_)=>SelectRow();terms.SelectionChanged+=(_,_)=>SelectTerm();
        editKind.SelectionChanged+=(_,_)=>UpdateActions();history.SelectionChanged+=(_,_)=>ShowHistoryLines();
        termSearch.TextChanged+=(_,_)=>FilterTerms();termKind.SelectionChanged+=(_,_)=>FilterTerms();keepTerm.Checked+=(_,_)=>{termText.IsEnabled=false;UpdateActions();};keepTerm.Unchecked+=(_,_)=>{termText.IsEnabled=true;UpdateActions();};
        termSource.TextChanged+=(_,_)=>UpdateActions();
        termText.TextChanged+=(_,_)=>UpdateActions();
        void RefreshTermLanguage(object? sender,EventArgs e)
        {
            if(IsDisposed)return;
            RefreshTermCount();RefreshTermEvidence();RefreshHeading();RefreshCharacterSelection();
            foreach(var record in terms.Rows)if(record.Tag is GameCharacterWorkspaceRows.Row row)record.Cells[3].Value=termDocument.RemovedNames.ContainsKey(row.Term.Source)&&!termDocument.Terms.ContainsKey(row.Term.Source)?"已移除":usages.GetValueOrDefault(row.Term.Source)?.Summary??"0 句";
        }
        UiLanguage.LanguageChanged+=RefreshTermLanguage;Released+=()=>UiLanguage.LanguageChanged-=RefreshTermLanguage;
        characterProfiles.Changed+=CharactersChanged;Released+=()=>characterProfiles.Changed-=CharactersChanged;
        search.TextChanged+=(_,_)=>{debounce.Stop();if(!refreshing)debounce.Start();};debounce.Tick+=(_,_)=>{debounce.Stop();ApplyFilter();};filter.SelectionChanged+=(_,_)=>ApplyFilter();
        translated.TextChanged+=(_,_)=>{if(!refreshing&&!selecting){feedback.Text="";UpdateActions();}};
        RememberTermEdit();
        tabs.SelectionChanged+=(_,e)=>{if(!ReferenceEquals(e.Source,tabs)||changingTab)return;changingTab=true;try{if(busy||!DiscardEdit())tabs.SelectedIndex=lastTab;else lastTab=tabs.SelectedIndex;}finally{changingTab=false;}};
        Loaded+=async(_,_)=>await InitialRead();
        Released+=()=>{debounce.Stop();preparation?.Cancel();};
        UpdateActions();
        PreviewKeyDown+=async(_,e)=>
        {
            if(WI.Keyboard.Modifiers!=WI.ModifierKeys.Control||busy)return;
            if(e.Key==WI.Key.F&&tabs.SelectedIndex is 0 or 1)
            {
                var input=tabs.SelectedIndex==0?search:termSearch;
                input.Focus();input.SelectAll();e.Handled=true;
            }
            else if(e.Key==WI.Key.S)
            {
                e.Handled=true;
                if(tabs.SelectedIndex==0&&save.IsEnabled)await Run(SaveAsync);
                else if(tabs.SelectedIndex==1&&saveTerm.IsEnabled)await Run(SaveTermAsync);
            }
        };
    }
    private WC.Button Action(string caption,Func<Task> action,string icon="",bool primary=false) { var button=WpfThemeResources.Button(caption,icon,()=>{},primary);button.MinHeight=WpfActionLayout.ControlHeight;button.Margin=new(0);button.Click+=async(_,_)=>await Run(action);return button; }
    private void UpdateActions()
    {
        var row=grid.CurrentRow?.Tag as Row;
        bool selected=row is not null&&row.Source==selectedSource;
        bool dirty=selected&&translated.Text!=savedEditor;
        previous.IsEnabled=!busy&&page>0;
        next.IsEnabled=!busy&&(page+1)*PageSize<filtered.Length;
        translated.IsReadOnly=!selected;
        save.IsEnabled=!busy&&dirty;
        restore.Visibility=selected&&manualSources.Contains(selectedSource)?W.Visibility.Visible:W.Visibility.Collapsed;
        restore.IsEnabled=!busy;
        retry.IsEnabled=retryNow.IsEnabled=retranslate.IsEnabled=!busy&&selected;
        undoEntry.IsEnabled=undoHistory.IsEnabled=!busy&&hasHistory;
        bool empty=hasReadRows&&filtered.Length==0;
        grid.View.Visibility=empty?W.Visibility.Collapsed:W.Visibility.Visible;
        emptyTranslations.Visibility=empty?W.Visibility.Visible:W.Visibility.Collapsed;
        entryLabel.Text=!selected?"":dirty?UiLanguage.Text("尚未保存 · Ctrl+S 保存更正"):
            row!.Problem.Length>0?row.Problem:UiLanguage.Text(row.State);
        saveTerm.IsEnabled=!busy&&TermDirty&&termSource.Text.Trim().Length>0&&(keepTerm.IsChecked==true||termText.Text.Trim().Length>0);
        deleteTerm.IsEnabled=retryTerm.IsEnabled=!busy&&selectedNameKey.Length>0;
    }
    private Task InitialRead() => initialRead ??= Run(RefreshAsync);

    private async Task Run(Func<Task> work)
    {
        if(busy||IsDisposed)return;busy=true;tabs.IsEnabled=false;
        try{await work();}catch(Exception ex){if(!IsDisposed){feedback.Text="未完成："+SafeDiagnosticOutput.ExceptionSummary(ex);entryLabel.Text=feedback.Text;}}
        finally{busy=false;if(!IsDisposed){tabs.IsEnabled=true;UpdateActions();}}
    }
    internal override bool RetainWork=>busy||translated.Text!=savedEditor||TermDirty;
    internal override bool CanClose()
    {
        if(!busy)return DiscardEdit();
        feedback.Text=UiLanguage.Text("正在保存或读取，请稍候。");return false;
    }
    private bool DiscardEdit()
    {
        if(translated.Text==savedEditor&&!TermDirty)return true;
        if(AppDialog.Show(DialogOwner,"尚未保存","当前译文或统一名称尚未保存。确定放弃这次编辑？",AppDialogKind.Confirmation)!=System.Windows.Forms.DialogResult.Yes)return false;
        translated.Text=savedEditor;termSource.Text=savedTermSource;termText.Text=savedTermText;keepTerm.IsChecked=savedKeepTerm;editKind.SelectedItem=savedKind;return true;
    }
    private async Task RefreshAsync()
    {
        if(!DiscardEdit())return;string remember=selectedSource;feedback.Text="正在读取译文…";
        var loaded=await Task.Run(async()=>
        {
            using var renpyScope=RenpyTranslationText.ForGame(game.ExePath);
        using var wolfScope=GameTranslationLiterals.ForGame(game.ExePath);
            await store.FollowPeoplePreference(settings,syntax);
            var a=ReadAutomatic();
            var d=store.Snapshot(true);var savedIssues=store.Issues();var conflicts=savedIssues.Where(i=>i.Code==TranslationNameDecisions.ConflictCode).ToDictionary(i=>i.Source,i=>i.Detail??i.Reason,StringComparer.Ordinal);var issues=savedIssues.GroupBy(i=>i.Source,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>conflicts.GetValueOrDefault(g.Key)??g.First().Reason,StringComparer.Ordinal);
            var values=a.Keys.Concat(d.Manual.Keys).Concat(issues.Keys).Concat(d.Requests.Keys).Distinct(StringComparer.Ordinal).Select(s=>
            {
                var value=d.Manual.GetValueOrDefault(s)??a.GetValueOrDefault(s,"");string problem=issues.GetValueOrDefault(s,"");
                if(value.Length>0&&!TranslationWorkspaceStore.Valid(s,value,syntax,unreal))problem="变量、控制符或内容校验未通过；请更正后保存。";
                else if(problem.Length==0&&!d.Manual.ContainsKey(s)&&!d.Requests.ContainsKey(s))
                    problem=TranslationSpotCheck.Review(s,value,settings,syntax);
                return new Row(s,value,problem.Length>0?"待处理":d.Manual.ContainsKey(s)?"手动更正":d.Requests.ContainsKey(s)?"等待重译":"自动译文",problem);
            }).OrderBy(r=>r.Source,StringComparer.Ordinal).ToArray();
            var names=GameTerminology.For(store);names.ObserveSavedOrigins(game.ExePath,settings);names.Observe(values.Select(v=>v.Source));
            d=store.Snapshot();
            var index=TranslationNameBody.Index(values.Where(v=>v.Text.Length>0).ToDictionary(v=>v.Source,v=>v.Text),d,TranslationNameBody.Known(store,d),syntax,TranslationNameBody.Evidence(store));
            var varied=index.Values.SelectMany(u=>u.Lines).Where(l=>l.Conflict).Select(l=>l.Source).ToHashSet(StringComparer.Ordinal);
            for(int i=0;i<values.Length;i++)
                if(values[i] is { Problem.Length:0, State:"自动译文" } row&&varied.Contains(row.Source))
                    values[i]=row with {State="待处理",Problem=UiLanguage.Text("同一名称出现不同译法，请核对统一规则。")};
            var legacy=d.History.Select(e=>new TranslationReviewHistory.Entry(e.Id,e.At,e.Action,e.Changes.Select(c=>new TranslationReviewHistory.Line(c.Source,c.Before??a.GetValueOrDefault(c.Source),c.After??a.GetValueOrDefault(c.Source),c.Before,c.After)).ToArray()));
            var logs=TranslationReviewHistory.Read(store).Concat(d.PendingReview==null?[]:[d.PendingReview]).Concat(legacy).DistinctBy(j=>j.Id).OrderByDescending(j=>j.At).ToArray();
            return(a,d,values,names:names.Rows(a),index,logs,conflicts,sightings:TranslationNameSightings.Read(store).ToLookup(r=>r.Name));
        });
        if(IsDisposed)return;automatic=loaded.a;rows=loaded.values;hasReadRows=true;manualSources=loaded.d.Manual.Keys.ToHashSet(StringComparer.Ordinal);journals=loaded.logs;termDocument=loaded.d;usages=loaded.index;sightings=loaded.sightings;ruleConflicts=loaded.conflicts;SetNameButton(originalPeople,loaded.d.OriginalPeople?"人名使用原文 · 开":"人名使用原文 · 关",false);hasHistory=journals.Length>0;refreshing=true;
        try
        {
            termRows=loaded.names;characterProfiles.ObserveTerms(termRows.Where(n=>n.Kind=="人物"&&loaded.d.Terms.ContainsKey(n.Source)).Select(n=>n.Source));FilterTerms();
            history.Rows.Replace(journals.Select(e=>{var row=new NativeRecordRow(3){Tag=e};row.Cells[0].Value=e.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");row.Cells[1].Value=e.Action;row.Cells[2].Value=e.Lines.Length;return row;}).ToArray());
            if(history.Rows.Count>0)history.CurrentCell=history.Rows[0].Cells[0];ShowHistoryLines();
            selectedSource="";savedEditor="";translated.Text="";original.Text="";
        }
        finally{refreshing=false;}
        ApplyFilter(remember);feedback.Text="";
    }
    private void ApplyFilter(string preferred="")
    {
        if(refreshing)return;
        if(!DiscardEdit())
        {
            refreshing=true;
            try{search.Text=appliedQuery;search.CaretIndex=search.Text.Length;filter.SelectedIndex=appliedFilter;}
            finally{refreshing=false;}
            return;
        }
        appliedQuery=search.Text;appliedFilter=filter.SelectedIndex;
        string q=appliedQuery.Trim();int kind=appliedFilter;
        var doc=store.Snapshot();filtered=rows.Where(r=>(q.Length==0||r.Source.Contains(q,StringComparison.OrdinalIgnoreCase)||r.Text.Contains(q,StringComparison.OrdinalIgnoreCase))&&(kind<=0||kind==1&&doc.Manual.ContainsKey(r.Source)||kind==2&&r.Problem.Length>0||kind==3&&doc.Requests.ContainsKey(r.Source))).ToArray();int index=Array.FindIndex(filtered,r=>r.Source==preferred);page=index<0?0:index/PageSize;RenderPage(preferred);
    }
    private void RenderPage(string preferred="")
    {
        if(!DiscardEdit())return;selecting=true;
        try
        {
            var records=filtered.Skip(page*PageSize).Take(PageSize).Select(row=>
            {
                var item=new NativeRecordRow(3){Tag=row};
                item.Cells[0].Value=Preview(row.Source);
                item.Cells[1].Value=Preview(row.Text);
                item.Cells[2].Localized=true;item.Cells[2].Value=row.State;
                return item;
            }).ToArray();
            grid.Rows.Replace(records);
            pageLabel.Text=$"{page+1} / {Math.Max(1,(filtered.Length+PageSize-1)/PageSize)} 页 · {filtered.Length:N0} 条";
            if(records.Length>0)
                SelectRecord(records.FirstOrDefault(r=>((Row)r.Tag!).Source==preferred)??records[0]);
        }
        finally{selecting=false;}
        SelectRow();UpdateActions();
    }
    private void SelectRecord(NativeRecordRow record)
    {
        grid.View.CurrentCell=new WC.DataGridCellInfo(record,grid.View.Columns[0]);
        grid.View.SelectedItem=record;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
        {
            if(!IsDisposed&&grid.CurrentRow==record&&grid.View.IsVisible)grid.View.ScrollIntoView(record);
        }));
    }
    private static string Preview(string text)=>text.Length>220?text[..220].Replace('\n',' ')+'…':text.Replace('\n',' ');
    private void SelectRow()
    {
        if(selecting||refreshing)return;var row=grid.CurrentRow?.Tag as Row;if(row?.Source==selectedSource)return;
        if(!DiscardEdit()){selecting=true;foreach(NativeRecordRow r in grid.Rows)if((r.Tag as Row)?.Source==selectedSource){SelectRecord(r);break;}selecting=false;return;}
        selectedSource=row?.Source??"";original.Text=selectedSource;savedEditor=row?.Text??"";translated.Text=savedEditor;UpdateActions();
    }
    private async Task SaveAsync()
    {if(selectedSource.Length==0)return;string s=selectedSource,t=translated.Text;await Task.Run(()=>store.SetManual(s,t,syntax,unreal));savedEditor=t;await RefreshAsync();feedback.Text="已保存";}
    private async Task RestoreAsync()
    {if(selectedSource.Length==0||!DiscardEdit())return;string s=selectedSource;await Task.Run(()=>store.SetManual(s,null,syntax,unreal));savedEditor=translated.Text;await RefreshAsync();feedback.Text="已恢复自动译文";}
    private async Task UndoAsync()
    {if(!DiscardEdit())return;if(journals.FirstOrDefault() is {} e)await UndoReviewAsync(e,null);}
    private void ShowHistoryLines()
    {
        var entry=history.CurrentRow?.Tag as TranslationReviewHistory.Entry;
        historyLines.Rows.Replace((entry?.Lines??[]).Select(l=>{var r=new NativeRecordRow(4){Tag=l};r.Cells[0].Value=l.Source;r.Cells[1].Value=l.Before;r.Cells[2].Value=l.After;r.Cells[3].Value=l.Reason??entry?.Action;return r;}).ToArray());
        if(historyLines.Rows.Count>0)historyLines.CurrentCell=historyLines.Rows[0].Cells[0];
    }
    private async Task UndoReviewAsync(TranslationReviewHistory.Entry entry,string? source)
    {
        await Task.Run(()=>store.UndoReview(entry,source,ReadAutomatic(),settings));await RefreshAsync();feedback.Text="已撤销";
    }
    private async Task SwitchPeopleAsync()
    {
        if(refreshing)return;
        if(!DiscardEdit())return;
        bool enabled=!termDocument.OriginalPeople;
        var people=termRows.Where(r=>r.Kind=="人物" && termDocument.Terms.ContainsKey(r.Source)).ToDictionary(r=>r.Source,r=>(r.Kind,termDocument.LocalizedNames.GetValueOrDefault(r.Source)??(r.KeepOriginal?termDocument.NameAliases.GetValueOrDefault(r.Source)?.FirstOrDefault(v=>v!=r.Source)??r.Source:r.Translation),enabled));
        if(await TermImpactDialog.EditAsync(DialogOwner,store,settings,syntax,people,UiLanguage.Text("人物"),
            UiLanguage.Text(enabled?"人名使用原文 · 开":"人名使用原文 · 关"),enabled,()=>IsDisposed)!=null)await RefreshAsync();
    }
    private Task RetryAsync()=>RequestAsync(selectedSource.Length>0?[selectedSource]:[]);
    private async Task RetryNowAsync()
    {
        if(selectedSource.Length==0||!DiscardEdit())return;
        using var cancel=new CancellationTokenSource();preparation=cancel;cancelPreparation.Visibility=W.Visibility.Visible;
        try
        {
            var service=new TranslationService();
            var progress=new Progress<CatalogTranslationPreparation.Progress>(p=>{if(!IsDisposed)feedback.Text=UiLanguage.Text(p.Status);});
            var result=await CatalogTranslationPreparation.PrepareSelectionAsync(game,settings,[selectedSource],
                async(text,profile,token)=>(await service.TranslatePlainAsync(text,profile,token)).Text,p=>((IProgress<CatalogTranslationPreparation.Progress>)progress).Report(p),cancel.Token);
            await RefreshAsync();feedback.Text=UiLanguage.Text(result.Status);
        }
        catch(OperationCanceledException){await RefreshAsync();feedback.Text=UiLanguage.Text("补译已停止；已保存结果和原有译文保留。");}
        finally{preparation=null;cancelPreparation.Visibility=W.Visibility.Collapsed;}
    }
    private Task RetryPageAsync()=>RequestAsync(filtered.Skip(page*PageSize).Take(PageSize).Where(r=>r.Problem.Length>0).Select(r=>r.Source).ToArray());
    private async Task RequestAsync(string[] sources)
    {int count=await Task.Run(()=>store.RequestRetry(sources));await RefreshAsync();feedback.Text=$"已登记重译 {count} 条。需要开启游戏翻译并读取到这些原句；原有译文在新结果通过检查前保留。手动更正不参与重译。";}
    private Task NewTermAsync()
    {
        if(!DiscardEdit())return Task.CompletedTask;
        selectingTerm=true;
        try
        {
            terms.View.SelectedItem=null;selectedNameKey="";
            termSource.Text=termText.Text="";keepTerm.IsChecked=false;
            RememberTermEdit();RefreshTermEvidence();RefreshCharacterSelection();
        }
        finally{selectingTerm=false;}
        Dispatcher.BeginInvoke(new Action(()=>{if(!IsDisposed){termSource.Focus();termSource.BringIntoView();}}));UpdateActions();
        return Task.CompletedTask;
    }
    private async Task SaveTermAsync()
    {
        string s=termSource.Text.Trim(),t=keepTerm.IsChecked==true?s:termText.Text.Trim();
        var choice=new Dictionary<string,(string Kind,string Localized,bool Keep)>{{s,(editKind.SelectedItem as string??"其他",termText.Text.Trim(),keepTerm.IsChecked==true)}};
        var entry=await TermImpactDialog.EditAsync(DialogOwner,store,settings,syntax,choice,s,t,isClosed:()=>IsDisposed);
        if(entry==null)return;
        int count=entry.Lines.Length;
        RememberTermEdit();
        await RefreshAsync();
        if(IsDisposed)return;
        NativeRecordRow? SavedTerm()=>terms.Rows.FirstOrDefault(r=>(r.Tag as GameCharacterWorkspaceRows.Row)?.Term.Source==s);
        if((terms.CurrentRow?.Tag as GameCharacterWorkspaceRows.Row)?.Term.Source!=s)
        {
            var record=SavedTerm();
            if(record is null){termSearch.Text=s;termKind.SelectedIndex=0;record=SavedTerm();}
            if(record is not null){terms.CurrentCell=record.Cells[0];terms.View.ScrollIntoView(record);}
        }
        feedback.Text=NativeCharacterPanel.Format("已保存统一译名 · 已更新 {0:N0} 句",count);
    }
    private async Task DeleteTermAsync()
    {string s=termSource.Text;await Task.Run(()=>GameTerminology.For(store).Remove(s));await CatalogueNameReview.AfterTermEdit(game.ExePath,settings,syntax);RememberTermEdit();await RefreshAsync();feedback.Text="已移除统一规则；此词不再自动收录，之后按所在句子的语境翻译。";}
    private async Task RetryTermAsync()
    {
        string term=termSource.Text.Trim();
        if(term.Length==0 || !DiscardEdit())return;
        var selected=store.SentencesToReview(term,rows.Select(r=>r.Source),syntax);
        if(selected.Length==0){feedback.Text=UiLanguage.Text("没有需要重译的相关句子。");return;}
        string estimate=TranslationCostEstimate.ForSelection(settings,selected);
        string message=UiLanguage.FormatTemplate("有 {0} 句需要按当前名称重译。{1} 现在重译？",selected.Length,estimate);
        if(AppDialog.Show(DialogOwner,"重译相关原句",message,AppDialogKind.Confirmation)!=System.Windows.Forms.DialogResult.Yes)return;
        using var cancel=new CancellationTokenSource();
        preparation=cancel;cancelPreparation.Visibility=W.Visibility.Visible;
        try
        {
            var service=new TranslationService();
            await store.RetranslateSelectedNames(settings,syntax,term,selected,
                async(t,p,ct)=>(await service.TranslatePlainAsync(t,p,ct)).Text,cancel.Token);
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        finally{preparation=null;cancelPreparation.Visibility=W.Visibility.Collapsed;await RefreshAsync();}
    }
    private async Task RetryNamesAsync()
    {GameTerminology.For(store).RetryPending();await RefreshAsync();feedback.Text="已安排重试待准备名称。开启游戏翻译或读取文本后会继续准备；人工更正保留。";}
    private void FilterTerms()
    {
        if(!refreshing&&!DiscardEdit())return;
        string query=termSearch.Text.Trim(),remember=selectedNameKey;
        nameRows=GameCharacterWorkspaceRows.Merge(termRows,characterProfiles.Snapshot());
        string kind=termKind.SelectedItem as string??"全部";
        selectingTerm=true;
        try
        {
            bool Removed(string key)=>termDocument.RemovedNames.ContainsKey(key)&&!termDocument.Terms.ContainsKey(key);
            var visible=nameRows.Where(r=>(kind switch{"已移除"=>Removed(r.Term.Source),"只看有冲突"=>!Removed(r.Term.Source)&&(ruleConflicts.ContainsKey(r.Term.Source)||usages.GetValueOrDefault(r.Term.Source)?.Lines.Any(x=>x.Conflict||x.Unresolved)==true),"全部"=>!Removed(r.Term.Source),_=>!Removed(r.Term.Source)&&r.Term.Kind==kind})&&(query.Length==0||r.Term.Source.Contains(query,StringComparison.OrdinalIgnoreCase)||r.Term.Translation.Contains(query,StringComparison.OrdinalIgnoreCase)||r.Term.Kind.Contains(query,StringComparison.OrdinalIgnoreCase)||r.Character?.CharacterId.Contains(query,StringComparison.OrdinalIgnoreCase)==true)).ToArray();
            var existing=terms.Rows.ToDictionary(r=>((GameCharacterWorkspaceRows.Row)r.Tag!).Key,StringComparer.Ordinal);
            var wanted=visible.Select(r=>r.Key).ToHashSet(StringComparer.Ordinal);
            foreach(var record in terms.Rows.Where(r=>!wanted.Contains(((GameCharacterWorkspaceRows.Row)r.Tag!).Key)).ToArray())terms.Rows.Remove(record);
            for(int i=0;i<visible.Length;i++)
            {
                var row=visible[i];
                var item=row.Term;
                string state=NameState(row);
                if(!existing.TryGetValue(row.Key,out var record)){record=new NativeRecordRow(4);record.Cells[2].Localized=true;terms.Rows.Insert(i,record);}
                else if(terms.Rows.IndexOf(record)!=i)terms.Rows.Move(terms.Rows.IndexOf(record),i);
                record.Cells[0].Value=item.Source;record.Cells[1].Value=item.Translation;record.Cells[2].Value=item.Kind;record.Cells[3].Value=Removed(item.Source)?"已移除":ruleConflicts.ContainsKey(item.Source)?"待核对 · 自动译名冲突":usages.GetValueOrDefault(item.Source)?.Summary??"0 句";record.Tag=row;
            }
            if(terms.Rows.Count>0)terms.CurrentCell=terms.Rows.Cast<NativeRecordRow>().FirstOrDefault(r=>(r.Tag as GameCharacterWorkspaceRows.Row)?.Key==remember)?.Cells[0]??terms.Rows[0].Cells[0];
        }
        finally{selectingTerm=false;}
        RefreshTermCount();
        if(terms.Rows.Count==0)
        {selectedNameKey="";termSource.Text=termText.Text="";keepTerm.IsChecked=false;RememberTermEdit();RefreshTermEvidence();RefreshCharacterSelection();}
        restoreName.Visibility=kind=="已移除"&&terms.Rows.Count>0?W.Visibility.Visible:W.Visibility.Collapsed;
        SelectTerm();UpdateActions();
    }
    private void SelectTerm()
    {
        if(selectingTerm)return;
        if(terms.CurrentRow?.Tag is not GameCharacterWorkspaceRows.Row row)return;
        var value=row.Term;
        if(!refreshing&&TermDirty&&!DiscardEdit())
        {
            selectingTerm=true;try{var before=terms.Rows.Cast<NativeRecordRow>().FirstOrDefault(r=>(r.Tag as GameCharacterWorkspaceRows.Row)?.Key==selectedNameKey);if(before is not null)terms.CurrentCell=before.Cells[0];}finally{selectingTerm=false;}return;
        }
        if(selectedNameKey!=row.Key)onlyUnresolved=false;
        selectedNameKey=row.Key;
        editKind.SelectedItem=value.Kind;termSource.Text=value.Source;termText.Text=value.KeepOriginal?termDocument.LocalizedNames.GetValueOrDefault(value.Source,""):value.Translation;keepTerm.IsChecked=value.KeepOriginal;
        RememberTermEdit();
        RefreshTermEvidence();
        RefreshCharacterSelection();UpdateActions();
    }
    private void RefreshTermCount()
    {
        string kind=termKind.SelectedItem as string??"全部";
        ((NativeLocalizedTextBlock)termCount).Localize=false;
        termCount.Text=UiLanguage.Format($"{UiLanguage.Text(kind)} · {terms.Rows.Count:N0} / {nameRows.Length:N0} 项");
    }
    private void RefreshTermEvidence()
    {
        // Refresh software-owned labels only. Never reload editors on a language
        // change: an unsaved name or translation must remain exactly as typed.
        var current=terms.CurrentRow?.Tag as GameCharacterWorkspaceRows.Row;
        var matches=current==null?null:usages.GetValueOrDefault(current.Term.Source)?.Lines;
        if(onlyUnresolved && matches!=null)matches=matches.Where(line=>line.Unresolved).ToArray();
        string? ruleDetail=current==null?null:ruleConflicts.GetValueOrDefault(current.Term.Source);
        var seen=current==null||sightings==null?[]:sightings[current.Term.Source].OrderByDescending(r=>r.Count).ToArray();
        if(seen.Length>0){
            var evidence=string.Join("\n\n",seen.Select(r=>r.Source+(r.Count>0?"  ×"+r.Count:"")+"\n"+r.ModelText+
                (TargetNameGrammar.CountInNewTranslation(TranslationGlossary.FoldWidth(r.ModelText),TranslationGlossary.FoldWidth(current!.Term.Translation),settings.TargetLanguage)>0?"":"  · "+UiLanguage.Text("可核对"))));
            ruleDetail=ruleDetail==null?evidence:ruleDetail+"\n"+evidence;
        }
        bool found=matches is { Length:>0 };
        evidenceRows.Visibility=found?W.Visibility.Visible:W.Visibility.Collapsed;
        termEvidence.Visibility=found&&ruleDetail==null?W.Visibility.Collapsed:W.Visibility.Visible;
        evidenceRows.ItemsSource=found?matches!.OrderByDescending(line=>line.Conflict).ThenByDescending(line=>line.Unresolved).ToArray():null;
        if(found)
        {
            if(ruleDetail!=null)termEvidence.Text=ruleDetail;
            evidenceRows.ScrollIntoView(evidenceRows.Items[0]);
            return;
        }
        if(current is not {} row)
        {
            termEvidence.Text=UiLanguage.Text("此分类尚未发现匹配名称。读取游戏文本后会继续收录，也可以手动添加。");
            return;
        }
        var value=row.Term;
        string Conflict(string text)
        {
            foreach(var prefix in new[]{"人工更正保留：","旧自动译名：","同一名称的其他语言："})
                if(text.StartsWith(prefix,StringComparison.Ordinal))return UiLanguage.Text(prefix)+text[prefix.Length..];
            return text;
        }
        string text=string.Join("\n\n",value.Examples.Select(e=>e.Sentence+"\n"+UiLanguage.Text("位置：")+e.Location).Concat(value.Conflicts.Select(Conflict)));
        if(ruleDetail!=null)text=ruleDetail+"\n"+text;
        if(text.Length==0)text=UiLanguage.Text("此项为手动添加的统一名称。普通词可不收录，避免不同句子被强行使用同一个译法。");

        int start=termEvidence.SelectionStart,length=termEvidence.SelectionLength;double offset=termEvidence.VerticalOffset;
        termEvidence.Text=text;
        termEvidence.Select(Math.Min(start,text.Length),Math.Min(length,Math.Max(0,text.Length-start)));termEvidence.ScrollToVerticalOffset(offset);
    }
    private void OpenEvidence(TranslationNameBody.Use line)
    {
        if(busy||!DiscardEdit())return;
        tabs.SelectedIndex=0;
        refreshing=true;
        try{debounce.Stop();search.Clear();filter.SelectedIndex=0;}
        finally{refreshing=false;}
        ApplyFilter(line.Source);
        if(selectedSource==line.Source){translated.Focus();translated.CaretIndex=translated.Text.Length;}
    }

    private static string NameState(GameCharacterWorkspaceRows.Row row)
    {
        var item=row.Term;string state=UiLanguage.Text(item.KeepOriginal?"保留原文":item.Translation.Length==0?"待准备统一译名":"统一译名");
        if(item.Conflicts.Length>0)state+=NativeCharacterPanel.Format(" · {0} 处需核对",item.Conflicts.Length);
        
        return state;
    }
    private void RefreshCharacterSelection()
    {
        var row=terms.CurrentRow?.Tag as GameCharacterWorkspaceRows.Row;
        characterOptions.Visibility=row?.Term.Kind=="人物"||row?.Character!=null?W.Visibility.Visible:W.Visibility.Collapsed;
        termCharacter.SelectCharacter(row?.Character?.CharacterId??"");
        termCharacter.Visibility=row?.Character is null?W.Visibility.Collapsed:W.Visibility.Visible;
        termCharacterNote.Visibility=row?.Term.Kind=="人物"?W.Visibility.Visible:W.Visibility.Collapsed;
        termCharacterNote.Text=row?.Character is null?"该名称尚无可靠角色标识，仍按统一译名使用；不会根据名字猜测性别或说话者。":
            nameRows.Count(r=>r.Term.Source==row.Term.Source&&r.Character is not null)>1?"同名角色分别保存性别；统一译名共用此名称。请按角色标识选择。":
            "此人物的台词和提到此人物的句子共用此设置。";
    }
    private void CharactersChanged()
    {
        if(IsDisposed||Dispatcher.HasShutdownStarted||Interlocked.Exchange(ref characterRefreshQueued,1)!=0)return;
        Dispatcher.BeginInvoke(()=>
        {
            Interlocked.Exchange(ref characterRefreshQueued,0);
            // Background discovery must never discard an in-progress name edit.
            if(!IsDisposed&&!busy&&!TermDirty&&translated.Text==savedEditor)FilterTerms();
        });
    }
    private Dictionary<string,string> ReadAutomatic()
    {
        var entries=RpgTranslationCache.Load(game.ExePath,settings).Entries;
        foreach(var pair in RpgTranslationCache.LoadDisplay(game.ExePath,settings).Entries)
            entries.TryAdd(pair.Key,pair.Value);
        if(CatalogTranslationPreparation.Read(game.ExePath,settings) is {} prepared)foreach(var p in prepared.Entries)entries.TryAdd(p.Key,p.Value.Translation);
        return entries;
    }

    private string TextName=>settings.TranslationEditionId.Length>0?MixedGameTranslation.Find(game.ExePath,settings.TranslationEditionId).ExportTitle:settings.Model;

    private string TransferTarget()
    {
        string version=settings.TranslationEditionId.Length>0
            ? MixedGameTranslation.Find(game.ExePath,settings.TranslationEditionId).Name
            : UiLanguage.Text("跟随当前游戏方案");
        return game.Name+" · "+version+" · "+UiTargetLanguageDisplay.LocalizedName(store.Language);
    }

    private async Task ExportAsync()
    {
        using var dialog=new SaveFileDialog { Filter=UiLanguage.Text("Fusion 译文文件 (*.json)|*.json"),
            FileName=store.ExportFileName(TextName,game.Name),Title=UiLanguage.Text("导出译文")+" · "+TransferTarget() };
        if(dialog.ShowDialog(DialogOwner)!=System.Windows.Forms.DialogResult.OK)return;
        await Task.Run(()=>store.Export(dialog.FileName,ReadAutomatic(),TextName));
        feedback.Text=UiLanguage.Text("已导出译文和术语")+" · "+Path.GetFileName(dialog.FileName);
    }

    private async Task ImportAsync()
    {
        if(!DiscardEdit())return;
        string target=TransferTarget();
        using var dialog=new OpenFileDialog {Filter=UiLanguage.Text("Fusion 译文文件 (*.json)|*.json"),
            Title=UiLanguage.Text("导入译文到")+" · "+target};
        if(dialog.ShowDialog(DialogOwner)!=System.Windows.Forms.DialogResult.OK)return;
        var entries=await Task.Run(ReadAutomatic);
        var preview=await Task.Run(()=>store.Preview(TranslationWorkspaceStore.ReadTransfer(dialog.FileName),entries,syntax,unreal));
        if(IsDisposed||!IsVisible)return;
        bool replace=false;
        if(preview.Conflicts>0 || preview.Invalid>0)
        {
            using var review=new NativeTranslationImportReview(preview);
            review.Title=UiLanguage.Text("导入预览")+" · "+target;
            var answer=review.ShowDialog(DialogOwner);
            if(answer is not (System.Windows.Forms.DialogResult.Yes or System.Windows.Forms.DialogResult.No))return;
            replace=answer==System.Windows.Forms.DialogResult.Yes;
        }
        int count=await Task.Run(()=>
        {
            CatalogVersions182.Capture(game,settings,null,"导入前");
            int added=store.Import(preview.Data,entries,syntax,replace,unreal);
            CatalogVersions182.Capture(game,settings,null,"导入后");
            return added;
        });
        await RefreshAsync();
        feedback.Text=UiLanguage.Format($"译文与术语已导入。译文变更 {count:N0} 条。")+" · "+target;
    }
}
internal sealed class NativeTranslationImportReview : NativeDialogWindow
{
    internal NativeTranslationImportReview(TranslationWorkspaceStore.ImportPreview preview):base("导入预览",800,560)
    {
        var text=NativeDialogControls.Input(preview.ConflictSources.Length>0?string.Join("\n\n",preview.ConflictSources):"没有冲突，可以保留现有译文并导入新增内容。",true,true);text.MinHeight=200;
        if(preview.ConflictSources.Length==0)
        {
            void RefreshEmpty(object? sender,EventArgs e)=>text.Text=UiLanguage.Text("没有冲突，可以保留现有译文并导入新增内容。");
            RefreshEmpty(null,EventArgs.Empty);UiLanguage.LanguageChanged+=RefreshEmpty;Closed+=(_,_)=>UiLanguage.LanguageChanged-=RefreshEmpty;
        }
        Content=NativeDialogControls.Layout(NativeDialogControls.Column(NativeDialogControls.Text($"新增 {preview.New:N0} · 相同 {preview.Same:N0} · 冲突 {preview.Conflicts:N0} · 无效 {preview.Invalid:N0}",18),NativeDialogControls.Text("无效条目会跳过，导入的变更作为手动更正保存。下方列出冲突原句与术语（最多 200 项）。"),text),NativeDialogControls.Row(ResultButton("保留现有冲突项",System.Windows.Forms.DialogResult.No,true),ResultButton("使用导入的冲突项",System.Windows.Forms.DialogResult.Yes),ResultButton("取消",System.Windows.Forms.DialogResult.Cancel)));
    }
}
