using System.IO.Compression;
using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static class KiriArchive
{
    internal static ReadOnlySpan<byte> Header => [0x58,0x50,0x33,13,10,32,10,26,0x8b,0x67,1];
    static readonly UnicodeEncoding Utf16=new(false,false,true);
    const int IndexMax=32*1024*1024;
    static byte[] Expand(Stream s,long size,long stored,bool compressed,int max=Limit)
    {
        if(!compressed && size!=stored)throw new InvalidDataException();
        var buffer=Bytes(s,stored,max);
        if(!compressed)return buffer;
        using var zip=new ZLibStream(new MemoryStream(buffer),CompressionMode.Decompress);
        var result=Bytes(zip,size,max);
        if(zip.ReadByte()!=-1)throw new InvalidDataException();
        return result;
    }
    static uint Check(byte[] data)
    {
        uint a=1,b=0;
        foreach(var c in data){a=(a+c)%65521;b=(b+a)%65521;}
        return (b<<16)|a;
    }
    static IEnumerable<(string Tag,long End)> Chunks(BinaryReader r,long end)
    {
        var s=r.BaseStream;
        while(s.Position<end)
        {
            string tag=Encoding.ASCII.GetString(Bytes(s,4));
            long n=r.ReadInt64();
            if(n<0 || n>end-s.Position)throw new InvalidDataException();
            long next=s.Position+n;
            yield return (tag,next);
            if(s.Position>next)throw new InvalidDataException();
            s.Position=next;
        }
    }
    internal static bool SafeName(string name) => name.Length is >3 and <512 && name.EndsWith(".ks",StringComparison.OrdinalIgnoreCase)
        && !name.Any(char.IsControl) && !name.Contains(':') && !name.Contains('\\')
        && name.Split('/').All(p=>p.Length>0 && !p.EndsWith('.') && p.Trim()==p);
    // Standalone KiriKiri builds append a regular XP3 after the executable.
    // Search only the bounded gap after the last PE section, never the image.
    internal static long AttachedOffset(string exe)
    {
        if(!Regular(exe) || KiriScenario.LayoutVersion(exe)=="KiriKiri")return 0;
        using var f=File.OpenRead(exe);
        try
        {
            using var pe=new PEReader(f,PEStreamOptions.LeaveOpen);
            var headers=pe.PEHeaders;
            if(headers.PEHeader is null || headers.SectionHeaders.IsEmpty)return 0;
            long end=headers.PEHeader.SizeOfHeaders;
            foreach(var s in headers.SectionHeaders)
            {
                if(s.PointerToRawData<0 || s.SizeOfRawData<0)return 0;
                end=Math.Max(end,(long)s.PointerToRawData+s.SizeOfRawData);
            }
            if(end<=0 || end>f.Length-28)return 0;
            f.Position=end;
            var gap=Bytes(f,Math.Min(f.Length-end,65536+19));
            for(int i=0;i<=gap.Length-19;i++)
            {
                if(gap[i]!=Header[0] || !gap.AsSpan(i,Header.Length).SequenceEqual(Header))continue;
                long offset=end+i, index=BinaryPrimitives.ReadInt64LittleEndian(gap.AsSpan(i+Header.Length));
                if(index>=19 && index<=f.Length-offset-9)return offset;
            }
        }
        catch(BadImageFormatException) { }
        return 0;
    }

    internal static void Read(string file,ScenarioCatalog scan,Action<string,byte[]> parse,long origin=0,
        Action<byte[]>? inspectLoader=null,bool probeKag=false,Action<bool>? indexOnly=null,Action<byte[]>? inspectStartup=null,
        Action<byte[]>? inspectKagStartup=null,KiriNativeQuestions? presentation=null)
    {
        using var stream=File.OpenRead(file);
        if(origin<0 || origin>stream.Length-19)throw new InvalidDataException();
        stream.Position=origin;
        using var archive=new BinaryReader(stream);
        if(!Bytes(stream,Header.Length).AsSpan().SequenceEqual(Header))throw new InvalidDataException();
        int budget=IndexMax,records=0;
        byte[]? startupBytes=null;
        for(int chain=0;chain<8;chain++)
        {
            long index=archive.ReadInt64();
            if(index<19 || index>=stream.Length-origin)throw new InvalidDataException();
            stream.Position=origin+index;
            byte flags=archive.ReadByte();
            if((flags&0x7e)!=0)throw new InvalidDataException();
            long stored=archive.ReadInt64(),size=(flags&1)==0?stored:archive.ReadInt64();
            var table=Expand(stream,size,stored,(flags&1)!=0,budget);
            budget-=table.Length;
            long pointer=stream.Position;
            using var r=new BinaryReader(new MemoryStream(table));
            foreach(var entry in Chunks(r,table.Length))
            {
                scan.Token.ThrowIfCancellationRequested();
                if(++records>150000 || entry.Tag!="File")throw new InvalidDataException();
                string name="";long raw=-1,packed=-1,start=-1,end=-1;
                uint protection=0;uint? sum=null;bool timestamp=false;
                foreach(var chunk in Chunks(r,entry.End))
                {
                    if(chunk.Tag=="info" && raw==-1)
                    {
                        protection=r.ReadUInt32();raw=r.ReadInt64();packed=r.ReadInt64();
                        int count=r.ReadUInt16();
                        name=Utf16.GetString(Bytes(r.BaseStream,count*2,2048)).Replace('\\','/');
                    }
                    else if(chunk.Tag=="segm" && start<0){start=r.BaseStream.Position;end=chunk.End;}
                    else if(chunk.Tag=="time"&&!timestamp&&chunk.End-r.BaseStream.Position==8)timestamp=true;
                    else if(chunk.Tag=="adlr" && sum==null)sum=r.ReadUInt32();
                    else throw new InvalidDataException();
                }
                // An optional, separate pass over exactly three known system
                // members. Skip scenarios and every other member in this pass.
                bool dialog=presentation!=null;
                if(dialog&&!presentation!.Accept(name,raw,protection==0))continue;
                // Inspect only the standard, plain KAG initializer when checking a
                // patch install. Never pass engine code to the scenario parser.
                bool loader=inspectLoader!=null && protection==0 && raw is >0 and <=1048576 &&
                    (name.Equals("system/initialize.tjs",StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("initialize.tjs",StringComparison.OrdinalIgnoreCase));
                bool startup=inspectStartup!=null&&records==1&&protection==0&&raw is >0 and <=262144&&
                    name.Equals("startup.tjs",StringComparison.OrdinalIgnoreCase);
                if(inspectStartup!=null&&!startup)return;
                // The KAG probe is distinct from the pure-TJS, single-file
                // startup probe above. Neither may admit protected scripts.
                bool boot=probeKag && inspectKagStartup!=null &&
                    name.Equals("startup.tjs",StringComparison.OrdinalIgnoreCase);
                if(probeKag && inspectKagStartup!=null &&
                    (name.Equals("initialize.tjs",StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("first.ks",StringComparison.OrdinalIgnoreCase) ||
                     Path.GetFileName(name).Equals(KiriLiveScript.Helper,StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("system/initialize.tjs",StringComparison.OrdinalIgnoreCase)&&!loader ||
                     boot && (protection!=0 || raw is <=0 or >262144)))throw new InvalidDataException();
                if(!dialog && !loader && !startup && !boot && !name.EndsWith(".ks",StringComparison.OrdinalIgnoreCase))continue;
                if(indexOnly!=null){indexOnly(protection!=0);continue;}
                if(probeKag&&!loader&&!boot)
                {
                    if(protection!=0)throw new InvalidDataException();
                    if(!name.Equals("scenario/first.ks",StringComparison.OrdinalIgnoreCase))continue;
                }
                if(protection!=0)
                {
                    scan.Issue(file+"::"+name,KiriScenario.ProtectedNotice);
                    continue;
                }
                scan.Try(file+"::"+name,()=>
                {
                    if((!dialog && !loader && !startup && !boot && !SafeName(name)) || start<0 || end-start is <=0 or >28672 || (end-start)%28!=0)throw new InvalidDataException();
                    scan.Reserve(raw);
                    using var data=new MemoryStream();
                    r.BaseStream.Position=start;
                    while(r.BaseStream.Position<end)
                    {
                        int codec=r.ReadInt32();long offset=r.ReadInt64(),n=r.ReadInt64(),z=r.ReadInt64();
                        if(codec is not (0 or 1) || offset<19 || offset>=stream.Length-origin || n>raw-data.Length || z>packed)throw new InvalidDataException();
                        stream.Position=origin+offset;packed-=z;
                        data.Write(Expand(stream,n,z,codec==1));
                    }
                    var bytes=data.ToArray();
                    if(bytes.Length!=raw || packed!=0 || sum!=Check(bytes))throw new InvalidDataException();
                    if(dialog)presentation!.Inspect(name,bytes);
                    else if(startup)startupBytes=bytes;
                    else if(boot)inspectKagStartup!(bytes);
                    else if(loader)inspectLoader!(bytes);
                    else parse(name,bytes);
                });
            }
            if((flags&128)==0)
            {
                if(records==1&&startupBytes!=null)inspectStartup!(startupBytes);
                return;
            }
            stream.Position=pointer;
        }
        throw new InvalidDataException();
    }

    // Ordinary uncompressed XP3, one data segment per authored KAG scenario.
    internal static byte[] Build(IReadOnlyDictionary<string,byte[]> scripts)
    {
        using var output=new MemoryStream();using var index=new MemoryStream();
        using var w=new BinaryWriter(output);using var r=new BinaryWriter(index);
        w.Write(Header);w.Write(0L);
        foreach(var (name,data) in scripts)
        {
            if(!SafeName(name) || data.Length>Limit || output.Length+data.Length>64*1024*1024 || index.Length>IndexMax-2048)throw new InvalidDataException();
            long offset=output.Position, length=data.Length;
            w.Write(data);
            r.Write("File"u8);r.Write(90L+name.Length*2);
            r.Write("info"u8);r.Write(22L+name.Length*2);r.Write(0);r.Write(length);r.Write(length);
            r.Write((ushort)name.Length);r.Write(Utf16.GetBytes(name));
            r.Write("segm"u8);r.Write(28L);r.Write(0);r.Write(offset);r.Write(length);r.Write(length);
            r.Write("adlr"u8);r.Write(4L);r.Write(Check(data));
        }
        long position=output.Position;
        w.Write((byte)0);w.Write(index.Length);index.WriteTo(output);
        output.Position=Header.Length;w.Write(position);
        return output.ToArray();
    }
}
