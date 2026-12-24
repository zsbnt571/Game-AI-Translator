namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private readonly HashSet<string> _exitRequests=new(StringComparer.OrdinalIgnoreCase);
    private async Task RequestGameExitAsync(GameInfo game)
    {
        var session=_gameSessions.Get(game);
        if(!_exitRequests.Add(game.ExePath))return;
        try
        {
            var state=await Task.Run(()=>_gameLaunchOperations.ProcessState(game));
            if(state==FusionGameProcessState.Stopped){session.Observe(state);session.Feedback="游戏已退出。";return;}
            // A close request uses only a verified window belonging to this game.
            // It never creates a bridge, reads game memory, or terminates a process.
            var result=await Task.Run(()=>GameWindowClose.Request(game.ExePath));
            if(result.Requested)
            {
                _gameCrashMonitor?.MarkExpectedExit(game.ExePath,"软件请求正常退出游戏");
                session.Feedback="已发送退出请求，请返回游戏确认退出并保存进度。";
                RenderGameSessionState();
                for(int attempt=0;attempt<5;attempt++)
                {
                    await Task.Delay(250,_desktopLifetime.Token);
                    state=await Task.Run(()=>_gameLaunchOperations.ProcessState(game));
                    if(state!=FusionGameProcessState.Stopped)continue;
                    session.Observe(state);session.Feedback="游戏已退出。";return;
                }
            }
            var candidate=await Task.Run(()=>GameWindowClose.ConfirmIdentity(game.ExePath));
            if(candidate is null){session.Feedback="未确认唯一的游戏进程，未执行强制结束。";return;}
            bool confirmed=AppDialog.Show(this,"强制结束","游戏还在运行。强制结束会丢失未保存的进度。确定要结束这个游戏吗？",AppDialogKind.Confirmation)==DialogResult.Yes;
            if(!confirmed)return;
            _gameCrashMonitor?.MarkExpectedExit(game.ExePath,"用户确认强制结束游戏");
            bool ended=await Task.Run(()=>GameWindowClose.EndConfirmed(game.ExePath,candidate,confirmed));
            if(!ended)_gameCrashMonitor?.ClearExpectedExit(game.ExePath);
            session.Feedback=ended?"已请求强制结束此游戏。":"未确认唯一的游戏进程，未执行强制结束。";
        }
        catch(OperationCanceledException) when(_desktopLifetime.IsCancellationRequested){}
        catch(Exception ex)
        {
            AppLog.Write("game-exit",SafeDiagnosticOutput.ExceptionSummary(ex));
            session.Feedback="暂时无法请求退出，请返回游戏保存进度后正常退出。";
        }
        finally
        {
            _exitRequests.Remove(game.ExePath);
            if(!IsDisposed)RenderGameSessionState();
        }
    }
}

internal static class GameWindowClose
{
    internal sealed record Result(bool Requested,string Message);
    internal sealed record ProcessIdentity(int Id,long Started,string Executable);
    internal static ProcessIdentity? ConfirmIdentity(string exe)
    {
        var paths=GameRuntimeExecutables.Resolve(exe);
        var found=new List<ProcessIdentity>();
        foreach(string? name in paths.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach(var process in System.Diagnostics.Process.GetProcessesByName(name))using(process)
            try
            {
                var image=process.MainModule?.FileName;
                if(image is not null&&paths.Contains(image,StringComparer.OrdinalIgnoreCase))
                    found.Add(new(process.Id,process.StartTime.ToUniversalTime().Ticks,image));
            }
            catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
        if(found.Count==1)return found[0];
        // Some launchers stay alive beside one actual runtime. Only that verified runtime is offered.
        var children=found.Where(p=>!p.Executable.Equals(exe,StringComparison.OrdinalIgnoreCase)).ToArray();
        return children.Length==1?children[0]:null;
    }
    internal static bool EndConfirmed(string exe,ProcessIdentity selected,bool confirmed)
    {
        return EndConfirmed(confirmed,()=>ConfirmIdentity(exe)==selected,()=>EndSelected(selected));
    }
    internal static bool EndConfirmed(bool confirmed,Func<bool> matches,Func<bool> end)
        =>confirmed&&matches()&&end();
    private static bool EndSelected(ProcessIdentity selected)
    {
        try
        {
            using var process=System.Diagnostics.Process.GetProcessById(selected.Id);
            if(process.StartTime.ToUniversalTime().Ticks!=selected.Started||
                !StringComparer.OrdinalIgnoreCase.Equals(process.MainModule?.FileName,selected.Executable))return false;
            process.Kill(entireProcessTree:false);
            return true;
        }
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException){return false;}
    }
    internal static Result Request(string exe)=>Request(exe,
        path=>GameLibraryWindowIdentity.Find(path,forControl:true,requireSingleProcess:true).Target,
        target=>GameLibraryWindowIdentity.Matches(target,forControl:true),
        target=>NativeMethods.PostMessage(target.Window,0x10,IntPtr.Zero,IntPtr.Zero));

    internal static Result Request(string exe,Func<string,CoverTarget?> find,Func<CoverTarget,bool> matches,Func<CoverTarget,bool> close)
    {
        var target=find(exe);
        // Revalidate HWND, executable path, PID and process creation time after
        // discovery, immediately before the normal close message is sent.
        if(target is null||!matches(target))return new(false,"无法确认此游戏窗口，请返回游戏正常退出。");
        return close(target)?new(true,""):new(false,"游戏未接收退出请求，请返回游戏正常退出。");
    }
}
