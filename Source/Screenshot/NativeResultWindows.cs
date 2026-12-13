using W = System.Windows;
using WC = System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal sealed class NativeSavedHistoryWindow : NativeDialogWindow
{
    internal NativeSavedHistoryWindow(SessionHistoryItem item) : base("历史保存结果 · 原图缺失",1000,720)
    {
        if(item.OriginalPng.Length!=0)throw new ArgumentException("Use normal history preview when source exists",nameof(item));
        var grid=new WC.Grid();grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=new(300)});
        var image=new WC.Image{Stretch=System.Windows.Media.Stretch.Uniform};
        if(item.TranslatedImage is {Length:>0}){using var stream=new MemoryStream(item.TranslatedImage,false);using var decoded=Image.FromStream(stream,true,true);using var bitmap=new Bitmap(decoded);image.Source=WpfDrawing.Image(bitmap);}
        grid.Children.Add(image);var text=NativeDialogControls.Input(item.TranslationText??item.TranslationSummary??"",true,true);WC.Grid.SetColumn(text,1);grid.Children.Add(text);
        var root=new WC.DockPanel{Margin=new(16)};var notice=NativeDialogControls.Text("原图已缺失。这里保留当时的译图和文字；重新识别或翻译需要重新打开原图。");WC.DockPanel.SetDock(notice,WC.Dock.Top);root.Children.Add(notice);root.Children.Add(grid);Content=root;
    }
}

internal static class NativeToast
{
    internal static void Show(string message)
    {
        var dispatcher=W.Application.Current?.Dispatcher;if(dispatcher is null)return;
        if(!dispatcher.CheckAccess()){dispatcher.BeginInvoke(()=>Show(message));return;}
        var form=new NativeDialogWindow("Fusion",280,72){WindowStyle=W.WindowStyle.None,ResizeMode=W.ResizeMode.NoResize,ShowActivated=false,Topmost=true,WindowStartupLocation=W.WindowStartupLocation.Manual,Opacity=.94};
        var area=W.SystemParameters.WorkArea;form.Left=area.Right-form.Width-24;form.Top=area.Bottom-form.Height-24;
        form.Content=new NativeLocalizedTextBlock{Text=message,TextWrapping=W.TextWrapping.Wrap,VerticalAlignment=W.VerticalAlignment.Center,HorizontalAlignment=W.HorizontalAlignment.Center,Margin=new(14)};
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1400)};timer.Tick+=(_,_)=>{timer.Stop();form.Close();};form.Closed+=(_,_)=>timer.Stop();form.Show();timer.Start();
    }
}
