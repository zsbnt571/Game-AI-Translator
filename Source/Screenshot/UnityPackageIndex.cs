using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Build-time digests save one full decompression during planning. The archive
// comes from this assembly only. All on-disk and post-write checks still run.
internal static class UnityPackageIndex
{
    private static readonly Lazy<Dictionary<string,Dictionary<string,string>>> Index=new(()=>
    {
        using var stream=typeof(UnityPackageIndex).Assembly.GetManifestResourceStream("Fusion.UnityPackageIndex.json");
        if(stream is null||stream.Length>1024*1024)return [];
        try{return JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>>>(stream)??[];}
        catch(JsonException){return [];}
    });
    internal static IReadOnlyDictionary<string,string>? Find(Stream stream)
    {
        if(!stream.CanSeek||stream.Position!=0||Index.Value.Count==0)return null;
        try{return Index.Value.GetValueOrDefault(Convert.ToHexString(SHA256.HashData(stream)));}
        finally{stream.Position=0;}
    }
    internal static string EntryHash(IReadOnlyDictionary<string,string>? verified,ZipArchiveEntry entry)
    {
        if(verified!=null&&verified.TryGetValue(entry.FullName,out string? expected)&&expected is {Length:64}
            &&expected.All(char.IsAsciiHexDigitUpper))return expected;
        using var input=entry.Open();
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
