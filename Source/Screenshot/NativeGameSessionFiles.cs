using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class NativeGameSessionFiles
{
    internal static string Create(string exe,string engine,bool compact=false)
    {
        string identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant())));
        string path=compact?Path.Combine(AppDataPaths.Root,"native-sessions",engine,Guid.NewGuid().ToString("N")):Path.Combine(AppDataPaths.Root,"native-sessions",engine,identity,Guid.NewGuid().ToString("N"));
        for(string? p=path;p is not null;p=Path.GetDirectoryName(p))
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("游戏通信目录包含链接，未启动。");
        Directory.CreateDirectory(path);return path;
    }

    // Steam's manifest provides the app identity for direct launches. Never
    // manufacture an ID or replace an explicit environment supplied by Steam.
    internal static void ApplySteamIdentity(ProcessStartInfo info)
    {
        if(info.Environment.TryGetValue("SteamAppId",out var existing)&&!string.IsNullOrWhiteSpace(existing))return;
        if(SteamAppIdFor(info.FileName) is {} id){info.Environment["SteamAppId"]=id;info.Environment["SteamGameId"]=id;}
    }
    internal static string? SteamAppIdFor(string executable)=>SteamInstallFor(executable)?.Id;
    internal sealed record SteamInstall(string Id,string? Title);
    internal static SteamInstall? SteamInstallFor(string executable)
    {
        try
        {
            var root=new DirectoryInfo(Path.GetDirectoryName(executable)!);
            for(int depth=0;;depth++)
            {
                if(depth>8||root.Parent is null)return null;
                if(root.Parent.Name.Equals("common",StringComparison.OrdinalIgnoreCase)&&root.Parent.Parent?.Name.Equals("steamapps",StringComparison.OrdinalIgnoreCase)==true)break;
                root=root.Parent;
            }
            for(var dir=new DirectoryInfo(Path.GetDirectoryName(executable)!);dir!=null;dir=dir.Parent)
            {
                if(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)!=0)return null;
                if(dir.FullName==root.Parent!.Parent!.FullName)break;
            }
            if(root.Parent?.Name.Equals("common",StringComparison.OrdinalIgnoreCase)!=true||root.Parent.Parent?.Name.Equals("steamapps",StringComparison.OrdinalIgnoreCase)!=true)return null;
            SteamInstall? match=null;
            if(File.Exists(executable)&&(File.GetAttributes(executable)&FileAttributes.ReparsePoint)!=0)return null;
            var files=Directory.EnumerateFiles(root.Parent.Parent.FullName,"appmanifest_*.acf").Take(4097).ToArray();
            if(files.Length>4096)return null;
            foreach(string path in files)
            {
                if(new FileInfo(path).Length>65536||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)continue;
                string value=File.ReadAllText(path);
                var installs=Regex.Matches(value,"\"installdir\"\\s+\"([^\"]+)\"",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
                if(!installs.Any(install=>install.Groups[1].Value.Equals(root.Name,StringComparison.OrdinalIgnoreCase)))continue;
                var apps=Regex.Matches(value,"\"appid\"\\s+\"([^\"]*)\"",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
                if(installs.Count!=1||apps.Count!=1)return null;
                var app=apps[0];
                if(match is not null||!uint.TryParse(app.Groups[1].Value,out var valueId)||valueId==0
                    ||valueId.ToString(System.Globalization.CultureInfo.InvariantCulture)!=app.Groups[1].Value
                    ||!Path.GetFileNameWithoutExtension(path).Equals("appmanifest_"+app.Groups[1].Value,StringComparison.OrdinalIgnoreCase))return null;
                var title=Regex.Match(value,"\"name\"\\s+\"([^\"\\r\\n]{1,160})\"",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
                match=new(app.Groups[1].Value,title.Success?title.Groups[1].Value:null);
            }
            return match;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or RegexMatchTimeoutException){}
        return null;
    }
}
