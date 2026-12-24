using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;

namespace ScreenshotTranslationUiTester;

internal static class CacheCompression
{
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle,uint code,ref ushort format,uint input,
        IntPtr output,uint outputBytes,out uint returned,IntPtr overlapped);

    internal static bool Eligible(string file)
    {
        if(!file.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&!file.EndsWith(".json.previous",StringComparison.OrdinalIgnoreCase))return false;
        string rel=Path.GetRelativePath(Path.Combine(AppDataPaths.Root,"game-data-adapters"),file);
        var parts=rel.Split(Path.DirectorySeparatorChar);
        return !Path.IsPathRooted(rel)&&parts.Length>=3&&parts[0].Length==64&&parts[0].All(Uri.IsHexDigit)&&
            parts.Any(s=>s is "catalog-scan-182" or "source-origins" or "catalog-versions-182");
    }
    internal static FileInfo[] Plan()
    {
        var root=Path.Combine(AppDataPaths.Root,"game-data-adapters");
        if(!Directory.Exists(root))return [];
        AppDataPaths.RejectReparsePoints(root);
        return new DirectoryInfo(root).EnumerateFiles("*.json*",new EnumerationOptions{
            RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=12})
            .Where(f=>Eligible(f.FullName)&&f.Length>=65536&&!f.Attributes.HasFlag(FileAttributes.Compressed)).ToArray();
    }
    // NTFS compression leaves every logical byte readable by the older build.
    // Unsupported, encrypted and busy files are left as they are.
    internal static bool Compress(string file,bool existing)
    {
        try
        {
            if(!Eligible(file))return false;
            AppDataPaths.RejectReparsePoints(file);
            using var stream=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            if(stream.Length<65536)return false;
            var before=existing?SHA256.HashData(stream):null;
            ushort format=1;
            if(!DeviceIoControl(stream.SafeFileHandle,0x9C040,ref format,2,IntPtr.Zero,0,out _,IntPtr.Zero))return false;
            stream.Position=0;
            if(before!=null&&!before.SequenceEqual(SHA256.HashData(stream)))throw new InvalidDataException("压缩校验失败");
            return true;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or NotSupportedException){return false;}
    }
}

public sealed partial class MainForm
{
    private async Task CompressLibraryCacheAsync()
    {
        var plan=await Task.Run(CacheCompression.Plan);
        var size=Math.Ceiling(plan.Sum(f=>f.Length)/1048576.0);
        if(AppDialog.Show(this,"压缩本地缓存",UiLanguage.FormatTemplate("可压缩缓存 {0} MB。只调整磁盘压缩，不删除文件。继续吗？",size),AppDialogKind.Confirmation)!=DialogResult.Yes)return;
        int done=await Task.Run(()=>plan.Count(f=>CacheCompression.Compress(f.FullName,true)));
        DesktopStatus=UiLanguage.FormatTemplate("已压缩 {0} 个文件，跳过 {1} 个。",done,plan.Length-done);
    }
}
