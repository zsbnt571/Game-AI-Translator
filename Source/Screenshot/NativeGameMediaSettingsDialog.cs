using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using A = System.Windows.Automation.AutomationProperties;

namespace ScreenshotTranslationUiTester;

internal sealed class NativeGameMediaSettingsDialog : NativeDialogWindow
{
    internal NativeGameMediaSettingsDialog(GameMediaPreferences current, Func<GameMediaPreferences,string?> save,
        Action<bool>? capture = null) : base("快捷键设置", 560, 310)
    {
        var editor = new WpfMediaShortcutEditor(current, save, capture, saved =>
            Finish(saved ? System.Windows.Forms.DialogResult.OK : System.Windows.Forms.DialogResult.Cancel));
        Content = new C.ScrollViewer { Content = editor, Padding = new(20), VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto };
    }
}

internal sealed class WpfMediaShortcutEditor : C.StackPanel
{
    private readonly C.Button screenshot, recording, report;
    private readonly C.TextBlock message = NativeDialogControls.Text("");
    private readonly Action<bool>? capture;
    private GameMediaPreferences draft;
    private C.Button? listening;

    internal WpfMediaShortcutEditor(GameMediaPreferences current, Func<GameMediaPreferences,string?> save,
        Action<bool>? capture, Action<bool> finish)
    {
        this.capture = capture;
        draft = current;
        screenshot = AddRow("截图", "MediaScreenshot", MediaShortcut.Screenshot);
        recording = AddRow("开始／停止录像", "MediaRecording", MediaShortcut.Recording);
        report = AddRow("保存翻译报告", "MediaReport", MediaShortcut.Report);
        var defaults = NativeDialogControls.Button("恢复默认", () => { StopListening(); draft = GameMediaPreferences.Default; Refresh(); });
        var cancel = NativeDialogControls.Button("取消", () => { StopListening(); finish(false); });
        var apply = WpfThemeResources.Button("保存", "check", () =>
        {
            StopListening();
            try
            {
                draft.Validate();
                if (save(draft) is { } error) { Status(error); return; }
                finish(true);
            }
            catch (Exception ex) { Status(UiOperationText.Error(ex)); }
        }, true);
        A.SetAutomationId(apply, "MediaSettingsSave");
        A.SetAutomationId(cancel, "MediaSettingsCancel");
        A.SetAutomationId(defaults, "MediaSettingsDefaults");
        A.SetAutomationId(message, "MediaSettingsStatus");
        message.Margin = new(0, 3, 0, 6);
        Children.Add(message);
        Children.Add(WpfActionLayout.Row(apply, cancel, defaults));
        Unloaded += (_, _) => StopListening();
        Refresh();
    }

    private C.Button AddRow(string title, string id, MediaShortcut action)
    {
        var label = NativeDialogControls.Text(title);
        label.Width = 112;
        var key = NativeDialogControls.Button("", () => Begin(action));
        key.MinWidth = 170;
        key.ToolTip = UiLanguage.Text("修改快捷键");
        A.SetAutomationId(key, id + "Key");
        I.Keyboard.AddLostKeyboardFocusHandler(key, (_, _) => { if (listening == key) StopListening(); });
        key.PreviewKeyDown += (_, e) =>
        {
            if (listening != key) return;
            e.Handled = true;
            var pressed = e.Key == I.Key.System ? e.SystemKey : e.Key;
            if (pressed == I.Key.Escape) { StopListening(); return; }
            var vk = (Keys)I.KeyInterop.VirtualKeyFromKey(pressed);
            if (e.IsRepeat || MainForm.IsModifierTrigger(vk)) return;
            var value = GameMediaPreferences.FromKey(vk, I.Keyboard.Modifiers);
            if (!GameMediaPreferences.ValidBinding(value)) { Status(GameMediaPreferences.KeyHint); return; }
            Assign(action, value);
        };
        var clear = NativeDialogControls.Button("清除", () => Assign(action, new()));
        A.SetAutomationId(clear, id + "Clear");
        var row = WpfActionLayout.Row(label, key, clear);
        row.Margin = new(0, 0, 0, 5);
        Children.Add(row);
        return key;
    }

    private void Begin(MediaShortcut action)
    {
        var key = action switch { MediaShortcut.Screenshot=>screenshot, MediaShortcut.Recording=>recording, _=>report };
        if (listening == key) return;
        StopListening();
        key.Focus();
        listening = key;
        capture?.Invoke(true);
        Refresh();
    }

    private void Assign(MediaShortcut action, InputBinding value)
    {
        StopListening();
        draft = draft.With(action,value);
        Refresh();
    }

    private void StopListening()
    {
        if (listening is null) return;
        listening = null;
        capture?.Invoke(false);
        Refresh();
    }

    private void Refresh()
    {
        void Show(C.Button key, InputBinding value)
        {
            string text = listening == key ? "按下快捷键，Esc 取消" : value.IsEmpty ? "已关闭" : value.DisplayName;
            WpfUiLanguage.Property(key, C.ContentControl.ContentProperty, text);
        }
        Show(screenshot, draft.Screenshot);
        Show(recording, draft.Recording);
        Show(report, draft.Report);
        Status("");
    }

    private void Status(string text)
    {
        message.Text = UiLanguage.Text(text);
        message.Visibility = text.Length > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
    }
}
