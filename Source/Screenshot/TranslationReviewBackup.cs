using System.IO.Compression;
using System.Security.Cryptography;

namespace ScreenshotTranslationUiTester;

internal static class TranslationReviewBackup
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string name,string existing,IntPtr security);

    internal static Action<string>? StageHook { get; set; }

    internal static void Create(string exe)
    {
        string directory=Path.Combine(TranslationRoute.DataRoot(exe),"translation-review-backups");
        ReviewBackupRetention.WithLock(directory,()=>CreateLocked(exe,directory));
    }

    private static void CreateLocked(string exe,string folderPath)
    {
        string game=TranslationRoute.DataRoot(exe);
        var directory=Directory.CreateDirectory(folderPath);
        string path=Path.Combine(directory.FullName,DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfffffff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")+".zip");
        var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string section in new[]{"translations","translation-workspace","catalog-versions-182","character-profiles"})
        {
            string folder=Path.Combine(section is "translation-workspace" or "catalog-versions-182"?TranslationCacheReset.TextRoot(exe):game,section);
            if(!Directory.Exists(folder)) continue;
            foreach(string f in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Where(f=>!f.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase) && !TranslationStorage.IsStagingFile(f)))
                files[Path.GetRelativePath(game,f)]=f;
        }
        foreach(string f in Directory.EnumerateFiles(TranslationCacheReset.TextRoot(exe),"mixed-translation*").Concat(Directory.EnumerateFiles(TranslationCacheReset.TextRoot(exe),"translation-files-index*")))
            files[Path.GetFileName(f)]=f;
        foreach(var entry in GameTranslationFiles.LegacyFiles(exe))
            if(File.Exists(entry.Path))files["exports/"+entry.Id+"/"+Path.GetFileName(entry.Path)]=entry.Path;
        var hashes=new Dictionary<string,byte[]>();
        string temp=path+".tmp";
        try
        {
            StageHook?.Invoke("BeforeCreate");
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true))
                foreach(var pair in files)
                {
                    StageHook?.Invoke("WriteEntry");
                    using var input=new FileStream(pair.Value,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    string key=pair.Key.Replace('\\','/');
                    using var dest=zip.CreateEntry(key,CompressionLevel.Optimal).Open();
                    byte[] block=new byte[81920];int n;
                    while((n=input.Read(block))>0){dest.Write(block,0,n);hash.AppendData(block,0,n);}
                    hashes[key]=hash.GetHashAndReset();
                }
                output.Flush(true);
            }
            StageHook?.Invoke("BeforeVerify");
            using(var zip=ZipFile.OpenRead(temp))
                foreach(var pair in hashes)
                {
                    using var entry=zip.GetEntry(pair.Key)!.Open();
                    if(!SHA256.HashData(entry).SequenceEqual(pair.Value)) throw new IOException("译文备份校验失败。");
                }
            StageHook?.Invoke("BeforePublish");
            var prior=directory.EnumerateFiles("*.zip").Where(f=>System.Text.RegularExpressions.Regex.IsMatch(f.Name,
                @"^\d{8}-\d{13}-[0-9a-f]{32}\.zip$")).OrderByDescending(f=>f.Name,StringComparer.Ordinal).FirstOrDefault();
            if(prior!=null)
            {
                try
                {
                    AppDataPaths.RejectReparsePoints(prior.FullName);
                    using var last=ZipFile.OpenRead(prior.FullName);
                    if(last.Entries.Count==hashes.Count&&hashes.All(pair=>{
                        if(last.GetEntry(pair.Key) is not {} e)return false;
                        using var input=e.Open();
                        return SHA256.HashData(input).SequenceEqual(pair.Value);
                    })&&OperatingSystem.IsWindows()&&CreateHardLinkW(path,prior.FullName,IntPtr.Zero))
                        return; // Immutable archives keep independent restore-point names.
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){ }
            }
            File.Move(temp,path);
        }
        finally
        {
            if(File.Exists(temp))File.Delete(temp);
        }
        if(ReviewBackupRetention.Enabled)
        {
            try { ReviewBackupRetention.Prune(directory.FullName); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { AppLog.Write("translation","Review backup cleanup deferred.",e); }
        }
    }
}
