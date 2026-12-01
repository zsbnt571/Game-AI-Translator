namespace ScreenshotTranslationUiTester;

internal sealed record TranslationCoverage(int Known,int Ready,int Prepare,int InPlay,int Wait,int OtherLanguage,int Unclassified,int Unneeded=0)
{
    internal static TranslationCoverage Count(IReadOnlySet<string> resources,IReadOnlySet<string> observed,
        IReadOnlySet<string> admitted,IReadOnlySet<string> ignored,IReadOnlySet<string> waiting,IReadOnlySet<string> excluded,int ready)
    {
        int found=0,skip=0,live=0,wait=0,other=0,unknown=0;
        foreach(var text in resources.Concat(observed.Where(s=>!resources.Contains(s))))
        {
            found++;
            if(admitted.Contains(text)||observed.Contains(text))live++;
            else if(ignored.Contains(text))skip++;
            else if(excluded.Contains(text))other++;
            else if(waiting.Contains(text))wait++;
            else unknown++;
        }
        int done=Math.Clamp(ready,0,live);
        return new(found,done,0,live-done,wait,other,unknown,skip);
    }
    internal int Remaining=>Prepare+InPlay+Wait+Unclassified;
    internal string Summary=>Known==0?UiLanguage.Text("尚未读到原文。"):Remaining==0
        ?UiLanguage.FormatTemplate("能读到的原文都翻好了，共 {0} 句。",Ready.ToString("N0"))
        :UiLanguage.FormatTemplate("还有 {0} 句没翻，已翻 {1} 句。",Remaining.ToString("N0"),Ready.ToString("N0"));
    internal string Reasons=>string.Join(" · ",new[]{
        Wait>0?UiLanguage.FormatTemplate("有 {0} 句还不能确定是不是当前语言。确认游戏语言，或在游戏里看到原文后，就会开始翻译。",Wait.ToString("N0")):"",
        Reason("其他问题",Unclassified),Reason("其他语言，无需翻译",OtherLanguage),Reason("无需翻译或已跳过",Unneeded)
    }.Where(s=>s.Length>0));
    private static string Reason(string label,int count)=>count>0?UiLanguage.Text(label)+" "+count.ToString("N0"):"";
}
