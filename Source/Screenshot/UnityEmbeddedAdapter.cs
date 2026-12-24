using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed record UnityEmbeddedGame(string ExePath,string Root,string DataRoot,string Backend,string Architecture,string UnityVersion);
internal static partial class UnityEmbeddedAdapter
{
    private const string LedgerName=".fusion-unity-embedded-install.json";
    internal sealed record InstalledFile(string Path,string Hash,bool Owned);
    internal sealed record InstallLedger(int Version,string ExePath,string Backend,string Architecture,InstalledFile[] Files,bool Transferred=false,bool PrivateLoader=false);
    internal static UnityEmbeddedGame? Detect(string exe)
    {
        if(!File.Exists(exe)||!exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return null;
        exe=Path.GetFullPath(exe);string root=Path.GetDirectoryName(exe)!;
        string? data=EngineStructureDetection.UnityDataDirectory(root,Path.GetFileNameWithoutExtension(exe));if(data is null)return null;
        string backend=File.Exists(Path.Combine(root,"GameAssembly.dll"))?"IL2CPP":HasMonoStructure(root,data)?"Mono":"";
        if(backend.Length==0)return null;
        string architecture="";
        try{using var stream=File.OpenRead(exe);using var reader=new BinaryReader(stream);if(stream.Length<64||reader.ReadUInt16()!=0x5a4d)return null;stream.Position=60;int offset=reader.ReadInt32();if(offset<64||offset>stream.Length-6)return null;stream.Position=offset;if(reader.ReadUInt32()!=0x4550)return null;architecture=reader.ReadUInt16()switch{0x8664=>"x64",0x14c=>"x86",_=>""};}catch(IOException){return null;}
        if(architecture.Length==0)return null;
        string version="unknown";foreach(var path in new[]{Path.Combine(data,"globalgamemanagers"),Path.Combine(data,"data.unity3d")})
            if(File.Exists(path))try{using var stream=File.OpenRead(path);byte[] head=new byte[Math.Min(stream.Length,4096)];stream.ReadExactly(head);var found=Regex.Match(Encoding.ASCII.GetString(head),@"(?:20\d{2}|[5-9]\d{0,3})\.\d+\.\d+[abfp]\d+");if(found.Success){version=found.Value;break;}}catch(IOException){}
        return new(exe,root,data,backend,architecture,version);
    }
    private static bool HasMonoStructure(string root,string data)
    {
        string managed=Path.Combine(data,"Managed");
        if(File.Exists(Path.Combine(managed,"Assembly-CSharp.dll"))||File.Exists(Path.Combine(managed,"Game.dll")))return true;
        // Assembly-definition projects may have neither conventional game assembly.
        // Require both Unity managed assemblies and an actual Mono runtime layout.
        if(!File.Exists(Path.Combine(managed,"UnityEngine.dll"))&&!File.Exists(Path.Combine(managed,"UnityEngine.CoreModule.dll")))return false;
        return new[]{Path.Combine(root,"MonoBleedingEdge","EmbedRuntime","mono-2.0-bdwgc.dll"),Path.Combine(root,"MonoBleedingEdge","EmbedRuntime","mono-2.0-sgen.dll"),Path.Combine(root,"Mono","EmbedRuntime","mono.dll"),Path.Combine(data,"Mono","mono.dll")}.Any(File.Exists);
    }
    internal static bool HasRecord(string exe)=>Detect(exe)is{} game&&File.Exists(Path.Combine(game.Root,LedgerName));
    internal static string InspectionStamp(string exe)
    {
        var game=Detect(exe);if(game is null)return "not-unity";
        try{var ledger=ReadLedger(game);if(ledger is null)return "not-installed";var record=new FileInfo(Path.Combine(game.Root,LedgerName));var stamp=new StringBuilder().Append(record.Length).Append(':').Append(record.LastWriteTimeUtc.Ticks);
            foreach(var item in ledger.Files){var file=new FileInfo(SafePath(game.Root,item.Path));stamp.Append('|').Append(item.Path).Append(':').Append(file.Exists?file.Length:-1).Append(':').Append(file.Exists?file.LastWriteTimeUtc.Ticks:0);}return stamp.ToString();}
        catch{return "invalid-install-record";}
    }
    private static readonly Lazy<HashSet<string>> CurrentPluginHashes=new(()=>
    {
        var hashes=new HashSet<string>(StringComparer.Ordinal);
        var assembly=typeof(UnityEmbeddedAdapter).Assembly;
        foreach(string name in assembly.GetManifestResourceNames().Where(n=>n.StartsWith("Fusion.UnityEmbedded",StringComparison.Ordinal)&&n.EndsWith(".zip",StringComparison.Ordinal)))
        {
            using var bytes=assembly.GetManifestResourceStream(name)!;
            using var zip=new ZipArchive(bytes,ZipArchiveMode.Read);
            if(zip.GetEntry(FusionPluginPrefix+"FusionUnityEmbedded.dll") is not {} entry)continue;
            using var file=entry.Open();
            hashes.Add(Convert.ToHexString(SHA256.HashData(file)));
        }
        return hashes;
    });
    internal static bool IsInstalled(string exe)
    {
        var game=Detect(exe);if(game is null)return false;
        try{var ledger=ReadLedger(game);return ledger is not null&&!ledger.Transferred&&ledger.Files.Length>0&&ledger.Files.Where(f=>f.Path.Replace(Path.DirectorySeparatorChar,'/').Equals(FusionPluginPrefix+"FusionUnityEmbedded.dll",StringComparison.OrdinalIgnoreCase)).All(f=>CurrentPluginHashes.Value.Contains(f.Hash))&&ledger.Files.All(f=>File.Exists(SafePath(game.Root,f.Path))&&Hash(SafePath(game.Root,f.Path))==f.Hash);}catch{return false;}
    }
    private static InstallLedger? TransferredPlugin(UnityEmbeddedGame game)
    {
        const string relative=FusionPluginPrefix+"FusionUnityEmbedded.dll";
        if(File.Exists(SafePath(game.Root,LedgerName)))return null;
        string path=SafePath(game.Root,relative);
        if(!File.Exists(path)||new FileInfo(path).Length>96*1024*1024)return null;
        string hash=Hash(path);
        if(!ArchivedTranslationComponents.UnityPlugins.Contains(hash)&&!CurrentPluginHashes.Value.Contains(hash))return null;
        // Shared loader files have independent owners. Only the matched plugin is adopted.
        return new(1,game.ExePath,game.Backend,game.Architecture,[new(relative,hash,true)],true);
    }
    internal static bool HasTransferred(string exe)
    {
        try{return Detect(exe) is {} game&&TransferredPlugin(game)!=null;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal static void Install(string exe)
    {
        var game=Detect(exe)??throw new IOException("未识别 Unity 桌面游戏。");EnsureStopped(game);
        RecoverUpdate(game); CheckCompatibility(game);
        if(HasRecord(exe)){_=ReadLedger(game);GameRelocation.Backup(Path.Combine(game.Root,LedgerName));}
        UnityLegacyMigration.Recover(game.ExePath,IsInstalled(game.ExePath));
        using var migration=UnityLegacyMigration.Begin(game.ExePath);
        if(TransferredPlugin(game) is {} previous)
        {
            string source=SafePath(game.Root,previous.Files[0].Path);
            string archive=SafePath(game.Root,".fusion-unity-backups/transferred-"+Guid.NewGuid().ToString("N")+"/FusionUnityEmbedded.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            File.Copy(source,archive);
            if(Hash(archive)!=previous.Files[0].Hash)throw new IOException("组件备份失败，未安装。");
            PortableDataStorage.WriteJson(SafePath(game.Root,LedgerName),previous);
        }
        string pluginRoot=Path.Combine(game.Root,"BepInEx","plugins");
        if(Directory.Exists(pluginRoot)&&Directory.EnumerateFiles(pluginRoot,"*.dll",SearchOption.AllDirectories).Any(p=>Regex.IsMatch(Path.GetFileName(p),"AutoTranslator|MGITranslator|CloudMeadowTranslator|FusionUnityEmbedded",RegexOptions.IgnoreCase)&&
            !(HasRecord(exe)&&string.Equals(p,Path.Combine(pluginRoot,"FusionUnityEmbedded","FusionUnityEmbedded.dll"),StringComparison.OrdinalIgnoreCase))))
            throw new EmbeddedCompatibilityException("此游戏已有其他内嵌翻译插件，请在独立干净副本中使用通用翻译，避免同时替换文字。");
        if(Directory.Exists(Path.Combine(game.Root,"ReiPatcher"))||Directory.EnumerateFiles(game.Root,"*AutoTranslator*.ini",SearchOption.TopDirectoryOnly).Any())throw new EmbeddedCompatibilityException("检测到 ReiPatcher／自动翻译安装痕迹；为保留已有汉化，本次未接入。请使用独立干净副本；反复重启不能消除此冲突。");
        InstallPayload(game);
        migration.Commit();
    }
    internal static void Restore(string exe)
    {
        var game=Detect(exe)??throw new IOException("未识别 Unity 游戏。");EnsureStopped(game);RecoverUpdate(game);var ledger=ReadLedger(game)??throw new IOException("没有此通用翻译组件的安装记录。");
        var owned=ledger.Files.Where(f=>f.Owned).ToArray();
        foreach(var file in owned){string path=SafePath(game.Root,file.Path);if(File.Exists(path)&&Hash(path)!=file.Hash)throw new IOException("安装后文件已变化，未删除："+file.Path);}
        var generated=LoaderOutputs(game,ledger);
        GameRelocation.Backup(Path.Combine(game.Root,LedgerName));
        // Verify and back up the entire cleanup plan before removing the first file.
        foreach(var item in generated)GameRelocation.Backup(item.Path);
        foreach(var file in owned){string path=SafePath(game.Root,file.Path);if(File.Exists(path))File.Delete(path);}
        foreach(var item in generated)
            if(File.Exists(item.Path)&&Hash(item.Path)==item.Hash)File.Delete(item.Path);
        if(generated.Count>0)
            foreach(var name in new[]{"cache","config","patchers","plugins","interop","unity-libs","core"})
                RemoveEmpty(SafePath(game.Root,"BepInEx/"+name));
        foreach(var file in owned)RemoveEmpty(Path.GetDirectoryName(SafePath(game.Root,file.Path))!);
        File.Delete(Path.Combine(game.Root,LedgerName));
        void RemoveEmpty(string directory)
        {
            for(string? p=directory;p!=null&&p.StartsWith(game.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);p=Path.GetDirectoryName(p))
            {
                AppDataPaths.RejectReparsePoints(p);
                if(!Directory.Exists(p)||Directory.EnumerateFileSystemEntries(p).Any())break;
                Directory.Delete(p);
            }
        }
    }
    internal static InstallLedger? ReadLedger(UnityEmbeddedGame game)
    {
        string file=Path.Combine(game.Root,LedgerName);if(!File.Exists(file))return null;
        if(new FileInfo(file).Length>1024*1024)throw new IOException("安装记录超过限制。");
        var ledger=JsonSerializer.Deserialize<InstallLedger>(File.ReadAllText(file));
        if(ledger is null||ledger.Version!=1||string.IsNullOrWhiteSpace(ledger.ExePath)||!Path.IsPathFullyQualified(ledger.ExePath)||ledger.Backend!=game.Backend||ledger.Architecture!=game.Architecture||ledger.Files is null||ledger.Files.Length==0||ledger.Files.Length>512)throw new IOException("安装记录与当前游戏不一致。");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in ledger.Files)
            if(item is null||string.IsNullOrEmpty(item.Path)||!paths.Add(SafePath(game.Root,item.Path))||!Regex.IsMatch(item.Hash??"","^[A-Fa-f0-9]{64}$"))throw new IOException("组件安装记录包含无效或重复文件。");
        if(!string.Equals(ledger.ExePath,game.ExePath,StringComparison.OrdinalIgnoreCase))
        {
            // Never resolve a path under the old installation. Validate the actual
            // plugin as metadata and limit owned paths to the shipped layout.
            string plugin=FusionPluginPrefix+"FusionUnityEmbedded.dll";
            using var payload=UnityEmbeddedPayload.Open(game.Backend,game.Architecture);
            using var archive=new ZipArchive(payload,ZipArchiveMode.Read);
            var layout=archive.Entries.Select(e=>e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool found=false;
            foreach(var entry in ledger.Files)
            {
                string name=entry.Path.Replace('\\','/');
                string actual=SafePath(game.Root,name);
                if(entry.Owned&&!layout.Contains(name)||!File.Exists(actual)||Hash(actual)!=entry.Hash)
                    throw new IOException(UiLanguage.Text("安装记录与当前游戏不一致。"));
                if(name==plugin&&entry.Owned)
                {
                    using var stream=File.OpenRead(actual);
                    found=UnityEmbeddedLoaderMetadata.Identity(stream).Name=="FusionUnityEmbedded";
                }
            }
            if(!found)throw new IOException(UiLanguage.Text("安装记录与当前游戏不一致。"));
            return ledger with{ExePath=game.ExePath};
        }
        return ledger;
    }
    private static string SafePath(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.Contains(':'))throw new IOException("不安全的组件路径。");string full=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("组件路径越界。");
        if(File.Exists(full)&&(File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)throw new IOException("组件目标是文件链接。");
        for(string? current=Path.GetDirectoryName(full);current is not null&&current.Length>=root.Length;current=Path.GetDirectoryName(current))if(Directory.Exists(current)&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new IOException("组件目标包含目录链接。");
        return full;
    }
    private static string Hash(string file){using var input=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(input));}
    private static void EnsureStopped(UnityEmbeddedGame game)
    {
        if(FusionAdapterInstaller.ProcessState(new GameInfo(game.ExePath,"","Unity "+game.Backend,"","",SupportLevel.Candidate,game.DataRoot))!=FusionGameProcessState.Stopped)throw new IOException("请先退出此游戏，再安装或恢复内嵌翻译组件。");
    }
}
