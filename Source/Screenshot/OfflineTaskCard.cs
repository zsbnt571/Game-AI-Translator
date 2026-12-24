using W = System.Windows;
using C = System.Windows.Controls;
using A = System.Windows.Automation.AutomationProperties;

namespace ScreenshotTranslationUiTester;

internal sealed class OfflineTaskCard : C.Grid
{
    private readonly C.TextBlock name=new(){FontSize=16,FontWeight=W.FontWeights.SemiBold,TextTrimming=W.TextTrimming.CharacterEllipsis};
    private readonly C.TextBlock state=new(){FontWeight=W.FontWeights.SemiBold,HorizontalAlignment=W.HorizontalAlignment.Right};
    private readonly C.TextBlock amount=new(){VerticalAlignment=W.VerticalAlignment.Center};
    private readonly C.ProgressBar progress=new(){Height=6,Minimum=0,Maximum=1,VerticalAlignment=W.VerticalAlignment.Center,MinWidth=36};
    private readonly C.TextBlock details=new(){TextWrapping=W.TextWrapping.Wrap,Margin=new(0,4,0,6)};
    private readonly C.Button pause,resume,prepare,launch,inspect,remove;
    private readonly C.WrapPanel actions=new();
    private CatalogJob182 current;

    internal OfflineTaskCard(CatalogJob182 job,Func<CatalogJob182,string,Task> perform)
    {
        current=job;
        Margin=new(12,10,12,10);
        for(int i=0;i<4;i++)RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        var top=new C.Grid();
        top.ColumnDefinitions.Add(new());
        top.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        name.Margin=new(0,0,12,0);top.Children.Add(name);
        C.Grid.SetColumn(state,1);top.Children.Add(state);Children.Add(top);
        var line=new C.Grid{Margin=new(0,6,0,5)};
        line.ColumnDefinitions.Add(new());
        line.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        progress.SetResourceReference(C.Control.ForegroundProperty,"Fusion.Accent");
        progress.SetResourceReference(C.Control.BackgroundProperty,"Fusion.Border");
        A.SetName(progress,UiLanguage.Text("任务进度"));
        amount.MinWidth=52;amount.Margin=new(12,0,0,0);
        line.Children.Add(progress);C.Grid.SetColumn(amount,1);line.Children.Add(amount);
        C.Grid.SetRow(line,1);Children.Add(line);
        C.Button Action(string label,string action,string id)
        {
            var button=NativeDialogControls.Button(label,()=>{});
            button.MinWidth=60;button.MinHeight=28;button.Padding=new(10,2,10,2);button.Margin=new(0,0,8,0);
            A.SetAutomationId(button,id);button.Click+=async(_,_)=>await perform(current,action);
            actions.Children.Add(button);return button;
        }
        pause=Action("暂停","pause","PauseJob182");
        resume=Action("继续","resume","ResumeJob182");
        prepare=Action("开始预译…","prepare","OfflinePrepareReadJob");
        launch=Action("翻译并启动","launch","OfflineLaunchJob");
        inspect=Action("查看原文","inspect","InspectJob182");
        remove=Action("删除任务","remove","RemoveJob182");
        remove.ToolTip=UiLanguage.Text("移除这项任务，保留已保存的译文。");
        var expand=new C.Expander{Header=UiLanguage.Text("任务详情"),Content=details,Margin=new(0,4,0,0)};
        expand.SetResourceReference(C.Control.ForegroundProperty,"Fusion.Text");
        WpfUiLanguage.Property(expand,C.HeaderedContentControl.HeaderProperty,"任务详情");
        C.Grid.SetRow(actions,2);Children.Add(actions);C.Grid.SetRow(expand,3);Children.Add(expand);
    }

    internal OfflineTranslationCapability? Capability {get;private set;}
    internal static string PauseDetail(string detail,string target="")
    {
        return detail switch
        {
            GameNativeLocalization.Message or GameNativeLocalization.PauseNotice => GameNativeLocalization.Notice(target),
            "已暂停" => UiLanguage.Text("即使游戏自带目标语言，也可以手动继续补译。"),
            _ => detail
        };
    }

    internal void Update(CatalogJob182 job,bool canLaunch,OfflineTranslationCapability cap)
    {
        current=job;
        Capability=cap;
        bool running=job.State==CatalogJobState182.Running;
        bool waiting=job.State==CatalogJobState182.Queued;
        bool finished=job.State is CatalogJobState182.Completed or CatalogJobState182.Partial;
        name.Text=job.Game.Name;name.ToolTip=job.Game.Name;
        string kind=UiLanguage.Text(job.SelectedSourceHashes is not null?"补译所选":job.Kind==CatalogJobKind182.Read?"原文预览":"预译");
        bool limited=job.State==CatalogJobState182.Partial && job.Total>0 && job.Ready>=job.Total;
        string status=limited?"已处理全部可读原文":job.State==CatalogJobState182.Paused?"已暂停，可手动继续":NativeCatalogJobs182.State(job.State);
        state.Text=kind+" · "+UiLanguage.Text(status);
        state.SetResourceReference(C.TextBlock.ForegroundProperty,running?"Fusion.Accent":"Fusion.Muted");
        progress.IsIndeterminate=running && (job.Total==0 || job.ReviewingNames);
        progress.Value=job.Total>0?Math.Clamp((double)job.Ready/job.Total,0,1):0;
        // Whole-percent formatting can round an incomplete queue up to 100%.
        double labelRatio=job.Ready<job.Total?Math.Min(progress.Value,0.99):progress.Value;
        amount.Text=job.ReviewingNames?UiLanguage.Text(job.Detail):
            job.Total>0?$"{job.Ready:N0} / {job.Total:N0}   {labelRatio:P0}":UiLanguage.Text(running?"读取资源中":finished?"0 条":"等待进度");
        details.Text=string.Join(Environment.NewLine,new[]{job.State==CatalogJobState182.Paused?PauseDetail(job.Detail,job.TargetLanguage):job.Detail,
            job.HasEstimateRequest?(job.EstimatePending?UiLanguage.Text("正在估算"):CatalogEstimate.Display(job.EstimatedUsd)):"",job.Resource,cap.Summary,
            string.Join(" · ",new[]{LibraryDisplayText.Engine(job.Game.Engine),job.EditionScope?.EditionName,job.Model,job.TargetLanguage,job.EditionScope?.SourceFilter}.Where(s=>!string.IsNullOrEmpty(s))),
            TimeSpan.FromSeconds(Math.Max(0,job.Seconds)).ToString(@"hh\:mm\:ss")}.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct());
        void Show(C.Button button,bool visible){button.IsEnabled=visible;button.Visibility=visible?W.Visibility.Visible:W.Visibility.Collapsed;}
        Show(pause,running||waiting);
        Show(resume,finished || job.State is CatalogJobState182.Paused or CatalogJobState182.Failed);
        resume.IsEnabled=resume.Visibility==W.Visibility.Visible && cap.CanRead;
        resume.ToolTip=cap.Summary;
        WpfUiLanguage.Property(resume,C.ContentControl.ContentProperty,job.State==CatalogJobState182.Failed?"重试":finished?"重新检查":"继续");
        Show(prepare,finished && job.Kind==CatalogJobKind182.Read && job.Eligible!=0 && cap.CanPrepare);
        Show(launch,canLaunch && finished && job.Kind==CatalogJobKind182.Prepare && job.Ready>0 && GameCapabilities.EmbeddedTranslation(job.Game));
        Show(inspect,true);
    }
}
