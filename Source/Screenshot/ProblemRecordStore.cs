using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class ProblemRecordStore
{
    internal static volatile bool Enabled=true;
    private static readonly object Gate=new(), WriteGate=new();
    private static readonly Dictionary<(string,string),long> Last=[];
    private static readonly Regex PrivateText=new(
        @"https?://[^\s]+|[\w.+-]+@[\w.-]+\.[\p{L}]{2,}|\b(?:sk-|AIza|ghp_|Bearer\s+)[\w.-]{6,}|(?:api[_ -]?key|token|secret|password)\s*[:=]\s*\S+|[A-Za-z]:[\\/](?:Users|Documents and Settings)[\\/][^\\/\s]+",
        RegexOptions.Compiled|RegexOptions.IgnoreCase);
    internal static string Scrub(string value,string secret)
    {
        if(!string.IsNullOrEmpty(secret))value=value.Replace(secret,"[redacted]",StringComparison.Ordinal);
        if(!string.IsNullOrWhiteSpace(Environment.UserName))value=value.Replace(Environment.UserName,"[redacted]",StringComparison.OrdinalIgnoreCase);
        return PrivateText.Replace(value[..Math.Min(value.Length,6000)],"[redacted]");
    }
    internal static string GameKey(string exe)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant())));
    internal static string Root=>Path.Combine(AppDataPaths.Root,"diagnostics","problem-records");
    internal static bool Wants(string game,string reason)
    {
        if(!Enabled)return false;
        lock(Gate){
            long now=Environment.TickCount64;
            if(reason!="manual"&&Last.TryGetValue((game,reason),out long time)&&now-time<30000)return false;
            Last[(game,reason)]=now;return true;
        }
    }
    internal static void Queue(string game,string exe,long at,object record,object[] before,Func<object[]> following,bool imageAllowed,UnrealDiagnosticHistory.Entry[]? unreal=null)
    {
        _=Task.Run(async()=>{
            try{
                if(!Enabled)return;
                var stamp=DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime.ToString("yyyyMMdd-HHmmss-fff");
                var folder=Path.Combine(Root,game,stamp+"-"+Guid.NewGuid().ToString("N")[..8]);
                AppDataPaths.RejectReparsePoints(folder);Directory.CreateDirectory(folder);
                if(unreal is {Length:>0})TranslationStorage.WriteBytes(Path.Combine(folder,UnrealDiagnosticHistory.FileName),JsonSerializer.SerializeToUtf8Bytes(unreal));
                bool image=imageAllowed&&Capture(exe,Path.Combine(folder,"game.png"));
                void Write(object[] after){
                    lock(WriteGate){if(!Directory.Exists(folder))return;
                        var f=Path.Combine(folder,"record.json");AppDataPaths.RejectReparsePoints(f);
                        TranslationStorage.WriteBytes(f,JsonSerializer.SerializeToUtf8Bytes(new{record,screenshot=image?"game.png":null,before,after}));Trim(game);}
                }
                Write([]);await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                if(Enabled&&Directory.Exists(folder))Write(following());
            }catch(Exception ex){AppLog.Write("translation","problem-record "+ex.GetType().Name);}
        });
    }
    internal static IEnumerable<DirectoryInfo> Records(string game)
    {
        string path=Path.Combine(Root,game);AppDataPaths.RejectReparsePoints(path);
        if(!Directory.Exists(path))return [];
        return new DirectoryInfo(path).EnumerateDirectories().Where(d=>(d.Attributes&FileAttributes.ReparsePoint)==0&&
            Regex.IsMatch(d.Name,@"^\d{8}-\d{6}-\d{3}-[a-f0-9]{8}$")).OrderByDescending(d=>d.Name,StringComparer.Ordinal).ToArray();
    }
    private static void Trim(string game)
    {
        void Drop(DirectoryInfo d){
            AppDataPaths.RejectReparsePoints(d.FullName);
            foreach(var f in d.EnumerateFiles())if((f.Name is "record.json" or "game.png" or UnrealDiagnosticHistory.FileName)&&(f.Attributes&FileAttributes.ReparsePoint)==0)f.Delete();
            if(!d.EnumerateFileSystemInfos().Any())d.Delete();
        }
        foreach(var d in Records(game).Skip(50))Drop(d);
        var all=new DirectoryInfo(Root).EnumerateDirectories().Where(d=>Regex.IsMatch(d.Name,@"^[A-F0-9]{64}$")&&(d.Attributes&FileAttributes.ReparsePoint)==0)
            .SelectMany(d=>Records(d.Name)).OrderByDescending(d=>d.Name,StringComparer.Ordinal).ToArray();
        long bytes=0;
        foreach(var d in all){
            bytes+=d.EnumerateFiles().Where(f=>(f.Attributes&FileAttributes.ReparsePoint)==0).Sum(f=>f.Length);
            if(bytes>500L*1024*1024)Drop(d);
        }
    }
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern bool GetClientRect(IntPtr window,out Rect r);
    [DllImport("user32.dll")]private static extern bool PrintWindow(IntPtr window,IntPtr device,uint flags);
    private static bool Capture(string exe,string file)
    {
        try{
            var target=GameLibraryWindowIdentity.Find(exe,requireSingleProcess:true).Target;
            if(target==null||!GameLibraryWindowIdentity.Matches(target)||!GetClientRect(target.Window,out var rect)||
               rect.Right<=0||rect.Bottom<=0||rect.Right*(long)rect.Bottom>16777216)return false;
            var window=target.Window;
            using var bitmap=new Bitmap(rect.Right,rect.Bottom);
            using(var g=Graphics.FromImage(bitmap)){var dc=g.GetHdc();try{if(!PrintWindow(window,dc,3))return false;}finally{g.ReleaseHdc(dc);}}
            if(!GameLibraryWindowIdentity.Matches(target))return false;
            AppDataPaths.RejectReparsePoints(file);PortableDataStorage.WriteEncoded(file,stream=>bitmap.Save(stream,ImageFormat.Png));return true;
        }catch(Exception e){AppLog.Write("translation","problem-image "+e.GetType().Name);return false;}
    }
}
