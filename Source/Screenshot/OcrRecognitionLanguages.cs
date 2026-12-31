namespace ScreenshotTranslationUiTester;

internal static class OcrRecognitionLanguages
{
    internal static readonly (string Name,string Code)[] New=[("繁体中文","zh-Hant"),("俄语","ru"),("法语","fr"),("德语","de"),("西班牙语","es"),("波兰语","pl"),("葡萄牙语（巴西）","pt-BR")];
    internal static readonly string[] Options=["自动","英语","简体中文","日语","韩语","混合语言",..New.Select(x=>x.Name)];
    internal static string[]? Installed {get;set;}
    internal const string Help="请在 Windows 设置 → 时间和语言 → 语言和区域中添加该语言，并安装“光学字符识别”。";
    internal static string? Match(string code,IReadOnlyList<string> installed)
    {
        static string Family(string value)
        {
            var parts=value.ToLowerInvariant().Replace('_','-').Split('-');
            if(parts[0]!="zh")return parts[0];
            return parts.Any(x=>x is "hant" or "tw" or "hk" or "mo")?"zh-hant":"zh-hans";
        }
        return installed.FirstOrDefault(x=>x.Equals(code,StringComparison.OrdinalIgnoreCase))??
            installed.FirstOrDefault(x=>Family(x)==Family(code));
    }
    internal static bool Missing(string code)=>Installed is {} packs && Match(code,packs)==null;
    internal static string Caption(string name,string? code)
    {
        var label=UiLanguage.Text(name);
        return code!=null && Missing(code)?UiLanguage.FormatTemplate("{0}（未安装）",label):label;
    }
    internal static string Mode(ApiSettings settings,string? gameLocale=null)
    {
        string mode=settings.OcrLanguage;
        if(settings.OcrEngine!=OcrEngineKind.Windows || mode is not ("自动" or "混合语言"))return mode;
        string? source=gameLocale;
        if(settings.SourceLanguage!=SourceLanguageMode.Auto || string.IsNullOrWhiteSpace(source))
        {
            var languages=settings.SourceLanguage==SourceLanguageMode.Mixed?settings.SourceLanguages:TranslationLanguagePolicy.Selected(settings);
            if(languages?.Length!=1)return mode;
            source=languages[0];
        }
        if(string.IsNullOrWhiteSpace(source))return mode;
        var code=New.FirstOrDefault(x=>Match(source,[x.Code])!=null).Code;
        return code==null?mode:mode+"|"+code;
    }
}
