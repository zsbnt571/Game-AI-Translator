using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static partial class LcfScenario
{
    internal const string Boundary="EasyRPG 地图对白可预译。添加补丁后启动，退出自动还原。旧编码仅限兼容资源。";
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    static readonly Regex Controls=new(@"\\(?:[A-Za-z](?:\[[0-9]{1,8}\])?|.)?|\$[A-Za-z]?",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static bool Ascii(ReadOnlySpan<byte> b)=>!b.ContainsAnyInRange((byte)128,(byte)255);
    static byte[] Load(string file,int limit=Limit)
    {
        if(!Regular(file))throw new InvalidDataException();
        using var stream=File.OpenRead(file);
        return Bytes(stream,stream.Length,limit);
    }
    // Only the bundled EasyRPG interpreter, never RPG_RT or a lookalike.
    // Detect only an explicit codepage or an actual successful decoder selection.
    static (byte[] Before,byte[] After) EncodingPlan(string dir)
    {
        var bytes=Load(Path.Combine(dir,"RPG_RT.ini"),65536);
        if(!Ascii(bytes)||bytes.Contains((byte)0))throw new InvalidDataException();
        var ini=Encoding.ASCII.GetString(bytes);
        bool easy=false,seen=false,header=false;
        int page=0;
        foreach(string ln in ini.Split('\n'))
        {
            var s=ln.Trim();
            if(s.StartsWith('['))
            {
                if(!s.EndsWith(']'))throw new InvalidDataException();
                easy=s.Equals("[EasyRPG]",StringComparison.OrdinalIgnoreCase);
                if(easy&&seen)throw new InvalidDataException();
                if(easy)seen=true;
                if(s.Equals("[RPG_RT]",StringComparison.OrdinalIgnoreCase))header=true;
            }
            else if(s.StartsWith("Encoding",StringComparison.OrdinalIgnoreCase))
            {
                if(!easy||page!=0)throw new InvalidDataException();
                page=s.ToLowerInvariant() switch{"encoding=65001"=>65001,"encoding=1252"=>1252,_=>throw new InvalidDataException()};
            }
        }
        if(!header)throw new InvalidDataException();
        if(page==65001)return(bytes,bytes);
        if(page==1252)return(bytes,Encoding.ASCII.GetBytes(ini.Replace("Encoding=1252","Encoding=65001",StringComparison.OrdinalIgnoreCase)));
        if(seen)throw new InvalidDataException();
        string log=Encoding.ASCII.GetString(Load(Path.Combine(dir,"easyrpg_log.txt"),1024*1024));
        var last=log.Split('\n').LastOrDefault(line=>line.Contains("Detected encoding: ",StringComparison.Ordinal));
        if(last==null||!last.TrimEnd().EndsWith("Detected encoding: ibm-5348_P100-1997",StringComparison.Ordinal))
            throw new InvalidDataException();
        return(bytes,Encoding.ASCII.GetBytes(ini+"\r\n[EasyRPG]\r\nEncoding=65001\r\n"));
    }
    internal static bool CanPatch(GameInfo game)
    {
        try
        {
            if(!Regular(game.ExePath))return false;
            var info=FileVersionInfo.GetVersionInfo(game.ExePath);
            if(info.ProductName!="EasyRPG Player"||info.CompanyName!="EasyRPG Project"||
                new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart)<new Version(0,6,2))return false;
            string dir=Path.GetDirectoryName(game.ExePath)!;
            EncodingPlan(dir);
            return Magic(Path.Combine(dir,"RPG_RT.ldb"),"\u000bLcfDataBase"u8)&&Magic(Path.Combine(dir,"RPG_RT.lmt"),"\nLcfMapTree"u8);
        }
        catch(Exception e)when(Recoverable(e)||e is System.ComponentModel.Win32Exception){return false;}
    }
    static void Put(Stream s,int n)
    {
        if(n<0)throw new InvalidDataException();
        int shift=0;
        for(int i=n;i>=128;i>>=7)shift+=7;
        for(;shift>0;shift-=7)s.WriteByte((byte)(128|((n>>shift)&127)));
        s.WriteByte((byte)(n&127));
    }
    static void PutField(Stream s,ReadOnlySpan<byte> bytes)
    {
        if(s.Length+bytes.Length>Limit)throw new InvalidDataException();
        Put(s,bytes.Length);
        s.Write(bytes);
    }
    static int Positive(ReadOnlySpan<byte> data,ref int i)
    {
        int v=Number(data,ref i);
        return v>=0?v:throw new InvalidDataException();
    }
    // Rebuild the lengths of the modified event, page, command list and string.
    // Byte ranges containing opcodes, indentation and parameters are immutable.
    static byte[] Commands(ReadOnlySpan<byte> data,bool legacy,IReadOnlyDictionary<string,string> map,ref int count)
    {
        int pos=0;
        using var result=new MemoryStream();
        while(pos<data.Length)
        {
            int at=pos,op=Positive(data,ref pos);
            Positive(data,ref pos);
            result.Write(data[at..pos]);
            var field=Field(data,ref pos);
            if(legacy&&!Ascii(field))throw new InvalidDataException();
            if(op is 10110 or 20110 && field.Length>0)
            {
                string text=Utf8.GetString(field).Trim();
                if(map.TryGetValue(text,out var target)&&!string.IsNullOrWhiteSpace(target)&&target.Length<=2048&&
                   !target.Any(char.IsControl)&&target!=text&&
                   Controls.Matches(text).Select(m=>m.Value).SequenceEqual(Controls.Matches(target).Select(m=>m.Value)))
                {
                    field=Utf8.GetBytes(target);
                    count++;
                }
            }
            PutField(result,field);
            at=pos;
            int n=Positive(data,ref pos);
            if(n>65535)throw new InvalidDataException();
            for(int i=0;i<n;i++)Number(data,ref pos);
            result.Write(data[at..pos]);
        }
        return result.ToArray();
    }
    static int ArrayCount(ReadOnlySpan<byte> data,ref int pos,MemoryStream w)
    {
        int n=Positive(data,ref pos);
        if(n>100000)throw new InvalidDataException();
        Put(w,n);
        return n;
    }
    internal static byte[] RewriteMap(byte[] bytes,bool legacy,IReadOnlyDictionary<string,string> map,ref int count)
    {
        int previous=count;
        var rows=Messages(bytes);
        byte[] Fields(ReadOnlySpan<byte> data,int level,ref int changes)
        {
            using var dest=new MemoryStream();
            int p=0,n=level==0?1:ArrayCount(data,ref p,dest);
            for(int i=0;i<n;i++)
            {
                if(level!=0)Put(dest,Positive(data,ref p));
                bool commands=false;
                while(p<data.Length||level!=0)
                {
                    int key=Positive(data,ref p);
                    if(key==0){dest.WriteByte(0);break;}
                    var val=Field(data,ref p);
                    Put(dest,key);
                    if((level,key) is (0,81) or (1,5))
                        PutField(dest,Fields(val,level+1,ref changes));
                    else if(level==2&&key==51)
                    {
                        int off=0,len=Positive(val,ref off);
                        if(commands||off!=val.Length||Positive(data,ref p)!=52)throw new InvalidDataException();
                        commands=true;
                        var block=Field(data,ref p);
                        if(len!=block.Length)throw new InvalidDataException();
                        var body=Commands(block,legacy,map,ref changes);
                        using var size=new MemoryStream();
                        Put(size,body.Length);
                        PutField(dest,size.ToArray());
                        Put(dest,52);
                        PutField(dest,body);
                    }
                    else
                    {
                        if(level==2&&key==52||legacy&&!(level==0&&key is 71 or 72)&&!Ascii(val))
                            throw new InvalidDataException();
                        PutField(dest,val);
                    }
                }
            }
            if(p!=data.Length)throw new InvalidDataException();
            return dest.ToArray();
        }
        byte[] modified=[..bytes[..11],..Fields(bytes.AsSpan(11),0,ref count)];
        if(previous==count)return bytes;
        if(modified.Length>Limit||Messages(modified).Length!=rows.Length)throw new InvalidDataException();
        return modified;
    }
    // A codepage switch is global. Preserve the existing decoded database
    // strings. Reject any unknown high-byte fields, including actor names and
    // asset references that may be persisted in a save. Never edit a save.
    static byte[] PromoteDatabase(byte[] raw)
    {
        if(!raw.AsSpan().StartsWith("\u000bLcfDataBase"u8))throw new InvalidDataException();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp=Encoding.GetEncoding(1252,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        static bool Binary(int table,int key)=>(table,key) is (11,31 or 80) or (13,70) or (15,2)
            or (19,6 or 12) or (22,85) or (30,31) or (32,10);
        static bool Text(int table,int key)=>(table,key) is (12,1 or 2 or 3 or 4) or (13,1 or 2)
            or (14 or 15 or 16 or 17 or 18 or 19,1) or (21,>=1 and <=160) or (22,20);
        byte[] ConvertTable(ReadOnlySpan<byte> data,int table)
        {
            using var dest=new MemoryStream();
            bool records=table is not (0 or 21 or 22 or 29);
            int p=0,n=records?ArrayCount(data,ref p,dest):1;
            for(int i=0;i<n;i++)
            {
                if(records)Put(dest,Positive(data,ref p));
                while(p<data.Length||records)
                {
                    int key=Positive(data,ref p);
                    Put(dest,key);
                    if(key==0)break;
                    var val=Field(data,ref p);
                    if(!Ascii(val))
                    {
                        if(table==0)
                        {
                            if(key is not (>=11 and <=25 or 29 or 30 or 32))throw new InvalidDataException();
                            val=ConvertTable(val,key);
                        }
                        else if(Text(table,key))
                        {
                            if(val.Length>16384||val.ContainsAnyInRange((byte)0,(byte)8))throw new InvalidDataException();
                            var text=cp.GetString(val);
                            if(!val.SequenceEqual(cp.GetBytes(text)))throw new InvalidDataException();
                            val=Utf8.GetBytes(text);
                        }
                        else if(!Binary(table,key))
                        {
                            int first=0;
                            if(key==1||Number(val,ref first)<0||first!=val.Length)throw new InvalidDataException();
                        }
                    }
                    PutField(dest,val);
                }
            }
            if(p!=data.Length)throw new InvalidDataException();
            return dest.ToArray();
        }
        return [..raw[..12],..ConvertTable(raw.AsSpan(12),0)];
    }
    internal static void Prepare(GameInfo game,IReadOnlyDictionary<string,string> map,ScenarioFilePatch patch,CancellationToken token)
    {
        string dir=Path.GetDirectoryName(game.ExePath)!;
        var ini=EncodingPlan(dir);
        bool legacy=!ReferenceEquals(ini.Before,ini.After);
        if(legacy)
        {
            if(!Ascii(Load(Path.Combine(dir,"RPG_RT.lmt")))||Find(dir,"*.lsd").Any())throw new InvalidDataException();
            string db=Path.Combine(dir,"RPG_RT.ldb");
            var data=Load(db);
            patch.Add(db,data,PromoteDatabase(data));
            patch.Add(Path.Combine(dir,"RPG_RT.ini"),ini.Before,ini.After);
        }
        long total=0;
        int count=0;
        foreach(string file in Find(dir,"*.lmu"))
        {
            token.ThrowIfCancellationRequested();
            string name=Path.GetFileNameWithoutExtension(file);
            if(name.Length!=7||!name.StartsWith("Map",StringComparison.OrdinalIgnoreCase)||!name[3..].All(char.IsAsciiDigit))
                throw new InvalidDataException();
            var bytes=Load(file);
            if((total+=bytes.Length)>128L*1024*1024)throw new InvalidDataException();
            patch.Add(file,bytes,RewriteMap(bytes,legacy,map,ref count));
        }
        if(count==0)throw new InvalidDataException();
    }
}
