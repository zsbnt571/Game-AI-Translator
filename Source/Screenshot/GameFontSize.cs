using System.Collections.Concurrent;
using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal static class GameFontSize
{
    internal const string Variable="FUSION_GAME_FONT_PERCENT";
    internal static readonly int[] Options=[0,50,60,70,80,90,100,110,120,130,150,175,200];
    private static readonly ConcurrentDictionary<string,int> values=new(StringComparer.OrdinalIgnoreCase);
    private static readonly object gate=new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameInfo,SizeSupport> support=new();
    private sealed record SizeSupport(bool Available);
    internal static bool Supports(GameInfo? game)
    {
        if(game?.AdapterId is "renpy" or "unity-mono" or "godot4")return true;
        if(game?.AdapterId!="unity-il2cpp")return false;
        return support.GetValue(game,g=>{
            try{return new(UnityEmbeddedAdapter.Detect(g.ExePath) is {} engine && !UnityNativeRuntime.Required(engine));}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return new(false);}
        }).Available;
    }
    private static string Location(string exe)=>Path.Combine(GameFontSettings.Storage(exe),"font-size.json");
    internal static int Read(string exe)
    {
        if(string.IsNullOrWhiteSpace(exe))return 0;
        return values.GetOrAdd(Location(exe),path=>{
            try{
                AppDataPaths.RejectReparsePoints(path);
                if(!File.Exists(path)||new FileInfo(path).Length>128)return 0;
                int p=JsonSerializer.Deserialize<int>(File.ReadAllBytes(path));
                return Options.Contains(p)?p:0;
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){return 0;}
        });
    }
    internal static void Save(string exe,int percent)
    {
        if(!Options.Contains(percent))throw new ArgumentOutOfRangeException(nameof(percent));
        string path=Location(exe);
        lock(gate){
            AppDataPaths.RejectReparsePoints(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PortableDataStorage.WriteJson(path,percent);values[path]=percent;
        }
    }
}
