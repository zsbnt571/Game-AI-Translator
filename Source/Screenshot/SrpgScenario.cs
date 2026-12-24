using System.Text.Json;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static class SrpgScenario
{
    internal static bool Detect(string root)
    {
        bool Project(string f)=>Magic(f,"SRPG"u8);
        return (Regular(Path.Combine(root,"game.ini")) && Regular(Path.Combine(root,"runtime.rts"))
            && Regular(Path.Combine(root,"data.dts"))) ||
            (Folder(Path.Combine(root,"Localization")) && Find(root,"*.srpgs").Take(4).Any(Project));
    }
    static IEnumerable<Line> Fields(JsonElement value,string field="",int depth=0)
    {
        if(depth>10)yield break;
        if(value.ValueKind==JsonValueKind.Object)
        {
            foreach(var child in value.EnumerateObject())
                if(child.Name is "name" or "desc" or "mapName" or "victories" or "defeats" or "msg" or "command" or "pages" or "text")
                    foreach(var entry in Fields(child.Value,child.Name,depth+1))yield return entry;
        }
        else if(value.ValueKind==JsonValueKind.Array)
        {
            foreach(var item in value.EnumerateArray())
                foreach(var entry in Fields(item,field,depth+1))yield return entry;
        }
        else if(value.ValueKind==JsonValueKind.String && field!="")
            yield return new(0,value.GetString()!,"srpg-"+field);
    }
    static IEnumerable<Line> Event(string text)
    {
        int index=0;
        foreach(string line in text.Split('\n'))
        {
            index++;
            string s=line.Trim();
            if(s.Length==0 || s.StartsWith('<') && s.EndsWith('>'))continue;
            int at=s.LastIndexOf('：');
            if(at>=0 && s[(at+1)..] is "Top" or "Middle" or "Bottom" or "Still")
            {
                yield return new(index,s[..at],"srpg-speaker");continue;
            }
            if(s.StartsWith('\\') && !s.Contains(' '))continue;
            yield return new(index,s.TrimEnd('*'),"srpg-event");
        }
    }
    internal static void Read(string root,ScenarioCatalog scan)
    {
        string folder=Path.Combine(root,"Localization");
        if(!Detect(root) || !Folder(folder))return;
        var locales=Directory.EnumerateDirectories(folder).Where(Folder).Take(33).ToArray();
        if(locales.Length>32)throw new InvalidDataException();
        foreach(var dir in locales)
        {
            string? lang=UnityTextResourceLanguageSelection.ResourceLocale(Path.GetFileName(dir)+"/strings.json")
                ?? UnityTextResourceLanguageSelection.Locale(Path.GetFileName(dir));
            if(lang==null && locales.Length>1){scan.Issue(dir);continue;}
            foreach(var file in Find(dir,"*.json",true).Concat(Find(Path.Combine(dir,"_EventText"),"*.txt",true)))
            {
                string family=Path.GetRelativePath(dir,file).Replace('\\','/');
                if(Regex.IsMatch(family,@"^(fonts|globalswitches|texttags)\.json$|^(Variables|ResourceLocation)/|/switches\.json$",RegexOptions.IgnoreCase))continue;
                scan.Try(file,()=>{
                    using var stream=File.OpenRead(file);scan.Reserve(stream.Length);
                    var data=Bytes(stream,stream.Length);
                    var text=Decode(data,out var encoding);
                    if(Path.GetExtension(file).Equals(".txt",StringComparison.OrdinalIgnoreCase))
                        scan.Add(file,"",data,encoding,Event(text),lang,family);
                    else
                    {
                        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=16});
                        if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
                        scan.Add(file,"",data,encoding,Fields(doc.RootElement).Select((row,i)=>row with {Position=i}),lang,family);
                    }
                });
            }
        }
    }
}
