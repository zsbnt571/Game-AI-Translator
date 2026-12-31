using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// RPG Maker plugins store a locale index separately from a message id. Resolve
// those two dimensions before a message becomes a translation source.
internal sealed class RpgLocalizedText
{
    private static readonly Regex Wrapper=new(@"[\\\x1b](?<code>[a-z][a-z0-9_]*)\[(?<id>[^\]\r\n]+)\](?<body>[\s\S]*?)[\\\x1b]\k<code>END\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex IndexedFile=new(@"^(?<family>.+?)[_-](?<index>\d{1,2})\.json$",RegexOptions.IgnoreCase);
    private readonly Dictionary<string,Dictionary<string,string>> byLocale=new(StringComparer.Ordinal);
    private readonly HashSet<(string,string)> ambiguous=[];
    private readonly List<(string File,string Key,string Locale,string Text)> rows=[];
    private RpgI18nTable? indexed;
    private RpgNamedLocales? named;
    private RpgNamedLocales.Cell[] namedRows=[];
    internal bool IncompleteTable=>named?.Partial==true;
    internal bool HasNamedReference(string s)=>named?.Referenced(s)==true;
    private string[] languages=[];
    private int selected;
    private string configured="",defaultTable="";
    private readonly HashSet<string> externalCodes=new(StringComparer.OrdinalIgnoreCase);
    internal string Current=>languages.ElementAtOrDefault(selected)??"";
    internal IEnumerable<string> SelectedTableTexts()=>rows.Where(row=>row.Locale==Current).Select(row=>row.Text)
        .Concat(namedRows.Where(row=>row.Locale==Current).Select(row=>row.Text)).Distinct(StringComparer.Ordinal);
    internal IReadOnlyList<string> Languages=>languages;
    internal bool Enabled=>languages.Length>0;
    internal HashSet<string> Registered {get;}=new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> TableFiles {get;}=new(StringComparer.OrdinalIgnoreCase);
    internal static bool Wrapped(string source)=>source.Contains('[')&&source.Contains("END",StringComparison.OrdinalIgnoreCase)&&Wrapper.IsMatch(source);

    private static JsonElement[] Parameters(string registry,out JsonElement tablePlugin,out JsonElement namedPlugin)
    {
        tablePlugin=default;
        namedPlugin=default;
        var assignment=Regex.Match(registry,@"\$plugins\s*=\s*(?=\[)");
        if(!assignment.Success)return [];
        var reader=new Utf8JsonReader(Encoding.UTF8.GetBytes(registry[(assignment.Index+assignment.Length)..]),new JsonReaderOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
        using var doc=JsonDocument.ParseValue(ref reader);
        var enabledPlugins=doc.RootElement.EnumerateArray().Where(p=>p.ValueKind==JsonValueKind.Object&&p.TryGetProperty("status",out var enabled)&&enabled.ValueKind==JsonValueKind.True&&p.TryGetProperty("parameters",out var root)&&root.ValueKind==JsonValueKind.Object)
            .ToArray();
        foreach(var plugin in enabledPlugins)
            if(plugin.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String&&
                name.GetString()!.Split('/').Last().Equals("DisplayI18NTexts",StringComparison.OrdinalIgnoreCase))
                tablePlugin=plugin.GetProperty("parameters").Clone();
        var dictionaries=enabledPlugins.Where(p=>p.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String&&
            Regex.IsMatch(name.GetString()!.Split('/').Last(),@"\A(?:DKTools_Localization|Iavra(?:_MZ)?[ _-]Localization(?:_byNeomaStudio)?)\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).ToArray();
        if(dictionaries.Length==1)namedPlugin=dictionaries[0].Clone();
        return enabledPlugins.Select(p=>p.GetProperty("parameters").Clone()).ToArray();
    }
    private static string[] LanguageList(JsonElement[] plugins)
    {
        foreach(var parameters in plugins)
        {
            foreach(var field in parameters.EnumerateObject())
            {
                if(!Regex.IsMatch(field.Name,@"lang|lingu|locale",RegexOptions.IgnoreCase))continue;
                var val=field.Value.ToString().Trim();if(!val.StartsWith('['))continue;
                try
                {
                    using var opts=JsonDocument.Parse(val);
                    string[] locales=opts.RootElement.EnumerateArray().Select(o=>o.ValueKind==JsonValueKind.String?GameNativeLocalization.Locale(o.GetString()!):"").ToArray();
                    if(locales.Length is >=2 and <=64&&locales.All(l=>l!=""&&l!="und-declared")&&locales.Distinct().Count()==locales.Length)return locales;
                }
                catch(JsonException){}
            }
        }
        return [];
    }
    internal static RpgLocalizedText Open(string registry,IEnumerable<string> files,Func<string,string> read,string? root,string preferred,CancellationToken cancel)
    {
        var plugins=Parameters(registry,out var tablePlugin,out var namedPlugin);
        var result=new RpgLocalizedText{languages=LanguageList(plugins)};
        var registered=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void FileNames(JsonElement node,string field,int depth)
        {
            if(depth>12)return;
            if(node.ValueKind==JsonValueKind.Array){foreach(var x in node.EnumerateArray())FileNames(x,field,depth+1);return;}
            if(node.ValueKind==JsonValueKind.Object){foreach(var f in node.EnumerateObject())FileNames(f.Value,f.Name,depth+1);return;}
            if(node.ValueKind!=JsonValueKind.String)return;
            string value=node.GetString()!.Trim();
            if(value.StartsWith('[')||value.StartsWith('{'))
            {
                try{using var nested=JsonDocument.Parse(value);FileNames(nested.RootElement,field,depth+1);}catch(JsonException){}
            }
            else if(Regex.IsMatch(field,@"(?:json|data|text|message|database).*file|file.*(?:json|data|text|message|name)",RegexOptions.IgnoreCase)
                &&value.Length is >0 and <240&&!value.Contains("..",StringComparison.Ordinal))
                registered.Add(Path.GetFileNameWithoutExtension(value));
        }
        foreach(var param in plugins)FileNames(param,"",0);
        result.Registered.UnionWith(registered);
        if(tablePlugin.ValueKind==JsonValueKind.Object&&tablePlugin.TryGetProperty("supportedLanguages",out var declared)
            &&declared.ValueKind==JsonValueKind.String)
        {
            string[] paths=files.Where(p=>Path.GetFileName(p).Equals("I18NTexts.json",StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(paths.Length==1)
            {
                result.indexed=RpgI18nTable.Load(declared.GetString()!,read(paths[0]),cancel);
                if(result.indexed!=null)
                {
                    result.languages=result.indexed.Locales;
                    result.TableFiles.Add(Path.GetFileName(paths[0]));
                }
            }
        }
        if(result.indexed==null&&namedPlugin.ValueKind==JsonValueKind.Object)
        {
            result.named=RpgNamedLocales.Open(namedPlugin,files,read,root,cancel);
            if(result.named!=null)
            {
                result.languages=result.named.Locales;
                result.TableFiles.UnionWith(result.named.Tables);
                result.namedRows=result.named.DisplayRows(cancel).ToArray();
            }
        }
        if(!result.Enabled)return result;
        int index=Array.IndexOf(result.languages,preferred);
        int saved=SavedIndex(root,result.languages,result.named!=null);
        foreach(var parameters in plugins.Where(p=>LanguageList([p]).SequenceEqual(result.languages)))
        {
            var forced=parameters.EnumerateObject().Where(f=>Regex.IsMatch(f.Name,@"(?:force|fixed).*(?:lang|locale)|(?:lang|locale).*(?:force|fixed)",RegexOptions.IgnoreCase)).ToArray();
            string? fixedValue=forced.Where(f=>!Regex.IsMatch(f.Name,@"var",RegexOptions.IgnoreCase)).Select(f=>f.Value.ToString()).FirstOrDefault();
            if(!int.TryParse(fixedValue,out int code)||code<0)continue;
            bool fromVariable=forced.Any(f=>Regex.IsMatch(f.Name,@"var",RegexOptions.IgnoreCase)&&int.TryParse(f.Value.ToString(),out int varId)&&varId>0);
            saved=!fromVariable&&code<result.languages.Length?code:-1;
        }
        result.selected=index>=0?index:saved>=0?saved:result.named!=null?Array.IndexOf(result.languages,result.named.First):0;
        if(saved>=0&&saved==result.selected)result.configured=result.languages[saved];
        // DisplayI18NTexts uses supportedLanguages[0] on first launch.
        // Never infer a default from a corrupt or unreadable saved index.
        else if((result.indexed!=null||result.named!=null) && preferred.Length==0 && saved<0 &&
            (root==null || !new[]{"config.rmmzsave","config.json","config.rpgsave","locale.rmmzsave"}.Any(name=>File.Exists(Path.Combine(root,"save",name)))))
            result.defaultTable=result.Current;
        if(result.named!=null)return result;
        var groups=files.Select(p=>(path:p,match:IndexedFile.Match(Path.GetFileName(p)))).Where(p=>p.match.Success).GroupBy(p=>p.match.Groups["family"].Value,StringComparer.OrdinalIgnoreCase);
        foreach(var group in groups)
        {
            // Require a corresponding locale family declared in the active registry.
            var members=group.Where(m=>int.Parse(m.match.Groups["index"].Value)<result.languages.Length).ToArray();
            if(members.Length<2||!members.All(m=>registered.Contains(Path.GetFileNameWithoutExtension(m.path))))continue;
            foreach(var (path,m) in members)
            {
                cancel.ThrowIfCancellationRequested();
                using var data=JsonDocument.Parse(read(path));
                string locale=result.languages[int.Parse(m.Groups["index"].Value)];
                var file=Path.GetFileName(path);
                result.TableFiles.Add(file);
                result.AddRows(data.RootElement,"",locale,file,cancel);
            }
        }
        return result;
    }
    private static int SavedIndex(string? root,string[] available,bool named)
    {
        if(root is null)return -1;
        foreach(var name in named?new[]{"locale.rmmzsave","config.rmmzsave","config.json"}:new[]{"config.rmmzsave","config.json"})
        {
            var path=Path.Combine(root,"save",name);if(!File.Exists(path)||new FileInfo(path).Length>1048576)continue;
            try
            {
                AppDataPaths.RejectReparsePoints(path);
                byte[] bytes=File.ReadAllBytes(path);
                if(name.EndsWith(".rmmzsave",StringComparison.Ordinal))
                {
                    // MZ's desktop StorageManager writes pako's binary string through a UTF-8
                    // text file. Some versions write the same zlib bytes directly.
                    try{bytes=Inflate(bytes);}
                    catch(InvalidDataException)
                    {
                        string binary=new UTF8Encoding(false,true).GetString(bytes);
                        if(binary.Any(c=>c>255))continue;
                        bytes=Inflate(Encoding.Latin1.GetBytes(binary));
                    }
                }
                using var doc=JsonDocument.Parse(bytes);
                if(named)
                {
                    var lang=doc.RootElement;
                    if(lang.ValueKind==JsonValueKind.Object&&!lang.TryGetProperty("language",out lang)&&!doc.RootElement.TryGetProperty("locale",out lang))continue;
                    if(lang.ValueKind==JsonValueKind.String)
                    {
                        string stem=lang.GetString()!;
                        int found=Array.IndexOf(available,UnityTextResourceLanguageSelection.Locale(stem)??GameNativeLocalization.Locale(stem));
                        if(found>=0)return found;
                    }
                    continue;
                }
                foreach(var f in doc.RootElement.EnumerateObject())
                    if(Regex.IsMatch(f.Name,@"lang|lingu|locale",RegexOptions.IgnoreCase)&&int.TryParse(f.Value.ToString(),out int n)&&n>=0&&n<available.Length)return n;
            }
            catch(Exception e)when(e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException){}
        }
        return -1;
    }
    private static byte[] Inflate(byte[] compressed)
    {
        using var stream=new ZLibStream(new MemoryStream(compressed,false),CompressionMode.Decompress);
        byte[] buffer=new byte[262145];int n=stream.ReadAtLeast(buffer,buffer.Length,false);
        if(n>=buffer.Length)throw new InvalidDataException("语言设置超过读取上限。");
        return buffer[..n];
    }
    private void AddRows(JsonElement value,string path,string locale,string file,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(value.ValueKind==JsonValueKind.Object)
        {
            foreach(var f in value.EnumerateObject())AddRows(f.Value,path.Length==0?f.Name:path+"/"+f.Name,locale,file,token);
            return;
        }
        if(value.ValueKind==JsonValueKind.Array)
        {
            int i=0;foreach(var child in value.EnumerateArray())AddRows(child,path+"/"+i++,locale,file,token);
            return;
        }
        if(value.ValueKind!=JsonValueKind.String||path.Length==0)return;
        string text=value.GetString()!;
        if(!RpgTextCatalog.IsText(text)||Regex.IsMatch(path,@"(?:^|/)(?:note|script|formula|filename|image|file|path|battlerName|characterName|faceName|animation\dName)(?:/|$)",RegexOptions.IgnoreCase))return;
        rows.Add((file,path,locale,Boundary(Rendered(text))));
        if(!byLocale.TryGetValue(locale,out var items))byLocale[locale]=items=new(StringComparer.Ordinal);
        if(items.TryGetValue(path,out var old)&&old!=text)ambiguous.Add((locale,path));
        else items[path]=text;
    }
    // External table strings encode newlines. The MV/MZ localization renderer
    // consumes the first escaped newline, then its regular escape parser runs.
    private static string Rendered(string text)
    {
        int at=text.IndexOf("\\n",StringComparison.Ordinal);
        return at<0?text:text[..at]+"\n"+text[(at+2)..];
    }
    internal static string Boundary(string text)
    {
        string value=text.Replace("\r\n","\n",StringComparison.Ordinal).TrimEnd('\n','\r');
        while(value.EndsWith("\\n",StringComparison.Ordinal))value=value[..^2].TrimEnd('\r','\n');
        return value;
    }
    internal void ObserveWrappers(IEnumerable<string> sources)
    {
        foreach(string text in sources.Where(Wrapped))
            foreach(Match m in Wrapper.Matches(text))
                if(byLocale.Values.Any(table=>table.ContainsKey(m.Groups["id"].Value)))
                    externalCodes.Add(m.Groups["code"].Value);
    }
    internal bool HasDataWrapper(string source)
    {
        if(!Enabled||!Wrapped(source))return false;
        var rows=Wrapper.Matches(source);
        return rows.Any(m=>externalCodes.Contains(m.Groups["code"].Value))||
            rows.Count>1&&rows.All(m=>int.TryParse(m.Groups["id"].Value,out _))&&rows.Any(m=>m.Groups["id"].Value=="0");
    }
    internal static RpgLocalizedText? ForGame(string exe)
    {
        try
        {
            if(RpgMakerDataAdapter.Detect(exe) is {} install)
            {
                string registry=Path.Combine(install.DataRoot,"js","plugins.js");
                if(!File.Exists(registry)||new FileInfo(registry).Length>8*1024*1024)return null;
                var files=Directory.EnumerateFiles(Path.Combine(install.DataRoot,"data"),"*.json").Where(p=>new FileInfo(p).Length<=32*1024*1024);
                return Open(File.ReadAllText(registry),files,File.ReadAllText,install.DataRoot,"",default);
            }
            if(WebGameAdapter.Detect(exe) is not {Engine:"RPG Maker MV" or "RPG Maker MZ"} game)return null;
            using var archive=new WebGameArchive(game.Archive);
            string prefix=game.Prefix+"data/",js=game.Prefix+"js/plugins.js";
            if(!archive.Contains(js)||archive.Size(js)>8*1024*1024)return null;
            var paths=archive.Names.Where(n=>n.StartsWith(prefix,archive.PathComparison)&&n.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&!n[prefix.Length..].Contains('/')&&archive.Size(n)<=32*1024*1024);
            return Open(archive.Text(js,8*1024*1024),paths,p=>archive.Text(p,32*1024*1024),null,"",default);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){return null;}
    }
    internal string Resolve(string source,string locale)=>Resolve(source,locale,out _);

    private string Resolve(string source,string locale,out bool localized)
    {
        localized=false;
        if(!HasDataWrapper(source))return source;
        bool allResolved=true;
        int index=Array.IndexOf(languages,locale);
        var matches=Wrapper.Matches(source);
        var inline=matches.Where(m=>int.TryParse(m.Groups["id"].Value,out _)).GroupBy(m=>m.Groups["code"].Value,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Any(m=>m.Groups["id"].Value=="0")&&g.Select(m=>m.Groups["id"].Value).Distinct().Skip(1).Any()).ToDictionary(g=>g.Key,g=>g.Any(m=>m.Groups["id"].Value==index.ToString())?index:0,StringComparer.OrdinalIgnoreCase);
        string resolved=Wrapper.Replace(source,m=>{
            string id=m.Groups["id"].Value,body=m.Groups["body"].Value;
            if(inline.TryGetValue(m.Groups["code"].Value,out int selectedIndex))
            {
                if(selectedIndex!=index)allResolved=false;
                return id==selectedIndex.ToString()?body:"";
            }
            if(!externalCodes.Contains(m.Groups["code"].Value)){allResolved=false;return m.Value;}
            if(!ambiguous.Contains((locale,id))&&byLocale.TryGetValue(locale,out var entries)&&entries.TryGetValue(id,out var text))return Rendered(text);
            allResolved=false;
            return body;
        });
        localized=allResolved;
        return Boundary(inline.Count>0?resolved.TrimStart('\n'):resolved);
    }
    internal static IEnumerable<(string Source,string Target)> LegacyPairs(string raw,string translated)
    {
        var a=Wrapper.Matches(raw);if(a.Count==0)yield break;
        var b=Wrapper.Matches(translated);
        if(a.Count!=b.Count||!a.Select(m=>(m.Groups["code"].Value,m.Groups["id"].Value)).SequenceEqual(b.Select(m=>(m.Groups["code"].Value,m.Groups["id"].Value))))yield break;
        if(a.Count>1&&a.All(m=>m.Groups["code"].Value==a[0].Groups["code"].Value&&int.TryParse(m.Groups["id"].Value,out _))&&a.Any(m=>m.Groups["id"].Value=="0"))
        {
            // Keep surrounding punctuation and text in each alternative.
            foreach(Match item in a)
            {
                var id=item.Groups["id"].Value;
                string Branch(string text)=>Boundary(Wrapper.Replace(text,m=>m.Groups["id"].Value==id?m.Groups["body"].Value:"").TrimStart('\n'));
                yield return (Branch(raw),Branch(translated));
            }
            yield break;
        }
        string Body(string text)=>Boundary(Wrapper.Replace(text,m=>Rendered(m.Groups["body"].Value)));
        if(Body(translated).Length>0)yield return (Body(raw),Body(translated));
    }
    internal RpgTextCatalogResult Apply(RpgTextCatalogResult raw,int limit)
    {
        if(!Enabled)return raw;
        ObserveWrappers(raw.Texts);
        var currentView=new Dictionary<string,(string Text,bool Localized)>(StringComparer.Ordinal);
        var branches=new HashSet<CatalogLanguageBranch>(raw.LanguageBranches);var native=new List<NativeTableEntry>(raw.NativeTableEntries);
        var selectedTexts=new HashSet<string>(StringComparer.Ordinal);
        // Only expand referenced display strings. A command may contain multiple
        // table references, punctuation, game control codes and real newlines.
        if(indexed!=null||named!=null)
        {
            foreach(string source in raw.Texts.Where(s=>indexed!=null?RpgI18nTable.Referenced(s):HasNamedReference(s)))
            {
                currentView[source]=("",false);
                foreach(string locale in languages)
                {
                    string? display=indexed!=null?indexed.Expand(source,locale):named!.Expand(source,locale);
                    if(display==null)continue;
                    branches.Add(new(display,source,locale));
                    if(locale!=Current)continue;
                    currentView[source]=(display,true);
                    selectedTexts.Add(display);
                }
            }
        }
        foreach(var s in raw.Texts.Where(s=>!currentView.ContainsKey(s)&&HasDataWrapper(s)).ToArray())foreach(string lang in languages)
        {
            string display=Resolve(s,lang,out bool localized);
            if(lang==Current)currentView[s]=(display,localized);
            // A missing or ambiguous translation renders the author's default. It can still be
            // used on screen, but it is not evidence of a row in the selected language pack.
            if(!localized)continue;
            branches.Add(new(display,s,lang));
            if(lang==Current)selectedTexts.Add(display);
        }
        var origins=raw.Origins.Select(o=>currentView.TryGetValue(o.Text,out var row)?
            o with{Text=row.Text,Language=row.Localized?Current:""}:o).Where(o=>o.Text.Length>0).ToList();
        var texts=raw.Texts.Select(s=>currentView.TryGetValue(s,out var row)?row.Text:s)
            .Where(s=>!string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.Ordinal);
        foreach(var r in rows)
        {
            string family=IndexedFile.Match(r.File).Groups["family"].Value,key=family+"/"+r.Key;
            branches.Add(new(r.Text,key,r.Locale));native.Add(new(r.Locale,key,r.Text));
            if(r.Locale!=Current)continue;
            selectedTexts.Add(r.Text);
            if(texts.Count>=limit&&!texts.Contains(r.Text))continue;
            texts.Add(r.Text);origins.Add(new(r.Text,r.File,r.Key,"","rpg-language-table",Language:r.Locale));
        }
        foreach(var row in namedRows)
        {
            string key="dictionary/"+row.Key;
            branches.Add(new(row.Text,key,row.Locale));native.Add(new(row.Locale,key,row.Text));
            if(row.Locale!=Current||texts.Count>=limit&&!texts.Contains(row.Text))continue;
            texts.Add(row.Text);selectedTexts.Add(row.Text);
            origins.Add(new(row.Text,row.File,row.Key,row.Hash,"rpg-language-table","json-unicode",Language:row.Locale));
        }
        var trusted=(raw.TrustedSourceTexts??new HashSet<string>()).Where(s=>!currentView.ContainsKey(s)).Concat(selectedTexts).ToHashSet(StringComparer.Ordinal);
        var ordinary=(raw.UnlocalizedSourceTexts??new HashSet<string>()).Where(s=>!currentView.ContainsKey(s)).ToHashSet(StringComparer.Ordinal);
        var priority=raw.PrioritySourceTexts?.Select(s=>currentView.TryGetValue(s,out var row)?row.Text:s).Where(texts.Contains).ToHashSet(StringComparer.Ordinal);
        return raw with{Texts=texts.ToArray(),PrioritySourceTexts=priority,AvailableLanguages=raw.AvailableLanguages.Concat(languages).Distinct().ToArray(),SelectedLanguage=Current,ConfiguredSourceLocale=configured,DefaultTableLocale=defaultTable,
            TrustedSourceTexts=trusted,UnlocalizedSourceTexts=ordinary,LanguageBranches=branches.ToArray(),NativeTableEntries=native.ToArray(),Origins=origins.Distinct().ToArray()};
    }
}
