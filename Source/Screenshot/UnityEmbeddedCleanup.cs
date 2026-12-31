using System.IO.Compression;
using System.Security.Cryptography;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static partial class UnityEmbeddedAdapter
{
    // Legacy receipts predate PrivateLoader. A borrowed loader, a single
    // plug-in receipt and an explicit false flag never establish ownership.
    private static bool PrivateInstallation(UnityEmbeddedGame game,InstallLedger ledger)
    {
        if(ledger.Transferred||ledger.Files.Any(f=>!f.Owned))return false;
        var names=ledger.Files.Select(x=>x.Path.Replace('\\','/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(!names.IsSupersetOf(["doorstop_config.ini","winhttp.dll",".doorstop_version",
            FusionPluginPrefix+"FusionUnityEmbedded.dll",
            game.Backend=="Mono"?"BepInEx/core/BepInEx.dll":"BepInEx/core/BepInEx.Core.dll"]))return false;
        if(ledger.PrivateLoader)return true;
        using var json=JsonDocument.Parse(File.ReadAllBytes(SafePath(game.Root,LedgerName)));
        if(json.RootElement.TryGetProperty(nameof(InstallLedger.PrivateLoader),out _))return false;
        if(ledger.Files.Any(f=>!File.Exists(SafePath(game.Root,f.Path))))return false;
        using var plugin=File.OpenRead(SafePath(game.Root,FusionPluginPrefix+"FusionUnityEmbedded.dll"));
        return UnityEmbeddedLoaderMetadata.Identity(plugin).Name=="FusionUnityEmbedded";
    }

    private static List<(string Path,string Hash)> LoaderOutputs(UnityEmbeddedGame game,InstallLedger ledger)
    {
        try
        {
            if(!PrivateInstallation(game,ledger))return [];
            string root=SafePath(game.Root,"BepInEx");
            AppDataPaths.RejectReparsePoints(root);
            if(!Directory.Exists(root))return [];
            var claimed=ledger.Files.Select(f=>SafePath(game.Root,f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pending=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var dirs=new Stack<string>();
            dirs.Push(root);
            int entries=0;
            while(dirs.TryPop(out var folder))
            {
                foreach(string f in Directory.EnumerateFileSystemEntries(folder))
                {
                    if(++entries>4096)return [];
                    var attributes=File.GetAttributes(f);
                    if(attributes.HasFlag(FileAttributes.ReparsePoint))return [];
                    if(attributes.HasFlag(FileAttributes.Directory)){dirs.Push(f);continue;}
                    if(!claimed.Contains(f))pending.Add(Path.GetRelativePath(root,f).Replace('\\','/'),f);
                }
            }
            bool legacy=!ledger.PrivateLoader;
            var generated=new List<(string Path,string Hash)>();
            // Historical ownership requires evidence of a Fusion-only run too.
            if(legacy&&(!pending.TryGetValue("LogOutput.log",out var log)||!FusionLoaderLog(log)))return [];
            var interop=pending.Where(p=>p.Key.StartsWith("interop/",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(interop.Length>0)
            {
                if(game.Backend!="IL2CPP"||!InteropSet(pending,interop))return [];
                foreach(var (name,path) in interop){generated.Add((path,Hash(path)));pending.Remove(name);}
            }
            var libraries=pending.Where(p=>p.Key.StartsWith("unity-libs/",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(libraries.Length>0)
            {
                if(interop.Length==0||!UnityLibrarySet(libraries))return [];
                foreach(var (name,path) in libraries){generated.Add((path,Hash(path)));pending.Remove(name);}
            }
            foreach(var (name,path) in pending)
            {
                bool clean=name switch
                {
                    "LogOutput.log" or "LogOutput.log.1"=>FusionLoaderLog(path),
                    "ErrorLog.log"=>new FileInfo(path).Length==0||
                        ledger.PrivateLoader&&game.Backend=="IL2CPP"&&game.Architecture=="x86"&&
                        new FileInfo(path).Length<=512&&SteamStartupLog(File.ReadAllLines(path),NativeGameSessionFiles.SteamAppIdFor(game.ExePath)),
                    "config/BepInEx.cfg"=>DefaultLoaderConfig(path,ledger.PrivateLoader&&game.Backend=="IL2CPP"&&game.Architecture=="x86"),
                    "cache/chainloader_typeloader.dat" or "cache/chainloader_typeloader.dat.tmp" or
                    "cache/harmony_interop_cache.dat"=>FusionOnlyCache(path),
                    _=>false
                };
                // Unknown plug-ins, configs or user files can mean a shared loader.
                if(!clean)return [];
                generated.Add((path,Hash(path)));
            }
            return generated;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException or FormatException or JsonException or ArgumentException)
        {
            AppLog.Write("unity-loader-cleanup",SafeDiagnosticOutput.ExceptionSummary(e));
            return [];
        }
    }

    // Some Steamworks games write just the two initialization lines to stderr.
    // Preserve any real diagnostics, mismatched IDs or additional content.
    internal static bool SteamStartupLog(string[] lines,string? id)
    {
        if(string.IsNullOrEmpty(id)||lines.Length!=2||lines[0]!="Setting breakpad minidump AppID = "+id)return false;
        const string prefix="SteamInternal_SetMinidumpSteamID:  Caching Steam ID:  ";
        var text=lines[1];
        return text.StartsWith(prefix,StringComparison.Ordinal)&&
            (text.Length==prefix.Length+17+16&&text.EndsWith(" [API loaded no]",StringComparison.Ordinal)
             ||text.Length==prefix.Length+17+17&&text.EndsWith(" [API loaded yes]",StringComparison.Ordinal))&&
            text.AsSpan(prefix.Length,17).IndexOfAnyExceptInRange('0','9')<0;
    }

    private static bool FusionLoaderLog(string file)
    {
        if(new FileInfo(file).Length>32*1024*1024)return false;
        bool found=false;
        foreach(string line in File.ReadLines(file))
        {
            if(!line.Contains("BepInEx]",StringComparison.Ordinal)||!line.Contains("Loading [",StringComparison.Ordinal))continue;
            if(!line.Contains("Loading [Fusion Embedded Translation ",StringComparison.Ordinal))return false;
            found=true;
        }
        return found;
    }
    private static bool DefaultLoaderConfig(string path,bool quiet=false)
    {
        if(new FileInfo(path).Length>64*1024)return false;
        if(quiet&&File.ReadAllText(path)==QuietIl2CppConfig)return true;
        bool console=false;
        string? value=null;
        int settings=0;
        bool marker=false;
        foreach(var raw in File.ReadLines(path))
        {
            string s=raw.Trim();
            if(s=="[Caching]")marker=true;
            if(s.StartsWith('['))console=s=="[Logging.Console]";
            if(s.StartsWith("# Default value:",StringComparison.Ordinal)){value=s[16..].Trim();continue;}
            if(s.Length==0||s[0] is '#' or '[')continue;
            int split=s.IndexOf('=');
            if(split<=0||value==null)return false;
            if(s[(split+1)..].Trim()!=value&&!(quiet&&console&&value=="true"&&s=="Enabled = false"))return false;
            settings++;value=null;
        }
        return marker&&settings>=10;
    }
    private static bool FusionOnlyCache(string path)
    {
        if(new FileInfo(path).Length>1024*1024)return false;
        string data=Encoding.UTF8.GetString(File.ReadAllBytes(path)).Replace('\\','/');
        string own=FusionPluginPrefix+"FusionUnityEmbedded.dll";
        return data.Contains(own,StringComparison.OrdinalIgnoreCase)&&
            !data.Replace(own,"",StringComparison.OrdinalIgnoreCase).Contains(".dll",StringComparison.OrdinalIgnoreCase);
    }

    private static bool UnityLibrarySet(KeyValuePair<string,string>[] inventory)
    {
        var archives=inventory.Where(p=>p.Key.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(archives.Length!=1||!Version.TryParse(Path.GetFileNameWithoutExtension(archives[0].Key),out _)||
            new FileInfo(archives[0].Value).Length>128L*1024*1024)return false;
        var files=inventory.Where(p=>p.Key!=archives[0].Key).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.OrdinalIgnoreCase);
        using var zip=ZipFile.OpenRead(archives[0].Value);
        if(zip.Entries.Count==0||zip.Entries.Count!=files.Count)return false;
        long remaining=256L*1024*1024;
        foreach(var entry in zip.Entries)
        {
            if(entry.Name!=entry.FullName||!entry.Name.StartsWith("UnityEngine.",StringComparison.Ordinal)||
               !entry.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||(remaining-=entry.Length)<0||
               !files.Remove("unity-libs/"+entry.Name,out var file)||new FileInfo(file).Length!=entry.Length)return false;
            using var data=entry.Open();
            if(Convert.ToHexString(SHA256.HashData(data))!=Hash(file))return false;
        }
        return files.Count==0;
    }
    // A directory name alone is not evidence for deleting DLLs. Check both
    // generator databases and each assembly against the recorded identity.
    private static bool InteropSet(Dictionary<string,string> files,KeyValuePair<string,string>[] inventory)
    {
        if(!files.TryGetValue("interop/MethodAddressToToken.db",out var methods)||
           !files.TryGetValue("interop/MethodXrefScanCache.db",out var xref)||
           !files.TryGetValue("interop/assembly-hash.txt",out var stamp)||
           new FileInfo(stamp).Length>128||new FileInfo(methods).Length>64L*1024*1024)return false;
        var id=File.ReadAllText(stamp).Trim();
        if(id.Length!=32||!id.All(Uri.IsHexDigit))return false;
        using var cross=File.OpenRead(xref);
        Span<byte> head=stackalloc byte[4];
        if(cross.Read(head)!=4||!head.SequenceEqual("UMXC"u8))return false;
        byte[] db=File.ReadAllBytes(methods);
        if(db.Length<20||!db.AsSpan(0,4).SequenceEqual("UMTM"u8))return false;
        int count=BitConverter.ToInt32(db,8);
        if(count<1||inventory.Length!=count+3)return false;
        using var reader=new BinaryReader(new MemoryStream(db,20,db.Length-20));
        var registered=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<count;i++)
        {
            string identity=reader.ReadString();
            if(identity.Length>1024||!identity.Contains(", Version=")||!registered.Add(identity))return false;
        }
        bool generator=false;
        foreach(var (_,path) in inventory)
        {
            if(path==methods||path==xref||path==stamp)continue;
            if(!path.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))return false;
            using var stream=File.OpenRead(path);
            using var pe=new PEReader(stream);
            if(!pe.HasMetadata)return false;
            var metadata=pe.GetMetadataReader();
            if(!metadata.IsAssembly)return false;
            var def=metadata.GetAssemblyDefinition();
            var name=metadata.GetString(def.Name);
            if(name!=Path.GetFileNameWithoutExtension(path)||
                !registered.Remove(def.GetAssemblyName().FullName))return false;
            bool proxy=metadata.AssemblyReferences.Any(r=>
                metadata.GetString(metadata.GetAssemblyReference(r).Name)=="Il2CppInterop.Runtime");
            // Some generated UnityEngine modules contain only value types and
            // stubs. Require the matching generator index and the same write batch.
            if(!proxy&&(!(name=="UnityEngine"||name.StartsWith("UnityEngine.",StringComparison.Ordinal))||
                def.Version!=new Version(0,0,0,0)||stream.Length>16*1024||
                Math.Abs((File.GetLastWriteTimeUtc(path)-File.GetLastWriteTimeUtc(methods)).TotalSeconds)>60))return false;
            generator|=proxy;
        }
        return generator&&registered.Count==0;
    }
}
