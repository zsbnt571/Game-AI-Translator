using W=System.Windows;
using WC=System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal sealed class WpfGameFontSize : WC.Grid
{
    private readonly IGameDetailsHost host;
    private readonly WC.ComboBox sizes=new(){MinWidth=86,VerticalAlignment=W.VerticalAlignment.Center};
    private readonly WC.TextBlock label=new(){VerticalAlignment=W.VerticalAlignment.Center,Margin=new(0,0,8,0)};
    private readonly WC.TextBlock hint=new(){VerticalAlignment=W.VerticalAlignment.Center,Margin=new(8,0,0,0),TextWrapping=W.TextWrapping.Wrap};
    private bool refreshing;
    internal WpfGameFontSize(IGameDetailsHost host)
    {
        this.host=host;Margin=new(0,6,0,8);
        ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});
        WC.Grid.SetColumn(sizes,1);
        WC.Grid.SetColumn(hint,2);
        hint.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        Children.Add(label);Children.Add(sizes);Children.Add(hint);
        foreach(var percent in GameFontSize.Options)sizes.Items.Add(new WC.ComboBoxItem{Tag=percent,Content=percent+"%"});
        sizes.SelectionChanged+=async(_,_)=>{
            if(refreshing||host.GameDetail.SelectionPending||!sizes.IsEnabled||sizes.SelectedItem is not WC.ComboBoxItem choice)return;
            await host.SetDetailFontSize((int)choice.Tag);
        };
    }
    internal const string ScreenOnlyHint="当前只能使用屏幕翻译，游戏内翻译设置不可用。";
    internal void Refresh()
    {
        refreshing=true;
        try{
            var (supported,percent)=host.DetailFontSize;
            bool screenOnly=host.GameDetail.ScreenTranslationPrimary;
            supported&=!screenOnly;
            label.Text=UiLanguage.Text("本游戏字号");((WC.ComboBoxItem)sizes.Items[0]).Content=UiLanguage.Text("自动");
            sizes.IsEnabled=supported;hint.Text=supported?"":UiLanguage.Text(screenOnly&&!host.GameDetail.TextPatchAvailable?ScreenOnlyHint:"此接入方式暂不支持调整游戏内字号。");
            sizes.SelectedIndex=Array.IndexOf(GameFontSize.Options,percent);
        }finally{refreshing=false;}
    }
}
