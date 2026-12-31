using W = System.Windows;
using WC = System.Windows.Controls;
using WI = System.Windows.Input;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfSettingsWorkspace : WC.Grid, IDisposable
{
    private readonly ISettingsWorkspaceHost host;
    private readonly WC.StackPanel navigation = new();
    private readonly WC.TextBox search = new() { MinHeight = 36, VerticalContentAlignment = W.VerticalAlignment.Center };
    private readonly WC.TextBlock searchHint = new() { Margin = new(12,0,0,0), VerticalAlignment = W.VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly WC.TextBlock noMatches = new() { Margin = new(12,0,0,0), TextWrapping = W.TextWrapping.Wrap, Visibility = W.Visibility.Collapsed };
    private readonly WC.Grid content = new();
    private WC.ScrollViewer? activePage;
    private readonly WC.Grid footer = new() { Margin = new(24, 10, 24, 10), MaxWidth = 1160, HorizontalAlignment = W.HorizontalAlignment.Stretch };
    private readonly WC.ContentControl profileFooter = new() { MaxWidth = 1160, Margin = new(24, 10, 24, 0), HorizontalContentAlignment = W.HorizontalAlignment.Stretch };
    private readonly WC.TextBlock status = new() { TextWrapping = W.TextWrapping.Wrap, VerticalAlignment = W.VerticalAlignment.Center };
    private readonly WC.TextBlock saveHint = new() { TextWrapping = W.TextWrapping.Wrap, FontSize = 12, Margin = new(0, 3, 12, 0) };
    private readonly WC.Button save,discard;
    private readonly Dictionary<int, WC.ScrollViewer> pages = [];
    private readonly Dictionary<int, WC.Button> links = [];
    private readonly List<(WC.TextBlock View, string Text)> groupHeadings = [];
    private readonly Dictionary<int, WpfDesktopSettingsPage> nativePages = [];
    private readonly List<WC.Button> profileTabs = [];
    private readonly List<W.FrameworkElement> profileViews = [];
    private readonly WC.TextBlock profileHint = new() { TextWrapping = W.TextWrapping.Wrap, Margin = new(0, 0, 0, 16) };
    private readonly double[] profileScrollOffsets = new double[3];
    private WpfProfileEditor? profileEditor;
    private WpfTranslationContentEditor? contentEditor;
    private WpfAiSettingsPage? aiSettings;
    private int profileSection = 1, previousCategory = -1;
    private bool refreshing;
    private static readonly string[] ProfileSections = ["默认方案", "连接", "翻译内容"];

    internal WpfSettingsWorkspace(ISettingsWorkspaceHost host)
    {
        this.host = host;
        ColumnDefinitions.Add(new() { Width = new(242) }); ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = new(1, W.GridUnitType.Star) }); RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        navigation.Margin = new(12, 18, 12, 12);
        var searchFrame = new WC.Grid { Margin = new(0,0,0,16) };
        W.Automation.AutomationProperties.SetAutomationId(search, "SettingsSearch");
        searchHint.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
        noMatches.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
        searchFrame.Children.Add(search);
        searchFrame.Children.Add(searchHint);
        WpfSearchInteraction.AddClearButton(searchFrame, search);
        WpfSearchInteraction.EnableFind(this, search);
        navigation.Children.Add(searchFrame);
        navigation.Children.Add(noMatches);
        search.TextChanged += (_, _) => FilterCategories();
        search.KeyDown += (_, e) =>
        {
            if (e.Key != WI.Key.Enter || WI.Keyboard.Modifiers != WI.ModifierKeys.None || string.IsNullOrWhiteSpace(search.Text)) return;
            foreach (var (category, link) in links)
            {
                if (link.Visibility != W.Visibility.Visible) continue;
                e.Handled = true;
                ChooseCategory(category);
                link.BringIntoView();
                break;
            }
        };
        foreach (var group in WpfSettingsLayout.Groups)
        {
            var heading = new WC.TextBlock { FontSize = 13, FontWeight = W.FontWeights.SemiBold, Margin = new(12, groupHeadings.Count == 0 ? 0 : 18, 8, 8) };
            heading.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
            W.Automation.AutomationProperties.SetAutomationId(heading, "SettingsGroup_" + group.Pages[0]);
            groupHeadings.Add((heading, group.Name)); navigation.Children.Add(heading);
            foreach (int category in group.Pages)
            {
                var link = WpfThemeResources.Button(host.WpfSettingsNames[category], null, () => ChooseCategory(category));
                link.SetResourceReference(WC.Control.StyleProperty, "Fusion.NavButton");
                link.MinHeight = 38; link.HorizontalContentAlignment = W.HorizontalAlignment.Left;
                link.Padding = new(10, 5, 8, 5); link.Margin = new(0, 0, 0, 2); link.BorderThickness = new(3, 0, 0, 0);
                W.Automation.AutomationProperties.SetAutomationId(link, "SettingsCategory_" + category);
                links.Add(category, link); navigation.Children.Add(link);
            }
        }
        var navScroll = new WC.ScrollViewer { Content = navigation, VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = WC.ScrollBarVisibility.Disabled };
        var navigationPane = new WC.Border { Child = navScroll, BorderThickness = new(0,0,1,0) };
        navigationPane.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Secondary");
        navigationPane.SetResourceReference(WC.Border.BorderBrushProperty, "Fusion.Border");
        WC.Grid.SetRowSpan(navigationPane, 2); Children.Add(navigationPane); WC.Grid.SetColumn(content, 1); Children.Add(content);
        var separator = new WC.Border { Height = 1, VerticalAlignment = W.VerticalAlignment.Top, Margin = new(0,-10,0,0) };
        separator.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Border");
        WC.Grid.SetColumnSpan(separator, 2); footer.Children.Add(separator);
        status.FontWeight = W.FontWeights.SemiBold;
        footer.ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) }); footer.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        status.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
        saveHint.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
        W.Automation.AutomationProperties.SetAutomationId(status, "SettingsSaveState");
        W.Automation.AutomationProperties.SetAutomationId(saveHint, "SettingsSaveHint");
        var messages = new WC.StackPanel { VerticalAlignment = W.VerticalAlignment.Center }; messages.Children.Add(status); messages.Children.Add(saveHint); footer.Children.Add(messages);
        save = WpfThemeResources.Button("保存设置", null, host.NativeSaveDesktopSettings, primary: true);
        save.MinHeight = 36; save.MinWidth = 112; save.VerticalAlignment = W.VerticalAlignment.Center;
        W.Automation.AutomationProperties.SetAutomationId(save, "SaveDesktopSettings");
        discard=WpfThemeResources.Button("放弃修改",null,()=>{host.NativeDiscardDesktopSettings();Refresh();});
        W.Automation.AutomationProperties.SetAutomationId(discard,"RevertAppearance");
        discard.Margin=new(0,0,8,0);
        var actions=new WC.StackPanel{Orientation=WC.Orientation.Horizontal,VerticalAlignment=W.VerticalAlignment.Center};actions.Children.Add(discard);actions.Children.Add(save);
        WC.Grid.SetColumn(actions,1);footer.Children.Add(actions);
        WC.Grid.SetColumn(footer, 1); WC.Grid.SetRow(footer, 1); Children.Add(footer);
        WC.Grid.SetColumn(profileFooter, 1); WC.Grid.SetRow(profileFooter, 1); Children.Add(profileFooter);
        save.ToolTip = "Ctrl+S";
        W.Automation.AutomationProperties.SetAcceleratorKey(save, "Ctrl+S");
        CommandBindings.Add(new WI.CommandBinding(WI.ApplicationCommands.Save, (_, e) =>
        {
            if (CurrentSaveButton() is not { IsEnabled: true, IsVisible: true } button) return;
            var previous = WI.Keyboard.FocusedElement as W.UIElement;
            button.Focus();
            button.RaiseEvent(new W.RoutedEventArgs(WC.Primitives.ButtonBase.ClickEvent, button));
            if (button.IsKeyboardFocused && previous is { IsEnabled: true, IsVisible: true }) previous.Focus();
            e.Handled = true;
        }, (_, e) =>
        {
            e.CanExecute = CurrentSaveButton() is { IsEnabled: true, IsVisible: true };
            e.Handled = true;
        }));
        host.NativeSettingsStatusChanged += RefreshFooter;
        host.ProfileEditor.ProfileNameFocusRequested += ShowConnection;
    }

    private void ChooseCategory(int category)
    {
        host.WpfSelectSettings(category);
        if (host.WpfSettingsCategory == category) search.Clear();
    }

    private void FilterCategories()
    {
        string term = search.Text.Trim();
        searchHint.Visibility = search.Text.Length == 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
        bool any = false;
        for (int i = 0; i < groupHeadings.Count; ++i)
        {
            var heading = groupHeadings[i].View;
            bool matched = false;
            foreach (int category in WpfSettingsLayout.Groups[i].Pages)
            {
                string name = category == 10 ? AiToolsText.Text("AiTools") : UiLanguage.Text(host.WpfSettingsNames[category]);
                bool show = term.Length == 0 || name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                    || heading.Text.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                    || UiLanguage.Text(host.NativeSettingsDescription(category)).Contains(term, StringComparison.CurrentCultureIgnoreCase);
                links[category].Visibility = show ? W.Visibility.Visible : W.Visibility.Collapsed;
                matched |= show;
            }
            heading.Visibility = matched ? W.Visibility.Visible : W.Visibility.Collapsed;
            any |= matched;
        }
        noMatches.Visibility = any ? W.Visibility.Collapsed : W.Visibility.Visible;
    }

    private static string CategoryIcon(int category) => category switch
    {
        0 or 5 => "image", 1 => "settings", 2 => "edit", 3 => "translate",
        4 => "image", 7 => "game", 8 => "folder", 9 or 10 => "tool", _ => "list"
    };

    internal void Refresh()
    {
        if (refreshing || host.WpfSettingsPreparing) return; refreshing = true;
        try
        {
            int index = host.WpfSettingsCategory;
            foreach (var (view, text) in groupHeadings) view.Text = WpfSettingsLayout.Text(text);
            foreach (var (category, link) in links)
            {
                var p = UiTheme.Current; WpfThemeResources.SetButton(link, category == 10 ? AiToolsText.Text("AiTools") : host.WpfSettingsNames[category], CategoryIcon(category),compact:true);
                if (category is 0 or 3)
                {
                    link.ToolTip = UiLanguage.Text("第一次用先看这里");
                    W.Automation.AutomationProperties.SetName(link, UiLanguage.Text(host.WpfSettingsNames[category]));
                    // SetButton reuses the caption until the language or theme changes.
                    if (link.Content is WC.DockPanel caption && caption.Children.Count == 2)
                    {
                        var star = new WC.TextBlock { Text = "★", Margin = new(5, 0, 0, 0), VerticalAlignment = W.VerticalAlignment.Center };
                        WC.DockPanel.SetDock(star, WC.Dock.Right);
                        caption.Children.Insert(0, star);
                    }
                }
                if(category==10)link.Opacity=AiToolsAvailability.Enabled?1:.55;
                link.FontWeight = category == index ? W.FontWeights.SemiBold : W.FontWeights.Normal;
                if (link.Content is WC.DockPanel panel && panel.Children.OfType<WC.TextBlock>().LastOrDefault() is { } label)
                    label.TextWrapping = W.TextWrapping.Wrap;
                link.BorderBrush = WpfDrawing.Brush(category == index ? p.Accent : p.Secondary);
                link.Background = WpfDrawing.Brush(category == index ? p.Control : p.Secondary);
                link.Foreground = WpfDrawing.Brush(category == index ? p.Accent : p.Text);
            }
            searchHint.Text = UiLanguage.Text("搜索") + "   Ctrl+F";
            W.Automation.AutomationProperties.SetName(search, UiLanguage.Text("搜索"));
            noMatches.Text = UiLanguage.Text("没有匹配的项目");
            FilterCategories();
            bool created = false;
            if (!pages.TryGetValue(index, out var page))
            {
                var body = new WC.StackPanel { MaxWidth = 1160, Margin = new(24, 24, 24, 24), HorizontalAlignment = W.HorizontalAlignment.Stretch };
                if (index == 3) BuildProfilePage(body);
                else if (index == 10)
                {
                    if(AiToolsAvailability.Enabled)
                    {
                        aiSettings ??= new(host.CreateAiToolsController(), ownsController: false);
                        body.Children.Add(aiSettings);
                    }
                    else body.Children.Add(AiToolsAvailability.Preview(true));
                }
                else
                {
                    var native = new WpfDesktopSettingsPage(host.DesktopSettings, index,IsLoaded);
                    nativePages.Add(index, native); body.Children.Add(native.Content); created=true;
                }
                page = new() { Content = body, FocusVisualStyle = null, VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = WC.ScrollBarVisibility.Disabled };
                W.Automation.AutomationProperties.SetAutomationId(page, "SettingsPage_" + index);
                page.ScrollChanged += (_, _) => AlignFooter(page); pages.Add(index, page);
            }
            if(activePage!=page)
            {
                // Reparenting an entire settings tree forces WPF to recompute
                // resources, templates and inherited properties on every visit.
                // Keep native pages attached but out of layout and keyboard navigation.
                // Connection and AI editors retain their original unload behavior.
                if(activePage!=null)
                {
                    if(nativePages.ContainsKey(previousCategory))activePage.Visibility=W.Visibility.Collapsed;
                    else content.Children.Remove(activePage);
                }
                activePage=page;
                if(page.Parent==null)content.Children.Add(page);
                page.Visibility=W.Visibility.Visible;
            }
            // Page construction already refreshed the controls and previews.
            if (!created && nativePages.TryGetValue(index, out var nativePage)) nativePage.Refresh();
            if (index == 10) aiSettings?.Refresh();
            if (index == 3)
            {
                profileEditor?.Refresh(); contentEditor?.Refresh();
                // Editing a plan from a game must land on its connection, even if
                // the user last visited the translation-content subpage.
                if (previousCategory != 3 && host.ProfileEditor.ProfileDraft.Returning) SelectProfileSection(1);
                RefreshProfileSections();
                foreach (var text in ((WC.StackPanel)page.Content).Children.OfType<WC.TextBlock>().Where(x => x.Tag is string))
                    text.Text = UiLanguage.Text(Equals(text.Tag, "SettingsHeading") ? host.WpfSettingsNames[index] : host.NativeSettingsDescription(index));
            }
            previousCategory = index; AlignFooter(page); RefreshFooter();
        }
        finally { refreshing = false; }
    }

    private void BuildProfilePage(WC.StackPanel body)
    {
        host.NativePrepareProfilePage(); profileEditor ??= new(host.ProfileEditor); contentEditor ??= new(host.TranslationContent);
        var heading = new WC.TextBlock { FontSize = 26, FontWeight = W.FontWeights.Bold, Margin = new(0, 0, 0, 8), Tag = "SettingsHeading" };
        heading.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Text"); body.Children.Add(heading);
        var description = new WC.TextBlock { TextWrapping = W.TextWrapping.Wrap, Margin = new(0, 0, 0, 16), Tag = "SettingsDescription" };
        description.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted"); body.Children.Add(description);
        var tabs = new WC.WrapPanel();
        for (int i = 0; i < ProfileSections.Length; i++)
        {
            int section = i;
            var tab = WpfThemeResources.Button(ProfileSections[i], null, () => SelectProfileSection(section));
            tab.MinHeight = 36; tab.Padding = new(14, 6, 14, 6); tab.Margin = new(0, 0, 8, 4);
            W.Automation.AutomationProperties.SetAutomationId(tab, "SettingsProfileTab_" + i);
            profileTabs.Add(tab); tabs.Children.Add(tab);
        }
        var tabFrame = new WC.Border { Child = tabs, CornerRadius = new(8), Padding = new(8,8,0,4), Margin = new(0,0,0,12) };
        tabFrame.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Control");
        body.Children.Add(tabFrame);
        profileHint.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted");
        W.Automation.AutomationProperties.SetAutomationId(profileHint, "SettingsProfileHint"); body.Children.Add(profileHint);
        ((WC.Panel)profileEditor.Footer.Parent).Children.Remove(profileEditor.Footer);
        ((WC.Panel)contentEditor.Footer.Parent).Children.Remove(contentEditor.Footer);
        foreach (var view in new W.FrameworkElement[] { profileEditor.Defaults, profileEditor.Connection, contentEditor.Content })
        { profileViews.Add(view); body.Children.Add(view); }
    }
    private void ShowConnection() => SelectProfileSection(1);
    private void SelectProfileSection(int index)
    {
        if (profileSection != index)
        {
            if (pages.TryGetValue(3, out var page)) profileScrollOffsets[profileSection] = page.VerticalOffset;
            profileSection = index; RefreshProfileSections();
            if (pages.TryGetValue(3, out page)) page.ScrollToVerticalOffset(profileScrollOffsets[index]);
            RefreshFooter();
        }
    }
    private void RefreshProfileSections()
    {
        for (int i = 0; i < profileTabs.Count; i++)
        {
            WpfThemeResources.SetButton(profileTabs[i], ProfileSections[i], null, primary: i == profileSection);
            profileViews[i].Visibility = i == profileSection ? W.Visibility.Visible : W.Visibility.Collapsed;
        }
        profileHint.Text = WpfSettingsLayout.Text(profileSection switch
        {
            0 => "选择后立即保存；单个游戏固定使用的方案保持不变。",
            1 => "修改后点击“保存 API 方案”。测试连接不会自动保存。",
            _ => "语言、风格和提示单独保存，切换 API 方案不会改变这些内容。"
        });
    }
    private WC.Button? CurrentSaveButton()
    {
        if (footer.IsVisible) return save;
        if (!profileFooter.IsVisible) return null;
        return profileSection == 1 ? profileEditor?.SaveButton : contentEditor?.SaveButton;
    }

    private void RefreshFooter()
    {
        int category = host.WpfSettingsCategory;
        profileFooter.Visibility = category == 3 && profileSection != 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
        profileFooter.Content = profileSection == 1 ? profileEditor?.Footer : profileSection == 2 ? contentEditor?.Footer : null;
        // Read-only pages and pages with their own explicit save actions do not
        // advertise an unrelated global save button.
        footer.Visibility = category is 0 or 1 or 2 or 4 or 5 or 6 ? W.Visibility.Visible : W.Visibility.Collapsed;
        status.Text = UiLanguage.Text(host.NativeSettingsStatus); save.IsEnabled = host.NativeSettingsReady;
        discard.IsEnabled=host.NativeSettingsReady && host.NativeDesktopHasChanges;
        WpfThemeResources.SetButton(discard,"放弃修改",null);
        saveHint.Text = WpfSettingsLayout.Text("保存待保存的通用、外观和截图选项；API 方案与翻译内容分别保存。");
        WpfThemeResources.SetButton(save, "保存设置", null, primary: true);
    }
    private void AlignFooter(WC.ScrollViewer scroll)
    {
        if (!ReferenceEquals(activePage, scroll) || scroll.ViewportWidth <= 0) return;
        if(pages.GetValueOrDefault(0)==scroll&&nativePages.TryGetValue(0,out var appearance))appearance.AppearanceEditor?.PinPreview(scroll);
        footer.Margin = new(24, 10, 24 + Math.Max(0, scroll.ActualWidth - scroll.ViewportWidth), 10);
        profileFooter.Margin = new(24, 10, footer.Margin.Right, 0);
    }
    public void Dispose()
    {
        host.NativeSettingsStatusChanged -= RefreshFooter; host.ProfileEditor.ProfileNameFocusRequested -= ShowConnection;
        profileEditor?.Dispose(); contentEditor?.Dispose(); aiSettings?.Dispose();
        foreach (var native in nativePages.Values) native.Dispose(); nativePages.Clear(); pages.Clear();
        activePage=null;content.Children.Clear();
    }
}

public sealed partial class MainForm
{
    internal string[] WpfSettingsNames => NativeSettingsNames;
    internal bool WpfSettingsPreparing => false;
    internal int WpfSettingsCategory => _lastSettingsCategory;
    internal void WpfSelectSettings(int index) { NativeSelectSettings(index); }
    internal void NativePrepareProfilePage() => EnsureSettingsCategory(3);
}
