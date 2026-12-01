using System.ComponentModel;
using System.Diagnostics;

namespace ScreenshotTranslationUiTester;

internal sealed class GameComponentObservation
{
    private readonly GameComponentSafety.Cleanup ticket;
    private readonly DateTime started=DateTime.UtcNow;
    private readonly string[] runtimes,logDirs,specialLogs;
    private readonly string? crashDir;
    private readonly Dictionary<string,long> cursors=new(StringComparer.OrdinalIgnoreCase);
    private DateTime? stuckSince;
    internal GameComponentObservation(GameComponentSafety.Cleanup ticket)
    {
        this.ticket=ticket;
        runtimes=GameRuntimeExecutables.Resolve(ticket.Game.ExePath);
        var ue=ticket.Game.AdapterId=="unreal"?UnrealGameAdapter.Detect(ticket.Game.ExePath):null;
        string root=Path.GetDirectoryName(ticket.Game.ExePath)!;
        crashDir=ue is null?null:Path.Combine(ue.Project,"Saved","Crashes");
        logDirs=ue is null?[root,Path.Combine(root,"logs")]:[Path.Combine(ue.Project,"Saved","Logs")];
        specialLogs=ticket.Game.AdapterId switch
        {
            "renpy"=>[Path.Combine(root,"traceback.txt"),Path.Combine(root,"log.txt")],
            "unity-mono" or "unity-il2cpp"=>[Path.Combine(root,"BepInEx","LogOutput.log"),Path.Combine(root,"output_log.txt"),
                Path.Combine(root,".fusion-native-runtime","runtime.log")],
            _=>[]
        };
        ReadLogTail(baseline:true);
    }
    internal void Authenticated()=>GameComponentSafety.Note(ticket,true,"");
    internal const string Unresponsive="游戏窗口连续无响应";
    internal const string StuckHint="游戏窗口未响应。可以继续等待，或点击“退出游戏”。";
    internal static bool IsCrash(string? evidence)=>evidence is not null&&evidence!=Unresponsive;
    internal static string? Failure(string? report,string? log,string? title,bool unresponsive,TimeSpan duration)
    {
        if(report is not null)return report;
        if(log is not null)return log;
        if(!string.IsNullOrEmpty(title)&&new[]{"fatal error","has crashed","已崩溃","已崩潰"}.Any(t=>title.Contains(t,StringComparison.OrdinalIgnoreCase)))
            return "游戏崩溃窗口 · "+title;
        if(unresponsive&&duration>=TimeSpan.FromSeconds(6))return Unresponsive;
        return null;
    }
    internal string? Poll()
    {
        string? report=GameComponentSafety.UnrealFatal(crashDir,started,false);
        string? log=ReadLogTail(false),title=null;
        bool stuck=false;
        foreach(string name in runtimes.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach(var p in Process.GetProcessesByName(name))using(p)
            try
            {
                if(p.StartTime.ToUniversalTime()<started.AddSeconds(-2)||p.MainWindowHandle==IntPtr.Zero
                    ||!runtimes.Contains(p.MainModule?.FileName,StringComparer.OrdinalIgnoreCase))continue;
                var window=p.MainWindowTitle;
                if(Failure(null,null,window,false,TimeSpan.Zero) is not null)title=window;
                stuck|=!p.Responding;
            }
            catch(Exception e)when(e is Win32Exception or InvalidOperationException or NotSupportedException){}
        if(stuck)stuckSince??=DateTime.UtcNow;else stuckSince=null;
        return Failure(report,log,title,stuck,DateTime.UtcNow-(stuckSince??DateTime.UtcNow));
    }
    private string? ReadLogTail(bool baseline)
    {
        try
        {
                var files=logDirs.Where(Directory.Exists).SelectMany(dir=>new DirectoryInfo(dir).EnumerateFiles("*.log")
                    .OrderByDescending(f=>f.LastWriteTimeUtc).Take(8))
                    .Concat(specialLogs.Where(File.Exists).Select(p=>new FileInfo(p)));
                foreach(var f in files)
                {
                    long length=f.Length;
                    if(baseline){cursors[f.FullName]=length;continue;}
                    if(!cursors.TryGetValue(f.FullName,out long pos)&&f.LastWriteTimeUtc<started)continue;
                    if(length==pos)continue;
                    using var stream=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    stream.Position=Math.Max(length<pos?0:pos,length-65536);
                    using var reader=new StreamReader(stream);
                    var tail=reader.ReadToEnd();
                    cursors[f.FullName]=stream.Position;
                    if(tail.Contains("Fatal error:",StringComparison.OrdinalIgnoreCase)||tail.Contains("Unhandled Exception:",StringComparison.OrdinalIgnoreCase)
                        ||f.Name=="traceback.txt"&&tail.Contains("an uncaught exception occurred",StringComparison.OrdinalIgnoreCase))
                        return f.Name+" · fatal error"+(GameComponentSafety.ComponentFrame(tail) is {} module?" · "+module:"");
                }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        return null;
    }
    internal async Task WatchConnectedAsync(CancellationToken stop,Action<string> report)
    {
        bool reportedHang=false;
        try
        {
            while(!stop.IsCancellationRequested&&GameComponentSafety.Inspect(ticket.Game).State.Lease==ticket.Lease)
            {
                await Task.Delay(1000,stop).ConfigureAwait(false);
                if(FusionAdapterInstaller.ProcessState(ticket.Game)!=FusionGameProcessState.Running)continue;
                var evidence=Poll();
                if(!IsCrash(evidence))
                {
                    if(evidence==Unresponsive&&!reportedHang)report(StuckHint);
                    reportedHang=evidence==Unresponsive;continue;
                }
                // The bridge already authenticated. Keep this fault in exit diagnostics.
                return;
            }
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception e){AppLog.Write("component-recovery",e.GetType().Name);}
    }
}
internal sealed class ComponentCrashException(string evidence):IOException(UiLanguage.Text("游戏崩溃了，可能是翻译组件引起的。游戏退出后会自动恢复原文件。")+" "+evidence)
{internal string Evidence {get;}=evidence;}

public sealed partial class MainForm
{
    private async Task<GameComponentSafety.Cleanup?> PrepareGameComponent(GameInfo game,string action,Action install)
    {
        var state=await Task.Run(()=>GameComponentSafety.Inspect(game));
        if(action=="install"&&state.State.Evidence.Length>0)
        {
            if(AppDialog.Show(this,GameComponentSafety.RetryLabel,"上次使用组件时游戏出现异常。确认后只允许下次启动重试一次。",AppDialogKind.Confirmation)==DialogResult.Yes)
            {await Task.Run(()=>GameComponentSafety.AllowRetry(game));_gameSessions.Get(game).Feedback="已允许下次启动重试一次。";}
            return null;
        }
        if(action=="install")
        {
            _gameSessions.Get(game).Feedback="翻译组件将在从 Fusion 启动游戏时准备。";
            return null;
        }
        return await Task.Run(()=>GameComponentSafety.Install(game,install));
    }
    private void ObserveConnectedComponent(GameComponentSafety.Cleanup ticket,GameComponentObservation observation)
    {
        GameComponentSafety.Note(ticket,true,"");
        _=Task.Run(()=>observation.WatchConnectedAsync(_desktopLifetime.Token,message=>
        {
            if(!IsDisposed&&!Disposing)BeginInvoke(new Action(()=>{_gameSessions.Get(ticket.Game).Feedback=message;RenderGameSessionState();}));
        }));
    }
    private async Task RecoverGameComponent(GameComponentSafety.Cleanup? ticket,Exception error,bool launched)
    {
        if(ticket is null)return;
        try
        {
            bool requested=_gameCrashMonitor?.RequestedExit(ticket.Game.ExePath)==true;
            await Task.Run(()=>GameComponentSafety.RecordStartupFailure(ticket,error,requested,launched));
            if(!launched||error is ComponentCrashException or EmbeddedLaunchExitedException)
                await Task.Run(()=>GameComponentSafety.Restore(ticket));
        }
        catch(Exception e){AppLog.Write("component-recovery","restore pending · "+SafeDiagnosticOutput.ExceptionSummary(e));}
    }
}
