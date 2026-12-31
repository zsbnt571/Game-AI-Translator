using System.IO.Compression;
using System.Text;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private GameCrashMonitor? _gameCrashMonitor;
    private GameCrashMonitor CrashMonitor=>_gameCrashMonitor??=new((game,start,end)=>GameDiagnosticLogs.Collect(game,start,end))
    {RuntimeEnded=RefreshAfterGameExit};

    private void RefreshAfterGameExit(string path)
    {
        if(IsDisposed||Disposing)return;
        BeginInvoke(new Action(()=>
        {
            if(IsDisposed||Disposing||_gameCrashMonitor?.IsTracking(path)!=false)return;
            // The game can wait in its own confirmation dialog long after the
            // short close poll ends. Re-inspect its real state, never mark a
            // newer launch stopped or infer exit from a disconnected provider.
            if(SameGame(path,_selectedGame?.ExePath))
            {
                _gameQueryEpoch++;
                _gameForceQuery=true;
                RefreshGameState();
            }
            else _=RefreshOtherGameSessionsAsync();
        }));
    }
    internal static byte[] LocalizedGameDiagnosticReport(byte[] json)
    {
        var snapshot=System.Text.Json.JsonSerializer.Deserialize<GameExitReport>(json)??throw new IOException("诊断报告缺失或超过读取限制。");
        return Encoding.UTF8.GetBytes(GameCrashMonitor.Markdown(snapshot,localized:true));
    }

    private void TrackGameDiagnostics(GameInfo game,int pid)
    {
        // UI test launch providers return synthetic PIDs. Monitoring those must
        // not attach to an unrelated real process during an offline test.
        if(_gameLaunchOperations is not DesktopGameLaunchOperations)return;
        try{CrashMonitor.Track(game,pid,_gameSessions.Get(game).LaunchMode);UpdateGameDiagnosticSnapshots();}
        catch(Exception ex){AppLog.Write("game-diagnostics",SafeDiagnosticOutput.ExceptionSummary(ex));}
    }

    private void UpdateGameDiagnosticSnapshots()
    {
        if(_gameCrashMonitor is null||IsDisposed||Disposing)return;
        foreach(var session in _gameSessions.Snapshot())
        {
            var path=session.Game.ExePath;
            if(!_gameCrashMonitor.IsTracking(path))continue;
            try
            {
                var data=_scriptTranslationSessions.GetValueOrDefault(path)??_dataSessions.GetValueOrDefault(path)??_embeddedTranslationSessions.GetValueOrDefault(path);
                bool screen=_manualScreenSessions.GetValueOrDefault(path)?.Data.Translation?.Enabled==true;
                bool connected=data?.Connection.Connected==true,enabled=data?.Translation?.Enabled==true;
                // Controlled facts only: no API configuration, arbitrary error
                // bodies, game dialogue, cache contents or request arguments.
                string status=$"接入={(connected?"已连接":"未连接或无此通道")}；翻译={(enabled?"开启":"关闭")}；屏幕兜底={(screen?"是":"否")}；失败待重试={data?.Translation?.FailedCount??0}；操作进行中={(session.Busy?"是":"否")}；存在接入限制={(session.TranslationBlockedReason.Length>0?"是":"否")}";
                _gameCrashMonitor.Update(path,new(session.TranslationRequested||enabled||screen||session.LaunchMode==GameLaunchMode.Translation,connected,status));
            }
            catch(Exception ex){AppLog.Write("game-diagnostics",SafeDiagnosticOutput.ExceptionSummary(ex));}
        }
        RenderGameDiagnosticState();
    }

    private void RenderGameDiagnosticState()
    {
RenderNativeGameDiagnosticState();NotifyNativeGameDetailChanged();    }

    private void OpenGameDiagnosticsFolder(bool all=false)
    {
        try
        {
            var path=all?GameCrashMonitor.ReportsRoot:_selectedGame is {} game?CrashMonitor.GetReportsDirectory(game.ExePath):GameCrashMonitor.ReportsRoot;
            Directory.CreateDirectory(path);OpenFolder(path);
        }
        catch(Exception ex){ShowFusionError(ex);}
    }

    private async void ShowGameDiagnosticReport()
    {
        if(_selectedGame is not {} game)return;
        try
        {
            var report=CrashMonitor.Latest(game.ExePath);
            if(report is null){DesktopStatus="还没有此游戏的退出报告。请从本软件启动游戏，退出后会自动保存。";return;}
            string reportRoot=CrashMonitor.GetReportsDirectory(game.ExePath);
            static byte[] ReadReport(string path,string root)
            {
                string full=Path.GetFullPath(path),prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new IOException("报告路径不属于此游戏。");
                for(string? current=full;current is not null;current=Path.GetDirectoryName(current))
                    if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new IOException("报告路径包含链接，不能读取。");
                var file=new FileInfo(full);if(!file.Exists||file.Length>2*1024*1024||(file.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("诊断报告缺失或超过读取限制。");
                return File.ReadAllBytes(full);
            }
            (byte[] Text,byte[] Json) ReadContents()
            {
                var latest=CrashMonitor.Latest(game.ExePath);
                if(latest?.SessionId==report.SessionId)report=latest;
                var json=report.ReportSaveFailed
                    ?System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(report,new System.Text.Json.JsonSerializerOptions{WriteIndented=true})
                    :ReadReport(report.JsonPath,reportRoot);
                // Render old reports in the selected UI language. Retain the
                // stored facts and raw engine messages for the exported JSON.
                return (LocalizedGameDiagnosticReport(json),json);
            }
            var contents=await Task.Run(ReadContents);
            if(IsDisposed)return;
            {
                using var native=new NativeDiagnosticDialog(game.Name+" · 游戏退出诊断",contents,()=>Task.Run(ReadContents),"game-exit-report.md","diagnostic.json","Fusion-game-exit",localizeText:LocalizedGameDiagnosticReport);native.ShowDialog(this);return;
            }
        }
        catch(Exception ex){if(!IsDisposed)ShowFusionError(ex);}
    }
}
