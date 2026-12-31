using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ScreenshotTranslationUiTester;

// AutoCloud can move another account's local saves before the game process
// starts. Consult only Steam's local ownership marker. Never update it, change
// accounts, restore saves to a different user or persist either account ID.
internal static class SteamSaveOwnership
{
    private static readonly Regex Marker=new(
        @"\A\s*""steam_autocloud\.vdf""\s*\{\s*""accountid""\s*""([1-9][0-9]{0,9})""\s*\}\s*\z",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking);
    private static readonly string[][] Locations=[["game","saves"],["saves"],["save"],["Saved","SaveGames"],[]];

    internal readonly struct Change(uint active,uint owner)
    {
        private readonly uint current=active,prior=owner;
        internal bool Same(Change? other)=>other is {} value&&current==value.current&&prior==value.prior;
    }
    private static uint Active()
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess",writable:false);
            return key?.GetValue("ActiveUser") is int value?unchecked((uint)value):0;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){return 0;}
    }
    internal static Change? Detect(string exe,uint? activeUser=null)
    {
        uint active=activeUser??Active();
        if(active==0||NativeGameSessionFiles.SteamInstallRoot(exe) is not {} root)return null;
        foreach(var parts in Locations)
        {
            try
            {
                string dir=root.FullName;
                foreach(string part in parts)
                {
                    dir=Path.Combine(dir,part);
                    if(!Directory.Exists(dir)||(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0){dir="";break;}
                }
                if(dir.Length==0)continue;
                var info=new FileInfo(Path.Combine(dir,"steam_autocloud.vdf"));
                if(!info.Exists||info.Length is <=0 or >1024||(info.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                using var stream=new FileStream(info.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                if(stream.Length!=info.Length)continue;
                var bytes=new byte[(int)info.Length];
                stream.ReadExactly(bytes);
                if(stream.ReadByte()!=-1)continue;
                var match=Marker.Match(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                if(match.Success&&uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint owner)&&owner!=active)
                    return new Change(active,owner);
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        }
        return null;
    }
    internal static bool MayStart(Change? detected,Change? confirmed,Func<bool> ask)=>
        detected is not {} change||change.Same(confirmed)||ask();
}

public sealed partial class MainForm
{
    private bool ConfirmSteamSaveOwner(SteamSaveOwnership.Change? detected,SteamSaveOwnership.Change? confirmed=null)=>
        SteamSaveOwnership.MayStart(detected,confirmed,()=>AppDialog.Show(this,"Steam 存档账号不同",
            "本机存档目录标记的账号与当前 Steam 账号不同。启动时，Steam 云同步可能移走本地进度。建议取消，切回原账号或先单独备份存档。",
            AppDialogKind.DestructiveConfirmation,actionLabel:"仍通过 Steam 启动")==DialogResult.Yes&&!IsDisposed&&!Disposing);
}
