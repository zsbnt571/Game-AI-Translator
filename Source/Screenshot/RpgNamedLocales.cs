using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// IAVRA's {key} template and DKTools' {display name} are references to
// language dictionaries. Read only the files named by the active plug-in.
internal sealed class RpgNamedLocales
{
    internal sealed record Cell(string File,string Key,string Locale,string Text,string Hash);
    private sealed record Language(string Stem,string Code,bool Primary);
    private static readonly Regex Ref=new(@"\{([^{}\r\n]{1,240})\}",RegexOptions.CultureInvariant);
    private readonly Dictionary<(string Locale,string Key),Cell> rows=[];
    private readonly HashSet<(string,string)> ambiguous=[];
    private readonly HashSet<string> keys=new(StringComparer.Ordinal);
    private static readonly Regex Identifier=new(@"\A[a-zA-Z_][a-zA-Z0-9_.]*\z",RegexOptions.CultureInvariant);
    private readonly HashSet<string> files=new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlySet<string> Tables=>files;
    internal string[] Locales {get;private set;}=[];
    internal string First {get;private set;}="";
    internal bool Partial {get;private set;}
    private int count;
    private long characters;
    private bool dk;
    private static string Field(JsonElement obj,string name)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.String?field.GetString()!.Trim():"";
    private static string Locale(string code)=>code.ToLowerInvariant() switch
    {
        "jp"=>"ja","cn"=>"zh","tw"=>"zh-Hant","kr"=>"ko",_=>GameNativeLocalization.Locale(code)
    };
    private static IEnumerable<Language> Declared(JsonElement config,bool dk)
    {
        string names=Field(config,"Languages");
        if(names.Length is 0 or >65536)yield break;
        if(!dk)
        {
            foreach(string stem in names.Split(',',StringSplitOptions.TrimEntries))
                yield return new(stem,Locale(stem),false);
            yield break;
        }
        using var list=JsonDocument.Parse(names,new(){MaxDepth=6});
        if(list.RootElement.ValueKind!=JsonValueKind.Array)yield break;
        foreach(var item in list.RootElement.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.String)yield break;
            using var lang=JsonDocument.Parse(item.GetString()!,new(){MaxDepth=4});
            string stem=Field(lang.RootElement,"Locale");
            yield return new(stem,Locale(stem),Field(lang.RootElement,"Primary")=="true");
        }
    }

    internal static RpgNamedLocales? Open(JsonElement plugin,IEnumerable<string> paths,Func<string,string> read,string? root,CancellationToken token)
    {
        if(plugin.ValueKind!=JsonValueKind.Object||!plugin.TryGetProperty("parameters",out var config))return null;
        bool isDk=Field(plugin,"name").Split('/').Last().Equals("DKTools_Localization",StringComparison.OrdinalIgnoreCase);
        if(isDk&&(root==null||Field(config,"Localization Folder").TrimEnd('/','\\')!="locales")||
            !isDk&&Field(config,"Escape Code")!="{{key}}")return null;
        var languages=Declared(config,isDk).Take(33).ToArray();
        if(languages.Length is <2 or >32||languages.Any(l=>l.Code is "" or "und-declared"||
            !Regex.IsMatch(l.Stem,@"\A[a-zA-Z]{2,3}(?:[-_][a-zA-Z0-9]{2,8}){0,2}\z"))||
            languages.Select(l=>l.Code).Distinct().Count()!=languages.Length||languages.Count(l=>l.Primary)>1)return null;
        var result=new RpgNamedLocales{dk=isDk,First=languages.FirstOrDefault(l=>l.Primary)?.Code??languages[0].Code};
        var data=paths.ToLookup(p=>Path.GetFileName(p),StringComparer.OrdinalIgnoreCase);
        var patterns=Field(config,"File Path").Split(',',StringSplitOptions.TrimEntries);
        if(!isDk&&(patterns.Length>128||patterns.Any(p=>!Regex.IsMatch(p,@"\Adata/[a-zA-Z0-9_-]{0,96}\{lang\}[a-zA-Z0-9_-]{0,96}\.json\z"))))return null;
        var handled=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Load(string locale,string file,string relative)
        {
            token.ThrowIfCancellationRequested();
            if(!handled.Add(relative)||handled.Count>1024){result.Partial=true;return;}
            try
            {
                if(root!=null)
                {
                    AppDataPaths.RejectReparsePoints(file);
                    if(new FileInfo(file).Length>8*1024*1024){result.Partial=true;return;}
                }
                string raw=read(file);
                if((result.characters+=raw.Length)>32*1024*1024)throw new InvalidDataException();
                using var doc=JsonDocument.Parse(raw.TrimStart('\uFEFF'),new(){MaxDepth=12});
                string hash=CatalogOrigins.TextHash(raw);
                if(doc.RootElement.ValueKind==JsonValueKind.Object)
                {
                    foreach(var item in doc.RootElement.EnumerateObject())
                    {
                        token.ThrowIfCancellationRequested();
                        if(item.Value.ValueKind==JsonValueKind.String)result.Add(new(relative,item.Name,locale,item.Value.GetString()!,hash));
                    }
                }
                else if(isDk&&doc.RootElement.ValueKind==JsonValueKind.Array)
                {
                    int n=0;
                    foreach(var row in doc.RootElement.EnumerateArray())
                    {
                        token.ThrowIfCancellationRequested();
                        if(row.ValueKind==JsonValueKind.Object)
                            foreach(var field in row.EnumerateObject())
                                if(field.Name is "name" or "description" or "title" or "message"&&field.Value.ValueKind==JsonValueKind.String)
                                    result.Add(new(relative,Path.GetFileNameWithoutExtension(file)+"."+n+"."+field.Name,locale,field.Value.GetString()!,hash));
                        n++;
                    }
                }
                else result.Partial=true;
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
            {result.Partial=true;}
        }
        foreach(var lang in languages)
        {
            if(isDk)
            {
                string folder=Path.Combine(root!,"locales");
                string dir=Path.Combine(folder,lang.Stem);
                if(!ScenarioCatalog.Folder(folder)||!ScenarioCatalog.Folder(dir))continue;
                foreach(string path in ScenarioCatalog.Find(dir,"*.json").Order(StringComparer.OrdinalIgnoreCase))
                    Load(lang.Code,path,Path.GetRelativePath(root!,path).Replace('\\','/'));
            }
            else foreach(string pattern in patterns)
            {
                string name=Path.GetFileName(pattern.Replace("{lang}",lang.Stem));
                var candidates=data[name].Take(2).ToArray();
                if(candidates.Length!=1){result.Partial=true;continue;}
                result.files.Add(name);
                Load(lang.Code,candidates[0],name);
            }
        }
        result.Locales=languages.Where(l=>result.rows.Keys.Any(k=>k.Locale==l.Code)).Select(l=>l.Code).ToArray();
        if(result.Locales.Length<2||!result.Locales.Contains(result.First))return null;
        if(result.Locales.Length<languages.Length)result.Partial=true;
        return result;
    }

    private void Add(Cell cell)
    {
        if(++count>200000)throw new InvalidDataException();
        if(cell.Key.Length is 0 or >240||cell.Key.IndexOfAny(['\r','\n','{','}'])>=0||
            !dk&&!Regex.IsMatch(cell.Key,@"\A[a-zA-Z0-9_.]+\z")||cell.Text.Length>6000||cell.Text.Contains('\0'))return;
        var key=(cell.Locale,cell.Key);
        if(!rows.TryAdd(key,cell)&&rows[key].Text!=cell.Text){ambiguous.Add(key);Partial=true;}
        keys.Add(cell.Key);
    }
    private bool IsToken(string name)=>keys.Contains(name)||Identifier.IsMatch(name)||
        dk&&name.Any(char.IsLetter)&&name.IndexOfAny(['"',':',';','=','\\','[',']'])<0;
    internal bool Referenced(string s)=>s.Contains('{')&&Ref.Matches(s).Any(m=>IsToken(m.Groups[1].Value));
    internal string? Expand(string source,string locale)
    {
        string value=source;
        for(int depth=0;depth<8;depth++)
        {
            if(!value.Contains('{'))break;
            int end=0;
            var text=new StringBuilder();
            foreach(Match m in Ref.Matches(value))
            {
                string name=m.Groups[1].Value;
                if(!IsToken(name))continue;
                if(ambiguous.Contains((locale,name)))return null;
                // DKTools renders the tag body if there is no dictionary row.
                // IAVRA has no such fallback. Never send a missing key as text.
                string? replacement=rows.TryGetValue((locale,name),out var row)?row.Text:dk?name:null;
                if(replacement==null||text.Length+m.Index-end+replacement.Length>6000)return null;
                text.Append(value,end,m.Index-end).Append(replacement);end=m.Index+m.Length;
            }
            if(end==0)break;
            if(text.Length+value.Length-end>6000)return null;
            value=text.Append(value,end,value.Length-end).ToString();
        }
        value=RpgLocalizedText.Boundary(value);
        bool display=RpgTextCatalog.IsText(value)||value.Length==1&&value[0]>127&&char.IsLetter(value[0]);
        return Referenced(value)||!display||GameResourcePath.IsFile(value)||GameResourcePath.IsProgram(value)||
            GameResourcePath.IsColorLiteral(value)||TranslationLanguagePolicy.IsLanguageChoice(value)?null:value;
    }
    internal IEnumerable<Cell> DisplayRows(CancellationToken token)
    {
        long length=0;
        foreach(var cell in rows.Values)
        {
            token.ThrowIfCancellationRequested();
            if(ambiguous.Contains((cell.Locale,cell.Key)))continue;
            string? value=Expand(cell.Text,cell.Locale);
            if(value==null)continue;
            if((length+=value.Length)>32L*1024*1024){Partial=true;yield break;}
            yield return cell with{Text=value};
        }
    }
}
