using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;
internal sealed record LibraryImportScan(string[] Games,int Skipped,bool Limited)
{
    internal ImportSidecar[] Sidecars { get; init; } = [];
}
internal static class LibraryImport
{
    internal static bool IsMacMetadata(string path)
    {
        // Library snapshots check every path, including when the settings page
        // refreshes. Avoid allocating a string for each directory component.
        var rest=path.AsSpan();
        while(!rest.IsEmpty)
        {
            int end=rest.IndexOfAny('/', '\\');
            var part=end<0?rest:rest[..end];
            if(part.Equals("__MACOSX",StringComparison.OrdinalIgnoreCase)||part.StartsWith("._",StringComparison.Ordinal))return true;
            if(end<0)break;
            rest=rest[(end+1)..];
        }
        return false;
    }

    private static bool IsDirectXWebSetup(string path)
    {
        if (!Path.GetFileName(path).Equals("dxwebsetup.exe", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            return string.Equals(version.CompanyName?.Trim(), "Microsoft Corporation", StringComparison.OrdinalIgnoreCase)
                && (version.FileDescription?.Contains("DirectX", StringComparison.OrdinalIgnoreCase) == true
                    || version.ProductName?.Contains("DirectX", StringComparison.OrdinalIgnoreCase) == true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static bool IsCandidate(string path)=>IsCandidate(path,null);
    internal static bool IsCandidate(string path,string? root)
    {
        if(IsMacMetadata(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
            ToolStructureDetection.IsKnownHelper(path)||IsDirectXWebSetup(path))return false;
        // A collection can itself be called RenPy, Engine or lib. Only
        // inspect directories below the selected root for runtime helpers.
        string relative=root==null?path:Path.DirectorySeparatorChar+Path.GetRelativePath(root,path);
        bool helper=Regex.IsMatch(Path.GetFileNameWithoutExtension(path),@"^(unins|uninstall|setup|install|unitycrash|crashreport|crashhandler|dxsetup|vcredist|vc_redist|dotnet|redist|reipatcher|patcher|updater|helper|notification_helper|createdump|cefsubprocess|ffmpeg|pythonw?$|nwjc$|steamwebhelper|UE4Prereq|UEPrereq)",RegexOptions.IgnoreCase);
        bool runtime=Regex.IsMatch(relative,@"[\\/](ReiPatcher|MonoBleedingEdge|_CommonRedist|redist|redistributables|Engine|renpy|lib|BepInEx|MelonLoader)[\\/]|_Data[\\/](Managed|Plugins)[\\/]",RegexOptions.IgnoreCase);
        // A package owned by this executable outranks a weak name hint.
        // The Ren'Py runner inside lib has no adjacent game script.
        return !helper&&!runtime||ImportStructure.OwnData(path);
    }
    private static bool IsPrimaryLauncher(string exe)
    {
        string folder=Path.GetDirectoryName(exe)!,stem=Path.GetFileNameWithoutExtension(exe);
        if(Directory.Exists(Path.Combine(folder,stem+"_Data")) || File.Exists(Path.ChangeExtension(exe,".pck")))return true;
        if(File.Exists(Path.Combine(folder,"package.json")))
        {
            try
            {
                var info=System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
                return string.Equals(info.OriginalFilename,"nw.exe",StringComparison.OrdinalIgnoreCase)
                    ||string.Equals(info.FileDescription,"nwjs",StringComparison.OrdinalIgnoreCase);
            }
            catch(IOException){return false;}
        }
        return UnrealBootstrap.Target(exe) is not null;
    }
    // Translation tool distributions can contain dozens of runtime templates per game.
    // Account for those before applying the candidate cap. Never classify from a
    // directory name, NW.js, or a generic executable name alone.
    private static bool BundledTool(string file,Dictionary<string,bool> probes)
    {
        var dir=Path.GetDirectoryName(file);
        if(dir is null)return false;
        string name=Path.GetFileName(file);
        if(name.StartsWith("Renpy",StringComparison.OrdinalIgnoreCase)&&!ImportStructure.OwnData(file))
        {
            bool Has(string n)=>File.Exists(Path.Combine(dir,n));
            if(Regex.IsMatch(name,@"^RenpyInject(32|64)\.exe$",RegexOptions.IgnoreCase)&&Has("RenpyHook32.dll")&&Has("RenpyHook64.dll"))return true;
            if(Regex.IsMatch(name,@"^Renpy(Injector-x(64|86)|Thief|Updater)\.exe$",RegexOptions.IgnoreCase))
            {
                bool Suite(string root)=>File.Exists(Path.Combine(root,"RenpyThief.exe"))&&File.Exists(Path.Combine(root,"RenpyThiefResource.dll"))&&
                    File.Exists(Path.Combine(root,"RenpyInjector-x86.exe"));
                return Suite(dir)||Path.GetDirectoryName(dir) is {} up&&Path.GetFileName(dir).Equals("x64",StringComparison.OrdinalIgnoreCase)&&Suite(up);
            }
        }
        bool Package(string root)
        {
            if(probes.TryGetValue(root,out bool seen))return seen;
            bool Has(string path)=>File.Exists(Path.Combine(root,path));
            bool package=Has("package.json")&&Has("nw.dll")&&Has("nw.exe")&&
                Has(@"loaders\CPUInstructionCheck.exe")&&Has(@"loaders\fontSetting.exe")&&
                Has(@"loaders\GetPEFileInfo.exe")&&Has(@"loaders\editbin\editbin.exe");
            return probes[root]=package;
        }
        if((name.Equals("MTool.exe",StringComparison.OrdinalIgnoreCase)||name.Equals("nw.exe",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("payload.exe",StringComparison.OrdinalIgnoreCase))&&Package(dir))
            return !ImportStructure.OwnData(file);
        if(!file.Contains(@"\loaders\",StringComparison.OrdinalIgnoreCase))return false;
        for(string? parent=dir;parent is not null;parent=Path.GetDirectoryName(parent))
        {
            if(!Path.GetFileName(parent).Equals("loaders",StringComparison.OrdinalIgnoreCase)
                ||Path.GetDirectoryName(parent) is not {} bundle||!Package(bundle))continue;
            if(ImportStructure.OwnData(file)||File.Exists(Path.Combine(dir,"Data.wolf"))
                ||Directory.Exists(Path.Combine(dir,"Data"))||Directory.Exists(Path.Combine(dir,"game"))
                ||Directory.Exists(Path.Combine(dir,"www"))||File.Exists(Path.Combine(dir,"RPG_RT.ldb")))return false;
            return Regex.IsMatch(Path.GetRelativePath(parent,file),
                @"^(?:(?:CPUInstructionCheck|fontSetting|GetPEFileInfo|BakinLauncher|BakinPlayerWrapper|ele64|PidFinder|kmyHook|mini_chcp|PIDDLLInject64|inject)|editbin\\(?:link|editbin)|Wolf\\[^\\]+\\(?:Config|GamePro|Game|Editor)|rm2k\\(?:Player|lcftrans))\.exe$",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        return false;
    }
    internal static string[] FindCandidates(IEnumerable<string> paths)=>Scan(paths).Games;
    internal static LibraryImportScan Scan(IEnumerable<string> paths, Action<int>? foundCount = null, CancellationToken token = default)
    {
        var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explicitFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped=0;bool limited=false;
        // Reserve explicit picks first, even when a preceding directory
        // reaches the scan limit or another root also contains the file.
        var directories=new List<string>();
        foreach(var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if(File.Exists(path))
            {
                if(path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&!IsMacMetadata(path))
                {
                    string file=RecentGameStore.Normalize(path);
                    explicitFiles.Add(file);found.Add(file);
                }
                else skipped++;
            }
            else if(Directory.Exists(path))directories.Add(Path.GetFullPath(path));
        }
        var toolRoots=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        foreach(string path in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=8,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
            foreach(var file in Directory.EnumerateFiles(path,"*.exe",options))
            {
                token.ThrowIfCancellationRequested();
                if(!IsCandidate(file,path)||BundledTool(file,toolRoots)){skipped++;continue;}
                string normalized=RecentGameStore.Normalize(file);
                if(found.Contains(normalized))continue;
                if(found.Count>=500){limited=true;break;}
                found.Add(normalized);foundCount?.Invoke(found.Count);
            }
            if(limited)break;
        }
        // Match Unreal payloads by game name, never by their shared library parent.
        var remove=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var outer in found)
            if(UnrealBootstrap.Target(outer) is {} target&&found.Contains(target))remove.Add(target);
        foreach(var inner in found)
        {
            var match=Regex.Match(inner,@"^(.*)[\\/]Binaries[\\/](Win64|Win32)[\\/]([^\\/]+)\.exe$",RegexOptions.IgnoreCase);
            if(!match.Success)continue;
            var project=match.Groups[1].Value;
            string Name(string f)=>Regex.Replace(Path.GetFileNameWithoutExtension(f),@"(-Win64|-Win32)?-(Shipping|Development)$","",RegexOptions.IgnoreCase);
            var candidates=new[]{project,Path.GetDirectoryName(project)}.Where(d=>d is not null).ToArray();
            var outer=found.FirstOrDefault(f=>f!=inner&&candidates.Contains(Path.GetDirectoryName(f),StringComparer.OrdinalIgnoreCase)&&Name(f).Equals(Name(inner),StringComparison.OrdinalIgnoreCase));
            if(outer is not null)remove.Add(inner);
        }
        foreach(var group in found.Where(f=>!remove.Contains(f)).GroupBy(Path.GetDirectoryName,StringComparer.OrdinalIgnoreCase))
        {
            var dir=group.Key!;var entries=group.ToArray();if(entries.Length<2)continue;
            // Sidecars may omit product metadata. Only filter these when an actual game launcher
            // is identifiable in the same folder. Explicit file selections remain authoritative.
            if(entries.Any(IsPrimaryLauncher))
                foreach(string file in entries)
                    if(Regex.IsMatch(Path.GetFileNameWithoutExtension(file),
                        @"^(payload|.+[_-](helper|reporter)|crash[-_ ]?(reporter|handler)(client)?)$", RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
                        &&!IsPrimaryLauncher(file)&&!ImportStructure.OwnData(file))remove.Add(file);
            var named=entries.Where(f=>!Path.GetFileName(f).Equals("nw.exe",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(named.Length==1&&File.Exists(Path.Combine(dir,"package.json")))foreach(var f in entries.Except(named))if(!ImportStructure.OwnData(f))remove.Add(f);
            foreach(var f in entries.Where(f=>Path.GetFileNameWithoutExtension(f).EndsWith("-32",StringComparison.OrdinalIgnoreCase)))
                if(!ImportStructure.OwnData(f)&&Directory.Exists(Path.Combine(dir,"renpy"))&&entries.Any(other=>Path.GetFileNameWithoutExtension(other).Equals(Path.GetFileNameWithoutExtension(f)[..^3],StringComparison.OrdinalIgnoreCase)))remove.Add(f);
        }
        remove.ExceptWith(explicitFiles);
        var available=found.Except(remove,StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sides=new List<ImportSidecar>();
        if(!limited)
        {
            foreach(var file in available)
            {
                token.ThrowIfCancellationRequested();
                if(!explicitFiles.Contains(file)&&ImportStructure.Identify(file,available) is {} side)sides.Add(side);
            }
            var owners=sides.Select(x=>x.Main).ToHashSet(StringComparer.OrdinalIgnoreCase);
            sides.RemoveAll(x=>owners.Contains(x.Exe));
            foreach(var side in sides)remove.Add(side.Exe);
        }
        return new(found.Except(remove,StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray(),skipped+remove.Count,limited){Sidecars=sides.ToArray()};
    }
}
