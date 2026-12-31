using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed record StorageFile(string Name,DataPart Part,long Bytes,long Stamp);
internal sealed record FolderContents(StorageFile[] Files,string[] Roots,long Bytes,bool Unsafe)
{
    internal long Size(DataPart parts)=>Files.Where(f=>(f.Part&parts)!=0).Sum(f=>f.Bytes);
}
internal sealed record StorageRow(RecentGame? Game,string Home,string Label,int Section,
    FolderContents Contents,DataPart Blocked,RemovedImport? Removed=null)
{
    internal bool Missing=>Section==1;
    internal string Id=>Game?.Id??"";
    internal long Bytes=>Contents.Bytes;
    internal string Location=>Game?.ExePath??Home;
}

internal static partial class FusionGameFolders
{
    internal static readonly DataPart[] Groups=[DataPart.Text,DataPart.Art,DataPart.Options,DataPart.Notes,DataPart.Media,DataPart.Card];
    internal static string PartName(DataPart part)=>UiLanguage.Text(part switch {
        DataPart.Text=>"译文与导出",DataPart.Art=>"封面和图标",DataPart.Options=>"游戏设置",
        DataPart.Notes=>"游戏笔记",DataPart.Media=>"截图与录像",DataPart.Card=>"卡片资料",_=>"其他"});
    internal static string PartNames(DataPart parts)=>string.Join(" · ",Groups.Where(x=>(x&parts)!=0).Select(PartName));
    internal static string Amount(long bytes)=>bytes<1024?bytes+" B":bytes<1048576?(bytes/1024d).ToString("0.#")+" KB":
        bytes<1073741824?(bytes/1048576d).ToString("0.##")+" MB":(bytes/1073741824d).ToString("0.##")+" GB";
    internal static string RecoveryRoot=>Path.Combine(AppDataPaths.Root,"storage-recovery");

    internal static DataPart Classify(string name)
    {
        if(name.EndsWith(".previous",StringComparison.Ordinal))name=name[..^9];
        return name switch {
            "translations" or "exports"=>DataPart.Text,
            "artwork"=>DataPart.Art,
            "settings.json" or "language.json" or "language.packs.json" or "fonts"=>DataPart.Options,
            "notes"=>DataPart.Notes,
            "screenshots" or "videos" or "media"=>DataPart.Media,
            "game.json" or "library.json"=>DataPart.Card,
            _=>DataPart.None};
    }
    private static bool Allowed(string name,DataPart part,string id)
    {
        string leaf=Path.GetFileName(name);
        string ext=Path.GetExtension(leaf).ToLowerInvariant();
        if(leaf.Contains(':')||leaf.EndsWith('.')||leaf.EndsWith(' '))return false;
        if(leaf.EndsWith(".previous",StringComparison.Ordinal))ext=Path.GetExtension(leaf[..^9]).ToLowerInvariant();
        return part switch{
            DataPart.Card=>ext==".json",
            DataPart.Text=>ext is ".json" or ".sha256" or ".context-review" or ".proof" ||
                ext==".zip"&&Path.GetDirectoryName(name)==@"translations\translation-review-backups",
            DataPart.Art=>leaf.StartsWith(id+".",StringComparison.Ordinal)&&ext is ".png" or ".jpg",
            DataPart.Options=>ext is ".json" or ".ttf" or ".otf" or ".ttc" or ".woff2",
            DataPart.Notes=>leaf is "notes.json" or "notes.json.previous",
            DataPart.Media=>leaf==".fusion-game-id"||ext is ".png" or ".jpg" or ".jpeg" or ".mp4" or ".webm" or ".mkv" or ".avi" or ".json",
            _=>false};
    }

    private static void SafePath(string path)
    {
        AppDataPaths.RejectReparsePoints(path);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("游戏资料包含目录链接，已停止整理。");
    }
    private static FolderContents Measure(string path,string id,CancellationToken token=default)
    {
        var files=new List<StorageFile>();var roots=new List<string>();bool blocked=false;
        void Visit(DirectoryInfo dir,DataPart group,int depth)
        {
            if(depth>64)throw new IOException("游戏资料目录层级过深。");
            foreach(var item in dir.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("游戏资料包含目录链接，已停止整理。");
                var part=depth==0?Classify(item.Name):group;
                if(depth==0)
                {
                    roots.Add(item.Name);
                    if(part==DataPart.None||(item is DirectoryInfo)==item.Name.Contains('.'))blocked=true;
                }
                if(item is DirectoryInfo sub){Visit(sub,part,depth+1);continue;}
                var file=(FileInfo)item;
                var rel=Path.GetRelativePath(path,file.FullName);
                if(id.Length!=0&&!Allowed(rel,part,id)&&!(rel==@"notes\notes.json.lock"&&file.Length==0))blocked=true;
                if(id.Length!=0&&file.Name==".fusion-game-id"&&(file.Length>128||File.ReadAllText(file.FullName).Trim()!=id))blocked=true;
                files.Add(new(rel,part,file.Length,file.LastWriteTimeUtc.Ticks));
            }
        }
        SafePath(path);
        Visit(new DirectoryInfo(path),DataPart.None,0);
        return new(files.ToArray(),roots.ToArray(),files.Sum(x=>x.Bytes),blocked);
    }
    private static FolderContents TryMeasure(string home,string id,CancellationToken token)
    {
        try{return Measure(home,id,token);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {return new([],[],0,true);}
    }
    private static IEnumerable<string> KeysFor(RecentGame game)=>
        new[]{game.ExePath,Origin(game)}.Concat(game.FormerPaths??[]).Where(p=>!string.IsNullOrWhiteSpace(p))
        .Select(p=>Path.GetFullPath(p).ToUpperInvariant()).Distinct(IgnoreCase);

    private static HashSet<string> LinkedIds()
    {
        var path=Path.Combine(AppDataPaths.Root,"translation-version-links.json");
        AppDataPaths.RejectReparsePoints(path);
        if(!File.Exists(path))return [];
        var pairs=JsonSerializer.Deserialize<TranslationVersionLinks.Link[]>(AtomicDataRead.SnapshotText(path))??throw new InvalidDataException();
        return pairs.SelectMany(p=>new[]{p.A.GameId,p.B.GameId}).ToHashSet();
    }

    private static DataPart Protection(RecentGame game,IReadOnlyList<RecentGame> all,View view,HashSet<string> links)
    {
        var denied=DataPart.None;
        var others=all.Where(g=>g.Id!=game.Id).ToArray();
        bool hasOwner=view.Index.TextOwners.TryGetValue(Key(Origin(game)),out var owner);
        if(!hasOwner||owner!=game.Id||links.Contains(game.Id)||others.Any(g=>
            view.Index.TextOwners.GetValueOrDefault(Key(Origin(g)))==game.Id||IgnoreCase.Equals(Origin(g),Origin(game))))
            denied|=DataPart.Text;
        var paths=KeysFor(game).ToHashSet(IgnoreCase);
        if(others.Any(g=>KeysFor(g).Any(paths.Contains)))denied|=DataPart.Options;
        if(denied!=0)denied|=DataPart.Card;
        return denied;
    }

    internal static StorageRow[] Inspect(RecentGameStore store,CancellationToken token=default)
    {
        var view=Active??throw new IOException(FusionPortableLayout.Incompatible);
        var rows=new List<StorageRow>();
        var active=store.SnapshotAll();var removed=store.Imports.Removed;var old=store.HistoricalCards();
        var all=active.Concat(removed.Select(r=>r.Game)).Concat(old).ToArray();
        var ids=all.Select(g=>g.Id).ToHashSet();
        var links=LinkedIds();
        bool ambiguous=ids.Count!=all.Length||ids.Count!=view.Index.Homes.Count;
        var seen=new HashSet<string>(IgnoreCase);
        foreach(var g in all)
        {
            token.ThrowIfCancellationRequested();
            if(!view.Index.Homes.TryGetValue(g.Id,out var name))continue;
            var home=At(view.Index,g.Id);seen.Add(name);
            var held=removed.FirstOrDefault(r=>r.Game.Id==g.Id);
            int section=held!=null?held.Plan!=null?5:2:old.Any(o=>o.Id==g.Id)?3:File.Exists(g.ExePath)?0:1;
            var contents=TryMeasure(home,g.Id,token);
            var blocked=contents.Unsafe||ambiguous?DataPart.All:Protection(g,all,view,links);
            try{if(!SameOwner(home,g.Id))blocked=DataPart.All;}
            catch(Exception e)when(e is IOException or ArgumentException or JsonException or UnauthorizedAccessException){blocked=DataPart.All;}
            rows.Add(new(g,home,name,section,contents,blocked,held));
        }
        void Extra(string path,int section)
        {
            if(!Directory.Exists(path))return;
            rows.Add(new(null,path,Path.GetFileName(path),section,TryMeasure(path,"",token),DataPart.All));
        }
        foreach(var p in Directory.EnumerateDirectories(GamesRoot))
            if(!seen.Contains(Path.GetFileName(p)))Extra(p,3);
        string exports=Path.Combine(view.Root,"exports");
        AppDataPaths.RejectReparsePoints(exports);
        if(Directory.Exists(exports))foreach(var p in Directory.EnumerateDirectories(exports))Extra(p,3);
        Extra(RecoveryRoot,3);
        foreach(var name in new[]{"cache","temp"})Extra(Path.Combine(view.Root,name),4);
        return rows.OrderByDescending(r=>r.Bytes).ThenBy(r=>r.Label,IgnoreCase).ToArray();
    }
}

