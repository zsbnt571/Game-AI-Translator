using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;

namespace ScreenshotTranslationUiTester;

internal static class WindowsLoaderCrashHistory
{
    private static readonly object Sync=new();
    private static Dictionary<string,DateTime> lastCrash=new(StringComparer.OrdinalIgnoreCase);
    private static DateTime refresh;

    internal static bool HasCrash(GameInfo game)
    {
        if(game.AdapterId is not ("unity-mono" or "unity-il2cpp"))return false;
        var root=Path.GetDirectoryName(game.ExePath)!;
        var receipt=Path.Combine(root,".fusion-unity-embedded-install.json");
        if(!File.Exists(receipt))return false;
        // First rule out unrelated executables, before inspecting their loaders.
        DateTime crash;
        lock(Sync)
        {
            if(DateTime.UtcNow>=refresh)
            {
                try{lastCrash=Read();}
                catch(Exception e) when(e is EventLogException or UnauthorizedAccessException or System.Security.SecurityException){}
                refresh=DateTime.UtcNow.AddMinutes(2);
            }
            if(!lastCrash.TryGetValue(Path.GetFullPath(game.ExePath),out crash))return false;
        }
        if(!LibraryComponentInventory.CurrentInstallation(game,crash))return false;
        if(UnityEmbeddedAdapter.Detect(game.ExePath) is not {} unity || UnityEmbeddedAdapter.ReadLedger(unity) is not {} ledger)return false;
        var ini=ledger.Files.FirstOrDefault(f=>f.Path.Equals("doorstop_config.ini",StringComparison.OrdinalIgnoreCase));
        var plugin=ledger.Files.FirstOrDefault(f=>f.Owned && Path.GetFileName(f.Path).Equals("FusionUnityEmbedded.dll",StringComparison.OrdinalIgnoreCase));
        if(ini==null||plugin==null||!File.Exists(UnrealGameAdapter.SafePath(root,plugin.Path)))return false;
        var config=UnrealGameAdapter.SafePath(root,ini.Path);
        if(!File.Exists(config)||new FileInfo(config).Length>65536||!File.Exists(UnrealGameAdapter.SafePath(root,"winhttp.dll")))return false;
        return File.ReadLines(config).Any(l=>System.Text.RegularExpressions.Regex.IsMatch(l,@"^\s*(?:enabled|enable)\s*=\s*(?:true|1)\s*(?:[;#].*)?$",System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    private static Dictionary<string,DateTime> Read()
    {
        var result=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
        var filter=new EventLogQuery("Application",PathType.LogName,"*[System[Provider[@Name='Application Error'] and EventID=1000]]"){ReverseDirection=true};
        using var reader=new EventLogReader(filter);
        while(reader.ReadEvent() is {} item)
        {
            using(item)
            {
                if(item.TimeCreated is not DateTime at)continue;
                var data=XDocument.Parse(item.ToXml()).Descendants().FirstOrDefault(x=>x.Name.LocalName=="Data" && (string?)x.Attribute("Name")=="AppPath");
                if(data!=null && Path.IsPathFullyQualified(data.Value))result.TryAdd(data.Value,at.ToUniversalTime());
            }
        }
        return result;
    }
}
