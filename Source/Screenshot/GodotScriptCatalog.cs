using System.Buffers.Binary;
using System.Text;

namespace ScreenshotTranslationUiTester;

internal static partial class GodotScriptCatalog
{
    private static readonly UTF8Encoding TextEncoding=new(false,true);
    private readonly record struct Token(int Kind,string? Text,int Line,long? Number=null);

    internal static byte[]? TokenBuffer(byte[] data,out int version)
    {
        version=0;
        if (data.Length<12 || !data.AsSpan().StartsWith("GDSC"u8)) return null;
        version=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (version is not (100 or 101)) return null;
        int expected=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        if (expected is <0 or >16777216) throw new InvalidDataException("GDScript 资源大小无效。");
        if (expected==0) return data[12..];
        try
        {
            using var input=new MemoryStream(data,12,data.Length-12,false);
            using var decoder=new ZstdSharp.DecompressionStream(input);
            byte[] output=new byte[expected];
            decoder.ReadExactly(output);
            if (decoder.ReadByte()!=-1) throw new InvalidDataException("GDScript 解压长度不符。");
            return output;
        }
        catch (ZstdSharp.ZstdException ex) { throw new InvalidDataException("GDScript 压缩内容无效。",ex); }
    }

    // Mirror the engine bridge's tokenizer versions 100/101. Read primitive
    // constants only. Never instantiate a Script or deserialize an Object.
    internal static void Read(byte[] data,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken ct)
    {
        if(data.Length>=24 && data.AsSpan().StartsWith("GDSC"u8) && BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4))==13){
            ReadTokens(ReadLegacyTokens(data,ct),file,hash,catalog,ct);return;
        }
        var body=TokenBuffer(data,out int version) ?? throw new InvalidDataException("未识别的 GDScript 编译格式。");
        using var stream=new MemoryStream(body,false);
        using var r=new BinaryReader(stream);
        int Count(int max){uint n=r.ReadUInt32();return n<=max?(int)n:throw new InvalidDataException("GDScript 计数无效。");}
        void Skip(long n){if(n<0||n>stream.Length-stream.Position)throw new EndOfStreamException();stream.Position+=n;}
        byte[] Bytes(int n){if(n>stream.Length-stream.Position)throw new EndOfStreamException();return r.ReadBytes(n);}
        string StringValue(){int len=Count(1048576);string s=TextEncoding.GetString(Bytes(len));Skip((4-len%4)%4);return s;}
        int ids=Count(50000),constants=Count(100000),lines=Count(250000);
        if(version==100)Skip(4);
        int total=Count(250000);
        var names=new string[ids];var literals=new string?[constants];var numbers=new long?[constants];
        for(int i=0;i<ids;i++){
            ct.ThrowIfCancellationRequested();
            byte[] bytes=Bytes(Count(16384)*4);
            for(int j=0;j<bytes.Length;j++)bytes[j]^=0xb6;
            names[i]=Encoding.UTF32.GetString(bytes);
        }
        for(int i=0;i<constants;i++){
            ct.ThrowIfCancellationRequested();
            uint header=r.ReadUInt32();
            switch(header&0xffff){
                case 0: break;
                case 2: numbers[i]=(header&0x10000)!=0?r.ReadInt64():r.ReadInt32();break;
                case 1: case 3: Skip((header&0x10000)!=0?8:4);break;
                case 4: literals[i]=StringValue();break;
                case 21: StringValue();break; // StringName is an identifier.
                case 22:
                    uint n=r.ReadUInt32(),subs=r.ReadUInt32();Skip(4);
                    long count=(n&0x7fffffff)+(long)subs;
                    if ((n&0x80000000)==0 || count>4096)throw new InvalidDataException("节点路径格式无效。");
                    for(int j=0;j<count;j++)StringValue();
                    break;
                default: throw new InvalidDataException("不支持此 GDScript 常量格式。");
            }
        }
        Skip(lines*16L);
        var tokens=new Token[total];
        for(int i=0;i<total;i++){
            ct.ThrowIfCancellationRequested();
            uint raw=r.ReadByte();
            if((raw&128)!=0){stream.Position--;raw=r.ReadUInt32();}
            int line=r.ReadInt32(),kind=(int)(raw&127),index=(int)(raw>>8);
            string? text=kind switch{1 or 2 when index<ids=>names[index],3 when index<constants=>literals[index],
                1 or 2 or 3=>throw new InvalidDataException("GDScript 索引无效。"),_=>null};
            tokens[i]=new(kind,text,line,kind==3?numbers[index]:null);
        }
        if(stream.Position!=stream.Length)throw new InvalidDataException("GDScript 长度不符。");
        ReadTokens(tokens,file,hash,catalog,ct);
    }
    private static void ReadTokens(Token[] tokens,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken ct)
    {
        int total=tokens.Length;
        ReadDisplayCollections(tokens,file,hash,catalog,ct);
        for(int i=2;i<total;i++){
            var current=tokens[i];if(current.Kind!=3||current.Text is not {} value)continue;
            var previous=tokens[i-1];var member=tokens[i-2];
            bool assignment=i>=3 && tokens[i-3].Kind==81 && previous.Kind==28 && member.Kind==2 &&
                member.Text is ("text" or "bbcode_text" or "tooltip_text" or "hint_tooltip" or "placeholder_text" or "dialog_text" or "window_title");
            bool argument=previous.Kind==77 && member.Kind==2 && member.Text is
                ("tr" or "tr_n" or "set_text" or "set_bbcode" or "append_text" or "add_text" or "set_tooltip_text" or "set_placeholder_text" or "add_item" or "add_check_item" or "add_radio_check_item" or "set_dialog_text" or "set_window_title" or "set_tooltip" or "add_tab" or "add_separator");
            // A complete second argument to a list, tab, and TreeItem display setter.
            if(i>=5 && previous.Kind==79 && tokens[i-3].Kind==77 && tokens[i-4].Kind==2 && tokens[i-5].Kind==81 &&
               (member.Kind==2 || member.Number>=0) && tokens[i-4].Text is
                   ("set_item_text" or "set_item_tooltip" or "set_tab_title" or "set_tab_tooltip" or "set_column_title" or "set_text" or "set_tooltip" or "set_tooltip_text"))
                argument=true;
            bool complete=i+1==total || tokens[i+1].Kind is 78 or 79 or 80 || (assignment && tokens[i+1].Line!=current.Line);
            if(!complete && tokens[i+1].Kind is 27 or 40) complete=NewDisplayValue(value);
            if ((assignment||argument) && complete && GodotBinaryCatalog.DisplayValue(value) &&
                !GameResourcePath.IsProgram(value) && !GameResourcePath.IsFile(value))
                catalog.Add(value,file,$"line:{current.Line}/token:{i}",hash,"godot-script-display");
        }
    }
}
