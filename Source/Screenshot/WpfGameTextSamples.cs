using W = System.Windows;
using C = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfGameTextSamples : C.StackPanel, IDisposable
{
    private readonly Func<Task<RecentGame[]>> library;
    private readonly Func<string, ApiSettings> profile;
    private readonly Func<string?> currentGame;
    private readonly Action<string, GameFontPreference> preview;
    private readonly Action<string> trial;
    private readonly C.ComboBox games = NativeDialogControls.Choice([]), matches = NativeDialogControls.Choice([]);
    private readonly C.Primitives.Selector lines;
    private readonly WpfModificationColumns? inlineColumns;
    internal void SetAvailableHeight(double height) => inlineColumns?.SetEditorViewport(height);
    private readonly C.TextBox search = NativeDialogControls.Input("");
    private readonly C.TextBlock status = NativeDialogControls.Text(""), original = NativeDialogControls.Text(""),
        translation = NativeDialogControls.Text(""), origin = NativeDialogControls.Text(""), font = NativeDialogControls.Text("");
    private readonly C.StackPanel results = new();
    private readonly WpfGameDisplayCheck? review;
    private readonly C.Button scan, useFont, useTrial;
    private readonly C.Button? inspectRuntime;
    private CancellationTokenSource? operation;
    private string[] paths = [];
    private Sample[] all = [];
    private GameFontPreference preference = new();
    private bool disposed;
    private readonly bool missingView, inlineMissing;
    private const int PageSize=150;
    private int page;
    private Sample[] filtered=[];
    private int refreshRevision;
    private bool refreshingSaved;
    private GameInfo? scannedGame;
    private ApiSettings? scannedSettings;
    private readonly HashSet<string> picked=new(StringComparer.Ordinal);
    private readonly C.CheckBox onlyMissing=new(), excludeLanguages=new(), excludeRepeats=new(), excludeCandidates=new();
    private readonly C.ComboBox filter=NativeDialogControls.Choice(["全部类别","未译（可补译）","其他语言","重复原文","其他候选","已有译文"]);
    private static readonly string[] MissingGroups=["可以提前翻","等确认游戏当前语言","等游戏显示原文","模型拒绝","空结果","格式错误","超出读取上限","我自己跳过的",GameBrandNames.Group,"不需要翻","其他问题"];
    private readonly C.TextBlock pageCount=NativeDialogControls.Text("");
    private readonly C.Button prev, next, mark, prepare, clear, tasks;
    private readonly Func<GameInfo,ApiSettings,string[],bool>? submit;
    private readonly IReadOnlySet<string> encountered;
    internal sealed record Sample(string Source, string Cached, string File, string Location, bool Eligible=true, int Occurrences=1, string Reason="", string Group="", string Model="",string Locale="")
    {
        public string DisplayStatus=>Cached.Length>0?UiLanguage.Text("已有译文"):Group.Length>0?UiLanguage.Text(Group):Eligible?UiLanguage.Text("未译"):UiLanguage.Text(Reason);
        public override string ToString() => Source.Split('\n')[0].Trim();
    }

    internal WpfGameTextSamples(Func<Task<RecentGame[]>> library, Func<string, ApiSettings> profile,
        Func<string?> currentGame, Action<string, GameFontPreference> preview, Action<string> trial,
        Func<GameInfo,ApiSettings,string[],bool>? submit=null, Action? showTasks=null, bool focusMissing=false, IReadOnlySet<string>? encountered=null, bool checkDisplay=false,
        Action<string>? inspect=null,bool inlineMissing=false)
    {
        missingView=focusMissing;
        this.inlineMissing=inlineMissing;
        this.encountered=encountered??new HashSet<string>(StringComparer.Ordinal);
        this.library = library; this.profile = profile; this.currentGame = currentGame;
        this.preview = preview; this.trial = trial; this.submit=submit;
        review = checkDisplay ? new() : null;
        C.Panel picks = checkDisplay ? new TestControlGrid(220, 2) {Margin=new(0,4,0,6)} : new C.WrapPanel();
        games.MinWidth = 190; games.MaxWidth = 400; games.ItemTemplate = null;
        games.Margin = new(0, 0, 10, 6);
        W.Automation.AutomationProperties.SetAutomationId(games, "TestSampleGame");
        if(checkDisplay){games.MaxWidth=double.PositiveInfinity;games.Margin=new(0);}
        picks.Children.Add(games);if(inlineMissing)games.Visibility=W.Visibility.Collapsed;
        scan = inlineMissing ? WpfThemeResources.Button("读取游戏原文","refresh",()=>_=LoadAsync())
            : NativeDialogControls.Button("读取游戏原文", () => _ = LoadAsync());
        if(checkDisplay) scan.Margin=new(0);
        scan.IsEnabled = false; picks.Children.Add(scan); Children.Add(picks);
        if(inlineMissing)
        {
            scan.Margin=new(0,0,10,0);
            status.Margin=new(0);status.VerticalAlignment=W.VerticalAlignment.Center;
            status.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");
            picks.Children.Add(status);
        }
        else Children.Add(status);
        W.Automation.AutomationProperties.SetAutomationId(scan, "TestSampleRead");
        if(inspect is not null)
        {
            inspectRuntime=NativeDialogControls.Button("游戏取词与回填",()=>
            {
                int index=games.SelectedIndex;
                if(index>=0&&index<paths.Length)inspect(paths[index]);
            });
            inspectRuntime.IsEnabled=false;
            inspectRuntime.Margin=new(0);
            W.Automation.AutomationProperties.SetAutomationId(inspectRuntime,"TestRuntimeTranslation");
            picks.Children.Add(inspectRuntime);
        }
        if (review is not null)
        {
            var group = new C.Expander { Content = results, Margin = new(0, 4, 0, 8) };
            group.Header = TestControlGrid.Heading("从原文和已有译文中选一句");
            W.Automation.AutomationProperties.SetAutomationId(group, "TestGameSamples");
            Children.Add(group); Children.Add(review);
            scan.Click += (_,_) => group.IsExpanded=true;
        }
        else Children.Add(results);
        results.Visibility = W.Visibility.Collapsed;
        const string searchLabel = "搜索原文、已有译文或来源文件";
        if (!inlineMissing) results.Children.Add(NativeDialogControls.Text(searchLabel));
        W.FrameworkElement searchField = inlineMissing ? WpfModificationLayout.Search(search, searchLabel) : search;
        searchField.Margin = new(0, 4, 0, 8);
        if(inlineMissing)
        {
            Children.Remove(picks);
            var toolbar=new TranslationCommandBar(searchField,picks,()=>240){Margin=new(0,2,0,8)};
            searchField.Margin=new(0);
            Children.Insert(0,toolbar);
        }
        else results.Children.Add(searchField);
        W.Automation.AutomationProperties.SetAutomationId(search, "TestSampleSearch");
        matches.ItemTemplate = null; matches.HorizontalContentAlignment = W.HorizontalAlignment.Stretch;
        W.Automation.AutomationProperties.SetAutomationId(matches, "TestSampleLine");
        filter.MinWidth=146;filter.Margin=new(0,0,8,0);
        W.Automation.AutomationProperties.SetAutomationId(filter,"TestSampleMissing");
        var flags=new C.WrapPanel{Margin=new(0,0,0,4)};
        void Flag(C.CheckBox box,string caption,string id,bool initial)
        {
            WpfUiLanguage.Property(box,C.ContentControl.ContentProperty,caption);
            W.Automation.AutomationProperties.SetAutomationId(box,id);
            box.Margin=new(0,0,14,4);box.IsChecked=initial;flags.Children.Add(box);
            void Changed(object sender,W.RoutedEventArgs e)
            {
                // If the active category conflicts with a new exclusion, keep the
                // user's checkboxes and return to the complete list.
                if(filter.SelectedIndex==1&&onlyMissing.IsChecked!=true ||
                   filter.SelectedIndex==2&&excludeLanguages.IsChecked==true ||
                   filter.SelectedIndex==3&&excludeRepeats.IsChecked==true ||
                   filter.SelectedIndex==4&&excludeCandidates.IsChecked==true ||
                   filter.SelectedIndex==5&&onlyMissing.IsChecked==true)
                    filter.SelectedIndex=0;
                if(box!=onlyMissing && box.IsChecked==true && picked.Count>0)
                    foreach(var sample in all.Where(sample=>picked.Contains(sample.Source)&&!PassesExclusions(sample)))
                        picked.Remove(sample.Source);
                Filter();
            }
            box.Checked+=Changed;box.Unchecked+=Changed;
        }
        Flag(onlyMissing,"只看未译","TestSampleOnlyMissing",focusMissing);
        Flag(excludeLanguages,"排除其他语言","TestSampleExcludeLanguages",focusMissing);
        Flag(excludeRepeats,"排除重复原文","TestSampleExcludeRepeats",false);
        Flag(excludeCandidates,"排除其他候选","TestSampleExcludeCandidates",focusMissing);
        results.Children.Add(flags);
        if(focusMissing)filter.ItemsSource=filter.Items.Cast<object>().Concat(MissingGroups.Select(g=>(object)UiLanguage.Text(g))).ToArray();
        filter.SelectedIndex=0;
        filter.SelectionChanged+=(_,_)=>{
            if(filter.SelectedIndex==1)onlyMissing.IsChecked=true;
            if(filter.SelectedIndex==2)excludeLanguages.IsChecked=false;
            if(filter.SelectedIndex==3)excludeRepeats.IsChecked=false;
            if(filter.SelectedIndex==4)excludeCandidates.IsChecked=false;
            if(filter.SelectedIndex==5)onlyMissing.IsChecked=false;
            Filter();
        };
        prev=NativeDialogControls.Button("上一页",()=>{page--;ShowPage();});
        next=NativeDialogControls.Button("下一页",()=>{page++;ShowPage();});
        pageCount.VerticalAlignment=W.VerticalAlignment.Center; pageCount.Margin=new(4,0,8,0);
        var navigation=new C.WrapPanel();
        foreach(var field in new W.UIElement[]{filter,prev,pageCount,next})navigation.Children.Add(field);
        var detail=inlineMissing?new C.StackPanel():results;
        if(inlineMissing)
        {
            // Reuse the same table and selection styling as the offline source list.
            var grid=new NativeRecordGrid(("原文",62),("状态",24),("出现次数",14)).View;
            string[] properties=[nameof(Sample.Source),nameof(Sample.DisplayStatus),nameof(Sample.Occurrences)];
            for(int i=0;i<properties.Length;i++)((C.DataGridTextColumn)grid.Columns[i]).Binding=new W.Data.Binding(properties[i]);
            grid.SetResourceReference(C.DataGrid.ColumnHeaderStyleProperty,typeof(C.Primitives.DataGridColumnHeader));
            grid.Columns[0].MinWidth=140;grid.Columns[0].Width=new(1,C.DataGridLengthUnitType.Star);
            grid.Columns[1].Width=new(170);grid.Columns[2].Width=new(84);
            grid.CanUserSortColumns=false;grid.RowHeight=32;grid.MinHeight=0;
            grid.Margin=new(0,4,0,6);grid.BorderThickness=new(1);
            W.Automation.AutomationProperties.SetAutomationId(grid,"MissingLinesGrid");
            lines=grid;
            navigation.Children.Remove(filter);flags.Children.Insert(0,filter);
            var list=NativeDialogControls.Column(grid,navigation);
            navigation.HorizontalAlignment=W.HorizontalAlignment.Right;
            inlineColumns=new WpfModificationColumns { FitListToContent=true };
            var editor=new C.Border{Child=detail,Padding=new(12),BorderThickness=new(1),CornerRadius=new(4),VerticalAlignment=W.VerticalAlignment.Top};
            editor.SetResourceReference(C.Border.BorderBrushProperty,"Fusion.Border");
            inlineColumns.Children.Add(list);inlineColumns.Children.Add(editor);results.Children.Add(inlineColumns);
        }
        else {lines=matches;results.Children.Add(navigation);results.Children.Add(matches);}
        foreach (var field in new[]{original, translation, origin, font})
        {
            field.TextWrapping = W.TextWrapping.Wrap;
            field.Margin = new(0, 0, 0, 6);
            if(field!=origin || !inlineMissing)detail.Children.Add(field);
        }
        W.Automation.AutomationProperties.SetAutomationId(translation, "TestSampleCached");
        W.Automation.AutomationProperties.SetAutomationId(origin, "TestSampleOrigin");
        C.Panel actions = checkDisplay ? new TestControlGrid(145, 3) { Margin=new(0, 6, 0, 8) } : new C.WrapPanel();
        useFont = NativeDialogControls.Button("用这句试字", () =>
        {
            if (lines.SelectedItem is Sample row) preview(row.Cached.Length > 0 ? row.Cached : row.Source, preference);
        });
        useTrial = NativeDialogControls.Button("带入翻译试用", () =>
        {
            if (lines.SelectedItem is Sample row) trial(row.Source);
        });
        mark=NativeDialogControls.Button("加入待补",TogglePicked);
        clear=NativeDialogControls.Button("清空选择",()=>{picked.Clear();ShowLine();});
        prepare=NativeDialogControls.Button("准备所选译文…",PreparePicked);
        tasks=NativeDialogControls.Button("查看任务",()=>showTasks?.Invoke());
        tasks.Visibility=W.Visibility.Collapsed;
        W.Automation.AutomationProperties.SetAutomationId(mark,"TestSamplePick");
        W.Automation.AutomationProperties.SetAutomationId(prepare,"TestSamplePrepare");
        W.Automation.AutomationProperties.SetAutomationId(next,"TestSampleNext");
        foreach(var button in new[]{prepare,mark,clear,tasks,useFont,useTrial}) { if(checkDisplay)button.Margin=new(0);actions.Children.Add(button); }
        detail.Children.Add(actions);
        if(inlineMissing)
        {
            original.FontWeight=W.FontWeights.SemiBold;
            translation.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");
            var location=new C.Expander{Header=UiLanguage.Text("资源位置"),Content=origin,Margin=new(0,4,0,0)};
            W.Automation.AutomationProperties.SetAutomationId(location,"MissingSourceDetails");
            location.SetResourceReference(W.FrameworkElement.StyleProperty,"Fusion.DetailDisclosure");
            detail.Children.Add(location);
        }
        if(checkDisplay) font.Visibility=W.Visibility.Collapsed;
        if(inlineMissing)status.TextTrimming=W.TextTrimming.CharacterEllipsis;
        if(focusMissing)
        {
            useFont.Visibility=useTrial.Visibility=font.Visibility=W.Visibility.Collapsed;
        }
        games.SelectionChanged += (_, _) => ResetSelection();
        lines.SelectionChanged += (_, _) => ShowLine();
        search.TextChanged += (_, _) => Filter();
        Loaded += async (_, _) =>
        {
            if(inlineMissing&&operation is not null)return;
            if(inlineMissing&&scannedGame is not null){await RefreshSavedTranslations();return;}
            await RefreshGames();
            if(focusMissing && !disposed && scan.IsEnabled && scannedGame is null && operation is null)await LoadAsync();
        };
        games.DropDownOpened += async (_, _) => await RefreshGames();
    }

    private async Task RefreshGames()
    {
        try
        {
            var records = (await library()).Where(g => inlineMissing || g.Saved || g.RecentAt.HasValue)
                .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (disposed) return;
            var next = records.Select(g => g.ExePath).ToArray();
            if (next.Length > 0 && paths.SequenceEqual(next, StringComparer.OrdinalIgnoreCase)) return;
            string? wanted = games.SelectedIndex >= 0 && games.SelectedIndex < paths.Length ? paths[games.SelectedIndex] : currentGame();
            paths = next;
            games.ItemsSource = records.Select(g => g.Name).ToArray();
            games.SelectedIndex = paths.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(paths, p => string.Equals(p, wanted, StringComparison.OrdinalIgnoreCase)));
            if (paths.Length == 0) status.Text = UiLanguage.Text("游戏库为空。导入游戏后可在这里检查原文和已有译文。");
        }
        catch (Exception e) { if (!disposed) status.Text = SafeDiagnosticOutput.ExceptionSummary(e); }
    }

    private void ResetSelection()
    {
        Cancel(); all = []; filtered=[]; picked.Clear(); scannedGame=null; scannedSettings=null;
        lines.ItemsSource = null; search.Clear(); tasks.Visibility=W.Visibility.Collapsed;
        results.Visibility = W.Visibility.Collapsed;
        scan.IsEnabled = games.SelectedIndex >= 0 && games.SelectedIndex < paths.Length;
        if(inspectRuntime is not null)inspectRuntime.IsEnabled=scan.IsEnabled;
        review?.SetGame(scan.IsEnabled ? paths[games.SelectedIndex] : "");
        review?.SetLine("", "");
        status.Text = UiLanguage.Text("读取免费。只查当前游戏和翻译方案的本地数据。");
    }

    internal static Sample[] Read(GameInfo game, ApiSettings settings, CancellationToken token) =>
        ReadLines(game, settings, token, false);
    internal static Sample[] ReadLines(GameInfo game, ApiSettings settings, CancellationToken token, bool includeRuntime,
        IReadOnlySet<string>? encountered=null)
    {
        var catalog = includeRuntime && !OfflineTranslationCapabilities.Inspect(game).CanRead
            ? null : CatalogTranslationPreparation.ReadCatalog(game, settings, token);
        var cache=SavedTranslations(game,settings);
        var eligible=catalog is null ? new HashSet<string>(StringComparer.Ordinal)
            : CatalogTranslationPreparation.Sources(catalog,settings,token).ToHashSet(StringComparer.Ordinal);
        var distinct = new Dictionary<string, Sample>(StringComparer.Ordinal);
        var selected=TranslationLanguagePolicy.Selected(settings);
        string Reason(ExperimentalRpgCatalog.Entry row)
        {
            if(row.Language.Length>0&&selected.Length>0&&!selected.Contains(TranslationLanguagePolicy.Canonical(row.Language)))
                return "其他语言";
            return TranslationLanguagePolicy.PreserveReason(row.Text,settings) switch
            {
                "SOURCE_LANGUAGE_EXCLUDED"=>"其他语言",
                "ALREADY_TARGET_LANGUAGE"=>"已经是目标语言",
                "LANGUAGE_OPTION_NAME"=>"语言选项名称",
                "CHARACTER_INPUT_OR_KEY"=>"输入键或控制字符",
                _ when row.Kind is "native-candidate" or "blueprint-candidate" or "source-unknown" || row.File.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)=>"尚未确认会在游戏画面显示",
                _=>"当前资源未纳入预译"
            };
        }
        var locatedVariants=new HashSet<(string Text,string Location)>();
        void Add(ExperimentalRpgCatalog.Entry row,bool variant)
        {
            token.ThrowIfCancellationRequested();
            if(row.Kind=="unreal-localized-locres")
                locatedVariants.Add((row.Text,row.Location+" · "+row.Language));
            if(variant&&locatedVariants.Contains((row.Text,row.Location)))return;
            bool allowed=eligible.Contains(row.Text);
            distinct.TryGetValue(row.Text,out var prior);
            int count=(prior?.Occurrences??0)+1;
            if(prior!=null&&(prior.Eligible||!variant&&prior.Reason!="其他语言"))
            {distinct[row.Text]=prior with {Occurrences=count};return;}
            string reason=allowed?"":Reason(row);
            if(variant&&!allowed&&reason!="其他语言"&&TranslationLanguagePolicy.ShouldTranslate(row.Text,settings))
            {allowed=true;reason="";}
            if(prior!=null&&!allowed&&(reason=="其他语言"||prior.Reason!="其他语言"))
            {distinct[row.Text]=prior with {Occurrences=count};return;}
            distinct[row.Text]=new(row.Text,cache.GetValueOrDefault(row.Text,""),row.File,row.Location,allowed,count,reason);
        }
        foreach(var row in catalog?.Entries??[])Add(row,false);
        if(game.AdapterId=="unreal")
            foreach(var row in UnrealMenuVariants.Read(game.ExePath,settings,token,inspectVariants:true))Add(row,true);
        if(includeRuntime)
            foreach(var pair in cache)
            {
                token.ThrowIfCancellationRequested();
                if(!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                    distinct.TryAdd(pair.Key,new(pair.Key,pair.Value,UiLanguage.Text("当前方案的本地译文缓存"),"",false));
            }
        var store=TranslationWorkspaceStore.For(game.ExePath,settings);
        if(encountered is {Count:>0}&&catalog is not null&&CatalogTranslationPreparation.SupportsSelection(game))
            foreach(string text in RuntimeCatalogSelection.Additional(catalog,settings,encountered,store,token))
                distinct.TryAdd(text,new(text,cache.GetValueOrDefault(text,""),UiLanguage.Text("本次游戏已遇到"),"",true));
        var receipts=TranslationFallbackReceipts.Read(store);
        var issues=store.Issues().GroupBy(i=>i.Source,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Last(),StringComparer.Ordinal);
        var branches=catalog?.SourceCatalog?.LanguageBranches??(catalog is null?[]:CatalogLanguageBranches.FromEntries(catalog.Entries));
        var locales=branches.GroupBy(b=>b.Source,StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.Select(b=>b.Language).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray(),StringComparer.Ordinal);
        foreach(var source in issues.Keys)
            distinct.TryAdd(source,new(source,cache.GetValueOrDefault(source,""),"","",false));
        foreach(var (key,originalRow) in distinct.ToArray())
        {
            var row=originalRow;
            issues.TryGetValue(key,out var issue);
            string locale=locales.TryGetValue(key,out var values)&&values.Length==1?values[0]:"";
            string group=row.Eligible?"可以提前翻":
                row.Reason is "其他语言" or "已经是目标语言" or "语言选项名称" or "输入键或控制字符" || GameResourcePath.IsProgram(key)?"不需要翻":locale.Length>0?"等确认游戏当前语言":"等游戏显示原文";
            if(GameBrandNames.Keep(key,settings)&&row.File.Length>0&&(row.Cached.Length==0||row.Cached==key))
            {group=GameBrandNames.Group;row=row with{Cached="",Eligible=true};}
            if(issue!=null)group=issue.Code switch{
                TranslationWorkspaceStore.UserSkipped=>"我自己跳过的","provider-refusal"=>"模型拒绝",
                "empty-result" or "empty-entry" or "empty-batch" or "missing-entry"=>"空结果",
                "invalid-response" or "placeholder-mismatch" or "numeric-mismatch" or "format-artifact"=>"格式错误",_=>"其他问题"};
            var model=receipts.TryGetValue(key,out var receipt)&&receipt.TranslationHash==CatalogPersistence182.Hash(row.Cached)?receipt.Model:"";
            distinct[key]=row with{Group=group,Locale=locale,Reason=issue?.Reason??row.Reason,Model=model,Eligible=row.Eligible && group!="我自己跳过的"};
        }
        foreach(var issue in catalog?.SourceCatalog?.Report?.Issues.Where(i=>i.Kind==CatalogIssueKind.Limited)??[])
            distinct.TryAdd("\0limit:"+issue.Source,new(issue.Source,"",issue.Source,"",false,0,issue.Reason,"超出读取上限"));
        return distinct.Values.OrderByDescending(s => s.Cached.Length > 0)
            .ThenByDescending(s => s.Source.Length <= 45 && (s.File.Contains("menu", StringComparison.OrdinalIgnoreCase)
                || s.Location.Contains("UI", StringComparison.OrdinalIgnoreCase)))
            .ThenBy(s => s.Source.Length).ThenBy(s => s.Source, StringComparer.Ordinal).ToArray();
    }

    private static Dictionary<string,string> SavedTranslations(GameInfo game,ApiSettings settings)
    {
        var syntax = CatalogTranslationPreparation.Syntax(game.Engine);
        var cache = RpgTranslationCache.Effective(game.ExePath, settings, syntax, unreal:game.AdapterId == "unreal");
        if(game.AdapterId=="unreal")
            foreach(var pair in RpgTranslationCache.Effective(game.ExePath,settings,syntax,display:true,unreal:true))cache.TryAdd(pair.Key,pair.Value);
        return cache;
    }

    private async Task RefreshSavedTranslations()
    {
        if(refreshingSaved||scannedGame is not {} game||scannedSettings is not {} settings)return;
        refreshingSaved=true;
        int revision=++refreshRevision;
        var snapshot=all;
        try
        {
            var refreshed=await Task.Run(()=>
            {
                var cache=SavedTranslations(game,settings);
                return snapshot.Select(row=>{
                    string value=cache.GetValueOrDefault(row.Source,"");
                    if(row.Group==GameBrandNames.Group&&value==row.Source)value="";
                    return value==row.Cached?row:row with {Cached=value};
                }).ToArray();
            });
            if(disposed||revision!=refreshRevision||operation!=null||all!=snapshot)return;
            if(!refreshed.Where((row,index)=>!ReferenceEquals(row,snapshot[index])).Any())return;
            string? selected=(lines.SelectedItem as Sample)?.Source;
            all=refreshed;RemoveUnavailablePicks();ShowCounts();Filter(page,selected);
        }
        catch(Exception ex){if(!disposed&&revision==refreshRevision)status.Text=SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally{refreshingSaved=false;}
    }
    private void RemoveUnavailablePicks()
    {
        if(picked.Count>0)picked.IntersectWith(all.Where(row=>row.Eligible&&row.Cached.Length==0).Select(row=>row.Source));
    }
    private void ShowCounts()
    {
        status.Text=string.Format(UiLanguage.Text("读到 {0:N0} 条原文，其中 {1:N0} 条已有译文。"),
            all.Count(s=>s.Group!="超出读取上限"),all.Count(s=>s.Cached.Length>0));
        if(!missingView)return;
        var counts=all.Where(s=>s.Cached.Length==0).GroupBy(s=>s.Group).ToDictionary(g=>g.Key,g=>g.Count());
        var options=filter.Items.Cast<object>().Take(6).Concat(MissingGroups.Select(g=>(object)(UiLanguage.Text(g)+" · "+counts.GetValueOrDefault(g).ToString("N0")))).ToArray();
        int selected=filter.SelectedIndex;
        filter.ItemsSource=options;
        filter.SelectedIndex=Math.Max(0,selected);
    }

    private Task LoadAsync()=>DesktopActionErrors.Run(LoadCoreAsync);
    private async Task LoadCoreAsync()
    {
        if (games.SelectedIndex < 0 || games.SelectedIndex >= paths.Length) return;
        refreshRevision++;Cancel(); using var request = new CancellationTokenSource(); operation = request;
        string path = paths[games.SelectedIndex];
        review?.SetLine("", "");
        scan.IsEnabled = false; results.Visibility = W.Visibility.Collapsed;
        status.Text = UiLanguage.Text("正在读取游戏资源…");
        try
        {
            var settings = ApiSettingsSnapshot.Copy(profile(path));
            var witnessed=missingView&&paths.Length==1&&encountered.Count>0&&
                StringComparer.OrdinalIgnoreCase.Equals(path,currentGame())?encountered:null;
            var value = await Task.Run(() =>
            {
                var game = GameDetector.Detect(path);
                return (lines: ReadLines(game, settings, request.Token, review is not null,witnessed), pref: GameFontSettings.Read(path),
                    support: GameFontCapabilities.ForGame(game), access: review is null ? null : OfflineTranslationCapabilities.Inspect(game), game);
            }, request.Token);
            if (request.IsCancellationRequested || disposed) return;
            all = witnessed is null ? value.lines : value.lines.OrderByDescending(line=>witnessed.Contains(line.Source)).ToArray();
            preference = value.pref;
            scannedGame=value.game; scannedSettings=settings;
            if(lines is C.DataGrid)WpfThemeResources.SetButton(scan,"重新读取","refresh");
            RemoveUnavailablePicks();
            font.Text = LibraryDisplayText.Engine(value.game.Engine) + " · " + GameFontSettings.Describe(path) + "  " + UiLanguage.Text(value.support.Limitation);
            ShowCounts();
            if(value.access is {CanRead:false}) status.Text=UiLanguage.Text(value.access.Reason)+" "+status.Text;
            results.Visibility = all.Length > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
            Filter();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e) { if (!request.IsCancellationRequested && !disposed) status.Text = SafeDiagnosticOutput.ExceptionSummary(e); }
        finally
        {
            if (operation == request) { operation = null; scan.IsEnabled = !disposed && games.SelectedIndex >= 0; }
        }
    }

    private bool PassesExclusions(Sample line) =>
        (excludeLanguages.IsChecked!=true || line.Reason!="其他语言") &&
        (excludeRepeats.IsChecked!=true || line.Occurrences==1) &&
        (excludeCandidates.IsChecked!=true || line.Eligible || line.Cached.Length>0 || line.Reason=="其他语言");
    private void Filter(int requestedPage=0,string? selected=null)
    {
        string term = search.Text.Trim();
        bool Matches(string s) => s.Contains(term, StringComparison.CurrentCultureIgnoreCase);
        filtered=all.Where(i=>
            (onlyMissing.IsChecked!=true || i.Cached.Length==0) &&
            (filter.SelectedIndex>=6 ? i.Cached.Length==0 && i.Group==MissingGroups[filter.SelectedIndex-6] : PassesExclusions(i)) &&
            (filter.SelectedIndex switch
            {1=>i.Eligible&&i.Cached.Length==0,2=>i.Reason=="其他语言",3=>i.Occurrences>1,4=>!i.Eligible&&i.Cached.Length==0&&i.Reason!="其他语言",5=>i.Cached.Length>0,_=>true}) &&
            (Matches(i.Source)||Matches(i.Cached)||Matches(i.File)||Matches(i.Location))).ToArray();
        page=requestedPage;ShowPage(selected);
    }
    private void ShowPage(string? selected=null)
    {
        int pages=Math.Max(1,(filtered.Length+PageSize-1)/PageSize);
        page=Math.Clamp(page,0,pages-1);
        lines.ItemsSource=filtered.Skip(page*PageSize).Take(PageSize).ToArray();
        prev.Visibility=next.Visibility=pages>1?W.Visibility.Visible:W.Visibility.Collapsed;
        prev.IsEnabled=page>0;next.IsEnabled=page+1<pages;
        pageCount.Text=pages>1?$"{page+1} / {pages} · {filtered.Length:N0}":filtered.Length.ToString("N0");
        int index=selected==null?-1:Array.FindIndex((Sample[])lines.ItemsSource,row=>row.Source==selected);
        lines.SelectedIndex=index>=0?index:lines.Items.Count>0?0:-1;ShowLine();
    }
    private void TogglePicked()
    {
        if(lines.SelectedItem is not Sample {Eligible:true,Cached.Length:0} row)return;
        if(!picked.Remove(row.Source))
        {
            if(picked.Count>=CatalogJobs182.MaxSelected){status.Text=UiLanguage.Text("每个任务最多选择 200 条原文。");return;}
            picked.Add(row.Source);
        }
        ShowLine();
    }
    private void PreparePicked()
    {
        if(submit is null||scannedGame is null||scannedSettings is null)return;
        if(picked.Count==0 && lines.SelectedItem is Sample {Cached.Length:0,Group:"等确认游戏当前语言",Locale.Length:>0} waiting)
        {
            CatalogConfirmedLanguage.Confirm(scannedGame.ExePath,waiting.Locale);
            _=LoadAsync();return;
        }
        var chosen=picked.Count>0?picked.ToArray():
            lines.SelectedItem is Sample {Eligible:true,Cached.Length:0} row?[row.Source]:[];
        if(chosen.Length==0)return;
        try
        {
            if(!submit(scannedGame,scannedSettings,chosen))return;
            picked.Clear();ShowLine();tasks.Visibility=W.Visibility.Visible;
            status.Text=string.Format(UiLanguage.Text("已加入补译任务，共 {0} 条。完成后可重新读取查看译文。"),chosen.Length);
        }
        catch(Exception e){status.Text=SafeDiagnosticOutput.ExceptionSummary(e);}
    }
    private void ShowLine()
    {
        var row = lines.SelectedItem as Sample;
        review?.SetLine(row?.Source ?? "", row?.Cached ?? "");
        useFont.IsEnabled = useTrial.IsEnabled = row is not null;
        bool canPick=row is {Eligible:true,Cached.Length:0} && scannedGame is not null;
        mark.IsEnabled=canPick;
        mark.Content=UiLanguage.Text(row is not null&&picked.Contains(row.Source)?"移出待补":"加入待补");
        clear.Visibility=picked.Count>0?W.Visibility.Visible:W.Visibility.Collapsed;
        bool canConfirm=row is {Cached.Length:0,Group:"等确认游戏当前语言",Locale.Length:>0};
        prepare.IsEnabled=submit is not null && (picked.Count>0 || canPick || canConfirm);
        prepare.Content=picked.Count>0?string.Format(UiLanguage.Text("准备所选译文（{0}）…"),picked.Count):UiLanguage.Text("补译这句");
        if(canConfirm && picked.Count==0)prepare.Content=string.Format(UiLanguage.Text("确认游戏语言为 {0}"),row!.Locale);
        else if(picked.Count==0 && row?.Group==GameBrandNames.Group)prepare.Content=UiLanguage.Text("翻译这句");
        else if(picked.Count==0 && row?.Group is "模型拒绝" or "空结果" or "格式错误")prepare.Content=UiLanguage.Text("重试");
        original.Text = row is null ? UiLanguage.Text("没有匹配的原文。") : string.Format(UiLanguage.Text("原文　{0}"), row.Source);
        translation.Text = row is null ? "" : row.Cached.Length == 0 ? UiLanguage.Text(row.Eligible?"当前方案还没有这句译文。":row.Reason) : string.Format(UiLanguage.Text("已有译文　{0}"), row.Cached);
        if(row!=null && row.Model.Length>0)translation.Text+=" · "+row.Model;
        if(row is {Cached.Length:0})translation.Text=UiLanguage.Text(row.Group)+" · "+UiLanguage.Text(row.Group switch {
            "等确认游戏当前语言"=>"确认游戏正在使用此语言包后即可提前翻。",
            "等游戏显示原文"=>"还没有证据表明这条资源会显示。游戏显示时会自动翻译。",
            "模型拒绝"=>"接口拒绝了这句。可修改方案的后备模型，再重试。",
            "我自己跳过的"=>"已按你的选择跳过。",
            "超出读取上限"=>"读取在此资源处达到上限。未读到的句数未知。",
            "不需要翻"=>row.Reason.Length>0?row.Reason:"其他语言或程序文字",
            "可以提前翻"=>"可以选中这句并加入预译。",_=>row.Reason});
        origin.Text = row is null ? "" : string.IsNullOrEmpty(row.File) ? UiLanguage.Text("资源位置未知") : row.File + "  " + row.Location;
        if(row is {Occurrences:>1})origin.Text=string.Format(UiLanguage.Text("同一原文出现 {0:N0} 次"),row.Occurrences)+" · "+origin.Text;
        if(row is not null && encountered.Contains(row.Source)&&row.File!=UiLanguage.Text("本次游戏已遇到"))origin.Text=UiLanguage.Text("本次游戏已遇到")+" · "+origin.Text;
    }
    internal void Cancel() { review?.Stop(); var prior = operation; operation = null; prior?.Cancel(); if (!disposed) scan.IsEnabled = games.SelectedIndex >= 0; }
    public void Dispose() { disposed = true; Cancel(); review?.Dispose(); }
}
