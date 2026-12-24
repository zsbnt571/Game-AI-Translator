using System.Buffers.Binary;
using System.Text;
using System.Reflection.PortableExecutable;
namespace ScreenshotTranslationUiTester;

// Detection only. Bound the number and size of probes on the library path.
internal static class AdventureDetection
{
    static IEnumerable<string> Candidates(string root,string pattern,string child)=>
        ScenarioCatalog.Find(root,pattern).Take(16).Concat(ScenarioCatalog.Find(Path.Combine(root,child),pattern).Take(16));
    static byte[] Head(string path,int length)
    {
        if(!ScenarioCatalog.Regular(path))return [];
        using var input=File.OpenRead(path);
        return ScenarioCatalog.Bytes(input,Math.Min(input.Length,length));
    }
    internal static string? Detect(string root,string exe)
    {
        if(Candidates(root,"*.ypf","pac").Any(Ypf) || LooseYuRis(root,exe))return "YU-RIS";
        if(ScenarioCatalog.Magic(Path.Combine(root,"RPG_RT.ldb"),"\u000bLcfDataBase"u8)
            && ScenarioCatalog.Magic(Path.Combine(root,"RPG_RT.lmt"),"\nLcfMapTree"u8))return "RPG Maker 2000/2003";
        if(Head(Path.Combine(root,"Gameexe.dat"),8).Length==8 && Siglus(Path.Combine(root,"Scene.pck")))return "SiglusEngine";
        if(new[]{"0.txt","00.txt"}.Any(f=>Nscript(Path.Combine(root,f))))return "NScripter / ONScripter";
        if(Head(Path.Combine(root,"nscript.dat"),16).Length==16 &&
            (NscriptModules(Path.Combine(root,"dll"))||NscriptModules(root)))
            return "NScripter / ONScripter";
        if(Candidates(root,"*.pack","GameData").Any(Qlie))return "QLIE";
        if(ScenarioCatalog.Find(root,"*.ext").Take(16).Any(f=>
            ScenarioCatalog.Magic(f,"vf"u8) && Head(f,12).Length==12 &&
            ScenarioCatalog.Regular(Path.ChangeExtension(f,".dat"))))return "LiveMaker";
        if(ScenarioCatalog.Magic(Path.Combine(root,"live.dll"),"MZ"u8) && EmbeddedLive(exe))return "LiveMaker";
        // Packaged players without a separate player executable cannot use
        // the desktop bridge. Leave the adapter unset for these layouts.
        string data=Path.Combine(root,"data");
        if(ScenarioCatalog.Folder(data) && !File.Exists(Path.Combine(data,"bakinplayer.exe")) &&
           ScenarioCatalog.Regular(Path.Combine(data,"bakinplayer.pak")) &&
           ScenarioCatalog.Regular(Path.Combine(data,"data.rbpack")) &&
           ScenarioCatalog.Magic(Path.Combine(data,"bakinengine.dll"),"MZ"u8) &&
           Product(exe,"RPG Developer Bakin"))return "RPG Developer Bakin";
        if(Candidates(root,"*.int","int").Any(Kif))return "CatSystem2";
        return null;
    }
    // Inspect the native headers only. A data file and three names (even
    // files starting with MZ) do not imply a working NScripter installation.
    static bool NscriptModules(string dir)
    {
        if(!ScenarioCatalog.Folder(dir))return false;
        Machine? architecture=null;
        foreach(string name in new[]{"nslua.dll","nsogg2.dll","nspng.dll"})
        {
            string file=Path.Combine(dir,name);
            if(!ScenarioCatalog.Regular(file))return false;
            try
            {
                using var stream=File.OpenRead(file);
                if(stream.Length is <128 or >128*1024*1024)return false;
                using var reader=new PEReader(stream);
                var headers=reader.PEHeaders;
                if(!headers.IsDll||headers.CorHeader!=null||headers.PEHeader is not { ExportTableDirectory.Size: >0 }||
                    headers.SectionHeaders.IsEmpty)return false;
                architecture??=headers.CoffHeader.Machine;
                if(architecture!=headers.CoffHeader.Machine)return false;
            }
            catch(Exception e)when(e is BadImageFormatException or IOException or UnauthorizedAccessException){return false;}
        }
        return true;
    }
    static bool EmbeddedLive(string exe)
    {
        if(!ScenarioCatalog.Regular(exe))return false;
        using var stream=File.OpenRead(exe);
        if(stream.Length<18)return false;
        stream.Seek(-6,SeekOrigin.End);
        var end=ScenarioCatalog.Bytes(stream,6);
        if(!end.AsSpan(4).SequenceEqual("lv"u8))return false;
        long start=BinaryPrimitives.ReadUInt32LittleEndian(end);
        if(start<64 || start>stream.Length-18)return false;
        stream.Position=start;
        return ScenarioCatalog.Bytes(stream,2).AsSpan().SequenceEqual("vf"u8);
    }
    static bool Product(string file,string product)
    {
        if(!ScenarioCatalog.Regular(file))return false;
        try
        {
            return string.Equals(System.Diagnostics.FileVersionInfo.GetVersionInfo(file).ProductName,product,StringComparison.OrdinalIgnoreCase);
        }
        catch(System.ComponentModel.Win32Exception){return false;}
    }
    // Unpacked runtimes can ship the startup script instead of any YPF files.
    static bool LooseYuRis(string root,string exe)
    {
        string data=Path.Combine(root,"data"), scripts=Path.Combine(data,"script");
        // Some exports bundle the scripts in the player itself. Require
        // both the player and a distinct engine configuration utility.
        if(!Product(exe,"YU-RIS Script Engine"))return false;
        if(ScenarioCatalog.Find(root,"*.exe").Take(16).Any(p=>Product(p,"YU-RIS Configuration")))return true;
        if(!ScenarioCatalog.Regular(Path.Combine(root,"yscfg.dat")) ||
           !ScenarioCatalog.Folder(data) || !ScenarioCatalog.Folder(scripts) ||
           !ScenarioCatalog.Regular(Path.Combine(scripts,"system_start.yst")))return false;
        return true;
    }
    static bool Ypf(string file)
    {
        var b=Head(file,32);
        if(b.Length!=32 || !b.AsSpan().StartsWith("YPF\0"u8))return false;
        int version=BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
        int count=BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8));
        int length=BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(12));
        return version is >0 and <10000 && count is >0 and <1000000 && length>=count*8 && length<=new FileInfo(file).Length-32;
    }
    static bool Siglus(string file)
    {
        byte[] header=Head(file,92);
        if(header.Length!=92 || BinaryPrimitives.ReadUInt32LittleEndian(header)!=92)return false;
        long length=new FileInfo(file).Length;
        bool hasEntry=false;
        for(int i=4;i<92;i+=8)
        {
            uint offset=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(i));
            uint count=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(i+4));
            if(count==0)continue;
            if(offset<92 || count>length-offset)return false;
            hasEntry=true;
        }
        return hasEntry;
    }
    static bool Nscript(string file)
    {
        string body=Encoding.ASCII.GetString(Head(file,65536));
        var lines=body.Split('\n').Select(s=>s.Trim().ToLowerInvariant()).ToList();
        int start=lines.IndexOf("*define"),game=lines.IndexOf("game");
        return start>=0 && game>start && lines.IndexOf("*start")>game &&
            lines.Any(s=>s.StartsWith("caption ") || s.StartsWith("mode") || s=="nsa" || s.StartsWith("setwindow "));
    }
    static bool Qlie(string file)
    {
        using var stream=File.OpenRead(file);
        if(stream.Length<29)return false;
        stream.Seek(-28,SeekOrigin.End);
        byte[] footer=ScenarioCatalog.Bytes(stream,28);
        if(!footer.AsSpan().StartsWith("FilePackVer"u8) || !char.IsAsciiDigit((char)footer[11]) ||
            footer[12]!='.' || !char.IsAsciiDigit((char)footer[13]))return false;
        long start=BinaryPrimitives.ReadInt64LittleEndian(footer.AsSpan(20));
        return BinaryPrimitives.ReadInt32LittleEndian(footer.AsSpan(16))>0 && start>=0 && start<stream.Length-28;
    }
    static bool Kif(string path)
    {
        byte[] bytes=Head(path,12);
        if(bytes.Length!=12 || !bytes.AsSpan().StartsWith("KIF\0"u8))return false;
        int count=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
        return count is >0 and <=1000000 && 8+count*40L<=new FileInfo(path).Length && bytes[8]!=0;
    }
}
