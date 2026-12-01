using W=System.Windows;
using C=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfDetailToolHost : C.Border,IDisposable
{
    private readonly IGameDetailsHost host;
    private readonly C.ContentControl body=new(){HorizontalContentAlignment=W.HorizontalAlignment.Stretch,VerticalContentAlignment=W.VerticalAlignment.Stretch};
    private readonly C.TextBlock title=NativeDialogControls.Text("",16);
    private readonly C.Button collapse;
    private readonly C.DockPanel head=new(){Margin=new(0,0,0,6)};
    private double viewportHeight;
    internal void OnPageScroll(WpfGameSessionWorkspace page,C.ScrollChangedEventArgs e)
    {
        if(e.ViewportHeightChange!=0||e.ViewportWidthChange!=0)SetViewport(page.ViewportHeight);
    }
    internal void SetViewport(double height)
    {
        if(!double.IsFinite(height)||height<=0)return;
        viewportHeight=height;
        double available = Math.Min(900, Math.Max(240,height-20)) -
            Padding.Top-Padding.Bottom-BorderThickness.Top-BorderThickness.Bottom-head.ActualHeight-head.Margin.Bottom;
        body.Height=active?.Action switch
        {
            GameDetailAction.Media=>360,
            GameDetailAction.Diagnostics=>Math.Max(200,available),
            _=>double.NaN
        };
        if(body.Content is WpfCatalogPreparation catalog)catalog.SetAvailableHeight(available);
        if(body.Content is WpfTranslationManager manager)manager.SetAvailableHeight(available);
        if(body.Content is WpfDetailTool { Content: WpfGameTextSamples samples })samples.SetAvailableHeight(available);
    }
    private readonly Dictionary<(string Game,string Profile,GameDetailAction Action),WpfDetailTool> saved=[];
    private (string Game,string Profile,int Section) context;
    private (string Game,string Profile,GameDetailAction Action)? active;
    // Each entry may contain a full game catalog. Keep a bounded recent set.
    private readonly LinkedList<(string Game,string Profile,GameDetailAction Action)> recentReads=new();
    private const int ReadPaneLimit=4;
    private int revision;
    private W.Window? window;
    private bool disposed;

    internal WpfDetailToolHost(IGameDetailsHost host)
    {
        this.host=host;
        HorizontalAlignment=W.HorizontalAlignment.Stretch;
        W.Automation.AutomationProperties.SetAutomationId(this,"GameDetailInline");
        W.Automation.AutomationProperties.SetAutomationId(body,"GameDetailInlineContent");
        Padding=new(16);title.FontWeight=W.FontWeights.SemiBold;title.VerticalAlignment=W.VerticalAlignment.Center;title.Margin=new(0,0,12,0);CornerRadius=new(4);BorderThickness=new(1);SetResourceReference(BorderBrushProperty,"Fusion.Border");
        collapse=WpfThemeResources.Button("收起","up",CloseTool);
        W.Automation.AutomationProperties.SetAutomationId(collapse,"GameDetailInlineCollapse");
        head.SizeChanged+=(_,_)=>SetViewport(viewportHeight);
        C.DockPanel.SetDock(collapse,C.Dock.Right);head.Children.Add(collapse);head.Children.Add(title);
        var layout=new C.DockPanel();C.DockPanel.SetDock(head,C.Dock.Top);layout.Children.Add(head);layout.Children.Add(body);Child=layout;
        Visibility=W.Visibility.Collapsed;
        Loaded+=(_,_)=>{var next=W.Window.GetWindow(this);if(next==window)return;
            if(window!=null)window.Closing-=Closing;window=next;if(window!=null)window.Closing+=Closing;};
    }

    internal void SetContext(string game,string profile,int section)
    {
        var next=(game,profile,section);
        if(context!=next)
        {
            Hide();context=next;
            TrimSaved();
            if(section==3&&game.Length!=0)_=Open(GameDetailAction.Media);
        }
        if(body.Content is WpfGameMediaPane media)media.UpdateButtons();
    }
    internal async Task Open(GameDetailAction action,bool prepareNow=false)
    {
        if(disposed||context.Game is null or ""||host.GameDetail.SelectionPending)return;
        int request=revision;
        try
        {
            bool reading=action is GameDetailAction.PrepareText or GameDetailAction.MissingText;
            var key=(context.Game,(reading||action==GameDetailAction.Manage)?context.Profile+"|"+host.DetailReadIdentity(action):context.Profile,action);
            if(active==key&&Visibility==W.Visibility.Visible)
            {
                if(prepareNow&&body.Content is WpfCatalogPreparation current)current.RequestPreparation();
                return;
            }
            Hide();
            request=revision;
            active=key;
            bool media=action==GameDetailAction.Media;
            collapse.Visibility=media?W.Visibility.Collapsed:W.Visibility.Visible;
            title.Text=UiLanguage.Text(action switch{
                GameDetailAction.PrepareText=>"离线预译",GameDetailAction.TranslationEditions=>"译文文本",
                GameDetailAction.MissingText=>"还没翻的",GameDetailAction.Manage=>"译文与术语",GameDetailAction.Diagnostics=>"翻译诊断",
                _=>"截图与录像"});
            SetViewport(viewportHeight);
            if(!saved.ContainsKey(key))body.Content=NativeDialogControls.Text("正在读取…");
            Visibility=W.Visibility.Visible;
            if(!saved.TryGetValue(key,out var tool))
            {
                tool=await host.CreateDetailTool(action,()=>
                {
                    if(active!=key)return;
                    if(media)host.NativeGameAction(GameDetailAction.TranslationTab);
                    else CloseTool();
                });
                if(request!=revision||disposed){tool?.Dispose();return;}
                if(tool==null){body.Content=NativeDialogControls.Text("当前游戏暂无可用内容。");return;}
                saved.Add(key,tool);
            }
            if(reading&&tool is not WpfTranslationEditions)
            {
                recentReads.Remove(key);
                recentReads.AddFirst(key);
            }
            body.Content=tool;TrimSaved();SetViewport(viewportHeight);InvalidateMeasure();
            if(prepareNow&&tool is WpfCatalogPreparation catalog)catalog.RequestPreparation();
        }
        catch(Exception ex)
        {
            if(request!=revision||disposed)return;
            Hide();title.Text=UiLanguage.Text("游戏翻译");collapse.Visibility=W.Visibility.Visible;
            body.Content=NativeDialogControls.Text(SafeDiagnosticOutput.ExceptionSummary(ex));Visibility=W.Visibility.Visible;
        }
    }
    private void CloseTool()=>Hide();
    private void Hide()
    {
        revision++;body.Content=null;Visibility=W.Visibility.Collapsed;
        active=null;TrimSaved();
    }
    private void TrimSaved()
    {
        while(recentReads.Count>ReadPaneLimit)recentReads.RemoveLast();
        foreach(var entry in saved.ToArray())
        {
            if(entry.Key==active||entry.Value.RetainWork)continue;
            if(recentReads.Contains(entry.Key))continue;
            saved.Remove(entry.Key);entry.Value.Dispose();
        }
    }
    private void Closing(object? sender,System.ComponentModel.CancelEventArgs e)
    {if(!e.Cancel)e.Cancel=saved.Values.Any(tool=>!tool.CanClose());}
    public void Dispose()
    {
        disposed=true;revision++;
        if(window!=null)window.Closing-=Closing;
        body.Content=null;
        foreach(var tool in saved.Values)tool.Dispose();
        saved.Clear();recentReads.Clear();active=null;
    }
}
