using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// A card owns its artwork, notes, local settings and media. A text library can
// be shared by different cards. Installation receipts always use the real EXE.
internal static partial class FusionGameFolders
{
    private sealed record Index(int Version, Dictionary<string,string> Homes, Dictionary<string,string> TextOwners,int LastNumber=0);
    private sealed record View(string Root, Index Index, Dictionary<string,RecentGame> Games,
        Dictionary<string,string> ByExe, Dictionary<string,string> ByOrigin)
    {
        internal HashSet<string> TextHomes { get; }=ByOrigin.Values.Select(id=>Index.Homes[id]).ToHashSet(IgnoreCase);
    }
    private static readonly object Gate = new();
    private static volatile View? current;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented=true,
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) };
    private static readonly Regex Suffix = new(@" \[([1-9][0-9]{9}|[0-9]{6})\]\z", RegexOptions.CultureInvariant);
    private static View? Active => current is { } v && IgnoreCase.Equals(v.Root,AppDataPaths.Root) ? v : null;
    internal static bool Enabled => Active is not null;
    internal static string GamesRoot => Path.Combine(AppDataPaths.Root,"games");
    private static string FolderIndex => Path.Combine(AppDataPaths.Root,"library","game-folders.json");
    private static string Key(string exe) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant()))).ToLowerInvariant();

    private static string Origin(RecentGame game) =>
        game.TranslationOrigin is { } path && Path.IsPathFullyQualified(path) &&
        path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(path) : game.ExePath;

    internal static string BaseName(string exe, bool shared)
    {
        var parent = Path.GetDirectoryName(exe);
        var name = Path.GetFileName(parent) ?? "";
        if (shared || name.Length==0 || new[]{"game","games","downloads","desktop","bin","win32","win64","x64","x86","release","common"}
            .Contains(name,IgnoreCase) || IgnoreCase.Equals(parent,Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))
            || IgnoreCase.Equals(parent,Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)))
            name = Path.GetFileNameWithoutExtension(exe);
        name = string.Concat(name.Select(c=>char.IsControl(c)||Path.GetInvalidFileNameChars().Contains(c)?'_':c)).Trim().TrimEnd(' ','.');
        if (name.Length>56) name=name[..(char.IsHighSurrogate(name[55])?55:56)].TrimEnd(' ','.');
        if (name.Length==0) name="Game";
        if (Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])$",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase)) name="_"+name;
        return name;
    }

    private static bool SameOwner(string folder,string id) =>
        ValidCard(folder,id,FolderNumber(Path.GetFileName(folder)));

    private static bool ValidCard(string folder,string id,string required,string? alternate=null)
    {
        string file=Path.Combine(folder,"game.json");
        AppDataPaths.RejectReparsePoints(file);
        if (!File.Exists(file)||new FileInfo(file).Length>8_000_000) return false;
        using var meta = JsonDocument.Parse(AtomicDataRead.SnapshotText(file));
        return meta.RootElement.ValueKind==JsonValueKind.Object &&
            meta.RootElement.TryGetProperty("Id",out var value) && value.ValueKind==JsonValueKind.String && value.GetString()==id &&
            meta.RootElement.TryGetProperty("FolderId",out var number) && number.ValueKind==JsonValueKind.String &&
            number.GetString() is {} stored && (stored==required || stored==alternate);
    }

    // If a user renames the title portion of a folder, trust both identities,
    // never a matching display name or a numeric suffix on its own.
    private static bool Reconcile(Index index,Dictionary<string,RecentGame> games,
        IEnumerable<string> owners,HashSet<string> added)
    {
        bool renamed=false;
        ILookup<string,string>? available=null;
        foreach(var id in games.Keys.Concat(owners).Distinct())
        {
            if(added.Contains(id))continue;
            var path=At(index,id);
            AppDataPaths.RejectReparsePoints(path);
            if(SameOwner(path,id))continue;
            if(Directory.Exists(path)||File.Exists(path))throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");

            available??=Directory.EnumerateDirectories(GamesRoot)
                .Select(p=>Path.GetFileName(p)!).Where(n=>n.Length<=80&&Suffix.IsMatch(n))
                .ToLookup(n=>Suffix.Match(n).Groups[1].Value);
            var number=Suffix.Match(index.Homes[id]).Groups[1].Value;
            var found=available[number].Take(2).ToArray();
            if(found.Length==1&&SameOwner(Path.Combine(GamesRoot,found[0]),id))
            {
                index.Homes[id]=found[0];
                renamed=true;
                continue;
            }
            if(found.Length!=0||!games.TryGetValue(id,out var game))
                throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");

            // The entire home was moved out of this data root. Keep other cards
            // usable, retain the assigned ID and never restore stale text caches.
            TranslationStorage.WriteBytes(Path.Combine(path,"game.json"),CardData(game,index),overwrite:false);
            AppLog.Write("game-folders","Missing folder ["+number+"]. Recreated its metadata only.");
        }
        return renamed;
    }

    private static Index LoadIndex(bool upgrade=true)
    {
        string file=FolderIndex;
        AppDataPaths.RejectReparsePoints(file);
        if (!File.Exists(file))
        {
            if (File.Exists(file+".previous")) throw new IOException("游戏资料夹索引缺失，已保留备份。");
            return new(2,new(),new());
        }
        if (new FileInfo(file).Length>32*1024*1024) throw new InvalidDataException();
        var index=JsonSerializer.Deserialize<Index>(AtomicDataRead.SnapshotText(file));
        if (index is not {Version:1 or 2,Homes:not null,TextOwners:not null} || index.LastNumber is <0 or >999999 || index.Homes.Count>100000 || index.TextOwners.Count>200000)
            throw new InvalidDataException("游戏资料夹索引无效。");
        var used=new HashSet<string>();
        foreach(var (id,value) in index.Homes)
        {
            if(!Guid.TryParseExact(id,"N",out _) || string.IsNullOrWhiteSpace(value) || value.Length>80 ||
                value!=Path.GetFileName(value) || value.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                Suffix.Match(value) is not {Success:true} match || match.Groups[1].Length!=(index.Version==1?10:6) ||
                match.Groups[1].Value=="000000" || !used.Add(match.Groups[1].Value))
                throw new InvalidDataException("游戏资料夹名称或编号无效。");
        }
        foreach(var (key,id) in index.TextOwners)
            if(key.Length!=64||!key.All(Uri.IsHexDigit)||!index.Homes.ContainsKey(id))throw new InvalidDataException("译文归属记录无效。");
        if(!upgrade && index.Version!=2)throw new InvalidDataException();
        return index.Version==1?Renumber(index):index;
    }

    internal static void Start(Action<int,long>? progress=null)
    {
        lock(Gate)
        {
            if(Enabled)return;
            AppDataPaths.RejectReparsePoints(GamesRoot);
            Directory.CreateDirectory(GamesRoot);
            string file=Path.Combine(AppDataPaths.Root,"recent-games-v1","games.json");
            using var writer=new Mutex(false,@"Local\Fusion.GameLibrary."+CatalogPersistence182.Hash(Path.GetFullPath(file).ToUpperInvariant()));
            bool acquired;
            try { acquired=writer.WaitOne(1000); } catch(AbandonedMutexException) { acquired=true; }
            if(!acquired)throw new IOException("另一进程正在保存游戏库，请稍后重试。");
            try { StartLocked(progress); } finally { writer.ReleaseMutex(); }
        }
    }

    private static void StartLocked(Action<int,long>? progress)
    {
        var store=new RecentGameStore();
        if (!store.Writable) throw new IOException(store.Notice);
        try { LoadPreferences(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        { AppLog.Write("game-folders","Library settings not available for migration",ex); }
        SetUp(store.SnapshotAll(),null,progress)();
    }

    // Plan under the existing RecentGameStore writer mutex. Never route writers to
    // an incomplete migration, and do not update the live view for a failed commit.
    internal static Action? BeforeCommit(IReadOnlyCollection<RecentGame> games)
    {
        var old=Active;
        if (old==null) return null;
        lock(Gate) return SetUp(games,old);
    }

    private static Action SetUp(IReadOnlyCollection<RecentGame> games,View? old,Action<int,long>? progress=null)
    {
        var root=AppDataPaths.Root;
        var prior=old?.Index??LoadIndex();
        var index=new Index(2,new(prior.Homes),new(prior.TextOwners),prior.LastNumber);
        var byId=games.ToDictionary(x=>x.Id);
        var byExe=games.ToDictionary(x=>x.ExePath,x=>x.Id,IgnoreCase);
        var byOrigin=new Dictionary<string,string>(IgnoreCase);
        Sequence? sequence=null;
        var shared=games.GroupBy(x=>Path.GetDirectoryName(x.ExePath)??"",IgnoreCase)
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(IgnoreCase);
        var added=new HashSet<string>();
        foreach(var game in games)
        {
            if (index.Homes.ContainsKey(game.Id))
            {
                // A removed card has no live view. Verify the original owner before
                // republishing it, including on an explicit import from the same path.
                if(old!=null&&!old.Games.ContainsKey(game.Id))
                {
                    var home=At(index,game.Id);
                    if(!SameOwner(home,game.Id))throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
                    using var doc=JsonDocument.Parse(AtomicDataRead.SnapshotText(Path.Combine(home,"game.json")));
                    if(!IgnoreCase.Equals(doc.RootElement.GetProperty("ExePath").GetString(),game.ExePath))
                        throw new IOException("无法核实游戏资料夹的归属，已保留原数据。");
                }
                continue;
            }
            if (!Guid.TryParseExact(game.Id,"N",out _))throw new InvalidDataException();
            sequence??=new Sequence(index);
            index.Homes.Add(game.Id,sequence.Allocate(game.ExePath,game.Id,shared.Contains(Path.GetDirectoryName(game.ExePath)??"")));
            added.Add(game.Id);
        }
        // Prefer the primary card over another live card explicitly sharing its library.
        foreach(var game in games.OrderBy(g=>!IgnoreCase.Equals(Origin(g),g.ExePath)).ThenBy(g=>g.Id,StringComparer.Ordinal))
        {
            var origin=Origin(game);
            if (byOrigin.ContainsKey(origin)) continue;
            var key=Key(origin);
            if (!index.TextOwners.TryGetValue(key,out var owner))
            {
                owner=game.Id;
                index.TextOwners.Add(key,owner);
            }
            byOrigin[origin]=owner;
        }
        var renamed=old==null&&Reconcile(index,byId,byOrigin.Values,added);
        var view=new View(root,index,byId,byExe,byOrigin);
        var changed=games.Where(g=>old==null||old.Games.GetValueOrDefault(g.Id)!=g).ToArray();
        if(renamed||added.Count!=0||index.TextOwners.Count!=prior.TextOwners.Count||!File.Exists(FolderIndex))
        {
            var copy=new Migration(view,progress);
            foreach(var id in added)
            {
                var game=byId[id];
                var path=At(index,id);
                Directory.CreateDirectory(path);
                if (!SameOwner(path,id))
                    TranslationStorage.WriteBytes(Path.Combine(path,"game.json"),CardData(game,index),overwrite:false);
                copy.Card(game,path);
            }
            foreach(var (origin,owner) in byOrigin)
                if (!prior.TextOwners.ContainsKey(Key(origin)))copy.Text(origin,At(index,owner));
            copy.Finish(old==null);
            TranslationStorage.WriteJson(FolderIndex,index);
        }
        return ()=>
        {
            lock(Gate)
            {
                current=view;
                foreach(var game in changed)
                    SyncCard(game,view,old==null||!old.Games.TryGetValue(game.Id,out var priorGame)||
                        !IgnoreCase.Equals(priorGame.ExePath,game.ExePath));
            }
        };
    }

    private static string At(Index index,string id)=>Path.Combine(GamesRoot,index.Homes[id]);
    internal static string? ForId(string id,string? dataRoot=null)
    {
        var view=Active;
        if(view==null || dataRoot!=null&&!PortableDataStorage.Same(dataRoot,view.Root) || !view.Index.Homes.ContainsKey(id))return null;
        return At(view.Index,id);
    }

    internal static string? ForExe(string exe)
    {
        var view=Active;
        return view!=null && view.ByExe.TryGetValue(Path.GetFullPath(exe),out var id)?At(view.Index,id):null;
    }

    internal static string? TextForOrigin(string origin)
    {
        var view=Active;
        return view!=null&&view.ByOrigin.TryGetValue(Path.GetFullPath(origin),out var id)
            ? Path.Combine(At(view.Index,id),"translations") : null;
    }

    internal static string? ExportsFor(string textRoot)
    {
        if(Active is not {} view)return null;
        var relative=Path.GetRelativePath(GamesRoot,textRoot).Split(Path.DirectorySeparatorChar);
        if(relative.Length<2 || !IgnoreCase.Equals(relative[1],"translations") ||
            !view.TextHomes.Contains(relative[0]))return null;
        return Path.Combine(GamesRoot,relative[0],"exports");
    }

    internal static bool TextHome(string value) => Active?.TextHomes.Contains(value)==true;
    internal static string Artwork(string root,string id,string name)
    {
        if (ForId(id) is not { } path)return Path.Combine(root,name);
        string file=Path.Combine(path,"artwork",name);
        AppDataPaths.RejectReparsePoints(file);
        return file;
    }

    internal static string? ChildOfExe(string exe,string child) =>
        ForExe(exe) is { } home ? Path.Combine(home,child) : null;
}
