using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationVersionSuggestions
{
    private static readonly Regex Version=new(@"(?i)\b(?:version|v)?\d+(?:[._-]\d+)+[a-z]?\b|[\W_]+",RegexOptions.Compiled);
    private static readonly HashSet<string> GenericNames=new(StringComparer.OrdinalIgnoreCase)
        {"GAME","LAUNCHER","NW","MAIN","APPLICATION","START","STARTGAME","INDEX","PLAYER","UNITYPLAYER"};
    internal static bool Specific(string stem)=>stem.Length>=3&&!GenericNames.Contains(stem)&&stem.Any(char.IsLetter);
    internal static bool NameMatch(string a,string b)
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
    private static HashSet<string> OriginalsFor(ExperimentalRpgCatalog.Result? catalog) =>
        GameOriginals(catalog?.Entries ?? []).ToHashSet(StringComparer.Ordinal);

    // MV and MZ projects can share hundreds of default database labels. Without
    // a matching title, require independent evidence from distinct dialogue.
    private static HashSet<string>? DialogueFor(ExperimentalRpgCatalog.Result? catalog) =>
        catalog?.Engine is "RPG Maker MV" or "RPG Maker MZ"
            ? catalog.Entries.Where(e=>e.Kind=="dialogue"&&!string.IsNullOrWhiteSpace(e.Text))
                .Select(e=>e.Text).ToHashSet(StringComparer.Ordinal)
            : null;

    private static bool CompatibleDialogue(HashSet<string>? current,ExperimentalRpgCatalog.Result? previous)
    {
        var prior=DialogueFor(previous);
        return current==null ? prior==null : prior!=null&&Overlaps(current,prior);
    }

    internal sealed class ImportComparison
    {
        internal sealed record Summary(int Entries,string? Content);
        internal sealed record Snapshot(Summary Summary,HashSet<string> Originals,HashSet<string> All,string? Stamp,
            HashSet<string>? Dialogue);
        private GameInfo? incoming;
        private Lazy<Snapshot?>? snapshot;

        // One lazy read per imported game shared by duplicate detection, version
        // matching and the preview. Release the large string sets on the next game.
        internal void Begin(GameInfo game,ApiSettings basis,CancellationToken token)
        {
            incoming=game;
            snapshot=new(()=>
            {
                try
                {
                    string? stamp=Stamp(game,token);
                    using var scan=new CatalogScan182(game.ExePath,comparisonOnly:true);
                    var catalog=CatalogTranslationPreparation.ReadCatalog(game,basis,token);
                    if(stamp!=null&&stamp!=Stamp(game,token))return null;
                    return new(Describe(catalog),OriginalsFor(catalog),
                        catalog.Entries.Select(e=>e.Text).Where(t=>!string.IsNullOrWhiteSpace(t)).ToHashSet(StringComparer.Ordinal),
                        stamp,DialogueFor(catalog));
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
                {
                    return null;
                }
            });
        }

        private static string? Stamp(GameInfo game,CancellationToken token)
        {
            try {return CatalogPersistence182.GameStamp(game,token);}
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
        }
        private bool Current(GameInfo game)=>StringComparer.OrdinalIgnoreCase.Equals(game.ExePath,incoming?.ExePath);
        internal Snapshot? ForVersion(GameInfo game,ApiSettings basis,CancellationToken token)
        {
            if(!Current(game))Begin(game,basis,token);
            token.ThrowIfCancellationRequested();
            return snapshot!.Value;
        }

        internal HashSet<string> Confirm(string path,CancellationToken token)
        {
            if(incoming==null||!StringComparer.OrdinalIgnoreCase.Equals(path,incoming.ExePath)||
               snapshot?.Value is not {Stamp:not null} value||Stamp(incoming,token)!=value.Stamp)
                throw new IOException(UiLanguage.Text("游戏文件已变化或不符合当前适配条件，请重新选择。"));
            return value.All;
        }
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
            token.ThrowIfCancellationRequested();
            if(Current(game))return snapshot!.Value?.Summary??new(0,null);
            var stamp=Stamp(game,token);
            if(stamp is not null&&cache.TryGetValue(game.ExePath,out var row)&&row.Stamp==stamp)return row.Summary;
            using var scan=new CatalogScan182(game.ExePath,comparisonOnly:true);
            var result=Describe(CatalogTranslationPreparation.ReadCatalog(game,new ApiSettings(),token));
            if(stamp is not null&&stamp==Stamp(game,token))
                cache[game.ExePath]=(stamp,result);
            return result;
        }
    }
    internal static RecentGame[] Find(RecentGame game,IEnumerable<RecentGame> games,CancellationToken token)
    {
        var catalog=SavedCatalog(game.ExePath)?.Snapshot.Catalog;
        var set=OriginalsFor(catalog);
        var dialogue=DialogueFor(catalog);
        var result=new List<RecentGame>();
        foreach(var g in games){
            token.ThrowIfCancellationRequested();
            if (g.Id == game.Id ||
                string.Equals(g.TranslationOrigin ?? g.ExePath, game.TranslationOrigin ?? game.ExePath, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(g.ExePath) || !MixedGameTranslation.Read(g.ExePath).Editions.Any()) continue;
            if(NameMatch(game.Name,g.Name)||NameMatch(Path.GetFileNameWithoutExtension(game.ExePath),Path.GetFileNameWithoutExtension(g.ExePath))){result.Add(g);continue;}
            if(set.Count<8)continue;
            var previous=SavedCatalog(g.ExePath)?.Snapshot.Catalog;
            var other=OriginalsFor(previous);
            int needed=Math.Max(8,(Math.Min(set.Count,other.Count)+3)/4);
            if(other.Count>=needed&&other.Where(set.Contains).Take(needed).Count()==needed&&
                CompatibleDialogue(dialogue,previous))result.Add(g);
        }
        return result.ToArray();
    }
    internal sealed record Upgrade(RecentGame Prior,GameTranslationEdition Edition,TranslationVersionLinks.Preview Counts);
    internal static bool Overlaps(HashSet<string> now,HashSet<string> before)
    {
        int threshold=Math.Max(8,(Math.Min(now.Count,before.Count)+1)/2);
        return now.Count>=threshold&&before.Count>=threshold&&now.Where(before.Contains).Take(threshold).Count()==threshold;
    }
    internal static Upgrade? NewVersion(GameInfo game,RecentGame added,RecentGame[] candidates,ApiSettings basis,CancellationToken token,ImportComparison? comparison=null)
    {
        if(!BatchRelocation.Empty(added))return null;
        comparison??=new();
        ImportComparison.Snapshot? current=null;
        Upgrade? best=null;
        foreach(var old in candidates)
        {
            token.ThrowIfCancellationRequested();
            if(old.Id==added.Id||!File.Exists(old.ExePath))continue;
            try
            {
                var editions=MixedGameTranslation.Read(old.ExePath).Editions.Where(e=>MixedGameTranslation.SameLanguage(e.Settings,basis)).ToArray();
                if(editions.Length==0)continue;
                var previous=SavedCatalog(old.ExePath)?.Snapshot.Catalog;
                var before=OriginalsFor(previous);
                bool sameName=NameMatch(old.Name,game.Name);
                if(before.Count<8&&sameName)
                {
                    using var scan=new CatalogScan182(old.ExePath,comparisonOnly:true);
                    before=OriginalsFor(CatalogTranslationPreparation.ReadCatalog(GameDetector.Detect(old.ExePath),editions[0].Settings,token));
                }
                if(before.Count<8)continue;
                current??=comparison.ForVersion(game,basis,token);
                if(current==null||current.Originals.Count<8)return null;
                if(!Overlaps(current.Originals,before))continue;
                if(!sameName&&!CompatibleDialogue(current.Dialogue,previous))continue;
                foreach(var edition in editions)
                {
                    var stats=TranslationVersionLinks.Compare(new(old.Id,edition.Id),new(added.Id,""),basis,current.All);
                    if(stats.Available>0&&(best==null||best.Counts.Available<stats.Available))best=new(old,edition,stats);
                }
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException){continue;}
        }
        return best;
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

