namespace ScreenshotTranslationUiTester;

// Runtime-only fallback for exact labels from the executable's own bilingual
// resources. Never import a game's language pack into the user's dictionary.
internal sealed class UnityLocaleLabels
{
    private sealed record Label(string Language,string Value);
    private readonly Dictionary<string,Label?> labels=new(StringComparer.Ordinal);
    private static bool Plain(string s)=>s.Length is >=2 and <=96&&s.Trim()==s&&
        s.All(c=>char.IsLetter(c)||" -'&.!?…、。・！？".Contains(c))&&UnityLocaleFiles.Display(s);
    private static bool Chinese(string s)=>Plain(s)&&s.Any(c=>c is >= '\u3400' and <= '\u9fff')&&
        s.All(c=>!char.IsLetter(c)||c is >= '\u3400' and <= '\u9fff');
    private static bool MatchesSource(string locale,string value)=>locale switch
    {
        "en"=>value.Any(char.IsAsciiLetter)&&value.All(c=>!char.IsLetter(c)||char.IsAsciiLetter(c)),
        "ja"=>value.Any(c=>c is >= '\u3041' and <= '\u30fa'),
        "ko"=>value.Any(c=>c is >= '\uac00' and <= '\ud7a3'),
        _=>false
    };

    internal static UnityLocaleLabels? Read(string root,string target,CancellationToken token)
    {
        if(target is not ("zh" or "zh-Hant"))return null;
        List<UnityLocaleFiles.Pack> packs=[];
        bool incomplete=false;
        UnityLocaleFiles.Read(root,token,packs.Add,_=>incomplete=true,forLookup:true);
        if(incomplete)return null;
        UnityLocaleLabels result=new();
        foreach(var family in packs.GroupBy(p=>p.Family,StringComparer.Ordinal))
        {
            var to=family.SingleOrDefault(p=>p.Language==target);
            bool paired=to!=null&&UnityLocaleFiles.HasText(to);
            foreach(var from in family.Where(p=>p.Language is not ("zh" or "zh-Hant")))
            {
                bool valid=paired&&UnityLocaleFiles.HasText(from);
                foreach(var (key,source) in from.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    if(!Plain(source))continue;
                    Label? label=null;
                    if(valid&&MatchesSource(from.Language,source)&&source!=key&&to!.Rows.TryGetValue(key,out var value)
                        &&value!=source&&Chinese(value)&&TranslationLanguagePolicy.ChineseTextScript(value)!=(target=="zh"?"Hant":"Hans")&&
                        (from.Versions==null||from.Versions[key]>=0&&from.Versions[key]==to.Versions![key]))
                        label=new(from.Language,value);
                    // A conflicting, missing or unsafe row disqualifies all
                    // occurrences. Never pick the first matching key.
                    if(result.labels.TryGetValue(source,out var prior)&&prior!=label)label=null;
                    result.labels[source]=label;
                }
            }
        }
        return result.labels.Values.Any(v=>v!=null)?result:null;
    }

    internal string? Lookup(string source,string locale)=>labels.TryGetValue(source,out var label)&&label!=null&&
        (locale.Length==0||locale==label.Language)?label.Value:null;
}
