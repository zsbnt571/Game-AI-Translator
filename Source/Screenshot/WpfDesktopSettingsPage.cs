using System.ComponentModel;
using System.Globalization;
using W = System.Windows;
using WC = System.Windows.Controls;
using WD = System.Windows.Data;
using WI = System.Windows.Input;

namespace ScreenshotTranslationUiTester;

// Native preference pages bind to the draft, never to hidden Forms controls.
internal sealed partial class WpfDesktopSettingsPage : IDisposable
{
    private readonly IDesktopSettingsHost host;
    private readonly DesktopSettingsDraft state;
    private readonly List<Action> refresh = [];
    private readonly List<Action> detach = [];
    private WC.StackPanel section = null!;
    private readonly string pageSaveHint;
    internal WpfAppearanceEditor168? AppearanceEditor {get;private set;}
    internal WC.StackPanel Content { get; } = new();
    internal static bool Supports(int page) => page is 0 or 1 or 2 or 4 or 5 or 6 or 7 or 8 or 9;

    internal WpfDesktopSettingsPage(IDesktopSettingsHost host, int page, bool interactive=false)
    {
        this.host = host; state = host.DesktopDraft;
        pageSaveHint = page is 0 or 1 or 2 or 4 or 5 or 6 ? "修改后保存" : page == 7 ? "立即保存" : "";
        var heading = Text(host.WpfSettingsNames[page], false); heading.FontSize = 26; heading.FontWeight = W.FontWeights.Bold;
        heading.Margin = new(0, 0, 0, 8); Content.Children.Add(heading);
        var description = Text(host.NativeSettingsDescription(page)); description.Margin = new(0, 0, 0, 16); Content.Children.Add(description);
        switch (page)
        {
            case 0: Appearance(interactive); break;
            case 1: General(); break;
            case 2: Shortcuts(); break;
            case 4: Capture(); break;
            case 5: Preview(); break;
            case 6: History(); break;
            case 7: Artwork(); break;
            case 8: Storage(); break;
            case 9: Help(); break;
        }
        Refresh();
    }
    internal void Refresh() { foreach (var action in refresh) action(); }
    private void Section(string title, string? behavior = null)
    {
        section = new(); var heading = Text(title, false);
        refresh.Add(() => heading.Text = WpfSettingsLayout.Text(title)); heading.FontWeight = W.FontWeights.Bold; heading.FontSize = 17;
        heading.Margin = new(0, 0, 14, 0);
        var header = new WC.WrapPanel { Margin = new(0, 0, 0, 12) };
        var marker = new WC.Border { Width = 3, Height = 17, Margin = new(0,0,10,0), CornerRadius = new(2), VerticalAlignment = W.VerticalAlignment.Center };
        marker.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Accent");
        header.Children.Add(marker);
        header.Children.Add(heading);
        behavior ??= pageSaveHint;
        if (behavior.Length > 0)
        {
            string hint = behavior; var badge = Text(hint); badge.FontSize = 12; badge.VerticalAlignment = W.VerticalAlignment.Center;
            refresh.Add(() => badge.Text = WpfSettingsLayout.Text(hint)); var badgeFrame = new WC.Border { Child = badge, Padding = new(8,3,8,3), CornerRadius = new(6) };
            badgeFrame.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Control");
            header.Children.Add(badgeFrame);
        }
        section.Children.Add(header);
        var card = new WC.Border { Child = section, CornerRadius = new(8), Padding = new(18, 16, 18, 4), BorderThickness = new(1), Margin = new(0, 0, 0, 12) };
        card.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Secondary"); card.SetResourceReference(WC.Border.BorderBrushProperty, "Fusion.Border"); Content.Children.Add(card);
    }
    private void Row(string label, W.FrameworkElement value)
    {
        var row = new WpfSettingsFieldRow { Margin = new(0, 0, 0, label.Length == 0 ? 10 : 12) };
        row.ColumnDefinitions.Add(new() { Width = new(206) }); row.ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) });
        var title = Text(label, false); title.Margin = new(0, 6, 16, 0);
        row.Children.Add(title); WC.Grid.SetColumn(value, 1); row.Children.Add(value); section.Children.Add(row);
        if (label.Length > 0) refresh.Add(() => W.Automation.AutomationProperties.SetName(value, UiLanguage.Text(label)));
    }
    private WC.TextBlock Text(string text, bool muted = true, bool localize = true)
    {
        var view = new WC.TextBlock { TextWrapping = W.TextWrapping.Wrap };
        view.SetResourceReference(WC.TextBlock.ForegroundProperty, muted ? "Fusion.Muted" : "Fusion.Text");
        refresh.Add(() => view.Text = localize ? UiLanguage.Text(text) : text); return view;
    }
    private WC.TextBlock DynamicText(Func<string> text, bool localize = true)
    {
        var view = new WC.TextBlock { TextWrapping = W.TextWrapping.Wrap }; view.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
        refresh.Add(() => view.Text = localize ? UiLanguage.Text(text()) : text()); return view;
    }
    private static void Identify(W.DependencyObject view, string id) => W.Automation.AutomationProperties.SetAutomationId(view, id);
    private void Watch(string property, Action update)
    {
        var field = state.Field(property); PropertyChangedEventHandler handler = (_, _) => update(); field.PropertyChanged += handler;
        detach.Add(() => field.PropertyChanged -= handler); update();
    }
    private T Get<T>(string property) => state.Get<T>(property);
    private WC.CheckBox Check(string text, string property)
    {
        var view = new WC.CheckBox { MinHeight = 30, Margin = new(0, 0, 12, 4), VerticalContentAlignment = W.VerticalAlignment.Center };
        Identify(view, property); view.SetBinding(WC.Primitives.ToggleButton.IsCheckedProperty, new WD.Binding(nameof(SettingValue.Value)) { Source = state.Field(property), Mode = WD.BindingMode.TwoWay, UpdateSourceTrigger = WD.UpdateSourceTrigger.PropertyChanged });
        refresh.Add(() => { view.Content = new WC.TextBlock { Text = UiLanguage.Text(text), TextWrapping = W.TextWrapping.Wrap }; W.Automation.AutomationProperties.SetName(view, UiLanguage.Text(text)); }); return view;
    }
    private WC.CheckBox CheckAction(string text, Func<bool> read, Action<bool> write)
    {
        var view = new WC.CheckBox { MinHeight = 30, VerticalContentAlignment = W.VerticalAlignment.Center }; bool syncing = false;
        refresh.Add(() => { syncing = true; view.Content = new WC.TextBlock { Text=UiLanguage.Text(text),TextWrapping=W.TextWrapping.Wrap }; W.Automation.AutomationProperties.SetName(view,UiLanguage.Text(text)); view.IsChecked = read(); syncing = false; });
        view.Checked += (_, _) => { if (!syncing) write(true); }; view.Unchecked += (_, _) => { if (!syncing) write(false); }; return view;
    }
    private WC.ComboBox Choice(string property, string[] labels)
    {
        var type = state.Field(property).Property.PropertyType;
        object[] values = type.IsEnum ? Enum.GetValues(type).Cast<object>().Take(labels.Length).ToArray() : labels.Cast<object>().ToArray();
        var view = Choice(property, () => Get<object>(property), value => state.Set(property, value), () => values.Select((value, i) => new ChoiceItem(value, UiLanguage.Text(labels[i]))).ToArray());
        Watch(property, () => view.SelectedValue = Get<object>(property)); return view;
    }
    private WC.ComboBox Choice(string id, Func<object> read, Action<object> write, Func<ChoiceItem[]> items)
    {
        var view = new WC.ComboBox { MinHeight = 36, Width = 320, HorizontalAlignment = W.HorizontalAlignment.Left, SelectedValuePath = nameof(ChoiceItem.Value) };
        Identify(view, id); bool syncing = false;
        refresh.Add(() => { syncing = true; try { var choices = items(); if (!view.Items.Cast<ChoiceItem>().SequenceEqual(choices)) view.ItemsSource = choices; view.SelectedValue = read(); } finally { syncing = false; } });
        view.SelectionChanged += (_, _) => { if (!syncing && view.SelectedValue is { } value) write(value); };
        view.PreviewMouseWheel += (_, e) => { if (!view.IsDropDownOpen) ScrollPage(view, e); }; return view;
    }
    private W.FrameworkElement Number(string property, decimal min, decimal max, decimal step = 1, int decimals = 0)
    {
        var panel = new WC.Grid { Width = 146, MinHeight = 38, HorizontalAlignment = W.HorizontalAlignment.Left };
        panel.ColumnDefinitions.Add(new() { Width = new(30) }); panel.ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) }); panel.ColumnDefinitions.Add(new() { Width = new(30) });
        var editor = new WC.TextBox { BorderThickness = new(0), Padding = new(2, 6, 2, 6), TextAlignment = W.TextAlignment.Center, VerticalContentAlignment = W.VerticalAlignment.Center };
        Identify(editor, property); bool syncing = false;
        decimal Current() => Convert.ToDecimal(state.Field(property).Value, CultureInfo.InvariantCulture);
        void Sync() { syncing = true; editor.Text = Current().ToString("F" + decimals, CultureInfo.CurrentCulture); syncing = false; }
        void Commit(decimal value) => state.Set(property, Math.Clamp(value, min, max));
        editor.TextChanged += (_, _) => { if (!syncing && decimal.TryParse(editor.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) && value >= min && value <= max) Commit(value); };
        editor.LostKeyboardFocus += (_, _) => Sync();
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is WI.Key.Up or WI.Key.Down) { Commit(Current() + (e.Key == WI.Key.Up ? step : -step)); e.Handled = true; }
            else if (e.Key == WI.Key.Enter)
            {
                if (decimal.TryParse(editor.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) && value >= min && value <= max) Commit(value);
                Sync(); e.Handled = true;
            }
        };
        editor.PreviewMouseWheel += (_, e) => ScrollPage(editor, e);
        var minus = Button("−", () => Commit(Current() - step)); var plus = Button("+", () => Commit(Current() + step));
        foreach (var button in new[] { minus, plus }) { button.MinWidth = 0; button.MinHeight = 36; button.Padding = new(0); button.BorderThickness = new(0); button.Margin = new(0); }
        W.Automation.AutomationProperties.SetName(minus, UiLanguage.Text("减少")); W.Automation.AutomationProperties.SetName(plus, UiLanguage.Text("增加"));
        WpfUiLanguage.Property(minus,W.Automation.AutomationProperties.NameProperty,"减少");WpfUiLanguage.Property(plus,W.Automation.AutomationProperties.NameProperty,"增加");
        panel.Children.Add(minus); WC.Grid.SetColumn(editor, 1); panel.Children.Add(editor); WC.Grid.SetColumn(plus, 2); panel.Children.Add(plus);
        Watch(property, Sync);
        var border = new WC.Border { Child = panel, CornerRadius = new(6), BorderThickness = new(1), HorizontalAlignment = W.HorizontalAlignment.Left };
        border.SetResourceReference(WC.Border.BorderBrushProperty, "Fusion.Border"); return border;
    }
    private WC.ComboBox Font(string property)
    {
        string[]? available = null; bool loading = false;
        var view = Choice(property, () => Get<string>(property), value => state.Set(property, value), () => (available ?? [Get<string>(property)]).Append(Get<string>(property)).Distinct().Select(x => new ChoiceItem(x, x)).ToArray());
        Watch(property, () => { if (!view.Items.Cast<ChoiceItem>().Any(x => Equals(x.Value, Get<string>(property)))) Refresh(); view.SelectedValue = Get<string>(property); });
        view.DropDownOpened += async (_, _) => { if (available is not null || loading) return; loading = true; try { available = await Task.Run(FontSettingsPolicy.Families); Refresh(); } catch (Exception ex) { host.NativeSettingsError(ex); } finally { loading = false; } }; return view;
    }
    private WC.Button Button(string text, Action action)
    {
        var view = WpfThemeResources.Button(text, null, () => { try { action(); } catch (Exception ex) { host.NativeSettingsError(ex); } });
        view.MinHeight = 36; view.Margin = new(0, 0, 12, 4); refresh.Add(() => WpfThemeResources.SetButton(view, text, null)); return view;
    }
    private WC.Button AsyncButton(string text, Func<Task> action)
    {
        var view = WpfThemeResources.Button(text, null, () => { }); view.MinHeight = 36; view.Margin = new(0, 0, 12, 4);
        view.Click += async (_, _) => { view.IsEnabled = false; try { await action(); } catch (Exception ex) { host.NativeSettingsError(ex); } finally { view.IsEnabled = true; } };
        refresh.Add(() => WpfThemeResources.SetButton(view, text, null)); return view;
    }
    private static WC.WrapPanel Flow(params W.UIElement[] children) => WpfActionLayout.Row(children.Cast<W.FrameworkElement>().ToArray());
    private T Enabled<T>(T view, string property, Func<bool> enabled) where T : W.FrameworkElement { Watch(property, () => view.IsEnabled = enabled()); return view; }
    private void Appearance(bool interactive)
    {
        Section("主题与图标", "立即保存"); var themes = new List<(ApplicationThemeMode Mode,WC.Button Button)>();
        void UpdateTheme()
        {
            var current=AppearanceThemeProfiles.ActiveMode(host.NativeDraftSnapshot());
            foreach(var (value,button) in themes)
            {
                button.BorderBrush=WpfDrawing.Brush(current==value?UiTheme.Current.Accent:UiTheme.Current.Border);
                button.Foreground=WpfDrawing.Brush(current==value?UiTheme.Current.Accent:UiTheme.Current.Text);
            }
        }
        foreach (var mode in new[] { ApplicationThemeMode.Day, ApplicationThemeMode.Night, ApplicationThemeMode.Custom })
        {
            var button = Button(mode == ApplicationThemeMode.Day ? "日间" : mode == ApplicationThemeMode.Night ? "夜间" : "自定义", () => host.NativeSetTheme(mode)); button.MinWidth = 96; Identify(button,"ThemeMode"+(int)mode); themes.Add((mode,button));
        }
        Watch(nameof(ApiSettings.ThemeMode), UpdateTheme); refresh.Add(UpdateTheme);
        Row("主题", Flow(themes.Select(t=>t.Button).ToArray()));
        var iconColors=Choice(nameof(ApiSettings.IconColorMode),()=>Get<UiIconColorMode>(nameof(ApiSettings.IconColorMode)),
            value=>host.NativeSetIconColorMode((UiIconColorMode)value),
            ()=>[new(UiIconColorMode.Monochrome,UiLanguage.Text("黑白")),new(UiIconColorMode.Original,UiLanguage.Text("原色"))]);
        Watch(nameof(ApiSettings.IconColorMode),()=>iconColors.SelectedValue=Get<UiIconColorMode>(nameof(ApiSettings.IconColorMode)));
        Row("图标风格",Flow(iconColors,Button("图标预览与大小",host.NativePreviewIcons)));
        Section("界面文字");
        Row("字体模式", Choice(nameof(ApiSettings.UiFontMode), ["产品默认", "自定义字体"]));
        var fonts = Font(nameof(ApiSettings.UiFontFamily)); fonts.MinHeight = 40;
        var actual = DynamicText(() => FontManager.ResolveUiProfile(host.NativeDraftSnapshot()).PrimaryFamily, false); actual.VerticalAlignment = W.VerticalAlignment.Center;
        var defaultFont = new WC.Border { Child = actual, MinHeight = 40, BorderThickness = new(1), CornerRadius = new(6), Padding = new(12, 6, 12, 6) };
        defaultFont.SetResourceReference(WC.Border.BorderBrushProperty, "Fusion.Border");
        defaultFont.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Secondary");
        var fontSlot = new WC.Grid { Width = fonts.Width, MinHeight = 40, VerticalAlignment = W.VerticalAlignment.Center };
        fontSlot.Children.Add(fonts); fontSlot.Children.Add(defaultFont);
        Watch(nameof(ApiSettings.UiFontMode), () => { bool custom = Get<UiFontMode>(nameof(ApiSettings.UiFontMode)) == UiFontMode.Custom; fonts.Visibility = custom ? W.Visibility.Visible : W.Visibility.Collapsed; defaultFont.Visibility = custom ? W.Visibility.Collapsed : W.Visibility.Visible; });
        var fontSize = Number(nameof(ApiSettings.UiFontSize), 7, 24, .5m, 1); fontSize.VerticalAlignment = W.VerticalAlignment.Center;
        var resetFont=Button("恢复默认字体",()=>{var d=new ApiSettings();state.Set(nameof(ApiSettings.UiFontMode),d.UiFontMode);state.Set(nameof(ApiSettings.UiFontFamily),d.UiFontFamily);state.Set(nameof(ApiSettings.UiFontSize),d.UiFontSize);});
        Identify(resetFont,"ResetUiFont");Row("字体 / 字号", Flow(fontSlot, fontSize,resetFont));
        Section("游戏详情布局","立即保存");
        Row("详情页封面",Choice("DetailCoverSize",()=>host.NativeLibraryPreferences.LargeDetailCover,
            value=>host.NativeSaveLibraryPreferences(host.NativeLibraryPreferences with {LargeDetailCover=(bool)value}),
            ()=>[new(false,UiLanguage.Text("紧凑封面")),new(true,UiLanguage.Text("经典大封面"))]));
        Row("翻译设置与译文管理",Choice("DetailTranslationLayout",()=>host.NativeLibraryPreferences.StackDetailTranslationCards,
            value=>host.NativeSaveLibraryPreferences(host.NativeLibraryPreferences with {StackDetailTranslationCards=(bool)value}),
            ()=>[new(false,UiLanguage.Text("按窗口宽度排列")),new(true,UiLanguage.Text("始终上下排列"))]));
        // Show the theme, fonts and layout first. The two game preview grids
        // use their own card renderer. Don't construct them while leaving this page.
        var slot = new WC.Border { MinHeight=480 };
        Content.Children.Add(slot);
        System.Windows.Threading.DispatcherOperation? pending=null;
        void BuildPreview()
        {
            var editor=new WpfAppearanceEditor168(host);
            AppearanceEditor=editor;
            slot.MinHeight=0;
            slot.Child=editor;
            refresh.Add(editor.Refresh);
            detach.Add(editor.Dispose);
        }
        void VisibilityChanged(object sender,W.DependencyPropertyChangedEventArgs args)
        {
            pending?.Abort(); pending=null;
            if(!slot.IsVisible || AppearanceEditor!=null)return;
            pending=slot.Dispatcher.InvokeAsync(()=>
            {
                pending=null;
                if(!slot.IsVisible || AppearanceEditor!=null)return;
                slot.IsVisibleChanged-=VisibilityChanged;
                BuildPreview();
                AppearanceEditor!.Refresh();
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        if(!interactive)BuildPreview();
        else
        {
            slot.IsVisibleChanged+=VisibilityChanged;
            detach.Add(()=>{pending?.Abort();slot.IsVisibleChanged-=VisibilityChanged;});
        }
        Section("恢复默认外观", "立即保存");
        Row("",Text("重置主题、界面字体、图标及游戏库外观；游戏、翻译设置和聊天记录保留。"));
        var resetAppearance=Button("恢复默认外观",host.NativeResetLibraryAppearance);Identify(resetAppearance,"ResetAllAppearance");Row("",resetAppearance);
    }
    private void General()
    {
        Section("语言");
        var language=Choice(nameof(ApiSettings.InterfaceLanguage),()=>Get<ApplicationLanguage>(nameof(ApiSettings.InterfaceLanguage)),
            value=>state.Set(nameof(ApiSettings.InterfaceLanguage),value),
            ()=>UiLanguage.Options.Select(x=>new ChoiceItem(x.Value,x.ToString())).ToArray());
        Watch(nameof(ApiSettings.InterfaceLanguage),()=>language.SelectedValue=Get<ApplicationLanguage>(nameof(ApiSettings.InterfaceLanguage)));
        Row("界面语言",language);Row("",Text(UiLanguage.SelectionHelp));
        var fullText=Check("悬停显示被截短的文字全文",nameof(ApiSettings.ShowTruncatedTextOnHover));
        WpfUiLanguage.Property(fullText,W.FrameworkElement.ToolTipProperty,"文字显示不全时，将鼠标停在上面可查看全文。");
        Row("", Flow(Check("平滑滚动", nameof(ApiSettings.SmoothScrolling)),fullText));
        Row("",Check("自动记录翻译问题现场",nameof(ApiSettings.ProblemRecordsEnabled)));
        Section("保持原文");
        var brandList=new WC.TextBox {Text=GameBrandNames.List(),AcceptsReturn=true,TextWrapping=W.TextWrapping.Wrap,MaxLength=8000};
        Row("平台、品牌名",brandList);
        Row("",Button("保存",()=>GameBrandNames.SetList(brandList.Text)));
        Section("实时翻译");
        var reconnect=new WC.TextBox {Width=90,HorizontalAlignment=W.HorizontalAlignment.Left,Text=host.NativeReconnectSeconds.ToString()};
        Identify(reconnect,"TranslationReconnectSeconds");
        void SaveReconnect(){if(int.TryParse(reconnect.Text,out var v)&&v is >=1 and <=120&&v!=host.NativeReconnectSeconds)host.NativeSetReconnectSeconds(v);reconnect.Text=host.NativeReconnectSeconds.ToString();}
        reconnect.LostKeyboardFocus+=(_,_)=>SaveReconnect();reconnect.PreviewKeyDown+=(_,e)=>{if(e.Key==WI.Key.Enter){SaveReconnect();e.Handled=true;}};
        Row("断线重试间隔（秒）",reconnect);
        var resume=Button("继续",()=>TranslationQuota.Resume());Identify(resume,"TranslationQuotaResume");
        void QuotaState(){resume.Visibility=TranslationQuota.IsPaused?W.Visibility.Visible:W.Visibility.Collapsed;}
        refresh.Add(QuotaState);QuotaState();Row("",resume);
        Section("关闭主窗口时"); Row("关闭主窗口时", Choice(nameof(ApiSettings.CloseMainWindowBehavior), ["退出程序", "最小化到托盘"])); Row("", Text("启动方式立即保存。切换游戏时，已经运行的游戏会继续运行。"));
    }
    private void Shortcuts()
    {
        WC.Button Compact(string text,Action run){var b=Button(text,run);b.MinHeight=30;b.Padding=new(9,4,9,4);b.Margin=new(0,0,8,2);return b;}
        void BindingRow(string label,string id,Func<string> read,Action<Func<Rectangle>> begin,Action? clear,Action reset)
        {
            WC.Button key=null!;
            Rectangle Bounds(){var a=key.PointToScreen(new(0,0));var b=key.PointToScreen(new(key.ActualWidth,key.ActualHeight));return Rectangle.FromLTRB((int)a.X,(int)a.Y,(int)b.X,(int)b.Y);}
            key=Compact("",()=>begin(Bounds));key.Width=210;key.HorizontalContentAlignment=W.HorizontalAlignment.Left;WpfUiLanguage.Property(key,W.FrameworkElement.ToolTipProperty,"修改");Identify(key,id);
            void Update(){key.Content=new WC.TextBlock{Text=UiLanguage.Text(read()),TextWrapping=W.TextWrapping.Wrap};}
            host.NativeShortcutsChanged+=Update;detach.Add(()=>host.NativeShortcutsChanged-=Update);refresh.Add(Update);
            var edit=Compact("修改",()=>begin(Bounds));Identify(edit,"Edit"+id);
            var children=new List<W.UIElement>{key,edit};
            if(clear is not null){var c=Compact("清除",clear);Identify(c,"Clear"+id);children.Add(c);}
            var r=Compact("恢复默认",reset);Identify(r,"Reset"+id);children.Add(r);Row(label,Flow(children.ToArray()));
        }
        Section("截图翻译", "立即保存");
        foreach(var (label,action) in new[]{("开始截图",InputActionId.StartCapture),("取消当前截图",InputActionId.CancelCapture),("显示 / 隐藏截图结果",InputActionId.ToggleResults),("预览放大",InputActionId.PreviewZoomIn),("预览缩小",InputActionId.PreviewZoomOut),("预览恢复适应",InputActionId.PreviewResetFit)})
        {
            if(action==InputActionId.PreviewZoomIn)Section("预览操作","立即保存");
            BindingRow(label,"Binding_"+action,()=>host.NativeBindingText(action),bounds=>host.NativeBeginBinding(action,bounds),()=>host.NativeSetBinding(action,new()),()=>host.NativeSetBinding(action,host.NativeDefaultBinding(action)));
        }
        Section("游戏截图与录像", "立即保存");
        foreach(var action in Enum.GetValues<MediaShortcut>())
            BindingRow(GameMediaPreferences.Label(action),"Media"+action+"Binding",()=>host.NativeMediaBindingText(action),
                _=>host.NativeBeginMediaBinding(action),()=>host.NativeSetMediaBinding(action,new()),
                ()=>host.NativeSetMediaBinding(action,GameMediaPreferences.Default.Get(action)));
        Row("",Text("Fusion 运行时，在游戏窗口中直接截图或开始／停止录像，无需打开媒体窗口。截图保存到 data/screenshot，录像保存到 data/video。"));
        Section("游戏内快捷键","保存后，下次启动游戏生效");
        BindingRow("游戏内扫描开关","EmbeddedToggleKey",()=>host.NativeGameShortcutText,_=>host.NativeBeginGameShortcut(),null,()=>host.NativeSetGameShortcut("F8"));
        Row("",Text("点击录入字母、数字、功能键或 Ctrl / Alt / Shift 组合键；Esc 取消。默认 F8。\n支持此快捷键的游戏在下次启动时生效；关闭扫描后，已排队的翻译仍会继续。"));
    }
    private void Capture()
    {
        Section("选区操作栏"); Row("确认按钮位置", Choice(nameof(ApiSettings.CaptureToolbarPlacement), ["选区边缘", "鼠标附近"]));
        Row("", Text("鼠标附近：选区完成后，操作栏显示在鼠标旁并保持固定。选区边缘：沿选区边缘显示。靠近屏幕边缘时自动避让。"));
        Section("截图与识别");
        Row("屏幕翻译",Check("在游戏角落显示屏幕翻译状态",nameof(ApiSettings.ShowScreenTranslationIndicator)));
        Row("截图时隐藏", Flow(Check("主窗口", nameof(ApiSettings.HideMainWindowDuringCapture)), Check("已有预览窗口", nameof(ApiSettings.HidePreviewWindowsDuringCapture))));
        Row("OCR 引擎", Text("RapidOCR（快速）", false)); Row("识别负载", Choice(nameof(ApiSettings.OcrLoad), ["标准", "低负载（实验）"]));
        var ocrProperty=nameof(ApiSettings.OcrLanguage);
        var ocrChoice=Choice(ocrProperty,()=>Get<string>(ocrProperty),v=>state.Set(ocrProperty,v),
            ()=>OcrRecognitionLanguages.Options.Select(n=>new ChoiceItem(n,OcrRecognitionLanguages.Caption(n,OcrRecognitionLanguages.New.FirstOrDefault(x=>x.Name==n).Code))).ToArray());
        Watch(ocrProperty,()=>ocrChoice.SelectedValue=Get<string>(ocrProperty));
        Row("识别语言",ocrChoice);
        Row("已安装语言",DynamicText(()=>OcrRecognitionLanguages.New.FirstOrDefault(x=>x.Name==Get<string>(ocrProperty)).Code is {} code && OcrRecognitionLanguages.Missing(code)
            ?UiLanguage.Text(OcrRecognitionLanguages.Help):host.NativeOcrLanguages));
        Row("文字整理", Choice(nameof(ApiSettings.CleanupStrength), ["已关闭", "普通", "严格"])); Row("翻译输入", Choice(nameof(ApiSettings.TranslationTextSource), ["自动（推荐）", "整理后原文", "OCR 原文"]));
        Section("翻译图片"); Row("翻译图片", Check("启用译图（实验功能）", nameof(ApiSettings.ImageTranslationEnabled)));
        Row("背景处理", Choice(nameof(ApiSettings.BackgroundTreatment), ["精细修复", "均衡清理（实验）"]));
        Row("精细背景计算", Enabled(Choice(nameof(ApiSettings.BackgroundComputeDevice), ["CPU", "GPU（NVIDIA）"]), nameof(ApiSettings.BackgroundTreatment), () => Get<BackgroundTreatment>(nameof(ApiSettings.BackgroundTreatment)) == BackgroundTreatment.FineRepair));
        Row("", Text("均衡不加载重型背景模型；识别负载与背景计算分别控制。"));
        Section("译图文字与背景"); Row("译图字体模式", Choice(nameof(ApiSettings.OverlayFontMode), ["产品默认", "自定义字体"]));
        Row("译图字体", Enabled(Font(nameof(ApiSettings.OverlayFontFamily)), nameof(ApiSettings.OverlayFontMode), () => Get<OverlayFontMode>(nameof(ApiSettings.OverlayFontMode)) == OverlayFontMode.Custom));
        Row("译图字号", Flow(Enabled(Number(nameof(ApiSettings.OverlayFontSize), 0, 48), nameof(ApiSettings.OverlayFontMode), () => Get<OverlayFontMode>(nameof(ApiSettings.OverlayFontMode)) == OverlayFontMode.Custom), Text("0 表示自动适配")));
        Row("译图背景策略", Choice(nameof(ApiSettings.OverlayBackgroundStyle), Enum.GetValues<TranslationOverlayBackgroundStyle>().Select(UiStrings.BackgroundStyleName).ToArray()));
        Row("底板透明度", Enabled(Number(nameof(ApiSettings.OverlayBackgroundOpacity), 0, 255), nameof(ApiSettings.OverlayBackgroundStyle), () => Get<TranslationOverlayBackgroundStyle>(nameof(ApiSettings.OverlayBackgroundStyle)) == TranslationOverlayBackgroundStyle.LightOverlay));
    }
    private void Preview()
    {
        Section("默认内容"); Row("默认图片", Choice(nameof(ApiSettings.PreviewDefaultImage), ["原图", "译图（存在时）"])); Row("默认文本", Choice(nameof(ApiSettings.PreviewDefaultText), ["OCR 原文", "整理后原文", "译文（存在时）", "隐藏"]));
        Row("文本栏", Check("显示右侧文本栏", nameof(ApiSettings.PreviewTextPanelVisible))); Row("记住选择", Check("记住上次选择", nameof(ApiSettings.RememberLastPreviewSelection)));
        Section("窗口尺寸"); Row("窗口大小", Choice(nameof(ApiSettings.PreviewWindowSizingMode), Enum.GetValues<PreviewWindowSizingMode>().Select(UiStrings.PreviewSizeModeName).ToArray()));
        Row("固定宽度 / 高度", Enabled(Flow(Number(nameof(ApiSettings.FixedPreviewWidth), 820, 10000), Number(nameof(ApiSettings.FixedPreviewHeight), 560, 10000)), nameof(ApiSettings.PreviewWindowSizingMode), () => Get<PreviewWindowSizingMode>(nameof(ApiSettings.PreviewWindowSizingMode)) == PreviewWindowSizingMode.Fixed));
        Section("文本栏外观"); Row("文本栏字体模式", Choice(nameof(ApiSettings.PreviewTextFontMode), ["产品默认", "跟随软件界面字体", "自定义字体"]));
        Row("文本栏字体 / 大小", Flow(Enabled(Font(nameof(ApiSettings.PreviewTextFontFamily)), nameof(ApiSettings.PreviewTextFontMode), () => Get<PreviewTextFontMode>(nameof(ApiSettings.PreviewTextFontMode)) == PreviewTextFontMode.Custom), Enabled(Number(nameof(ApiSettings.PreviewTextFontSize), 7, 48, .5m, 1), nameof(ApiSettings.PreviewTextFontMode), () => Get<PreviewTextFontMode>(nameof(ApiSettings.PreviewTextFontMode)) == PreviewTextFontMode.Custom)));
        Row("", Text("这些选项只影响截图预览窗口。译图中的文字样式在“截图处理”中设置。"));
    }
    private void History()
    {
        Section("历史列表"); Row("截图历史缩略图", Choice(nameof(ApiSettings.HistoryThumbnailSize), ["小", "中", "大"])); Row("历史文字大小", Number(nameof(ApiSettings.HistoryTextSize), 8, 24, .5m, 1));
        Section("自动清理"); Row("数量清理", Flow(Check("启用", nameof(ApiSettings.HistoryCleanupByCount)), Enabled(Number(nameof(ApiSettings.HistoryLimit), 10, 200), nameof(ApiSettings.HistoryCleanupByCount), () => Get<bool>(nameof(ApiSettings.HistoryCleanupByCount)))));
        Row("保存天数", Flow(Check("启用", nameof(ApiSettings.HistoryCleanupByAge)), Enabled(Number(nameof(ApiSettings.HistoryRetentionDays), 1, 3650), nameof(ApiSettings.HistoryCleanupByAge), () => Get<bool>(nameof(ApiSettings.HistoryCleanupByAge)))));
        Row("空间上限（MB）", Flow(Check("启用", nameof(ApiSettings.HistoryCleanupBySpace)), Enabled(Number(nameof(ApiSettings.HistoryMaximumMegabytes), 32, 102400), nameof(ApiSettings.HistoryCleanupBySpace), () => Get<bool>(nameof(ApiSettings.HistoryCleanupBySpace)))));
        Row("", Text("只清理本地截图历史记录，不影响游戏翻译缓存。"));
        Section("缓存"); Row("截图会话缓存", Flow(Check("OCR 缓存", nameof(ApiSettings.OcrCacheEnabled)), Check("翻译缓存", nameof(ApiSettings.TranslationCacheEnabled))));
    }
    private void Artwork()
    {
        Section("游戏图片"); ChoiceItem[] Sources() => [new(ArtworkSource.Automatic, UiLanguage.Text("本地自动")), new(ArtworkSource.Online, UiLanguage.Text("网上匹配，缺少时保留本地图片"))];
        Row("默认图标来源", Choice("LibraryIconSource", () => host.NativeLibraryPreferences.IconSource, value => host.NativeSaveLibraryPreferences(host.NativeLibraryPreferences with { IconSource = (ArtworkSource)value }), Sources));
        Row("默认封面来源", Choice("LibraryCoverSource", () => host.NativeLibraryPreferences.CoverSource, value => host.NativeSaveLibraryPreferences(host.NativeLibraryPreferences with { CoverSource = (ArtworkSource)value }), Sources));
        Row("", Text("网上匹配使用游戏名称查找 Steam 图片；名称不唯一时请手动选择。\n本地模式提取程序图标，并在游戏启动后尝试截图。手动图片不会被自动覆盖。")); Row("已有游戏", AsyncButton("补齐默认图片", host.NativeFillLibraryArtwork));
        Section("记录与名称"); Row("最近记录", AsyncButton("设置保留数量", host.NativeEditLibraryRetention));
        Row("游戏名称", CheckAction("自动补齐本地化名称", () => host.NativeLibraryPreferences.AutomaticChineseNames, value => host.NativeSaveLibraryPreferences(host.NativeLibraryPreferences with { AutomaticChineseNames = value })));
        Row("", Text("使用各游戏选择的翻译方案，按当前界面语言在后台补齐译名，只发送游戏名称。不同语言的译名分别保存，手动名称会保留。\n未配置方案时保留原名。右键“编辑游戏资料”可编辑名字或重新生成译名。")); Row("", AsyncButton("重试补齐译名", host.NativeRetryLibraryNames));
        var report=host.NativeLibraryTitleReport;
        var details=new WC.TextBlock{TextWrapping=W.TextWrapping.Wrap};
        details.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        W.Automation.AutomationProperties.SetAutomationId(details,"LibraryTitleProblems");
        var panel=new WC.ScrollViewer{Content=details,MaxHeight=180,VerticalScrollBarVisibility=WC.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=WC.ScrollBarVisibility.Disabled,Margin=new(0,0,0,12)};
        void RefreshNames()
        {
            var message=report.Summary(UiLanguage.Current);
            if(details.Text!=message)details.Text=message;
            panel.Visibility=message.Length>0?W.Visibility.Visible:W.Visibility.Collapsed;
        }
        bool queued=false,disposed=false;
        void QueueNames()
        {
            if(queued||disposed)return;
            queued=true;
            details.Dispatcher.InvokeAsync(()=>{queued=false;if(!disposed)RefreshNames();});
        }
        report.Changed+=QueueNames;detach.Add(()=>{disposed=true;report.Changed-=QueueNames;});
        refresh.Add(RefreshNames);section.Children.Add(panel);
    }
    private void Storage()
    {
        Section("常用数据");
        Row("",Text("软件资料默认保存在 Fusion 文件夹中。按用途打开即可，无需记住内部文件名。"));
        void Folder(string label,string relative,string description)
        {
            string folder=Path.Combine(AppDataPaths.Root,relative);
            var caption=Text("",localize:false);refresh.Add(()=>caption.Text="data\\"+relative+" · "+UiLanguage.Text(description));
            Row(label,Flow(caption,Button("打开文件夹",()=>{AppDataPaths.RejectReparsePoints(folder);Directory.CreateDirectory(folder);host.NativeOpenFolder(folder);})));
        }
        if(FusionGameFolders.Enabled)
        {
            if(host is MainForm owner)Row("存储管理",Flow(AsyncButton("存储管理",()=>owner.ManageStorage()),AsyncButton("回收站",()=>owner.ManageStorage(5))));
            Folder("游戏资料","games","查看本游戏的设置、封面、译文、笔记和媒体。");
        }
        else
        {
            Folder("游戏截图","screenshot","按游戏名称保存 PNG");
            Folder("游戏录像","video","按游戏名称保存 MP4");
            Folder("游戏库与封面","recent-games-v1","已登记游戏及图片");
            Row("游戏笔记",Text("保存在 data\\game-library-notes.json；在游戏详情的“游戏笔记”中查看和编辑。"));
            Folder("游戏译文","translation-memory","译文记录；修改译文请用游戏详情的“译文与术语”");
        }
        Folder("截图翻译历史","history","截图翻译的历史记录");
        Folder("导出资料","output","软件生成的输出资料");
        Folder("缓存","cache","可重新生成的缓存文件");
        Folder("诊断报告","diagnostics","游戏运行诊断");
        Folder("运行日志","logs","问题排查记录");
        Section("软件数据"); var path = new WC.TextBox { Text = AppDataPaths.Root, IsReadOnly = true, MinHeight = 36, VerticalContentAlignment = W.VerticalAlignment.Center };
        Identify(path, "DataDirectory"); Row("当前数据目录", path);
        Row("", Button("打开数据文件夹", () => host.NativeOpenFolder(AppDataPaths.Root)));
        Row("", AiStorageTextView147("GeneralDataHelp")); string? pending = null;
        AiStorageSettings147();
        int migrationStart = Content.Children.Count;
        var chooseLocation = Button("迁移当前数据到空目录", () => { pending = host.NativeChooseStorageLocation() ?? pending; Refresh(); });
        DataMigration(chooseLocation);
        Section("更改当前数据存储位置");
        Row("", Text("仅用于把本软件当前的数据搬到新的空文件夹。要读取旧版已有的数据，请使用上方“从旧版导入数据”。"));
        Row("", chooseLocation);
        var notice = new WC.TextBlock { TextWrapping = W.TextWrapping.Wrap }; notice.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
        refresh.Add(() => notice.Text = pending ?? ""); Row("", notice);
        var migration = new WC.StackPanel();
        while (Content.Children.Count > migrationStart)
        {
            var child = Content.Children[migrationStart]; Content.Children.RemoveAt(migrationStart); migration.Children.Add(child);
        }
        var disclosure = new WC.Expander { Content = migration, Margin = new(0, 0, 0, 16) };
        Identify(disclosure, "SettingsDataMigrationDisclosure");
        refresh.Add(() => disclosure.Header = WpfSettingsLayout.Text("导入或迁移数据")); Content.Children.Add(disclosure);
        Section("存储说明"); Row("默认位置", Text("软件文件夹内的 data。目录不可写时会报告错误，不会转存到 C 盘。")); Row("游戏原存档", Text("游戏自己保存的存档仍在原位置，本软件不会移动。"));
    }
    private void Help()
    {
        Section("关于 Fusion"); Row("软件版本", Text(BuildIdentity.ProductVersion, false));
        Section("使用帮助"); Row("首次使用", Text("1. 将游戏启动文件加入游戏库，并打开游戏详情。\n2. 选择翻译方案；如提示未配置完成，点击旁边的“编辑”补齐接口、模型等设置。\n3. 点击“翻译并启动”。“普通启动”默认不开启翻译。\n4. 进入菜单或对话页面，查看游戏内文字和本页翻译状态。"));
        Row("部分文字未译", Text("先看游戏详情中的“翻译诊断”：区分未收到文字、等待翻译、接口失败、等待游戏应用和字体受阻。\n遇到失败可重试或更正单条译文；一般无需清空已有译文。反馈时提供当前画面和翻译状态报告。"));
        Row("翻译方式", Text("游戏内翻译通过对应引擎接入读取和替换文字；自动识别引擎不代表所有页面均已覆盖。\n屏幕翻译需要手动开启，在画面上显示译文；两种方式的状态分别显示。"));
        Section("诊断与数据"); Row("游戏退出诊断", Text("从本软件启动游戏后自动监测退出，最小化后继续。\n报告保存在本机，保留最近 50 次记录；可在游戏详情查看并导出。"));
        var recording = CheckAction("记录当前窗口", () => WpfFluencyRecorder.Enabled, value =>
        {
            try
            {
                if (value && W.Window.GetWindow(Content) is WpfWorkspaceWindow owner) WpfFluencyRecorder.Start(owner);
                else WpfFluencyRecorder.Stop();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { W.MessageBox.Show(WpfSettingsLayout.Text("无法写入流畅度记录，请检查记录文件夹。")); }
            Refresh();
        });
        Identify(recording, "FrameRecording");
        var logsButton = Button("打开记录文件夹", () =>
        {
            string folder = WpfFluencyRecorder.Folder;
            AppDataPaths.RejectReparsePoints(folder); Directory.CreateDirectory(folder); host.NativeOpenFolder(folder);
        });
        Identify(logsButton, "OpenFrameRecordingFolder");
        Row("流畅度记录", Flow(recording, logsButton));
        Row("截图识别诊断", Flow(Button("模型与运行环境管理",host.NativeOpenModelManager)));
        Row("", Button("打开游戏诊断目录", host.NativeOpenGameDiagnostics));
        Row("数据配置", Text(host.NativeSettingsPath, localize: false)); Row("密钥状态", DynamicText(() => host.NativeCredentialStatus));
        Row("当前运行环境", DynamicText(() => UiLanguage.FormatTemplate("{0}\n缺少组件时，会提示对应功能不可用。", FusionRuntime.Root), false));
        Row("译文与设置", Text("游戏译文按游戏及翻译方案保存，可在“译文与术语”中更正、重译或导入导出。\n桌面接口密钥由当前 Windows 用户加密保存；部分旧接入方式会在游戏目录写入所需配置。"));
    }
    private static void ScrollPage(W.DependencyObject from, WI.MouseWheelEventArgs e)
    {
        for (var parent = System.Windows.Media.VisualTreeHelper.GetParent(from); parent is not null; parent = System.Windows.Media.VisualTreeHelper.GetParent(parent))
            if (parent is WC.ScrollViewer scroll) { WpfScrollRouting.Scroll(scroll,e.Delta); break; }
        e.Handled = true;
    }
    public void Dispose() { foreach (var action in detach) action(); detach.Clear(); }
    private sealed record ChoiceItem(object Value, string Text) { public override string ToString() => Text; }
}
