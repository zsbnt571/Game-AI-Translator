using System.Text;
using System.Text.RegularExpressions;
using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using D = System.Drawing;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfGameDisplayCheck : C.StackPanel, IDisposable
{
    private readonly C.TextBox expected = NativeDialogControls.Input("");
    private readonly C.TextBlock route = NativeDialogControls.Text(""), provenance = NativeDialogControls.Text(""),
        verdict = NativeDialogControls.Text(""), recognized = NativeDialogControls.Text("",localize:false);
    private readonly C.Image picture = new() { Stretch = M.Stretch.Uniform, MaxHeight = 330, VerticalAlignment = W.VerticalAlignment.Top };
    private readonly C.StackPanel findings = new() { VerticalAlignment = W.VerticalAlignment.Top };
    private readonly TestControlGrid verdictButtons = new(108, 3) { Margin = new(0, 6, 0, 6) };
    private readonly C.Button capture, import, read, zoom, same, broken, absent;
    private static readonly (string Code,string Name)[] OcrChoices=WpfTestWorkspace.Languages;
    private readonly C.ComboBox language = NativeDialogControls.Choice(OcrChoices.Select(x=>OcrRecognitionLanguages.Caption(x.Name,x.Code)));
    private readonly C.Expander details = new() { Margin = new(0, 6, 0, 0) };
    private D.Bitmap? frame;
    private CancellationTokenSource? operation;
    private string game = "", original = "", cached = "", manual = "";
    private string[]? lines;
    private bool disposed;
    private int gameNumber, request;
    private static string T(string text) => UiLanguage.Text(text);
    private static void Id(W.DependencyObject control, string id) => W.Automation.AutomationProperties.SetAutomationId(control, id);

    internal WpfGameDisplayCheck()
    {
        route.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");
        provenance.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");
        route.Margin = new(0, 2, 0, 8); Children.Add(route); Id(route, "TestGameFontRoute");
        Children.Add(NativeDialogControls.Text("预期显示的译文"));
        expected.Margin = new(0, 4, 0, 6); expected.MaxLength = 4096; Id(expected, "TestGameExpected"); Children.Add(expected);
        capture = NativeDialogControls.Button("截取所选游戏", () => _ = CaptureAsync(), true);
        import = NativeDialogControls.Button("选择已有截图", ChooseFile);
        zoom = NativeDialogControls.Button("查看原图", Zoom);
        Id(capture, "TestGameCapture"); Id(import, "TestGameImport"); Id(zoom, "TestGameZoom");
        Children.Add(TestControlGrid.Row(capture, import, zoom));
        Id(provenance, "TestGameFrameOrigin"); Children.Add(provenance);
        Id(picture, "TestGameFrame");
        var comparison = new TestControlGrid(330,2) { Margin = new(0, 6, 0, 0) };
        comparison.Children.Add(picture); comparison.Children.Add(findings); Children.Add(comparison);
        Id(verdict, "TestGameDisplayResult"); verdict.FontWeight = W.FontWeights.SemiBold;
        verdict.Margin = new(0, 6, 0, 4); findings.Children.Add(verdict);
        same = NativeDialogControls.Button("文字一致", () => Record("人工核对：这张图中的文字与预期一致。"));
        broken = NativeDialogControls.Button("看到乱码或方框", () => Record("人工核对：这张图中看到了乱码或方框。"));
        absent = NativeDialogControls.Button("画面没有这句", () => Record("人工核对：这张图中没有这句文字。"));
        Id(same, "TestGameSame"); Id(broken, "TestGameBroken"); Id(absent, "TestGameAbsent");
        foreach(var button in new[]{same,broken,absent}) { button.Margin=new(0); verdictButtons.Children.Add(button); }
        findings.Children.Add(verdictButtons);
        language.ItemTemplate = null;
        language.SelectedIndex = 0;
        language.DropDownOpened+=(_,_)=>{
            var selected=language.SelectedIndex;
            var labels=OcrChoices.Select(x=>OcrRecognitionLanguages.Caption(x.Name,x.Code)).ToArray();
            if(!language.Items.Cast<object>().Select(x=>x.ToString()).SequenceEqual(labels)){
                language.ItemsSource=labels;language.SelectedIndex=Math.Max(0,selected);
            }
        };
        read = NativeDialogControls.Button("识别截图文字", () => _ = ReadAsync());
        Id(read, "TestGameReadFrame"); Id(language, "TestGameOcrLanguage"); Id(recognized, "TestGameOcrLines");
        var body = new C.StackPanel();
        body.Children.Add(NativeDialogControls.Text("识别语言"));
        body.Children.Add(TestControlGrid.Row(language, read)); body.Children.Add(recognized);
        details.Header = TestControlGrid.Heading("本机文字识别"); details.Content = body; Id(details, "TestGameOcr"); findings.Children.Add(details);
        expected.TextChanged += (_, _) => { manual = ""; Render(); };
        language.SelectionChanged += (_, _) => {
            Stop();lines=null;
            recognized.Text=language.SelectedIndex>=0 && OcrRecognitionLanguages.Missing(OcrChoices[language.SelectedIndex].Code)
                ?UiLanguage.Text(OcrRecognitionLanguages.Help):"";
            Render();
        };
        UiLanguage.LanguageChanged += Changed;
        Render();
    }

    internal void SetGame(string path)
    {
        if (string.Equals(path, game, StringComparison.OrdinalIgnoreCase)) return;
        Stop(); game = path; int number = ++gameNumber;
        ClearFrame(); original = cached = ""; expected.Clear(); route.Text = ""; Render();
        if (game.Length > 0) _ = DescribeGameAsync(path, number);
    }

    private async Task DescribeGameAsync(string path, int number)
    {
        try
        {
            var info = await Task.Run(() =>
            {
                var gameInfo = GameDetector.Detect(path);
                return (gameInfo.Engine, capability: GameFontCapabilities.ForGame(gameInfo));
            });
            if (disposed || number != gameNumber) return;
            route.Text = LibraryDisplayText.Engine(info.Engine) + " · " + T(info.capability.Limitation.Length > 0 ? info.capability.Limitation :
                info.capability.Live ? "此游戏支持实时更换字体。" : "字体将在下次启动时应用。");
        }
        catch (Exception e) { if (!disposed && number == gameNumber) route.Text = SafeDiagnosticOutput.ExceptionSummary(e); }
    }

    internal void SetLine(string source, string saved)
    {
        if (source == original && saved == cached) return;
        original = source; cached = saved; manual = ""; expected.Text = saved; Render();
    }

    private void ClearFrame()
    {
        frame?.Dispose(); frame = null; picture.Source = null; lines = null; manual = "";
        provenance.Text = ""; recognized.Text = "";
    }

    private void UseFrame(D.Bitmap pixels, string label)
    {
        try
        {
            var image = WpfDrawing.Image(pixels);
            ClearFrame(); frame = pixels; picture.Source = image;
            provenance.Text = label + $"  ·  {pixels.Width} × {pixels.Height}";
        }
        catch { if (frame != pixels) pixels.Dispose(); throw; }
        Render();
    }

    private void ChooseFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PNG / JPEG / BMP|*.png;*.jpg;*.jpeg;*.bmp", CheckFileExists = true };
        if (dialog.ShowDialog(W.Window.GetWindow(this)) == true) LoadFile(dialog.FileName);
    }

    internal void LoadFile(string file)
    {
        Stop(); ClearFrame();
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > 64L * 1024 * 1024) throw new InvalidDataException(T("图片过大，请选择游戏窗口截图。"));
            using var image = D.Image.FromStream(stream);
            if ((long)image.Width * image.Height > 32_000_000) throw new InvalidDataException(T("图片过大，请选择游戏窗口截图。"));
            UseFrame(new D.Bitmap(image), T("手动选择的图片") + " · " + Path.GetFileName(file));
        }
        catch (Exception e) { provenance.Text = SafeDiagnosticOutput.ExceptionSummary(e); Render(); }
    }

    private async Task CaptureAsync()
    {
        if (game.Length == 0 || operation is not null) return;
        using var cancel = new CancellationTokenSource(); operation = cancel; int key = ++request;
        string selected = game; ClearFrame(); provenance.Text = T("正在查找游戏窗口…"); Render();
        try
        {
            var found = await Task.Run(() => GameLibraryWindowIdentity.Find(selected), cancel.Token);
            if (key != request || disposed) return;
            if (found.Target is not { } target || !GameLibraryWindowIdentity.Matches(target))
            {
                provenance.Text = T(found.Code == "process-not-found" ? "未找到游戏窗口。可在标题或设置菜单截图，也可选择已有截图。" : found.Message);
                return;
            }
            var captureResult = await GameWindowCover.CaptureReviewFrameAsync(target, cancel.Token);
            if (key != request || disposed) { captureResult.Image?.Dispose(); return; }
            if (captureResult.Image is null) { provenance.Text = T(captureResult.Message); return; }
            if (!GameLibraryWindowIdentity.Matches(target)) { captureResult.Image.Dispose(); provenance.Text = T("游戏窗口已变化，请重新截取。"); return; }
            UseFrame(captureResult.Image, T("从所选游戏窗口截取") + " · " + DateTime.Now.ToString("T"));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e) { if (key == request && !disposed) provenance.Text = SafeDiagnosticOutput.ExceptionSummary(e); }
        finally { if (key == request && !disposed) { operation = null; Render(); } }
    }

    private async Task ReadAsync()
    {
        if (frame is null || operation is not null) return;
        using var cancel = new CancellationTokenSource(); operation = cancel; int key = ++request;
        string lang = OcrChoices[Math.Max(0, language.SelectedIndex)].Code;
        using var snapshot = new D.Bitmap(frame);
        recognized.Text = T("正在本机识别截图…"); lines = null; Render();
        try
        {
            var words = await Task.Run(() => new OcrService().ReadFrameLinesAsync(snapshot, lang, cancel.Token), cancel.Token);
            if (disposed || key != request) return;
            lines = words;
            recognized.Text = words.Length == 0 ? T("未识别到文字。") : string.Join(Environment.NewLine, words.Take(100));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e) { if (key == request && !disposed) recognized.Text = SafeDiagnosticOutput.ExceptionSummary(e); }
        finally { if (key == request && !disposed) { operation = null; Render(); } }
    }

    // Keep punctuation, case, script and line boundaries. Windows OCR sometimes separates adjacent CJK glyphs.
    private static readonly Regex CjkSpace = new(@"(?<=[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsHangulSyllables}])\s+(?=[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsHangulSyllables}])");
    internal static bool MatchesLine(string text, IEnumerable<string> recognizedLines)
    {
        static string Normalize(string value)
        {
            try { return CjkSpace.Replace(value.Trim().Normalize(NormalizationForm.FormC), ""); }
            catch (ArgumentException) { return ""; }
        }
        string expected = Normalize(text);
        return expected.Length > 0 && !expected.Contains('\uFFFD') && recognizedLines.Any(line => Normalize(line) == expected);
    }

    private void Record(string result)
    {
        if (frame is null || string.IsNullOrWhiteSpace(expected.Text)) return;
        manual = result; Render();
    }

    private void Render()
    {
        bool hasText = !string.IsNullOrWhiteSpace(expected.Text), ready = frame is not null;
        capture.IsEnabled = game.Length > 0 && operation is null;
        import.IsEnabled = operation is null; zoom.IsEnabled = ready;
        same.IsEnabled = broken.IsEnabled = absent.IsEnabled = hasText && ready;
        picture.Visibility = details.Visibility = verdictButtons.Visibility = zoom.Visibility = ready ? W.Visibility.Visible : W.Visibility.Collapsed;
        read.IsEnabled = ready && operation is null;
        string result = manual.Length > 0 ? T(manual) :
            !ready ? T("尚无画面。截取游戏窗口或选择已有截图。") :
            !hasText ? T("请选择一条已有译文，或输入画面上应出现的文字。") :
            lines is null ? T("请在截图中核对这句文字。") :
            MatchesLine(expected.Text, lines) ? T("本机识别在这张图中找到了整句译文。") :
            MatchesLine(original, lines) ? T("本机识别找到了原文，尚未找到整句译文。") :
            T("本机识别未找到整句译文，请看原图核对。");
        if (expected.Text.Contains('\uFFFD')) result = T("预期文字已含替换符号（�），请先检查译文本身。") + " " + result;
        verdict.Text = result;
    }

    private void Zoom()
    {
        if (picture.Source is not { } image) return;
        var full = new C.Image { Source = image, Stretch = M.Stretch.None, HorizontalAlignment = W.HorizontalAlignment.Left, VerticalAlignment = W.VerticalAlignment.Top };
        new W.Window { Title = T("查看原图"), Owner = W.Window.GetWindow(this), Width = 900, Height = 600,
            WindowStartupLocation = W.WindowStartupLocation.CenterOwner, Content = new C.ScrollViewer { Content = full,
            HorizontalScrollBarVisibility = C.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto } }.ShowDialog();
    }

    private void Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => Changed(sender, e)); return; }
        if (disposed) return; Render();
        if (game.Length > 0) _ = DescribeGameAsync(game, ++gameNumber);
    }

    internal void Stop()
    {
        request++;
        if (operation is not null && !disposed)
        {
            if (frame is null) provenance.Text = "";
            else if (lines is null) recognized.Text = "";
        }
        operation?.Cancel(); operation = null;
        if (!disposed) Render();
    }
    public void Dispose()
    {
        disposed = true; UiLanguage.LanguageChanged -= Changed;
        Stop(); ClearFrame();
    }
}
