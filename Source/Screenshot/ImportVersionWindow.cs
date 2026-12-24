namespace ScreenshotTranslationUiTester;

internal sealed class ImportVersionWindow:NativeDialogWindow
{
    internal ImportVersionWindow(RecentGame added,RecentGame prior)
        :base("可能是同一款游戏，要沿用旧版资料吗？",800,410)
    {
        Content=NativeDialogControls.Layout(NativeDialogControls.Column(
            NativeDialogControls.Text(prior.Name+"\n"+prior.ExePath+"\n→ "+added.ExePath,localize:false),
            NativeDialogControls.Text("未找到可沿用的译文。可复制封面、标签和翻译设置，或将新路径接到原记录。游戏存档不会迁移。")),
            NativeDialogControls.Row(ResultButton("不同游戏",System.Windows.Forms.DialogResult.Cancel),
            ResultButton("保留两版并复制资料",System.Windows.Forms.DialogResult.No),
            ResultButton("接到原记录",System.Windows.Forms.DialogResult.Yes)));
    }
    internal ImportVersionWindow(RecentGame added,TranslationVersionSuggestions.Upgrade match)
        :base("可能是同一款游戏，要使用原来的译文吗？",790,400)
    {
        var info=match.Counts;
        string message=UiLanguage.FormatTemplate("原文共 {0} 句，可沿用 {1} 句，待翻 {2} 句。",
            info.Total,info.Available,info.Total-info.Available);
        Content=NativeDialogControls.Layout(NativeDialogControls.Column(
            NativeDialogControls.Text(match.Prior.Name+" · "+match.Edition.Name+"\n"+match.Prior.ExePath+"\n→ "+added.ExePath,localize:false),
            NativeDialogControls.Text(message,localize:false)),
            NativeDialogControls.Row(ResultButton("不同游戏",System.Windows.Forms.DialogResult.Cancel),
            ResultButton("保留并关联两个版本",System.Windows.Forms.DialogResult.No),
            ResultButton("接到原记录",System.Windows.Forms.DialogResult.Yes)));
    }
}
