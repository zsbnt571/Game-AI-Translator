using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Read-only flags in the editor. Never invalidate a cached sentence, change
// its completion status in the game, or trigger a provider call on a guess.
internal static class TranslationSpotCheck
{
    private static readonly Regex Numbered=new(@"(?m)^[ \t]*(?:\[(?<id>[0-9]{1,4})\]|(?<id>[0-9]{1,4})[.)、:：])",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Answer=new(@"^(?:\x60\x60\x60|(?:here(?:'s| is) (?:the |your )?translation|translated text|译文|以下是翻译|翻译结果)\s*[:：]|(?:sorry[,，]?\s*)?I (?:cannot|can't|am unable to) (?:translate|assist|help)\b|(?:抱歉[，,。]?\s*)?(?:我无法|我不能)(?:翻译|协助|帮助))",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static string Review(string source,string text,ApiSettings settings,EmbeddedTextSyntax syntax)
    {
        if(source.Length==0||text.Length==0||source.Length>16384||text.Length>32768)return "";
        if(Answer.IsMatch(text.TrimStart())&&!Answer.IsMatch(source.TrimStart()))
            return UiLanguage.Text("可能含模型说明或拒绝回复，请核对。");
        if(source.Contains('\n')&&source.Any(char.IsAsciiDigit))
        {
            static string[] Labels(string s)=>Numbered.Matches(s).Select(m=>m.Groups["id"].Value).ToArray();
            var labels=Labels(source);
            if(labels.Length>=2&&!labels.SequenceEqual(Labels(text)))return UiLanguage.Text("多行编号缺失或顺序变化，请核对。");
        }
        if(source.Any(char.IsDigit)&&!GameTranslationLiterals.NumbersPreserved(source,text,settings,syntax))
            return UiLanguage.Text("译文中的数字有变化，请核对。");
        bool veryShort=source.Length>=40&&text.Length*6<source.Length;
        if(!veryShort&&!source.Equals(text,StringComparison.OrdinalIgnoreCase)&&!text.Contains('\n')&&
            !(text.Length>=18&&text.Any(char.IsAsciiLetter)))return "";
        string from=GameTranslationLiterals.Visible(source,syntax),to=GameTranslationLiterals.Visible(text,syntax);
        if(veryShort&&from.Count(char.IsLetter)>=40&&from.Count(char.IsLetter)>8*Math.Max(1,to.Count(char.IsLetter))
           &&from.Count(c=>c is '.' or '。' or '！' or '？' or '!' or '?')>=2)
            return UiLanguage.Text("译文很短，可能遗漏了部分内容。");
        if(!GameBrandNames.Keep(source,settings)&&TranslationLanguagePolicy.ShouldTranslate(from,settings)
           &&TranslationLanguageSpans.UnchangedEligibleText(from,to,settings,terms:settings.RequestTerms))
            return UiLanguage.Text("译文可能保留了未翻译的原句。");
        return "";
    }
}
