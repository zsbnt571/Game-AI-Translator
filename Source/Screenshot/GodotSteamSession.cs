using System.Diagnostics;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Steam starts the player without Fusion's environment. Keep the short-lived
// rendezvous in the Windows user's profile, never in steamapps or the command line.
internal sealed class GodotSteamSession(string app,string exe,ProcessStartInfo info,string local)
    : SteamSessionFile(app,exe,info,local,false) {}

internal sealed class WebSteamSession(string app,string exe,ProcessStartInfo info,string local)
    : SteamSessionFile(app,exe,info,local,true) {}

internal abstract class SteamSessionFile : IDisposable
{
    private readonly string path;
    private readonly byte[] data;
    private int closed;
    private protected SteamSessionFile(string app,string exe,ProcessStartInfo info,string local,bool web)
    {
        if(SteamTranslationLaunch.RequireId(exe)!=app||!Path.IsPathFullyQualified(local))throw new IOException(SteamTranslationLaunch.Unavailable);
        var root=Path.Combine(local,web?"FusionWebLaunch":"FusionGodotLaunch");
        Directory.CreateDirectory(root);
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException(SteamTranslationLaunch.Unavailable);
        path=Path.Combine(root,app+".json");
        var values=new Dictionary<string,string>
        {
            ["exe"]=Path.GetFullPath(exe).Replace('\\','/'),
            ["issued"]=DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        var sessionKeys=web?new[]{"FUSION_WEB_SESSION","FUSION_WEB_SECRET","FUSION_WEB_START"}:
            new[]{"FUSION_GODOT_SESSION","FUSION_GODOT_SECRET","FUSION_GODOT_TRANSLATION"};
        foreach(var key in sessionKeys.Concat(["FUSION_GAME_FONT_PATH","FUSION_GAME_FONT_FAMILY","FUSION_GAME_FONT_INDEPENDENT","FUSION_GAME_FONT_PERCENT"]))
            if(info.Environment.TryGetValue(key,out var value)&&value!=null)values[key]=value;
        data=JsonSerializer.SerializeToUtf8Bytes(values);
        if(data.Length>16384)throw new IOException("游戏启动参数超过限制。");
        // A crashed Fusion can leave an expired rendezvous. Never replace an
        // active session, a link or a file whose owner/shape we cannot verify.
        if(File.Exists(path)&&Read() is {} old)
        {
            try
            {
                using var json=JsonDocument.Parse(old);
                var item=json.RootElement;
                if(item.ValueKind==JsonValueKind.Object&&item.TryGetProperty("exe",out var name)&&name.ToString()==values["exe"]
                    &&item.TryGetProperty(sessionKeys[1],out var secret)&&secret.ToString().Length==64
                    &&item.TryGetProperty("issued",out var issued)&&long.TryParse(issued.ToString(),out long time)
                    &&time<DateTimeOffset.UtcNow.ToUnixTimeSeconds()-200&&Read()?.SequenceEqual(old)==true)File.Delete(path);
            }
            catch(JsonException){}
        }
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(data);
    }
    private byte[]? Read()
    {
        var file=new FileInfo(path);
        if(!file.Exists||file.Length>16384||(file.Attributes&FileAttributes.ReparsePoint)!=0||
            (File.GetAttributes(file.DirectoryName!)&FileAttributes.ReparsePoint)!=0)return null;
        return File.ReadAllBytes(path);
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref closed,1)!=0)return;
        try{if(Read()?.SequenceEqual(data)==true)File.Delete(path);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){AppLog.Write("steam-session","Steam session cleanup pending");}
    }
}
