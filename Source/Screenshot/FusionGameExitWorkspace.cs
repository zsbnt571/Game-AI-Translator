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
            var pending=session.PendingClose;
            if(pending is not null)
            {
                var identity=await Task.Run(()=>GameWindowClose.ConfirmIdentity(game.ExePath));
                if(ReferenceEquals(session.PendingClose,pending))
                {
                    session.PendingClose=null;
                    if(GameWindowClose.IsRepeat(pending.Process,identity))
                    {
                        if(!pending.Resumed())
                        {
                            await OfferGameForceExitAsync(game,session,pending.Process);
                            return;
                        }
                        _gameCrashMonitor?.ClearExpectedExit(game.ExePath);
                    }
                }
            }
            var result=await Task.Run(()=>GameWindowClose.Request(game.ExePath));
            if(result.Requested)
            {
                _gameCrashMonitor?.MarkExpectedExit(game.ExePath,"软件请求正常退出游戏");
                session.Feedback="请回到游戏保存进度并确认退出。如果游戏无响应，再点一次“退出游戏”可选择强制结束。";
                if(result.DeliveredTo is { } owner)
                {
                    var data=_scriptTranslationSessions.GetValueOrDefault(game.ExePath)??_dataSessions.GetValueOrDefault(game.ExePath)??_embeddedTranslationSessions.GetValueOrDefault(game.ExePath);
                    var progress=(data?.Connection as KiriLiveConnection)?.WatchPage(owner.Id);
                    var receipt=new GameWindowClose.CloseReceipt(owner,result.Window,progress);
                    session.PendingClose=receipt;
                    _=ObserveGameExitDialogAsync(game,session,receipt);
                }
                RenderGameSessionState();
                for(int attempt=0;attempt<5;attempt++)
                {
                    await Task.Delay(250,_desktopLifetime.Token);
                    state=await Task.Run(()=>_gameLaunchOperations.ProcessState(game));
                    if(state!=FusionGameProcessState.Stopped)continue;
                    session.Observe(state);session.Feedback="游戏已退出。";return;
                }
                // The native prompt or an in-game confirmation may wait as
                // long as the player needs. Elapsed time is not a rejection.
                return;
            }
            // No deliverable window. Still require a separate user action
            // and revalidate the exact process before offering to terminate.
            var candidate=await Task.Run(()=>GameWindowClose.ConfirmIdentity(game.ExePath));
            session.Feedback=candidate is null?"未确认唯一的游戏进程，未执行强制结束。":result.Message;
            session.PendingClose=candidate is null?null:new GameWindowClose.CloseReceipt(candidate,null);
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

    // A modal game dialog disables its owner. If that same window
    // resumes play, the next request is a new normal exit. Do not click
    // any part of the game or infer a rejection merely from elapsed time.
    private async Task ObserveGameExitDialogAsync(GameInfo game,GameWorkspaceSession session,GameWindowClose.CloseReceipt receipt)
    {
        var token=_desktopLifetime.Token;
        try
        {
            for(int probe=0;ReferenceEquals(session.PendingClose,receipt);probe++)
            {
                await Task.Delay(probe<6?75:probe>=10&&receipt.WatchingPage?1000:300,token);
                if(IsDisposed||!ReferenceEquals(session.PendingClose,receipt))return;
                if(receipt.Resumed())
                {
                    // A normal exit can briefly re-enable the parent during teardown.
                    await Task.Delay(900,token);
                    if(IsDisposed||!ReferenceEquals(session.PendingClose,receipt))return;
                    if(!receipt.Resumed())continue;
                    var identity=await Task.Run(()=>GameWindowClose.ConfirmIdentity(game.ExePath),token);
                    if(IsDisposed||!ReferenceEquals(session.PendingClose,receipt)||
                        !GameWindowClose.IsRepeat(receipt.Process,identity)||!receipt.Resumed())return;
                    session.PendingClose=null;
                    session.Feedback="";
                    _gameCrashMonitor?.ClearExpectedExit(game.ExePath);
                    RenderGameSessionState();
                    return;
                }
                if(!receipt.Observing || (probe>=10&&!receipt.SawDisabled&&!receipt.WatchingPage))return;
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex){AppLog.Write("game-exit-observe",SafeDiagnosticOutput.ExceptionSummary(ex));}
    }

    private async Task OfferGameForceExitAsync(GameInfo game,GameWorkspaceSession session,GameWindowClose.ProcessIdentity candidate)
    {
        bool confirmed=AppDialog.Show(this,"强制结束","游戏还在运行。强制结束会丢失未保存的进度。确定要结束这个游戏吗？",AppDialogKind.Confirmation)==DialogResult.Yes;
        if(!confirmed)
        {
            _gameCrashMonitor?.ClearExpectedExit(game.ExePath);
            session.Feedback="";
            return;
        }
        _gameCrashMonitor?.MarkExpectedExit(game.ExePath,"用户确认强制结束游戏");
        bool ended=await Task.Run(()=>GameWindowClose.EndConfirmed(game.ExePath,candidate,confirmed));
        if(!ended)_gameCrashMonitor?.ClearExpectedExit(game.ExePath);
        session.Feedback=ended?"已请求强制结束此游戏。":"未确认唯一的游戏进程，未执行强制结束。";
    }
}

internal static class GameWindowClose
{
    internal sealed record Result(bool Requested,string Message,ProcessIdentity? DeliveredTo=null,CoverTarget? Window=null);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    internal sealed class CloseReceipt(ProcessIdentity process,CoverTarget? window,Func<bool>? pageChanged=null)
    {
        internal ProcessIdentity Process {get;}=process;
        internal bool WatchingPage=>pageChanged!=null;
        internal bool SawDisabled {get;private set;}
        internal bool Observing {get;private set;}=window is not null && window.Window!=IntPtr.Zero &&
            IsRepeat(process,new(window.ProcessId,window.StartedUtcTicks,window.ExePath));
        internal bool Resumed()
        {
            if(!Observing||window is null)return false;
            bool enabled=IsWindowEnabled(window.Window);
            bool same=GetWindowThreadProcessId(window.Window,out uint pid)!=0&&pid==Process.Id;
            return Observe(same,enabled);
        }
        internal bool Observe(bool sameWindow,bool enabled)
        {
            if(!Observing||!sameWindow){Observing=false;return false;}
            if(!enabled)SawDisabled=true;
            return enabled&&(SawDisabled||pageChanged?.Invoke()==true);
        }
    }
    internal static bool IsRepeat(ProcessIdentity? pending,ProcessIdentity? current) =>
        pending is not null&&current is not null&&pending.Started>0&&pending.Id>0&&!string.IsNullOrWhiteSpace(pending.Executable)&&
        pending.Id==current.Id&&pending.Started==current.Started&&
        StringComparer.OrdinalIgnoreCase.Equals(pending.Executable,current.Executable);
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
        target=>GameLibraryWindowIdentity.Matches(target,forControl:true)&&IsWindowEnabled(target.Window),
        target=>NativeMethods.PostMessage(target.Window,0x10,IntPtr.Zero,IntPtr.Zero));

    internal static Result Request(string exe,Func<string,CoverTarget?> find,Func<CoverTarget,bool> matches,Func<CoverTarget,bool> close)
    {
        var target=find(exe);
        // Revalidate HWND, executable path, PID and process creation time after
        // discovery, immediately before the normal close message is sent.
        if(target is null||!matches(target))return new(false,"无法确认此游戏窗口，请返回游戏正常退出。");
        return close(target)?new(true,"",new(target.ProcessId,target.StartedUtcTicks,target.ExePath),target):new(false,"游戏未接收退出请求，请返回游戏正常退出。");
    }
}
