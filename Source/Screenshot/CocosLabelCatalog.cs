using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Read only typed presentation fields. A label does not grant permission to
// rewrite a scene or to change any Electron renderer security setting.
internal static class CocosLabelCatalog
{
    internal const string Engine="Cocos / Electron";
    internal static string? Detect(WebGameArchive archive)
    {
        // A web build has an independent startup script and the engine runtime
        // in the same subtree. The Electron entry point need not be HTML.
        var candidates=archive.Names.Where(n=>n.EndsWith("cocos2d-js-min.js",archive.PathComparison)||
            n.EndsWith("cocos2d-js.js",archive.PathComparison)).Take(9).ToArray();
        if(candidates.Length>8)return null;
        string? found=null;
        foreach(var runtime in candidates)
        {
            var prefix=runtime[..(runtime.LastIndexOf('/')+1)];
            if(!new[]{"cocos2d-js-min.js","cocos2d-js.js"}.Contains(runtime[prefix.Length..],StringComparer.OrdinalIgnoreCase)||
                !archive.Contains(prefix+"index.html")||!archive.Contains(prefix+"main.js")||
                archive.Size(prefix+"main.js")>1024*1024||archive.Size(prefix+"index.html")>1024*1024)continue;
            var start=archive.Text(prefix+"main.js",1024*1024);
            if(!start.Contains("cc.game.run",StringComparison.Ordinal)||
                !archive.Text(prefix+"index.html",1024*1024).Contains("<canvas",StringComparison.OrdinalIgnoreCase))continue;
            if(found!=null&&!found.Equals(prefix,archive.PathComparison))return null;
            found=prefix;
        }
        return found;
    }

    internal static RpgTextCatalogResult Read(WebGame game,CancellationToken token)
    {
        using var archive=new WebGameArchive(game.Archive);
        if(game.Host!="Electron"||game.Engine!="Cocos"||Detect(archive)!=game.Prefix)
            throw new IOException(OfflineTranslationCapabilities.NoReader);
        var entries=new CatalogOrigins();
        var texts=new HashSet<string>(StringComparer.Ordinal);
        var issues=new List<CatalogReadIssue>();
        long bytes=0;int nodes=0,files=0;
        var watch=System.Diagnostics.Stopwatch.StartNew();
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if(++nodes>1000000||watch.ElapsedMilliseconds>20000||entries.Truncated)
                throw new InvalidDataException(OfflineTranslationCapabilities.NoReader);
        }
        void Visit(JsonElement obj,string file,string hash,string path)
        {
            Check();
            if(obj.ValueKind==JsonValueKind.Array)
            {
                int index=0;
                foreach(var item in obj.EnumerateArray())Visit(item,file,hash,path+"/"+index++);
                return;
            }
            if(obj.ValueKind!=JsonValueKind.Object)return;
            if(obj.TryGetProperty("__type__",out var tag)&&tag.ValueKind==JsonValueKind.String&&tag.GetString()=="cc.Label")
            {
                foreach(var name in new[]{"_N$string","_string"})
                {
                    if(!obj.TryGetProperty(name,out var label)||label.ValueKind!=JsonValueKind.String)continue;
                    string s=label.GetString()!;
                    if(!s.Contains('\0')&&RpgTextCatalog.IsText(s)){
                        texts.Add(s);
                        entries.Add(new(s,file,path+"/"+name,hash,"cc.Label","json-unicode"));
                    }
                    break;
                }
            }
            foreach(var pair in obj.EnumerateObject())
                if(pair.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object){
                    if(pair.Name.Length>512||path.Length>2048)throw new InvalidDataException();
                    Visit(pair.Value,file,hash,path+"/"+pair.Name.Replace("~","~0").Replace("/","~1"));
                }
        }
        foreach(var file in archive.Names.Where(n=>n.StartsWith(game.Prefix+"res/",archive.PathComparison)&&
            n.EndsWith(".json",StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if(files>=4096||archive.Size(file)>16*1024*1024||(bytes+=archive.Size(file))>128*1024*1024){
                issues.Add(new(CatalogIssueKind.Limited,file,"目录读取达到本次数量或时间上限。"));break;
            }
            try{
                var data=archive.Read(file,16*1024*1024);
                using var doc=JsonDocument.Parse(data);
                Visit(doc.RootElement,file,CatalogOrigins.Hash(data),"");files++;
            }
            catch(JsonException){issues.Add(new(CatalogIssueKind.Unsupported,file,"JSON 结构尚未识别"));}
            catch(InvalidDataException){issues.Add(new(CatalogIssueKind.Limited,file,"目录读取达到本次数量或时间上限。"));break;}
        }
        issues.Add(new(CatalogIssueKind.Incomplete,"cc.Label","部分导出结构未能读取"));
        return new(texts.ToArray(),files,issues.Select(i=>i.Source+"："+i.Reason).ToArray()){
            Origins=entries.Items,Report=new(false,issues.ToArray())};
    }
}
