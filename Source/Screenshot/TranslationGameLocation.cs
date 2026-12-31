using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A library relocation changes the executable, not the owner of its translations.
// Installation journals, engine detection and game saves continue to use the actual executable.
internal static class TranslationGameLocation
{
    private static readonly object gate=new();
    private static string loaded="";
    private static (DateTime Written,long Length) stamp;
    private static Dictionary<string,string> origins=new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string,string[]> former=new(StringComparer.OrdinalIgnoreCase);
    internal static string[]? Former(string exe)
    {
        lock(gate)
        {
            _=Origin(exe);
            return loaded==Path.Combine(AppDataPaths.Root,"recent-games-v1","games.json")
                ?former.GetValueOrDefault(Path.GetFullPath(exe)):null;
        }
    }

    internal static string Origin(string exe)
    {
        if(string.IsNullOrWhiteSpace(exe))return exe;
        string file=Path.Combine(AppDataPaths.Root,"recent-games-v1","games.json");
        lock(gate)
        {
            string key=Path.GetFullPath(exe);
            string previous=Path.Combine(Path.GetDirectoryName(file)!,"games.previous.json");
            try
            {
                var info=new FileInfo(file);
                long length;
                try { length=info.Length; }
                catch(IOException missing) when(missing is FileNotFoundException or DirectoryNotFoundException)
                {
                    if(loaded!=file && !File.Exists(previous))return exe;
                    throw;
                }
                var current=(info.LastWriteTimeUtc,length);
                if(loaded!=file||current!=stamp)
                {
                    origins=ReadOrigins(file);
                    loaded=file;
                    stamp=current;
                }
            }
            catch(Exception error) when(error is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
            {
                if(loaded!=file)
                {
                    try { origins=ReadOrigins(previous);loaded=file;stamp=default; }
                    catch(Exception backup) when(backup is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
                    { throw new GameLibraryReadException(error); }
                }
            }
            return origins.GetValueOrDefault(key,exe);
        }
    }

    private static Dictionary<string,string> ReadOrigins(string path)=>AtomicDataRead.Read(path,stream=>
    {
        using var doc=JsonDocument.Parse(stream);
        var snapshot=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var prior=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in doc.RootElement.GetProperty("Games").EnumerateArray())
        {
            string exe=item.GetProperty("ExePath").GetString()!;
            if(item.TryGetProperty("FormerPaths",out var paths)&&paths.ValueKind==JsonValueKind.Array)
                prior[exe]=paths.EnumerateArray().Select(p=>p.GetString()!).Where(p=>!string.IsNullOrEmpty(p)
                    &&Path.IsPathFullyQualified(p)&&p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)).ToArray();
            snapshot[exe]=item.TryGetProperty("TranslationOrigin",out var value)&&value.ValueKind==JsonValueKind.String
                &&value.GetString() is {} origin&&Path.IsPathFullyQualified(origin)&&origin.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?origin:exe;
        }
        former=prior;
        return snapshot;
    });

    internal static string Storage(string exe)
    {
        var origin=Origin(exe);
        return FusionGameFolders.TextForOrigin(origin)??RpgMakerDataAdapter.Storage(origin);
    }
}
