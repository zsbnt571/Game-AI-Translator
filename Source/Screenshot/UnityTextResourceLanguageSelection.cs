using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

/// <summary>Selects one source-language view of a structured resource, without rewriting it.</summary>
internal sealed class UnityTextResourceLanguageSelection
{
    // Per scan, bounded and keyed by exact serialized field name. Never cache
    // language values, component contents or parent-dependent display decisions.
    internal readonly Dictionary<string,UnityEmbeddedCatalog.FieldHints> FieldNames=new(StringComparer.Ordinal);
    private readonly SourceLanguageMode sourceLanguage;
    private readonly string preferredLanguage;
    internal UnityTextResourceLanguageSelection(SourceLanguageMode mode,string preferredLanguage="")
    {sourceLanguage=mode==SourceLanguageMode.Mixed?SourceLanguageMode.Auto:mode;this.preferredLanguage=preferredLanguage;}
    private string? Requested=>preferredLanguage.Length>0?preferredLanguage:RequestedLanguage(sourceLanguage);
    private sealed class Family
    {
        internal string? PossibleLocaleFamily;
        internal bool HasLocaleEvidence;
        internal readonly HashSet<string> Original=new(StringComparer.Ordinal);
        // Shared fields can coexist with parallel locale columns in one resource.
        // Keep their provenance so an inferred language does not turn them into
        // an unselected language pack.
        internal readonly HashSet<string> SharedOriginal=new(StringComparer.Ordinal);
        internal readonly Dictionary<string,HashSet<string>> Localized=new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> OriginalLanguages=new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<UInt128> OmittedOriginal=new();
        internal readonly Dictionary<string,HashSet<UInt128>> OmittedLocalized=new(StringComparer.OrdinalIgnoreCase);
    }
    private readonly Dictionary<string,Family> families=new(StringComparer.OrdinalIgnoreCase);
    internal Action<UnityScanCheckpoint182.Event>? Journal {get;set;}
    internal void ResourceMetadata(string family,string? locale,string? possible)
    {
        Journal?.Invoke(new("metadata",[family,locale??"",possible??""]));
        if(locale is null&&possible is null)return;
        if(!families.TryGetValue(family,out var value))families[family]=value=new();
        if(locale is not null)value.HasLocaleEvidence=true;
        if(possible is not null)value.PossibleLocaleFamily=possible;
    }
    // Four bounded pools prevent a foreign pack read first from consuming the
    // English/Japanese/original-source reservation. Manual mode drops other
    // declared languages before retaining their strings.
    private readonly Dictionary<string,long> retainedCharacters=new(StringComparer.Ordinal);
    private readonly HashSet<string> limitedPools=new(StringComparer.Ordinal);
    private readonly HashSet<UInt128> candidateIdentities=new();
    private bool countLimit;
    internal bool LimitReached {get;private set;}
    private readonly HashSet<string> declaredLanguages=new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> AvailableLanguages=>declaredLanguages.Concat(families.Values.Where(f=>f.Original.Count!=0).SelectMany(f=>f.OriginalLanguages))
        .Where(code=>code is not ("" or "und" or "han" or "und-declared"));
    internal string SelectedLanguage {get;private set;}="";
    internal int SkippedByLanguage {get;private set;}
    internal HashSet<string> TrustedSourceTexts {get;}=new(StringComparer.Ordinal);
    internal HashSet<string> UnlocalizedSourceTexts {get;}=new(StringComparer.Ordinal);
    internal HashSet<UInt128> ExcludedSourceIdentities {get;}=new();
    internal Action<string,string,string,string?,NovelChoiceReference>? ObserveChoiceOrigin {get;set;}
    internal Action<string,string,string,string?>? ObserveOrigin {get;set;}
    internal Action<string,UnityFrameworkText.CharacterSource>? ObserveCharacter {get;set;}
    internal Action<string>? ObserveNaninovelSource {get;set;}
    private static readonly Regex DisplayField=new(@"(?:^m_?text$|dialog|speech|subtitle|caption|description|display.?name|localized|localised|(?:^|_)message$|^(?:m_?)?(?:desc|helpText|body|prompt|title|label|text|content|sentence|originalText|sourceText)$)",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex IdentifierField=new(@"^(?:m_)?(?:id|key|guid|path|file|fileName|asset|speakerId|lineId|choiceId|identifier|type|command|locale|language|culture|languageCode|sourceLanguage|originalLanguage|baseLanguage|condition|conditions|script|onClick|callback|eventName|targetId|nextId|expression|variable|variables)$",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex ResourceContext=new(@"dialog|locali[sz]|language|translation|subtitle|story|scenario|conversation|\.(?:ink|yarn)$",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex LocaleToken=new(@"(?<![\p{L}\p{N}])(?:en(?:[-_]us|[-_]gb)?|english|ja(?:[-_]jp)?|jp|japanese|zh(?:(?:[-_](?:hans|hant))(?:[-_](?:[a-z]{2}|[0-9]{3}))?|[-_](?:cn|tw|hk|mo|sg|my))?|chinese|ko(?:[-_]kr)?|korean|es(?:[-_]es)?|spanish|ru(?:[-_]ru)?|russian|fr(?:[-_]fr)?|french|de(?:[-_]de)?|german|pt(?:[-_]br|[-_]pt)?|portuguese)(?![\p{L}\p{N}])",RegexOptions.IgnoreCase|RegexOptions.Compiled);

    internal static bool IsTextField(string name)
    {
        name=name.TrimStart('_');
        return DisplayField.IsMatch(name)||Regex.IsMatch(name,@"^(?:messageText|storyText|narrativeText|randomLines|dialogueLines|textLines|barks|choiceSummary|choiceText|optionText|buttonText|choices|options|responses|replies|lines|paragraphs|textLines|barks)$",RegexOptions.IgnoreCase);
    }
    internal static bool IsIdentifier(string name)=>IdentifierField.IsMatch(name.TrimStart('_'))||Regex.IsMatch(name,@"^_?(?:Tool|Editor)_",RegexOptions.IgnoreCase)||
        DisplayField.IsMatch(name)&&Regex.IsMatch(name,@"(?:ID|IDs|Id|Ids|TID|TIDs|Guid|GUID|Key|Keys|Path|Ref|Reference|[_-](?i:ids?|tids?|keys?|path|guid|ref|reference))$");
    // A display-bearing option may also contain executable event arguments.
    // The option's display permission must not turn those parameters into
    // dialogue. Keep this contextual: ordinary fields called arguments are
    // still eligible outside an explicit event/callback container.
    internal static bool IsActionContainer(string name)=>Regex.IsMatch(name.TrimStart('_'),
        @"^(?:(?:m_)?(?:events?|callbacks?|onClick|onSubmit|onEnter|onExit|onSelect|onSelected)|[A-Za-z_][A-Za-z_0-9]*Events)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool IsActionArguments(string name)=>Regex.IsMatch(name.TrimStart('_'),
        @"^(?:m_)?(?:args|arguments|eventArgs|callbackArgs)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string? Locale(string name)
    {
        string value=name.Trim().Replace('_','-').ToLowerInvariant();
        // Keep this field-name recognizer restricted to known languages. The
        // fuller explicit-metadata parser below must never make id/no fields
        // into language columns merely because they are valid ISO codes.
        if(Regex.IsMatch(value,@"^zh-(?:(?:hans|hant)(?:-(?:[a-z]{2}|[0-9]{3}))?|cn|tw|hk|mo|sg|my)$"))
            return TranslationLanguagePolicy.ChineseTargetScript(value)=="Hant"?"zh-Hant":"zh";
        return value switch
        {
            "简体中文" or "中文（简体）" or "chinesesimplified"=>"zh",
            "繁體中文" or "中文（繁體）" or "chinesetraditional"=>"zh-Hant",
            "日本語"=>"ja","한국어"=>"ko","français"=>"fr","español"=>"es","português"=>"pt","русский"=>"ru",
            "en" or "eng" or "en-us" or "en-gb" or "english"=>"en",
            "ja" or "ja-jp" or "jp" or "japanese"=>"ja",
            "zh" or "zhs" or "schinese" or "zh-cn" or "zh-hans" or "chinese"=>"zh",
            "zh-tw" or "zht" or "tchinese" or "zh-hant"=>"zh-Hant",
            "ko" or "ko-kr" or "korean"=>"ko",
            "es" or "es-es" or "spanish"=>"es",
            "ru" or "ru-ru" or "russian"=>"ru",
            "fr" or "fr-fr" or "french"=>"fr",
            "de" or "de-de" or "german"=>"de",
            "pt" or "pt-br" or "pt-pt" or "portuguese"=>"pt",
            _=>null
        };
    }
    // Only explicit metadata values enter this path. Arbitrary field names such
    // as id/no are never promoted to locale identifiers by this parser.
    private static readonly Dictionary<string,string> languageNames=System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .Where(c=>c.TwoLetterISOLanguageName.Length==2).GroupBy(c=>c.EnglishName,StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g=>g.Key,g=>g.First().TwoLetterISOLanguageName,StringComparer.OrdinalIgnoreCase);
    internal static string DeclaredLocale(string? name)
    {
        if(string.IsNullOrWhiteSpace(name))return "und-declared";
        string value=name.Trim().Replace('_','-');
        string? known=Locale(value);if(known is not null)return known;
        switch(value.ToLowerInvariant())
        {
            case "simplified-chinese": case "chinese-simplified": return "zh";
            case "traditional-chinese": case "chinese-traditional": return "zh-Hant";
            case "brazilian-portuguese": return "pt";
        }
        if(languageNames.TryGetValue(value,out var namedLanguage))return namedLanguage;
        if(!Regex.IsMatch(value,@"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$"))return "und-declared";
        string primary=value.Split('-')[0].ToLowerInvariant();
        primary=primary switch {"eng"=>"en","jpn"=>"ja","kor"=>"ko","zho" or "chi"=>"zh","nor"=>"no","fre"=>"fr","ger"=>"de","dut"=>"nl","gre"=>"el","cze"=>"cs","rum"=>"ro","slo"=>"sk","wel"=>"cy","ice"=>"is",_=>CultureIsoCodes.GetValueOrDefault(primary,primary)};
        if(primary=="zh")return TranslationLanguagePolicy.ChineseTargetScript(value)=="Hant"?"zh-Hant":"zh";
        return Locale(primary)??primary;
    }
    internal string PreferredLanguage
    {
        get
        {
            var available=families.Values.SelectMany(f=>f.Localized.Where(p=>p.Value.Count>0).Select(p=>p.Key).Concat(f.Original.Count>0?f.OriginalLanguages:[]))
                .Where(l=>l!="und-declared").ToHashSet(StringComparer.Ordinal);
            // Strong original-language evidence participates across formats; an
            // ordinary untagged Latin name cannot overrule a declared Japanese table.
            string inferred=OriginalLocale(families.Values.Where(f=>f.OriginalLanguages.Count==0&&!HasLocaleSibling(f)).SelectMany(f=>f.Original),false);
            if(inferred is not ("und" or "han"))available.Add(inferred);
            return available.OrderBy(l=>l=="en"?0:l=="ja"?1:2).ThenBy(l=>l,StringComparer.Ordinal).FirstOrDefault()??"";
        }
    }
    // Resource filenames are a separate authority from JSON field names. Keep
    // additional ISO language packs (it, vi, ar, ...) out of SharedOriginal,
    // without treating an arbitrary field named "id" or "no" as a locale.
    private static readonly Dictionary<string,string> CultureIsoCodes=System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.NeutralCultures|System.Globalization.CultureTypes.SpecificCultures)
        .Where(c=>c.Name.Length>0).SelectMany(c=>new[]{c.ThreeLetterISOLanguageName,c.ThreeLetterWindowsLanguageName}.Select(code=>(Code:code,Language:c.TwoLetterISOLanguageName)))
        .GroupBy(p=>p.Code,StringComparer.OrdinalIgnoreCase).Where(g=>g.Select(p=>p.Language).Distinct().Count()==1)
        .ToDictionary(g=>g.Key,g=>g.First().Language,StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ResourceLanguageCodes = System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .Select(c=>c.TwoLetterISOLanguageName).Where(c=>c.Length is 2 or 3 && c!="iv")
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,string> ResourceLanguageNames=System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.NeutralCultures).Where(c=>c.Name.Length>0)
        .GroupBy(c=>c.EnglishName,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>DeclaredLocale(g.First().Name),StringComparer.OrdinalIgnoreCase);
    private static (string? Locale,int Position) NamedResourceLocale(string path)
    {
        if(!LocaleResourceContext(path))return (null,-1);
        string? found=null;int at=0,position=-1;
        foreach(string part in path.Split('/'))
        {
            string name=Path.GetFileNameWithoutExtension(part);
            if(ResourceLanguageNames.TryGetValue(name,out var locale)){found=locale;position=at;}
            at+=part.Length+1;
        }
        return(found,position);
    }
    private static readonly Regex ResourceLocaleSuffix = new(@"(?:^|[/_.-])(?<code>[a-z]{2,3}(?:[-_](?:[a-z]{4}|[a-z]{2}|[0-9]{3})){0,2})(?=/|\.[a-z0-9]+$|$)",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static string? AdditionalResourceLocale(string code)
    {
        string primary=code.Replace('_','-').Split('-')[0];
        return Locale(code)??(ResourceLanguageCodes.Contains(primary)||CultureIsoCodes.ContainsKey(primary)||new[]{"nor","chi","fre","ger","dut","gre","cze","rum","slo","wel","ice"}.Contains(primary,StringComparer.OrdinalIgnoreCase)?DeclaredLocale(code):null);
    }
    private static bool LocaleResourceContext(string path)=>ResourceContext.IsMatch(path)||
        Regex.IsMatch(path,@"(?:^|[/_.-])(?:menus?|strings|messages|texts?)(?:[/_.-]|$)",RegexOptions.IgnoreCase);
    internal static string? ResourceLocale(string name)
    {
        string path=name.Replace('\\','/');
        // A whole locale directory is stronger evidence than an incidental
        // filename prefix that also happens to be a three-letter ISO code.
        // For example run_mods.json under eng/ is still an English dictionary.
        if(LocaleResourceContext(path))
        {
            var parts=path.Split('/');
            for(int i=parts.Length-2;i>=0;i--)
            {
                string? directory=ResourceLanguageNames.GetValueOrDefault(parts[i])??Locale(parts[i])??
                    (Regex.IsMatch(parts[i],@"^[a-z]{2,3}(?:[-_](?:[a-z]{4}|[a-z]{2}|[0-9]{3})){0,2}$",RegexOptions.IgnoreCase)?AdditionalResourceLocale(parts[i]):null);
                if(directory is not null)return directory;
            }
        }
        var known=LocaleToken.Matches(path);
        // Limit broader code recognition to dialogue/localization resources;
        // names elsewhere may use two-letter suffixes for unrelated purposes.
        var additional=LocaleResourceContext(path)?ResourceLocaleSuffix.Matches(path)
            .Cast<Match>().Where(m=>AdditionalResourceLocale(m.Groups["code"].Value) is not null).LastOrDefault():null;
        var named=NamedResourceLocale(path);
        if(named.Locale is not null&&named.Position>=(known.Count==0?-1:known[^1].Index)&&named.Position>=(additional?.Groups["code"].Index??-1))return named.Locale;
        if(additional is not null&&(known.Count==0||additional.Groups["code"].Index>=known[^1].Index))
            return AdditionalResourceLocale(additional.Groups["code"].Value);
        return known.Count==0?null:Locale(known[^1].Value);
    }
    private static string ResourceFamily(string name)
    {
        string path=name.Replace('\\','/');
        if(LocaleResourceContext(path))path=string.Join('/',path.Split('/').Select(p=>ResourceLanguageNames.ContainsKey(Path.GetFileNameWithoutExtension(p))?"{locale}"+Path.GetExtension(p):p));
        if(LocaleResourceContext(path))path=ResourceLocaleSuffix.Replace(path,m=>
            AdditionalResourceLocale(m.Groups["code"].Value) is null?m.Value:
            m.Value[..(m.Groups["code"].Index-m.Index)]+"{locale}");
        return LocaleToken.Replace(path,"{locale}");
    }
    private bool HasLocaleSibling(Family family)=>!family.HasLocaleEvidence&&family.OriginalLanguages.Count==0&&
        family.PossibleLocaleFamily is {} key&&families.TryGetValue(key,out var sibling)&&sibling.HasLocaleEvidence;
    private static string? PossibleLocaleFamily(string name)
    {
        string path=name.Replace('\\','/');
        if(!LocaleResourceContext(path))return null;
        // An unknown two-letter filename suffix alone is not enough to drop a
        // resource. Require an actual parallel locale family at completion.
        var match=Regex.Match(path,@"[_.-](?<code>[a-z]{2})(?=\.[^/.]+$|$)",RegexOptions.IgnoreCase);
        if(!match.Success||match.Groups["code"].Value.Equals("ui",StringComparison.OrdinalIgnoreCase))return null;
        var code=match.Groups["code"];
        return ResourceFamily(path[..code.Index]+"{locale}"+path[(code.Index+code.Length)..]);
    }
    internal static string? RequestedLanguage(SourceLanguageMode mode)=>mode switch
    {SourceLanguageMode.English=>"en",SourceLanguageMode.Japanese=>"ja",SourceLanguageMode.SimplifiedChinese=>"zh",SourceLanguageMode.Korean=>"ko",_=>null};

    // Untagged resources use aggregate evidence. A single kana-bearing language
    // selector or bundled font example must not select Japanese for all UI text.
    // Declared resource/table locales are handled separately and remain authoritative.
    private static string OriginalLocale(IEnumerable<string> values,bool allowLatinFallback=true)
    {
        // The retained pools already impose a character/count bound. Do not stop
        // after the first 512 rows: asset order is not a source-language signal.
        string language=EmbeddedSourceLanguagePolicy.Choose(values,allowLatinFallback);
        return language switch {"zh"=>"han",""=>"und",_=>language};
    }
    internal void AddValue(string familyKey,string? locale,string value,bool original=false,string location="")
        =>AddValue(familyKey,locale,value,original,location,null);

    internal void AddValue(string familyKey,string? locale,string value,bool original,string location,NovelChoiceReference? choice)
    {
        if(Journal is {} record)
        {
            string[] fields=choice is null?[familyKey,locale??"",value,location]:
            [familyKey,locale??"",value,location,choice.Group,choice.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),..choice.Previous];
            record(new("value",fields,original));
        }
        if(countLimit||!UnityEmbeddedCatalog.IsDisplayText(value))return;
        UInt128 identity=UnityLocalizedTableSelection.Identity(value);
        if(candidateIdentities.Count<2_000_000)candidateIdentities.Add(identity);
        else if(!candidateIdentities.Contains(identity)){countLimit=true;return;}
        if(!families.TryGetValue(familyKey,out var family))families[familyKey]=family=new();
        // Record provenance even when the selected-locale memory filter drops
        // this row. Otherwise an inactive sibling could authorize an unknown pack.
        if(locale is not null)family.HasLocaleEvidence=true;
        string? declared=original||locale is null?family.OriginalLanguages.Count==1?family.OriginalLanguages.Single():null:locale;
        if(declared is not null)declaredLanguages.Add(declared);
        string? requested=Requested;
        if(requested is not null&&declared is not null&&declared!=requested)return;
        if(choice!=null&&ObserveChoiceOrigin!=null)ObserveChoiceOrigin(familyKey,location,value,locale,choice);
        else ObserveOrigin?.Invoke(familyKey,location,value,locale);
        HashSet<string> destination;
        if(original||locale is null)destination=family.Original;
        else if(!family.Localized.TryGetValue(locale,out destination!))family.Localized[locale]=destination=new(StringComparer.Ordinal);
        if(destination.Contains(value))
        {if(!original&&locale is null)family.SharedOriginal.Add(value);return;}
        string pool=Pool(declared);long used=retainedCharacters.GetValueOrDefault(pool);
        if(used+value.Length>32L*1024*1024)
        {
            limitedPools.Add(pool);
            if(ReferenceEquals(destination,family.Original))family.OmittedOriginal.Add(identity);
            else {if(!family.OmittedLocalized.TryGetValue(locale!,out var omitted))family.OmittedLocalized[locale!]=omitted=new();omitted.Add(identity);}
            return;
        }
        destination.Add(value);retainedCharacters[pool]=used+value.Length;
        if(!original&&locale is null)family.SharedOriginal.Add(value);
    }
    private string Pool(string? locale)=>locale is null?"original":locale is "en" or "ja"?locale:locale==Requested?"requested":"other";
    internal void SetOriginalLanguage(string familyKey,string language)
    {
        Journal?.Invoke(new("language",[familyKey,language]));
        if(countLimit)return;
        string locale=DeclaredLocale(language);
        if(!families.TryGetValue(familyKey,out var family))families[familyKey]=family=new();
        family.OriginalLanguages.Add(locale);
    }
    internal void Complete(Action<string> add,string? preferredLanguage=null)
    {
        if(countLimit)throw new IOException("语言候选超过安全统计上限，未能完成目录；运行时继续补译。");
        var emitted=new HashSet<string>(StringComparer.Ordinal);
        var omittedSource=new HashSet<UInt128>();
        var chosenLanguages=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? requested=(string.IsNullOrEmpty(preferredLanguage)?null:preferredLanguage)??Requested;
        if(sourceLanguage==SourceLanguageMode.Auto&&requested is null)
        {
            // Related files can have different family names. Select a single
            // catalogue language before publishing any family's strings.
            var available=families.Values.SelectMany(f=>f.Localized.Where(p=>p.Value.Count>0).Select(p=>p.Key)).Where(l=>l!="und-declared").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var declaredOriginal=families.Values.Where(f=>f.Original.Count>0).SelectMany(f=>f.OriginalLanguages).Where(l=>l!="und-declared");available.UnionWith(declaredOriginal);
            var originals=families.Values.Where(f=>f.OriginalLanguages.Count==0&&!HasLocaleSibling(f)).SelectMany(f=>f.Original).ToArray();
            if(originals.Length>0)available.Add(OriginalLocale(originals));
            requested=available.Contains("en")?"en":available.Contains("ja")?"ja":available.Order(StringComparer.Ordinal).FirstOrDefault();
        }
        LimitReached=false;
        TrustedSourceTexts.Clear();
        UnlocalizedSourceTexts.Clear();
        foreach(var family in families.Values)
        {
            if(HasLocaleSibling(family))continue;
            // Only shared, untagged display fields qualify. Paired original /
            // translated columns and declared source-language tables still
            // require the active-locale path, even if a default view was selected.
            if(family.OriginalLanguages.Count==0)UnlocalizedSourceTexts.UnionWith(family.SharedOriginal);
            if(sourceLanguage==SourceLanguageMode.Mixed)
            {
                emitted.UnionWith(family.Original);
                foreach(var translations in family.Localized.Values)emitted.UnionWith(translations);
                omittedSource.UnionWith(family.OmittedOriginal);foreach(var omitted in family.OmittedLocalized.Values)omittedSource.UnionWith(omitted);
                LimitReached=limitedPools.Count>0;
                continue;
            }
            if(sourceLanguage==SourceLanguageMode.Auto&&family.OriginalLanguages.Count==0)
            {
                // Text without locale/parallel-column provenance is source text,
                // even when several languages appear in the same menu/dialogue.
                // Explicit source/translation columns still select one view below.
                emitted.UnionWith(family.Localized.Count==0?family.Original:family.SharedOriginal);
                omittedSource.UnionWith(family.OmittedOriginal);
                LimitReached|=limitedPools.Contains("original");
            }
            string originalLocale=family.OriginalLanguages.Count==1?family.OriginalLanguages.Single():OriginalLocale(family.Original);
            var locales=family.Localized.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(family.Original.Count>0)locales.Add(originalLocale);
            string? chosen=requested;
            if(chosen is null)chosen=locales.Contains("en")?"en":locales.Contains("ja")?"ja":family.Original.Count>0?originalLocale:locales.Order(StringComparer.Ordinal).FirstOrDefault();
            if(chosen=="und-declared")continue;
            // Prefer the original column when it already supplies the chosen source.
            bool ambiguousHan=originalLocale=="han"&&requested is "ja" or "zh"&&!family.Localized.ContainsKey(chosen??"");
            bool explicitLanguagePack=family.OriginalLanguages.Count==0&&family.Localized.ContainsKey(chosen??"");
            if(!string.IsNullOrEmpty(preferredLanguage)&&family.OriginalLanguages.Count==0&&family.Original.Count>0&&!family.Localized.ContainsKey(chosen??""))
            {
                // An unrelated untagged resource may mix UI language names and
                // actual dialogue. Preserve its candidates without inheriting
                // the table's locale authority; the queue filters each string.
                emitted.UnionWith(family.Original);
                omittedSource.UnionWith(family.OmittedOriginal);
                LimitReached|=limitedPools.Contains("original");
            }
            else if(family.Original.Count>0&&!explicitLanguagePack&&(chosen==originalLocale||ambiguousHan))
            {emitted.UnionWith(family.Original);omittedSource.UnionWith(family.OmittedOriginal);chosenLanguages.Add(originalLocale);LimitReached|=limitedPools.Contains(Pool(family.OriginalLanguages.Count==1?originalLocale:null));if(family.OriginalLanguages.Count==1&&originalLocale!="und-declared")TrustedSourceTexts.UnionWith(family.Original);}
            else if(chosen is not null&&family.Localized.TryGetValue(chosen,out var selected))
            {emitted.UnionWith(selected);if(family.OmittedLocalized.TryGetValue(chosen,out var omitted))omittedSource.UnionWith(omitted);chosenLanguages.Add(chosen);LimitReached|=limitedPools.Contains(Pool(chosen));if(chosen!="und-declared")TrustedSourceTexts.UnionWith(selected);}
            // An explicit unavailable language must not fall back to another pack.
        }
        SelectedLanguage=sourceLanguage==SourceLanguageMode.Mixed?"":requested??(chosenLanguages.Count==1?chosenLanguages.Single():"");
        if(SelectedLanguage is "und" or "han" or "und-declared")SelectedLanguage="";
        ExcludedSourceIdentities.Clear();ExcludedSourceIdentities.UnionWith(candidateIdentities);ExcludedSourceIdentities.ExceptWith(emitted.Select(UnityLocalizedTableSelection.Identity));
        ExcludedSourceIdentities.ExceptWith(omittedSource);
        SkippedByLanguage=ExcludedSourceIdentities.Count;
        UnlocalizedSourceTexts.IntersectWith(emitted);
        foreach(string text in emitted)add(text);
    }
    private static bool UserFacingNameContext(string context)=>Regex.IsMatch(context,@"^(?:items|missions|quests|tasks|journalEntries|abilities|scenes|sceneNames|characters|options|buttons)$",RegexOptions.IgnoreCase);
    private static bool OriginalField(string name)=>name.Equals("originalText",StringComparison.OrdinalIgnoreCase)||name.Equals("sourceText",StringComparison.OrdinalIgnoreCase);
    private static bool TranslationField(string name)=>name.Equals("text",StringComparison.OrdinalIgnoreCase)||name.Equals("translatedText",StringComparison.OrdinalIgnoreCase)||name.Equals("translation",StringComparison.OrdinalIgnoreCase)||name.Equals("targetText",StringComparison.OrdinalIgnoreCase);

    // A translated sibling identifies a display field, including otherwise ambiguous
    // names such as Name/TranslatedName. Internal object names have no such pair.
    internal static Dictionary<string,bool> PairedStringFields(IEnumerable<string> fields)
    {
        var names=fields.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        if(names.Any(OriginalField))
        {
            foreach(string name in names)
                if(OriginalField(name))result[name]=true;
                else if(TranslationField(name))result[name]=false;
        }
        foreach(string name in names)
            if(name.StartsWith("Translated",StringComparison.OrdinalIgnoreCase)&&name.Length>10&&names.Contains(name[10..])&&!IsIdentifier(name[10..]))
            {result.TryAdd(name[10..],true);result[name]=false;}
        return result;
    }

    // Some exported tables contain raw line feeds in otherwise valid JSON
    // string values. Keep strict document validation, including depth and escape
    // rules. Normalize only the three whitespace controls while inside a string.
    private static JsonDocument ReadDocument(string body,CancellationToken cancellation)
    {
        var options=new JsonDocumentOptions{MaxDepth=64,CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true};
        try{return JsonDocument.Parse(body,options);}
        catch(JsonException)
        {
            System.Text.StringBuilder? fixedBody=null;
            bool quoted=false;int start=0;
            for(int i=0;i<body.Length;i++)
            {
                if((i&4095)==0)cancellation.ThrowIfCancellationRequested();
                char ch=body[i];
                if(ch=='"'){quoted=!quoted;continue;}
                if(!quoted)
                {
                    // A quote inside a comment must not change string state.
                    if(ch=='/'&&i+1<body.Length&&body[i+1] is '/' or '*')
                    {
                        bool block=body[++i]=='*';
                        for(i++;i<body.Length;i++)
                        {
                            if((i&4095)==0)cancellation.ThrowIfCancellationRequested();
                            if(!block&&body[i] is '\n' or '\r')break;
                            if(block&&body[i]=='*'&&i+1<body.Length&&body[i+1]=='/'){i++;break;}
                        }
                    }
                    continue;
                }
                if(ch=='\\'){i++;continue;}
                if(ch is not ('\n' or '\r' or '\t'))continue;
                fixedBody??=new System.Text.StringBuilder(body.Length);
                fixedBody.Append(body,start,i-start).Append(ch switch{'\r'=>"\\r",'\t'=>"\\t",_=>"\\n"});
                start=i+1;
            }
            if(fixedBody is null||quoted)throw;
            return JsonDocument.Parse(fixedBody.Append(body,start,body.Length-start).ToString(),options);
        }
    }

    private static readonly Regex TableRows=new(@"(?:Datas?|Rows|Entries|Records|Items)$",RegexOptions.Compiled|RegexOptions.IgnoreCase);
    private static readonly Regex TableText=new(@"^(?:messageText|talkerName|speakerName|itemName|skillName|questName|characterName|info|help|summary|descriptionText|noticeText|flavorText)$",RegexOptions.Compiled|RegexOptions.IgnoreCase);
    internal void Read(string name,string body,CancellationToken cancellation,Action<CatalogIssueKind,string>? reportIssue=null)
        =>ReadCore(name,body,cancellation,reportIssue,0,null);
    private void ReadCore(string name,string body,CancellationToken cancellation,Action<CatalogIssueKind,string>? reportIssue,int embeddedDepth,string? inheritedLocale,string originPrefix="")
    {
        cancellation.ThrowIfCancellationRequested();
        if(body.Length>StructuredResource181.MaxTextBytes){reportIssue?.Invoke(CatalogIssueKind.Limited,"文本资源超过本次大小上限");return;}
        if(body.IndexOf('\0')>=0)
        {
            bool skeleton=name.EndsWith(".skel",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".skel.bytes",StringComparison.OrdinalIgnoreCase);
            reportIssue?.Invoke(skeleton?CatalogIssueKind.Skipped:CatalogIssueKind.Unsupported,
                skeleton?"骨骼动画资源，已跳过。":"二进制资源，当前读取器无法解码为文字。");
            return;
        }
        string family=ResourceFamily(name);string? resourceLocale=ResourceLocale(name)??inheritedLocale;
        ResourceMetadata(family,resourceLocale,resourceLocale is null?PossibleLocaleFamily(name):null);
        if(resourceLocale is not null)
        {
            if(!families.TryGetValue(family,out var declaredFamily))families[family]=declaredFamily=new();
            declaredFamily.HasLocaleEvidence=true;
        }
        if(resourceLocale is null&&PossibleLocaleFamily(name) is {} possible)
        {
            if(!families.TryGetValue(family,out var resourceFamily))families[family]=resourceFamily=new();
            resourceFamily.PossibleLocaleFamily=possible;
        }
        if(embeddedDepth==0&&UnityStructuredLanguage.Read(name,body,cancellation,
            (code,text,at)=>AddValue(family,code,text,location:originPrefix+at)))return;
        if(StructuredResource181.ReadSections(body,resourceLocale is not null,(text,path)=>AddValue(family,resourceLocale,text,location:originPrefix+path),cancellation))return;
        if(embeddedDepth<2&&StructuredResource181.ReadCompound(body,(table,json,index)=>ReadCore(name+".table.json",json,cancellation,reportIssue,embeddedDepth+1,resourceLocale,originPrefix+"/table:"+index+":"+StructuredResource181.Pointer(table)),cancellation))return;
        Dictionary<string,NovelChoiceReference>? narrativeChoices=null;
        if(UnityFrameworkText.ReadNaninovel(name,body,(text,path)=>
        {
            narrativeChoices??=NovelChoiceReference.Naninovel(name,body,cancellation.ThrowIfCancellationRequested);
            AddValue(family,resourceLocale,text,false,path,narrativeChoices.GetValueOrDefault(path));
        },cancellation,reason=>reportIssue?.Invoke(CatalogIssueKind.Unsupported,reason)))
        {ObserveNaninovelSource?.Invoke(body);return;}
        if(UnityFrameworkText.ReadTaggedLines(name,body,(text,path)=>AddValue(family,resourceLocale,text,location:originPrefix+path),cancellation,reason=>reportIssue?.Invoke(CatalogIssueKind.Unsupported,reason)))return;
        if(UnityPageText.Read(name,body,(text,path)=>AddValue(family,resourceLocale,text,location:originPrefix+path),cancellation,reason=>reportIssue?.Invoke(CatalogIssueKind.Unsupported,reason)))return;
        if(XmlDisplayText.Read(name,body,(text,locale)=>AddValue(family,locale??resourceLocale,text),cancellation,reportIssue))return;
        if(StructuredStoryText.ReadSource(name,body,text=>AddValue(family,resourceLocale,text),cancellation,reportIssue))return;
        if(LabelDialogueResource.TryRead(body,cancellation,out var dialogue,out bool complete))
        {
            foreach(string line in dialogue)AddValue(family,resourceLocale,line);
            if(!complete)reportIssue?.Invoke(CatalogIssueKind.Unsupported,"已读取对白和选项，部分脚本指令尚未识别");
            return;
        }
        bool resourceContext=ResourceContext.IsMatch(name)||resourceLocale is not null;string trimmed=body.TrimStart('\ufeff',' ','\t','\r','\n');
        if(trimmed.StartsWith('{')||trimmed.StartsWith('['))
        {
            try
            {
                using var document=ReadDocument(trimmed,cancellation);
                if(StructuredResource181.ReadDialogueGraph(document.RootElement,(text,path)=>AddValue(family,resourceLocale,text,location:originPrefix+path),cancellation))return;
                if(UnityFrameworkText.Read(document.RootElement,(text,locale,path)=>AddValue(family,locale??resourceLocale,text,location:originPrefix+path),cancellation,reason=>reportIssue?.Invoke(CatalogIssueKind.Unsupported,reason),source=>ObserveCharacter?.Invoke(name+"\0"+originPrefix,source)))return;
                if(StructuredStoryText.ReadCompiledInk(document.RootElement,text=>AddValue(family,resourceLocale,text),cancellation,reportIssue))return;
                var references=resourceLocale is null?StructuredResource181.ReferenceColumns(document.RootElement,cancellation):[];
                if(references.Count>0)reportIssue?.Invoke(CatalogIssueKind.Unsupported,"数据表含尚未解析的本地化键引用，未将引用编号当作对白");
                void Visit(JsonElement element,bool context,string parent,string? locale,int depth,string path="",bool actionContext=false)
                {
                    cancellation.ThrowIfCancellationRequested();if(depth>64)return;
                    if(element.ValueKind==JsonValueKind.String)
                    {
                        string value=element.GetString()!;string embedded=value.TrimStart();
                        if(embeddedDepth<2&&parent is "payload" or "json" or "serializedData"&&(embedded.StartsWith('{')||embedded.StartsWith('[')))
                        {ReadCore(name+".embedded.json",value,cancellation,reportIssue,embeddedDepth+1,locale,path+"/$embedded");return;}
                        if(context)foreach(var part in SerializedDialogueText.VisibleParts(value))AddValue(family,locale,part,location:path);return;
                    }
                    if(element.ValueKind==JsonValueKind.Array){int index=0;foreach(var child in element.EnumerateArray())Visit(child,context,parent,locale,depth+1,path+"/"+index++,actionContext);return;}
                    if(element.ValueKind!=JsonValueKind.Object)return;
                    var properties=element.EnumerateObject().ToArray();
                    foreach(var property in properties.Where(p=>p.Value.ValueKind==JsonValueKind.String&&(p.Name.Equals("sourceLanguage",StringComparison.OrdinalIgnoreCase)||p.Name.Equals("originalLanguage",StringComparison.OrdinalIgnoreCase)||p.Name.Equals("baseLanguage",StringComparison.OrdinalIgnoreCase))))
                        {string declared=DeclaredLocale(property.Value.GetString());if(declared!="und-declared")SetOriginalLanguage(family,declared);}
                    string? declaredLocale=properties.Where(p=>p.Name.Equals("locale",StringComparison.OrdinalIgnoreCase)||p.Name.Equals("language",StringComparison.OrdinalIgnoreCase)||p.Name.Equals("languageCode",StringComparison.OrdinalIgnoreCase)||p.Name.Equals("culture",StringComparison.OrdinalIgnoreCase)).Where(p=>p.Value.ValueKind==JsonValueKind.String).Select(p=>DeclaredLocale(p.Value.GetString())).FirstOrDefault(l=>l!="und-declared");
                    locale=declaredLocale??locale;
                    context=context||declaredLocale is not null;
                    bool localeColumns=StructuredResource181.LocaleColumns(properties.Select(p=>p.Name))&&
                        (locale is null||properties.Any(p=>Locale(p.Name) is not null&&p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)||Regex.IsMatch(parent,@"^(?:translations|languages|locales)$",RegexOptions.IgnoreCase));
                    // Locale-tagged tables may contain only strings. In a typed row
                    // an ID, voice cue or animation name is still metadata.
                    bool row=TableRows.IsMatch(parent)&&properties.Any(p=>p.Name is "ID" or "Id" or "id" or "Key" or "key" or "Name" or "name")
                        &&properties.Any(p=>p.Value.ValueKind==JsonValueKind.String&&(TableText.IsMatch(p.Name)||IsTextField(p.Name)||p.Name is "Value" or "value"));
                    bool namedRow=row&&properties.Any(p=>p.Name is "Info" or "Description" or "description" or "info");
                    bool dictionary=!row&&context&&declaredLocale is null&&!localeColumns&&properties.All(p=>p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Object or JsonValueKind.Array)&&
                        (locale is not null||Regex.IsMatch(name,@"locali[sz]|language|strings|translations",RegexOptions.IgnoreCase));
                    var paired=PairedStringFields(properties.Where(p=>p.Value.ValueKind==JsonValueKind.String).Select(p=>p.Name));
                    foreach(var property in properties)
                    {
                        string field=property.Name;
                        if(depth==1&&references.Contains(field))continue;
                        if(!dictionary&&IsIdentifier(field)||actionContext&&(IsActionArguments(field)||field.Equals("Value",StringComparison.OrdinalIgnoreCase)||field.Equals("Key",StringComparison.OrdinalIgnoreCase)))continue;
                        if(paired.TryGetValue(field,out bool original))
                        {
                            // Unknown target columns are not an alternate source language.
                            if(original)AddValue(family,null,property.Value.GetString()!,true,path+"/"+property.Name.Replace("~","~0").Replace("/","~1"));
                            else if(locale is not null)AddValue(family,locale,property.Value.GetString()!,location:path+"/"+property.Name.Replace("~","~0").Replace("/","~1"));
                            continue;
                        }
                        if(!dictionary&&(field.Equals("m_Name",StringComparison.OrdinalIgnoreCase)||field.Equals("name",StringComparison.OrdinalIgnoreCase)&&!UserFacingNameContext(parent)&&!namedRow))continue;
                        string? fieldLocale=localeColumns?Locale(field):null;
                        bool listField=Regex.IsMatch(field,@"^(?:choices|options|responses|replies|lines|paragraphs)$",RegexOptions.IgnoreCase);
                        bool container=property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
                        bool tableValue=row&&!actionContext&&!container&&(TableText.IsMatch(field)||
                            namedRow&&field.Equals("Name",StringComparison.OrdinalIgnoreCase)||
                            field.Equals("value",StringComparison.OrdinalIgnoreCase)&&Regex.IsMatch(parent,@"(?:string|text|label|caption)(?:Datas?|Rows|Entries|Records|Items)$",RegexOptions.IgnoreCase));
                        Visit(property.Value,dictionary||!IsIdentifier(field)&&(tableValue||container&&context||IsTextField(field)&&(!listField||property.Value.ValueKind==JsonValueKind.Array)||UserFacingNameContext(parent)&&field.Equals("name",StringComparison.OrdinalIgnoreCase)||fieldLocale is not null),field,fieldLocale??locale,depth+1,path+"/"+field.Replace("~","~0").Replace("/","~1"),actionContext||IsActionContainer(field));
                    }
                }
                Visit(document.RootElement,resourceContext,"",resourceLocale,0,originPrefix);return;
            }
            catch(JsonException){reportIssue?.Invoke(CatalogIssueKind.Failed,"JSON 文本资源解析失败");return;}
        }
        string extension=Path.GetExtension(name);
        // Unity TextAssets often lose their original .csv/.tsv suffix. Require
        // a structured header and at least one complete row before recognizing
        // such a table; never split arbitrary prose on commas.
        if(!extension.Equals(".csv",StringComparison.OrdinalIgnoreCase)&&!extension.Equals(".tsv",StringComparison.OrdinalIgnoreCase))
        {
            foreach(char delimiter in new[]{'\t',','})
            {
                var probe=UnityEmbeddedCatalog.Delimited(body,delimiter).Take(3).ToArray();
                if(probe.Length<2||probe[0].Length<2||probe[0].Length>128||probe[1].Length!=probe[0].Length)continue;
                bool content=probe[0].Any(h=>IsTextField(h)||OriginalField(h)||Locale(h) is not null);
                bool structure=probe[0].Any(IsIdentifier)||probe[0].Count(h=>Locale(h) is not null)>=2;
                if(content&&structure){extension=delimiter=='\t'?".tsv":".csv";break;}
            }
        }
        if(extension.Equals(".csv",StringComparison.OrdinalIgnoreCase)||extension.Equals(".tsv",StringComparison.OrdinalIgnoreCase))
        {
            var rows=UnityEmbeddedCatalog.Delimited(body,extension.Equals(".tsv",StringComparison.OrdinalIgnoreCase)?'\t':',').ToArray();if(rows.Length==0)return;
            var paired=PairedStringFields(rows[0]);
            bool sourceColumns=rows[0].Any(label=>OriginalField(label)||label.Equals("source",StringComparison.OrdinalIgnoreCase)||label.Equals("original",StringComparison.OrdinalIgnoreCase));
            int rowIndex=0;foreach(var row in rows.Skip(1))
            {
                rowIndex++;
                cancellation.ThrowIfCancellationRequested();
                for(int i=0;i<Math.Min(row.Length,rows[0].Length);i++)
                {
                    string label=rows[0][i];if(IsIdentifier(label))continue;
                    if(paired.TryGetValue(label,out bool pairedOriginal))
                    {if(pairedOriginal)AddValue(family,null,row[i],true,"row:"+rowIndex+"/column:"+i);else if(resourceLocale is not null)AddValue(family,resourceLocale,row[i],location:"row:"+rowIndex+"/column:"+i);continue;}
                    if(label.Equals("name",StringComparison.OrdinalIgnoreCase))continue;
                    string? locale=Locale(label);
                    bool original=OriginalField(label)||label.Equals("source",StringComparison.OrdinalIgnoreCase)||label.Equals("original",StringComparison.OrdinalIgnoreCase);
                    if(original)AddValue(family,null,row[i],true,"row:"+rowIndex+"/column:"+i);
                    else if(locale is not null)AddValue(family,locale,row[i],location:"row:"+rowIndex+"/column:"+i);
                    else if(IsTextField(label)&&(!sourceColumns||resourceLocale is not null))AddValue(family,resourceLocale,row[i],location:"row:"+rowIndex+"/column:"+i);
                }
            }
            return;
        }
        if(!resourceContext)return;
        int lineNumber=0;foreach(string line in body.Replace("\r\n","\n").Split('\n'))
        {
            lineNumber++;
            cancellation.ThrowIfCancellationRequested();string text=line.Trim();
            if(text.StartsWith('@')){reportIssue?.Invoke(CatalogIssueKind.Unsupported,"未识别的脚本指令未作为显示文字提取");continue;}
            if(text.Length==0||text.StartsWith("//")||text.StartsWith("#")||text.StartsWith("<<")||text is "===" or "---"||text.StartsWith("title:",StringComparison.OrdinalIgnoreCase))continue;
            if(extension.Equals(".ink",StringComparison.OrdinalIgnoreCase)&&text[0] is '~' or '=' or '-' or '*')continue;
            AddValue(family,resourceLocale,text,location:"line:"+lineNumber);
        }
    }
}
