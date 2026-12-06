using System.Windows.Automation;
using W=System.Windows;
using C=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfCompactTranslationReview : C.StackPanel
{
    private sealed record Line(string Source,string Translation,string Origin,bool Seen,bool Manual,string Evidence="");
    private readonly MainForm main;
    private readonly GameInfo game;
    private readonly C.TextBox search=NativeDialogControls.Input(), original=NativeDialogControls.Input("",true,true), translated=NativeDialogControls.Input("",true,true);
    private readonly C.TextBlock plan=NativeDialogControls.Text("",13,false), position=NativeDialogControls.Text("",12,false), origin=NativeDialogControls.Text("",12,false);
    private readonly C.StackPanel detail=new(){Visibility=W.Visibility.Collapsed};
    private readonly C.Button previous,next;
    private Line[] lines=[], matches=[];
    private Line[] saved=[];
    private RuntimeTranslationLine[] lastRuntime=[];
    private RpgTranslationSession? lastSession;
    private readonly C.CheckBox follow=new(){Content="跟随游戏",IsChecked=true,Margin=new(0,4,0,0)};
    private int index,revision;
    private string stamp="";
    private bool open,loading;

    internal WpfCompactTranslationReview(MainForm main,GameInfo game)
    {
        this.main=main;this.game=game;
        AutomationProperties.SetAutomationId(this,"CompactTranslationReview");
        plan.Margin=new(0);plan.FontWeight=W.FontWeights.SemiBold;Children.Add(plan);
        AutomationProperties.SetAutomationId(plan,"CompactReviewProfile");
        Children.Add(follow);
        follow.Checked+=(_,_)=>UpdateRuntime(force:true);
        var label=Caption("搜索原文或译文");CompactGameLayout.Add(this,label,12);
        AutomationProperties.SetLabeledBy(search,label);AutomationProperties.SetAutomationId(search,"CompactReviewSearch");
        var refresh=NativeDialogControls.Button("刷新",()=>_=LoadAsync());AutomationProperties.SetAutomationId(refresh,"CompactReviewRefresh");
        CompactGameLayout.Add(this,CompactGameLayout.FieldAction(search,refresh),4);
        position.Margin=new(0);position.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");CompactGameLayout.Add(this,position);
        AutomationProperties.SetAutomationId(position,"CompactReviewPosition");
        Children.Add(detail);
        AddText("原文",original,"CompactReviewOriginal");AddText("译文",translated,"CompactReviewTranslation");
        origin.Margin=new(0);origin.TextWrapping=W.TextWrapping.Wrap;origin.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");
        AutomationProperties.SetAutomationId(origin,"CompactReviewOrigin");CompactGameLayout.Add(detail,origin);
        previous=NativeDialogControls.Button("上一句",()=>{if(index>0){follow.IsChecked=false;index--;ShowLine();}});
        next=NativeDialogControls.Button("下一句",()=>{if(index+1<matches.Length){follow.IsChecked=false;index++;ShowLine();}});
        AutomationProperties.SetAutomationId(previous,"CompactReviewPrevious");AutomationProperties.SetAutomationId(next,"CompactReviewNext");
        CompactGameLayout.Add(detail,CompactGameLayout.Actions(previous,next));search.TextChanged+=(_,_)=>Filter();
    }
    private static C.TextBlock Caption(string text)
    {
        var label=NativeDialogControls.Text(text,13);label.FontWeight=W.FontWeights.SemiBold;label.Margin=new(0);return label;
    }
    private void AddText(string name,C.TextBox box,string id)
    {
        var label=Caption(name);CompactGameLayout.Add(detail,label,10);
        AutomationProperties.SetLabeledBy(box,label);AutomationProperties.SetAutomationId(box,id);
        box.Margin=new(0);box.Padding=new(8,6,8,6);box.MinHeight=54;box.MaxHeight=116;
        box.VerticalContentAlignment=W.VerticalAlignment.Top;CompactGameLayout.Add(detail,box,4);
    }
    internal void Open(){open=true;_=LoadAsync();}
    internal void CloseView(){open=false;revision++;stamp="";lastRuntime=[];lastSession=null;}
    internal void CheckContext()
    {
        var session=main.CompactTranslation(game);
        if(!open||!ReferenceEquals(lastSession,session)){Open();return;}
        UpdateRuntime(force:false);
    }

    private void UpdateRuntime(bool force)
    {
        if(!open||loading)return;
        var received=lastSession?.RuntimeLines??[];
        if(!force&&(ReferenceEquals(received,lastRuntime)||received.SequenceEqual(lastRuntime)))return;
        lastRuntime=received;
        var active=received.Select(row=>new Line(row.Source,row.Translation,"",true,false,row.Status)).ToArray();
        var sources=active.Select(row=>row.Source).ToHashSet(StringComparer.Ordinal);
        string previousLine=follow.IsChecked==true&&search.Text.Trim().Length==0?"":matches.ElementAtOrDefault(index)?.Source??"";
        lines=active.Concat(saved.Where(row=>!sources.Contains(row.Source))).ToArray();
        Filter(previousLine);
    }
    private Task LoadAsync()=>DesktopActionErrors.Run(LoadCoreAsync);
    private async Task LoadCoreAsync()
    {
        if(!open)return;
        int call=++revision;
        lastSession=main.CompactTranslation(game);
        loading=true;position.Text="正在读取译文…";
        try
        {
            var settings=main.NativeGameTextProfile(game.ExePath);
            var editions=MixedGameTranslation.Read(game.ExePath);
            string identity=CatalogJobs182.ProfileStamp(settings)+"|"+editions.Mix;
            if(stamp!=identity){search.Clear();matches=[];ShowLine();}
            stamp=identity;
            plan.Text=main.CompactProfileLabel(game,settings);
            var recent=main.CompactRecentSources(game,settings);
            var loaded=await Task.Run(()=>
            {
                var syntax=EmbeddedGameAdapters.TextSyntax(game);bool unreal=game.AdapterId=="unreal";
                var values=RpgTranslationCache.Effective(game.ExePath,settings,syntax,unreal:unreal);
                foreach(var entry in RpgTranslationCache.Effective(game.ExePath,settings,syntax,display:true,unreal:unreal))values.TryAdd(entry.Key,entry.Value);
                var locations=TranslationOriginIndex.ReadSaved(game.ExePath,settings)?.Entries
                    .Where(x=>x!=null&&!string.IsNullOrWhiteSpace(x.File)).GroupBy(x=>x.Source,StringComparer.Ordinal)
                    .ToDictionary(g=>g.Key,g=>g.First(),StringComparer.Ordinal);
                var manual=TranslationWorkspaceStore.For(game.ExePath,settings).Snapshot().Manual;
                var live=recent.ToHashSet(StringComparer.Ordinal);
                return recent.Reverse().Concat(values.Keys.Order(StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).Select(source=>
                {
                    var where=locations?.GetValueOrDefault(source);
                    return new Line(source,values.GetValueOrDefault(source,""),where==null?"":string.Join(" · ",new[]{where.File,where.Location}.Where(t=>!string.IsNullOrWhiteSpace(t))),live.Contains(source),manual.ContainsKey(source));
                }).ToArray();
            });
            if(!open||call!=revision)return;
            saved=loaded;loading=false;UpdateRuntime(force:true);
        }
        catch(Exception ex) when(DesktopActionErrors.Recoverable(ex)){DesktopActionErrors.Report(ex);if(call==revision&&open){loading=false;position.Text=SafeDiagnosticOutput.ExceptionSummary(ex);}}
    }
    private void Filter(string remember="")
    {
        string query=search.Text.Trim();
        matches=query.Length==0?lines:lines.Where(row=>row.Source.Contains(query,StringComparison.OrdinalIgnoreCase)||row.Translation.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        index=remember.Length==0?0:Math.Max(0,Array.FindIndex(matches,row=>row.Source==remember));ShowLine();
    }
    private void ShowLine()
    {
        var row=matches.ElementAtOrDefault(index);detail.Visibility=row==null?W.Visibility.Collapsed:W.Visibility.Visible;
        original.Text=row?.Source??"";translated.Text=row==null?"":row.Translation.Length>0?row.Translation:UiLanguage.Text("暂无译文");
        previous.IsEnabled=index>0;next.IsEnabled=index+1<matches.Length;
        position.Text=loading?UiLanguage.Text("正在读取译文…"):row!=null?$"{index+1:N0} / {matches.Length:N0}":UiLanguage.Text(search.Text.Trim().Length>0?"没有匹配的原文或译文。":"当前方案还没有可查看的译文。");
        origin.Text=row==null?"":string.Join(" · ",new[]{row.Evidence.Length>0?row.Evidence:
            row.Seen?UiLanguage.Text("本次游戏已遇到"):row.Manual?UiLanguage.Text("手动更正"):row.Translation.Length>0?UiLanguage.Text("已保存的译文"):"",
            row.Origin}.Where(t=>t.Length>0));
        origin.Visibility=origin.Text.Length>0?W.Visibility.Visible:W.Visibility.Collapsed;
    }
}
