using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;
internal sealed record LibraryImportScan(string[] Games,int Skipped,bool Limited)
{
    internal ImportSidecar[] Sidecars { get; init; } = [];
}
internal static class LibraryImport
{
    internal static bool IsMacMetadata(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
        .Any(part => part.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase) || part.StartsWith("._", StringComparison.Ordinal));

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

    internal static bool IsCandidate(string path)=>!IsMacMetadata(path)&&path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&!ToolStructureDetection.IsKnownHelper(path)&&!IsDirectXWebSetup(path)&&
        !Regex.IsMatch(Path.GetFileNameWithoutExtension(path),@"^(unins|uninstall|setup|install|unitycrash|crashreport|crashhandler|dxsetup|vcredist|vc_redist|dotnet|redist|reipatcher|patcher|updater|helper|notification_helper|createdump|cefsubprocess|ffmpeg|pythonw?$|nwjc$|steamwebhelper|UE4Prereq|UEPrereq)",RegexOptions.IgnoreCase)&&
        !Regex.IsMatch(path,@"[\\/](ReiPatcher|MonoBleedingEdge|_CommonRedist|redist|redistributables|Engine|renpy|lib|BepInEx|MelonLoader)[\\/]|_Data[\\/](Managed|Plugins)[\\/]",RegexOptions.IgnoreCase);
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
    internal static string[] FindCandidates(IEnumerable<string> paths)=>Scan(paths).Games;
    internal static LibraryImportScan Scan(IEnumerable<string> paths, Action<int>? foundCount = null, CancellationToken token = default)
    {
        var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explicitFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped=0;bool limited=false;
        foreach(var path in paths)
        {
            if(File.Exists(path))
            {
                if(path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&!IsMacMetadata(path))
                {
                    string file=RecentGameStore.Normalize(path);
                    explicitFiles.Add(file);found.Add(file);
                }
                else skipped++;
            }
            else if(Directory.Exists(path))
            {
                var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=8,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
                foreach(var file in Directory.EnumerateFiles(path,"*.exe",options))
                {
                    token.ThrowIfCancellationRequested();
                    if (IsCandidate(file))
                    {
                        if (found.Add(RecentGameStore.Normalize(file))) foundCount?.Invoke(found.Count);
                    }
                    else skipped++;
                    if (found.Count>=500) { limited=true; break; }
                }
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
                        &&!IsPrimaryLauncher(file))remove.Add(file);
            var named=entries.Where(f=>!Path.GetFileName(f).Equals("nw.exe",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(named.Length==1&&File.Exists(Path.Combine(dir,"package.json")))foreach(var f in entries.Except(named))remove.Add(f);
            foreach(var f in entries.Where(f=>Path.GetFileNameWithoutExtension(f).EndsWith("-32",StringComparison.OrdinalIgnoreCase)))
                if(Directory.Exists(Path.Combine(dir,"renpy"))&&entries.Any(other=>Path.GetFileNameWithoutExtension(other).Equals(Path.GetFileNameWithoutExtension(f)[..^3],StringComparison.OrdinalIgnoreCase)))remove.Add(f);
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
