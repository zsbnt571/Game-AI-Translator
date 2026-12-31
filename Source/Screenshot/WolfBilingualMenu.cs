using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// WOLF can render instructions for both languages on a single language
// selector. Keep the two source entries and the translation workspace
// independent. Only the current, proven duplicate gets a display override.
internal sealed class WolfBilingualMenu
{
    private static readonly Regex En=new(@"^(?:please\s+)?(?:select|choose)\s+(?:(?:your|a|the|game|display|preferred)\s+){0,2}language[.!。！]?$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Ja=new(@"^(?:(?:ゲーム|表示|使用)の?)?言語を(?:選んで|選択して|選択し)?(?:ください|下さい|選択)[。！!]?$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Zh=new(@"^(?:请|請)?(?:选择|選擇)(?:你|您)?(?:的)?(?:游戏|遊戲|显示|顯示|偏好)?(?:语言|語言)[。.!！]?$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex EnChange=new(@"^(?:(?:you\s+can|you\s+may)\s+change\s+(?:the\s+)?(?:game\s+)?language|(?:the\s+)?language\s+can\s+be\s+changed)\s+(?:at\s+any\s+time|anytime)(?:\s+(?:during\s+(?:the\s+)?game|in[ -]game|while\s+playing))?[.!]?$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex JaChange=new(@"^(?:ゲームの)?言語は(?:ゲーム中(?:に)?)?いつでも変更(?:が)?(?:できます|出来ます|可能です)[。！!]?$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Changed=new(@"^(?:你|您)?[一-鿿]{3,36}[。！.!]?$",RegexOptions.NonBacktracking);

    private string english="",japanese="";
    private int epoch=-1;
    private bool japaneseOption,englishOption;
    private long began;
    internal string Secondary=>english;
    internal string Primary=>japanese;
    private bool Paired=>english.Length>0&&japanese.Length>0&&japaneseOption&&englishOption;
    private void Reset(){english="";japanese="";japaneseOption=englishOption=false;began=0;}
    internal void Observe(JsonElement poll,long now)
    {
        if(!poll.TryGetProperty("epoch",out var e)||!e.TryGetInt32(out var id))return;
        if(id!=epoch){Reset();epoch=id;}
        if(!poll.TryGetProperty("texts",out var rows)||rows.ValueKind!=JsonValueKind.Array)return;
        if(began!=0&&!Paired&&now-began>1500)Reset();
        foreach(var value in rows.EnumerateArray().Take(128))
        {
            if(value.ValueKind!=JsonValueKind.String||value.GetString() is not {Length:>0} s)continue;
            if(began==0)began=now;
            if(s=="日本語")japaneseOption=true;
            else if(s.Equals("English",StringComparison.OrdinalIgnoreCase))englishOption=true;
            else if(s.Length<96&&En.IsMatch(s)&&(english.Length==0||english==s))english=s;
            else if(s.Length<96&&Ja.IsMatch(s)&&(japanese.Length==0||japanese==s))japanese=s;
            else if(!Pair(s,out _)&&!TranslationLanguagePolicy.IsLanguageChoice(s)){Reset();return;}
        }
    }

    internal bool Redundant(string first,string second)=>Paired&&first.Length<40&&second.Length<40&&
        Zh.IsMatch(first.Trim())&&Zh.IsMatch(second.Trim());

    internal static bool HasCustomTerm(string source,TranslationWorkspaceStore.Document document)
    {
        if(document.Terms.Count==0)return false;
        bool Custom(string key)=>document.TermRules.GetValueOrDefault(key)?.MenuLabel!=true;
        // Exact labels with terminal punctuation need not be a substring
        // match. Preserve them even when the glossary matcher omits them.
        if(document.Terms.ContainsKey(source)&&Custom(source))return true;
        if(!document.Terms.ContainsKey(source)&&TranslationGlossary.Exact(source,document.Terms)!=null)
        {
            string folded=TranslationGlossary.FoldWidth(source);
            if(document.Terms.Keys.Any(key=>Custom(key)&&TranslationGlossary.FoldWidth(key)==folded))return true;
        }
        return TranslationGlossary.Applicable(document.Terms,[source]).Keys.Any(Custom);
    }

    private static bool Pair(string source,out bool heading)
    {
        heading=false;
        if(source.Length>260||!source.Contains('\n'))return false;
        var rows=source.Split('\n',StringSplitOptions.TrimEntries);
        if(rows.Length!=2)return false;
        heading=En.IsMatch(rows[0])&&Ja.IsMatch(rows[1])||En.IsMatch(rows[1])&&Ja.IsMatch(rows[0]);
        return heading||EnChange.IsMatch(rows[0])&&JaChange.IsMatch(rows[1])||EnChange.IsMatch(rows[1])&&JaChange.IsMatch(rows[0]);
    }
    internal static string Combine(string source,string translated)
    {
        if(!Pair(source,out bool heading)||translated.Length>260)return translated;
        var rows=translated.Split('\n',StringSplitOptions.TrimEntries);
        if(rows.Length!=2||rows.Any(r=>r.Length==0))return translated;
        if(heading)return rows.All(s=>Zh.IsMatch(s))?rows[0]:translated;
        // A retained Japanese particle in one copy must not displace the
        // other, complete explanation. Do not drop unrelated instructions.
        static bool Complete(string r)=>Changed.IsMatch(r)&&(r.Contains("语言")||r.Contains("語言"))&&
            (r.Contains("随时")||r.Contains("隨時")||r.Contains("任何时候")||r.Contains("任何時候"))&&
            (r.Contains("更改")||r.Contains("修改")||r.Contains("切换")||r.Contains("切換")||r.Contains("变更")||r.Contains("變更")||r.Contains("改变")||r.Contains("改變"));
        if(rows.Any(r=>!Complete(r)&&!JaChange.IsMatch(r)&&!EnChange.IsMatch(r)))return translated;
        return rows.FirstOrDefault(Complete)??translated;
    }
}
