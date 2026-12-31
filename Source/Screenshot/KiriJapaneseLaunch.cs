using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace ScreenshotTranslationUiTester;

// Locale is orthogonal to translation. Use only the verified portable release's own
// documented non-elevated launch profile. Never use this path for a Steam launch.
internal static class KiriJapaneseLaunch
{
    private const string Folder="LunaTranslator_x64/files/Locale/Locale.Emulator/";
    private static readonly string[] Parts=["LEConfig.xml","LEProc.exe","LECommonLibrary.dll","LoaderDll.dll","LocaleEmulator.dll"];
    private static readonly ConcurrentDictionary<string,(long Size,long Time)> Detected=new(StringComparer.OrdinalIgnoreCase);
    [DllImport("kernel32.dll")]private static extern uint GetACP();
    internal static int SystemCodePage=>checked((int)GetACP());
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(IntPtr window,StringBuilder text,int size);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);

    internal static bool Allowed(string? adapter,uint acp,bool platform,bool translating)=>
        adapter==GalRuntime.Kiri&&translating&&!platform&&acp!=932;
    internal static bool Offer(GameInfo game,bool refresh=false)
    {
        uint acp=GetACP();
        if(!Allowed(game.AdapterId,acp,false,true)&&!(KiriLocaleHint.Legacy(game,acp,refresh)&&GalRuntime.Available()))return false;
        try
        {
            string dir=Path.GetDirectoryName(game.ExePath)!;
            return !dir.StartsWith(@"\\",StringComparison.Ordinal)&&
                !File.Exists(Path.Combine(dir,"steam_api.dll"))&&!File.Exists(Path.Combine(dir,"steam_api64.dll"))&&
                !File.Exists(Path.Combine(dir,"steam_appid.txt"))&&!File.Exists(Path.Combine(dir,"steam.xp3"))&&
                !File.Exists(Path.Combine(dir,"plugin","krkrsteam.dll"))&&
                !SteamTranslationLaunch.Available(game,refresh:refresh);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    internal static bool LooksBroken(string text,int codePage)
    {
        if(codePage is 932 or 65001||text.Length is <4 or >256||text.Any(c=>c is '\uFFFD' or >= 'ぁ' and <= 'ヿ'))return false;
        try
        {
            var strict=CodePagesEncodingProvider.Instance;
            var from=strict.GetEncoding(codePage,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
            var jp=strict.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
            if(from==null||jp==null)return false;
            var raw=from.GetBytes(text);
            string value=jp.GetString(raw);
            return value.Count(c=>c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヶ')>=2&&
                value.Any(c=>c is '～' or 'ー' or '「' or '」' or '　' or '・' or '！' or '？' or '（' or '）')&&
                from.GetString(jp.GetBytes(value))==text;
        }
        catch(ArgumentException){return false;}
    }
    internal static bool Observe(GameInfo game,IntPtr window,int pid)
    {
        if(!Offer(game)||GetWindowThreadProcessId(window,out uint owner)==0||owner!=pid)return false;
        var text=new StringBuilder(258);
        if(GetWindowText(window,text,text.Capacity)<=0||!LooksBroken(text.ToString(),(int)GetACP()))return false;
        try
        {
            var file=new FileInfo(game.ExePath);
            if(!file.Exists||Detected.Count>=256&&!Detected.ContainsKey(file.FullName))return false;
            Detected[file.FullName]=(file.Length,file.LastWriteTimeUtc.Ticks);
            return true;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal static bool Suggested(GameInfo game,bool refresh=false)
    {
        return Observed(game.ExePath)||KiriLocaleHint.Legacy(game,GetACP(),refresh)||KiriLocaleHint.Suggest(game,GetACP(),refresh);
    }
    private static bool Observed(string path)
    {
        if(!Detected.TryGetValue(path,out var prior))return false;
        try
        {
            var file=new FileInfo(path);
            return file.Exists&&prior==(file.Length,file.LastWriteTimeUtc.Ticks);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal static string JapaneseProfile(XDocument config)
    {
        var rows=config.Root?.Element("Profiles")?.Elements("Profile").Where(row=>
            (string?)row.Element("Location")=="ja-JP"&&(string?)row.Element("RunAsAdmin")=="false"&&
            (string?)row.Element("RunWithSuspend")=="false"&&(string?)row.Element("Parameter")==""&&
            (string?)row.Element("RedirectRegistry")=="true").ToArray();
        if(rows?.Length!=1||!Guid.TryParseExact((string?)rows[0].Attribute("Guid"),"D",out var id)||id==Guid.Empty)
            throw new InvalidDataException("未找到可用的日文启动配置。");
        return id.ToString("D");
    }
    internal static ProcessStartInfo Configure(ProcessStartInfo info,string program,string id)
    {
        // LEProc joins the remaining arguments with spaces. Preserve the quoted
        // QA data directory even if the package path itself contains spaces.
        if(info.UseShellExecute||info.Arguments.Length!=0||!Path.IsPathFullyQualified(info.FileName)||
            !string.Equals(Path.GetExtension(info.FileName),".exe",StringComparison.OrdinalIgnoreCase))
            throw new IOException("无法确认日文启动参数。");
        var args=info.ArgumentList.ToArray();
        if(args.Any(x=>x.Length==0||x.IndexOfAny(['"', '\r','\n','\0'])>=0||x.EndsWith('\\')))
            throw new IOException("无法确认日文启动参数。");
        string game=info.FileName;
        info.FileName=program;info.CreateNoWindow=true;
        info.ArgumentList.Clear();
        info.ArgumentList.Add("-runas");info.ArgumentList.Add(id);info.ArgumentList.Add(game);
        foreach(string arg in args)info.ArgumentList.Add(arg.Any(char.IsWhiteSpace)?'"'+arg+'"':arg);
        return info;
    }
    // A script adapter uses no text provider. Extract just the verified
    // locale profile, not the translator or its UI, into a new private folder.
    internal static string PrepareLocale(GalRuntimeProfile workspace,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source=GalRuntime.Verify();
        using var zip=new ZipArchive(source,ZipArchiveMode.Read);
        string root=workspace.CreateWorkspace();
        string dest=Path.Combine(root,Folder.Replace('/',Path.DirectorySeparatorChar));
        for(var d=Directory.CreateDirectory(dest);d!=null;d=d.Parent)
            if(d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("日文环境组件目录异常。");
        foreach(string part in Parts)
        {
            token.ThrowIfCancellationRequested();
            var file=zip.GetEntry(Folder+part)??throw new InvalidDataException("缺少日文环境组件。");
            file.ExtractToFile(Path.Combine(dest,part),overwrite:false);
        }
        return root;
    }

    internal static async Task<Process> StartAsync(string profileRoot,ProcessStartInfo info,CancellationToken token)
    {
        string exe=info.FileName;
        string dir=Path.Combine(profileRoot,Folder.Replace('/',Path.DirectorySeparatorChar));
        var locks=new List<FileStream>();
        try
        {
            using(var source=GalRuntime.Verify())
            using(var zip=new ZipArchive(source,ZipArchiveMode.Read))
            {
                for(var parent=new DirectoryInfo(dir);parent!=null;parent=parent.Parent)
                    if((parent.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("日文环境组件目录异常。");
                foreach(var part in Parts)
                {
                    string file=Path.Combine(dir,part);
                    if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("日文环境组件路径异常。");
                    var entry=zip.GetEntry(Folder+part)??throw new InvalidDataException("缺少日文环境组件。");
                    var local=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                    locks.Add(local);
                    using var expected=entry.Open();
                    if(local.Length!=entry.Length||!SHA256.HashData(local).SequenceEqual(SHA256.HashData(expected)))
                        throw new IOException("日文环境组件已改变。");
                }
            }
            locks[0].Position=0;
            string id=JapaneseProfile(XDocument.Load(locks[0]));
            var start=Configure(info,Path.Combine(dir,Parts[1]),id);
            token.ThrowIfCancellationRequested();
            using var launcher=Process.Start(start)??throw new IOException("无法启动日文环境。");
            // Never bind to a prior instance, a same-named executable or the launcher itself.
            // The retained launcher handle prevents reuse of its identity during discovery.
            long born=launcher.StartTime.ToUniversalTime().ToFileTimeUtc();
            var clock=Stopwatch.StartNew();
            do
            {
                // A successful launcher can exit as soon as the game is created.
                // If it exits during enumeration, scan once more with its handle held.
                bool done=launcher.HasExited;
                var candidates=GameSpeedProcessDiscovery.Snapshot().Where(kv=>kv.Value==launcher.Id).Select(kv=>kv.Key);
                foreach(var child in candidates)
                {
                    var identity=GameSpeedProcessDiscovery.Read(child);
                    if(identity==null||identity.X64||identity.Created<(ulong)born||
                        !string.Equals(identity.ExePath,GameLaunchPathIdentity.Canonical(exe),StringComparison.OrdinalIgnoreCase))continue;
                    Process? player=null;
                    try
                    {
                        player=Process.GetProcessById(child);
                        if(!player.HasExited&&(ulong)player.StartTime.ToUniversalTime().ToFileTimeUtc()==identity.Created)
                        {
                            AppLog.Write("gal-session",$"peer={child} stage=japaneseLocale");
                            var result=player;player=null;return result;
                        }
                    }
                    catch(Exception e)when(e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception){}
                    finally{player?.Dispose();}
                }
                if(done)break;
                await Task.Delay(60,token).ConfigureAwait(false);
            }while(clock.Elapsed<TimeSpan.FromSeconds(12));
            throw new IOException("未确认日文环境下的游戏进程。请先检查游戏窗口，避免重复启动。");
        }
        finally{foreach(var file in locks)file.Dispose();}
    }
}
