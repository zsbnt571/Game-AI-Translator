using System.Buffers.Binary;
using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// A narrow, read-only BCS reader. Do not guess the string pool by scanning
// printable bytes. Only accept explicit, body-relative display operands.
internal static class BgiScenario
{
    static ReadOnlySpan<byte> Bcs=>"BurikoCompiledScriptVer1.00\0"u8;
    static IEnumerable<string> Files(string root)=>Find(root,"*").Where(f=>
        Path.GetExtension(f).ToLowerInvariant() is "" or ".arc" or ".bss" or ".bcs" or ".bgi");
    static int Width(Stream stream)
    {
        if(stream.Length<16)return 0;
        var marker=Bytes(stream,12);
        return marker.AsSpan().SequenceEqual("BURIKO ARC20"u8)?128:marker.AsSpan().SequenceEqual("PackFile    "u8)?32:0;
    }
    internal static bool Detect(string root)
    {
        foreach(string file in Files(root).Take(64))
        {
            if(Magic(file,Bcs))return true;
            using var stream=File.OpenRead(file);
            int width=Width(stream);
            if(width==0)continue;
            int count=BinaryPrimitives.ReadInt32LittleEndian(Bytes(stream,4));
            if(count is >=1 and <=100000 && 16+count*width<stream.Length)return true;
        }
        return false;
    }
    static IEnumerable<Line> Lines(byte[] raw,int start)
    {
        int Word(int i)=>BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i,4));
        int pool=raw.Length, matches=0;
        for(int pc=start+8;pc<=pool-4;pc+=4)
        {
            if(Word(pc)!=0x140 || Word(pc-8)!=3)continue;
            for(int push=pc-8;push>=Math.Max(pc-16,start) && Word(push)==3;push-=8)
            {
                int target=checked(start+Word(push+4));
                if(target<pc+4 || target>=raw.Length)throw new InvalidDataException();
                pool=Math.Min(pool,target);
                int end=Array.IndexOf(raw,(byte)0,target,Math.Min(raw.Length-target,12001));
                if(end<0)throw new InvalidDataException();
                if(end==target)continue;
                var text=Decode(raw[target..end],out _,true);
                if(text.Contains('/') || text.Contains('\\') || text.StartsWith('$'))continue;
                matches++;
                yield return new(target,text,"bcs-display");
            }
        }
        if(matches==0)throw new InvalidDataException();
    }
    static void Parse(string file,string name,Stream stream,long length,ScenarioCatalog scan)
    {
        if(length<32)return;
        long at=stream.Position;
        var header=Bytes(stream,32);
        if(header.AsSpan().StartsWith("DSC FORMAT"u8)){scan.Issue(file+"::"+name);return;}
        if(!header.AsSpan().StartsWith(Bcs))return;
        int start=checked(28+BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(28)));
        if(start<32 || start>length-12)throw new InvalidDataException();
        scan.Reserve(length);stream.Position=at;
        var raw=Bytes(stream,length);
        scan.Add(file,name,raw,"utf-8/cp932",Lines(raw,start).Take(100001).ToArray());
    }
    internal static void Read(string root,ScenarioCatalog scan)
    {
        foreach(var file in Files(root))
            scan.Try(file,()=>{
                using var stream=File.OpenRead(file);int width=Width(stream);
                if(width==0){stream.Position=0;Parse(file,"",stream,stream.Length,scan);return;}
                int count=BinaryPrimitives.ReadInt32LittleEndian(Bytes(stream,4));
                if(count is <1 or >100000 || 16+count*width>=stream.Length)throw new InvalidDataException();
                long data=16+count*width;
                for(int i=0;i<count;i++)
                {
                    scan.Token.ThrowIfCancellationRequested();
                    stream.Position=16+i*width;
                    var name=Bytes(stream,width==128?96:16);
                    string member=Encoding.ASCII.GetString(name).TrimEnd('\0');
                    long at=data+BinaryPrimitives.ReadUInt32LittleEndian(Bytes(stream,4));
                    uint length=BinaryPrimitives.ReadUInt32LittleEndian(Bytes(stream,4));
                    if(length>stream.Length-at)throw new InvalidDataException();
                    stream.Position=at;
                    scan.Try(file+"::"+member,()=>Parse(file,member,stream,length,scan));
                }
            });
    }
}
