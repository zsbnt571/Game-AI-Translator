using W = System.Windows;
using WC = System.Windows.Controls;
using WM = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfLibraryWorkspace : WC.Grid, IDisposable
{
    private readonly ILibraryWorkspaceHost host;
    private readonly WC.Button? undoRemoval;
    private readonly WC.TextBlock heading=new(),count=new(),status=new(),navigationTitle=new(),placeholder=new(){TextTrimming=W.TextTrimming.CharacterEllipsis,TextWrapping=W.TextWrapping.NoWrap,IsHitTestVisible=false,VerticalAlignment=W.VerticalAlignment.Center,Margin=new W.Thickness(34,0,10,0)};
    private readonly WC.TextBox search=new(){Height=34,MaxWidth=430,HorizontalAlignment=W.HorizontalAlignment.Stretch};
    private readonly WC.ComboBox filter=new(){Width=125,Height=34};
    private readonly WC.CheckBox showNames=new(){VerticalAlignment=W.VerticalAlignment.Center,Margin=new(12,3,0,3)},showFrames=new(){VerticalAlignment=W.VerticalAlignment.Center,Margin=new(12,3,0,3)};
    private readonly WC.CheckBox showTags=new(){VerticalAlignment=W.VerticalAlignment.Center,Margin=new(12,3,0,3)};
    private readonly WC.Button import,importMenu,covers,list,upperTitle,lowerTitle,retention;
    private readonly WC.Grid body=new(),shelf=new();
    private readonly WC.ColumnDefinition sidebarColumn;
    private readonly WC.Border sidebar;
    private readonly WC.Grid right;
    private readonly WpfLibraryPageViewport page;
    private readonly WpfLibraryTagPanel? tagPanel;
    private readonly WC.Button? classificationSettings,offline;
    private readonly WC.Button? batchTags;
    private WpfGameSessionWorkspace? detail;
    private bool refreshing;
    private (ThemePalette Palette, ApplicationLanguage Language, Font Font, int Dpi, UiIconColorMode IconColorMode, int IconSize)? canvasPresentation;
    internal WpfLibraryWorkspace(ILibraryWorkspaceHost host)
    {
        this.host=host;ClipToBounds=true;
        sidebarColumn=new(){Width=new W.GridLength(host.WpfSidebarWidth),MinWidth=190,MaxWidth=460};
        ColumnDefinitions.Add(sidebarColumn);ColumnDefinitions.Add(new(){Width=new W.GridLength(4)});ColumnDefinitions.Add(new(){Width=new W.GridLength(1,W.GridUnitType.Star)});
        var side=new WC.Grid{Margin=new W.Thickness(0,12,0,0)};
        side.RowDefinitions.Add(new(){Height=new W.GridLength(30)});side.RowDefinitions.Add(new(){Height=new W.GridLength(1,W.GridUnitType.Star)});side.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        navigationTitle.FontWeight=W.FontWeights.SemiBold;navigationTitle.FontSize=15;
        navigationTitle.Margin=new W.Thickness(16,4,0,4);side.Children.Add(navigationTitle);
        var tree=host.WpfLibraryTree;WC.Grid.SetRow(tree,1);side.Children.Add(tree);
        if(host.LibraryTags is {} sidebarTags)
        {
            classificationSettings=WpfThemeResources.Button("分类显示设置","settings",sidebarTags.ConfigureLibraryTags);
            classificationSettings.HorizontalContentAlignment=W.HorizontalAlignment.Left;classificationSettings.BorderThickness=new(0);classificationSettings.MinHeight=32;
            classificationSettings.Padding=new(8,3,8,3);classificationSettings.FontSize=12;
            W.Automation.AutomationProperties.SetAutomationId(classificationSettings,"LibraryClassificationSettings");
            var sidebarActions=new WC.StackPanel();
            if (host is MainForm offlineHost)
            {
                offline=WpfThemeResources.Button("离线预译","translate",()=>{_=offlineHost.OpenCatalogJobs182();});
                offline.HorizontalContentAlignment=W.HorizontalAlignment.Left;
                offline.BorderThickness=new(1);offline.MinHeight=36;offline.Padding=new(3);
                RefreshOfflineAction();
                W.Automation.AutomationProperties.SetAutomationId(offline,"LibraryOfflineTranslation");
                sidebarActions.Children.Add(offline);
            }
            sidebarActions.Children.Add(classificationSettings);
            var footer=new WC.Border{Child=sidebarActions,Padding=new(8,4,8,4),BorderThickness=new(0,1,0,0)};
            footer.SetResourceReference(WC.Border.BorderBrushProperty,"Fusion.Border");
            W.Automation.AutomationProperties.SetAutomationId(footer,"LibrarySidebarFooter");WC.Grid.SetRow(footer,2);side.Children.Add(footer);
        }
        sidebar=new WC.Border{Child=side,BorderThickness=new W.Thickness(0,0,1,0)};Children.Add(sidebar);
        var split=new WC.GridSplitter{Width=4,Background=WM.Brushes.Transparent,FocusVisualStyle=null,HorizontalAlignment=W.HorizontalAlignment.Stretch,VerticalAlignment=W.VerticalAlignment.Stretch,ResizeDirection=WC.GridResizeDirection.Columns,ResizeBehavior=WC.GridResizeBehavior.PreviousAndNext};
        W.Automation.AutomationProperties.SetAutomationId(split,"LibrarySidebarSplitter");
        W.Automation.AutomationProperties.SetName(split,UiLanguage.Text("调整侧栏宽度"));
        WpfUiLanguage.Property(split,W.Automation.AutomationProperties.NameProperty,"调整侧栏宽度");
        // A compact grip indicates keyboard focus; never outline the full page height.
        split.Template=(WC.ControlTemplate)W.Markup.XamlReader.Parse("""
          <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="GridSplitter"><Grid Background="{TemplateBinding Background}"><Border x:Name="Grip" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Height="32" Width="2" CornerRadius="1" Background="{DynamicResource Fusion.Accent}" Visibility="Collapsed"/></Grid><ControlTemplate.Triggers><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Grip" Property="Visibility" Value="Visible"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
          """);
        split.DragCompleted+=(_,_)=>host.WpfSaveSidebar((int)Math.Round(sidebarColumn.ActualWidth));WC.Grid.SetColumn(split,1);Children.Add(split);
        right=new WC.Grid();right.RowDefinitions.Add(new(){Height=new W.GridLength(1,W.GridUnitType.Star)});right.RowDefinitions.Add(new(){Height=W.GridLength.Auto});WC.Grid.SetColumn(right,2);Children.Add(right);
        foreach(var height in new[]{78d,-1d,-1d,-1d,-1d})body.RowDefinitions.Add(new(){Height=height>=0?new W.GridLength(height):W.GridLength.Auto});
        var top=new WC.Grid{Margin=new W.Thickness(0,18,0,12)};top.ColumnDefinitions.Add(new(){Width=new W.GridLength(1,W.GridUnitType.Star)});top.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        var title=new WC.StackPanel{Orientation=WC.Orientation.Horizontal,VerticalAlignment=W.VerticalAlignment.Center};heading.FontSize=26.667;heading.FontWeight=W.FontWeights.Bold;
        var total=new WC.Border{Child=count,Margin=new(12,0,0,0),Padding=new(10,4,10,4),CornerRadius=new(12),VerticalAlignment=W.VerticalAlignment.Center};
        total.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Control");
        count.FontWeight=W.FontWeights.SemiBold;
        title.Children.Add(heading);title.Children.Add(total);top.Children.Add(title);
        var actions=new WC.StackPanel{Orientation=WC.Orientation.Horizontal,VerticalAlignment=W.VerticalAlignment.Center};
        if(host.LibraryTags is { } tags)
        {
            tagPanel=new(tags);WC.Grid.SetRow(tagPanel,2);body.Children.Add(tagPanel);
            batchTags=WpfThemeResources.Button("批量打标签",null,()=>tags.SetLibraryTagBatch(!tags.LibraryTagBatchMode));
            W.Automation.AutomationProperties.SetAutomationId(batchTags,"LibraryBeginBatchTags");actions.Children.Add(batchTags);
            tags.LibraryTagBatchChanged+=RefreshBatch;
        }
        import=WpfThemeResources.Button("导入游戏","plus",host.WpfImport,true);importMenu=WpfThemeResources.Button("","down",host.WpfImportMenu,true);importMenu.Margin=new W.Thickness(8,0,0,0);importMenu.Padding=new W.Thickness(7);
        if(host is MainForm main182)
        {
            actions.Children.Add(WpfThemeResources.Button("旧组件清单","list",()=>main182.OpenComponentInventory()));
            var tasks182=WpfThemeResources.Button("后台任务","list",()=>{_=main182.OpenCatalogJobs182(showRecords:true);});
            W.Automation.AutomationProperties.SetAutomationId(tasks182,"LibraryCatalogJobs182");actions.Children.Add(tasks182);
        }
        actions.Children.Add(import);actions.Children.Add(importMenu);
        foreach(var button in actions.Children.OfType<WC.Button>())
        {
            button.Height=WpfActionLayout.ControlHeight;
            button.Margin=new(button==actions.Children[0]?0:WpfActionLayout.Gap,0,0,0);
            WpfActionLayout.CenterRowItem(button);
        }
        WC.Grid.SetColumn(actions,1);top.Children.Add(actions);body.Children.Add(top);
        var filters=new WC.Grid();filters.ColumnDefinitions.Add(new(){Width=new W.GridLength(1,W.GridUnitType.Star)});filters.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        var searchAndDisplay=new WC.WrapPanel{VerticalAlignment=W.VerticalAlignment.Center,Margin=new(0,0,10,0)};filters.Children.Add(searchAndDisplay);
        var searchFrame=new WC.Grid{MaxWidth=430,HorizontalAlignment=W.HorizontalAlignment.Left,MinWidth=140};
        searchFrame.SetBinding(WidthProperty,new System.Windows.Data.Binding("ActualWidth"){Source=filters,Converter=new SearchWidthConverter()});
        searchFrame.Children.Add(search);search.Padding=new W.Thickness(34,6,10,6);
        searchFrame.Children.Add(placeholder);
        search.SetBinding(ToolTipProperty,TrimmedCaption.Tip(placeholder));
        W.Automation.AutomationProperties.SetAutomationId(search, "LibrarySearch");
        WpfSearchInteraction.AddClearButton(searchFrame, search);
        WpfSearchInteraction.EnableFind(this, search);
        var searchIcon=new WC.Image{Source=WpfDrawing.Icon("search",UiTheme.Current.SecondaryText),Width=18,Height=18,HorizontalAlignment=W.HorizontalAlignment.Left,Margin=new W.Thickness(10,0,0,0),IsHitTestVisible=false};searchFrame.Children.Add(searchIcon);searchFrame.Margin=new(0,3,0,3);searchAndDisplay.Children.Add(searchFrame);
        filters.RowDefinitions.Add(new(){Height=W.GridLength.Auto});filters.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        var displayOptions=new WC.WrapPanel();searchAndDisplay.Children.Add(displayOptions);
        foreach(var toggle in new[]{showNames,showFrames,showTags})
        {
            toggle.MinHeight=34;toggle.Content=new WC.TextBlock{TextWrapping=W.TextWrapping.Wrap};displayOptions.Children.Add(toggle);
        }
        var displayMenu=new WC.ContextMenu();
        var displayButton=WpfThemeResources.Button("显示选项","down",()=>{displayMenu.IsOpen=true;});
        displayButton.Height=34;displayButton.Margin=new(8,0,0,0);
        W.Automation.AutomationProperties.SetAutomationId(displayButton,"LibraryDisplayOptions");
        displayMenu.PlacementTarget=displayButton;displayMenu.Placement=WC.Primitives.PlacementMode.Bottom;
        foreach(var (toggle,caption,save) in new (WC.CheckBox,string,Action<bool>)[]{(showNames,"显示游戏名称",host.WpfSetShowGameNames),(showFrames,"显示卡片外框",host.WpfSetShowCardFrames),(showTags,"显示标签",host.WpfSetShowGameTags)})
        {
            var choice=new WC.MenuItem{Header=UiLanguage.Text(caption),IsCheckable=true,StaysOpenOnClick=true};
            WpfUiLanguage.Property(choice,WC.HeaderedItemsControl.HeaderProperty,caption);
            choice.Click+=(_,_)=>{save(choice.IsChecked);Refresh();};
            displayMenu.Opened+=(_,_)=>choice.IsChecked=toggle.IsChecked==true;
            displayMenu.Items.Add(choice);
        }
        searchAndDisplay.Children.Add(displayButton);
        filters.SizeChanged+=(_,_)=>{
            bool compact=filters.ActualWidth<1150;
            displayOptions.Visibility=compact?W.Visibility.Collapsed:W.Visibility.Visible;
            displayButton.Visibility=compact?W.Visibility.Visible:W.Visibility.Collapsed;
        };
        W.Automation.AutomationProperties.SetName(search,UiLanguage.Text("搜索名称、标签或便签"));
        WpfUiLanguage.Property(search,W.Automation.AutomationProperties.NameProperty,"搜索名称、标签或便签");
        var view=new WC.StackPanel{Orientation=WC.Orientation.Horizontal,VerticalAlignment=W.VerticalAlignment.Center};
        view.Children.Add(filter);covers=WpfThemeResources.Button("","grid",()=>{host.WpfSetLibraryList(false);Refresh();},true);list=WpfThemeResources.Button("","list",()=>{host.WpfSetLibraryList(true);Refresh();});
        covers.Margin=list.Margin=new W.Thickness(10,0,0,0);covers.Padding=list.Padding=new W.Thickness(7);view.Children.Add(covers);view.Children.Add(list);WC.Grid.SetColumn(view,1);filters.Children.Add(view);
        var filterPanel=new WC.Border{Child=filters,Padding=new(12,8,12,8),Margin=new(0,0,0,8),BorderThickness=new(1),CornerRadius=new(8)};
        filterPanel.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Secondary");
        filterPanel.SetResourceReference(WC.Border.BorderBrushProperty,"Fusion.Border");
        WC.Grid.SetRow(filterPanel,1);body.Children.Add(filterPanel);
        shelf.RowDefinitions.Add(new(){Height=new W.GridLength(40)});shelf.RowDefinitions.Add(new(){Height=W.GridLength.Auto});shelf.Margin=new W.Thickness(0,0,0,12);
        upperTitle=WpfThemeResources.Button("我的游戏","down",()=>host.WpfSectionMenu(true));upperTitle.HorizontalAlignment=W.HorizontalAlignment.Left;upperTitle.BorderThickness=new W.Thickness(0);upperTitle.Padding=new W.Thickness(0,4,8,4);shelf.Children.Add(upperTitle);
        var recent=host.WpfRecentGrid;recent.Margin=new W.Thickness(-24,0,-24,0);NativeGameLibraryGrid.GridFromNativeView(recent)?.SetHorizontalInset(24);WC.Grid.SetRow(recent,1);shelf.Children.Add(recent);WC.Grid.SetRow(shelf,3);body.Children.Add(shelf);
        lowerTitle=WpfThemeResources.Button("我的游戏","down",()=>host.WpfSectionMenu(false));lowerTitle.HorizontalAlignment=W.HorizontalAlignment.Left;lowerTitle.BorderThickness=new W.Thickness(0);lowerTitle.Padding=new W.Thickness(0,4,8,4);
        foreach(var section in new[]{upperTitle,lowerTitle})
        {
            section.FontWeight=W.FontWeights.SemiBold;
            section.FontSize=15;
        }
        var lowerHeading=new WC.Grid();lowerHeading.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});lowerHeading.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});lowerHeading.Children.Add(lowerTitle);var lowerBoundary=new WC.Border{Child=lowerHeading,BorderThickness=new W.Thickness(0,1,0,0),Padding=new W.Thickness(0,10,0,0)};lowerBoundary.SetResourceReference(WC.Border.BorderBrushProperty,"Fusion.Border");WC.Grid.SetRow(lowerBoundary,4);body.Children.Add(lowerBoundary);
        W.Automation.AutomationProperties.SetAutomationId(showNames,"LibraryShowGameNames");
        W.Automation.AutomationProperties.SetAutomationId(showFrames,"LibraryShowCardFrames");
        showNames.Click+=(_,_)=>{if(!refreshing){host.WpfSetShowGameNames(showNames.IsChecked==true);Refresh();}};
        showFrames.Click+=(_,_)=>{if(!refreshing){host.WpfSetShowCardFrames(showFrames.IsChecked==true);Refresh();}};
        W.Automation.AutomationProperties.SetAutomationId(showTags,"LibraryShowGameTags");
        showTags.Click+=(_,_)=>{if(!refreshing){host.WpfSetShowGameTags(showTags.IsChecked==true);Refresh();}};
        retention=WpfThemeResources.Button("保留数量",null,host.WpfEditRetention);retention.HorizontalAlignment=W.HorizontalAlignment.Left;
        body.Margin=new W.Thickness(24,0,24,0);retention.Margin=new W.Thickness(24,0,24,0);NativeGameLibraryGrid.GridFromNativeView(host.WpfMainGrid)?.SetHorizontalInset(24);
        page=new(host.WpfMainGrid,body,retention);page.SetShelf(host.WpfRecentGrid);right.Children.Add(page);
        NativeGameLibraryGrid.AddHoverOverlay(right,host.WpfMainGrid,host.WpfRecentGrid);
        status.FontSize=12;status.MinHeight=22;status.Visibility=W.Visibility.Collapsed;status.VerticalAlignment=W.VerticalAlignment.Center;status.Margin=new W.Thickness(4,0,0,0);var notice=new WC.DockPanel();
        if(host is MainForm owner)
        {
            undoRemoval=WpfThemeResources.Button("撤销移除","back",()=>_=DesktopActionErrors.Run(owner.UndoLastRemoval));
            W.Automation.AutomationProperties.SetAutomationId(undoRemoval,"UndoLibraryRemoval");
            WC.DockPanel.SetDock(undoRemoval,WC.Dock.Right);notice.Children.Add(undoRemoval);
        }
        notice.Children.Add(status);WC.Grid.SetRow(notice,1);right.Children.Add(notice);
        host.WpfUpperHeader=upperTitle;host.WpfLowerHeader=lowerTitle;
        search.TextChanged+=(_,_)=>{placeholder.Visibility=search.Text.Length==0?W.Visibility.Visible:W.Visibility.Collapsed;if(!refreshing)host.WpfSearchText=search.Text;};
        filter.SelectionChanged+=(_,_)=>{if(!refreshing)host.WpfFilterIndex=filter.SelectedIndex;};
        filter.PreviewMouseWheel+=(_,e)=>{if(!filter.IsDropDownOpen)e.Handled=true;};
        AllowDrop=true;DragOver+=(_,e)=>{e.Effects=e.Data.GetDataPresent(W.DataFormats.FileDrop)?W.DragDropEffects.Copy:W.DragDropEffects.None;e.Handled=true;};
        Drop+=async(_,e)=>await ImportDroppedFiles(e.Data);
        host.WpfStatusChanged+=RefreshStatus;
        Refresh();
    }
    private sealed class SearchWidthConverter:System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>Math.Clamp((double)value-415,140,430);
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>W.DependencyProperty.UnsetValue;
    }
    private void RefreshStatus()
    {
        // Idle hotkey hints should not reserve a permanent strip below the
        // library. Keep real operation results and errors visible.
        if(undoRemoval!=null)undoRemoval.Visibility=host is MainForm {CanUndoRemoval:true}?W.Visibility.Visible:W.Visibility.Collapsed;
        string source=host.WpfStatusSource;
        bool show=!string.IsNullOrWhiteSpace(source)&&source!="就绪"&&!source.StartsWith("快捷键已启用：",StringComparison.Ordinal);
        status.Text=show?host.WpfStatusText:string.Empty;
        status.Visibility=show?W.Visibility.Visible:W.Visibility.Collapsed;
    }
    internal Task ImportDroppedFiles(W.IDataObject data)=>DesktopActionErrors.Run(()=>
        data.GetData(W.DataFormats.FileDrop) is string[] files?host.WpfImportPaths(files):Task.CompletedTask);
    private void RefreshOfflineAction()
    {
        if (offline is null) return;
        WpfThemeResources.SetButton(offline,"离线预译","translate",compact:true);
        // This opens a dialog. Only the current tree page should look selected.
        offline.Background = offline.BorderBrush = WM.Brushes.Transparent;
        if (offline.Content is WC.DockPanel panel && panel.Children.OfType<WC.TextBlock>().FirstOrDefault() is { } caption)
            caption.TextWrapping = W.TextWrapping.Wrap;
    }

    internal void Refresh()
    {
        refreshing=true;
        try
        {
            bool home=host.WpfLibraryHome;
            if(!home && detail is null) { detail=new(host.GameDetails); WC.Grid.SetColumn(detail,2);Children.Add(detail); }
            right.Visibility=home?W.Visibility.Visible:W.Visibility.Collapsed;
            if(detail is not null) { detail.Visibility=home?W.Visibility.Collapsed:W.Visibility.Visible; if(!home)detail.Refresh(); }
            var p=UiTheme.Current;Background=body.Background=WpfDrawing.Brush(p.Main);sidebar.Background=WpfDrawing.Brush(UiTheme.Sidebar);sidebar.BorderBrush=WpfDrawing.Brush(p.Border);
            foreach(var text in new[]{heading,status,navigationTitle})text.Foreground=WpfDrawing.Brush(p.Text);
            count.Foreground=WpfDrawing.Brush(p.Accent);
            navigationTitle.Text=UiLanguage.Text("游戏导航");heading.Text=host.WpfLibraryHeading;count.Text=UiLanguage.Text(host.WpfLibraryCount);RefreshStatus();
            if(search.Text!=host.WpfSearchText)search.Text=host.WpfSearchText;
            placeholder.Text=UiLanguage.Text("搜索名称、标签或便签");placeholder.Foreground=WpfDrawing.Brush(p.SecondaryText);placeholder.Visibility=search.Text.Length==0?W.Visibility.Visible:W.Visibility.Collapsed;
            var items=host.WpfFilterItems.Select(UiLanguage.Text).ToArray();if(!filter.Items.Cast<string>().SequenceEqual(items)){filter.Items.Clear();foreach(var item in items)filter.Items.Add(item);}filter.SelectedIndex=host.WpfFilterIndex;
            shelf.Visibility=host.WpfShowShelf?W.Visibility.Visible:W.Visibility.Collapsed;
            ((WC.TextBlock)showNames.Content).Text=UiLanguage.Text("显示游戏名称");W.Automation.AutomationProperties.SetName(showNames,UiLanguage.Text("显示游戏名称"));showNames.IsChecked=host.WpfShowGameNames;showNames.Foreground=WpfDrawing.Brush(p.Text);
            ((WC.TextBlock)showFrames.Content).Text=UiLanguage.Text("显示卡片外框");W.Automation.AutomationProperties.SetName(showFrames,UiLanguage.Text("显示卡片外框"));showFrames.IsChecked=host.WpfShowCardFrames;showFrames.Foreground=WpfDrawing.Brush(p.Text);
            ((WC.TextBlock)showTags.Content).Text=UiLanguage.Text("显示标签");W.Automation.AutomationProperties.SetName(showTags,UiLanguage.Text("显示标签"));showTags.IsChecked=host.WpfShowGameTags;showTags.Foreground=WpfDrawing.Brush(p.Text);
            W.Automation.AutomationProperties.SetName(showTags,UiLanguage.Text("显示标签"));
            tagPanel?.Refresh();
            RefreshBatch();
            RefreshOfflineAction();
            if(classificationSettings is not null){WpfThemeResources.SetButton(classificationSettings,"分类显示设置","settings",compact:true);classificationSettings.Background=WpfDrawing.Brush(UiTheme.Sidebar);}
            WpfThemeResources.SetButton(import,"导入游戏","plus",true);WpfThemeResources.SetButton(importMenu,"","down",true);
            WpfThemeResources.SetButton(upperTitle,UiLanguage.Text("陈列架")+" · "+host.WpfUpperSection,"down",trailingIcon:true);WpfThemeResources.SetButton(lowerTitle,host.LibraryTags?.TagUi.Browser==true?host.WpfLibraryCount:host.WpfLowerSection,"down",trailingIcon:true);
            WpfThemeResources.SetButton(covers,"","grid",!host.WpfListMode);WpfThemeResources.SetButton(list,"","list",host.WpfListMode);
            W.Automation.AutomationProperties.SetName(covers,UiLanguage.Text("封面视图"));W.Automation.AutomationProperties.SetName(list,UiLanguage.Text("列表视图"));W.Automation.AutomationProperties.SetName(importMenu,UiLanguage.Text("更多导入方式"));
            retention.Visibility=host.WpfFilterIndex==2?W.Visibility.Visible:W.Visibility.Collapsed;WpfThemeResources.SetButton(retention,host.WpfRetentionText,null);
            // Each model already invalidates its native canvas when its data,
            // selection, images or viewport change. A stable workspace refresh
            // should not discard all three retained drawings.
            var presentation = (p, UiLanguage.Current, host.Font, host.DeviceDpi, UiIconAppearance.Current, UiIconAppearance.Size);
            if (canvasPresentation != presentation)
            {
                canvasPresentation = presentation;host.NativeLibraryPresentation();
                host.WpfMainGrid.InvalidateVisual(); host.WpfRecentGrid.InvalidateVisual(); host.WpfLibraryTree.InvalidateVisual();
            }
        }
        finally{refreshing=false;}
    }
    private void RefreshBatch()
    {
        if (host.LibraryTags is not { } tags || batchTags is null) return;
        bool browser = tags.TagUi.Browser;
        batchTags.Visibility = browser && tags.LibraryTagBatchAvailable ? W.Visibility.Visible : W.Visibility.Collapsed;
        WpfThemeResources.SetButton(batchTags,tags.LibraryTagBatchMode?"完成选择":"批量打标签",null);
        import.Visibility=importMenu.Visibility=browser?W.Visibility.Collapsed:W.Visibility.Visible;
        count.Visibility=browser?W.Visibility.Collapsed:W.Visibility.Visible;
        tagPanel?.Refresh();
    }
    public void Dispose() { host.WpfStatusChanged-=RefreshStatus; if(host.LibraryTags is {} tags)tags.LibraryTagBatchChanged-=RefreshBatch; page.Dispose(); detail?.Dispose(); }
}

public sealed partial class MainForm
{
    private bool _wpfDetails;
    internal bool WpfLibraryHome=>_currentMainPage=="内嵌翻译"&&!_wpfDetails;
    internal W.FrameworkElement WpfMainGrid=>_libraryGrid.NativeView;
    internal W.FrameworkElement WpfRecentGrid=>_recentShelf.NativeView;
    internal W.FrameworkElement WpfLibraryTree=>_libraryNavigation.NativeView;
    internal int WpfSidebarWidth=>_libraryPreferences.SidebarWidth;
    internal string WpfLibraryHeading=>UiLanguage.Text(LibraryHeadingText);
    internal string WpfLibraryCount=>LibraryCountText;
    internal string WpfStatusText=>UiLanguage.Text(DesktopStatus);
    internal string WpfStatusSource=>DesktopStatus;
    internal string WpfRetentionText=>LibraryRetentionText;
    internal event Action? WpfStatusChanged;
    internal string WpfSearchText{get=>LibrarySearchText;set=>LibrarySearchText=value;}
    internal int WpfFilterIndex{get=>LibraryFilterIndex;set{if(value>=0)LibraryFilterIndex=value;}}
    internal string[] WpfFilterItems=>["全部游戏","已保存","最近玩过","有书签"];
    internal bool WpfShowShelf=>_showRecentShelf;
    internal bool WpfListMode=>_libraryGrid.ListMode;
    internal string WpfUpperSection=>LibraryUpperSectionText;
    internal string WpfLowerSection=>LibraryLowerSectionText;
    internal W.FrameworkElement? WpfUpperHeader {get;set;}
    internal W.FrameworkElement? WpfLowerHeader {get;set;}
    internal void WpfImport()=>ChooseLibraryGame();
    internal async void WpfEditRetention()=>await DesktopActionErrors.Run(EditLibraryRetentionAsync);
    internal Task WpfImportPaths(string[] files)=>ImportLibraryPathsAsync(files,true);
    internal void WpfSetLibraryList(bool list)=>_libraryGrid.SetListMode(list);
    internal void WpfSectionMenu(bool upper)=>ShowLibrarySectionMenu(upper,upper?WpfUpperHeader:WpfLowerHeader);
    internal void WpfSaveSidebar(int width)
    {
        try{_libraryPreferences=LibraryPreferencesStore.Load() with{SidebarWidth=Math.Clamp(width,190,460)};LibraryPreferencesStore.Save(_libraryPreferences);}
        catch(Exception ex){ShowFusionError(ex);}
    }
    internal void WpfImportMenu()
    {
        var menu=new WorkspaceMenu{Font=Font};menu.AddAction("选择游戏程序（可多选）","game",(_,_)=>ChooseLibraryGame());menu.AddAction("扫描文件夹","folder",async(_,_)=>await DesktopActionErrors.Run(()=>ImportLibraryFolderAsync()));
        if(FusionGameFolders.Enabled)
        {
            menu.AddAction("存储管理","folder",async(_,_)=>await ManageStorage());
            menu.AddAction("回收站","trash",async(_,_)=>await ManageStorage(5));
        }
        menu.AddAction("导入检查与恢复","list",async(_,_)=>await DesktopActionErrors.Run(ReviewLastImportAsync));
        menu.AddAction("压缩本地缓存","folder",async(_,_)=>await DesktopActionErrors.Run(CompressLibraryCacheAsync));
        menu.AddAction("批量重新定位","folder",async(_,_)=>await DesktopActionErrors.Run(async()=>{await MoveLibraryAsync();}));
        menu.AddAction("找回失效游戏…","folder",async(_,_)=>await DesktopActionErrors.Run(FindMissingLibraryGames));
        // Keep the popup alive through its click callback; dispose on the next UI turn.
        menu.Closed+=(_,_)=>BeginInvoke((Action)(()=>menu.Dispose()));menu.Show(Cursor.Position);
    }
    internal void WpfLibraryAttached()
    {
        if(_libraryNavigation is LibraryNavigationTree legacy){legacy.Dock=DockStyle.None;_=legacy.Handle;}NativeLibraryPresentation();
    }
}
