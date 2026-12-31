using System.Text.Json;
using System.Xml;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// Some Unity exports keep the language packs next to the executable. Read
// only these two schemas, and require matching identifiers in a sibling pack.
internal static class UnityLocaleFiles
{
    internal sealed record Pack(string Path,string Language,string Family,string Hash,Dictionary<string,string> Rows,
        Dictionary<string,int>? Versions=null);
    private sealed record Input(string Path,string Code,string Family,bool Xml);
    private static bool Key(string s)=>s.Length is >0 and <=200&&
        s.All(c=>char.IsLetterOrDigit(c)||c is '_' or ' ' or '.' or ':' or '/' or '-');
    private static string Code(string stem)=>stem.ToLowerInvariant() switch
    {
        "cn"=>"zh","tw"=>"zh-Hant","kr"=>"ko","pl"=>"pl","it"=>"it",
        _=>UnityTextResourceLanguageSelection.Locale(stem)??""
    };
    private static IEnumerable<Input> Inputs(string root,CancellationToken token)
    {
        string xml=Path.Combine(root,"Language");
        foreach(var file in Find(xml,"*.xml"))
        {
            string code=Code(Path.GetFileNameWithoutExtension(file));
            if(code.Length>0)yield return new(file,code,"language.xml",true);
        }
        string data=Path.Combine(root,"LocalizeData");
        if(!Folder(data))yield break;
        var options=new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false};
        int count=0;
        foreach(string dir in Directory.EnumerateDirectories(data,"*",options))
        {
            token.ThrowIfCancellationRequested();
            if(++count>128)throw new InvalidDataException();
            string code=Code(Path.GetFileName(dir));
            if(code.Length==0)continue;
            foreach(var file in Find(dir,"*.json"))
            {
                string stem=Path.GetFileNameWithoutExtension(file);
                if(!Key(stem)||Regex.IsMatch(stem,@"^(?:prefs?|save|config|settings|debug|log)(?:[._ -]|\d|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))continue;
                yield return new(file,code,"localize/"+Path.GetFileName(file).ToLowerInvariant(),false);
            }
        }
    }

    private static Dictionary<string,string> JsonRows(byte[] raw,CancellationToken token,Dictionary<string,int>? versions)
    {
        using var doc=JsonDocument.Parse(raw.AsMemory(raw.AsSpan().StartsWith("\uFEFF"u8)?3:0),new(){MaxDepth=8});
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var field in doc.RootElement.EnumerateObject())
        {
            token.ThrowIfCancellationRequested();
            var obj=field.Value;
            if(result.Count>=50000||!Key(field.Name)||obj.ValueKind!=JsonValueKind.Object||
                !obj.TryGetProperty("text",out var text)||text.ValueKind!=JsonValueKind.String||
                !obj.TryGetProperty("version",out var version)||version.ValueKind!=JsonValueKind.Number||!version.TryGetInt32(out int revision)||
                obj.EnumerateObject().Count()!=2||!result.TryAdd(field.Name,text.GetString()!))throw new InvalidDataException();
            versions?.Add(field.Name,revision);
        }
        return result;
    }

    private static Dictionary<string,string> XmlRows(byte[] raw,string code,CancellationToken token)
    {
        using var input=new MemoryStream(raw,false);
        using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
            MaxCharactersInDocument=4*1024*1024,IgnoreComments=true,IgnoreWhitespace=true});
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        // A fixed depth avoids recursive parsing of arbitrary XML.
        if(reader.MoveToContent()!=XmlNodeType.Element||Code(reader.Name)!=code||reader.HasAttributes)throw new InvalidDataException();
        string group="";
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(reader.NodeType==XmlNodeType.EndElement)continue;
            if(reader.NodeType!=XmlNodeType.Element)throw new InvalidDataException();
            if(reader.Depth==1&&!reader.HasAttributes&&reader.Name.Length<=80){group=reader.Name+"_";continue;}
            if(reader.Depth!=2||reader.Name!="Data"||!reader.IsEmptyElement||reader.AttributeCount!=1||!reader.MoveToFirstAttribute()||
                !reader.Name.StartsWith(group,StringComparison.Ordinal)||reader.Name.Length<=group.Length||
                !reader.Name.Skip(group.Length).All(char.IsAsciiDigit)||result.Count>=50000||!result.TryAdd(reader.Name,reader.Value))
                throw new InvalidDataException();
            reader.MoveToElement();
        }
        return result;
    }

    internal static void Read(string root,CancellationToken token,Action<Pack> accept,Action<string> skipped,string? target=null,
        bool forLookup=false)
    {
        int byteLimit=(forLookup?8:64)*1024*1024,rowLimit=forLookup?50000:400000;
        long total=0;
        int rows=0;
        try
        {
            var candidates=Inputs(root,token).Take(1025).ToArray();
            if(candidates.Length>1024)throw new InvalidDataException();
            foreach(var group in candidates.GroupBy(f=>f.Family,StringComparer.OrdinalIgnoreCase).OrderBy(g=>g.Key,StringComparer.Ordinal))
            {
                if(!forLookup&&group.Count()<2||target!=null&&!group.Any(i=>i.Code==target))continue;
                if(group.Select(i=>i.Code).Distinct().Count()!=group.Count()){skipped(group.First().Path);continue;}
                var valid=new List<Pack>();
                foreach(var f in group.OrderBy(i=>i.Code,StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    if(total>=byteLimit||rows>=rowLimit)throw new InvalidDataException();
                    try
                    {
                        using var stream=File.OpenRead(f.Path);
                        if((total+=stream.Length)>byteLimit)throw new InvalidDataException();
                        byte[] raw=Bytes(stream,stream.Length);
                        var versions=forLookup&&!f.Xml?new Dictionary<string,int>(StringComparer.Ordinal):null;
                        var parsed=f.Xml?XmlRows(raw,f.Code,token):JsonRows(raw,token,versions);
                        rows+=parsed.Count;
                        if(forLookup&&rows>rowLimit)throw new InvalidDataException();
                        if(parsed.Count>0)valid.Add(new(f.Path,f.Code,f.Family,forLookup?"":CatalogOrigins.Hash(raw),parsed,versions));
                    }
                    catch(Exception e)when(Recoverable(e)||e is XmlException){skipped(f.Path);}
                }
                foreach(var pack in valid)
                {
                    if(target!=null&&pack.Language!=target)continue;
                    if(!forLookup&&!valid.Any(p=>p!=pack&&p.Rows.Keys.Any(pack.Rows.ContainsKey)))continue;
                    accept(pack);
                    if(target!=null&&HasText(pack))return;
                }
            }
        }
        catch(Exception e)when(Recoverable(e)){skipped("LocalizeData");}
    }

    internal static bool Display(string value)=>value.Length is >0 and <=6000&&!GameResourcePath.IsProgram(value)&&
        !GameResourcePath.IsFile(value)&&!GameResourcePath.IsColorLiteral(value)&&!TranslationLanguagePolicy.IsLanguageChoice(value)&&
        !value.StartsWith('=')&&!value.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t'));

    internal static bool HasText(Pack pack)=>pack.Rows.Values.Where(v=>Display(v)&&v.Any(char.IsLetter)&&
        (pack.Language is not ("zh" or "zh-Hant")||v.Any(c=>c is >= '\u3400' and <= '\u9fff')&&!v.Any(c=>c is >= '\u3040' and <= '\u30ff')))
        .Distinct(StringComparer.Ordinal).Take(3).Count()>=3;
}
