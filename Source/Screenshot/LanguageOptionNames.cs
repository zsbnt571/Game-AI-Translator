using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class LanguageOptionNames
{
    private static readonly HashSet<string> names = Collect();
    // These labels also have everyday meanings. Only a sibling option is evidence of a menu.
    private static readonly HashSet<string> ambiguous = new(StringComparer.OrdinalIgnoreCase)
        { "Polish","Dutch","Ewe","Man","Ga","Bini","Afar","Fang","Fon","Vai","Tiv","Tonga" };
    private static readonly Regex separator = new(@"[/|,，\r\n]+");
    private static readonly Regex menuNames = new(@"(?<![\p{L}\p{N}])(?:" +
        string.Join("|",names.OrderByDescending(n=>n.Length).Select(Regex.Escape)) +
        @")(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static string Normalize(string text)=>text.Normalize(NormalizationForm.FormKC).Trim();
    internal static bool IsChoice(string source,bool sibling=false)
    {
        if(source.Length==0||source.Length>360)return false;
        string text=Normalize(source);
        if(text.Length==0||text.Length>360)return false;
        if(names.Contains(text))return sibling||!ambiguous.Contains(text);
        var parts=separator.Split(text).Select(s=>s.Trim()).ToArray();
        return parts.Length>1 && parts.All(names.Contains) && (sibling||parts.Any(p=>!ambiguous.Contains(p)));
    }
    internal static bool AmbiguousChoice(string source)=>ambiguous.Contains(Normalize(source));
    internal static HashSet<string> VerifiedOptions(IEnumerable<CatalogTextOrigin> origins)
    {
        var rows=origins.Where(r=>r.Text.Length<100 && IsChoice(r.Text,true))
            .Select(r=>(r.Text,Menu:Parent(r))).ToArray();
        var menus=rows.Where(r=>r.Menu!=null&&!AmbiguousChoice(r.Text)).Select(r=>r.Menu).ToHashSet();
        return rows.Where(r=>AmbiguousChoice(r.Text)).GroupBy(r=>r.Text,StringComparer.Ordinal)
            .Where(g=>g.All(r=>r.Menu!=null&&menus.Contains(r.Menu))).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
    }
    private static string? Parent(CatalogTextOrigin origin)
    {
        string location=origin.Location;
        // The resource must identify an actual list of options. Sharing a script or asset alone proves nothing.
        var m=Regex.Match(location,@"^(.*?)(?:\.DefaultOptions\[\d+\]|/popup/item_\d+/text|:popup/item_\d+/text|/m_Options\[\d+\]/(?:m_Options\[\d+\]/)?Array\[\d+\]/data\[\d+\]/m_Text\[\d+\])$",
            RegexOptions.CultureInvariant);
        if(m.Success)return origin.File+"\n"+m.Groups[1].Value;
        if(origin.Kind=="choice"&&Regex.IsMatch(location,@"/parameters/\d+/\d+$"))
            return origin.File+"\n"+location[..location.LastIndexOf('/')];
        return null;
    }
    internal static string WithoutNames(string text)=>menuNames.Replace(text," ");
    internal static bool Preserved(string source,string translated)
    {
        var actual=menuNames.Matches(translated).Select(m=>m.Value).ToLookup(s=>s,StringComparer.Ordinal);
        return menuNames.Matches(source).Select(m=>m.Value).GroupBy(s=>s,StringComparer.Ordinal)
            .All(group=>actual[group.Key].Count()==group.Count());
    }
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr uloc_getISOLanguages();
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int uloc_countAvailable();
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr uloc_getAvailable(int index);
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr uldn_open([MarshalAs(UnmanagedType.LPStr)] string locale,int dialect,ref int error);
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern void uldn_close(IntPtr display);
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int uldn_localeDisplayName(IntPtr display,[MarshalAs(UnmanagedType.LPStr)] string locale,[Out, MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.U2)] char[] buffer,int length,ref int error);
    private static HashSet<string> Collect()
    {
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name)
        {
            string n=Normalize(name);
            if(n.Length==0)return;
            result.Add(n);
            if(n.EndsWith('语')||n.EndsWith('語'))result.Add(n[..^1]+"文");
        }
        foreach(var culture in CultureInfo.GetCultures(CultureTypes.AllCultures).Where(c=>c.Name.Length>0))
        {Add(culture.EnglishName);Add(culture.NativeName);}
        try
        {
            var ids=new HashSet<string>(StringComparer.Ordinal);
            for(int i=0;i<uloc_countAvailable();i++)if(Marshal.PtrToStringAnsi(uloc_getAvailable(i)) is {} id)ids.Add(id);
            // ICU can omit the default region from its list of installed locales (e.g. pt_BR).
            foreach(var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))ids.Add(culture.Name.Replace('-','_'));
            foreach(var neutral in CultureInfo.GetCultures(CultureTypes.NeutralCultures).Where(c=>c.Name.Length>0))
            {
                try { ids.Add(CultureInfo.CreateSpecificCulture(neutral.Name).Name.Replace('-','_')); }
                catch(CultureNotFoundException) { }
            }
            var iso=uloc_getISOLanguages();
            for(int i=0;Marshal.ReadIntPtr(iso,i*IntPtr.Size) is var ptr && ptr!=IntPtr.Zero;i++)ids.Add(Marshal.PtrToStringAnsi(ptr)!);
            var buf=new char[256];
            var handles=new Dictionary<(string,int),IntPtr>();
            try
            {
                foreach(var id in ids)
                foreach(var language in new[]{"en","zh_Hans","zh_Hant","ja","ko",id.Split('_')[0]})
                for(int mode=0;mode<2;mode++)
                {
                    int error=0;
                    if(!handles.TryGetValue((language,mode),out var handle))
                        handles[(language,mode)]=handle=uldn_open(language,mode,ref error);
                    if(handle==IntPtr.Zero)continue;
                    error=0;
                    int length=uldn_localeDisplayName(handle,id,buf,buf.Length,ref error);
                    if(error<=0&&length>0&&length<buf.Length)
                    {
                        var label=new string(buf,0,length);
                        if(!label.Equals(id,StringComparison.OrdinalIgnoreCase))Add(label);
                    }
                }
            }
            finally{foreach(var handle in handles.Values)if(handle!=IntPtr.Zero)uldn_close(handle);}
        }
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException)
        { /* CultureInfo still supplies English names and endonyms on older Windows. */ }
        // Menu abbreviations and orthographic variants not used as CLDR display names.
        foreach(var n in new[]{"Brazilian Portuguese","Bahasa Indonesia","Simplified Chinese","Traditional Chinese","にほんご","日本语","简体","繁體","繁体","簡體","简体中文","簡體中文","繁体中文","繁體中文","简体汉语","繁體漢語","韩语","韓語","汉语","漢語","조선말","Chinese (Simplified)","Chinese (Traditional)","Español (Latinoamérica)"})Add(n);
        foreach(var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var region=new RegionInfo(culture.Name);
                result.Remove(Normalize(region.EnglishName));
                result.Remove(Normalize(region.NativeName));
            }
            catch(ArgumentException) { }
        }
        return result;
    }
}
