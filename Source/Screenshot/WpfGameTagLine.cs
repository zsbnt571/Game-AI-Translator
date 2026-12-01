using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

// The detail header always occupies one row. Full labels remain in the popup.
internal sealed class WpfGameTagLine : C.Panel
{
    private LibraryDisplayTag[] tags=[];
    private ThemePalette? palette;
    private bool coverOverlay;
    private readonly C.Button more;
    private C.Primitives.Popup? popup;
    private int visible;
    internal int VisibleTagCount => visible;
    internal int HiddenTagCount => tags.Length-visible;
    internal WpfGameTagLine()
    {
        Margin=new(0,10,0,0);
        more=WpfThemeResources.Button("",null,OpenAll);
        more.MinHeight=0;more.Height=double.NaN;more.MinWidth=0;more.FontSize=12;more.Padding=new(8,3,8,3);more.Margin=new(0,0,0,6);
        Unloaded+=(_,_)=>{if(popup is not null)popup.IsOpen=false;};
    }
    internal void SetTags(LibraryDisplayTag[] values, bool onCover = false)
    {
        if(tags.SequenceEqual(values)&&palette==UiTheme.Current&&coverOverlay==onCover)return;
        if(popup is not null)popup.IsOpen=false;
        tags=values;palette=UiTheme.Current;coverOverlay=onCover;Children.Clear();
        Visibility=tags.Length==0?W.Visibility.Collapsed:W.Visibility.Visible;
        foreach(var tag in tags)Children.Add(WpfGameTags.Chip(tag,coverOverlay));
        more.Background=WpfGameTags.ChipBackground(coverOverlay);
        more.BorderBrush=WpfGameTags.ChipBorder(coverOverlay);
        more.Foreground=WpfGameTags.ChipForeground(coverOverlay);
        Children.Add(more);more.ToolTip=UiLanguage.Text("全部标签");
        W.Automation.AutomationProperties.SetName(more,UiLanguage.Text("全部标签"));InvalidateMeasure();
    }
    protected override W.Size MeasureOverride(W.Size available)
    {
        double width=double.IsFinite(available.Width)?Math.Max(0,available.Width):double.MaxValue;
        double total=0;
        for(int i=0;i<tags.Length;i++){var chip=(W.FrameworkElement)Children[i];chip.Visibility=W.Visibility.Visible;chip.Measure(new(double.PositiveInfinity,double.PositiveInfinity));total+=chip.DesiredSize.Width;}
        visible=tags.Length;more.Visibility=W.Visibility.Collapsed;
        if(total>width)
        {
            more.Visibility=W.Visibility.Visible;
            do
            {
                visible--;total-=Children[visible].DesiredSize.Width;
                more.Content="+"+(tags.Length-visible);more.MaxWidth=Math.Max(1,width);more.Measure(new(Math.Max(1,width),double.PositiveInfinity));
            }while(visible>0&&total+more.DesiredSize.Width>width);
            total+=more.DesiredSize.Width;
        }
        for(int i=visible;i<tags.Length;i++)Children[i].Visibility=W.Visibility.Collapsed;
        double height=Children.Cast<W.FrameworkElement>().Where(c=>c.Visibility==W.Visibility.Visible).Select(c=>c.DesiredSize.Height).DefaultIfEmpty().Max();
        return new(Math.Min(width,total),height);
    }
    protected override W.Size ArrangeOverride(W.Size size)
    {
        double x=0;
        foreach(W.FrameworkElement child in Children)
        {
            if(child.Visibility!=W.Visibility.Visible)continue;
            child.Arrange(new(x,0,child.DesiredSize.Width,size.Height));x+=child.DesiredSize.Width;
        }
        return size;
    }
    private void OpenAll()
    {
        if(popup is not null)popup.IsOpen=false;
        var all=new WpfGameTags();all.SetTags(tags);
        var body=new C.StackPanel();body.Children.Add(new C.TextBlock{Text=UiLanguage.Text("全部标签"),FontWeight=W.FontWeights.SemiBold,Foreground=WpfDrawing.Brush(UiTheme.Current.Text)});
        body.Children.Add(new C.ScrollViewer{Content=all,MaxHeight=320,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled});
        popup=new(){PlacementTarget=more,Placement=C.Primitives.PlacementMode.Bottom,StaysOpen=false,AllowsTransparency=true};
        var close=WpfThemeResources.Button("关闭",null,()=>popup.IsOpen=false);close.Margin=new(0,10,0,0);body.Children.Add(close);
        popup.Child=new C.Border{Child=body,Width=Math.Min(420,Math.Max(220,ActualWidth)),Padding=new(14),CornerRadius=new(8),BorderThickness=new(1),BorderBrush=WpfDrawing.Brush(UiTheme.Current.Border),Background=WpfDrawing.Brush(UiTheme.Current.Main)};
        popup.Resources.MergedDictionaries.Add(WpfThemeResources.Create());WpfThemeResources.Apply(popup.Resources);popup.IsOpen=true;close.Focus();
    }
}
