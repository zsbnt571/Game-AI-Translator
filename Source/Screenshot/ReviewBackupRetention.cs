using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

internal static class ReviewBackupRetention
{
    internal static bool Enabled { get; set; } = true;
    private const string Folder="translation-review-backups";
    private static readonly Regex Owned=new(@"^(?<utc>[0-9]{8}-[0-9]{13})-[0-9a-f]{32}\.zip(?:\.tmp)?$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal sealed record Entry(string Key,string Name,long Bytes,string Sha256);
    internal sealed record Plan(string DataRoot,Entry[] Files);
    internal sealed record Result(int Deleted,long Bytes,int Missing,int Deferred);

    internal static void WithLock(string folder,Action action)
    {
        AppDataPaths.RejectReparsePoints(folder);
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(folder).ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\FusionR1.ReviewBackup."+id);
        try { mutex.WaitOne(); } catch(AbandonedMutexException) { }
        try { action(); } finally { mutex.ReleaseMutex(); }
    }

    private static bool Owns(string name)
    {
        var match=Owned.Match(name);
        return match.Success && DateTime.TryParseExact(match.Groups["utc"].Value,"yyyyMMdd-HHmmssfffffff",
            CultureInfo.InvariantCulture,DateTimeStyles.None,out _);
    }

    internal static void Prune(string directory)
    {
        var archives=Directory.EnumerateFiles(directory,"*.zip",SearchOption.TopDirectoryOnly)
            .Where(f=>Owns(Path.GetFileName(f)) && !File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(Path.GetFileName,StringComparer.Ordinal).Skip(3).ToArray();
        foreach(string archive in archives)File.Delete(archive);
    }

    // The installed authorization contains individual files, never directory wildcards.
    // A missing receipt cannot broaden its scope. A changed or busy file is retained.
    internal static Result ApplyApproved(string dataRoot,Plan plan)
    {
        if(!Enabled || !PortableDataStorage.Same(plan.DataRoot,dataRoot))return new(0,0,0,plan.Files.Length);
        foreach(var item in plan.Files)
            if(!Regex.IsMatch(item.Key,@"\A[0-9a-fA-F]{64}\z") || !Owns(item.Name) || item.Bytes<0 ||
                !Regex.IsMatch(item.Sha256,@"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("Invalid review backup manifest.");
        int deleted=0,missing=0,deferred=0;long bytes=0;
        foreach(var group in plan.Files.GroupBy(e=>e.Key,StringComparer.OrdinalIgnoreCase))
        {
            var folder=Path.Combine(dataRoot,"game-data-adapters",group.Key,Folder);
            WithLock(folder,()=>{
                foreach(var item in group)
                {
                    var path=Path.Combine(folder,item.Name);
                    try
                    {
                        AppDataPaths.RejectReparsePoints(path);
                        using var stream=new FileInfo(path).Create(FileMode.Open,
                            System.Security.AccessControl.FileSystemRights.Read|System.Security.AccessControl.FileSystemRights.Delete,
                            FileShare.None,81920,FileOptions.SequentialScan,null);
                        if(stream.Length!=item.Bytes || !SHA256.HashData(stream).AsSpan().SequenceEqual(Convert.FromHexString(item.Sha256)))
                        {deferred++;continue;}
                        // Delete the verified open file itself, preserving anything subsequently created at this path.
                        byte dispose=1;
                        if(!SetFileInformationByHandle(stream.SafeFileHandle,4,ref dispose,1))
                            throw new IOException("Could not remove verified review backup.",Marshal.GetLastWin32Error());
                        deleted++;bytes+=item.Bytes;
                    }
                    catch(FileNotFoundException){missing++;}
                    catch(DirectoryNotFoundException){missing++;}
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                    {deferred++;AppLog.Write("translation","Review backup cleanup deferred.",e);}
                }
            });
        }
        return new(deleted,bytes,missing,deferred);
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref byte info,uint size);

    internal static Result? RunStartup(string applicationRoot,string dataRoot)
    {
        string manifest=Path.Combine(applicationRoot,"review-backup-maintenance.json");
        if(!Enabled||!File.Exists(manifest))return null;
        byte[] input=File.ReadAllBytes(manifest);
        string receipt=manifest+".completed",stamp=Convert.ToHexString(SHA256.HashData(input));
        if(File.Exists(receipt) && File.ReadAllText(receipt)==stamp)return null;
        var plan=JsonSerializer.Deserialize<Plan>(input)??throw new InvalidDataException("Empty review backup manifest.");
        var result=ApplyApproved(dataRoot,plan);
        if(result.Deferred==0)TranslationStorage.WriteBytes(receipt,Encoding.ASCII.GetBytes(stamp));
        return result;
    }
}
