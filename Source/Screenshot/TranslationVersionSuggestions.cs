using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationVersionSuggestions
{
    private static readonly Regex Version=new(@"(?i)\b(?:version|v)?\d+(?:[._-]\d+)+[a-z]?\b|[\W_]+",RegexOptions.Compiled);
    private static readonly HashSet<string> GenericNames=new(StringComparer.OrdinalIgnoreCase)
        {"GAME","LAUNCHER","NW","MAIN","APPLICATION","START","STARTGAME","INDEX","PLAYER","UNITYPLAYER"};
    private static bool NameMatch(string a,string b)
    {
        a=Version.Replace(a,"").ToUpperInvariant();b=Version.Replace(b,"").ToUpperInvariant();
        if(Math.Min(a.Length,b.Length)<4 || GenericNames.Contains(a)||GenericNames.Contains(b))return false;
        return a==b||Math.Min(a.Length,b.Length)>=7&&(a.StartsWith(b)||b.StartsWith(a));
    }
    private static CatalogRead182.Cache? SavedCatalog(string exe)
    {
        var root = Path.Combine(TranslationRoute.DataRoot(exe), "catalog-scan-182");
        if (!Directory.Exists(root)) return null;
        var file = new DirectoryInfo(root).EnumerateFiles("catalog-*.json")
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        return file == null ? null : CatalogPersistence182.Read<CatalogRead182.Cache>(file.FullName);
    }

    internal static HashSet<string> SavedOriginals(string exe) =>
        (SavedCatalog(exe)?.Snapshot.Catalog.Entries ?? []).Select(e => e.Text).ToHashSet(StringComparer.Ordinal);

    // SDK strings are reusable translations, but they say nothing about game identity.
    private static readonly Regex RenpySdkPath = new(
        @"(?:^|/)(?:renpy/common/|(?:game/)?tl/[^/]+/common\.rp(?:y|ym)c?$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static IEnumerable<string> GameOriginals(IEnumerable<ExperimentalRpgCatalog.Entry> entries)
    {
        foreach (var entry in entries)
        {
            var file=entry.File.Replace('\\','/');
            if (RenpySdkPath.IsMatch(file) || file.StartsWith("Engine/Content/",StringComparison.OrdinalIgnoreCase) ||
                file.Contains("!/Engine/Content/",StringComparison.OrdinalIgnoreCase)) continue;
            yield return entry.Text;
        }
    }
    private static HashSet<string> GameOriginals(string exe) =>
        GameOriginals(SavedCatalog(exe)?.Snapshot.Catalog.Entries ?? []).ToHashSet(StringComparer.Ordinal);

    private static bool SameCatalog(IEnumerable<string> first, IEnumerable<string> second)
    {
        var counts = first.GroupBy(s => s, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        if (counts.Count < 8) return false;
        foreach (var s in second)
        {
            if (!counts.TryGetValue(s, out var n)) return false;
            if (n == 1) counts.Remove(s);
            else counts[s] = n - 1;
        }
        return counts.Count == 0;
    }
    internal static RecentGame[] Find(RecentGame game,IEnumerable<RecentGame> games,CancellationToken token)
    {
        var set=GameOriginals(game.ExePath);
        var result=new List<RecentGame>();
        foreach(var g in games){
            token.ThrowIfCancellationRequested();
            if (g.Id == game.Id ||
                string.Equals(g.TranslationOrigin ?? g.ExePath, game.TranslationOrigin ?? game.ExePath, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(g.ExePath) || !MixedGameTranslation.Read(g.ExePath).Editions.Any()) continue;
            if(NameMatch(game.Name,g.Name)||NameMatch(Path.GetFileNameWithoutExtension(game.ExePath),Path.GetFileNameWithoutExtension(g.ExePath))){result.Add(g);continue;}
            if(set.Count<8)continue;
            var other=GameOriginals(g.ExePath);int needed=Math.Max(8,(Math.Min(set.Count,other.Count)+3)/4);
            if(other.Count>=needed&&other.Where(set.Contains).Take(needed).Count()==needed)result.Add(g);
        }
        return result.ToArray();
    }
    internal static RecentGame? Copy(GameInfo game,IEnumerable<RecentGame> candidates,CancellationToken ct)
    {
        var exe=game.ExePath;var input=new FileInfo(exe);
        // An identical generic engine launcher alone is never evidence of an identical game.
        // Read candidate resources only after a cheap launcher/name check. Require matching
        // game catalogues, preserving source strings and their multiplicities.
        var filtered=candidates.Where(x=>!string.Equals(x.ExePath,exe,StringComparison.OrdinalIgnoreCase)&& (NameMatch(game.Name,x.Name)||NameMatch(Path.GetFileNameWithoutExtension(exe),Path.GetFileNameWithoutExtension(x.ExePath))
                ||!File.Exists(x.ExePath)||input.Length==new FileInfo(x.ExePath).Length)
            && MixedGameTranslation.Read(x.ExePath).Editions.Length>0).ToArray();
        if(filtered.Length==0)return null;
        string? mine=null,launcherDigest=null;
        ExperimentalRpgCatalog.Result? sourceCatalog=null;
        ExperimentalRpgCatalog.Result Originals() => sourceCatalog ??= CatalogTranslationPreparation.ReadCatalog(game,new ApiSettings(),ct);
        foreach(var candidate in filtered){
            ct.ThrowIfCancellationRequested();
            if(!File.Exists(candidate.ExePath)){
                // A moved folder often gives a generic Game.exe a different library title.
                // The saved resource catalogue is still available at its translation origin.
                var known = SavedCatalog(candidate.ExePath);
                if (known == null || known.Engine != game.Engine ||
                    known.Snapshot.Catalog.Entries.Length < 8 || !OfflineTranslationCapabilities.Inspect(game).CanRead) continue;
                if (SameCatalog(GameOriginals(known.Snapshot.Catalog.Entries),
                    GameOriginals(Originals().Entries))) return candidate;
                continue;
            }
            var detected=GameDetector.Detect(candidate.ExePath);if(detected.Engine!=game.Engine)continue;
            var sameLauncher=input.Length==new FileInfo(candidate.ExePath).Length && (launcherDigest??=FileDigest(exe))==FileDigest(candidate.ExePath);
            if(sameLauncher){
                mine??=Inventory(game,ct);
                if(mine!=null&&mine==Inventory(detected,ct))return candidate;
            }
            // A saved preference, runtime library or save slot may differ between copies.
            // Compare source resources in that case; two identical launchers alone are insufficient.
            if (!OfflineTranslationCapabilities.Inspect(game).CanRead ||
                !OfflineTranslationCapabilities.Inspect(detected).CanRead) continue;
            var left=Originals();
            var right=CatalogTranslationPreparation.ReadCatalog(detected,new ApiSettings(),ct);
            if (right.Entries.Length == left.Entries.Length &&
                SameCatalog(GameOriginals(left.Entries), GameOriginals(right.Entries))) return candidate;
        }
        return null;
    }
    private static string FileDigest(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));}
    private static string? Inventory(GameInfo game,CancellationToken token)
    {
        var files=CatalogPersistence182.Inputs(game,token).ToArray();
        if(files.Length==0)return null;
        var root=Path.GetDirectoryName(game.ExePath)!;
        var rows=new List<(string,long,string)>();
        foreach(var f in files){
            token.ThrowIfCancellationRequested();
            var path=Path.Combine(root,f.Path);if(!File.Exists(path))return null;
            rows.Add((f.Path.Replace('\\','/').ToUpperInvariant(),f.Length,FileDigest(path)));
        }
        if(!rows.Any(p=>!p.Item1.EndsWith(".EXE",StringComparison.Ordinal)))return null;
        return CatalogPersistence182.Hash(string.Join("\n",rows.OrderBy(x=>x.Item1,StringComparer.Ordinal).Select(x=>x.Item1+"\0"+x.Item2+"\0"+x.Item3)));
    }
}

