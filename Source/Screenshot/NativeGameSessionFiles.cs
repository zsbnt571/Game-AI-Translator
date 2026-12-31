using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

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
        if(info.Environment.TryGetValue("SteamAppId",out var existing)&&!string.IsNullOrWhiteSpace(existing)||
            info.Environment.TryGetValue("SteamGameId",out var supplied)&&!string.IsNullOrWhiteSpace(supplied))return;
        if(SteamAppIdFor(info.FileName) is {} id){info.Environment["SteamAppId"]=id;info.Environment["SteamGameId"]=id;}
    }
    internal static string? SteamAppIdFor(string executable)=>SteamInstallFor(executable)?.Id;
    internal sealed record SteamInstall(string Id,string? Title);
    internal static DirectoryInfo? SteamInstallRoot(string executable)
    {
        try
        {
            if(!File.Exists(executable)||Path.GetDirectoryName(executable) is not {Length:>0} folder)return null;
            var root=new DirectoryInfo(folder);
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
            if((File.GetAttributes(executable)&FileAttributes.ReparsePoint)!=0)return null;
            return root;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        return null;
    }
    internal static SteamInstall? SteamInstallFor(string executable)
    {
        try
        {
            var root=SteamInstallRoot(executable);
            if(root?.Parent?.Parent is not {} steamApps)return null;
            SteamInstall? match=null;
            var files=Directory.EnumerateFiles(steamApps.FullName,"appmanifest_*.acf").Take(4097).ToArray();
            if(files.Length>4096)return null;
            foreach(string path in files)
            {
                if(new FileInfo(path).Length>65536||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)continue;
                string value=File.ReadAllText(path);
                if(!value.Contains(root.Name,StringComparison.OrdinalIgnoreCase))continue;
                var manifest=new SteamInstallManifest(value,root.Name);
                bool valid=manifest.Read();
                if(!manifest.Matches)continue;
                if(!valid||match!=null||manifest.AppId is not {} id||!uint.TryParse(id,out var valueId)||valueId==0
                    ||valueId.ToString(System.Globalization.CultureInfo.InvariantCulture)!=id
                    ||!Path.GetFileNameWithoutExtension(path).Equals("appmanifest_"+id,StringComparison.OrdinalIgnoreCase))return null;
                match=new(id,manifest.Title is {Length:>0 and <=160} title?title:null);
            }
            return match;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        return null;
    }
}
