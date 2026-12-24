namespace ScreenshotTranslationUiTester;

internal static partial class GodotScriptCatalog
{
    private static Token[] ReadLegacyTokens(byte[] data,CancellationToken ct)
    {
        using var stream=new MemoryStream(data,false);stream.Position=8;
        using var r=new BinaryReader(stream);
        int Count(int maximum){int n=r.ReadInt32();return n>=0&&n<=maximum?n:throw new InvalidDataException("GDScript 计数无效。");}
        byte[] Bytes(int n){if(n>stream.Length-stream.Position)throw new EndOfStreamException();return r.ReadBytes(n);}
        int ids=Count(50000),constants=Count(100000),lineCount=Count(250000),total=Count(250000);
        var names=new string[ids];var values=new string?[constants];var numbers=new long?[constants];
        for(int i=0;i<ids;i++){
            ct.ThrowIfCancellationRequested();var bytes=Bytes(Count(65536));
            for(int k=0;k<bytes.Length;k++)bytes[k]^=0xb6;
            names[i]=TextEncoding.GetString(bytes).TrimEnd('\0');
        }
        for(int i=0;i<constants;i++){
            int h=r.ReadInt32();
            switch(h&0xffff){
            case 0:break;
            case 1:r.ReadInt32();break;
            case 2:numbers[i]=(h&0x10000)!=0?r.ReadInt64():r.ReadInt32();break;
            case 3:Bytes((h&0x10000)!=0?8:4);break;
            case 4:int n=Count(1048576);values[i]=TextEncoding.GetString(Bytes(n));Bytes((4-n%4)%4);break;
            default:throw new InvalidDataException("不支持此 GDScript 常量格式。");
            }
        }
        var changes=new Dictionary<int,int>();
        for(int i=0;i<lineCount;i++){int pos=Count(total);changes[pos]=r.ReadInt32()&0xffffff;}
        var tokens=new List<Token>(total);int line=1;
        for(int i=0;i<total;i++){
            ct.ThrowIfCancellationRequested();uint raw=r.ReadByte();if((raw&128)!=0){stream.Position--;raw=r.ReadUInt32();}
            if(changes.TryGetValue(i,out var next))line=next;
            int type=(int)(raw&127),ix=(int)(raw>>8);
            if(type==89)continue;
            int kind=type switch{1=>2,2=>3,6=>61,20=>27,23=>28,38=>40,40=>42,41=>43,46=>48,48=>60,58=>57,59=>70,76=>73,77=>74,78=>75,79=>76,80=>77,81=>78,82=>79,83=>80,84=>81,86=>84,_=>-1};
            string? s=kind switch{2 when ix<ids=>names[ix],3 when ix<constants=>values[ix],2 or 3=>throw new InvalidDataException("GDScript 索引无效。"),_=>null};
            tokens.Add(new(kind,s,line,kind==3?numbers[ix]:null));
        }
        if(stream.Position!=stream.Length)throw new InvalidDataException("GDScript 长度不符。");
        return tokens.ToArray();
    }
}
