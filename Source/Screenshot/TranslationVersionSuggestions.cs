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

    internal sealed class ImportComparison
    {
        internal sealed record Summary(int Entries,string? Content);
        private readonly Dictionary<string,(string Stamp,Summary Summary)> cache=new(StringComparer.OrdinalIgnoreCase);

        internal static Summary Describe(ExperimentalRpgCatalog.Result catalog)
        {
            var lines=GameOriginals(catalog.Entries).Order(StringComparer.Ordinal);
            using var digest=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            string? previous=null;
            int distinct=0;
            Span<byte> length=stackalloc byte[4];
            foreach(var line in lines)
            {
                if(previous!=line){previous=line;distinct++;}
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(line);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length,bytes.Length);
                digest.AppendData(length);
                digest.AppendData(bytes);
            }
            return new(catalog.Entries.Length,distinct>=8?Convert.ToHexString(digest.GetHashAndReset()):null);
        }

        internal Summary Read(GameInfo game,CancellationToken token)
        {
            string? Stamp()
            {
                try {return CatalogPersistence182.Stamp(CatalogPersistence182.Inputs(game,token));}
                catch(IOException){return null;}
                catch(UnauthorizedAccessException){return null;}
            }
            var stamp=Stamp();
            if(stamp is not null&&cache.TryGetValue(game.ExePath,out var row)&&row.Stamp==stamp)return row.Summary;
            using var scan=new CatalogScan182(game.ExePath,comparisonOnly:true);
            var result=Describe(CatalogTranslationPreparation.ReadCatalog(game,new ApiSettings(),token));
            if(stamp is not null&&stamp==Stamp())
                cache[game.ExePath]=(stamp,result);
            return result;
        }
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
    internal static RecentGame? Copy(GameInfo game,IEnumerable<RecentGame> candidates,CancellationToken ct,ImportComparison? comparison=null)
    {
        var exe=game.ExePath;var input=new FileInfo(exe);
        // An identical generic engine launcher alone is never evidence of an identical game.
        // Read candidate resources only after a cheap launcher/name check. Require matching
        // game catalogues, preserving source strings and their multiplicities.
        var filtered=candidates.Where(x=>!string.Equals(x.ExePath,exe,StringComparison.OrdinalIgnoreCase)&& (NameMatch(game.Name,x.Name)||NameMatch(Path.GetFileNameWithoutExtension(exe),Path.GetFileNameWithoutExtension(x.ExePath))
                ||!File.Exists(x.ExePath)||input.Length==new FileInfo(x.ExePath).Length)
            && MixedGameTranslation.Read(x.ExePath).Editions.Length>0).ToArray();
        if(filtered.Length==0)return null;
        CatalogPersistence182.Input[]? files=null;
        string? mine=null,launcherDigest=null;
        comparison??=new ImportComparison();
        ImportComparison.Summary? current=null;
        ImportComparison.Summary Originals() => current??=comparison.Read(game,ct);
        foreach(var candidate in filtered){
            ct.ThrowIfCancellationRequested();
            if(!File.Exists(candidate.ExePath)){
                // A moved folder often gives a generic Game.exe a different library title.
                // The saved resource catalogue is still available at its translation origin.
                var known = SavedCatalog(candidate.ExePath);
                if (known == null || known.Engine != game.Engine ||
                    known.Snapshot.Catalog.Entries.Length < 8 || !OfflineTranslationCapabilities.Inspect(game).CanRead) continue;
                if (Originals().Content is {} content && ImportComparison.Describe(known.Snapshot.Catalog).Content==content) return candidate;
                continue;
            }
            var detected=GameDetector.Detect(candidate.ExePath);if(detected.Engine!=game.Engine)continue;
            if(input.Length==new FileInfo(candidate.ExePath).Length)
            {
                files??=CatalogPersistence182.Inputs(game,ct);
                var other=CatalogPersistence182.Inputs(detected,ct);
                // Time stamps may change in a copy. Paths and lengths must match for
                // the content inventory to match, even with identical engine launchers.
                if(files.Length==other.Length && files.Zip(other).All(pair=>
                    pair.First.Length==pair.Second.Length &&
                    string.Equals(pair.First.Path,pair.Second.Path,StringComparison.OrdinalIgnoreCase)) &&
                    (launcherDigest??=FileDigest(exe))==FileDigest(candidate.ExePath))
                {
                    mine??=Inventory(game,files,ct);
                    if(mine!=null&&mine==Inventory(detected,other,ct))return candidate;
                }
            }
            // A saved preference, runtime library or save slot may differ between copies.
            // Compare source resources in that case; two identical launchers alone are insufficient.
            if (!OfflineTranslationCapabilities.Inspect(game).CanRead ||
                !OfflineTranslationCapabilities.Inspect(detected).CanRead) continue;
            var left=Originals();
            if(left.Content is not null && left==comparison.Read(detected,ct))return candidate;
        }
        return null;
    }
    private static string FileDigest(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));}
    private static string? Inventory(GameInfo game,CatalogPersistence182.Input[] files,CancellationToken token)
    {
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

