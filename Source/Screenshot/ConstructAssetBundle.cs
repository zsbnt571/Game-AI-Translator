using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class ConstructAssetBundle
{
    internal const string Engine="Construct 3 / WebView2";
    internal const string Detail="已识别 Construct 3（WebView2），暂不支持游戏内翻译。此导出使用封装资源，没有 NW.js 启动接口。可使用截图翻译。";

    internal static WebGame? Detect(string exe)
    {
        string manifest=WebGameAdapter.InGame(exe,"package.json");
        if(!File.Exists(manifest)||new FileInfo(manifest).Length>131072)return null;
        using var json=JsonDocument.Parse(File.ReadAllBytes(manifest));
        var root=json.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("bundle",out var bundle)||bundle.ValueKind!=JsonValueKind.Object||
            !bundle.TryGetProperty("type",out var type)||type.GetString()!="asset-bundle"||
            !bundle.TryGetProperty("assets-path",out var declared)||declared.GetString() is not {} rel)return null;
        string path=WebGameAdapter.InGame(exe,WebGameArchive.SafeName(rel.Replace('\\','/')));
        if(!File.Exists(path))return null;
        using var stream=File.OpenRead(path);
        Span<byte> magic=stackalloc byte[4];
        if(stream.ReadAtLeast(magic,4,false)!=4||!magic.SequenceEqual("c3ab"u8))return null;
        bool supported=false;
        try{supported=Supported(path);}
        catch(Exception e) when(e is InvalidDataException or IOException or ArgumentException or OverflowException){}
        return new(path,"WebView2","Construct 3","","",null,supported,supported?"资源包剧情预译与内嵌显示测试接入":Detail);
    }

    private const string Runtime="scripts/c3runtime.js";
    private const string Mark="/* Fusion Construct local session */";
    private static bool Supported(string file)
    {
        using var archive=new WebGameArchive(file,true);
        if(archive.UnreadableEntries!=0||!archive.Contains(Runtime)||!archive.Contains("scripts/main.js")||
            !archive.Contains("scripts/c3main.js")||!archive.Contains("data.json"))return false;
        string main=archive.Text("scripts/main.js",2*1024*1024);
        if(!main.Contains("exportType:\"windows-webview2\"")||
           !archive.Text("scripts/c3main.js",2*1024*1024).Contains("import \"./c3runtime.js\""))return false;
        int index=main.LastIndexOf("// start-export.js",StringComparison.Ordinal);
        if(index<0||main.Length-index>4096)return false;
        string launch=main[index..];
        if(!launch.Contains("useWorker:false")&&!System.Text.RegularExpressions.Regex.IsMatch(launch,
            @"const (\w{1,64})=false;[^;]{1,512}\{useWorker:\1,",System.Text.RegularExpressions.RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))return false;
        string js=archive.Text(Runtime,24*1024*1024);
        return js.Contains("_UpdateTextSettings(")&&js.Contains("_SetText(")&&js.Contains("_rendererText");
    }

    // Only relocate an entirely understood, contiguous uncompressed directory.
    // ReadDirectory bounds every offset. Preserve all names and non-script data.
    internal static void Append(string original,string stage,string bootstrap)
    {
        using(var archive=new WebGameArchive(original,true))
            if(!Supported(original)||archive.Text(Runtime,24*1024*1024).Contains(Mark))
                throw new IOException("资源包已有同名组件，未覆盖。");
        using var input=File.OpenRead(original);
        byte[] tail=Encoding.UTF8.GetBytes("\n;"+Mark+"\n"+bootstrap+"\n");
        long position=0,insert=-1;
        var edits=new List<(int Index,ulong Value)>();
        long start=ReadDirectory(input,(name,offset,size)=>{
            int entry=checked((int)input.Position-Encoding.UTF8.GetByteCount(name)-37);
            if(offset!=position)throw new InvalidDataException("Construct 资源包索引无效或版本尚未接入。");
            position=checked(position+size);
            if(name==Runtime){
                insert=position;
                edits.Add((entry+16,(ulong)(size+tail.Length)));
                edits.Add((entry+24,(ulong)(size+tail.Length)));
            }else if(insert>=0)edits.Add((entry+8,(ulong)(offset+tail.Length)));
        },()=>throw new InvalidDataException("此资源包含尚未支持的标志。"));
        if(insert<0||start+position!=input.Length)throw new InvalidDataException("Construct 资源包索引无效或版本尚未接入。");
        input.Position=0;
        byte[] header=new byte[checked((int)start)];input.ReadExactly(header);
        edits.Add((header.Length-8,(ulong)(position+tail.Length)));
        foreach(var (k,value) in edits)BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(k),value);
        using(var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            output.Write(header);byte[] buffer=new byte[131072];
            while(insert>0){int count=(int)Math.Min(insert,buffer.Length);input.ReadExactly(buffer,0,count);output.Write(buffer,0,count);insert-=count;}
            output.Write(tail);input.CopyTo(output);output.Flush(true);
        }
        using var check=new WebGameArchive(stage,true);
        if(check.UnreadableEntries!=0||!check.Read(Runtime,24*1024*1024).AsSpan().EndsWith(tail))
            throw new IOException("文件核对失败");
    }

    // The version-zero file directory uses big-endian lengths. Read only entries
    // stored verbatim. Unknown encodings stay unavailable to the offline reader.
    internal static long ReadDirectory(Stream input,Action<string,long,long> add,Action skip)
    {
        static InvalidDataException Invalid()=>new("Construct 资源包索引无效或版本尚未接入。");
        Span<byte> header=stackalloc byte[32];input.ReadExactly(header);
        if(!header[..4].SequenceEqual("c3ab"u8)||BinaryPrimitives.ReadUInt64BigEndian(header[4..])!=16||
            BinaryPrimitives.ReadUInt32BigEndian(header[12..])!=0||!header[16..20].SequenceEqual("fdir"u8))throw Invalid();
        ulong dirSize=BinaryPrimitives.ReadUInt64BigEndian(header[20..]);
        uint count=BinaryPrimitives.ReadUInt32BigEndian(header[28..]);
        if(dirSize is <4 or >16777216 ||count>100000||dirSize+40>(ulong)input.Length)throw Invalid();
        long end=28+(long)dirSize, start=end+12;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        Span<byte> item=stackalloc byte[37];var utf8=new UTF8Encoding(false,true);
        for(uint i=0;i<count;i++){
            if(input.Position+item.Length>end)throw Invalid();
            input.ReadExactly(item);
            ulong offset=BinaryPrimitives.ReadUInt64BigEndian(item[8..]),stored=BinaryPrimitives.ReadUInt64BigEndian(item[16..]),expanded=BinaryPrimitives.ReadUInt64BigEndian(item[24..]);
            uint nameLength=BinaryPrimitives.ReadUInt32BigEndian(item[33..]);
            if(nameLength is 0 or >2048||input.Position+nameLength>end)throw Invalid();
            byte[] bytes=new byte[nameLength];input.ReadExactly(bytes);
            string name=WebGameArchive.SafeName(utf8.GetString(bytes));
            if(!seen.Add(name))throw Invalid();
            if(BinaryPrimitives.ReadUInt64BigEndian(item)!=0||item[32]!=0||stored!=expanded){skip();continue;}
            ulong available=(ulong)(input.Length-start);
            if(offset>available||stored>available-offset)throw Invalid();
            add(name,(long)offset,(long)stored);
        }
        if(input.Position!=end)throw Invalid();
        Span<byte> blob=stackalloc byte[12];input.ReadExactly(blob);
        if(!blob[..4].SequenceEqual("blob"u8)||BinaryPrimitives.ReadUInt64BigEndian(blob[4..])!=(ulong)(input.Length-start))throw Invalid();
        return start;
    }
}
