using System.Buffers.Binary;
using System.Text;
namespace ScreenshotTranslationUiTester;

// Only for the legacy CP932 print path. The dialogue, glossary and cache
// always contain real Unicode. Transport codes are local to the game font.
internal static class ArtemisLegacyFont
{
    const int Slots=2400;
    static readonly Lazy<Dictionary<char,char>> Substitutes=new(Create);
    static Dictionary<char,char> Create()
    {
        var jp=ArtemisScenario.Japanese();
        var cn=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        var map=new Dictionary<char,char>();
        var chinese=new HashSet<char>();
        for(int hi=0xb0;hi<=0xf7;hi++)
            for(int lo=0xa1;lo<=0xfe;lo++)
                if(hi!=0xd7||lo<0xfa)chinese.Add(cn.GetString([(byte)hi,(byte)lo])[0]);
        var carriers=new Queue<char>();
        var plain=Encoding.GetEncoding(932,new EncoderReplacementFallback(""),new DecoderReplacementFallback(""));
        for(int c=0x9fff;c>=0x4e00;c--)
        {
            char key=(char)c;
            if(chinese.Contains(key))continue;
            var bytes=plain.GetBytes(key.ToString());
            if(bytes.Length==2&&bytes[0]<=0xea&&plain.GetString(bytes)==key.ToString())carriers.Enqueue(key);
        }
        if(carriers.Count<Slots)throw new InvalidDataException();
        // Standard JIS slots outside GB2312. Never alter a source string.
        // A carrier is valid only for the duration of a translated print.
        for(int row=0xb0;row<=0xf7&&map.Count<Slots;row++)
        for(int col=0xa1;col<=0xfe&&map.Count<Slots;col++)
        {
            if(row==0xd7&&col>0xf9)continue;
            char ch=cn.GetString([(byte)row,(byte)col])[0];
            try{if(jp.GetString(jp.GetBytes(ch.ToString()))[0]==ch)continue;}
            catch(EncoderFallbackException){}
            map.TryAdd(ch,carriers.Dequeue());
        }
        return map;
    }
    static readonly Lazy<HashSet<char>> Used=new(()=>Substitutes.Value.Values.ToHashSet());
    internal static string? Encode(string text)
    {
        var chars=text.ToCharArray();
        for(int i=0;i<chars.Length;i++)
        {
            if(Used.Value.Contains(chars[i])||chars[i] is >= '\ue000' and <= '\uf8ff')return null;
            if(Substitutes.Value.TryGetValue(chars[i],out char c))chars[i]=c;
        }
        return Native(new string(chars));
    }

    // A ruby span keeps the engine's own typeface. Ordinary Japanese code
    // points are safe here, even those reserved in the optional remapped font.
    internal static string? Native(string wire)
    {
        if(wire.Any(c=>char.IsControl(c)||c is >= '\ue000' and <= '\uf8ff'))return null;
        var jp=ArtemisScenario.Japanese();
        try{return jp.GetString(jp.GetBytes(wire))==wire?wire:null;}
        catch(EncoderFallbackException){return null;}
    }

    // Work only on the shipped OFL payload, never on a user-supplied font.
    // Rebuild the Unicode cmap in a new in-memory sfnt; preserve CFF outlines,
    // Japanese mappings, copyright and licence fields. The original stays intact.
    internal static byte[] Render(byte[] font)
    {
        if(CatalogOrigins.Hash(font).ToUpperInvariant()!="3472A2A30A31B4BB71AE901453EEB54FF86022F8B6311BC08CB2EBEF65244CA3")throw new InvalidDataException();
        int U(int p)=>BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(p));
        int I(int p)=>BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(p));
        int Record(string name)=>Enumerable.Range(0,U(4)).Select(i=>12+16*i).Single(i=>Encoding.ASCII.GetString(font,i,4)==name);
        int cmap=Record("cmap"),map=I(cmap+8);
        var unicode=new SortedDictionary<int,int>();
        for(int i=map+4;i<map+4+8*U(map+2);i+=8)
        {
            int table=map+I(i+4);
            if(U(i)!=3||U(i+2)!=10||U(table)!=12)continue;
            for(int g=table+16;g<table+16+12*I(table+12);g+=12)
                for(int j=I(g);j<=I(g+4);j++)unicode[j]=I(g+8)+j-I(g);
        }
        foreach(var (c,alias) in Substitutes.Value)unicode[alias]=unicode[c];
        // A compact format 4 for older renderers, and format 12 for UCS-4.
        List<(int first,int last)> runs=[];
        foreach(int code in unicode.Keys.Where(c=>c<0x3100||c is >=0x4e00 and <=0x9fff or >=0xe000 and <0xe758 or >=0xff00 and <65535))
        {
            if(runs.Count==0||code>runs[^1].last+4)runs.Add((code,code));
            else runs[^1]=(runs[^1].first,code);
        }
        int count=runs.Count+1,pow=1,log=0;
        while(pow*2<=count){pow*=2;log++;}
        int size=16+count*8+runs.Sum(x=>2*(x.last-x.first+1));
        using var stream=new MemoryStream();
        byte[] temp=new byte[4];
        void Short(int n){BinaryPrimitives.WriteUInt16BigEndian(temp,checked((ushort)n));stream.Write(temp,0,2);}
        void Long(int n){BinaryPrimitives.WriteInt32BigEndian(temp,n);stream.Write(temp);}
        Short(0);Short(4);
        foreach(var (platform,id,offset) in new[]{(0,3,36),(0,4,36+size),(3,1,36),(3,10,36+size)})
        {Short(platform);Short(id);Long(offset);}
        Short(4);Short(size);Short(0);Short(2*count);Short(pow*2);Short(log);Short((count-pow)*2);
        foreach(var r in runs)Short(r.last);
        Short(65535);Short(0);
        foreach(var r in runs)Short(r.first);
        Short(65535);
        foreach(var r in runs)Short(0);
        Short(1);
        int distance=count;
        foreach(var r in runs){Short(2*distance);distance+=r.last-r.first;}
        Short(0);
        foreach(var r in runs)for(int j=r.first;j<=r.last;j++)Short(unicode.GetValueOrDefault(j));
        if(stream.Position!=36+size)throw new InvalidDataException();
        Long(12<<16);Long(16+12*unicode.Count);Long(0);Long(unicode.Count);
        foreach(var (code,id) in unicode){Long(code);Long(code);Long(id);}
        var tableBytes=stream.ToArray();
        int offset4=(font.Length+3)&~3;
        byte[] result=new byte[offset4+((tableBytes.Length+3)&~3)];
        font.CopyTo(result,0);
        tableBytes.CopyTo(result,offset4);
        void Write(int p,uint value)=>BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(p),value);
        uint Sum(int pos,int len)
        {
            uint checksum=0;
            for(int at=pos;at<pos+len;at+=4)checksum=unchecked(checksum+BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(at)));
            return checksum;
        }
        int name=Record("name"),start=I(name+8);
        for(int i=start+6;i<start+6+U(start+2)*12;i+=12)
        {
            if(U(i+6) is not (1 or 3 or 4 or 6 or 16))continue;
            string face="FusionLegacyCJK";
            int length=U(i+8);
            var encoding=U(i)==1?Encoding.ASCII:Encoding.BigEndianUnicode;
            int n=length/(U(i)==1?1:2);
            encoding.GetBytes(face.PadRight(n,'X')[..n]).CopyTo(result,start+U(start+4)+U(i+10));
        }
        Write(name+4,Sum(start,I(name+12)));
        Write(cmap+4,Sum(offset4,tableBytes.Length));
        Write(cmap+8,(uint)offset4);
        Write(cmap+12,(uint)tableBytes.Length);
        int check=I(Record("head")+8)+8;
        Write(check,0);
        Write(check,unchecked(0xb1b0afba-Sum(0,result.Length)));
        return result;
    }
}
