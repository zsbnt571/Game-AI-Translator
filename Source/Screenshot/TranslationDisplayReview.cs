namespace ScreenshotTranslationUiTester;

// Used for a deliberate library review. Rendering and review share the same catalogue matcher.
internal static class TranslationDisplayReview
{
    internal static TranslationReviewHistory.Line? Inspect(string shown,string previous,
        DisplayDecorationIndex index,IReadOnlyDictionary<string,string> effective,IReadOnlyDictionary<string,string> manual,
        IReadOnlySet<string>? menuOptions=null,EmbeddedTextSyntax syntax=EmbeddedTextSyntax.Generic,bool unreal=false)
    {
        if(manual.ContainsKey(shown))return null;
        if(shown!=previous&&shown.Length<=360&&(TranslationLanguagePolicy.IsLanguageChoice(shown)||menuOptions?.Contains(shown)==true))
            return new(shown,previous,shown,Reason:"语言选项保留原文");
        if(index.Find(shown) is not {} match||!effective.TryGetValue(match.Source,out var whole)
            ||string.IsNullOrWhiteSpace(whole)||whole==match.Source&&!manual.ContainsKey(match.Source))return null;
        string projected=match.Render(whole);
        if(projected==previous||!TranslationWorkspaceStore.Valid(shown,projected,syntax,unreal))return null;
        return new(shown,previous,projected,Reason:"沿用原句译文及显示装饰");
    }

    internal static void Apply(string exe,ApiSettings settings,TranslationWorkspaceStore store,string layer,
        TranslationReviewHistory.Line[] lines,EmbeddedTextSyntax syntax)
    {
        if(lines.Length==0)return;
        var document=store.Snapshot(true);
        if(lines.Any(l=>document.Manual.ContainsKey(l.Source)||l.Before==null||l.After==null))
            throw new IOException("手动译文或原有内容已变化，请重新检查。");
        foreach(var group in lines.GroupBy(l=>l.Reason??"沿用原句译文及显示装饰"))
        {
            var edits=group.ToArray();
            switch(layer)
            {
                case "prepared":
                    var updates=edits.ToDictionary(l=>l.Source,l=>new CatalogTranslationPreparation.RevisionPair(l.Before!,l.After!,l.Reason));
                    if(CatalogTranslationPreparation.ReconcilePrepared(exe,settings,updates,document,document,group.Key,syntax:syntax).Updated!=edits.Length)
                        throw new IOException("预译记录已变化，请重新检查。");
                    break;
                case "export": GameTranslationFiles.ReviewNames(exe,settings,store,edits,group.Key);break;
                case "display":
                case "native": GameNameCacheReview.Write(exe,settings,store,layer,edits,group.Key);break;
                default: throw new ArgumentOutOfRangeException(nameof(layer));
            }
        }
    }
}
