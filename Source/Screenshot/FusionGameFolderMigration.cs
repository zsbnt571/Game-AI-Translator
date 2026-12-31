using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static partial class FusionGameFolders
{
    // Only copies into a new location. Never renames, deletes, or edits the source.
    // Retrying a partial copy accepts only files with the same content. Mutable
    // exports must be preserved even when they differ from the last export digest.
    private sealed class Migration(View view,Action<int,long>? progress)
    {
        private readonly string root=view.Root;
        private readonly HashSet<string> exported=new(IgnoreCase);
        private readonly Dictionary<(string,string),string> media=new();
        private readonly Dictionary<string,HashSet<string>> exportOwners=new(IgnoreCase);
        private long bytes;
        private int count, cards, textSets, matched, unassigned;
        private bool readMedia;
        private static readonly HashSet<string> TextDirectories=new(
            ["translations","translations-labels","labels","observations","catalog-scan-182","catalog-versions-182",
             "source-origins","translation-workspace","translation-content","translation-review-backups",
             "character-profiles","linked-originals","generic-test","rpg-startup-validation"],IgnoreCase);
        private static readonly string[] TextFiles=["translation-files-index.json","machine-cache-reset.json",
            "mixed-translation.json","translation-route.json","translate-bundled-language.json","confirmed-resource-language.json"];

        private static void Checked(string path)
        {
            AppDataPaths.RejectReparsePoints(path);
            if ((File.Exists(path)||Directory.Exists(path)) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("游戏资料包含目录链接，已停止整理。");
        }
        private static bool Matches(string first,string second)
        {
            if (new FileInfo(first).Length!=new FileInfo(second).Length)return false;
            using var a=File.OpenRead(first);
            using var b=File.OpenRead(second);
            return SHA256.HashData(a).SequenceEqual(SHA256.HashData(b));
        }

        private void CopyFile(string from,string to)
        {
            Checked(from);
            if(!File.Exists(from))return;
            Checked(to);
            if (!File.Exists(to))
            {
                var directory=Path.GetDirectoryName(to)!;
                Directory.CreateDirectory(directory);
                var temp=Path.Combine(directory,"."+Guid.NewGuid().ToString("N")+".pending");
                try
                {
                    File.Copy(from,temp,false);
                    if(!Matches(from,temp))throw new IOException("游戏资料复制校验失败，原文件已保留。");
                    File.Move(temp,to,false);
                }
                finally{if(File.Exists(temp))File.Delete(temp);}
            }
            else if(!Matches(from,to))throw new IOException("游戏资料夹中已有不同的文件，两个文件均已保留。");
            count++;
            bytes+=new FileInfo(from).Length;
            progress?.Invoke(count,bytes);
        }
        private void CopyTree(string from,string to,int depth=0)
        {
            Checked(from);
            if (!Directory.Exists(from))return;
            if (depth>64) throw new IOException("游戏资料目录层级过深。");
            Checked(to);
            Directory.CreateDirectory(to);
            foreach(var item in new DirectoryInfo(from).EnumerateFileSystemInfos())
            {
                if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("游戏资料包含目录链接，已停止整理。");
                string target=Path.Combine(to,item.Name);
                if(item is DirectoryInfo)CopyTree(item.FullName,target,depth+1);
                else CopyFile(item.FullName,target);
            }
        }

        private void ReadMedia()
        {
            if(readMedia)return;
            readMedia=true;
            foreach(string kind in new[]{"screenshot","video"})
            {
                var parent=Path.Combine(root,kind);
                Checked(parent);
                if (!Directory.Exists(parent))continue;
                foreach(var entry in Directory.EnumerateDirectories(parent))
                {
                    string marker=Path.Combine(entry,".fusion-game-id");
                    Checked(marker);
                    if(!File.Exists(marker)||new FileInfo(marker).Length>128)continue;
                    string id=File.ReadAllText(marker).Trim();
                    if(!Guid.TryParseExact(id,"N",out _))continue;
                    if(!media.TryAdd((kind,id),entry))throw new IOException("同一游戏有多个媒体目录，已保留原文件。");
                }
            }
        }

        internal void Card(RecentGame game,string home)
        {
            ReadMedia();
            foreach(var name in new[]{game.Icon,game.Cover})
            {
                if(string.IsNullOrEmpty(name))continue;
                if(!name.StartsWith(game.Id+".",StringComparison.Ordinal)||name!=Path.GetFileName(name))throw new InvalidDataException();
                CopyFile(Path.Combine(root,"recent-games-v1",name),Path.Combine(home,"artwork",name));
            }
            foreach(var suffix in new[]{"",".previous"})
                CopyFile(Path.Combine(root,"game-notes-v1",game.Id+".json"+suffix),Path.Combine(home,"notes","notes.json"+suffix));
            foreach(var (kind,folder) in new[]{("screenshot","screenshots"),("video","videos")})
                if(media.TryGetValue((kind,game.Id),out var path))CopyTree(path,Path.Combine(home,folder));
            CopyTree(Path.Combine(root,"game-media",game.Id),Path.Combine(home,"media"));
            var paths=new[]{game.ExePath}.Concat(game.FormerPaths??[]).Where(p=>!string.IsNullOrEmpty(p)
                &&Path.IsPathFullyQualified(p)&&p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)).Distinct(IgnoreCase).ToArray();
            var fonts=paths.Select(p=>Path.Combine(root,"game-fonts",Key(p))).FirstOrDefault(Directory.Exists);
            if(fonts!=null)CopyTree(fonts,Path.Combine(home,"fonts"));
            foreach(string extension in new[]{".json",".packs.json"})
            {
                var language=paths.Select(p=>Path.Combine(root,"source-languages",Key(p)+extension)).FirstOrDefault(File.Exists);
                if(language==null)continue;
                foreach(var suffix in new[]{"",".previous"})
                    CopyFile(language+suffix,Path.Combine(home,"language"+extension+suffix));
            }
            cards++;
        }

        internal void Text(string origin,string home)
        {
            var from=Path.Combine(root,"game-data-adapters",Key(origin));
            Checked(from);
            if(!Directory.Exists(from))return;
            string destination=Path.Combine(home,"translations");
            foreach(var child in new DirectoryInfo(from).EnumerateFileSystemInfos())
            {
                string target=Path.Combine(destination,child.Name);
                if(child is DirectoryInfo)
                {
                    if(TextDirectories.Contains(child.Name)||child.Name.StartsWith("transferred-",StringComparison.OrdinalIgnoreCase))
                        CopyTree(child.FullName,target);
                }
                else if(TextFiles.Any(name=>IgnoreCase.Equals(child.Name,name)||child.Name.StartsWith(name+".",StringComparison.OrdinalIgnoreCase)))
                    CopyFile(child.FullName,target);
            }
            textSets++;
            // Include every indexed generation so a reset or user-edited file is never silently lost.
            foreach(var file in Directory.Exists(destination)?Directory.EnumerateFiles(destination,
                "translation-files-index.json",new EnumerationOptions{ RecurseSubdirectories=true,MaxRecursionDepth=5,
                    IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint }):[])
            {
                Checked(file);
                if(new FileInfo(file).Length>16*1024*1024)throw new InvalidDataException();
                using var index=JsonDocument.Parse(File.ReadAllBytes(file));
                string? name=index.RootElement.GetProperty("Folder").GetString();
                if(string.IsNullOrWhiteSpace(name)||name!=Path.GetFileName(name)||name is "." or ".."||
                    name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith(' ')||name.EndsWith('.'))throw new InvalidDataException();
                if (!exportOwners.TryGetValue(name,out var owners))exportOwners.Add(name,owners=new(IgnoreCase));
                owners.Add(home);
            }
        }

        internal void Finish(bool startup)
        {
            bool first = startup && !File.Exists(FolderIndex);
            var candidates=new List<string>{Path.Combine(root,"译文")};
            if(PortableDataStorage.Same(root,FusionPortableLayout.DefaultData) && !AiStoragePaths147.IsIsolated)
                candidates.Add(Path.Combine(FusionPortableLayout.Home,"译文"));
            var detached=Path.Combine(root,"exports");
            if(!first)candidates.Insert(0,detached);
            foreach(var path in candidates)
            {
                Checked(path);
                if(!Directory.Exists(path))continue;
                foreach(var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if (item is DirectoryInfo && exportOwners.TryGetValue(item.Name,out var homes) && homes.Count==1)
                    {
                        var export=Path.Combine(homes.Single(),"exports",item.Name);
                        CopyTree(item.FullName,export);
                        if(exported.Add(item.Name))matched++;
                    }
                    else if(first)
                    {
                        var fallback=Path.Combine(detached,item.Name);
                        if(item is DirectoryInfo)CopyTree(item.FullName,fallback);
                        else CopyFile(item.FullName,fallback);
                        unassigned++;
                    }
                }
            }
            if(first)
            {
                var result=new {Version=1,Games=cards,TextLibraries=textSets,Exports=matched,
                    UnassignedExports=unassigned,VerifiedFiles=count,VerifiedBytes=bytes,OriginalsPreserved=true};
                TranslationStorage.WriteJson(Path.Combine(root,"library","folder-migration.json"),result);
            }
        }
    }
}
