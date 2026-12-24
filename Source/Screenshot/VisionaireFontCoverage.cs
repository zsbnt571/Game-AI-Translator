using System.Buffers.Binary;
using System.Text;

namespace ScreenshotTranslationUiTester;

// Read-only sfnt table inspection. Never install fonts from the game or
// resolve author paths outside the loaded VIS archive.
internal static class VisionaireFontCoverage
{
    private static readonly Lazy<string> Bmp=new(()=>new string(Enumerable.Range(32,65503)
        .Select(i=>(char)i).Where(c=>!char.IsSurrogate(c)&&!char.IsControl(c)&&!char.IsWhiteSpace(c)).ToArray()));
    private static int Word(ReadOnlySpan<byte> b,int p)=>BinaryPrimitives.ReadUInt16BigEndian(b[p..]);
    private static int Number(ReadOnlySpan<byte> b,int p)=>checked((int)BinaryPrimitives.ReadUInt32BigEndian(b[p..]));
    private static string Key(string value)=>string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant();
    private static (string[] names,int size)? Identify(ReadOnlySpan<byte> b)
    {
        if(b.Length<32)return null;
        int n=Word(b,4),size=12+n*16,start=0,len=0;bool cmap=false;
        if(n is <3 or >128||size>b.Length)return null;
        for(int i=0;i<n;i++){
            int p=12+i*16,offset=Number(b,p+8),length=Number(b,p+12);
            if(offset<12+n*16||offset>b.Length-length||offset+length>16*1024*1024)return null;
            size=Math.Max(size,offset+length);
            if(b.Slice(p,4).SequenceEqual("name"u8)){start=offset;len=length;}
            if(b.Slice(p,4).SequenceEqual("cmap"u8))cmap=true;
        }
        if(!cmap||len<6)return null;
        var table=b.Slice(start,len);
        int count=Word(table,2),strings=Word(table,4);
        if(count>1024||6+12*count>len||strings>len)return null;
        var keys=new HashSet<string>();
        for(int i=0;i<count;i++){
            int p=6+i*12;
            if(Word(table,p) is not (0 or 3)||Word(table,p+6) is not (1 or 4 or 6 or 16))continue;
            int sizeName=Word(table,p+8),pos=strings+Word(table,p+10);
            if(sizeName is <2 or >512||pos>len-sizeName||sizeName%2!=0)continue;
            string name=Key(Encoding.BigEndianUnicode.GetString(table.Slice(pos,sizeName)));
            if(name.Length>0)keys.Add(name);
        }
        return (keys.ToArray(),size);
    }
    private static int[] Ranges(byte[] font)
    {
        var missing=GameFontCoverage.Check(font,Bmp.Value,65536).Missing.ToHashSet();
        var result=new List<int>();
        foreach(char c in Bmp.Value){
            if(missing.Contains(c))continue;
            if(result.Count>0&&result[^1]==c-1)result[^1]=c;
            else{result.Add(c);result.Add(c);}
            if(result.Count>2048)return [];
        }
        return result.ToArray();
    }
    internal static Dictionary<string,int[]> Read(string exe)
    {
        var result=new Dictionary<string,int[]>();
        try{
            string path=VisionaireCatalog183.ArchivePath(exe);
            if(new FileInfo(path).Length>128*1024*1024)return result;
            var raw=File.ReadAllBytes(path);
            var main=VisionaireCatalog183.Main(raw,CancellationToken.None);
            var fonts=VisionaireRuntimeDocument184.TrueTypeFaces(main.Data);
            var found=new Dictionary<string,(int offset,int length)>();
            int attempts=0;
            for(int i=0;i<=raw.Length-12;i++){
                if(raw[i]!=0&&raw[i]!=(byte)'O')continue;
                var tag=raw.AsSpan(i,4);
                if(!tag.SequenceEqual("OTTO"u8)&&!tag.SequenceEqual("\0\u0001\0\0"u8))continue;
                if(Word(raw,i+4) is <3 or >128)continue;
                if(++attempts>4096)return [];
                try{
                    if(Identify(raw.AsSpan(i)) is not {} face)continue;
                    foreach(var key in face.names)
                        if(!found.TryAdd(key,(i,face.size)))found[key]=(-1,0);
                    i+=face.size-1;
                }catch(OverflowException){}
            }
            var computed=new Dictionary<int,int[]>();int total=0;
            foreach(var (id,file) in fonts){
                string key=Key(Path.GetFileNameWithoutExtension(file));
                if(!found.TryGetValue(key,out var info)||info.offset<0)continue;
                if(!computed.TryGetValue(info.offset,out var coverage)){
                    if(computed.Count>=12)break;
                    computed[info.offset]=coverage=Ranges(raw.AsSpan(info.offset,info.length).ToArray());
                }
                if(coverage.Length==0||(total+=coverage.Length)>32768)continue;
                result[id.ToString(System.Globalization.CultureInfo.InvariantCulture)]=coverage;
            }
        }
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {AppLog.Write("font",e.GetType().Name);}
        return result;
    }
}
