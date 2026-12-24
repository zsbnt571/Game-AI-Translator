namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{

    private static readonly string[] SettingsDescriptions =
    [
        "选择舒适的主题、字体和游戏封面。",
        "设置界面语言、游戏启动方式和关闭行为。",
        "管理截图、预览和游戏内扫描的快捷键。",
        "管理 API 连接，以及独立保存的翻译内容。",
        "设置文字识别与翻译图片的处理方式。",
        "调整截图结果的默认内容、窗口和文字。",
        "管理截图记录的保留方式与会话缓存。",
        "设置游戏图片来源、最近记录和本地化名称。",
        "查看数据位置，或选择新的存储文件夹。",
        "查看使用说明、版本信息和诊断入口。"
    ];
    private void UpdateSettingsSaveState(string? message=null)
    {
            _nativeSettingsStatus = message ?? (_lastSettingsCategory == 3 ? "API 方案与翻译内容分别保存" : _settingsDirty ? "有未保存的修改" : "设置已保存");
            NativeSettingsStatusChanged?.Invoke();     }
}

internal static class SettingsColors
{
    // Existing day-mode SecondaryText is too pale for small form descriptions.
    internal static Color Muted=>UiTheme.Current.Main.GetBrightness()>.5f?Color.FromArgb(77,94,119):Color.FromArgb(185,199,217);
    internal static double Contrast(Color a,Color b)
    {
        static double L(Color c){static double V(byte n){double v=n/255d;return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);}return .2126*V(c.R)+.7152*V(c.G)+.0722*V(c.B);}
        double x=L(a),y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    internal static Color PrimaryFill
    {
        get{var c=UiTheme.Current.Accent;while(Contrast(Color.White,c)<5)c=Color.FromArgb((int)(c.R*.9),(int)(c.G*.9),(int)(c.B*.9));return c;}
    }
    internal static Color AccentText=>UiTheme.Current.Main.GetBrightness()>.5f?PrimaryFill:UiTheme.Current.Accent;
    internal static void Apply(Control root)
    {
        foreach(var c in UiLayoutBatch.Walk(root))
        {
            var section=c is SettingsSection||HasSectionParent(c);var p=UiTheme.Current;
            if(c is FusionNavigation)c.BackColor=p.Main;
            if(c is SettingsPage or TextBoxBase or ComboBox)SettingsNativeTheme.Apply(c);
            if(section&&c is not Button&&c is not ComboBox&&c is not TextBoxBase&&c is not NumericUpDown)c.BackColor=p.Secondary;
            if(c is SettingsInputFrame frame){frame.BackColor=p.Secondary;frame.Field.BackColor=p.Secondary;}
            if(c is Label label&&(c is SettingsNote||c.Name=="SettingsHelp"||c.Name=="SettingsSaveState"))label.ForeColor=Muted;
            if(c is GameActionButton action&&action.Name=="SaveDesktopSettings")action.PrimaryFill=PrimaryFill;
            if(c is Button b&&Equals(b.Tag,"settings-primary")){b.BackColor=PrimaryFill;b.ForeColor=Color.White;b.FlatAppearance.MouseOverBackColor=ControlPaint.Dark(PrimaryFill,.08f);}
        }
    }
    private static bool HasSectionParent(Control c){for(var p=c.Parent;p is not null;p=p.Parent)if(p is SettingsSection)return true;return false;}
}
