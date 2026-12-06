namespace ScreenshotTranslationUiTester;

internal static class TermImpactDialog
{
    internal static async Task<TranslationReviewHistory.Entry?> EditAsync(IWin32Window owner, TranslationWorkspaceStore store,
        ApiSettings settings, EmbeddedTextSyntax syntax, IReadOnlyDictionary<string,(string Kind,string Localized,bool Keep)> choices,
        string source, string target, bool? toggle=null, Func<bool>? isClosed=null)
    {
        var plan = await Task.Run(() => store.PrepareNames(settings,syntax,store.ReadAutomaticForNames(settings,syntax),choices,toggle,preview:true));
        if (isClosed?.Invoke()==true || !Confirm(owner,source,target,plan)) return null;
        return await Task.Run(() => {
            var automatic=store.ReadAutomaticForNames(settings,syntax);
            var doc=store.Snapshot(true);
            foreach(var row in plan.Impact)
            {
                var current=doc.Manual.GetValueOrDefault(row.Source) ?? automatic.GetValueOrDefault(row.Source,"");
                if(current!=row.Before) throw new IOException("名称或译文已更新，请刷新再试。");
            }
            return plan.Commit();
        });
    }

    internal static bool Confirm(IWin32Window owner, string source, string target, TranslationWorkspaceStore.NamePlan plan)
    {
        using var dialog = new NativeDialogWindow("译名修改预览", 960, 640);
        var grid = new NativeRecordGrid(("原文",36), ("改前",24), ("改后",24), ("状态",16));
        grid.LocalizeColumns(3);
        var records = plan.Impact.Select(line => {
            var row = new NativeRecordRow(4) {Tag=line};
            row.Cells[0].Value = line.Source;
            row.Cells[1].Value = line.Before;
            row.Cells[2].Value = line.After;
            row.Cells[3].Localized = true;
            row.Cells[3].Value = line.Status;
            return row;
        }).ToArray();
        grid.Rows.Replace(records);
        var panel = new System.Windows.Controls.DockPanel();
        var heading = NativeDialogControls.Text(source + " → " + target + Environment.NewLine +
            UiLanguage.FormatTemplate("相关原句 {0:N0} 条，手动更正将保留。", records.Length));
        System.Windows.Controls.DockPanel.SetDock(heading, System.Windows.Controls.Dock.Top);
        panel.Children.Add(heading);
        var detail = NativeDialogControls.Input("", multiline:true, readOnly:true);
        detail.MinHeight = 70;
        detail.MaxHeight = 160;
        System.Windows.Controls.DockPanel.SetDock(detail, System.Windows.Controls.Dock.Bottom);
        panel.Children.Add(detail);
        grid.SelectionChanged += (_,_) => {
            if (grid.CurrentRow?.Tag is TranslationWorkspaceStore.ImpactLine line)
                detail.Text = line.Source + Environment.NewLine + UiLanguage.Text("改前") + "  " + line.Before +
                    Environment.NewLine + UiLanguage.Text("改后") + "  " + line.After;
        };
        panel.Children.Add(grid.View);
        dialog.Content = NativeDialogControls.Layout(panel, NativeDialogControls.Row(
            dialog.ResultButton("取消", DialogResult.Cancel), dialog.ResultButton("保存统一译名", DialogResult.OK, true)), scroll:false);
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }
}
