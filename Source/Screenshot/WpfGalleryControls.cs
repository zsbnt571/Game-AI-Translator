using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfGalleryControls : StackPanel
{
    private readonly IGameDetailsHost host;
    private readonly Button open, restore;
    private readonly bool compact;
    private readonly Action<string>? publish;
    private readonly TextBlock feedback = NativeDialogControls.Text("");
    private bool busy;
    private string game = "";

    internal WpfGalleryControls(IGameDetailsHost host, string prefix,bool compact=false,Action<string>? publish=null)
    {
        this.host=host;this.compact=compact;this.publish=publish;
        open=WpfThemeResources.Button("全开画廊 / 回想","play",async()=>await Apply(true));
        restore=WpfThemeResources.Button("恢复","undo",async()=>await Apply(false));
        AutomationProperties.SetAutomationId(open,prefix+"Open");
        AutomationProperties.SetAutomationId(restore,prefix+"Restore");
        if(compact)WpfThemeResources.FitCaption(open);
        var buttons = compact ? (FrameworkElement)CompactGameLayout.Actions(open, restore) : WpfActionLayout.Row(open, restore);
        Children.Add(buttons);
        feedback.Margin=new(0,5,0,0);
        Children.Add(feedback);
    }

    internal void Refresh(bool displayed)
    {
        Visibility=displayed && host.NativeGalleryVisible ? Visibility.Visible : Visibility.Collapsed;
        if (game!=host.GamePathText) { game=host.GamePathText; feedback.Text=""; }
        WpfThemeResources.SetButton(open,host.NativeGalleryCanStart?"启动并全开画廊":"全开画廊 / 回想",compact?null:"play",compact:compact);
        if(compact)WpfThemeResources.SetButton(restore,"恢复",null,compact:true);
        open.IsEnabled=!busy && (host.NativeGalleryEnabled || host.NativeGalleryCanStart);
        restore.Visibility=host.NativeGalleryRestoreVisible && host.NativeGalleryEnabled ? Visibility.Visible : Visibility.Collapsed;
        restore.IsEnabled=!busy;
        feedback.Visibility=publish==null&&feedback.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
    }

    private async Task Apply(bool enabled)
    {
        if (busy || host.GameDetail.SelectionPending) return;
        var selected=host.GamePathText;
        busy=true; IsEnabled=false;
        try
        {
            string detail=await host.NativeSetGallery(enabled);
            if (selected==host.GamePathText) feedback.Text=UiLanguage.Text(detail);
        }
        catch(Exception error)
        {
            if (selected==host.GamePathText) feedback.Text=SafeDiagnosticOutput.ExceptionSummary(error);
        }
        finally { busy=false; IsEnabled=true;if(selected==host.GamePathText&&feedback.Text.Length>0)publish?.Invoke(feedback.Text); feedback.Visibility=publish==null&&feedback.Text.Length>0?Visibility.Visible:Visibility.Collapsed; }
    }
}
