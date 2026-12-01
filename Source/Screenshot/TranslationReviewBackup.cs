using System.IO.Compression;
using System.Security.Cryptography;

namespace ScreenshotTranslationUiTester;

internal static class TranslationReviewBackup
{
    internal static void Create(string exe)
    {
        string game=TranslationRoute.DataRoot(exe);
        var directory=Directory.CreateDirectory(Path.Combine(game,"translation-review-backups"));
        string path=Path.Combine(directory.FullName,DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfffffff")+"-"+Guid.NewGuid().ToString("N")+".zip");
        var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string section in new[]{"translations","translation-workspace","catalog-versions-182","character-profiles"})
        {
            string folder=Path.Combine(game,section);
            if(!Directory.Exists(folder)) continue;
            foreach(string f in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Where(f=>!f.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase) && !TranslationStorage.IsStagingFile(f)))
                files[Path.GetRelativePath(game,f)]=f;
        }
        foreach(string f in Directory.EnumerateFiles(game,"mixed-translation*").Concat(Directory.EnumerateFiles(game,"translation-files-index*")))
            files[Path.GetFileName(f)]=f;
        foreach(var entry in GameTranslationFiles.LegacyFiles(exe))
            if(File.Exists(entry.Path))files["exports/"+entry.Id+"/"+Path.GetFileName(entry.Path)]=entry.Path;
        var hashes=new Dictionary<string,byte[]>();
        using(var zip=ZipFile.Open(path+".tmp",ZipArchiveMode.Create))
            foreach(var pair in files)
            {
                using var input=new FileStream(pair.Value,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                string key=pair.Key.Replace('\\','/');
                using var dest=zip.CreateEntry(key,CompressionLevel.Fastest).Open();
                byte[] block=new byte[81920];int n;
                while((n=input.Read(block))>0){dest.Write(block,0,n);hash.AppendData(block,0,n);}
                hashes[key]=hash.GetHashAndReset();
            }
        using(var zip=ZipFile.OpenRead(path+".tmp"))
            foreach(var pair in hashes)
            {
                using var entry=zip.GetEntry(pair.Key)!.Open();
                if(!SHA256.HashData(entry).SequenceEqual(pair.Value)) throw new IOException("译文备份校验失败。");
            }
        File.Move(path+".tmp",path);
    }
}
