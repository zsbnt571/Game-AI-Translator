using System.Drawing.Imaging;
using System.Text;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private string ShotLayoutPath => Path.Combine(Path.GetDirectoryName(_settingsPath)!, "screenshot-workspace.json");

    private void ImportShotImage()
    {
        using var dialog = new OpenFileDialog { Filter = UiLanguage.Text("图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp"), Title = UiLanguage.Text("打开需要翻译的图片") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { using var image = new Bitmap(dialog.FileName); CreateAndShowPreview(new CaptureResult(new Bitmap(image), PreviewMode.OcrAndTranslate)); }
        catch (Exception ex) { ShowFusionError(ex); }
    }
    private void OpenShotEditor() => OpenShotEditor(ScreenshotWorkspace.Selected);
    private void OpenShotEditor(SessionHistoryItem? selected)
    {
        try
        {
            if (selected is not { } item) return;
            if (item.OriginalPng.Length == 0) {new NativeSavedHistoryWindow(item).Show(this);}
            else OpenHistoryItem(item);
        }
        catch (Exception ex) { ShowFusionError(ex); }
    }
    private void RetranslateShot() => RetranslateShot(ScreenshotWorkspace.Selected);
    private void RetranslateShot(SessionHistoryItem? selected)
    {
        try
        {
            if (selected is { OriginalPng.Length: > 0 } item) OpenHistoryItem(item).TranslateFromWorkspace();
            else DesktopStatus = "此记录缺少原图，无法重新翻译。";
        }
        catch (Exception ex) { ShowFusionError(ex); }
    }
    private void CopyShotPane(IScreenshotPaneSession pane)
    {
        try
        {
            if (pane.IsImageView) { if (pane.CurrentBitmap is not { } image) return; ClipboardHelper.SetImage(image); }
            else { var text = pane.SelectedTextOrAll; if (text.Length == 0) return; ClipboardHelper.SetText(text); }
            DesktopStatus = "已复制。";
        }
        catch (Exception ex) { ShowFusionError(ex); }
    }
    private void ExportShotPane(IScreenshotPaneSession pane) => ExportShotPane(pane, ScreenshotWorkspace.Selected);
    private void ExportShotPane(IScreenshotPaneSession pane, SessionHistoryItem? selected)
    {
        if (selected is not { } item || (pane.IsImageView ? pane.CurrentBitmap is null : pane.CurrentText.Length == 0)) return;
        try
        {
            bool image = pane.IsImageView;
            using var snapshot = image ? new Bitmap(pane.CurrentBitmap!) : null;
            var text = pane.CurrentText;
            using var dialog = new SaveFileDialog { Filter = UiLanguage.Text(image ? "PNG 图片|*.png" : "文字文件|*.txt"), FileName = ScreenshotPaneLabels.ViewTitle(pane.View) + "-" + item.Timestamp.ToString("yyyyMMdd-HHmmss") + (image ? ".png" : ".txt") };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (image) snapshot!.Save(dialog.FileName, ImageFormat.Png); else File.WriteAllText(dialog.FileName, text, new UTF8Encoding(false));
            DesktopStatus = "已导出。";
        }
        catch (Exception ex) { ShowFusionError(ex); }
    }
    private async Task RefreshGalleryAsync()
    {
await ScreenshotWorkspace.RefreshAsync(); _historyThumbnailSide = ResolveHistoryThumbnailSide(); _historyThumbnailDecodeCount = ScreenshotWorkspace.History.DecodeCount;     }
    private void UpdateGalleryChrome()
    {
        var p = ScreenshotWorkspaceStyle.Palette;
        {
            ScreenshotWorkspace?.RefreshPresentation(); return;
        }
    }
    internal IReadOnlyDictionary<string, Rectangle> ScreenshotToolbarBoundsForSmoke() => WpfScreenshotView!.ToolbarBounds();
}

