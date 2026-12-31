using W=System.Windows;
using C=System.Windows.Controls;
using A=System.Windows.Automation.AutomationProperties;

namespace ScreenshotTranslationUiTester;

// Raw text stays inside this local view. Exports use the sealed, typed projection.
internal sealed class WpfLineInspector:C.DockPanel
{
    private readonly C.TextBox search=NativeDialogControls.Input();
    private readonly C.ComboBox scope=NativeDialogControls.Choice(["全部记录","仅看待核对","仅看对白"]);
    private readonly C.StackPanel items=new();
    private readonly C.TextBlock count=NativeDialogControls.Text("",localize:false);
    private TranslationLine[] sample=[];
    internal WpfLineInspector()
    {
        LastChildFill=true;
        SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Text");
        var filter=new C.DockPanel();
        scope.Width=162;scope.MinWidth=82;
        scope.Margin=new(8,0,0,10);search.Margin=new(0,0,0,10);
        A.SetAutomationId(search,"LineHistorySearch");A.SetAutomationId(scope,"LineHistoryScope");
        A.SetName(search,UiLanguage.Text("搜索原文"));
        var label=NativeDialogControls.Text("搜索原文");
        label.Margin=new(0,8,10,10);
        SetDock(scope,C.Dock.Right);filter.Children.Add(scope);
        SetDock(label,C.Dock.Left);filter.Children.Add(label);filter.Children.Add(search);
        SetDock(filter,C.Dock.Top);Children.Add(filter);
        var note=NativeDialogControls.Text("仅在本机显示原文。导出时只保留编号、状态和耗时。组件接收后仍须核对画面。",12);
        note.Margin=new(0,0,0,6);note.Opacity=0.81;
        SetDock(note,C.Dock.Top);Children.Add(note);
        count.Margin=new(0,0,0,6);count.FontWeight=W.FontWeights.SemiBold;
        SetDock(count,C.Dock.Top);Children.Add(count);
        var scroll=new C.ScrollViewer{Content=items,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled};
        A.SetAutomationId(scroll,"LineHistoryResults");
        Children.Add(scroll);
        search.TextChanged+=(_,_)=>{Render();scroll.ScrollToTop();};
        scope.SelectionChanged+=(_,_)=>{Render();scroll.ScrollToTop();};
    }
    internal void Present(TranslationLine[] records)
    {
        sample=records;
        A.SetName(search,UiLanguage.Text("搜索原文"));
        Render();
    }
    private void Render()
    {
        var query=search.Text.Trim();
        var shown=sample.Where(row=>(scope.SelectedIndex switch {1=>row.NeedsAttention,2=>row.Dialogue,_=>true})
            &&row.Source.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        items.Children.Clear();
        count.Text=sample.Length==0?UiLanguage.Text("暂未取到游戏文字。可在游戏中打开菜单或推进对白后刷新。"):
            UiLanguage.FormatTemplate("显示 {0} / {1} 条，最多保留最近 {2} 条不同原文",shown.Length,sample.Length,TranslationLineHistory.Capacity);
        foreach(var row in shown)
        {
            var title=NativeDialogControls.Text($"#{row.Number}   {row.Caption}",14,false);
            title.FontWeight=W.FontWeights.SemiBold;
            title.SetResourceReference(C.TextBlock.ForegroundProperty,row.NeedsAttention?"Fusion.Accent":"Fusion.Text");
            title.Margin=new(0,0,0,3);
            var original=NativeDialogControls.Text(row.Source.Length<=600?row.Source:string.Concat(row.Source.EnumerateRunes().Take(600))+"…",15,false);
            original.Margin=new(0,0,0,4);
            var detail=NativeDialogControls.Text(row.Details(),12,false);detail.Margin=new(0);detail.Opacity=0.78;
            var card=new C.Border{Child=NativeDialogControls.Column(title,original,detail),Padding=new(12,9,12,9),
                BorderThickness=new(row.NeedsAttention?3:1,1,1,1),CornerRadius=new(6),Margin=new(0,2,10,6)};
            card.SetResourceReference(C.Border.BorderBrushProperty,"Fusion.Border");
            items.Children.Add(card);
        }
    }
}
