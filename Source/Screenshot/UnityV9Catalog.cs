using System.Buffers.Binary;
using System.Text;
using Mono.Cecil;

namespace ScreenshotTranslationUiTester;

// Unity 4 player v9, little endian, 32-bit path IDs and stripped type trees.
// A modern external-reference table has a different layout. Admit only this
// exact player layout. Keep the cursor within the declared metadata or object.
internal sealed partial class UnityV9Catalog(string root,CancellationToken token):IDisposable
{
    private sealed record Entry(int Id,int Class,long Start,int Size);
    private sealed record Index(Dictionary<int,Entry> Objects,string[] References);
    private sealed record Script(string Assembly,string FullName);
    private readonly Dictionary<string,Dictionary<int,Script>> scripts=new(StringComparer.OrdinalIgnoreCase);
    private static readonly UTF8Encoding Utf8=new(false,true);
    private sealed class Cursor(byte[] data)
    {
        internal int At {get;private set;}
        internal int Left=>data.Length-At;
        internal ReadOnlySpan<byte> Bytes(int size)
        {
            if(size<0||size>Left)throw new InvalidDataException();
            At+=size;return data.AsSpan(At-size,size);
        }
        internal void Skip(int n)=>Bytes(n);
        internal int Int()=>BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));
        internal int Short()=>BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));
        internal int Count(int limit)
        {
            int n=Int();return n>=0&&n<=limit?n:throw new InvalidDataException();
        }
        internal string Zero(int max)
        {
            int n=data.AsSpan(At,Math.Min(Left,max+1)).IndexOf((byte)0);
            if(n<0)throw new InvalidDataException();
            string value=Utf8.GetString(Bytes(n));Skip(1);return value;
        }
        internal void Align()=>Skip((-At)&3);
        internal string Text(int limit=1024)
        {
            int n=Count(limit);
            string value=Utf8.GetString(Bytes(n));Align();
            if(value.Contains('\0'))throw new InvalidDataException();
            return value;
        }
    }
    internal static bool Header(ReadOnlySpan<byte> head)=>head.Length>=20&&BinaryPrimitives.ReadInt32BigEndian(head[8..])==9&&head[16]==0;
    private Index ReadIndex(Stream input)
    {
        Span<byte> h=stackalloc byte[20];input.Position=0;input.ReadExactly(h);
        int size=BinaryPrimitives.ReadInt32BigEndian(h),offset=BinaryPrimitives.ReadInt32BigEndian(h[12..]);
        if(!Header(h)||BinaryPrimitives.ReadUInt32BigEndian(h[4..])!=input.Length||size is <20 or >32*1024*1024||
            offset<20+size||offset>input.Length||offset-20-size>4096)throw new InvalidDataException();
        var buffer=new byte[size];input.ReadExactly(buffer);var r=new Cursor(buffer);
        if(!r.Zero(48).StartsWith("4.",StringComparison.Ordinal)||r.Int()!=5||r.Int()!=0||r.Int()!=0)throw new NotSupportedException();
        int count=r.Count(Math.Min(r.Left/20,500000));
        var items=new Dictionary<int,Entry>();
        for(int i=0;i<count;i++)
        {
            if((i&255)==0)token.ThrowIfCancellationRequested();
            int path=r.Int();long start=offset+(long)r.Int();int n=r.Int(),type=r.Int(),kind=r.Short(),stripped=r.Short();
            if(path==0||start<offset||n<0||n>input.Length-start||
                !items.TryAdd(path,new(path,stripped==0&&(type==kind||type<0&&kind==114)?kind:0,start,n)))throw new InvalidDataException();
        }
        int external=r.Count(4096);
        var names=new string[external];
        for(int i=0;i<external;i++)
        {
            _=r.Zero(1024);r.Skip(20);names[i]=r.Zero(2048);
        }
        if(r.Left>0)_=r.Zero(4096);
        if(r.Left>0)throw new InvalidDataException();
        return new(items,names);
    }

    private static Cursor Object(Stream input,Entry row)
    {
        if(row.Size>8*1024*1024)throw new InvalidDataException();
        var buffer=new byte[row.Size];input.Position=row.Start;input.ReadExactly(buffer);
        return new Cursor(buffer);
    }
    private Dictionary<int,Script> ReadScripts(Stream input,Index index)
    {
        var result=new Dictionary<int,Script>();
        foreach(var row in index.Objects.Values)
        {
            token.ThrowIfCancellationRequested();
            if(row.Class!=115||row.Size>8192)continue;
            try
            {
                var r=Object(input,row);
                _=r.Text();r.Skip(8);
                string name=r.Text(),ns=r.Text(),module=r.Text();
                if(name.Length==0||r.Left!=1||r.Bytes(1)[0]>1||!SafeName(module,".dll"))continue;
                result.Add(row.Id,new(module,ns.Length>0?ns+"."+name:name));
            }
            catch(Exception e)when(e is InvalidDataException or DecoderFallbackException){}
        }
        return result;
    }
    private static bool SafeName(string key,string ext)=>key.Length is >4 and <180&&key.EndsWith(ext,StringComparison.OrdinalIgnoreCase)&&
        key.IndexOfAny(Path.GetInvalidFileNameChars())<0&&key[0]!='.'&&Path.GetFileName(key)==key;
    private Script? Lookup(string path,Index index,int fileId,int scriptId)
    {
        if(fileId==0)return scripts[path].GetValueOrDefault(scriptId);
        if(fileId<1||fileId>index.References.Length)return null;
        string file=index.References[fileId-1];
        if(!SafeName(file,".assets"))return null;
        string other=Path.Combine(root,file);
        if(!scripts.TryGetValue(other,out var table))
        {
            if(scripts.Count>=64||!File.Exists(other)||(File.GetAttributes(other)&FileAttributes.ReparsePoint)!=0)return null;
            scripts[other]=[];
            using var input=File.OpenRead(other);
            table=ReadScripts(input,ReadIndex(input));scripts[other]=table;
        }
        return table.GetValueOrDefault(scriptId);
    }
    internal void Read(string path,Stream input,Action<int,string,string,string> emit,Action<int,string,string> textAsset,Action<string> incomplete)
    {
        if(!string.Equals(Path.GetDirectoryName(path),root,StringComparison.OrdinalIgnoreCase))throw new NotSupportedException();
        var index=ReadIndex(input);
        scripts[path]=ReadScripts(input,index);
        int unknown=0,invalid=0;long total=0;
        foreach(var row in index.Objects.Values)
        {
            token.ThrowIfCancellationRequested();
            if(row.Class is not (49 or 114))continue;
            if((total+=row.Size)>128L*1024*1024){incomplete("旧版资源对象超过本次读取上限");break;}
            try
            {
                var r=Object(input,row);
                if(row.Class==49)
                {
                    string name=r.Text(),body=r.Text(4*1024*1024);
                    if(r.Left>0)_=r.Text(4096);
                    if(r.Left!=0)throw new InvalidDataException();
                    textAsset(row.Id,name,body);continue;
                }
                r.Skip(8);if(r.Bytes(1)[0]>1)throw new InvalidDataException();r.Align();
                var script=Lookup(path,index,r.Int(),r.Int());_=r.Text(4096);
                if(script is null){unknown++;continue;}
                var values=Decode(script,r);
                foreach(var (location,value) in values)emit(row.Id,script.FullName,location,value);
            }
            catch(NotSupportedException){unknown++;}
            catch(Exception e)when(e is InvalidDataException or DecoderFallbackException or BadImageFormatException or EndOfStreamException){invalid++;}
        }
        if(unknown>0)incomplete(UiLanguage.FormatTemplate("旧版组件有 {0} 个字段结构尚未支持，运行时继续补译",unknown));
        if(invalid>0)incomplete(UiLanguage.FormatTemplate("有 {0} 个旧版组件未通过完整性检查，已跳过这些组件",invalid));
    }
}
