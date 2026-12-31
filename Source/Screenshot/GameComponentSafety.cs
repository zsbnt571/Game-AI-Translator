using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace ScreenshotTranslationUiTester;

// A successful authenticated connection belongs to one executable build. An installation
// receipt, an offline catalog, and a launcher returning zero are not connection evidence.
internal static partial class GameComponentSafety
{
    internal const string RetryLabel="重试翻译组件";
    internal const string BlockedHint="此版本的游戏使用翻译组件时出过错。可用截图翻译，或手动重试翻译组件。";
    internal sealed record Record(string Build,bool Connected,string Evidence,string Lease="",bool Retry=false,bool ObservedSession=false,string Retired="",bool Borrowed=false);
    internal sealed record Cleanup(GameInfo Game,string Lease,string Key,DateTime Started)
    {
        public byte[]? ComponentSnapshot {get;init;}
        public int? ProcessId {get;init;}
        public DateTime? ProcessStartedUtc {get;init;}
    }
    internal sealed record Status(string Key,string Build,Record State);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(long Stamp,Record Record)> history=new();
    internal static string Key(string exe)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant())));
    private static string Folder=>Path.Combine(AppDataPaths.Root,"diagnostics","component-safety");
    private static string StateFile(string key)=>Path.Combine(Folder,key+".json");
    internal static Status Inspect(GameInfo game)
    {
        var ue=game.AdapterId=="unreal"?UnrealGameAdapter.Detect(game.ExePath):null;
        var image=new FileInfo(ue?.Runtime??game.ExePath);
        string key=Key(image.FullName);
        string build=game.AdapterId+"|"+(image.Exists?image.Length:0)+"|"+image.LastWriteTimeUtc.Ticks;
        var file=StateFile(key);
        bool unreadableReceipt=false;
        if(File.Exists(file))
        {
            try
            {
                var saved=JsonSerializer.Deserialize<Record>(File.ReadAllText(file));
                if(saved?.Build==build && saved.Evidence is not null && saved.Lease is not null)return new(key,build,saved);
                unreadableReceipt=saved?.Build is null || saved.Evidence is null || saved.Lease is null;
            }
            catch(Exception error)when(error is IOException or JsonException or UnauthorizedAccessException)
            {
                // A damaged receipt must not prevent a bare launch. Check the game's
                // independent crash evidence below before considering a component.
                unreadableReceipt=true;
            }
        }
        string reports=Path.Combine(GameCrashMonitor.ReportsRoot,Key(game.ExePath));
        string? crashes=ue is null?null:Path.Combine(ue.Project,"Saved","Crashes");
        long stamp=Math.Max(Directory.GetLastWriteTimeUtc(reports).Ticks,crashes is null?0:Directory.GetLastWriteTimeUtc(crashes).Ticks);
        var h=history.AddOrUpdate(key+build,_=>(stamp,Prior()),(_,old)=>old.Stamp==stamp?old:(stamp,Prior()));
        return new(key,build,unreadableReceipt ? h.Record with{Connected=false} : h.Record);

        Record Prior()
        {
            var sessions=Reports(reports,image.LastWriteTimeUtc).ToArray();
            string? evidence=UnrealFatal(crashes,image.LastWriteTimeUtc,true,
                at=>IndependentlyFailed(at,sessions));
            if(evidence is not null)return new(build,false,evidence);
            if(sessions.Any(WasConnected))return new(build,true,"");
            return new(build,false,"");
        }
    }
    internal static bool MayPreload(Record state)=>state.Connected&&state.Evidence.Length==0;
    internal static bool MayInstall(Record state)=>state.Evidence.Length==0||state.Retry;
    internal static string? UnrealFatal(string? folder,DateTime since,bool requireComponent,Func<DateTime,bool>? include=null)
    {
        if(folder is null||!Directory.Exists(folder))return null;
        try
        {
            foreach(var dir in new DirectoryInfo(folder).EnumerateDirectories().OrderByDescending(d=>d.LastWriteTimeUtc).Take(16))
            {
                var f=new FileInfo(Path.Combine(dir.FullName,"CrashContext.runtime-xml"));
                if(!f.Exists||f.LastWriteTimeUtc<since||f.Length>8_000_000||include?.Invoke(f.LastWriteTimeUtc)==false)continue;
                try
                {
                    using var input=f.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    var p=XDocument.Load(input).Root?.Element("RuntimeProperties");
                    string reason=(string?)p?.Element("ErrorMessage")??"";
                    string type=(string?)p?.Element("CrashType")??"";
                    if(type.Equals("Ensure",StringComparison.OrdinalIgnoreCase)||reason.StartsWith("Ensure condition",StringComparison.OrdinalIgnoreCase))continue;
                    if(!type.Equals("Crash",StringComparison.OrdinalIgnoreCase)&&!type.Equals("Assert",StringComparison.OrdinalIgnoreCase)&&!reason.Contains("Fatal error",StringComparison.OrdinalIgnoreCase))continue;
                    var stack=string.Join("\n",new[]{"PCallStack","CallStack","PortableCallStack"}.Select(n=>(string?)p?.Element(n)));
                    var module=ComponentFrame(stack,true);
                    if(requireComponent&&module is null)continue;
                    return "CrashContext.runtime-xml · "+((string?)p?.Element("BuildConfiguration")??"")+" · "+type+(module is null?"":" · "+module);
                }
                catch(Exception ex)when(ex is IOException or System.Xml.XmlException or UnauthorizedAccessException){}
            }
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        return null;
    }
    private static T Locked<T>(string key,Func<T> action)
    {
        using var mutex=new Mutex(false,@"Local\FusionR1.ComponentRecovery."+key);bool acquired=false;
        try
        {
            try{acquired=mutex.WaitOne(TimeSpan.FromSeconds(10));}catch(AbandonedMutexException){acquired=true;}
            if(!acquired)throw new IOException("游戏组件正在恢复，请稍后重试。");
            return action();
        }
        finally{if(acquired)mutex.ReleaseMutex();}
    }
    internal static void PruneSessionGroup(string key,string exe)
    {
        Locked(key,()=>
        {
            string? active=null;
            string path=StateFile(key);
            if(File.Exists(path))active=JsonSerializer.Deserialize<Record>(File.ReadAllText(path))?.Lease;
            BorrowedGameComponents.Prune(exe,active);
            return true;
        });
    }
    private static void Save(Status s,Record record){Directory.CreateDirectory(Folder);PortableDataStorage.WriteJson(StateFile(s.Key),record);}
    internal static void AllowRetry(GameInfo game)
    {
        var s=Inspect(game);
        Locked(s.Key,()=>{s=Inspect(game);Save(s,s.State with{Retry=true});return true;});
    }
    internal static Cleanup Install(GameInfo game,Action install)
    {
        var s=Inspect(game);
        return Locked(s.Key,()=>
        {
            s=Inspect(game);
            if(!MayInstall(s.State))throw new IOException(UiLanguage.Text(BlockedHint)+" "+s.State.Evidence);
            // An upgrade owns its own rollback. Generic cleanup after a
            // failed upgrade would uninstall the successfully restored copy.
            bool prior=game.AdapterId switch
            {
                "wolf"=>WolfGameAdapter.HasRecord(game.ExePath)||WolfGameAdapter.HasTransferred(game.ExePath),
                "defold"=>DefoldGameAdapter.HasRecord(game.ExePath)||DefoldGameAdapter.HasTransferred(game.ExePath),
                "rgss"=>RgssGameAdapter.HasRecord(game.ExePath)||RgssGameAdapter.HasTransferred(game.ExePath),
                "gamemaker"=>GameMakerGameAdapter.HasRecord(game.ExePath)||GameMakerGameAdapter.HasTransferred(game.ExePath),
                "unreal"=>UnrealGameAdapter.HasTransferred(game.ExePath),
                "web-construct" or "web-construct2" or "web-gdevelop"=>WebGameAdapter.CanUpgrade(game.ExePath),
                "visionaire"=>VisionaireGameAdapter184.HasRecord(game.ExePath)||VisionaireGameAdapter184.HasTransferred(game.ExePath),
                _=>false
            };
            string lease=Guid.NewGuid().ToString("N");
            BorrowedGameComponents.Prune(game.ExePath,null);
            var borrowed=BorrowedGameComponents.Prepare(game,lease);
            Save(s,s.State with{Lease=lease,Retry=false,ObservedSession=false,Retired="",Borrowed=borrowed!=null});
            var ticket=new Cleanup(game,lease,s.Key,DateTime.UtcNow);
            try
            {
                if(borrowed==null)install();
                else ticket=ticket with{ComponentSnapshot=borrowed.RunInstall(install)};
            }
            catch{borrowed?.FailedInstall();try{if(prior||borrowed!=null)Save(s,s.State with{Retry=false});else Restore(ticket);}catch(Exception err){AppLog.Write("component-recovery",err.GetType().Name);}throw;}
            return ticket;
        });
    }
    internal static void Note(Cleanup ticket,bool connected,string evidence)
    {
        Locked(ticket.Key,()=>
        {
            var s=Inspect(ticket.Game);
            // The cleanup worker may restore the files before the UI thread observes the handshake.
            // Only the same lease (active or just retired) can update this session's result.
            if(s.State.Lease!=ticket.Lease && !(s.State.Lease.Length==0&&s.State.Retired==ticket.Lease))return false;
            if(!connected&&s.State.ObservedSession&&s.State.Connected)return false;
            var next=s.State with{Connected=connected,Evidence=connected?"":evidence,ObservedSession=true};
            if(next!=s.State)Save(s,next);
            return true;
        });
    }
    internal static void RecordStartupFailure(Cleanup ticket,Exception error,bool requested,bool launched)
    {
        if(!launched)return;
        if(!requested&&error is ComponentCrashException crash)Note(ticket,false,crash.Evidence);
        else if(!requested&&error is EmbeddedLaunchExitedException{Code:not 0} exit)
            Note(ticket,false,exit.Message);
        else ForgetUnconfirmed(ticket);
    }
    internal static void ForgetUnconfirmed(Cleanup ticket)
    {
        Locked(ticket.Key,()=>
        {
            var s=Inspect(ticket.Game);
            if(s.State.Lease==ticket.Lease&&!s.State.ObservedSession&&s.State.Connected)
                Save(s,s.State with{Connected=false});
            return true;
        });
    }
    internal static void PrepareBare(GameInfo game,Action restore)
    {
        var s=Inspect(game);
        Locked(s.Key,()=>
        {
            restore();
            s=Inspect(game);
            if(s.State.Lease.Length>0)Save(s,s.State with{Lease=""});
            AppLog.Write("component-recovery","ordinary/manual restoration "+s.Key);
            return true;
        });
    }
    internal static bool Restore(Cleanup ticket)=>RestoreWhenStopped(ticket,
        ()=>FusionAdapterInstaller.ProcessState(ticket.Game)==FusionGameProcessState.Stopped,
        ()=>RestoreOwned(ticket.Game));
    private static void RestoreOwned(GameInfo game)
    {
        if(ScenarioFilePatch.HasRecord(game))ScenarioFilePatch.Restore(game);
        else if(game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz")RpgMakerDataAdapter.Restore(game.ExePath);
        else if(game.AdapterId=="renpy")RenpyGameAdapter.Restore(game.ExePath);
        else if(EmbeddedGameAdapters.Handles(game))EmbeddedGameAdapters.Restore(game);
        else new FusionAdapterInstaller().Restore(game);
    }
    internal static bool RestoreWhenStopped(Cleanup ticket,Func<bool> stopped,Action restore)
    {
        return Locked(ticket.Key,()=>
        {
            var s=Inspect(ticket.Game);
            if(s.State.Lease!=ticket.Lease)return true;
            if(!stopped())return false;
            if(s.State.Borrowed||ticket.ComponentSnapshot!=null)BorrowedGameComponents.Read(ticket).Return(restore,stopped);
            else restore();
            Save(s,s.State with{Lease="",Retired=ticket.Lease});
            AppLog.Write("component-recovery","restored after component session "+ticket.Key+" "+ticket.Lease);
            return true;
        });
    }
    internal static void ArmTextPatch(GameInfo game,Process process)
    {
        if(!ScenarioFilePatch.HasRecord(game))return;
        var status=Inspect(game);
        Locked(status.Key,()=>
        {
            var current=Inspect(game);
            string lease=Guid.NewGuid().ToString("N");
            Save(current,current.State with{Lease=lease,Borrowed=false,Retired="",ObservedSession=false});
            Arm(new Cleanup(game,lease,current.Key,DateTime.UtcNow),process);
            return true;
        });
    }
    internal static void Arm(Cleanup ticket,Process process)
    {
        try{ticket=ticket with{ProcessId=process.Id,ProcessStartedUtc=process.StartTime.ToUniversalTime()};}
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){ }
        var path=Path.Combine(Folder,ticket.Lease+".cleanup.json");
        PortableDataStorage.WriteJson(path,ticket);
        var start=new ProcessStartInfo(Environment.ProcessPath??throw new IOException("找不到运行中的 Fusion。"))
        {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add("--finish-game-component="+ticket.Lease);
        start.ArgumentList.Add("--data-root="+AppDataPaths.Root);
        start.ArgumentList.Add("--disable-global-input");
        using var worker=Process.Start(start)??throw new IOException("无法启动游戏组件恢复监测。");
    }
    // Invoked before desktop initialization and single-instance handling. No UI, queue or API.
    internal static int Finish(string id)
    {
        if(!Guid.TryParseExact(id,"N",out _))return 2;
        string path=Path.Combine(Folder,id+".cleanup.json");
        var t=JsonSerializer.Deserialize<Cleanup>(File.ReadAllText(path));
        if(t is null||t.Lease!=id||Inspect(t.Game).Key!=t.Key)return 2;
        int quiet=0,failures=0;
        while(true)
        {
            Thread.Sleep(400);
            var state=Inspect(t.Game).State;
            if(state.Lease!=id)break;
            if(FusionAdapterInstaller.ProcessState(t.Game)!=FusionGameProcessState.Stopped){quiet=0;continue;}
            // A bootstrap process can hand off to the actual runtime.
            if(++quiet<9&&!state.ObservedSession)continue;
            try
            {
                if(!Restore(t))continue;
                // If the desktop missed the final crash, use only a report for the exact launched
                // process. A nonzero status without a startup observation or stack is diagnostic only.
                for(int attempt=0;t.ProcessStartedUtc is not null&&attempt<8;attempt++)
                {
                    var final=Inspect(t.Game).State;
                    if(final.Retired!=id||final.ObservedSession&&final.Connected)break;
                    string reports=Path.Combine(GameCrashMonitor.ReportsRoot,Key(t.Game.ExePath));
                    var report=Reports(reports,t.Started.AddSeconds(-1)).FirstOrDefault(r=>SameLaunch(t,r));
                    if(report is not null)
                    {
                        ObserveExit(t,report);
                        if(!report.LogsPending||report.Expected||WasConnected(report))break;
                    }
                    Thread.Sleep(500);
                }
                break;
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            {
                AppLog.Write("component-recovery","restore pending "+t.Key+" "+e.GetType().Name);
                if(++failures>=10)return 1;
                Thread.Sleep(1500);
            }
        }
        File.Delete(path);
        return 0;
    }
}
