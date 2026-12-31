using W = System.Windows;
using WC = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeTranslationLibraryDialog
{
    private ApiSettings LanguageSettings()
    {
        var content=draft.Snapshot();
        return new ApiSettings {SourceLanguage=content.SourceLanguage,SourceLanguages=content.SourceLanguages,TargetLanguage=content.TargetLanguage};
    }

    private void SelectGames(bool supplement)
    {
        draft.PackIds=catalog.GameSelection(draft.PackIds,LanguageSettings(),supplement);
        search.Clear();
        filter.SelectedIndex=0;
        Render();
        if(cards.Parent is WC.ScrollViewer scroll) scroll.ScrollToTop();
    }

    internal static void Review(IWin32Window owner,TranslationPackCatalog catalog,TranslationContentEditorState state)
    {
        var cfg=state.Snapshot();
        var settings=new ApiSettings{SourceLanguage=cfg.SourceLanguage,SourceLanguages=cfg.SourceLanguages,TargetLanguage=cfg.TargetLanguage};
        var snapshot=new GlossaryReview(catalog.Resolve(state.PackIds),settings);
        using var dialog=new NativeDialogWindow("查词与冲突",1020,705);
        dialog.MinWidth=620;dialog.MinHeight=460;
        dialog.Content=ReviewContent(dialog,snapshot);
        dialog.ShowDialog(owner);
    }

    internal static WC.Grid ReviewContent(NativeDialogWindow dialog,GlossaryReview snapshot)
    {
        var caption=NativeDialogControls.Text("搜索原文或译文",18);
        caption.FontWeight=W.FontWeights.SemiBold;
        var find=NativeDialogControls.Input();find.Width=295;Identify(find,"ReviewQuery");
        var mode=NativeDialogControls.Choice(["全部","不同译法","重复同译"]);mode.Width=165;Identify(mode,"ReviewMode");
        var count=NativeDialogControls.Text("",14,false);
        var hit=NativeDialogControls.Text("",14,false);Identify(hit,"ReviewResult");
        hit.MaxHeight=55;hit.TextTrimming=W.TextTrimming.CharacterEllipsis;
        var header=NativeDialogControls.Column(caption,NativeDialogControls.Row(find,mode,count),hit);
        var table=ReadOnlyTable("ReviewRows",("原文",nameof(GlossaryReviewRow.Original),1.1),
            ("当前译文",nameof(GlossaryReviewRow.Translation),1),("优先词库",nameof(GlossaryReviewRow.From),1.15),
            ("其他词库与译文",nameof(GlossaryReviewRow.Alternatives),1.7));
        var footer=Done(dialog,"仅在本地检查已选词库，不调用翻译服务。实际回填还会检查游戏格式和手动术语。");
        var ordered=snapshot.Rows.OrderByDescending(r=>r.Conflict).ThenByDescending(r=>r.Others.Length)
            .ThenBy(r=>r.Original,StringComparer.OrdinalIgnoreCase).ToArray();
        void Refresh()
        {
            string query=find.Text.Trim();
            var shown=ordered.Where(r=>(mode.SelectedIndex switch {
                1=>r.Conflict,2=>!r.Conflict && r.Others.Length>0,_=>true}) && r.Matches(query)).ToArray();
            table.ItemsSource=shown;
            count.Text=UiLanguage.Format($"{shown.Length} / {ordered.Length} 条");
            hit.Text=query.Length==0 ? UiLanguage.Text("输入完整原文可查看直接命中的译文。") :
                snapshot.Lookup(find.Text) is {} value ? UiLanguage.Text("当前译文")+"   "+value :
                snapshot.ControlLabel(find.Text) is {} caption ? UiLanguage.FormatTemplate("仅限受支持的菜单控件 · {0}",caption) :
                UiLanguage.Text("没有整条命中。下方仅列出相关词条。");
        }
        find.TextChanged+=(_,_)=>Refresh();mode.SelectionChanged+=(_,_)=>Refresh();
        Refresh();
        return TablePage(header,table,footer);
    }
}
