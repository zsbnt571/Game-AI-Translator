using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class UnrealPreparationCatalog
{
    internal static RpgTextCatalogResult Read(string exe,CancellationToken token,string locale="",string[]? selected=null)
    {
        var engine=UnrealGameAdapter.Detect(exe)??throw new IOException("未识别到可读取的虚幻引擎版本。");
        UnrealGameAdapter.PrepareCatalog(exe,engine,token);token.ThrowIfCancellationRequested();
        string file=Path.Combine(UnrealGameAdapter.Storage(exe),"catalog.json");
        if(new FileInfo(file).Length>32*1024*1024)throw new InvalidDataException("虚幻文本目录超过限制。");
        using var document=JsonDocument.Parse(File.ReadAllText(file));
        return ForLocales(document.RootElement,engine.Version,token,locale,selected??[]);
    }

    internal static RpgTextCatalogResult ForLocales(JsonElement data,string version,CancellationToken token,string active,string[] selected)
    {
        string[] locales=selected.Prepend(active).Where(s=>s.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(locales.Length<=1)return Parse(data,version,token,locales.FirstOrDefault()??"");
        var catalogs=locales.Select(locale=>Parse(data,version,token,locale)).ToArray();
        return Merge(catalogs);
    }

    private static RpgTextCatalogResult Merge(RpgTextCatalogResult[] catalogs)
    {
        var texts=catalogs.SelectMany(c=>c.Texts).Distinct(StringComparer.Ordinal).ToArray();
        var eligible=catalogs.SelectMany(c=>c.UnlocalizedSourceTexts??new HashSet<string>()).ToHashSet(StringComparer.Ordinal);
        var origins=catalogs.SelectMany(c=>c.Origins).Distinct().Take(100001).ToArray();
        return catalogs[0] with { Texts=texts,Origins=origins.Take(100000).ToArray(),
            OriginsTruncated=origins.Length>100000 || catalogs.Any(c=>c.OriginsTruncated),
            UnlocalizedSourceTexts=eligible,SkippedSourceTexts=texts.Except(eligible).ToHashSet(StringComparer.Ordinal) };
    }
    internal static RpgTextCatalogResult Parse(JsonElement data,string version,CancellationToken token=default,string locale="")
    {
        var catalog=ParseCore(data,version,token,locale);
        if(locale.Length!=0)return catalog;
        var inferred=InferSourceLocale(data,token);
        if(inferred.Length==0)return catalog;
        // Preserve the native index and exact cache keys even when a different localized spelling is available.
        return Merge([catalog,ParseCore(data,version,token,inferred)]);
    }

    internal static string InferSourceLocale(JsonElement data,CancellationToken token=default)
    {
        var packs=LocaleFiles(data).Values.SelectMany(g=>g.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(packs.Length==1)return packs[0];
        if(packs.Length==0||!data.TryGetProperty("entries",out var rows)||rows.ValueKind!=JsonValueKind.Array)return "";
        var asset=new HashSet<string>(StringComparer.Ordinal);
        var executable=new HashSet<string>(StringComparer.Ordinal);
        var paired=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("origins",out var origins)||origins.ValueKind!=JsonValueKind.Array)continue;
            string text=String(row,"source");
            if(text.Length is <2 or >6000)continue;
            var kinds=origins.EnumerateArray().Where(o=>o.ValueKind==JsonValueKind.Object).Select(o=>String(o,"kind")).ToHashSet();
            if(kinds.Contains("serialized-ftext")||kinds.Contains("blueprint-candidate"))
                (kinds.Contains("native-locres")?paired:asset).Add(text);
            else if(kinds.Contains("native-candidate")&&!kinds.Contains("native-locres"))executable.Add(text);
        }
        foreach(var samples in new[]{asset,executable,paired})
        {
            var votes=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach(var text in samples)
            {
                token.ThrowIfCancellationRequested();
                var found=TranslationLanguagePolicy.Languages(text).Where(l=>l is not ("han" or "latin" or "und")).ToArray();
                if(found.Length==1)votes[found[0]]=votes.GetValueOrDefault(found[0])+1;
            }
            var ordered=votes.OrderByDescending(v=>v.Value).ToArray();
            if(ordered.Length==0||ordered[0].Value<3)continue;
            var first=ordered[0];
            if(first.Value*3<votes.Values.Sum()*2)return "";
            var exact=packs.FirstOrDefault(l=>l.Equals(first.Key,StringComparison.OrdinalIgnoreCase));
            if(exact!=null)return exact;
            var regions=packs.Where(l=>l.Split('-')[0].Equals(first.Key,StringComparison.OrdinalIgnoreCase)).ToArray();
            return regions.Length==1?regions[0]:"";
        }
        return "";
    }

    private static RpgTextCatalogResult ParseCore(JsonElement data,string version,CancellationToken token,string locale)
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
            bool localizedDisplay=false,matchedLocale=false;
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
                    matchedLocale=true;localizedDisplay=display!=source;
                    if(localizedDisplay || !String(row,"culture").Equals(pack.Locale,StringComparison.OrdinalIgnoreCase))selectedOrigin=new(display,pack.File,ns+" / "+key,pack.Hash,"unreal-localized-locres",
                        Container:"Unreal "+version,Language:pack.Locale,Context:JsonSerializer.Serialize(new{ns,key,sourceHash=String(place,"sourceHash"),cultureEvidence="matched-locres"}));
                    source=display;break;
                }
            }
            // Preserve source locations and cached translations even while bulk preparation awaits a language choice.
            bool eligiblePack=matchedLocale || !IsUnselectedTranslation(row,expected,source);
            texts.Add(source);
            if(selectedOrigin is not null)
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
                // A localized literal in a hashed asset can be translated ahead of time.
                // Keep its candidate provenance: only the visible widget can authorize a write.
                bool label=kind=="blueprint-candidate" && provenance=="blueprintLocalizedCandidate" &&
                    hash.Length==64 && (file.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".umap",StringComparison.OrdinalIgnoreCase)) && source.Length<=240 &&
                    source.Any(char.IsLetter) && !source.Any(char.IsControl) &&
                    source.IndexOfAny(['<','>','{','}','/','\\','_','='])<0;
                if(eligiblePack && (label || kind is "native-locres" or "serialized-ftext"))preparable.Add(source);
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
        if(deferred is >0 and <=100000 && data.TryGetProperty("dialogueSources",out var dialogueRows) &&
            dialogueRows.ValueKind==JsonValueKind.Array && dialogueRows.GetArrayLength()<=20000)
        {
            var visible=displayRows.EnumerateArray().Where(t=>t.ValueKind==JsonValueKind.String)
                .Select(t=>t.GetString()!).ToHashSet(StringComparer.Ordinal);
            foreach(var item in dialogueRows.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if(item.ValueKind!=JsonValueKind.Object||origins.Count>=100000)continue;
                string text=String(item,"text"),file=String(item,"file"),hash=String(item,"hash");
                if(text.Length is <12 or >1200||!text.Any(char.IsLetter)||text.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t'))||
                   text.IndexOfAny(['_','=','{','}','%','@','$','|','[',']','<','>','/','\\'])>=0||
                   file.Length is 0 or >1024||file.Any(char.IsControl)||file.Contains("..")||
                   !(file.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase)||file.EndsWith(".uexp",StringComparison.OrdinalIgnoreCase))||
                   hash.Length!=64||!hash.All(Uri.IsHexDigit)||!item.TryGetProperty("index",out var pos)||
                   pos.ValueKind!=JsonValueKind.Number||!pos.TryGetInt32(out int index)||index<1||
                   texts.Contains(text)||!visible.Remove(text))continue;
                origins.Add(new(text,file,"FString #"+index,hash,"unreal-dialogue-candidate",Container:"Unreal "+version));
                texts.Add(text);preparable.Add(text);deferred--;
            }
        }
        if(deferred>0)issues.Add(new(CatalogIssueKind.Incomplete,"Unreal "+version,"另有显示候选文本需在游戏中确认身份，本次不整批预译。"));
        if(texts.Count==0)issues.Add(new(CatalogIssueKind.Incomplete,"Unreal "+version,"尚未读到带定位身份的原文，不代表游戏没有可翻译文字。"));
        // Keep diagnostic candidates searchable without submitting executable strings or unknown origins to the provider.
        var sources=texts.ToArray();bool completed=issues.Count==0;
        bool limited=origins.Count>=100000||data.TryGetProperty("originsTruncated",out var trunc)&&trunc.ValueKind==JsonValueKind.True;
        var dialogue=new StaticDialogueContexts();
        if(!limited&&data.TryGetProperty("speakerSources",out var hints)&&hints.ValueKind==JsonValueKind.Array&&hints.GetArrayLength()<=5000)
        {
            var places=origins.Where(o=>o.Kind=="unreal-serialized-ftext"&&o.ContentHash.Length==64)
                .ToLookup(o=>o.Text,StringComparer.Ordinal);
            foreach(var hint in hints.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if(hint.ValueKind!=JsonValueKind.Object)continue;
                string file=String(hint,"file"),hash=String(hint,"hash"),text=String(hint,"text"),
                    actor=String(hint,"actor"),name=String(hint,"name");
                if(!preparable.Contains(text)||text.Length>600||string.IsNullOrWhiteSpace(actor)||string.IsNullOrWhiteSpace(name)||
                    actor.Length>128||name.Length>120||actor.Any(char.IsControl)||name.Any(char.IsControl)||
                    actor.Equals("None",StringComparison.OrdinalIgnoreCase)||file.Length>1024||file.Any(char.IsControl)||
                    !file.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase)||hash.Length!=64||!hash.All(Uri.IsHexDigit))continue;
                var found=places[text].Take(2).ToArray();
                if(found.Length!=1||!(found[0].File==file&&found[0].ContentHash==hash||
                    found[0].File==file[..^7]+".uexp"))continue;
                dialogue.IsolatedCharacter(text,"unreal:"+GameCharacterBinding.Hash(file+"\0"+actor),name);
            }
        }
        return new(sources,Count("scanned"),issues.Select(i=>i.Reason).ToArray()){
            Origins=origins.ToArray(),OriginsTruncated=limited,CharacterBindings=dialogue.FinishCharacters(origins,limited,preparable),UnlocalizedSourceTexts=preparable,SkippedSourceTexts=texts.Except(preparable).ToHashSet(StringComparer.Ordinal),ReadCompleted=completed,Report=new(completed,issues.ToArray())};
    }
    // LocRes stores a CRC of the authored FString alongside each localized
    // value. An unchanged author literal can legitimately occur in any pack.
    private static bool IsUnselectedTranslation(JsonElement row,string expected,string source)
    {
        string culture=String(row,"culture").Replace('_','-');
        if(row.TryGetProperty("origins",out var origins) && origins.ValueKind==JsonValueKind.Array)
        {
            var resources=origins.EnumerateArray().Where(o=>o.ValueKind==JsonValueKind.Object && String(o,"kind")=="native-locres").ToArray();
            if(resources.Length==0 || culture.Length==0 || culture.Equals(expected,StringComparison.OrdinalIgnoreCase)
                || expected.StartsWith(culture+"-",StringComparison.OrdinalIgnoreCase))return false;
            // A different display for the same identity proves the pack's authored
            // text is language-specific, even when it matches the source CRC.
            if(row.TryGetProperty("localized",out var variants) && variants.ValueKind==JsonValueKind.Object &&
                variants.EnumerateObject().Any(v=>v.Value.ValueKind==JsonValueKind.String && v.Value.GetString()!=source))return true;
            uint crc=uint.MaxValue;
            foreach(char unit in source)
            {
                uint value=unit;
                for(int i=0;i<4;i++,value>>=8)
                {
                    crc^=value&255;
                    for(int bit=0;bit<8;bit++)crc=(crc>>1)^((crc&1)==0?0:0xedb88320u);
                }
            }
            string authored=(~crc).ToString("X8");
            return !resources.Any(o=>String(o,"sourceHash").Equals(authored,StringComparison.OrdinalIgnoreCase));
        }
        return false;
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
        string requested=locale;
        while(locale.Length>0)
        {
            if(group.TryGetValue(locale,out var pack))return pack;
            int cut=locale.LastIndexOf('-');if(cut<0)break;locale=locale[..cut];
        }
        // Never silently switch territories or Chinese scripts. Only
        // broaden a parent language that did not name a specific region.
        if(requested.Length is not (2 or 3)||requested.Equals("zh",StringComparison.OrdinalIgnoreCase))return null;
        var children=group.Values.Where(p=>p.Locale.StartsWith(requested+"-",StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return children.Length==1?children[0]:null;
    }
    internal static string PreferredLocale(string exe,ApiSettings settings)
    {
        var selected=TranslationLanguagePolicy.Selected(settings);
        if(settings.CatalogLanguageHint.Length>0)return settings.CatalogLanguageHint;
        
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
        var observed=new GameSourceLanguageTracker(exe).Locale;
        return observed.Length>0?observed:selected.Length==1?selected[0]:"";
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
