using System.Windows.Threading;
using W = System.Windows;
using WC = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

// Only an initial conversion of an existing library can show this window.
// It doesn't take focus or require confirmation. App startup waits for the
// same verified copy whether the user keeps the progress window open or not.
internal static class WpfGameFolderProgress
{
    internal static void Load()
    {
        var root=AppDataPaths.Root;
        if(File.Exists(Path.Combine(root,"library","game-folders.json"))||
           !File.Exists(Path.Combine(root,"recent-games-v1","games.json")))
        {
            FusionGameFolders.Start();
            return;
        }
        int files=0;
        long bytes=0;
        var copy=Task.Run(()=>FusionGameFolders.Start((count,size)=>
        {
            Volatile.Write(ref bytes,size);
            Volatile.Write(ref files,count);
        }));
        if(!((IAsyncResult)copy).AsyncWaitHandle.WaitOne(1200))
        {
            try { Show(copy,()=> (Volatile.Read(ref files),Volatile.Read(ref bytes))); }
            catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            { AppLog.Write("game-folders","Progress display unavailable",ex); }
        }
        copy.GetAwaiter().GetResult();
    }

    private static void Show(Task work,Func<(int Files,long Bytes)> progress)
    {
        if(work.IsCompleted)return;
        var body=new WC.StackPanel { Margin=new W.Thickness(24,18,24,22) };
        body.Children.Add(new WC.TextBlock
        {
            Text=UiLanguage.Text("正在整理游戏资料"),FontSize=19,FontWeight=W.FontWeights.SemiBold,
            TextWrapping=W.TextWrapping.Wrap
        });
        body.Children.Add(new WC.ProgressBar
        {
            IsIndeterminate=true,Height=5,Margin=new W.Thickness(0,16,0,14)
        });
        var status=new WC.TextBlock { FontSize=14,TextWrapping=W.TextWrapping.Wrap };
        body.Children.Add(status);
        body.Children.Add(new WC.TextBlock
        {
            Text=UiLanguage.Text("原文件会保留。校验完成后将自动进入游戏库。"),
            FontSize=13,TextWrapping=W.TextWrapping.Wrap,Margin=new W.Thickness(0,8,0,0)
        });
        var window=new W.Window
        {
            Title=BuildIdentity.ProductName,Content=body,Width=468,ShowActivated=false,
            WindowStartupLocation=W.WindowStartupLocation.CenterScreen,
            SizeToContent=W.SizeToContent.Height,ResizeMode=W.ResizeMode.CanMinimize
        };
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(180) };
        void Refresh()
        {
            if(work.IsCompleted){frame.Continue=false;return;}
            var (files,bytes)=progress();
            status.Text=UiLanguage.Text("已校验文件")+"  "+files.ToString("N0")+"    ·    "+
                (bytes/1048576d).ToString("N1")+" MiB";
        }
        timer.Tick+=(_,_)=>Refresh();
        window.Closed+=(_,_)=>frame.Continue=false;
        try
        {
            Refresh();
            if(!work.IsCompleted){window.Show();timer.Start();Dispatcher.PushFrame(frame);}
        }
        finally
        {
            timer.Stop();
            if(window.IsVisible)window.Close();
        }
    }
}
