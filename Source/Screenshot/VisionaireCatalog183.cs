using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Read-only VIS3 (plain VBIN) and VIS5 catalogue. No executable loading, script evaluation,
// archive rewrite or runtime adapter is implied by this reader.
// Format research: Deniz Oezmen, VIS517Ext; BSD notice: VisionaireCatalogNotice.txt.
internal static partial class VisionaireCatalog183
{
    internal const string Boundary="支持 VIS3 明文 VBIN 和 VIS5 结构化文本读取、预译和记录导出；兼容项目可通过翻译并启动显示对白译文。图片字、热点和自定义文字绘制未覆盖；导出 JSON 不是安装补丁。";
    internal const string Saved="Visionaire 译文已保存；兼容项目在下次翻译启动时复用，也可导出记录。";
    internal static bool Supports(GameInfo game)=>game.Engine=="Visionaire Studio"&&OfflineTranslationCapabilities.InspectVisionaire(game.ExePath).CanRead;
    private const int MaxBytes=128*1024*1024;
    private static readonly UTF8Encoding Utf8=new(false,true);
    internal static string ArchivePath(string exe)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        string config=Path.Combine(root,"config.ini");string? declared=null;
        if(File.Exists(config))
        {
            if(new FileInfo(config).Length>1024*1024)throw new InvalidDataException("配置文件超过读取上限。");
            CheckPath(config);
            var found=Regex.Matches(File.ReadAllText(config),"^\\s*FILE\\s*=\\s*(?:\"([^\"]+)\"|([^#\\r\\n]+))\\s*(?:#.*)?$",RegexOptions.Multiline|RegexOptions.IgnoreCase);
            if(found.Count>1)throw new InvalidDataException("配置中有多个主资源，未猜选来源。");
            if(found.Count==1)declared=(found[0].Groups[1].Success?found[0].Groups[1].Value:found[0].Groups[2].Value).Trim();
        }
        if(declared is not null)
        {
            if(Path.IsPathRooted(declared)||declared!=Path.GetFileName(declared)||!declared.EndsWith(".vis",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("主资源必须是同一游戏目录内的 VIS 文件。");
            string path=Path.Combine(root,declared);CheckPath(path);return path;
        }
        var files=Directory.EnumerateFiles(root,"*.vis").Take(2).ToArray();
        if(files.Length!=1)throw new InvalidDataException("未找到唯一主资源，请核对游戏 config.ini 的 FILE 项。");
        CheckPath(files[0]);return files[0];
    }
    private static void CheckPath(string path)
    {
        if(!File.Exists(path))throw new FileNotFoundException("找不到主资源文件："+path,path);
        for(string? at=path;at is not null;at=Path.GetDirectoryName(at))
            if((File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("资源路径含链接，未跟随到其他目录。");
    }
    internal static RpgTextCatalogResult Read(GameInfo game,CancellationToken token,SourceLanguageMode mode,string preferred="",bool offlinePreparation=false)
    {
        var issues=new List<CatalogReadIssue>();var origins=new CatalogOrigins();
        var selected=new UnityTextResourceLanguageSelection(mode,preferred);int files=0,unregistered=0,oversize=0;
        string source="主资源",hash="",container="";
        string? onlyDialogueLocale = null;
        var branches = new HashSet<CatalogLanguageBranch>();
        try
        {
            token.ThrowIfCancellationRequested();string path=ArchivePath(game.ExePath);source=Path.GetFileName(path);
            CatalogScan182.Current?.Report(source,"读取 Visionaire 主文本数据",true);
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length>MaxBytes)throw new InvalidDataException("主资源超过本次 128 MiB 读取上限。");
            byte[] raw=new byte[checked((int)stream.Length)];stream.ReadExactly(raw);token.ThrowIfCancellationRequested();
            hash=CatalogOrigins.Hash(raw);var main=Main(raw,token);container=$"{main.Format}@0x{main.Offset:x}";
            var document=new Reader(main.Data,token).Parse();files=1;
            var declared=new Dictionary<int,string>();
            foreach(var row in Rows(document,"Languages"))
            {
                int id=Number(row,"id");string locale=UnityTextResourceLanguageSelection.DeclaredLocale(Text(row,"name"));
                if(!declared.TryAdd(id,locale))throw new InvalidDataException("语言表包含重复编号，未混合来源。");
            }
            if(declared.Count==0)throw new InvalidDataException("主数据未声明语言，未猜测文本分支。");
            var ids=new HashSet<int>();
            var populatedLocales = new HashSet<string>(StringComparer.Ordinal);
            foreach(var row in Rows(document,"Texts"))
            {
                token.ThrowIfCancellationRequested();int id=Number(row,"id");
                if(!ids.Add(id))throw new InvalidDataException("文本表包含重复对象编号，无法区分来源。");
                if(!row.TryGetValue("TextTextLanguages",out var entries)||entries is not List<object?> values)throw new InvalidDataException("文本表缺少语言字段。");
                foreach(var item in values)
                {
                    if(item is not TextValue text)throw new InvalidDataException("文本语言结构无效。");
                    if(!declared.TryGetValue(text.Language,out string? locale)) {if(!string.IsNullOrWhiteSpace(text.Text))unregistered++;continue;}
                    if (!string.IsNullOrWhiteSpace(text.Text)) populatedLocales.Add(locale);
                    if(locale=="und-declared") {issues.Add(new(CatalogIssueKind.Unsupported,source,"语言名称无法规范化，未纳入预译。"));continue;}
                    if(text.Text.Length>6000){oversize++;continue;}
                    // Preserve object ID, declared language, and decompressed byte range.
                    string at=$"/Texts/id:{id}/TextTextLanguages/language:{text.Language}/text@vbin:{text.Offset:x}+{text.Bytes}";
                    if (!string.IsNullOrWhiteSpace(text.Text)) branches.Add(new(text.Text,source,locale));
                    selected.AddValue("visionaire-texts",locale,text.Text,location:at);
                }
            }
            if(unregistered>0)issues.Add(new(CatalogIssueKind.Skipped,source,$"已排除 {unregistered:N0} 条未登记语言的残留记录，未混入当前原文。"));
            if(oversize>0)issues.Add(new(CatalogIssueKind.Limited,source,$"{oversize:N0} 条文本超过单条 6,000 字符上限，未将其标为已读。"));
            if(document.TryGetValue("Scripts",out var scriptCount)&&scriptCount is int n&&n>0)issues.Add(new(CatalogIssueKind.Unsupported,source,"脚本未执行；脚本生成的文字仍需运行时取词。"));
            // Select first, then collect provenance. Foreign branches must not
            // consume the selected language's bounded occurrence pool.
            var view=UnityEmbeddedCatalog.CompleteSelection(selected,new UnityLocalizedTableSelection(mode,preferred),mode,files,[],true,[],preferred);
            var included=view.Texts.ToHashSet(StringComparer.Ordinal);
            foreach(var row in Rows(document,"Texts"))
            {
                token.ThrowIfCancellationRequested();int id=Number(row,"id");
                foreach(var text in ((List<object?>)row["TextTextLanguages"]!).Cast<TextValue>())
                    if(declared.TryGetValue(text.Language,out var locale)&&included.Contains(text.Text)&&(view.SelectedLanguage.Length==0||locale==view.SelectedLanguage))
                        origins.Add(new(text.Text,source,$"/Texts/id:{id}/TextTextLanguages/language:{text.Language}/text@vbin:{text.Offset:x}+{text.Bytes}",hash,"visionaire-text","utf-8",container,locale,Context:"Visionaire 显示文本表；静态读取，不证明该行已在游戏画面显示"));
            }
            // Only a complete traversal can establish that the project has no alternative text table.
            if (unregistered == 0 && declared.Values.All(l => !string.IsNullOrEmpty(l)) && populatedLocales.Count == 1) onlyDialogueLocale = populatedLocales.Single();
            if(origins.Truncated)issues.Add(new(CatalogIssueKind.Limited,source,"文本来源条数达到上限。"));
            if(CatalogScan182.Current is {} scan){scan.Completed++;scan.Report(source,"主文本数据读取完成",true);}
        }
        catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException or DecoderFallbackException or OverflowException)
        {issues.Add(new(CatalogIssueKind.Failed,source,ex.Message));}
        token.ThrowIfCancellationRequested();
        var result=UnityEmbeddedCatalog.CompleteSelection(selected,new UnityLocalizedTableSelection(mode,preferred),mode,files,
            issues.Where(i=>i.Kind!=CatalogIssueKind.Skipped).Select(i=>i.Source+"："+i.Reason),files>0,issues,preferred);
        var admitted=result.Texts.ToHashSet(StringComparer.Ordinal);
        // Single-language display fields can be prepared before a first launch.
        // Multiple live tables still require an explicit source selection.
        var withoutAlternatives = onlyDialogueLocale is not null && onlyDialogueLocale != "und-declared" &&
            result.SelectedLanguage == onlyDialogueLocale ? result.TrustedSourceTexts : result.UnlocalizedSourceTexts;
        return result with{SoleCatalogLocale=onlyDialogueLocale??"", LanguageBranches=files>0 && !issues.Any(i=>i.Kind==CatalogIssueKind.Failed)?branches.ToArray():[], UnlocalizedSourceTexts=withoutAlternatives, Origins=origins.Items.Where(o=>admitted.Contains(o.Text)&&(result.SelectedLanguage.Length==0||o.Language==result.SelectedLanguage)).ToArray(),OriginsTruncated=origins.Truncated};
    }
    private static IEnumerable<Dictionary<string,object?>> Rows(Dictionary<string,object?> doc,string key)
    {
        if(!doc.TryGetValue(key,out var value)){if(key=="Scripts")yield break;throw new InvalidDataException("缺少对象表："+key);}
        if(value is not List<object?> rows)throw new InvalidDataException("对象表结构无效："+key);
        foreach(var row in rows)yield return row as Dictionary<string,object?>??throw new InvalidDataException("对象表中包含无效记录："+key);
    }
    private static int Number(Dictionary<string,object?> row,string key)=>row.TryGetValue(key,out var value)&&value is int n?n:throw new InvalidDataException("缺少对象编号。");
    private static string Text(Dictionary<string,object?> row,string key)=>row.TryGetValue(key,out var value)&&value is string s?s:"";
    internal sealed record MainData(byte[] Data,int Offset,string Format);
    internal static int ValidateHeader(ReadOnlySpan<byte> header,long length)
    {
        if(header.Length<4||!(header[..4].SequenceEqual("VIS5"u8)||header[..4].SequenceEqual("VIS3"u8)))
            throw new InvalidDataException("支持 VIS5 和带有明文 VBIN 主文本表的 VIS3。");
        string format=Encoding.ASCII.GetString(header[..4]);
        if(length>MaxBytes)throw new InvalidDataException("主资源超过本次 128 MiB 读取上限。");
        if(header.Length<14)throw new InvalidDataException(format+" 主资源头不完整。");
        long count=Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header[4..]),BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
        if(count<1||count>100000||14+20*count>length-16)throw new InvalidDataException(format+" 目录结构无效或版本尚未支持。");
        return checked((int)(14 + 20 * count));
    }
    // Supported VIS3 exports end in a plain, length-delimited VBIN project. Seek from
    // the end to avoid loading scene/media assets during a library capability check.
    internal static int LocatePlainVis3(Stream input, long minimumOffset, CancellationToken token)
    {
        const int block = 64 * 1024;
        byte[] buffer = new byte[block + 15];
        long end = input.Length;
        while (end > minimumOffset)
        {
            token.ThrowIfCancellationRequested();
            long start = Math.Max(minimumOffset, end - block);
            input.Position = start;
            int length = checked((int)Math.Min(input.Length - start, end - start + 15));
            input.ReadExactly(buffer.AsSpan(0, length));
            ReadOnlySpan<byte> remaining = buffer.AsSpan(0, length);
            int index;
            while ((index = remaining.LastIndexOf("VBIN"u8)) >= 0)
            {
                int offset = checked((int)start + index);
                var field = buffer.AsSpan(index, length - index);
                if (field.Length >= 16)
                {
                    uint rows = BinaryPrimitives.ReadUInt32LittleEndian(field[4..]);
                    uint expanded = BinaryPrimitives.ReadUInt32LittleEndian(field[8..]);
                    uint stored = BinaryPrimitives.ReadUInt32LittleEndian(field[12..]);
                    if (rows is > 0 and <= 3_000_000 && expanded is >= 4 and <= MaxBytes &&
                        stored is > 0 and <= MaxBytes && offset + 16L + stored == input.Length)
                        return offset;
                }
                remaining = remaining[..index];
            }
            end = start;
        }
        throw new InvalidDataException("这份 VIS3 未找到受支持的明文 VBIN 主文本表，可使用屏幕翻译。");
    }
    internal static MainData Main(byte[] raw,CancellationToken token)
    {
        int baseOffset=ValidateHeader(raw.AsSpan(0,Math.Min(raw.Length,14)),raw.Length);
        var candidates=new List<int>();
        bool Magic(int i)=>raw.AsSpan(i,4).SequenceEqual("VBIN"u8)||raw.AsSpan(i,4).SequenceEqual(new byte[]{3,0,2,5});
        if(raw.AsSpan(0,4).SequenceEqual("VIS3"u8))
        {
            using var archive=new MemoryStream(raw,false);
            candidates.Add(LocatePlainVis3(archive,baseOffset,token));
        }
        else for(int i=(int)baseOffset;i<=raw.Length-16;i++)
        {
            if((i&65535)==0)token.ThrowIfCancellationRequested();
            if(raw[i] is not (3 or 86)||!Magic(i))continue;
            uint key=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i+4)),c=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i+12));
            if(raw[i]==3)c^=key;
            if(c>0&&c<=MaxBytes&&(i==baseOffset||i+16L+c==raw.Length))candidates.Add(i);
            if(candidates.Count>16)throw new InvalidDataException("主数据候选过多，未猜选来源。");
        }
        if(candidates.Count!=1)throw new InvalidDataException("未定位到唯一 VBIN/VXX 主数据；该 VIS5 变体尚未接入。");
        int at=candidates[0];bool encrypted=raw[at]==3;
        uint seed=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at+4)),usize=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at+8)),csize=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at+12));
        if(encrypted){usize^=seed;csize^=seed;}
        if(usize<4||usize>MaxBytes||csize<1||csize>MaxBytes||at+16L+csize>raw.Length)throw new InvalidDataException("主数据压缩范围无效。");
        byte[] compressed=raw.AsSpan(at+16,(int)csize).ToArray();
        if(encrypted)
        {
            byte[] schedule=new byte[4096];uint key=seed;
            for(int i=0;i<2048;i++){key=unchecked(key*0x343fd+0x269ec3);BinaryPrimitives.WriteUInt16LittleEndian(schedule.AsSpan(i*2),(ushort)(key>>10));}
            for(int i=0;i<compressed.Length;i++){if((i&65535)==0)token.ThrowIfCancellationRequested();compressed[i]^=schedule[i%4096];}
        }
        byte[] data;
        if(csize==usize)data=compressed;
        else
        {
            data=new byte[(int)usize];using var input=new MemoryStream(compressed,false);using var zip=new ZLibStream(input,CompressionMode.Decompress);
            int done=0;while(done<data.Length){token.ThrowIfCancellationRequested();int n=zip.Read(data,done,Math.Min(65536,data.Length-done));if(n==0)throw new InvalidDataException("主数据解压提前结束。");done+=n;}
            if(zip.ReadByte()!=-1)throw new InvalidDataException("主数据解压长度与声明不符。");
        }
        if(encrypted)
        {
            int pos=0,nodes=0;
            void Decode(int depth)
            {
                token.ThrowIfCancellationRequested();if(depth>96||++nodes>30000||pos>data.Length-4)throw new InvalidDataException("主数据结构树超限或损坏。");
                ushort name=(ushort)(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos))^0x3145),children=(ushort)(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos+2))^0x3686);
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(pos),name);BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(pos+2),children);pos+=4;
                for(int i=0;i<children;i++)Decode(depth+1);
            }
            Decode(0);
        }
        return new(data,at,encrypted?"VXX":"VBIN");
    }
    internal sealed record TextValue(string Text,string Speech,int Language,int Offset,int Bytes);
    internal sealed class Reader(byte[] data,CancellationToken token)
    {
        private int pos,work;private bool versioned;
        private sealed record Node(int Id,Node[] Children);
        private void Tick(int depth=0){token.ThrowIfCancellationRequested();if(depth>96||++work>3_000_000)throw new InvalidDataException("主文本结构超过读取上限。");}
        private ReadOnlySpan<byte> Take(int n){if(n<0||n>data.Length-pos)throw new InvalidDataException("主文本数据被截断。");var value=data.AsSpan(pos,n);pos+=n;return value;}
        private int Int()=>BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        private string String(bool keep){int length=Int();if(length<0||length>8*1024*1024)throw new InvalidDataException("字符串长度无效。");var bytes=Take(length);if(bytes.Length>0&&bytes[^1]==0)bytes=bytes[..^1];if(bytes.Contains((byte)0))throw new InvalidDataException("字符串含内嵌空字符。");if(!keep){Utf8.GetCharCount(bytes);return "";}return Utf8.GetString(bytes);}
        private int Count(){int n=Int();if(n<0||n>200000)throw new InvalidDataException("表或向量条数超限。");return n;}
        private Node Schema(int depth=0)
        {
            Tick(depth);int id=BinaryPrimitives.ReadUInt16LittleEndian(Take(2)),count=BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            if(id<=0||id>=Types.Length||Types[id]=="Unknown")throw new InvalidDataException($"尚未支持 Visionaire 字段 {id}。");
            if(count>4096)throw new InvalidDataException("结构子项超限。");var children=new Node[count];for(int i=0;i<count;i++)children[i]=Schema(depth+1);return new(id,children);
        }
        internal Dictionary<string,object?> Parse()
        {
            var schema=Schema();if(schema.Id!=100)throw new InvalidDataException("主结构不是 Visionaire 项目。");
            void RequireTable(string field,string row,bool optional,params string[] required)
            {
                var matches=schema.Children.Where(n=>Names[n.Id]==field).ToArray();
                if(matches.Length==0&&optional)return;
                if(matches.Length!=1||Types[matches[0].Id]!="Links"||matches[0].Children.Length!=1)
                    throw new InvalidDataException("项目对象表模板无效："+field);
                var template=matches[0].Children[0];
                if(Names[template.Id]!=row||Types[template.Id]!="Table"||required.Any(name=>template.Children.Count(n=>Names[n.Id]==name)!=1))
                    throw new InvalidDataException("项目对象表字段无效："+field);
            }
            RequireTable("Texts","Text",false,"id","TextTextLanguages");
            RequireTable("Languages","Language",false,"id","name");
            RequireTable("Scripts","Script",true,"id");
            var result=Value(schema,true,0) as Dictionary<string,object?>??throw new InvalidDataException("主结构无效。");
            if(pos!=data.Length)throw new InvalidDataException("主数据存在未解析尾部，未把部分解析视为完成。");
            if(!result.ContainsKey("Texts")||!result.ContainsKey("Languages"))throw new InvalidDataException("项目缺少文本或语言表。");return result;
        }
        private object? Value(Node node,bool keep,int depth)
        {
            Tick(depth);int id=node.Id,start=pos;string type=Types[id];
            if(id==100){versioned=Int()==101010102;if(!versioned)pos-=4;}
            if(type=="Links")
            {
                bool countOnly=Names[id]=="Scripts";int n=Int();var list=keep&&!countOnly?new List<object?>():null;
                if(n is 101010101 or 101010102)
                {
                    if(n==101010102)Int();n=Count();if(node.Children.Length!=1)throw new InvalidDataException("对象表模板无效。");
                    for(int i=0;i<n;i++){var v=Value(node.Children[0],keep&&!countOnly,depth+1);if(keep&&!countOnly)list!.Add(v);}
                }
                else
                {
                    if(n<0||n>200000||node.Children.Length!=0)throw new InvalidDataException("链接表格式无效。");
                    for(int i=0;i<n;i++){var v=Value(new(15,[]),keep&&!countOnly,depth+1);if(keep&&!countOnly)list!.Add(v);}
                }
                return countOnly?n:list;
            }
            var fields=keep&&type=="Table"?new Dictionary<string,object?>():null;
            foreach(var child in node.Children)
            {
                bool wanted=keep&&(id!=100||Names[child.Id] is "Texts" or "Languages" or "Scripts" or "version" or "revision");
                var value=Value(child,wanted,depth+1);if(wanted&&fields is not null&&!fields.TryAdd(Names[child.Id],value))throw new InvalidDataException("主文本字段重复。");
            }
            object? result=null;
            switch(type)
            {
                case "Table":result=fields;break;
                case "Int":int number=Int();if(keep)result=number;break;
                case "Float":Take(4);break;
                case "Bool":byte b=Take(1)[0];if(b>1)throw new InvalidDataException("布尔字段无效。");if(keep)result=b!=0;break;
                case "String":case "Path":result=String(keep);break;
                case "Text":string text=String(keep),speech=String(keep);int locale=Int();if(keep)result=new TextValue(text,speech,locale,start,pos-start);break;
                case "Point":Take(8);break;
                case "Rect":Take(16);break;
                case "Sprite":String(false);Take(4);String(false);Take(16);break;
                case "Link":Take(10);break;
                default:
                    if(!type.StartsWith('V'))throw new InvalidDataException("尚未支持的主文本类型。");
                    int inner=type[1..] switch{"Int"=>13,"Float"=>34,"Bool"=>21,"String"=>12,"Path"=>7,"Point"=>8,"Rect"=>9,"Sprite"=>29,"Text"=>26,_=>throw new InvalidDataException("向量类型未支持。")};
                    int count=Count();var values=keep?new List<object?>():null;
                    for(int i=0;i<count;i++){var value=Value(new(inner,[]),keep,depth+1);if(keep)values!.Add(value);}result=values;break;
            }
            if(id==17&&versioned)Int();return keep?result:null;
        }
    }
}
