using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class GodotOfflineCatalog
{
    internal const string Boundary = "读取未加密 PCK 的本地化语言表和场景文本控件。程序拼接的对白、图片和视频内的字需要在游玩时检查。";
    internal const int MaxResource = 32 * 1024 * 1024;
    private const uint Pck = 0x43504447;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Member(string Path, long Offset, int Size, bool Encrypted);
    private sealed record DirectoryInfo(int Version, long FileBase, long Directory, string Path);
    private static DirectoryInfo Header(GodotEngine engine, BinaryReader r)
    {
        Stream stream = r.BaseStream;
        long start = 0;
        if (engine.Embedded)
        {
            stream.Position = stream.Length - 12;
            start = checked(stream.Length - 12 - (long)r.ReadUInt64());
        }
        stream.Position = start;
        if (r.ReadUInt32() != Pck) throw new InvalidDataException("主资源缺少 GDPC 标识。");
        int version = r.ReadInt32();
        if (version is < 1 or > 4) throw new InvalidDataException("当前读取器支持 PCK 1 至 4。");
        stream.Position += 12;
        if (version == 1) return new(1, 0, stream.Position + 64, engine.PackPath);
        uint flags = r.ReadUInt32();
        if ((flags & 1) != 0) throw new InvalidDataException("PCK 资源目录已加密。");
        if ((flags & ~2u) != 0) throw new InvalidDataException("当前读取器不支持分散目录或未知 PCK 标记。");
        long fileBase = checked((long)r.ReadUInt64() + (version >= 3 || (flags & 2) != 0 ? start : 0));
        long directory = version >= 3 ? checked(start + (long)r.ReadUInt64()) : stream.Position + 64;
        if (directory < start || directory > stream.Length - 4 || fileBase < 0 || fileBase > stream.Length)
            throw new InvalidDataException("PCK 资源目录偏移无效。");
        return new(version, fileBase, directory, engine.PackPath);
    }

    internal static OfflineTranslationCapability Inspect(string exe)
    {
        string path = Path.ChangeExtension(exe, ".pck");
        try
        {
            var engine = GodotGameAdapter.Detect(exe);
            if (engine is null) return new(File.Exists(path) ? OfflineResourceState.Unsupported : OfflineResourceState.Missing,
                path, "", File.Exists(path) ? "无法识别此 Godot 资源格式。" : "找不到 Godot 主资源：" + path);
            path = engine.PackPath;
            using var r = new BinaryReader(File.OpenRead(path));
            var header = Header(engine, r);
            return new(OfflineResourceState.Ready, path, $"Godot {engine.Major}.{engine.Minor} / PCK {header.Version}", Boundary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException or ArgumentException)
        { return new(OfflineResourceState.Unavailable, path, "", ex.Message); }
        catch (InvalidDataException ex)
        { return new(OfflineResourceState.Unsupported, path, "PCK", ex.Message); }
    }

    internal static RpgTextCatalogResult Read(GameInfo game, ApiSettings settings, CancellationToken token)
    {
        var engine = GodotGameAdapter.Detect(game.ExePath) ?? throw new IOException("无法定位 Godot 的主资源。");
        using var file = File.OpenRead(engine.PackPath);
        using var reader = new BinaryReader(file, Utf8, true);
        var header = Header(engine, reader);
        file.Position = header.Directory;
        int count = reader.ReadInt32();
        if (count is < 0 or > 500000) throw new InvalidDataException("PCK 资源数量无效。");
        var catalog = new ScriptOfflineCatalog();
        var files = new List<Member>();
        var metadata = new List<Member>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int size = reader.ReadInt32();
            if (size is < 1 or > 8192) throw new InvalidDataException("PCK 资源路径无效。");
            string name = Utf8.GetString(reader.ReadBytes(size)).TrimEnd('\0');
            long offset = checked(header.FileBase + (long)reader.ReadUInt64());
            ulong length = reader.ReadUInt64();
            file.Position += 16;
            uint flags = header.Version > 1 ? reader.ReadUInt32() : 0;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if((flags&~2u)==0 && (flags&2u)==0 && length<=8*1024*1024 && offset>=0 && offset<=file.Length && length<=(ulong)(file.Length-offset) &&
               (name is "project.godot" or "project.binary" || name.EndsWith("/plugin.cfg",StringComparison.Ordinal) ||
                ext is ".remap" or ".gd" or ".gdc" or ".tscn" or ".scn" or ".tres" || ext==".import" && name.EndsWith(".tscn.import",StringComparison.Ordinal)))
                metadata.Add(new(name,offset,(int)length,false));
            if ((flags & 2) != 0 || ext is not (".translation" or ".scn" or ".tscn" or ".tres" or ".po" or ".gd" or ".gdc" or ".res" or ".json" or ".dtl" or ".dch")) continue;
            if (length > MaxResource || offset < 0 || offset > file.Length || length > (ulong)(file.Length - offset))
            { catalog.Issue(name, "资源超过上限或文件区间无效。"); continue; }
            files.Add(new(name, offset, (int)length, (flags & ~2u) != 0));
        }
        var editor=new GodotEditorResources();
        var normalizedEditor=metadata.Any(m=>m.Path.StartsWith("res://",StringComparison.Ordinal))?new GodotEditorResources():null;
        static string Logical(string path)=>path.StartsWith("res://",StringComparison.Ordinal)?path[6..]:path;
        long metadataBytes=0;
        foreach(var member in metadata.OrderBy(m=>m.Size))
        {
            token.ThrowIfCancellationRequested();
            if((metadataBytes+=member.Size)>192L*1024*1024)break;
            file.Position=member.Offset;
            byte[] bytes=new byte[member.Size];file.ReadExactly(bytes);
            try{editor.Inspect(member.Path,bytes);normalizedEditor?.Inspect(Logical(member.Path),bytes);}
            catch(Exception ex)when(ex is IOException or InvalidDataException or NotSupportedException or OverflowException)
            {catalog.Issue(member.Path,"无法读取编辑器依赖信息。");}
        }
        editor.Finish();normalizedEditor?.Finish();
        static bool Additional(Member member)=>Path.GetExtension(member.Path).ToLowerInvariant() is ".res" or ".json" or ".gd";
        var jsonBranches=GodotDisplayData.LanguageBranches(files.Select(m=>m.Path));
        var dialogic=new GodotDialogicCatalog();
        static bool DialogFile(Member m)=>Path.GetExtension(m.Path).ToLowerInvariant() is ".dtl" or ".dch";
        long bytesRead = 0, additionalBytes = 0, dialogueBytes=0;
        foreach (var member in files.OrderBy(m=>DialogFile(m) ? (m.Path.EndsWith(".dch",StringComparison.OrdinalIgnoreCase) ? 1 : 2) : 0).ThenBy(Additional).ThenBy(m => m.Path.EndsWith(".gdc",StringComparison.OrdinalIgnoreCase)).ThenByDescending(m => m.Path.EndsWith(".translation", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            if(editor.EditorOnly(member.Path))continue;
            bool includeDisplay=normalizedEditor?.EditorOnly(Logical(member.Path))!=true;
            if(!includeDisplay&&(Additional(member)||DialogFile(member)))continue;
            string origin = Path.GetFileName(engine.PackPath) + "!/" + member.Path;
            if (member.Encrypted) { catalog.Issue(origin, "资源使用加密或差分存储。"); continue; }
            if (DialogFile(member))
            {
                if (member.Size>8*1024*1024 || (dialogueBytes+=member.Size)>128L*1024*1024){catalog.Issue(origin,"超过本次资源读取上限。");continue;}
            }
            else if (Additional(member))
            {
                if(member.Size>8*1024*1024 || member.Size+additionalBytes>128L*1024*1024){catalog.Issue(origin,"超过本次资源读取上限。");continue;}
                additionalBytes+=member.Size;
            }
            else if ((bytesRead += member.Size) > 512L * 1024 * 1024) { catalog.Issue(origin, "超过本次资源读取上限。"); continue; }
            try
            {
                file.Position = member.Offset;
                byte[] data = new byte[member.Size]; file.ReadExactly(data);
                string hash = Convert.ToHexString(SHA256.HashData(data));
                if (member.Path.EndsWith(".gd",StringComparison.OrdinalIgnoreCase))
                    GodotScriptCatalog.ReadPlain(Utf8.GetString(data),origin,hash,catalog,token);
                else if (member.Path.EndsWith(".gdc",StringComparison.OrdinalIgnoreCase))
                    GodotScriptCatalog.Read(data,origin,hash,catalog,token);
                else if (DialogFile(member))
                    dialogic.Read(Utf8.GetString(data),Logical(member.Path),origin,hash,catalog,token);
                else if (data.AsSpan().StartsWith("RSCC"u8) || data.AsSpan().StartsWith("RSRC"u8))
                    GodotBinaryCatalog.Read(data, origin, hash, catalog, token,includeDisplay);
                else if(member.Path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
                {
                    if (!dialogic.ReadLegacy(data,origin,hash,catalog,token))
                        GodotDisplayData.ReadJson(data,origin,hash,catalog,token,jsonBranches.GetValueOrDefault(member.Path));
                }
                else if (!member.Path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) ||
                         !ReadDialogueResource(Utf8.GetString(data),origin,hash,catalog,token))
                    ReadText(data, member.Path, origin, hash, catalog,includeDisplay);
                catalog.ReadFile(origin);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or OverflowException or JsonException or NotSupportedException)
            { catalog.Issue(origin, e.Message); }
        }
        var result = catalog.Finish(settings, originalFallback: false);
        foreach (var row in catalog.LanguageFiles())
            GameNativeLocalization.Observe(game.ExePath, GameNativeLocalization.Locale(row.Language), row.File);
        return dialogic.WithCharacters(result);
    }

    // Godot 3 Dialogue Manager stores an editable source and a typed line table.
    // Only literal display fields from the latter can become lookup keys.
    internal static bool ReadDialogueResource(string resource,string origin,string hash,ScriptOfflineCatalog catalog,CancellationToken token)
    {
        if (!resource.StartsWith("[gd_resource ",StringComparison.Ordinal) ||
            !resource.Contains("/dialogue_resource.gd\"",StringComparison.Ordinal) ||
            !resource.Contains("\nsyntax_version = 2",StringComparison.Ordinal)) return false;
        const string field="\nlines = ";
        int at=resource.LastIndexOf(field,StringComparison.Ordinal);
        if(at<0)return false;
        string table=resource[(at+field.Length)..];
        // This one non-JSON construct is an array of references, never visible text.
        table=Regex.Replace(table,"^\"responses\": PoolStringArray\\( \"[0-9]+\"(, \"[0-9]+\")* \\),\\r?$",
            "\"responses\": [],",RegexOptions.Multiline|RegexOptions.NonBacktracking,TimeSpan.FromSeconds(1));
        JsonDocument json;
        try{json=JsonDocument.Parse(table,new JsonDocumentOptions{MaxDepth=32});}
        catch(JsonException){return false;}
        using(json)
        {
            if(json.RootElement.ValueKind!=JsonValueKind.Object)return false;
            foreach(var item in json.RootElement.EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                var row=item.Value;
                if(row.ValueKind!=JsonValueKind.Object || !row.TryGetProperty("type",out var kind) ||
                    kind.ValueKind!=JsonValueKind.String || kind.GetString() is not ("response" or "dialogue"))continue;
                bool choice=kind.GetString()=="response";
                void Literal(string key,string substitutions,string role)
                {
                    if(!row.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.String)return;
                    if(row.TryGetProperty(substitutions,out var subs) &&
                        (subs.ValueKind!=JsonValueKind.Array||subs.GetArrayLength()!=0))return;
                    string text=value.GetString()!.Trim();
                    if(GodotBinaryCatalog.DisplayValue(text))
                        catalog.Add(text,origin,$"lines/{item.Name}/{key}",hash,role);
                }
                if(!choice)Literal("character","character_replacements","godot-speaker");
                Literal("text","replacements",choice?"godot-choice":"godot-dialogue");
            }
            return true;
        }
    }

    private static void ReadText(byte[] data, string path, string origin, string hash, ScriptOfflineCatalog catalog,bool includeDisplay)
    {
        string text=Utf8.GetString(data);
        if (path.EndsWith(".po",StringComparison.OrdinalIgnoreCase))
        {
            string? locale=null; string id="",value="",field="",context="",nextContext=""; int at=0;
            void Save()
            {
                if (id.Length==0 && value.Length>0)
                {
                    var language=Regex.Match(value,@"(?:^|\n)Language:\s*([A-Za-z0-9_-]+)");
                    if(language.Success)locale=language.Groups[1].Value;
                }
                else if(id.Length>0 && value.Length>0)
                {
                    var language = ScriptOfflineCatalog.Locale(locale??Path.GetFileNameWithoutExtension(path));
                    catalog.Add(value,origin,"msgstr@"+at,hash,"godot-po",language);
                    catalog.Localized(language, context+"\u0004"+id, value);
                }
                id=value=field="";
            }
            int line=0;
            foreach(string item in text.Split('\n'))
            {
                line++;string s=item.Trim();
                if(s.Length==0){Save();continue;}
                if(s.StartsWith("msgctxt ")){Save();nextContext=JsonSerializer.Deserialize<string>(s[8..].Trim())??"";field="context";continue;}
                if(s.StartsWith("msgid ")){Save();context=nextContext;nextContext="";field="id";at=line;s=s[6..].Trim();}
                else if(s.StartsWith("msgstr ")){field="value";s=s[7..].Trim();}
                else if(!s.StartsWith('"')){field="";continue;}
                string v=JsonSerializer.Deserialize<string>(s)??"";
                if(field=="id")id+=v;else if(field=="value")value+=v;else if(field=="context")nextContext+=v;
            }
            Save();return;
        }
        int index=0;
        foreach(string raw in text.Split('\n'))
        {
            index++;string line=raw.Trim();int equal=line.IndexOf('=');
            if(equal<1)continue;
            string key=line[..equal].Trim();
            if(!GodotBinaryCatalog.DisplayProperty(key)&&(!includeDisplay||!GodotDisplayData.Field(key)))continue;
            string quoted=line[(equal+1)..].Trim();
            if(quoted.Length<2||quoted[0]!='"'||quoted[^1]!='"')continue;
            string value=JsonSerializer.Deserialize<string>(quoted)??"";
            if(GodotBinaryCatalog.DisplayProperty(key)?GodotBinaryCatalog.DisplayValue(value):GodotDisplayData.Value(value))catalog.Add(value,origin,$"line:{index}/{key}",hash,"godot-scene");
        }
    }
}

internal static class GodotResourceCompression
{
    internal static byte[] Unwrap(byte[] bytes)
    {
        using var src=new MemoryStream(bytes,false);
        using var reader=new BinaryReader(src);
        src.Position=4;
        int mode=reader.ReadInt32(),block=reader.ReadInt32(),total=reader.ReadInt32();
        if(block is <1 or >1048576 || total is <1 or >GodotOfflineCatalog.MaxResource)throw new InvalidDataException("压缩资源大小无效。");
        int count=total/block+1;
        if(count>100000||count*4L>src.Length-src.Position)throw new InvalidDataException("资源块表无效。");
        int[] lengths=new int[count];
        for(int i=0;i<count;i++)lengths[i]=reader.ReadInt32();
        byte[] output=new byte[total];
        int at=0;
        foreach(int length in lengths)
        {
            if(length<0||length>src.Length-src.Position)throw new InvalidDataException("压缩块区间无效。");
            int size=Math.Min(block,total-at);
            if(size==0)break;
            using var packed=new MemoryStream(bytes,checked((int)src.Position),length,false);
            src.Position+=length;
            using Stream decoder=mode switch
            {
                1=>new ZLibStream(packed,CompressionMode.Decompress),
                2=>new ZstdSharp.DecompressionStream(packed,checkEndOfStream:true,leaveOpen:true),
                3=>new GZipStream(packed,CompressionMode.Decompress),
                _=>throw new InvalidDataException("暂未支持的资源压缩方法 "+mode)
            };
            decoder.ReadExactly(output.AsSpan(at,size));
            if(decoder.ReadByte()!=-1)throw new InvalidDataException("压缩块长度与资源头不符。");
            at+=size;
        }
        return output;
    }
}
