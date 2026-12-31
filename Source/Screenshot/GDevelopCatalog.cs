using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// GDevelop 5 HTML exports. Only data declarations and literal display operands
// are parsed. No JS evaluation and no mutation of the project's object state.
internal static class GDevelopCatalog
{
    internal const string Engine="GDevelop";
    private const int ResourceLimit=24*1024*1024;
    private static readonly Regex Assignment=new(@"^\s*gdjs\.projectData\s*=\s*",RegexOptions.CultureInvariant);
    private static readonly Regex Setter=new(@"^\s*gdjs\.[\w.$\[\]]+(?:\.getBehavior\(""Text""\))?\.(?:setText|setString)\(\s*(?<literal>""(?:[^""\\\r\n]|\\.)*"")\s*\)\s*;\s*$",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static string? Detect(WebGameArchive archive,string host,string main)
    {
        foreach(string p in new[]{"","app/"})
        {
            if(!new[]{"index.html","gd.js","data.js","runtimegame.js","Extensions/TextObject/textruntimeobject.js",
                "Extensions/TextObject/textruntimeobject-pixi-renderer.js"}.All(n=>archive.Contains(p+n)))continue;
            if(host=="NW.js"&&main!=p+"index.html")continue;
            if(archive.Size(p+"index.html")>1024*1024)continue;
            string page=archive.Text(p+"index.html",1024*1024);
            if(!page.Contains("gd.js",StringComparison.Ordinal)||!page.Contains("data.js",StringComparison.Ordinal)||
               !page.Contains("textruntimeobject-pixi-renderer.js",StringComparison.Ordinal))continue;
            return p;
        }
        return null;
    }

    private static string Field(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
    private static IEnumerable<JsonElement> ArrayField(JsonElement e,string key)=>
        e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var a)&&a.ValueKind==JsonValueKind.Array?a.EnumerateArray():[];
    internal static void Project(string body,Action<string> add,Action<string> resource,CancellationToken token)
    {
        body=body.TrimStart('\ufeff');
        var match=Assignment.Match(body);
        if(!match.Success)throw new JsonException();
        var bytes=Encoding.UTF8.GetBytes(body[match.Length..]);
        var reader=new Utf8JsonReader(bytes);
        using var document=JsonDocument.ParseValue(ref reader);
        var root=document.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("layouts",out var layouts)||layouts.ValueKind!=JsonValueKind.Array)throw new JsonException();
        void Caption(JsonElement obj)
        {
            string caption=obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty("content",out var c)?Field(c,"text"):"";
            if(caption.Length==0)caption=Field(obj,"string");
            if(caption.Length>0)add(caption);
        }
        void Objects(JsonElement scene)
        {
            foreach(var obj in ArrayField(scene,"objects"))
            {
                token.ThrowIfCancellationRequested();
                string type=Field(obj,"type");
                if(type=="TextObject::Text")Caption(obj);
                if(type.EndsWith("Button",StringComparison.Ordinal)&&obj.TryGetProperty("childrenContent",out var children)&&
                   children.ValueKind==JsonValueKind.Object&&children.TryGetProperty("Label",out var label))Caption(label);
            }
        }
        Objects(root);
        foreach(var scene in layouts.EnumerateArray()){token.ThrowIfCancellationRequested();Objects(scene);}
        if(root.TryGetProperty("resources",out var resources))
            foreach(var r in ArrayField(resources,"resources"))
            {
                token.ThrowIfCancellationRequested();
                string file=Field(r,"file");
                if(Field(r,"kind")=="json"&&file.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&
                    file.Length<=300&&!file.Contains(':')&&!file.Contains('\\')&&!file.Split('/').Any(s=>s is "" or "." or ".."))resource(file);
            }
    }
    internal static void Events(string code,Action<string> add,CancellationToken token)
    {
        using var lines=new StringReader(code);
        while(lines.ReadLine() is {} line)
        {
            token.ThrowIfCancellationRequested();
            if(line.Length>36000||!line.Contains(".set",StringComparison.Ordinal))continue;
            var m=Setter.Match(line);
            if(m.Success)
            {
                try{if(JsonSerializer.Deserialize<string>(m.Groups["literal"].Value) is {} value)add(value);}
                catch(JsonException){/* JS-only literal escapes need runtime observation. */}
            }
        }
    }
    internal static void Dialogue(string content,Action<string> add,CancellationToken token)
    {
        using var doc=JsonDocument.Parse(content.TrimStart('\ufeff'));
        if(doc.RootElement.ValueKind!=JsonValueKind.Array)return;
        foreach(var node in doc.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if(Field(node,"title").Length==0||node.ValueKind!=JsonValueKind.Object||!node.TryGetProperty("tags",out _))continue;
            using var lines=new StringReader(Field(node,"body"));
            while(lines.ReadLine() is {} raw)
            {
                token.ThrowIfCancellationRequested();var line=raw.Trim();
                if(line.Length is 0 or >6000||line.Contains("<<",StringComparison.Ordinal)||line.StartsWith("//",StringComparison.Ordinal))continue;
                if(line.StartsWith("[[",StringComparison.Ordinal))
                {
                    int end=line.IndexOf('|');
                    if(end>2&&line.EndsWith("]]",StringComparison.Ordinal))add(line[2..end].Trim());
                    continue;
                }
                if(line.StartsWith("->",StringComparison.Ordinal))line=line[2..].TrimStart();
                int marker=line.IndexOf(" #line:",StringComparison.Ordinal);if(marker>=0)line=line[..marker];
                // Inline program instructions and multiple language variants
                // assembled by the game must wait for the actual screen text.
                if(line.IndexOfAny(['{','}','[',']','\\'])<0)add(line);
            }
        }
    }
    internal static RpgTextCatalogResult Read(WebGame w,CancellationToken token)
    {
        using var a=new WebGameArchive(w.Archive);var texts=new HashSet<string>(StringComparer.Ordinal);
        var issues=new List<CatalogReadIssue>();int files=0;long bytes=0;
        var resources=new HashSet<string>(StringComparer.Ordinal);
        void Add(string value)
        {
            if(value.Length is >0 and <=6000&&texts.Count<100000&&WebTextCatalog.ConstructLiteral(value))texts.Add(value);
        }
        bool Load(string path,Action<string> visit)
        {
            token.ThrowIfCancellationRequested();
            if(!a.Contains(path)){issues.Add(new(CatalogIssueKind.Incomplete,path,"部分导出结构未能读取"));return true;}
            if(files>=1024||bytes+a.Size(path)>128L*1024*1024||texts.Count>=100000)
            {issues.Add(new(CatalogIssueKind.Limited,path,"部分导出结构未能读取"));return false;}
            if(a.Size(path)>ResourceLimit){issues.Add(new(CatalogIssueKind.Limited,path,"大型文本资源未展开"));return true;}
            bytes+=a.Size(path);files++;
            try{visit(a.Text(path,ResourceLimit));}
            catch(Exception e)when(e is JsonException or InvalidDataException or IOException or DecoderFallbackException)
            {issues.Add(new(CatalogIssueKind.Failed,path,"部分导出结构未能读取"));}
            return true;
        }
        Load(w.Prefix+"data.js",s=>Project(s,Add,r=>{if(resources.Count<1024)resources.Add(w.Prefix+r);},token));
        foreach(var file in resources)if(!Load(file,s=>Dialogue(s,Add,token)))break;
        foreach(string file in a.Names)
        {
            token.ThrowIfCancellationRequested();
            if(file.StartsWith(w.Prefix,StringComparison.Ordinal)&&Regex.IsMatch(file[w.Prefix.Length..],@"^code\d{1,6}\.js$")&&
               !Load(file,s=>Events(s,Add,token)))break;
        }
        issues.Add(new(CatalogIssueKind.Unsupported,"运行时表达式","变量拼接、插件和图片里的文字不能全部由静态目录确定"));
        return new(texts.ToArray(),files,issues.Select(i=>i.Source+"："+i.Reason).ToArray()){Report=new(false,issues.ToArray())};
    }
}
