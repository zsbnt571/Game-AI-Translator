using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed record NativeTableEntry(string Locale,string Key,string Text);

internal static class GameNativeLocalization
{
    internal const string Message = "游戏自带中文，可在游戏内选择中文，已跳过自动翻译。";
    private static readonly ConcurrentDictionary<string,(long At,string Path)> evidence = new(StringComparer.OrdinalIgnoreCase);
    internal const string PauseNotice = "游戏自带目标语言，已暂停自动预译。可以手动继续。";
    internal static string Locale(string name)
    {
        name=name.Trim().Replace('_','-');
        string normalized=name.ToLowerInvariant() switch{
            "polish" or "polski" or "波兰语"=>"pl","日本語"=>"ja","한국어"=>"ko","español"=>"es","français"=>"fr","deutsch"=>"de","русский"=>"ru",
            "英语"=>"en","法语"=>"fr","德语"=>"de","俄语"=>"ru","西班牙语"=>"es",
            "schinese" or "simplifiedchinese" or "simplified-chinese" or "chinese-simplified"=>"zh-Hans",
            "tchinese" or "traditionalchinese" or "traditional-chinese" or "chinese-traditional"=>"zh-Hant",
            _=>name};
        var canonical=TranslationLanguagePolicy.Canonical(normalized);
        if(canonical=="zh")return TranslationLanguagePolicy.ChineseTargetScript(normalized)=="Hant"?"zh-Hant":"zh";
        return UnityTextResourceLanguageSelection.DeclaredLocale(canonical);
    }
    internal static void Observe(string exe,string locale,string resource)
    {
        string? root=Path.GetDirectoryName(exe);
        if(!string.IsNullOrEmpty(root)&&locale!="und-declared")
            evidence[Path.Combine(root,locale)]=(Environment.TickCount64,resource);
    }
    internal static string Find(string exe,string target)
    {
        string? root = Path.GetDirectoryName(exe);
        if (string.IsNullOrEmpty(root)) return "";
        long now = Environment.TickCount64;
        string locale=Locale(target);if(locale is "" or "und-declared")return "";
        string identity=Path.Combine(root,locale);
        if (evidence.TryGetValue(identity,out var cached) && now-cached.At < 60000) return cached.Path;
        string found = "";
        try
        {
            var scan=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=4,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
            string unity=Path.Combine(root,Path.GetFileNameWithoutExtension(exe)+"_Data","StreamingAssets","aa");
            if(Directory.Exists(unity))
                foreach(string path in Directory.EnumerateFiles(unity,"localization-string-tables-*_assets_all.bundle",scan))
                {
                    var name=Regex.Match(Path.GetFileName(path),@"^localization-string-tables-(?<name>.+)_assets_all\.bundle$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                    if(!name.Success)continue;
                    string label=name.Groups["name"].Value;
                    var coded=Regex.Match(label,@"\((?<locale>[a-z]{2,3}(?:[-_][a-z0-9]+)*)\)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                    string declared=coded.Success?coded.Groups["locale"].Value:label.Split('(')[0];
                    if(Locale(declared)==locale){found=Path.GetRelativePath(root,path);break;}
                }
            foreach (string relative in new[]{"game/tl","data/locales"})
            {
                string parent = Path.Combine(root,relative);
                if(found.Length>0)break;
                if (!Directory.Exists(parent)) continue;
                foreach (var dir in Directory.EnumerateDirectories(parent))
                {
                    if (Locale(Path.GetFileName(dir))!=locale || (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) continue;
                    // Inspect game translations, excluding Ren'Py's built-in UI language files.
                    if (relative=="game/tl")
                    {
                        var script=Directory.EnumerateFiles(dir,"*.rpy*",scan).FirstOrDefault(f=>Path.GetExtension(f) is ".rpy" or ".rpyc" && new FileInfo(f).Length>100 && !Path.GetFileName(f).StartsWith("zz_fusion_",StringComparison.OrdinalIgnoreCase) && !new[]{"common","screens","options"}.Contains(Path.GetFileNameWithoutExtension(f),StringComparer.OrdinalIgnoreCase));
                        if(script!=null){found=Path.GetRelativePath(root,script);break;}
                    }
                    else
                    {
                        foreach(var f in Directory.EnumerateFiles(dir,"*.json", new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=3,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint}).Take(32))
                        {
                            if(new FileInfo(f).Length is <=0 or >8*1024*1024)continue;
                            try{using var doc=JsonDocument.Parse(File.ReadAllBytes(f));if(Values(doc.RootElement).Any(t=>!string.IsNullOrWhiteSpace(t)&&t.Any(char.IsLetter))){found=Path.GetRelativePath(root,f);break;}}
                            catch(JsonException){}
                        }
                        if(found.Length>0)break;
                    }
                }
                if(found.Length>0)break;
            }
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        evidence[identity]=(now,found);return found;
    }
    private static string Preference(string exe)=>Path.Combine(TranslationRoute.DataRoot(exe),"translate-bundled-language.json");
    internal static volatile bool DefaultFullTranslation;
    internal static bool? FullOverride(string exe)=>string.IsNullOrWhiteSpace(exe)?null:CatalogPersistence182.Read<bool?>(Preference(exe));
    internal static bool FullTranslation(string exe)=>FullOverride(exe)??DefaultFullTranslation;
    internal static void SetFullTranslation(string exe,bool? enabled)=>CatalogPersistence182.Write(Preference(exe),enabled);
    // The inexpensive package test is also used during WPF layout. File-content
    // indexing only runs on a translation/scan worker, once per installation.
    private static readonly ConcurrentDictionary<string,Lazy<string>> content = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string,Task> pageScans=new(StringComparer.OrdinalIgnoreCase);
    internal static string FindForPage(string exe,string target)
    {
        string known=Find(exe,target);
        if(known.Length==0&&!string.IsNullOrWhiteSpace(exe))pageScans.GetOrAdd(exe+"|"+Locale(target),_=>Task.Run(()=>
        {
            try{FindContent(exe,target);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){AppLog.Write("native-language",SafeDiagnosticOutput.ExceptionSummary(e));}
        }));
        return known;
    }
    internal static string FindContent(string exe,string target)
    {
        string known=Find(exe,target),locale=Locale(target);
        string? root=Path.GetDirectoryName(exe);
        if(known.Length>0 || string.IsNullOrEmpty(root) || !File.Exists(exe) || locale is "" or "und-declared")return known;
        string id=Path.Combine(root,locale);
        string value=content.GetOrAdd(id,_=>new(()=>NativeLocalizationContent.Find(exe,locale))).Value;
        if(value.Length>0)Observe(exe,locale,value);
        return value;
    }
    internal static bool OnlyVisible(string exe,ApiSettings settings,RpgTextCatalogResult? catalog=null,string? activeLocale=null)
    {
        if(string.IsNullOrWhiteSpace(exe)||FullTranslation(exe))return false;
        string target=Locale(settings.TargetLanguage);
        if(string.IsNullOrEmpty(activeLocale)&&catalog?.ConfiguredSourceLocale is {Length:>0} saved)activeLocale=saved;
        if(activeLocale is null)
        {
            var remembered=new GameSourceLanguageTracker(exe);
            activeLocale=remembered.LastDeclared?remembered.Locale:"";
        }
        if(activeLocale.Length>0 && Locale(activeLocale)!=target)return false;
        return HasTarget(exe,settings,catalog);
    }
    internal static bool HasTarget(string exe,ApiSettings settings,RpgTextCatalogResult? catalog=null)=>
        catalog?.NativeTableEntries.Any(x=>x.Locale==Locale(settings.TargetLanguage))==true || FindContent(exe,settings.TargetLanguage).Length>0;
    internal static bool TargetOnScreen(string exe,ApiSettings settings,string activeLocale,RpgTextCatalogResult? catalog=null)
    {
        if(activeLocale.Length>0)return Locale(activeLocale)==Locale(settings.TargetLanguage);
        return HasTarget(exe,settings,catalog);
    }
    internal static HashSet<string>? Missing(string exe,ApiSettings settings,RpgTextCatalogResult? catalog,string? activeLocale=null)
        => OnlyVisible(exe,settings,catalog,activeLocale)?new(StringComparer.Ordinal):null;
    internal static string Notice(string target)=>UiLanguage.FormatTemplate("游戏自带{0}，只翻译画面上出现的其他语言文字。",TargetLanguageDisplay.DisplayFromCode(target));
    private static IEnumerable<string> Values(JsonElement element)
    {
        if(element.ValueKind==JsonValueKind.String){yield return element.GetString()!;yield break;}
        if(element.ValueKind==JsonValueKind.Object){foreach(var p in element.EnumerateObject())foreach(var s in Values(p.Value))yield return s;}
        if(element.ValueKind==JsonValueKind.Array){foreach(var p in element.EnumerateArray())foreach(var s in Values(p))yield return s;}
    }
}
