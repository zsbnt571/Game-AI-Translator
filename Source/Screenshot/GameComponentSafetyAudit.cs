using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static partial class GameComponentSafety
{
    internal sealed record AuditEntry(string Key,string Action,string Evidence,string Reason,bool WillChange);
    private static bool WasConnected(GameExitReport report)=>report.ComponentConnected||report.Timeline?.Any(e=>e?.Connected==true)==true;

    private static bool IndependentlyFailed(DateTime at,GameExitReport[] reports)
    {
        // A later successful session supersedes an older crash on the same build.
        if(reports.Any(r=>r.StartedUtc>at&&WasConnected(r)))return false;
        var session=reports.Where(r=>r.StartedUtc<=at&&at<=r.EndedUtc.AddSeconds(5)).MaxBy(r=>r.StartedUtc);
        return session is null||!WasConnected(session);
    }

    private static IEnumerable<GameExitReport> Reports(string folder,DateTime since)
    {
        if(!Directory.Exists(folder))yield break;
        foreach(string path in Directory.EnumerateFiles(folder,"*.json").OrderDescending())
        {
            if(path.EndsWith(".runtime-error.json",StringComparison.OrdinalIgnoreCase))continue;
            GameExitReport? report;
            try
            {
                var file=new FileInfo(path);
                if(file.LastWriteTimeUtc<since||file.Length>8_000_000||file.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                report=JsonSerializer.Deserialize<GameExitReport>(File.ReadAllText(path));
            }
            catch(Exception ex)when(ex is IOException or JsonException or UnauthorizedAccessException){continue;}
            if(report is not null&&report.GamePathHash==Path.GetFileName(folder)&&report.StartedUtc>=since&&report.EndedUtc>=report.StartedUtc)yield return report;
        }
    }

    private static readonly Regex StackModule=new(
        @"(?<![\w.-])(?:UE4SS(?:\.dll)?|Fusion(?:Rgss|Wolf|UnityEmbedded|YukarBridge)(?:\.dll|\.exe)?|Fusion\.UnityEmbedded|FusionYukar(?=\.)|zz_fusion_translation\.rpy|fusion_translation\.gd|\.fusion-(?:rpg-data|web-(?:renderer|main|start))\.js)(?![\w-]|\.(?:dll|exe)\w)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));

    // A module present in the load list is not a crash frame.
    internal static string? ComponentFrame(string text,bool stackOnly=false)
    {
        foreach(string raw in text.Split('\n'))
        {
            string line=raw.Trim();
            var frame=StackModule.Match(line);
            if(!frame.Success)continue;
            if(stackOnly)return frame.Value;
            if(line.Contains("loaded",StringComparison.OrdinalIgnoreCase)||line.Contains("loading",StringComparison.OrdinalIgnoreCase))continue;
            string after=line[(frame.Index+frame.Length)..].TrimStart();
            if(line.StartsWith("at ",StringComparison.OrdinalIgnoreCase)||line.StartsWith("File ",StringComparison.OrdinalIgnoreCase)
                ||after.StartsWith('!')||after.StartsWith("0x",StringComparison.OrdinalIgnoreCase)||after.StartsWith("+0x",StringComparison.OrdinalIgnoreCase)
                ||line.Contains("faulting module",StringComparison.OrdinalIgnoreCase))return frame.Value;
        }
        return null;
    }
    private static string? ReportComponent(GameExitReport report)
    {
        foreach(var error in report.RuntimeErrors??[])
            if(error?.Text is {} message&&error.AtUtc>=report.StartedUtc&&error.AtUtc<=report.EndedUtc&&ComponentFrame(message) is {} name)return name;
        if(report.Logs is {ValueKind:JsonValueKind.Array} logs)
            foreach(var log in logs.EnumerateArray())
                if(log.ValueKind==JsonValueKind.Object&&log.TryGetProperty("Text",out var text)&&text.ValueKind==JsonValueKind.String
                    &&text.GetString() is {} detail&&ComponentFrame(detail) is {} name
                    &&(detail.Contains("fatal",StringComparison.OrdinalIgnoreCase)||detail.Contains("exception",StringComparison.OrdinalIgnoreCase)
                    ||detail.Contains("traceback",StringComparison.OrdinalIgnoreCase)||detail.Contains("faulting module",StringComparison.OrdinalIgnoreCase)))
                    return name;
        return null;
    }

    private static bool SameLaunch(Cleanup ticket,GameExitReport report)=>
        ticket.ProcessStartedUtc is {} started&&ticket.ProcessId is {} pid
        &&report.GamePathHash==Key(ticket.Game.ExePath)
        &&report.Processes?.Any(p=>p?.InitialProcess==true&&p.Pid==pid&&p.StartedUtc==started)==true;

    internal static void ObserveExit(Cleanup ticket,GameExitReport report)
    {
        if(!SameLaunch(ticket,report))return;
        if(WasConnected(report)){Note(ticket,true,"");return;}
        if(report.Expected||report.Outcome!="nonzero-exit")return;
        var ue=ticket.Game.AdapterId=="unreal"?UnrealGameAdapter.Detect(ticket.Game.ExePath):null;
        string? evidence=ue is null?null:UnrealFatal(Path.Combine(ue.Project,"Saved","Crashes"),report.StartedUtc,true,
            at=>at<=report.EndedUtc.AddSeconds(5));
        if(evidence is null&&ReportComponent(report) is {} module)evidence="Crash stack · "+module;
        if(evidence is not null)Note(ticket,false,evidence);
    }

    // Called explicitly during installation. Inspect and every regular launch remain read-only.
    internal static AuditEntry ReviewCompatibility(GameInfo game,bool apply)
    {
        var s=Inspect(game);
        return Locked(s.Key,()=>
        {
            s=Inspect(game);
            var state=s.State;
            AuditEntry Entry(string action,string reason,bool change=false)=>new(s.Key,action,state.Evidence,reason,change);
            if(state.Evidence.Length==0)return Entry("clear","no-block");
            const string legacyPrefix="异常退出码 ";
            if(!state.Evidence.StartsWith(legacyPrefix,StringComparison.Ordinal)||
                !int.TryParse(state.Evidence.AsSpan(legacyPrefix.Length),NumberStyles.Integer,CultureInfo.InvariantCulture,out int code))
                return Entry("keep","crash-evidence");
            if(state.Lease.Length>0)return Entry("review","active-session");

            // Old receipts do not identify the exit report. Correlate by game, exit code and time.
            string file=StateFile(s.Key);
            DateTime recorded=File.GetLastWriteTimeUtc(file);
            var sessions=Reports(Path.Combine(GameCrashMonitor.ReportsRoot,Key(game.ExePath)),DateTime.MinValue).ToArray();
            var reports=sessions.Where(r=>r.ExitCode==code&&Math.Abs((r.EndedUtc-recorded).TotalMinutes)<=2).Take(2).ToArray();
            if(reports.Length>1)return Entry("review","overlapping-exit-reports");
            var report=reports.SingleOrDefault();
            bool connected=report is not null&&WasConnected(report);
            var ue=game.AdapterId=="unreal"?UnrealGameAdapter.Detect(game.ExePath):null;
            string? component=ue is null?null:UnrealFatal(Path.Combine(ue.Project,"Saved","Crashes"),
                File.GetLastWriteTimeUtc(ue.Runtime),true,at=>IndependentlyFailed(at,sessions));
            if(component is null&&!connected&&report is {Expected:false}&&ReportComponent(report) is {} module)
                component="Crash stack · "+module;
            if(component is not null)
            {
                if(apply)Save(s,state with{Evidence=component});
                return Entry("keep","component-stack: "+component,true);
            }
            // Only positive evidence can carry the old block into the new version. A lack
            // of connected events in an old timeline does not establish that startup failed.
            if(report is {Expected:false}&&!connected&&report.Timeline?.Any(e=>
                e?.Status?.Contains("游戏在翻译连接建立前已退出",StringComparison.Ordinal)==true)==true)
                return Entry("keep","observed-startup-exit");
            if(apply)Save(s,state with{Evidence="",Connected=connected});
            return Entry("withdraw",connected?"connected-in-same-session":report?.Expected==true?"requested-exit":"exit-code-alone",true);
        });
    }
}
