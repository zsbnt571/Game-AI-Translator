namespace ScreenshotTranslationUiTester;

// The attempt history lives with its unresolved workspace issue. Resolving the issue
// removes the guard on the next run. Old issues have no fingerprint and grant a fresh try.
internal sealed partial class TranslationRequestBudget
{
    private string profile="";
    private string activeLocale="";
    private string? usagePath;
    private readonly Dictionary<string,TranslationWorkspaceStore.Issue> restored=new(StringComparer.Ordinal);
    internal void Attach(TranslationWorkspaceStore workspace,ApiSettings settings,EmbeddedTextSyntax syntax,
        string? locale,IEnumerable<TranslationWorkspaceStore.Issue> history,IReadOnlyDictionary<string,string> terms)
    {
        activeLocale=locale??"";
        usagePath=workspace.FilePath+".usage.json";
        profile=TranslationAttemptStatus.TextHash(System.Text.Json.JsonSerializer.Serialize(new{
            version=1,language=TranslationLanguagePolicy.Identity(settings),settings.TranslationProviderKind,endpoint=AiModelPrice.Fingerprint(settings),settings.Model,
            settings.TargetLanguage,settings.PreserveNumbers,settings.CustomTranslationPrompt,settings.AdvancedApiParameters,
            settings.CharacterGenderEnhancementEnabled,settings.ChoiceContextEnabled,settings.RefusalModel,syntax,locale=locale??""}));
        lock(gate)
        foreach(var item in history)
        {
            if(item.AutoCalls<=0||!ContentFailure(item.Code)||item.RetryScope!=profile||item.TermStamp!=TranslationGlossary.Stamp(terms,item.Source))continue;
            entries[item.Source]=new Entry{Sent=Math.Min(item.AutoCalls,4),LastBad=item.LastBad,Repeated=item.Repeated,
                Held=item.AutoCalls>=4||item.Repeated>=2?item.Code:null};
            restored[item.Source]=item;
        }
    }
    internal bool Restored(string source){lock(gate)return restored.ContainsKey(source);}
    internal TranslationWorkspaceStore.Issue Track(TranslationWorkspaceStore.Issue issue)
    {
        lock(gate)
        {
            if(!entries.TryGetValue(issue.Source,out var item))return issue;
            if(restored.TryGetValue(issue.Source,out var prior)&&item.Sent==prior.AutoCalls)return prior;
            if(!ContentFailure(issue.Code))return issue;
            var held=item.Held!=null||item.Sent>=4;
            return issue with {RetryScope=profile,AutoCalls=Math.Min(item.Sent,4),LastBad=item.LastBad,Repeated=item.Repeated,
                Reason=held?(issue.Soft?"已有可用译文，待校对。":"暂无可用译文。")+TranslationAttemptStatus.Reason(issue.Code)+
                    (item.Repeated>=2?"。连续两次结果相同，已暂停自动重试，可手动重试。":"。已达到自动重试上限，可手动重试。"):issue.Reason};
        }
    }
    private static bool ContentFailure(string code)=>TranslationAttemptStatus.ContentRejected(code);
    internal IDisposable Measure(IEnumerable<string> keys)
    {
        lock(gate)return TranslationRequestUsage.Begin(usagePath,keys.Distinct(StringComparer.Ordinal)
            .Select(k=>entries.TryGetValue(k,out var e)&&e.Sent+e.Previous>1).ToArray());
    }
}
