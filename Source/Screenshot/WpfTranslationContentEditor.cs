using System.ComponentModel;
using W = System.Windows;
using WC = System.Windows.Controls;
using WD = System.Windows.Data;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfTranslationContentEditor : IDisposable
{
    private readonly ITranslationContentHost host;
    private readonly TranslationContentEditorState state;
    private readonly List<Action> chrome = [];
    private readonly WC.ComboBox target = Choice("TargetLanguage"), source = Choice("SourceLanguageMode"), style = Choice("TranslationStyle");
    private readonly WC.ComboBox offlineBatch=Choice("OfflineBatchSize"),backgroundBatch=Choice("BackgroundBatchSize");
    private readonly WC.WrapPanel languages = new();
    private readonly Dictionary<string, WC.CheckBox> languageChecks = [];
    private readonly WC.TextBlock description = Note(), status = Note();
    private bool syncing;
    internal WC.Border Content { get; }
    internal WC.StackPanel Footer { get; } = new();
    internal WC.Button SaveButton { get; }

    internal WpfTranslationContentEditor(ITranslationContentHost host)
    {
        this.host = host; state = host.ContentDraft;
        var body = new WC.StackPanel();
        WC.TextBlock Heading(string text)
        {
            var block=Text(text);block.FontWeight=W.FontWeights.SemiBold;block.Margin=new(0,0,0,10);
            block.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Text");
            chrome.Add(()=>block.FontSize=Math.Max(16,host.Font.SizeInPoints*96d/72*1.12));
            return block;
        }
        WC.Button Open(string label,string icon,string id,TranslationLibraryView view,bool primary=false)
        {
            var b=WpfThemeResources.Button(label,icon,()=>host.NativeOpenTranslationLibrary(view),primary);
            Identify(b,id);
            chrome.Add(()=>WpfThemeResources.SetButton(b,label,icon,primary));
            return b;
        }
        void Divider()
        {
            var line=new WC.Border{Height=1,Margin=new(0,17,0,17)};
            line.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Border");body.Children.Add(line);
        }
        var languageRow=new WC.Primitives.UniformGrid{Columns=3};
        var fields=new[]{("原文语言",source),("目标语言",target),("提示词预设",style)};
        foreach(var (label,box) in fields)
        {
            var column=new WC.StackPanel{Margin=new(0,0,12,8)};
            if(box==target)Identify(column,"TargetLanguageGroup");
            box.Width=double.NaN;box.HorizontalAlignment=W.HorizontalAlignment.Stretch;
            column.Children.Add(Heading(label));column.Children.Add(box);languageRow.Children.Add(column);
            chrome.Add(()=>W.Automation.AutomationProperties.SetName(box,UiLanguage.Text(label)));
        }
        languageRow.SizeChanged+=(_,e)=>languageRow.Columns=e.NewSize.Width<690?1:3;
        body.Children.Add(languageRow);
        languages.Margin = new(0, 8, 0, 0); Identify(languages, "SourceLanguageCombination");
        foreach (var (code, label) in TranslationLanguagePolicy.Choices)
        {
            var check = new WC.CheckBox { MinHeight = 30, Margin = new(0, 0, 16, 4), VerticalContentAlignment = W.VerticalAlignment.Center };
            Identify(check, "SourceLanguage_" + code); languageChecks.Add(code, check); languages.Children.Add(check);
            chrome.Add(() => { check.Content = UiLanguage.Text(label); W.Automation.AutomationProperties.SetName(check, UiLanguage.Text(label)); });
            check.Checked += (_, _) => ReadLanguages(); check.Unchecked += (_, _) => ReadLanguages();
        }
        body.Children.Add(languages);
        var sourceHint = Text("选择“自选组合”可勾选多种原文语言，至少选择一种。备用语言包不一起翻译；语言选项名称和已是目标语言的文字默认保留。");
        sourceHint.Margin=new(0,2,0,8);body.Children.Add(sourceHint);
        Identify(description,"TranslationStyleDescription");description.Margin=new(0,2,0,0);body.Children.Add(description);
        Divider();
        var heading=Heading("词库");
        var total=Note();total.Margin=new(12,0,0,8);total.VerticalAlignment=W.VerticalAlignment.Center;
        var header=new WC.DockPanel();header.Children.Add(heading);header.Children.Add(total);body.Children.Add(header);
        var packs=Note();Identify(packs,"SelectedGlossaryPacks");packs.Margin=new(0,0,0,12);
        var chips=new WC.WrapPanel{Margin=new(0,0,0,6)};
        body.Children.Add(chips);body.Children.Add(packs);
        var choose=Open("选择词库","list","ChooseGlossaries",TranslationLibraryView.Packs,true);
        var compare=Open("找不同","copy","CompareGlossaries",TranslationLibraryView.Compare);
        var review=Open("查词与冲突","search","ReviewGlossaries",TranslationLibraryView.Review);
        body.Children.Add(NativeDialogControls.Row(choose,compare,review));
        void UpdatePacks()
        {
            var catalog=TranslationLibrary.Catalog();
            var ids=catalog.Normalize(state.PackIds);var selected=catalog.Resolve(ids);
            var lookup=selected.ToDictionary(p=>p.Id);
            var cfg=state.Snapshot();
            var language=new ApiSettings{SourceLanguage=cfg.SourceLanguage,SourceLanguages=cfg.SourceLanguages,TargetLanguage=cfg.TargetLanguage};
            var view=new GlossaryReview(selected,language);
            int inactive=view.Inactive+ids.Length-selected.Length;
            total.Text=UiLanguage.Format($"已选 {ids.Length} 个，暂不生效 {inactive} 个。合计 {view.Rows.Length} 条，同译重复 {view.Repeated} 条，不同译法 {view.Conflicts} 条。");
            review.IsEnabled=view.Rows.Length>0;chips.Children.Clear();
            for(int index=0;index<ids.Length;index++)
            {
                var pack=lookup.GetValueOrDefault(ids[index]);
                bool active=pack!=null && TranslationLibrary.Compatible(pack,language);
                var text=new WC.TextBlock{Text="#"+(index+1)+"   "+(pack==null?UiLanguage.Text("不可用词库"):TranslationLibrary.DisplayName(pack)),
                    TextTrimming=W.TextTrimming.CharacterEllipsis,MaxWidth=290,FontWeight=W.FontWeights.SemiBold};
                text.SetResourceReference(WC.TextBlock.ForegroundProperty,active?"Fusion.Text":"Fusion.Muted");
                var chip=new WC.Border{Child=text,Margin=new(0,0,9,7),CornerRadius=new(7),Padding=new(11,6,11,6),BorderThickness=new(1),
                    ToolTip=pack==null?UiLanguage.Text("不可用词库"):active?TranslationLibrary.DisplayDescription(pack):UiLanguage.Text("当前语言不匹配，暂不生效。")};
                chip.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Control");
                chip.SetResourceReference(WC.Border.BorderBrushProperty,active?"Fusion.Accent":"Fusion.Border");chips.Children.Add(chip);
            }
            packs.Text=ids.Length==0?UiLanguage.Text("未选用"):string.Join(" → ",selected.Select(TranslationLibrary.DisplayName));
            packs.Visibility=ids.Length==0?W.Visibility.Visible:W.Visibility.Collapsed;
        }
        chrome.Add(UpdatePacks);state.PropertyChanged+=PacksChanged;
        void PacksChanged(object? sender,PropertyChangedEventArgs e)
        {
            if(e.PropertyName is null or nameof(state.PackIds) or nameof(state.SourceLanguages) or nameof(state.SourceMode) or nameof(state.TargetLanguage))
            {
                UpdatePacks();
                sourceHint.Visibility=state.SourceMode==SourceLanguageMode.Mixed ? W.Visibility.Visible:W.Visibility.Collapsed;
            }
        }
        extraDetach=()=>state.PropertyChanged-=PacksChanged;
        chrome.Add(()=>sourceHint.Visibility=state.SourceMode==SourceLanguageMode.Mixed?W.Visibility.Visible:W.Visibility.Collapsed);
        Divider();
        var gameOptions=new WC.StackPanel();
        var gender=Check("使用角色性别",nameof(state.CharacterGenderEnhancementEnabled));
        gender.Click+=(_,_)=>{if(gender.IsChecked==true)host.OpenGameGender(state.TargetLanguage);};
        gameOptions.Children.Add(gender);
        var hint=Text("手动选的性别总是生效；这里只管自动识别的。");
        hint.Margin=new(26,0,0,10);Identify(hint,"CharacterGenderEnhancementHint");gameOptions.Children.Add(hint);
        gameOptions.Children.Add(Check("选项带上下文",nameof(state.ChoiceContextEnabled)));
        var context=Text("把选项前 1–3 句对白一起发给 AI 翻译服务作参考；谷歌、必应只发选项。");
        context.Margin=new(26,0,0,10);gameOptions.Children.Add(context);
        gameOptions.Children.Add(Check("游戏自带目标语言时也照常翻译",nameof(state.TranslateBundledByDefault)));
        Row(body,"游戏翻译",gameOptions);
        var batches=new WC.WrapPanel();
        void BatchField(string label,WC.ComboBox box,Action<int> changed)
        {
            var column=new WC.StackPanel{Margin=new(0,0,18,8)};
            box.Width=192;box.MaxDropDownHeight=300;
            column.Children.Add(Heading(label));column.Children.Add(box);
            chrome.Add(()=>W.Automation.AutomationProperties.SetName(box,UiLanguage.Text(label)));
            box.SelectionChanged+=(_,_)=>{
                if(!syncing&&box.SelectedValue is string value&&int.TryParse(value,out int size))changed(size);
            };
            batches.Children.Add(column);
        }
        BatchField("离线预译",offlineBatch,size=>state.OfflineBatchSize=size);
        BatchField("后台预读",backgroundBatch,size=>state.BackgroundBatchSize=size);
        Row(body,"每批最多句数",batches);
        Row(body,"",Text("当前对白立即发送。长句和选项可能分成更小的批次。保存后对新任务和新开启的游戏翻译生效。"));
        var protections=new WC.WrapPanel();
        protections.Children.Add(Check("保留 ID / Code",nameof(state.PreserveIdentifiers)));
        protections.Children.Add(Check("保留数字",nameof(state.PreserveNumbers)));
        protections.Children.Add(Check("保留变量 / 占位符",nameof(state.PreserveVariables)));
        Row(body,"文字保护",protections);
        Divider();
        var library=Open("管理预设与词库","edit","ManageTranslationLibrary",TranslationLibraryView.Presets);
        var promptTitle=new WC.DockPanel{Margin=new(0,0,0,10)};
        WC.DockPanel.SetDock(library,WC.Dock.Right);promptTitle.Children.Add(library);promptTitle.Children.Add(Heading("附加要求"));body.Children.Add(promptTitle);
        var prompt = new WC.TextBox { MinHeight = 112, Height = 112, AcceptsReturn = true, TextWrapping = W.TextWrapping.Wrap,
            VerticalContentAlignment = W.VerticalAlignment.Top, VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto };
        Identify(prompt, "CustomTranslationPrompt"); prompt.SetBinding(WC.TextBox.TextProperty, Binding(nameof(state.Prompt)));
        prompt.PreviewMouseWheel += (_, e) => { WpfSettingsFields.ScrollEditor(prompt, e.Delta, prompt.IsKeyboardFocusWithin); e.Handled = true; };
        prompt.Margin=new(0,0,0,8);body.Children.Add(prompt);
        body.Children.Add(Text("原有自定义提示保留在这里，与所选预设一起使用。"));
        var profileHint=Text(TranslationStylePolicy.ProfileHint);profileHint.Margin=new(0,5,0,12);body.Children.Add(profileHint);
        var save = WpfThemeResources.Button("保存翻译内容", null, () => host.NativeSaveTranslationContent(), primary: true);
        save.HorizontalAlignment = W.HorizontalAlignment.Left; save.MinHeight = 36; save.Padding = new(12, 5, 12, 5);
        SaveButton = save;
        save.ToolTip = "Ctrl+S";
        W.Automation.AutomationProperties.SetAcceleratorKey(save, "Ctrl+S");
        Identify(save, "SaveTranslationContent");
        chrome.Add(() => { WpfThemeResources.SetButton(save, UiLanguage.Text("保存翻译内容"), null, true); save.Background = WpfDrawing.Brush(SettingsColors.PrimaryFill); });
        var actions = new WC.WrapPanel(); save.Margin = new(0, 0, 12, 4); actions.Children.Add(save); Row(Footer, "", actions);
        Identify(status, "TranslationContentStatus"); Row(Footer, "", status); body.Children.Add(Footer);
        Content = new WC.Border { Child = body, CornerRadius = new(8), Padding = new(20, 20, 20, 8), BorderThickness = new(1) };
        Content.SetResourceReference(WC.Border.BackgroundProperty, "Fusion.Secondary"); Content.SetResourceReference(WC.Border.BorderBrushProperty, "Fusion.Border");
        target.SelectionChanged += (_, _) => { if (!syncing && target.SelectedValue is string code) state.TargetLanguage = code; };
        source.SelectionChanged += (_, _) => { if (!syncing && source.SelectedValue is string value && Enum.TryParse<SourceLanguageMode>(value, out var mode)) state.SourceMode = mode; };
        style.SelectionChanged += (_, _) => { if (!syncing && style.SelectedValue is string value && TranslationLibrary.Presets().FirstOrDefault(p=>p.Id==value) is {} chosen) state.Choose(chosen); };
        state.PropertyChanged += StateChanged; Refresh();
    }
    private void ReadLanguages()
    { if (!syncing) state.SetSourceLanguages(languageChecks.Where(p => p.Value.IsChecked == true).Select(p => p.Key)); }
    private void StateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null) { RefreshChoices(); RefreshStatus(); return; }
        if (e.PropertyName is nameof(state.TargetLanguage) or nameof(state.SourceMode) or nameof(state.SourceLanguages) or nameof(state.Style) or nameof(state.PresetId) or nameof(state.PresetText) or nameof(state.OfflineBatchSize) or nameof(state.BackgroundBatchSize)) RefreshChoices();
        else if (e.PropertyName == nameof(state.Status)) RefreshStatus();
    }
    internal void Refresh() { foreach (var apply in chrome) apply(); RefreshChoices(); RefreshStatus(); }
    private void RefreshStatus() => status.Text = UiLanguage.Text(state.Status);
    private void RefreshChoices()
    {
        bool previous = syncing; syncing = true;
        try
        {
            Fill(target, UiTargetLanguageDisplay.DisplayNames.Select(label => new Item(UiTargetLanguageDisplay.CodeFromDisplay(label), UiLanguage.Text(label))), state.TargetLanguage);
            Fill(source, Enum.GetValues<SourceLanguageMode>().Select(value => new Item(value.ToString(), UiLanguage.Text(UiStrings.SourceLanguageName(value)))), state.SourceMode.ToString());
            var selectedId=TranslationLibrary.PresetId(state.Snapshot());
            static IEnumerable<Item> Sizes(int automatic)=>Enumerable.Range(0,GameBatchPolicy.Maximum+1)
                .Select(n=>new Item(n.ToString(),n==0?$"{UiLanguage.Text("自动")} (≤{automatic})":n.ToString()));
            Fill(offlineBatch,Sizes(GameBatchPolicy.OfflineDefault),state.OfflineBatchSize.ToString());
            Fill(backgroundBatch,Sizes(GameBatchPolicy.BackgroundDefault),state.BackgroundBatchSize.ToString());
            var presets=TranslationLibrary.Presets().Where(p=>p.LegacyStyle!=TranslationStyle.Literal||p.Id==selectedId).ToList();
            if(!presets.Any(p=>p.Id==selectedId))presets.Add(new(selectedId,"已保存的自定义预设","已保留这份预设的内容。",state.PresetText));
            Fill(style, presets.Select(p=>new Item(p.Id,TranslationLibrary.DisplayName(p))),selectedId);
            languages.Visibility = state.SourceMode == SourceLanguageMode.Mixed ? W.Visibility.Visible : W.Visibility.Collapsed;
            var selected = state.SourceLanguages;
            foreach (var pair in languageChecks) pair.Value.IsChecked = selected.Contains(pair.Key);
            description.Text = TranslationLibrary.DisplayDescription(presets.First(p=>p.Id==selectedId));
        }
        finally { syncing = previous; }
        static void Fill(WC.ComboBox box, IEnumerable<Item> choices, string selected)
        {
            var items = choices.ToArray();
            if (!box.Items.Cast<Item>().SequenceEqual(items)) box.ItemsSource = items;
            box.SelectedValue = selected;
        }
    }
    private WD.Binding Binding(string property) => new(property) { Source = state, Mode = WD.BindingMode.TwoWay, UpdateSourceTrigger = WD.UpdateSourceTrigger.PropertyChanged };
    private WC.CheckBox Check(string text, string property)
    {
        var box = new WC.CheckBox { MinHeight = 30, Margin = new(0, 0, 12, 4), VerticalContentAlignment = W.VerticalAlignment.Center };
        Identify(box, property); box.SetBinding(WC.Primitives.ToggleButton.IsCheckedProperty, Binding(property));
        chrome.Add(() => { box.Content = new WC.TextBlock { Text = UiLanguage.Text(text), TextWrapping = W.TextWrapping.Wrap }; W.Automation.AutomationProperties.SetName(box, UiLanguage.Text(text)); }); return box;
    }
    private WC.TextBlock Text(string text) { var block = Note(); chrome.Add(() => block.Text = WpfSettingsLayout.Text(text)); return block; }
    private void Row(WC.StackPanel body, string label, W.FrameworkElement value)
    {
        var row = new WpfSettingsFieldRow { Margin = new(0, 0, 0, label.Length == 0 ? 12 : 16) };
        row.ColumnDefinitions.Add(new() { Width = new(206) }); row.ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) });
        var title = Text(label); title.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Text"); title.Margin = new(0, 6, 16, 0);
        row.Children.Add(title); WC.Grid.SetColumn(value, 1); row.Children.Add(value); body.Children.Add(row);
        if (label.Length > 0) chrome.Add(() => W.Automation.AutomationProperties.SetName(value, UiLanguage.Text(label)));
    }
    private static WC.ComboBox Choice(string id)
    {
        var box = new WC.ComboBox { Width = 320, MinHeight = 36, HorizontalAlignment = W.HorizontalAlignment.Left, SelectedValuePath = nameof(Item.Id) };
        Identify(box, id);
        box.PreviewMouseWheel += (_, e) =>
        {
            if (box.IsDropDownOpen) return;
            for (var p = System.Windows.Media.VisualTreeHelper.GetParent(box); p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
                if (p is WC.ScrollViewer scroll) { WpfScrollRouting.Scroll(scroll,e.Delta); break; }
            e.Handled = true;
        };
        return box;
    }
    private static WC.TextBlock Note()
    { var note = new WC.TextBlock { TextWrapping = W.TextWrapping.Wrap }; note.SetResourceReference(WC.TextBlock.ForegroundProperty, "Fusion.Muted"); return note; }
    private static void Identify(W.DependencyObject element, string id) => W.Automation.AutomationProperties.SetAutomationId(element, id);
    private Action? extraDetach;
    public void Dispose() { state.PropertyChanged -= StateChanged;extraDetach?.Invoke(); }
    private sealed record Item(string Id, string Text) { public override string ToString() => Text; }
}
