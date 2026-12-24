using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Support the plain 64-byte-name KIF directory and standard zlib CatScene records.
// No directory guessing, scanning for strings or interpreting command payloads.
internal static partial class CatSceneCatalog
{
    internal const string Engine="CatSystem2";
    static int Le(ReadOnlySpan<byte> bytes,int offset)
    {
        if(offset<0 || offset>bytes.Length-4)throw new InvalidDataException();
        return BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
    }
    internal static Line[] Dialogue(byte[] data)
    {
        int pages=Le(data,4),index=Le(data,8),start=Le(data,12);
        if(Le(data,0)!=data.Length-16 || pages<0 || index!=pages*8L || start<index || start>data.Length-16
            || (start-index)%4!=0 || (start-index)/4>100000)throw new InvalidDataException();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        List<Line> result=[];
        int available=data.Length-16-start;
        for(int i=index;i<start;i+=4)
        {
            int from=Le(data,16+i),to=i+4==start?available:Le(data,20+i);
            if(from<0 || (i==index && from!=0) || to>available || to<from || to-from<2)throw new InvalidDataException();
            int pos=16+start+from;
            if(data[pos]!=1)throw new InvalidDataException();
            int kind=data[pos+1];
            if(kind is not (0x20 or 0x21))continue;
            int size=to-from-2;
            if(size is <=0 or >16384 || data[pos+1+size]!=0)throw new InvalidDataException();
            string text=encoding.GetString(data,pos+2,size-1);
            if(text.Any(char.IsControl) || text.Contains('\\'))continue;
            result.Add(new(pos+2,text,kind==0x20?"cat-dialogue":"cat-name"));
        }
        return result.ToArray();
    }
    static void Scene(string file,string name,Stream source,int length,ScenarioCatalog scan)
    {
        if(length is <16 or >Limit)throw new InvalidDataException();
        byte[] header=Bytes(source,16);
        int expanded=Le(header,12);
        if(!header.AsSpan().StartsWith("CatScene"u8) || Le(header,8)!=length-16 || expanded is <16 or >Limit)
            throw new InvalidDataException();
        scan.Reserve(expanded);
        using var stream=new ZLibStream(new MemoryStream(Bytes(source,length-16)),CompressionMode.Decompress);
        byte[] body=Bytes(stream,expanded);
        if(stream.ReadByte()!=-1)throw new InvalidDataException();
        scan.Add(file,name,body,"cp932",Dialogue(body));
    }
    static void Archive(string path,string sourcePath,ScenarioCatalog scan)
    {
        using var stream=File.OpenRead(sourcePath);
        var header=Bytes(stream,8);
        int count=Le(header,4);
        if(!header.AsSpan().StartsWith("KIF\0"u8) || count is <=0 or >10000 || stream.Length<8+72*count)
            throw new InvalidDataException();
        var table=Bytes(stream,count*72);
        long end=8+table.Length;
        HashSet<string> names=new(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<table.Length;i+=72)
        {
            int length=Array.IndexOf(table,(byte)0,i,64)-i;
            int offset=Le(table,i+64),size=Le(table,i+68);
            if(length<1 || offset<end || size<0 || offset>stream.Length-size)throw new InvalidDataException();
            end=(long)offset+size;
            var name=new UTF8Encoding(false,true).GetString(table,i,length);
            if(name.Any(char.IsControl) || name.IndexOfAny(['/', '\\', ':'])>=0 || !names.Add(name))throw new InvalidDataException();
            if(!name.EndsWith(".cst",StringComparison.OrdinalIgnoreCase))continue;
            stream.Position=offset;
            scan.Try(path+"::"+name,()=>Scene(path,name,stream,size,scan));
        }
    }
    internal static void Read(string root,ScenarioCatalog scan,GameInfo game)
    {
        var originals=ScenarioFilePatch.Originals(game);
        foreach(string dir in new[]{root,Path.Combine(root,"int")})
        {
            foreach(var file in Find(dir,"scene*.int"))
                scan.Try(file,()=>Archive(file,originals.GetValueOrDefault(file,file),scan));
            foreach(var file in Find(dir,"*.cst"))
                scan.Try(file,()=>{
                    using var stream=File.OpenRead(file);
                    Scene(file,"",stream,checked((int)stream.Length),scan);
                });
        }
    }
}
