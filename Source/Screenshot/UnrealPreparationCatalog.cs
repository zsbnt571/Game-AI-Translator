using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class UnrealPreparationCatalog
{
    internal static RpgTextCatalogResult Read(string exe,CancellationToken token,string locale="")
    {
        var engine=UnrealGameAdapter.Detect(exe)??throw new IOException("未识别到可读取的虚幻引擎版本。");
        UnrealGameAdapter.PrepareCatalog(exe,engine,token);token.ThrowIfCancellationRequested();
        string file=Path.Combine(UnrealGameAdapter.Storage(exe),"catalog.json");
        if(new FileInfo(file).Length>32*1024*1024)throw new InvalidDataException("虚幻文本目录超过限制。");
        using var document=JsonDocument.Parse(File.ReadAllText(file));
        return Parse(document.RootElement,engine.Version,token,locale);
    }
    internal static RpgTextCatalogResult Parse(JsonElement data,string version,CancellationToken token=default,string locale="")
    {
        if(data.ValueKind!=JsonValueKind.Object||!data.TryGetProperty("protocol",out var protocol)||!protocol.TryGetInt32(out int value)||value!=76
            ||!data.TryGetProperty("entries",out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>100000)
            throw new InvalidDataException("虚幻文本目录格式不匹配。");
        var texts=new HashSet<string>(StringComparer.Ordinal);
        var preparable=new HashSet<string>(StringComparer.Ordinal);
        var origins=new List<CatalogTextOrigin>();var issues=new List<CatalogReadIssue>();
        var packs=LocaleFiles(data);var expected=locale.Trim().Replace('_','-');
        int Count(string name)=>data.TryGetProperty(name,out var field)&&field.TryGetInt32(out int count)?Math.Max(0,count):0;
        int invalid=0;
        foreach(var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if(row.ValueKind!=JsonValueKind.Object){invalid++;continue;}
            string source=String(row,"source"),ns=String(row,"ns"),key=String(row,"key");
            if(key.Length is 0 or >1024||ns.Length>1024||source.Length is 0 or >6000||source.Contains('\0')||ns.Contains('\0')||key.Contains('\0')){invalid++;continue;}
            bool localizedDisplay=false;
            CatalogTextOrigin? selectedOrigin=null;
            if(expected.Length>0 && String(row,"provenance").Length==0 && row.TryGetProperty("localized",out var translations)
                && translations.ValueKind==JsonValueKind.Object && row.TryGetProperty("origins",out var places) && places.ValueKind==JsonValueKind.Array)
            {
                foreach(var place in places.EnumerateArray().Take(32))
                {
                    if(place.ValueKind!=JsonValueKind.Object || String(place,"kind")!="native-locres" || !packs.TryGetValue(String(place,"file"),out var group))continue;
                    var pack=Match(group,expected);
                    if(pack is null || !translations.TryGetProperty(pack.Locale,out var field) || field.ValueKind!=JsonValueKind.String)continue;
                    var display=field.GetString()!;
                    if(display.Length is 0 or >6000 || display.Contains('\0'))continue;
                    localizedDisplay=display!=source;
                    if(localizedDisplay)selectedOrigin=new(display,pack.File,ns+" / "+key,pack.Hash,"unreal-localized-locres",
                        Container:"Unreal "+version,Language:pack.Locale,Context:JsonSerializer.Serialize(new{ns,key,sourceHash=String(place,"sourceHash"),cultureEvidence="matched-locres"}));
                    source=display;break;
                }
            }
            texts.Add(source);
            if(localizedDisplay && selectedOrigin is not null)
            {
                preparable.Add(source);
                if(origins.Count<100000)origins.Add(selectedOrigin);
                continue;
            }
            string provenance=String(row,"provenance");
            string fallback=provenance switch {"blueprintLocalizedCandidate"=>"blueprint-candidate","nativeLocalizedCandidate"=>"native-candidate",_=>"source-unknown"};
            bool located=false;
            if(row.TryGetProperty("origins",out var locations)&&locations.ValueKind==JsonValueKind.Array)
            foreach(var location in locations.EnumerateArray().Take(32))
            {
                if(location.ValueKind!=JsonValueKind.Object)continue;
                string file=String(location,"file"),position=String(location,"location"),kind=String(location,"kind"),hash=String(location,"hash");
                if(file.Length>1024||position.Length>4096||file.Any(char.IsControl)||position.Any(c=>c=='\0'))continue;
                if(kind is not ("blueprint-candidate" or "native-candidate" or "serialized-ftext" or "native-locres"))kind=fallback;
                // Candidate provenance cannot be promoted by an inconsistent optional field.
                if(fallback is "blueprint-candidate" or "native-candidate"&&kind is not ("blueprint-candidate" or "native-candidate"))kind=fallback;
                if(hash.Length!=64||!hash.All(Uri.IsHexDigit))hash="";
                string culture=kind=="native-locres"?String(row,"culture"):"";
                if(culture.Length>32||culture.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'))culture="";
                if(origins.Count>=100000)break;
                origins.Add(new(source,file,position,hash,"unreal-"+kind,Container:"Unreal "+version,Language:culture,
                    Context:JsonSerializer.Serialize(new{ns,key,provenance,sourceHash=String(location,"sourceHash").Length<=16?String(location,"sourceHash"):"",cultureEvidence=culture.Length>0?"native-locmeta":"unknown"})));
                if(kind is "native-locres" or "serialized-ftext")preparable.Add(source);
                located=true;
            }
            if(!located&&origins.Count<100000)origins.Add(new(source,"","","","unreal-"+fallback,Container:"Unreal "+version,
                Context:JsonSerializer.Serialize(new{ns,key,provenance,cultureEvidence="unknown"})));
        }
        if(data.TryGetProperty("optionSources",out var options) && options.ValueKind==JsonValueKind.Array)
        foreach(var option in options.EnumerateArray().Take(5000))
        {
            token.ThrowIfCancellationRequested();
            if(option.ValueKind!=JsonValueKind.Object)continue;
            string text=String(option,"text"),file=String(option,"file"),location=String(option,"location"),hash=String(option,"hash");
            if(text.Length is 0 or >256 || !text.Any(char.IsLetter) || text.Any(char.IsControl) ||
                file.Length is 0 or >1024 || !file.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase) ||
                location.Length is 0 or >1024 || location.Any(char.IsControl) || hash.Length!=64 || !hash.All(Uri.IsHexDigit))continue;
            texts.Add(text);preparable.Add(text);
            if(origins.Count<100000)origins.Add(new(text,file,location,hash,"unreal-umg-option",Container:"Unreal "+version));
        }
        if(Count("skipped")>0||invalid>0)issues.Add(new(CatalogIssueKind.Incomplete,"Unreal "+version,"部分资源或文本身份未能读取，未计入可预译内容。"));
        if(data.TryGetProperty("errors",out var errors)&&errors.ValueKind==JsonValueKind.Array&&errors.GetArrayLength()>0)
            issues.Add(new(CatalogIssueKind.Failed,"Unreal "+version,"提取器报告了资源读取错误，原始目录保留。"));
        int deferred=data.TryGetProperty("displaySources",out var displayRows)&&displayRows.ValueKind==JsonValueKind.Array?displayRows.GetArrayLength():0;
        if(deferred>0)issues.Add(new(CatalogIssueKind.Incomplete,"Unreal "+version,"另有显示候选文本需在游戏中确认身份，本次不整批预译。"));
        if(texts.Count==0)issues.Add(new(CatalogIssueKind.Incomplete,"Unreal "+version,"尚未读到带定位身份的原文，不代表游戏没有可翻译文字。"));
        // Keep diagnostic candidates searchable without submitting executable strings or unknown origins to the provider.
        var sources=texts.ToArray();bool completed=issues.Count==0;
        return new(sources,Count("scanned"),issues.Select(i=>i.Reason).ToArray()){
            Origins=origins.ToArray(),OriginsTruncated=origins.Count>=100000||data.TryGetProperty("originsTruncated",out var truncated)&&truncated.ValueKind==JsonValueKind.True,UnlocalizedSourceTexts=preparable,SkippedSourceTexts=texts.Except(preparable).ToHashSet(StringComparer.Ordinal),ReadCompleted=completed,Report=new(completed,issues.ToArray())};
    }
    private static string String(JsonElement row,string name)=>row.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.String?field.GetString()??"":"";
    private sealed record Pack(string Locale,string File,string Hash);
    private static Dictionary<string,Dictionary<string,Pack>> LocaleFiles(JsonElement data)
    {
        var groups=new Dictionary<string,Dictionary<string,Pack>>(StringComparer.Ordinal);
        if(!data.TryGetProperty("localeFiles",out var files)||files.ValueKind!=JsonValueKind.Array||files.GetArrayLength()>10000)return groups;
        foreach(var row in files.EnumerateArray())
        {
            if(row.ValueKind!=JsonValueKind.Object)continue;
            string native=String(row,"nativeFile"),locale=String(row,"locale"),file=String(row,"file"),hash=String(row,"hash");
            if(locale.Length is 0 or >32 || !locale.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-') || hash.Length!=64 || !hash.All(Uri.IsHexDigit)
                || file.Length>1024 || native.Length>1024 || !file.EndsWith(".locres",StringComparison.OrdinalIgnoreCase) || !native.EndsWith(".locres",StringComparison.OrdinalIgnoreCase))continue;
            if(!groups.TryGetValue(native,out var group))groups[native]=group=new(StringComparer.OrdinalIgnoreCase);
            group.TryAdd(locale,new(locale,file,hash));
        }
        return groups;
    }
    private static Pack? Match(Dictionary<string,Pack> group,string locale)
    {
        while(locale.Length>0)
        {
            if(group.TryGetValue(locale,out var pack))return pack;
            int cut=locale.LastIndexOf('-');if(cut<0)break;locale=locale[..cut];
        }
        return null;
    }
    internal static string PreferredLocale(string exe,ApiSettings settings)
    {
        var selected=TranslationLanguagePolicy.Selected(settings);
        if(settings.CatalogLanguageHint.Length>0)return settings.CatalogLanguageHint;
        if(selected.Length==1)return selected[0];
        string folder=UnrealGameAdapter.Storage(exe);
        try
        {
            string state=Path.Combine(folder,"resource-locale.json"),stamp=Path.Combine(folder,"catalog.json.stamp");
            if(File.Exists(state)&&File.Exists(stamp)&&new FileInfo(state).Length<=4096)
            {
                var saved=JsonSerializer.Deserialize<ResourceLocale>(File.ReadAllText(state));
                if(saved is not null && saved.Stamp==File.ReadAllText(stamp) && SafeLocale(saved.Locale))return saved.Locale;
            }
        }
        catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new GameSourceLanguageTracker(exe).Locale;
    }
    private sealed record ResourceLocale(string Locale,string Stamp);
    private static bool SafeLocale(string? value)=>value is { Length: >0 and <=32 } && value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-');
    internal static void RememberLocale(string exe,string locale)
    {
        if(!SafeLocale(locale))return;
        string folder=UnrealGameAdapter.Storage(exe),stamp=Path.Combine(folder,"catalog.json.stamp");
        try
        {
            if(File.Exists(stamp))TranslationStorage.WriteJson(Path.Combine(folder,"resource-locale.json"),new ResourceLocale(locale,File.ReadAllText(stamp)));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
    }
    internal static string[] AvailableLocales(string exe)
    {
        string file=Path.Combine(UnrealGameAdapter.Storage(exe),"catalog.json");
        if(!File.Exists(file)||new FileInfo(file).Length>32*1024*1024)return [];
        using var doc=JsonDocument.Parse(File.ReadAllBytes(file));
        return LocaleFiles(doc.RootElement).Values.SelectMany(g=>g.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
