using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A reader for the bxsq_transpile story schema, not a general raylib adapter.
// Expressions, source_dir and source_file are metadata, never executable input.
internal static class BenxStoryCatalog180
{
    internal const string RelativePath="assets/story/story.json";
    internal const string Boundary="支持 BenX 剧情文本提取、预译和记录导出；尚未接入游戏内替换，导出文件不是可安装的翻译补丁。";
    internal const string Saved="译文已保存，可在本页查看或导出；尚未接入此游戏的内嵌显示。";
    internal const string Invalid="剧情 JSON 无效或不属于支持的 BenX 格式。";
    internal sealed record Limits(int Bytes=32*1024*1024,int Nodes=500000,int Occurrences=100000);
    private sealed class ReadLimit:Exception {}
    private static string PathFor(string exe)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        string conventional=Path.Combine(root,"assets","story","story.json");
        if(Recognized(conventional))return conventional;
        var options=new EnumerationOptions {RecurseSubdirectories=true,MaxRecursionDepth=4,
            AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true};
        string? found=null;
        foreach(var path in Directory.EnumerateFiles(root,"*.json",options).Take(4096))
            if(!string.Equals(path,conventional,StringComparison.OrdinalIgnoreCase)&&Recognized(path))
            { if(found is not null)throw new InvalidDataException("找到多份同格式剧情资源，无法确定当前使用的文件。");found=path; }
        return found??conventional;
    }
    private static bool Get(JsonElement node,string key,out JsonElement value)
    {value=default;return node.ValueKind==JsonValueKind.Object&&node.TryGetProperty(key,out value);}
    private static string Text(JsonElement node,string key)=>Get(node,key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()!:"";
    private static bool Schema(JsonElement node)=>Get(node,"schema_version",out var version)&&version.TryGetInt32(out int n)&&n==1
        &&Text(node,"generator").StartsWith("bxsq_transpile ",StringComparison.Ordinal);
    private static string Escape(string value)=>value.Replace("~","~0").Replace("/","~1");
    internal static bool Supports(GameInfo game)=>game.Engine=="raylib"&&CanRead(game.ExePath);
    internal static bool CanRead(string exe)
    {
        try{return Recognized(PathFor(exe));}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){return false;}
    }
    private static bool Recognized(string file)
    {
        try
        {
            using var stream=File.OpenRead(file);if(stream.Length>32*1024*1024)return false;
            Span<byte> bytes=stackalloc byte[8192];int read=stream.ReadAtLeast(bytes,bytes.Length,false);
            var data=bytes[..read];if(data.StartsWith(new byte[]{239,187,191}))data=data[3..];
            var reader=new Utf8JsonReader(data,false,default);bool schema=false,generator=false;
            while(reader.Read())
            {
                if(reader.TokenType!=JsonTokenType.PropertyName||reader.CurrentDepth!=1)continue;
                bool s=reader.ValueTextEquals("schema_version"),g=reader.ValueTextEquals("generator");
                if(!reader.Read())break;
                if(s)schema=reader.TokenType==JsonTokenType.Number&&reader.TryGetInt32(out int n)&&n==1;
                if(g)generator=reader.TokenType==JsonTokenType.String&&reader.GetString()!.StartsWith("bxsq_transpile ",StringComparison.Ordinal);
                if(schema&&generator)return true;
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException){}
        return false;
    }
    internal static RpgTextCatalogResult Read(string exe,CancellationToken token,Limits? limits=null)
    {
        token.ThrowIfCancellationRequested();limits??=new();
        byte[] bytes;string resourcePath;
        try
        {
            string path=PathFor(exe);
            resourcePath=Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(exe))!,path).Replace((char)92, (char)47);
            using var stream=File.OpenRead(path);
            if(stream.Length>limits.Bytes||stream.Length>int.MaxValue)return Failure(CatalogIssueKind.Limited,"剧情文件超过读取上限，未执行或修改游戏文件。");
            bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
            if(stream.ReadByte()!=-1)return Failure(CatalogIssueKind.Failed,"读取时剧情文件发生变化，请重试。");
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return Failure(CatalogIssueKind.Failed,"无法读取剧情文件，请检查文件是否存在及访问权限。");}
        token.ThrowIfCancellationRequested();
        try
        {
            var memory=bytes.AsMemory();if(bytes.AsSpan().StartsWith(new byte[]{239,187,191}))memory=memory[3..];
            using var json=JsonDocument.Parse(memory,new JsonDocumentOptions{MaxDepth=64});var root=json.RootElement;
            if(!Schema(root)||!Get(root,"labels",out var labels)||labels.ValueKind!=JsonValueKind.Object)return Failure(CatalogIssueKind.Unsupported,Invalid);
            var origins=new CatalogOrigins();string hash=CatalogOrigins.Hash(bytes);int nodes=0,occurrences=0;
            var issues=new Dictionary<(CatalogIssueKind Kind,string Reason),(string Location,int Count)>();
            void Issue(CatalogIssueKind kind,string location,string reason)
            {var key=(kind,reason);if(issues.TryGetValue(key,out var prior))issues[key]=(prior.Location,prior.Count+1);else issues[key]=(location,1);}
            void Tick(){token.ThrowIfCancellationRequested();if(++nodes>limits.Nodes)throw new ReadLimit();}
            void Malformed(string at)=>Issue(CatalogIssueKind.Unsupported,at,"部分剧情结构或文字字段不受支持，未推测其内容。");
            void Add(JsonElement parent,string field,string at,string kind,string context,bool optional=false)
            {
                if(!Get(parent,field,out var value)||value.ValueKind==JsonValueKind.Null){if(!optional)Malformed(at+"/"+field);return;}
                if(value.ValueKind!=JsonValueKind.String){Malformed(at+"/"+field);return;}
                string text=value.GetString()!;if(string.IsNullOrWhiteSpace(text))return;
                if(text.Length>6000||text.Contains('\0')){Issue(CatalogIssueKind.Limited,at+"/"+field,"部分文字超过长度限制或包含无效字符。");return;}
                if(++occurrences>limits.Occurrences)throw new ReadLimit();
                origins.Add(new(text,resourcePath,at+"/"+field,hash,"benx-"+kind,"json-unicode",Context:context));
            }
            void Story(JsonElement list,string at,string label)
            {
                if(list.ValueKind!=JsonValueKind.Array){Malformed(at);return;}int i=0;
                foreach(var node in list.EnumerateArray())
                {
                    Tick();string path=at+"/"+i++,op=Text(node,"op");
                    string context="label="+label+"; speaker="+Text(node,"speaker");
                    switch(op)
                    {
                        case "say":Add(node,"text",path,"dialogue",context);break;
                        case "menu":
                            Add(node,"prompt",path,"dialogue",context,true);
                            if(!Get(node,"choices",out var choices)||choices.ValueKind!=JsonValueKind.Array){Malformed(path+"/choices");break;}
                            int c=0;foreach(var choice in choices.EnumerateArray())
                            {Tick();string cp=path+"/choices/"+c++;Add(choice,"text",cp,"choice",context);if(Get(choice,"nodes",out var body))Story(body,cp+"/nodes",label);else Malformed(cp+"/nodes");}break;
                        case "if":
                            if(!Get(node,"branches",out var branches)||branches.ValueKind!=JsonValueKind.Array){Malformed(path+"/branches");break;}
                            int b=0;foreach(var branch in branches.EnumerateArray())
                            {Tick();string bp=path+"/branches/"+b++;if(Get(branch,"nodes",out var body))Story(body,bp+"/nodes",label);else Malformed(bp+"/nodes");}break;
                        case "raw_line":case "py_raw":case "python_block":case "py_call":case "set":
                            Issue(CatalogIssueKind.Unsupported,path,"脚本与表达式未执行，动态生成文字不在此次提取范围。");break;
                        case "scene":case "show":case "pause":case "hide":case "call":case "return":case "jump":case "stop":case "with":case "play":case "queue":break;
                        default:Malformed(path);break;
                    }
                }
            }
            void Screen(JsonElement elements,string at,string screen)
            {
                if(elements.ValueKind!=JsonValueKind.Array){Malformed(at);return;}int i=0;
                foreach(var element in elements.EnumerateArray())
                {
                    Tick();string path=at+"/"+i++,kind=Text(element,"kind");
                    if(kind is "text" or "textbutton" or "label")
                    {
                        if(Get(element,"text_expr",out _)||Get(element,"text_segments",out _))Issue(CatalogIssueKind.Unsupported,path,"界面表达式未求值，相关动态文字需要运行时取词。");
                        else Add(element,"text",path,"ui","screen="+screen);
                    }
                    else if(kind is not ("if" or "frame" or "set" or "button" or "vbox" or "for" or "hbox" or "use" or "add" or "viewport" or "transclude" or "imagebutton" or "null" or "bar" or "timer" or "fixed" or "vbar" or "image"))Malformed(path);
                    if(Get(element,"elements",out var children))Screen(children,path+"/elements",screen);
                    if(kind=="if"&&Get(element,"else",out var alternative))Screen(alternative,path+"/else",screen);
                    if(kind=="use"&&Get(element,"transclude",out var content))Screen(content,path+"/transclude",screen);
                }
            }
            try
            {
                foreach(var label in labels.EnumerateObject())
                {Tick();string at="/labels/"+Escape(label.Name);if(Get(label.Value,"nodes",out var body))Story(body,at+"/nodes",label.Name);else Malformed(at);}
                if(Get(root,"characters",out var characters)&&characters.ValueKind==JsonValueKind.Object)
                    foreach(var character in characters.EnumerateObject()){Tick();Add(character.Value,"name","/characters/"+Escape(character.Name),"name","character="+character.Name);}
                else Malformed("/characters");
                if(Get(root,"screens",out var screens)&&screens.ValueKind==JsonValueKind.Object)
                    foreach(var screen in screens.EnumerateObject()){Tick();string at="/screens/"+Escape(screen.Name);if(Get(screen.Value,"elements",out var elements))Screen(elements,at+"/elements",screen.Name);else Malformed(at);}
                else Malformed("/screens");
            }
            catch(ReadLimit){Issue(CatalogIssueKind.Limited,"/","达到剧情读取上限，已保留完成部分。");}
            if(origins.Truncated)Issue(CatalogIssueKind.Limited,"/","达到剧情读取上限，已保留完成部分。");
            var items=origins.Items;var texts=items.Select(o=>o.Text).Distinct(StringComparer.Ordinal).ToArray();
            var report=issues.Select(p=>new CatalogReadIssue(p.Key.Kind,resourcePath+"#"+p.Value.Location+" × "+p.Value.Count,p.Key.Reason)).ToArray();
            return new(texts,1,report.Select(i=>i.Source).ToArray())
            {Origins=items,OriginsTruncated=origins.Truncated||report.Any(i=>i.Kind==CatalogIssueKind.Limited),ReadCompleted=report.Length==0,
                Report=new(report.Length==0,report),UnlocalizedSourceTexts=texts.ToHashSet(StringComparer.Ordinal)};
        }
        catch(JsonException){return Failure(CatalogIssueKind.Failed,Invalid);}
        catch(InvalidOperationException){return Failure(CatalogIssueKind.Failed,Invalid);}
    }
    private static RpgTextCatalogResult Failure(CatalogIssueKind kind,string message)=>new([],0,[RelativePath]){Report=new(false,[new(kind,RelativePath,message)])};
}
