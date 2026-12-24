using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// VIS3 reads a compressed VBIN at the end of the selected VIS file. Keep
// the launch image beside the original: the player resolves scene files
// relative to the VIS argument. The script never enters the game directory.
internal sealed class VisionaireLegacySession : IDisposable
{
    internal const string Loader="""
        local p=os.getenv('FUSION_VISIONAIRE_SESSION_UTF8')
        if p and p:match('^%x+$') then
          local folder=p:gsub('%x%x',function(b)return string.char(tonumber(b,16))end)
          dofile(folder..'/bridge.lua')
        end
        """;
    internal static byte[] Pack(byte[] original,int offset,byte[] document)
    {
        if(offset<14||offset>original.Length-16||document.Length<16||
           !original.AsSpan(0,4).SequenceEqual("VIS3"u8)||!document.AsSpan(0,4).SequenceEqual("VBIN"u8))
            throw new InvalidDataException();
        using var output=new MemoryStream();
        output.Write(original,0,offset);
        output.Write(document,0,16);
        using(var compressed=new ZLibStream(output,CompressionLevel.SmallestSize,true))
            compressed.Write(document,16,document.Length-16);
        var result=output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset+12),checked((uint)(result.Length-offset-16)));
        return result;
    }

    private sealed record Receipt(string Exe,string Archive,string Script);
    private const string Journal="vis3-launch.json";
    private readonly string folder;
    private readonly Receipt receipt;
    private FileStream? lease;
    private VisionaireLegacySession(string folder,Receipt receipt,FileStream lease)
    { this.folder=folder;this.receipt=receipt;this.lease=lease; }

    private string ArchivePath=>VisionaireGameAdapter184.InGame(receipt.Exe,"fusion-"+Path.GetFileName(folder)+".vis");
    internal static VisionaireLegacySession Start(string folder,string exe,string digest,ProcessStartInfo start)
    {
        AppDataPaths.RejectReparsePoints(folder);
        byte[] script=Encoding.UTF8.GetBytes(VisionaireGameAdapter184.Bootstrap());
        var record=new Receipt(exe,digest,Convert.ToHexString(SHA256.HashData(script)));

        string path=Path.Combine(folder,Journal);
        var stream=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        var active=new VisionaireLegacySession(folder,record,stream);
        try
        {
            JsonSerializer.Serialize(stream,record);stream.Flush(true);
            using(var file=new FileStream(Path.Combine(folder,"bridge.lua"),FileMode.CreateNew,FileAccess.Write))file.Write(script);
            string archive=active.ArchivePath;
            File.Copy(VisionaireGameAdapter184.Prepared(exe),archive);
            if(VisionaireGameAdapter184.Hash(archive)!=digest)throw new InvalidDataException();
            start.ArgumentList.Add(Path.GetFileName(archive));
            return active;
        }
        catch { active.Dispose();throw; }
    }

    private bool Remove(string file,string sha)
    {
        try
        {
            string path=file=="fusion.vis"?ArchivePath:Path.Combine(folder,file);
            if(!File.Exists(path))return true;
            AppDataPaths.RejectReparsePoints(path);
            if(VisionaireGameAdapter184.Hash(path)!=sha)return false;
            File.Delete(path);return true;
        }
        catch(Exception e)when(DesktopActionErrors.Recoverable(e)){return false;}
    }
    // Some players keep the archive open. Retry on disconnect and next startup.
    internal void ReleaseFiles()
    {
        if(lease==null)return;
        bool empty=Remove("bridge.lua",receipt.Script)&Remove("fusion.vis",receipt.Archive);
        if(empty)Close(true);
    }
    private void Close(bool clear)
    {
        if(lease==null)return;
        lease.Dispose();lease=null;
        if(clear)try{File.Delete(Path.Combine(folder,Journal));}
        catch(Exception e)when(DesktopActionErrors.Recoverable(e)){AppLog.Write("translation","VIS3 journal retained.",e);}
    }
    public void Dispose(){ReleaseFiles();Close(false);}
    internal static void Recover(string? exe=null)
    {
        try
        {
            string root=Path.Combine(AppDataPaths.Root,"native-sessions","visionaire");
            if(!Directory.Exists(root))return;
            AppDataPaths.RejectReparsePoints(root);
            foreach(var dir in Directory.EnumerateDirectories(root))
            {
                if(!Guid.TryParseExact(Path.GetFileName(dir),"N",out _))continue;
                try
                {
                    string path=Path.Combine(dir,Journal);
                    if(!File.Exists(path))continue;
                    AppDataPaths.RejectReparsePoints(path);
                    using var lease=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
                    if(lease.Length>8192||JsonSerializer.Deserialize<Receipt>(lease) is not {} record ||
                       string.IsNullOrEmpty(record.Exe)||!Path.IsPathFullyQualified(record.Exe)||
                       exe!=null&&!string.Equals(record.Exe,exe,StringComparison.OrdinalIgnoreCase))continue;
                    // A journal cannot grant deletion rights outside this session.
                    // Bind its derived game-side file to the installed copy as well.
                    if(!VisionaireGameAdapter184.OwnsLegacyImage(record.Exe,record.Archive))continue;
                    if(FusionAdapterInstaller.ProcessState(new(record.Exe,"Visionaire","Visionaire Studio","","",SupportLevel.Candidate,null,"visionaire"))!=FusionGameProcessState.Stopped)continue;
                    using var stale=new VisionaireLegacySession(dir,record,lease);
                }
                catch(Exception e)when(DesktopActionErrors.Recoverable(e)||e is JsonException)
                {AppLog.Write("translation","VIS3 cleanup deferred.",e);}
            }
        }
        catch(Exception e)when(DesktopActionErrors.Recoverable(e)){AppLog.Write("translation","VIS3 sessions unavailable.",e);}
    }
}
