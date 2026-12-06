namespace ScreenshotTranslationUiTester;

internal static class DesktopActionErrors
{
    private static readonly Dictionary<(Type,string,string),Queue<long>> recent=[];
    internal static bool Repeated(Exception error,long now)
    {
        lock(recent)
        {
            foreach(var key in recent.Keys.ToArray())
            {
                var times=recent[key];
                while(times.TryPeek(out long time)&&now-time>10000)times.Dequeue();
                if(times.Count==0)recent.Remove(key);
            }
            var identity=(error.GetType(),error.Message,error.TargetSite?.ToString()??"");
            if(!recent.TryGetValue(identity,out var queue))recent.Add(identity,queue=new());
            queue.Enqueue(now);return queue.Count>=3;
        }
    }
    internal static bool Recoverable(Exception e)=>e is not (OutOfMemoryException or StackOverflowException or AccessViolationException);
    internal static void Report(Exception e)
    {
        Report(e, NativeToast.Show, ()=>
        {
            var app=System.Windows.Application.Current;
            if(app!=null)app.Dispatcher.BeginInvoke(new Action(()=>app.Shutdown(1)));
        });
    }
    internal static void Report(Exception e,Action<string> notify,Action exit)
    {
        if(e is OperationCanceledException)return;
        AppLog.Write("wpf-ui","Desktop action failed",e);
        if(Repeated(e,Environment.TickCount64)){exit();return;}
        notify(UiLanguage.Text("操作未完成，可继续使用 Fusion。详情见诊断日志。"));
    }
    internal static Task Run(Func<Task> action)=>Run(action,Report);
    internal static async Task Run(Func<Task> action,Action<Exception> report)
    {
        try{await action();}
        catch(Exception e) when(Recoverable(e)){report(e);}
    }
}
