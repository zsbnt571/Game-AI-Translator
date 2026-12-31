using System.Reflection;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Reads serialized Godot resources as data. External references and Script fields
// are never loaded. Variant tags mirror the engine bridge's binary scene reader.
internal sealed class GodotBinaryCatalog
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    private readonly BinaryReader reader;
    private readonly CancellationToken token;
    private readonly string file,hash;
    private readonly ScriptOfflineCatalog catalog;
    private string[] names=[];
    private int format,realSize,items;
    private bool includeDisplay;
    private GodotBinaryCatalog(BinaryReader reader,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken token)
    {this.reader=reader;this.file=file;this.hash=hash;this.catalog=catalog;this.token=token;}

    internal static void Read(byte[] encoded,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken token,bool includeDisplay=true)
    {
        bool compressed=encoded.AsSpan().StartsWith("RSCC"u8);
        byte[] bytes=compressed?GodotResourceCompression.Unwrap(encoded):encoded;
        using var s=new MemoryStream(bytes,false);
        using var r=new BinaryReader(s,Utf8);
        if(!compressed)s.Position=4;
        try { new GodotBinaryCatalog(r,file,hash,catalog,token){includeDisplay=includeDisplay}.Parse(); }
        catch(InvalidDataException e) { throw new InvalidDataException($"{e.Message}（资源偏移 {s.Position}）",e); }
    }
    private static InvalidDataException Invalid()=>new("Godot 序列化资源结构无效。");
    private long Remaining=>reader.BaseStream.Length-reader.BaseStream.Position;
    private void Skip(long n)
    {
        if(n<0||n>Remaining)throw Invalid();
        reader.BaseStream.Position+=n;
    }
    private int Number()=>reader.ReadInt32();
    private int Count()
    {
        int n=Number()&int.MaxValue;
        if(n>1000000)throw Invalid();
        return n;
    }
    private string String(int? size=null)
    {
        int n=size??Number();
        if(n<0||n>1048576||n>Remaining)throw Invalid();
        return Utf8.GetString(reader.ReadBytes(n)).TrimEnd('\0');
    }
    private string Name()
    {
        uint index=reader.ReadUInt32();
        if((index&0x80000000)!=0)return String((int)(index&int.MaxValue));
        return index<names.Length?names[index]:throw Invalid();
    }
    private T[] ArrayOf<T>(Func<T> next)
    {
        int n=Count();
        if(n>Remaining/4)throw Invalid();
        var result=new T[n];for(int i=0;i<n;i++)result[i]=next();
        return result;
    }
    private object? Variant(int depth)
    {
        if(depth>48||++items>2000000)throw Invalid();
        if((items&127)==0)token.ThrowIfCancellationRequested();
        int type=Number();
        switch(type)
        {
            case 1: case 42: case 43:return null;
            case 2: case 3: case 23:return Number();
            case 40:return reader.ReadInt64();
            case 5: case 44:return String();
            case 4:Skip(realSize);break;
            case 41:Skip(8);break;
            case 10: case 11: case 12: case 13: case 14: case 15: case 16: case 17: case 18: case 50: case 52:
                Skip(realSize*(type switch {10=>2,12=>3,15 or 18=>6,16=>9,17=>12,52=>16,_=>4}));break;
            case 20:Skip(16);break;
            case 45: case 46: case 47: case 51:Skip(4*(type switch{45=>2,47=>3,_=>4}));break;
            case 22:
                int n=reader.ReadUInt16()+(reader.ReadUInt16()&0x7fff)+(format<3?1:0);
                for(int i=0;i<n;i++)Name();
                break;
            case 24:
                int obj=Number();
                if(obj is 2 or 3)Skip(4);
                else if(obj==1){String();String();}
                else if(obj!=0)throw Invalid();
                break;
            case 26:
                int count=Count();var map=new Dictionary<string,object?>(StringComparer.Ordinal);
                for(int i=0;i<count;i++)
                {
                    var key=Variant(depth+1);var value=Variant(depth+1);
                    if(key is string text)map[text]=value;
                    else if(key is object?[] {Length:2} pair && pair[0] is string context&&pair[1] is string msgid)
                        map[context+"\x04"+msgid]=value;
                }
                return map;
            case 30:return ArrayOf(()=>Variant(depth+1));
            case 31:
                int bytes=Number();if(bytes<0||bytes>GodotOfflineCatalog.MaxResource||bytes>Remaining)throw Invalid();
                var data=reader.ReadBytes(bytes);Skip((4-bytes%4)%4);return data;
            case 32:return ArrayOf(Number);
            case 34:return ArrayOf(()=>String());
            case 33: case 35: case 36: case 37: case 48: case 49: case 53:
                int stride=type switch{33=>4,35=>3*realSize,36=>16,37=>2*realSize,53=>4*realSize,_=>8};
                Skip((long)stride*Count());break;
            default:throw new InvalidDataException("尚不支持 Godot Variant 类型 "+type);
        }
        return null;
    }
    private void Parse()
    {
        if(Number()!=0)throw new InvalidDataException("暂未支持大端序 Godot 资源。");
        realSize=Number()==0?4:8;
        int major=Number();Number();format=Number();
        if(major is not (3 or 4)||format<1||format>(major==3?5:6))throw new InvalidDataException("未识别 Godot 资源版本。");
        String();Skip(8);int flags=0;
        if(major==4)
        {
            flags=Number();realSize=(flags&4)!=0?8:4;Skip(8);
            if((flags&8)!=0)String();
            Skip(44);
        }
        else Skip(56);
        names=ArrayOf(()=>String());
        int external=Count();
        for(int i=0;i<external;i++){String();String();if((flags&2)!=0)Skip(8);}
        long[] offsets=ArrayOf(()=>{String();return reader.ReadInt64();});
        foreach(long offset in offsets)
        {
            token.ThrowIfCancellationRequested();
            if(offset<0||offset>=reader.BaseStream.Length)throw Invalid();
            reader.BaseStream.Position=offset;
            string type=String();
            if(includeDisplay&&type=="Resource")
            {
                // Subresources have independent offsets. An unfamiliar Variant must not hide a later PackedScene.
                try
                {
                    int fields=Count();
                    bool style=false,animation=false;var display=new List<(string Key,string Text)>();
                    for(int i=0;i<fields;i++)
                    {
                        string key=Name();var value=Variant(0);
                        animation|=key is "sprite_frames" or "animation_library";
                        style|=key is "base_overrides" or "layer_list" or "shader_parameter";
                        if(value is string s && GodotDisplayData.Field(key) && GodotDisplayData.NamedValue(key,s))
                            display.Add((key,s));
                    }
                    foreach(var field in display)
                        if(!field.Key.Equals("name",StringComparison.OrdinalIgnoreCase)||!style&&(!animation||display.Any(p=>p.Key!=field.Key)))
                            catalog.Add(field.Text,file,$"resource:{offset}/{field.Key}",hash,"godot-resource");
                }
                catch(Exception e) when(e is IOException or InvalidDataException or OverflowException)
                {catalog.Issue(file,e.Message);}
                continue;
            }
            if(type is not ("PackedScene" or "Translation" or "OptimizedTranslation" or "PHashTranslation"))continue;
            int n=Count();var properties=new Dictionary<string,object?>(StringComparer.Ordinal);
            for(int i=0;i<n;i++){string key=Name();properties[key]=Variant(0);}
            if(type=="PackedScene")
            {
                if(properties.GetValueOrDefault("_bundled") is Dictionary<string,object?> bundle)Scene(bundle,major);
                continue;
            }
            string locale=ScriptOfflineCatalog.Locale(properties.GetValueOrDefault("locale") as string??Path.GetFileNameWithoutExtension(file).Split('.').Last());
            if(properties.GetValueOrDefault("bucket_table") is int[] buckets && properties.GetValueOrDefault("strings") is byte[] strings)
                Optimized(buckets,strings,locale);
            else if(properties.GetValueOrDefault("messages") is Dictionary<string,object?> messages)
                foreach(var (key,value) in messages)
                {
                    if(value is string s)
                    {
                        catalog.Add(s,file,"messages/"+key,hash,"godot-translation",locale);
                        catalog.Localized(locale, key.Contains('\u0004') ? key : "\u0004"+key, s);
                    }
                    else if(value is string[] alternatives)foreach(string alt in alternatives)catalog.Add(alt,file,"messages/"+key,hash,"godot-translation",locale);
                    else if(value is object?[] forms)foreach(var alt in forms.OfType<string>())catalog.Add(alt,file,"messages/"+key,hash,"godot-translation",locale);
                }
        }
    }
    internal static bool DisplayProperty(string key)=>key is "text" or "bbcode_text" or "tooltip_text" or "hint_tooltip" or "placeholder_text" or "dialog_text" or "window_title" ||
        key.StartsWith("popup/item_",StringComparison.Ordinal)&&key.EndsWith("/text",StringComparison.Ordinal) ||
        key.Length>10 && key.StartsWith("item_",StringComparison.Ordinal)&&key.EndsWith("/text",StringComparison.Ordinal)&&
            key.AsSpan(5,key.Length-10).IndexOfAnyExceptInRange('0','9')<0;
    internal static bool DisplayValue(string value)=>value.Any(char.IsLetter)&&!value.StartsWith("res://",StringComparison.Ordinal)&&
        !(value.Contains('_')&&!value.Any(char.IsWhiteSpace)&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'));
    // In Godot 3, the "items" property is a flattened sequence, with a
    // control-dependent stride. Icons, custom metadata and actions stay opaque.
    internal static IEnumerable<(int Index,string Caption)> CollectionCaptions(string type,object?[] cells)
    {
        int stride=type switch {"ItemList"=>3,"OptionButton"=>5,"PopupMenu"=>10,_=>0};
        if(stride==0||cells.Length%stride!=0)yield break;
        for(int i=0;i<cells.Length;i+=stride)
            if(cells[i] is not string||cells[i+2] is not int)yield break;
        for(int i=0;i<cells.Length;i+=stride)
            if(cells[i] is string s&&DisplayValue(s)&&!GameResourcePath.IsFile(s)&&!GameResourcePath.IsProgram(s))
                yield return(i/stride,s);
    }
    private void Scene(Dictionary<string,object?> bundle,int major)
    {
        if(bundle.GetValueOrDefault("names") is not string[] labels || bundle.GetValueOrDefault("nodes") is not int[] nodes ||
            bundle.GetValueOrDefault("variants") is not object?[] variants || bundle.GetValueOrDefault("node_count") is not int count)throw Invalid();
        if(count is <0 or >100000)throw Invalid();
        int cursor=0;
        for(int i=0;i<count;i++)
        {
            if(cursor>nodes.Length-6)throw Invalid();
            int type=nodes[cursor+2],node=nodes[cursor+3]&0x3ffff,fields=nodes[cursor+5];cursor+=6;
            if(fields<0||fields*2L+1>nodes.Length-cursor)throw Invalid();
            for(int j=0;j<fields;j++)
            {
                int k=nodes[cursor++]&0x3fffffff,v=nodes[cursor++]&0x3fffffff;
                if(major==3 && (uint)type<labels.Length && k<labels.Length && labels[k]=="items" &&
                   v<variants.Length && variants[v] is object?[] cells)
                    foreach(var (index,caption) in CollectionCaptions(labels[type],cells))
                        catalog.Add(caption,file,$"node:{i}/items/{index}/text",hash,"godot-scene");
                if(k<labels.Length&&v<variants.Length&&variants[v] is string text&&
                   (DisplayProperty(labels[k])?DisplayValue(text):includeDisplay&&GodotDisplayData.Field(labels[k])&&GodotDisplayData.NamedValue(labels[k],text)))
                    catalog.Add(text,file,$"node:{i}/{(node<labels.Length?labels[node]:"")}/{labels[k]}",hash,"godot-scene");
            }
            int groups=nodes[cursor++];if(groups<0||groups>nodes.Length-cursor)throw Invalid();cursor+=groups;
        }
    }
    private static readonly Lazy<byte[][]> Smaz = new(() =>
    {
        // The embedded runtime and the offline reader share the licensed codebook.
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.Godot4TranslationBridge.gd")??throw new IOException("缺少 Godot 压缩词表。");
        using var reader=new StreamReader(stream);
        string script=reader.ReadToEnd();const string start="const SMAZ = ";
        int at=script.IndexOf(start,StringComparison.Ordinal);if(at<0)throw Invalid();
        var parser=new Utf8JsonReader(Encoding.UTF8.GetBytes(script[(at+start.Length)..]));
        string[] entries=JsonSerializer.Deserialize<string[]>(ref parser)??throw Invalid();
        if(entries.Length!=254)throw Invalid();
        return entries.Select(Encoding.UTF8.GetBytes).ToArray();
    });
    private static string Expand(ReadOnlySpan<byte> input,int length)
    {
        if(length==input.Length)return Utf8.GetString(input).TrimEnd('\0');
        byte[] result=new byte[length];int written=0,at=0;
        while(at<input.Length)
        {
            int code=input[at++];ReadOnlySpan<byte> part;
            if(code<254)part=Smaz.Value[code];
            else
            {
                if(at>=input.Length)throw Invalid();
                int n=code==254?1:input[at++]+1;
                if(n>input.Length-at)throw Invalid();
                part=input.Slice(at,n);at+=n;
            }
            if(part.Length>result.Length-written)throw Invalid();
            part.CopyTo(result.AsSpan(written));written+=part.Length;
        }
        if(written!=length)throw Invalid();
        return Utf8.GetString(result).TrimEnd('\0');
    }
    private void Optimized(int[] buckets,byte[] strings,string locale)
    {
        for(int at=0;at<buckets.Length;)
        {
            if(at>buckets.Length-2)throw Invalid();
            int n=buckets[at];at+=2;
            if(n<0||4L*n>buckets.Length-at)throw Invalid();
            for(int i=0;i<n;i++,at+=4)
            {
                int offset=buckets[at+1],size=buckets[at+2],length=buckets[at+3];
                if(offset<0||size<0||length<0||offset>strings.Length-size)throw Invalid();
                if(length>24000)continue;
                string value=Expand(strings.AsSpan(offset,size),length);
                catalog.Add(value,file,"bucket:"+at,hash,"godot-optimized-translation",locale);
            }
        }
    }
}
