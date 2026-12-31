using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed record NativeTableEntry(string Locale,string Key,string Text);

internal static class GameNativeLocalization
{
    internal const string Message = "游戏自带中文，可在游戏内选择中文，已跳过自动翻译。";
    // Each executable owns its tables, even when several games share a parent
    // directory. A page refresh must never enumerate folders or read bundles.
    private sealed record Result(long At,DateTime Version,string Path);
    private sealed class Probe
    {
        internal Result? Last;
        internal int Running;
        internal long NextAttempt;
    }
    private static readonly ConcurrentDictionary<string,Probe> evidence=new(StringComparer.OrdinalIgnoreCase);
    private static string Key(string exe,string locale)=>Path.GetFullPath(exe)+"|"+locale;
    private static bool Current(Result? value)=>value is not null&&Environment.TickCount64-value.At<300000;
    private static DateTime Version(string exe)
    {
        try{return File.GetLastWriteTimeUtc(exe);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return default;}
    }
    internal static void Invalidate(string exe)
    {
        if(string.IsNullOrWhiteSpace(exe))return;
        string prefix=Key(exe,"");
        foreach(string key in evidence.Keys)
            if(key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))evidence.TryRemove(key,out _);
    }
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
        if(string.IsNullOrWhiteSpace(exe)||locale is "" or "und-declared"||string.IsNullOrWhiteSpace(resource))return;
        var slot=evidence.GetOrAdd(Key(exe,locale),_=>new());
        var prior=Volatile.Read(ref slot.Last);
        if(Current(prior)&&prior!.Path==resource)return;
        Volatile.Write(ref slot.Last,new(Environment.TickCount64,Version(exe),resource));
    }
    private static string FindPackage(string exe,string locale)
    {
        string? root = Path.GetDirectoryName(exe);
        if (string.IsNullOrEmpty(root)) return "";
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
        return found;
    }
    private static string Preference(string exe)=>Path.Combine(TranslationRoute.DataRoot(exe),"translate-bundled-language.json");
    internal static volatile bool DefaultFullTranslation;
    internal static bool? FullOverride(string exe)=>string.IsNullOrWhiteSpace(exe)?null:CatalogPersistence182.Read<bool?>(Preference(exe));
    internal static bool FullTranslation(string exe)=>FullOverride(exe)??DefaultFullTranslation;
    internal static void SetFullTranslation(string exe,bool? enabled)=>CatalogPersistence182.Write(Preference(exe),enabled);
    internal static string FindForPage(string exe,string target)
    {
        string locale=Locale(target);
        if(string.IsNullOrWhiteSpace(exe)||locale is "" or "und-declared")return "";
        var slot=evidence.GetOrAdd(Key(exe,locale),_=>new());
        var known=Volatile.Read(ref slot.Last);
        if(Current(known))return known!.Path;
        if(Environment.TickCount64>=Volatile.Read(ref slot.NextAttempt)&&Interlocked.CompareExchange(ref slot.Running,1,0)==0)
        {
            _=Task.Run(()=>
            {
                try{Read(slot,exe,locale);}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    AppLog.Write("native-language",SafeDiagnosticOutput.ExceptionSummary(e));
                    // Pause only automatic page probes. A failed read is not
                    // evidence that the game lacks the target language.
                    Volatile.Write(ref slot.NextAttempt,Environment.TickCount64+30000);
                }
                finally{Volatile.Write(ref slot.Running,0);}
            });
        }
        return "";
    }
    internal static string FindContent(string exe,string target)
    {
        string locale=Locale(target);
        if(string.IsNullOrWhiteSpace(exe)||locale is "" or "und-declared")return "";
        return Read(evidence.GetOrAdd(Key(exe,locale),_=>new()),exe,locale);
    }
    private static string Read(Probe slot,string exe,string locale)
    {
        // Page warm-up and session start share one read. Failed reads cannot
        // leave a faulted task or an exception-caching Lazy in a static map.
        lock(slot)
        {
            var prior=Volatile.Read(ref slot.Last);
            var version=Version(exe);
            if(Current(prior)&&prior!.Version==version)return prior.Path;
            string value=FindPackage(exe,locale);
            if(value.Length==0&&File.Exists(exe))value=NativeLocalizationContent.Find(exe,locale);
            var result=new Result(Environment.TickCount64,version,value);
            // A concurrent successful catalogue observation takes precedence.
            if(Interlocked.CompareExchange(ref slot.Last,result,prior)!=prior)
                return Volatile.Read(ref slot.Last)?.Path??value;
            return value;
        }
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
