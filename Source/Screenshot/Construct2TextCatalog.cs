using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class Construct2TextCatalog
{
    private static bool Array(JsonElement value,int length)=>value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()>=length;
    private static bool Number(JsonElement value,out int n){n=0;return value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out n);}
    private static string Plugin(string reference)=>reference switch{
        "cr.plugins_.Text"=>"Text","cr.plugins_.Spritefont2"=>"SpriteFont",_=>""};

    // C2 expression nodes are typed. Keep concatenation and literal strings;
    // a variable slot is usable only when its runtime value can be translated.
    private static string? Expression(JsonElement node)
    {
        var parts=new List<string>();int slots=0;
        bool Read(JsonElement n,int depth)
        {
            if(depth>12||!Array(n,2)||!Number(n[0],out int tag))return false;
            if(tag==10&&n.GetArrayLength()==3)return Read(n[1],depth+1)&&Read(n[2],depth+1);
            if(tag==2&&n[1].ValueKind==JsonValueKind.String){parts.Add(n[1].GetString()!);return true;}
            if(tag is 21 or 23 && slots<6){parts.Add("{value"+(++slots)+"}");return true;}
            return false;
        }
        return Read(node,0)&&slots>0&&parts.Any(p=>!p.StartsWith("{value",StringComparison.Ordinal)&&p.Any(char.IsLetter))?string.Concat(parts):null;
    }
    internal static RpgTextCatalogResult Read(WebGame game,CancellationToken token)
    {
        var texts=new HashSet<string>(StringComparer.Ordinal);
        var issues=new List<CatalogReadIssue>();int files=0,nodes=0;
        void Check(){token.ThrowIfCancellationRequested();if(++nodes>2000000||texts.Count>=100000)throw new InvalidDataException("目录达到本次读取上限。");}
        void Add(JsonElement value){Check();if(value.ValueKind==JsonValueKind.String&&value.GetString() is {} s&&RpgTextCatalog.IsText(s))texts.Add(s);}
        try{
            using var archive=new WebGameArchive(game.Archive);
            string script=archive.Text(game.Prefix+"c2runtime.js",32*1024*1024);files++;
            var table=Regex.Match(script,@"\bcr\s*\.\s*getObjectRefTable\s*=\s*function\s*\(\s*\)\s*\{\s*return\s*\[");
            string[] refs=table.Success?WebTextCatalog.ArrayItems(script[table.Index..],"return"):[];
            if(refs.Length==0)issues.Add(new(CatalogIssueKind.Unsupported,"c2runtime.js","未找到文字插件引用表"));
            string source=archive.Text(game.Prefix+"data.js",32*1024*1024).Trim().TrimStart('\uFEFF');
            if(!source.StartsWith('{')){
                var wrapper=Regex.Match(source,@"^function\s+cr_getC2RuntimeData\s*\(\s*\)\s*\{\s*return\s*(?=\{)");
                if(!wrapper.Success)throw new InvalidDataException();
                source=source[wrapper.Length..].TrimEnd().TrimEnd(';').TrimEnd();
                if(!source.EndsWith('}'))throw new InvalidDataException();
                source=source[..^1].TrimEnd().TrimEnd(';').TrimEnd();
            }
            using var json=JsonDocument.Parse(source,new(){MaxDepth=128});files++;
            var project=json.RootElement.GetProperty("project");
            var types=new Dictionary<int,string>();int typeId=0;
            foreach(var type in project[3].EnumerateArray()){
                Check();if(Array(type,2)&&Number(type[1],out int id)&&id>=0&&id<refs.Length&&Plugin(refs[id]) is {Length:>0} plugin)types[typeId]=plugin;
                typeId++;
            }
            void Instances(JsonElement instances){
                if(!Array(instances,0))return;
                foreach(var item in instances.EnumerateArray()){
                    Check();if(!Array(item,6)||!Number(item[1],out int type)||!types.TryGetValue(type,out var plugin))continue;
                    int index=plugin=="Text"?0:3;
                    if(Array(item[5],index+1))Add(item[5][index]);
                }
            }
            foreach(var layout in project[5].EnumerateArray()){
                if(!Array(layout,8)||!Array(layout[6],0))continue;
                foreach(var layer in layout[6].EnumerateArray())if(Array(layer,15))Instances(layer[14]);
                Instances(layout[7]);
            }
            void Events(JsonElement value){
                Check();if(!Array(value,1))return;
                if(Array(value,6)&&Number(value[0],out int type)&&types.ContainsKey(type)&&Number(value[1],out int action)&&action>=0&&action<refs.Length&&
                    Regex.IsMatch(refs[action],@"^cr\.plugins_\.(Text|Spritefont2)\.prototype\.acts\.(SetText|AppendText)$")){
                    var args=value[value.GetArrayLength()-1];
                    if(Array(args,1)&&Array(args[0],2)){
                        var literal=args[0][1];
                        if(Array(literal,2)&&Number(literal[0],out int kind)&&kind==2)Add(literal[1]);
                        else if(Expression(literal) is {} format && RpgTextCatalog.IsText(format))texts.Add(format);
                    }
                }
                foreach(var child in value.EnumerateArray())if(child.ValueKind==JsonValueKind.Array)Events(child);
            }
            Events(project[6]);
        }
        catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException){
            issues.Add(new(CatalogIssueKind.Failed,"data.js","部分导出结构未能读取"));
        }
        return new(texts.ToArray(),files,issues.Select(i=>i.Reason).ToArray()){UnlocalizedSourceTexts=texts,Report=new(false,issues.ToArray())};
    }
}
