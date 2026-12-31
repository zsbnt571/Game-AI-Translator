using W = System.Windows;
using WC = System.Windows.Controls;
using WM = System.Windows.Media;
using WA = System.Windows.Automation;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfGameSessionWorkspace : WC.ScrollViewer, IDisposable
{
    private readonly IGameDetailsHost host;
    private readonly WpfViewRefresh refreshQueue;
    private readonly WC.StackPanel content = new() { Margin = new(24,14,24,16) };
    private readonly List<Action> bindings = [];
    private readonly WpfGameNotes notes;
    private readonly WpfNovelModificationWorkspace novel;
    private readonly WpfRenpyModificationWorkspace renpy;
    private readonly Dictionary<string,W.FrameworkElement> views = new();
    private readonly Dictionary<string,WC.ContentControl> gallerySlots = new();
    private readonly WM.ImageBrush artwork = new() { Stretch=WM.Stretch.Uniform, AlignmentX=WM.AlignmentX.Center, AlignmentY=WM.AlignmentY.Center };
    private WpfGameHeroSurface heroSurface = null!;
    private readonly WpfGameTagLine gameTags=new();
    private readonly WC.TextBlock title = new() { FontSize=26.667, FontWeight=W.FontWeights.Bold, Foreground=WM.Brushes.White, TextTrimming=W.TextTrimming.CharacterEllipsis, TextWrapping=W.TextWrapping.Wrap, MaxHeight=104, VerticalAlignment=W.VerticalAlignment.Center };
    private readonly WC.TextBlock subtitle = new() { FontSize=16, Foreground=WM.Brushes.Gainsboro, TextTrimming=W.TextTrimming.CharacterEllipsis, TextWrapping=W.TextWrapping.Wrap, MaxHeight=48 };
    private readonly WC.ComboBox profile = new() { MinWidth=120, MaxWidth=320, Height=36, HorizontalAlignment=W.HorizontalAlignment.Stretch };
    private readonly WC.TextBox path = new() { IsReadOnly=true, Height=36, MinWidth=120, VerticalAlignment=W.VerticalAlignment.Center };
    private WorkspaceProfileChoice[] profileChoices=[];
    private readonly WpfDetailToolHost inline;
    private bool refreshing;
    private readonly WpfTranslationManagementCard managementCard;
    private int Section=>host.GameDetail.Modifying?2:host.GameDetail.Notes?0:host.GameDetail.Section;
    private (string Path,int Section)? displayedSection;
    private readonly Dictionary<(string Path,int Section),double> sectionScroll = new();
    private int sectionRevision;
    private bool disposed;
    internal W.FrameworkElement View(string id) => views[id];

    internal WpfGameSessionWorkspace(IGameDetailsHost host)
    {
        this.host=host; refreshQueue = new(Dispatcher, Refresh);
        // Implicit ScrollViewer styles do not match this derived control.
        // Keep keyboard scrolling, but never draw a frame around the whole page.
        FocusVisualStyle = null;
        host.GameDetailChanged += refreshQueue.Request; Content=content;FontSize=13.333;
        // Keep the old coherent page visible while selecting another game,
        // without a disabled-opacity flash or actions targeting the old game.
        PreviewMouseDown+=(_,e)=>{if(host.GameDetail.SelectionPending)e.Handled=true;};
        PreviewKeyDown+=(_,e)=>{if(host.GameDetail.SelectionPending)e.Handled=true;};
        PreviewTextInput+=(_,e)=>{if(host.GameDetail.SelectionPending)e.Handled=true;};
        VerticalScrollBarVisibility=WC.ScrollBarVisibility.Auto;HorizontalScrollBarVisibility=WC.ScrollBarVisibility.Disabled;
        var state=host.GameDetail;
        inline=new(host);
        ScrollChanged+=(_,e)=>{if(e.OriginalSource==this)inline.OnPageScroll(this,e);};
        inline.PreviewMouseWheel+=(_,e)=>
        {
            if(e.Handled||e.Delta==0||e.OriginalSource is not WM.Visual origin)return;
            for(W.DependencyObject? item=origin;item!=null&&item!=inline;item=WM.VisualTreeHelper.GetParent(item))
            {
                if(item is not WC.ScrollViewer inner)continue;
                if(e.Delta>0?inner.VerticalOffset>0:inner.VerticalOffset<inner.ScrollableHeight)return;
            }
            WpfScrollRouting.Scroll(this,e.Delta);
            e.Handled=true;
        };
        var back=Action("返回游戏库","back",GameDetailAction.Back,"GameBack");
        var compactTitle=Label(state.CompactTitle);compactTitle.FontSize=17;compactTitle.FontWeight=W.FontWeights.SemiBold;
        Add(Row(back,compactTitle));
        var hero=Hero();Add(hero);bindings.Add(()=>Visible(hero,!state.Modifying));
        var plain=Action(state.Launch,"play",GameDetailAction.Launch,"GameLaunch",true);
        var translated=Action(state.TranslateLaunch,"play",GameDetailAction.TranslateLaunch,"GameTranslateLaunch",true);
        var steam=Action(state.SteamTranslateLaunch,"play",GameDetailAction.SteamTranslateLaunch,"GameSteamTranslateLaunch");
        var screenLaunch=Action(state.ScreenTranslation,"translate",GameDetailAction.Screen,"GamePrimaryScreen");
        var steamPlain=Action(state.SteamLaunch,"play",GameDetailAction.SteamLaunch,"GameSteamLaunch");
        WpfUiLanguage.Property(steamPlain,W.FrameworkElement.ToolTipProperty,"通过 Steam 启动游戏，不开启翻译。");
        var launches=Row(plain,steamPlain,
            Action(state.Return,"play",GameDetailAction.Return,"GameReturn",true),Action(state.Restart,"refresh",GameDetailAction.Restart,"GameRestart"),
            Action(state.Exit,"close",GameDetailAction.Exit,"GameExit"),Action("游戏小窗","tool",GameDetailAction.CompactTools,"OpenCompactTools"),Menu("···",null,"more","GameMore"));
        Add(BalancedRow(launches,Row(Label(state.Status),Label(state.Badge))));
        bindings.Add(()=>{
            bool translation=Section==1&&state.Launch.Visible;
            Visible(steam,translation&&!state.ScreenTranslationPrimary&&state.SteamTranslateLaunch.Visible);
            Visible(translated,translation&&!state.ScreenTranslationPrimary&&state.TranslateLaunch.Visible);
            Visible(screenLaunch,translation&&state.ScreenTranslationPrimary&&state.ScreenTranslation.Visible);
            Visible(plain,state.Launch.Visible);
            Visible(steamPlain,state.SteamLaunch.Visible);
        });
        var missingPath=Row(Label(state.MissingPath),Action(state.Relink,"folder",GameDetailAction.Relink,"GameRelink"));
        Add(missingPath);bindings.Add(()=>Visible(missingPath,state.MissingPath.Visible));
        var sections=Row(Tab(state.TranslationTab,GameDetailAction.TranslationTab,"translate","GameTranslationTab"),
            Tab(state.ModificationTab,GameDetailAction.ModificationTab,"tool","GameModificationTab"),Tab(state.NotesTab,GameDetailAction.NotesTab,"edit","GameNotesTab"),
            SectionTab("截图与录像","image",3,GameDetailAction.MediaTab,"GameMedia"),SectionTab("游戏文件与存档","folder",4,GameDetailAction.FilesTab,"GameFiles"));
        var sectionBar=new WC.Border{Child=sections,Padding=new(8,6,8,0),CornerRadius=new(8)};
        sectionBar.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Secondary");
        Add(sectionBar);
        notes=new(host);Add(notes);bindings.Add(()=>Visible(notes,state.Notes));
        var feedback=Label(state.ActionFeedback,hideEmpty:true);Add(feedback);
        var logs=Action(state.LoaderFolder,"folder",GameDetailAction.Folder,"GameLoaderLogFolder");
        logs.HorizontalAlignment=W.HorizontalAlignment.Left;Add(logs);
        bindings.Add(()=>{if(state.UnsupportedModification&&state.ActionFeedback.Text==host.NativeCommonModificationStatus)Visible(feedback,false);});
        var timing=Register("GameLaunchTiming",Label(state.LaunchTiming,hideEmpty:true));
        var columns=Register("GameTranslationColumns",new TranslationColumns());columns.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});columns.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});columns.RowDefinitions.Add(new(){Height=W.GridLength.Auto});columns.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        var left=new WC.StackPanel();left.Children.Add(Heading("翻译设置"));
        var profileRow=new WC.Grid{Margin=new(0,8,0,8)};profileRow.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});profileRow.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star),MaxWidth=320});profileRow.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        var profileCaption=Text("翻译服务");profileCaption.Margin=new(0,0,12,0);profileRow.Children.Add(profileCaption);Register("GameProfile",profile);WC.Grid.SetColumn(profile,1);profileRow.Children.Add(profile);
        var edit=Action("编辑","edit",GameDetailAction.Profile,"GameProfileEdit");edit.Margin=new(12,0,0,0);WC.Grid.SetColumn(edit,2);profileRow.Children.Add(edit);left.Children.Add(profileRow);
        profile.SelectionChanged+=(_,_)=>{if(!refreshing&&!host.GameDetail.SelectionPending&&profile.SelectedItem is WorkspaceProfileChoice choice)host.NativeSelectWorkspaceProfile(true,choice.Id);};
        profile.PreviewMouseWheel+=(_,e)=>{if(profile.IsDropDownOpen)return;WpfScrollRouting.Scroll(this,e.Delta);e.Handled=true;};
        var summary=TextView("");bindings.Add(()=>summary.Text=UiLanguage.Text(host.NativeGameProfileSummary));left.Children.Add(summary);
        var recovery=Action(state.TranslateLaunch,"play",GameDetailAction.TranslateLaunch,"GameReconnect",true);
        var install=Action(state.Install,"refresh",GameDetailAction.Install,"GameInstall");
        WpfUiLanguage.Property(install,W.FrameworkElement.ToolTipProperty,"安装或更新这款游戏用来读取原文、显示译文的组件。");
        left.Children.Add(Row(translated,steam,screenLaunch,Action(state.ToggleTranslation,"translate",GameDetailAction.Toggle,"GameTranslationToggle",true),recovery));
        bindings.Add(()=>Visible(recovery,!state.Launch.Visible&&state.TranslateLaunch.Visible));
        left.Children.Add(Label(state.TranslationStatus,true));
        left.Children.Add(Row(Action(state.PrepareRemaining,"translate",GameDetailAction.PrepareText,"GamePrepareRemaining")));
        var editions=Action("译文文本","translate",GameDetailAction.TranslationEditions,"GameMixedTranslation");
        bindings.Add(()=>Visible(editions,host.NativeEditionAvailable));
        var retry=CreateAction("重试失败项","refresh",GameDetailAction.Retry,"GameRetry");
        bindings.Add(()=>
        {
            var action=state.Retry;
            retry.IsEnabled=action.Visible&&action.Enabled;
            WpfThemeResources.SetButton(retry,action.Visible?action.Text:"重试失败项","refresh",false);
        });
        WC.Button[] buttons=[
            Action(state.PrepareText,"translate",GameDetailAction.PrepareText,"GamePrepare"),editions,
            Action(state.MissingText,"translate",GameDetailAction.MissingText,"GameMissingText"),
            Action("译文与术语","edit",GameDetailAction.Manage,"GameManage"),
            Action("角色性别","edit",GameDetailAction.CharacterGender,"OpenGameGender")];
        if(FusionGameFolders.Enabled)
            buttons=[..buttons,Action("打开 Fusion 资料夹","folder",GameDetailAction.FusionFolder,"GameFusionFolder")];
        WC.Button[] tools=[
            Action("翻译诊断","list",GameDetailAction.Diagnostics,"TranslationDiagnostics"),
            Action("问题报告","list",GameDetailAction.ProblemRecords,"ProblemRecords"),retry,install];
        WpfUiLanguage.Property(views["TranslationDiagnostics"],W.FrameworkElement.ToolTipProperty,"查看连接、取词进度和失败原因。");
        var manage=new WpfTranslationManagementCard(host,Heading("译文管理"),buttons,tools,Label(state.EntryCoverage,true),refreshQueue.Request);
        managementCard=manage;bindings.Add(()=>manage.Refresh(Section==1));
        var manageCard=Card(manage);
        columns.Children.Add(Card(left));columns.Children.Add(manageCard);Add(columns);bindings.Add(()=>{ columns.StackCards=host.StackDetailTranslationCards;Visible(columns,Section==1); });
        Add(inline);
        var display=new WC.StackPanel();var options=new WC.StackPanel{Visibility=W.Visibility.Collapsed};
        var fold=Register("GameDisplayExpand",WpfThemeResources.Button("展开显示设置","down",()=>Visible(options,options.Visibility!=W.Visibility.Visible)));
        void SetFold(){bool open=options.Visibility==W.Visibility.Visible;WpfThemeResources.SetButton(fold,open?"收起显示设置":"展开显示设置",open?"up":"down");}
        options.IsVisibleChanged+=(_,_)=>SetFold();bindings.Add(SetFold);
        var screen=Action(state.ScreenTranslation,"translate",GameDetailAction.Screen,"GameScreenTranslation");
        bindings.Add(()=>Visible(screen,!state.ScreenTranslationPrimary&&state.ScreenTranslation.Visible));
        display.Children.Add(BalancedRow(Heading("显示设置"),Row(screen,fold)));
        options.Children.Add(Row(Text("游戏内字体"),Label(state.FontPreference),Action(state.FontEdit,"edit",GameDetailAction.Font,"GameFontEdit")));
        var fontSize=new WpfGameFontSize(host);options.Children.Add(fontSize);bindings.Add(fontSize.Refresh);
        options.Children.Add(Row(Text("译文显示"),Label(state.RenderingCapability)));
        options.Children.Add(Row(Text("扫描开关"),Label(state.ScanKey),Action(state.ScanKeyEdit,"edit",GameDetailAction.Keys,"GameScanKeyEdit")));
        display.Children.Add(Label(state.ScreenStatus,true));display.Children.Add(options);
        var displayCard=Card(display);Add(displayCard);bindings.Add(()=>Visible(displayCard,Section==1));
        // The page owns vertical scrolling. Tables and detail panes retain
        // their bounded viewports, but an entire editor needs no second shell.
        // Speed is a common modification tool for every engine. Keep its
        // independent backend, but let each editor own its category visibility.
        novel=new(host.Novel,CommonSpeed("NovelCommonSpeed"));renpy=new(host.Renpy,CommonSpeed("RenpyCommonSpeed"));
        var rpg=host.NativeRpgView;Add(rpg);bindings.Add(()=>Visible(rpg,state.RpgModification));
        if(host.NativeRpgCommonSpeedSlot is {} speedSlot)speedSlot.Content=CommonSpeed("RpgCommonSpeed");
        Add(novel);bindings.Add(()=>Visible(novel,state.NovelModification));
        Add(renpy);bindings.Add(()=>Visible(renpy,state.RenpyModification));
        var unsupported=new WC.StackPanel();var common=WpfThemeResources.Button("常用",null,()=>{},true);common.HorizontalAlignment=W.HorizontalAlignment.Left;common.Margin=new(0,0,0,12);
        Register("CommonModificationCategories",common);
        var commonToggle=Register("CommonModificationToggle",WpfThemeResources.Button("开启修改","tool",async()=>{if(!host.GameDetail.SelectionPending)await host.NativeToggleCommonModification();}));
        commonToggle.HorizontalAlignment=W.HorizontalAlignment.Left;commonToggle.Height=36;
        var commonStatus=Register("CommonModificationStatus",TextView(""));unsupported.Children.Add(Row(commonStatus,commonToggle));
        unsupported.Children.Add(common);
        bindings.Add(()=>{var action=host.NativeCommonModificationAction;commonToggle.IsEnabled=action.Enabled;WpfThemeResources.SetButton(commonToggle,action.Text,"tool",false);commonStatus.Text=UiLanguage.Text(host.NativeCommonModificationStatus);});
        unsupported.Children.Add(CommonSpeed("UnsupportedCommonSpeed", "此游戏暂未提供可读取的通用修改数据。识别到可用能力后，会在这里显示。"));
        Add(unsupported);bindings.Add(()=>Visible(unsupported,state.UnsupportedModification));
        var gallery=new WpfGalleryControls(host,"GameGallery");
        WC.ContentControl? galleryOwner=null;
        bindings.Add(()=>
        {
            string id=state.RpgModification?"RpgCommonSpeed":state.NovelModification?"NovelCommonSpeed":state.RenpyModification?"RenpyCommonSpeed":"UnsupportedCommonSpeed";
            if(state.Modifying&&gallerySlots.TryGetValue(id,out var slot)&&slot!=galleryOwner)
            {
                if(galleryOwner!=null)galleryOwner.Content=null;
                slot.Content=gallery;
                galleryOwner=slot;
            }
            gallery.Refresh(state.Modifying);
        });
        var files=new WC.StackPanel();files.Children.Add(Heading("游戏文件与存档"));
        var pathRow=new WC.Grid();pathRow.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});pathRow.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        Register("GamePath",path);WpfUiLanguage.Property(path,WA.AutomationProperties.NameProperty,"启动文件");pathRow.Children.Add(path);
        var folder=Action(state.FolderOpen,"folder",GameDetailAction.Folder,"GameFolderOpen");folder.Margin=new(8,0,0,0);WC.Grid.SetColumn(folder,1);pathRow.Children.Add(folder);
        files.Children.Add(pathRow);
        if(FusionGameFolders.Enabled)
            files.Children.Add(Row(Action("打开 Fusion 资料夹","folder",GameDetailAction.FusionFolder,"GameFilesFusionFolder"),
                Text("查看本游戏的设置、封面、译文、笔记和媒体。")));
        files.Children.Add(Text("存档位置识别尚未接入，可先打开游戏文件夹。"));
        var details=new WC.StackPanel();foreach(var label in new[]{state.Info,state.Query,state.FileStatus,state.Media,state.CoverDetails,state.Feedback,state.Configuration,state.Hint})details.Children.Add(Label(label,true));
        var fileMore=new WC.Expander{Header=UiLanguage.Text("文件详情"),Content=details};bindings.Add(()=>fileMore.Header=UiLanguage.Text("文件详情"));files.Children.Add(fileMore);
        var info=new WC.StackPanel();info.Children.Add(Heading("游戏资料"));
        var position=Register("GameFileCoverPosition",WpfThemeResources.Button("调整位置",null,()=>{heroSurface.BeginAdjust();heroSurface.BringIntoView();}));
        var capture=Action("截图作封面","image",GameDetailAction.CaptureCover,"GameCaptureCover");
        var rename=Action(state.Rename,"edit",GameDetailAction.Rename,"GameRename");
        info.Children.Add(Row(rename,capture,Action(state.CoverEdit,"image",GameDetailAction.Cover,"GameFileCover"),position));
        bindings.Add(()=>{capture.IsEnabled=state.CoverEdit.Enabled;position.IsEnabled=host.WpfSessionArtworkSource!=null&&state.CoverEdit.Enabled;});
        var diagnostic=new WC.StackPanel();diagnostic.Children.Add(Heading("最近诊断"));diagnostic.Children.Add(timing);diagnostic.Children.Add(Label(state.Diagnostic,true));
        diagnostic.Children.Add(Row(Action("查看诊断报告",null,GameDetailAction.Report,"GameDiagnosticReport"),
            Action("打开诊断报告目录","folder",GameDetailAction.ReportFolder,"GameReportFolder")));
        bindings.Add(()=>views["GameDiagnosticReport"].IsEnabled=state.CanOpenDiagnostic);
        foreach(var group in new[]{files,info,diagnostic}){var item=Card(group);Add(item);bindings.Add(()=>Visible(item,Section==4));}
        Loaded+=(_,_)=>Refresh();
        // An empty grid or an exhausted inner scroller must not swallow the
        // wheel. Observe handled events too, and route only at its boundary.
        AddHandler(System.Windows.Input.Mouse.PreviewMouseWheelEvent,
            new System.Windows.Input.MouseWheelEventHandler((_,e)=>WpfScrollRouting.BubbleAtBoundary(this,e)),true);
    }
    private T Register<T>(string id,T view) where T:W.FrameworkElement {views.Add(id,view);WA.AutomationProperties.SetAutomationId(view,id);return view;}
    private W.FrameworkElement CommonSpeed(string id,string? description=null)
    {
        var speed=Register(id,new WpfGameSpeedControl(compact:true));
        speed.Commit=async rate=>
        {
            await host.NativeSetGameSpeed(rate);
            // The page refresh is coalesced. Confirm before the control leaves
            // its pending state, instead of briefly restoring the old rate.
            speed.SetState(host.NativeGameSpeedState);
        };
        var panel=new WC.StackPanel();panel.Children.Add(speed);
        var groups=new WC.StackPanel();groups.Children.Add(Card(panel));
        if(description!=null)groups.Children.Add(Text(description));
        gallerySlots[id]=new WC.ContentControl();var galleryCard=Card(gallerySlots[id]);galleryCard.Margin=new(0,8,0,0);groups.Children.Add(galleryCard);
        var skip=Register(id+"StorySkip",WpfThemeResources.Button("快进到下一处选择","play",async()=>await host.NativeStorySkip(false)));
        var stop=Register(id+"StorySkipStop",WpfThemeResources.Button("停止快进",null,async()=>await host.NativeStorySkip(true)));
        var story=new WC.StackPanel();story.Children.Add(Row(skip,stop));var storyCard=Card(story);storyCard.Margin=new(0,8,0,0);groups.Children.Add(storyCard);
        var hint=Text("剧情快进会跳过未读对白，遇到选择时停止。倍速无效时可使用此功能。");story.Children.Add(hint);
        bindings.Add(()=>{Visible(galleryCard,host.NativeGalleryVisible);speed.SetState(host.NativeGameSpeedState);Visible(storyCard,host.NativeStorySkipVisible);skip.IsEnabled=stop.IsEnabled=host.NativeStorySkipEnabled;});return groups;
    }
    private void Add(W.FrameworkElement view){view.Margin=new(0,0,0,12);content.Children.Add(view);}
    private static void Visible(W.FrameworkElement view,bool show)=>view.Visibility=show?W.Visibility.Visible:W.Visibility.Collapsed;
    private static WC.TextBlock TextView(string value) => new(){Text=UiLanguage.Text(value),TextWrapping=W.TextWrapping.Wrap,VerticalAlignment=W.VerticalAlignment.Center,Margin=new(0,4,0,5)};
    private WC.TextBlock Text(string value)
    {
        var text=TextView(value);
        bindings.Add(()=>text.Text=UiLanguage.Text(value));return text;
    }
    private WC.TextBlock Heading(string value){var text=Text(value);text.FontSize=16;text.FontWeight=W.FontWeights.Bold;return text;}
    private WC.TextBlock Label(DesktopLabelState state,bool hideEmpty=false)
    {
        // Dynamic labels have one binding. A preceding Text("") binding used
        // to clear and restore every label even when the status was unchanged,
        // invalidating text measurement and the surrounding detail layout.
        var text=TextView(state.Text);bindings.Add(()=>{text.Text=UiLanguage.Text(state.Text);Visible(text,state.Visible&&(!hideEmpty||state.Text.Length>0));});return text;
    }
    private static WC.WrapPanel Row(params W.FrameworkElement[] children)=>WpfActionLayout.Row(children);
    internal static WC.Border Card(W.FrameworkElement content)
    {
        var card=new WC.Border{Child=content,Padding=new(16),BorderThickness=new(1),CornerRadius=new(8)};
        card.SetResourceReference(WC.Border.BorderBrushProperty,"Fusion.Border");
        card.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Secondary");
        return card;
    }
    private WC.Button Action(string text,string? icon,GameDetailAction action,string id,bool primary=false,bool overlay=false)
    {
        var button=CreateAction(text,icon,action,id,primary);
        bindings.Add(()=>WpfThemeResources.SetButton(button,text,icon,primary,coverOverlay:overlay&&host.WpfSessionArtworkSource is not null));return button;
    }
    private WC.Button CreateAction(string text,string? icon,GameDetailAction action,string id,bool primary=false)
    {
        var button=Register(id,WpfThemeResources.Button(text,icon,()=>{Dispatch(action,id);},primary));button.Height=36;button.MinWidth=text.Length>0?72:36;return button;
    }
    private WC.Button Action(DesktopActionState state,string? icon,GameDetailAction action,string id,bool primary=false,bool overlay=false)
    {
        var button=Register(id,WpfThemeResources.Button(state.Text,icon,()=>{Dispatch(action,id);},primary));button.Height=36;button.MinWidth=state.Text.Length>0?72:36;
        // Bind a changing caption once. Replaying the initial caption before
        // the current one rebuilt the button's icon/text on every status tick.
        bindings.Add(()=>{button.IsEnabled=state.Enabled;Visible(button,state.Visible);WpfThemeResources.SetButton(button,state.Text,icon,primary,coverOverlay:overlay&&host.WpfSessionArtworkSource is not null);});return button;
    }
    private WC.Button Tab(DesktopActionState state,GameDetailAction action,string icon,string id)
    {
        var button=Action(state,icon,action,id);button.SetResourceReference(W.FrameworkElement.StyleProperty,"Fusion.TabButton");bindings.Add(()=>{button.Background=WM.Brushes.Transparent;button.BorderThickness=new(0,0,0,state.Primary?2:0);button.SetResourceReference(WC.Control.BorderBrushProperty,"Fusion.Accent");});return button;
    }
    private void Dispatch(GameDetailAction action,string id)
    {
        if(host.GameDetail.SelectionPending)return;
        if(action is GameDetailAction.PrepareText or GameDetailAction.TranslationEditions or GameDetailAction.MissingText or GameDetailAction.Manage or GameDetailAction.Diagnostics)
            _=inline.Open(action,prepareNow:id=="GamePrepareRemaining");
        else host.NativeGameAction(action);
    }
    private WC.Button SectionTab(string title,string icon,int section,GameDetailAction action,string id)
    {
        var button=Action(title,icon,action,id);button.SetResourceReference(W.FrameworkElement.StyleProperty,"Fusion.TabButton");
        bindings.Add(()=>{button.Background=WM.Brushes.Transparent;button.BorderThickness=new(0,0,0,Section==section?2:0);button.SetResourceReference(WC.Control.BorderBrushProperty,"Fusion.Accent");});
        return button;
    }
    internal static W.FrameworkElement BalancedRow(W.FrameworkElement left,W.FrameworkElement right)
    {
        var grid=new ActionHeaderGrid();grid.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        right.HorizontalAlignment=W.HorizontalAlignment.Right;right.VerticalAlignment=W.VerticalAlignment.Center;
        grid.Children.Add(left);WC.Grid.SetColumn(right,1);grid.Children.Add(right);return grid;
    }
    private sealed class ActionHeaderGrid:WC.Grid
    {
        protected override W.Size MeasureOverride(W.Size available)
        {
            if(double.IsFinite(available.Width))ColumnDefinitions[1].MaxWidth=available.Width*.45;
            return base.MeasureOverride(available);
        }
    }
    private WC.Button Menu(string text,string? icon,string kind,string id,bool primary=false)
    {
        WC.Button? button=null;button=Register(id,WpfThemeResources.Button(text,icon,()=>{if(!host.GameDetail.SelectionPending)host.NativeGameMenu(kind,button!);},primary));button.Height=36;button.MinWidth=36;bindings.Add(()=>WpfThemeResources.SetButton(button,text,icon,primary));return button;
    }
    private W.FrameworkElement Hero()
    {
        var text=new WC.StackPanel();var row=new HeroTitleRow();row.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto,MaxWidth=680});row.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});row.Children.Add(title);
        subtitle.Margin=new(0,2,0,0);text.Children.Add(row);text.Children.Add(subtitle);text.Children.Add(Register("GameDetailTags",gameTags));
        var edit=Action(host.GameDetail.CoverEdit,"image",GameDetailAction.Cover,"GameCoverEdit",overlay:true);
        heroSurface=new(artwork,text,edit){SaveFrame=host.NativeSaveCoverFrame,CompactCover=!host.LargeDetailCover};
        var border=Register("GameHero",new WC.Border{Child=heroSurface,CornerRadius=new(8)});
        border.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Control");
        return border;
    }
    internal void Refresh()
    {
        if(refreshing||host.IsDisposed||!IsVisible)return;refreshing=true;
        try
        {
            content.IsHitTestVisible=!host.GameDetail.SelectionPending;
            if(host.GameDetail.SelectionPending)return;
            var section=(host.GamePathText.ToUpperInvariant(),Section);
            inline.SetContext(section.Item1,host.NativeWorkspaceProfileId(true)+"|"+host.NativeGameProfileSummary,Section);
            if(displayedSection!=section)
            {
                if(displayedSection is {} previous)sectionScroll[previous]=VerticalOffset;
                if(sectionScroll.Count>128)sectionScroll.Remove(sectionScroll.Keys.First());
                displayedSection=section;int revision=++sectionRevision;
                var saved=sectionScroll.GetValueOrDefault(section);
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
                {
                    if(disposed||revision!=sectionRevision||displayedSection!=section)return;
                    ScrollToVerticalOffset(saved);
                }));
            }
            foreach(var binding in bindings)binding();title.Text=host.WpfSessionTitle;title.ToolTip=title.Text;subtitle.Text=host.WpfSessionSubtitle;Visible(subtitle,!string.IsNullOrWhiteSpace(subtitle.Text));path.Text=host.GamePathText;
            gameTags.SetTags(host.WpfSessionTags,host.WpfSessionArtworkSource is not null);
            heroSurface.CompactCover=!host.LargeDetailCover;
            heroSurface.SetArtworkSource(host.WpfSessionArtworkSource,host.WpfSessionCoverFrame);subtitle.ToolTip=subtitle.Text;
            title.Foreground=host.WpfSessionArtworkSource is null?WpfDrawing.Brush(UiTheme.Current.Text):WM.Brushes.White;
            subtitle.Foreground=host.WpfSessionArtworkSource is null?WpfDrawing.Brush(UiTheme.Current.SecondaryText):WM.Brushes.Gainsboro;
            Background=WpfDrawing.Brush(UiTheme.Current.Main);var choices=host.NativeWorkspaceProfiles(true);
            if(!choices.SequenceEqual(profileChoices)){profileChoices=choices;profile.ItemsSource=choices;}
            profile.SelectedItem=profileChoices.FirstOrDefault(x=>x.Id==host.NativeWorkspaceProfileId(true));
            notes.Refresh();novel.Refresh();renpy.Refresh();
        }
        catch(GameLibraryReadException ex)
        {
            AppLog.Write("library-refresh",SafeDiagnosticOutput.ExceptionSummary(ex));
        }
        finally{refreshing=false;}
    }
    public void Dispose(){disposed=true;managementCard.Dispose();sectionRevision++;host.GameDetailChanged -= refreshQueue.Request;refreshQueue.Dispose();inline.Dispose();heroSurface.SetArtwork(null);notes.Dispose();novel.Dispose();renpy.Dispose();}
    private sealed class HeroTitleRow : WC.Grid
    {
        protected override W.Size MeasureOverride(W.Size availableSize)
        {
            if (double.IsFinite(availableSize.Width) && Children.Count > 1 && Children[1] is W.FrameworkElement rename)
            {
                rename.Measure(new(double.PositiveInfinity, availableSize.Height));
                // DesiredSize includes the 12 DIP rename margin. Preserve the
                // previous 16 DIP reserve without using last frame's width.
                double renameWidth = Math.Max(0, rename.DesiredSize.Width - rename.Margin.Left - rename.Margin.Right);
                double maximum = Math.Max(60, availableSize.Width - renameWidth - 16);
                if (ColumnDefinitions[0].MaxWidth != maximum) ColumnDefinitions[0].MaxWidth = maximum;
                // Auto columns can still measure a TextBlock at its untrimmed
                // natural width. Constrain the text itself before measurement.
                if (Children[0] is W.FrameworkElement text && text.MaxWidth != maximum) text.MaxWidth = maximum;
            }
            return base.MeasureOverride(availableSize);
        }
    }
    private sealed class TranslationColumns : WC.Grid
    {
        private bool? stacked;
        private bool stackCards;
        internal bool StackCards
        {
            get => stackCards;
            set { if(stackCards!=value){stackCards=value;InvalidateMeasure();} }
        }
        protected override W.Size MeasureOverride(W.Size availableSize)
        {
            bool stack = stackCards || availableSize.Width < 760;
            if (stacked != stack)
            {
                stacked = stack;
                for (int i = 0; i < Children.Count; i++)
                {
                    var view = (W.FrameworkElement)Children[i];
                    WC.Grid.SetRow(view, stack ? i : 0); WC.Grid.SetColumn(view, stack ? 0 : i); WC.Grid.SetColumnSpan(view, stack ? 2 : 1);
                    view.Margin = stack ? new(0, 0, 0, 10) : i == 0 ? new(0, 0, 8, 0) : new(8, 0, 0, 0);
                }
            }
            return base.MeasureOverride(availableSize);
        }
    }
}

public sealed partial class MainForm
{
    internal string NativeTranslationTarget=>EmbeddedSettings.TargetLanguage;
    internal void RefreshNativeTranslationPreference()=>RenderGameSessionState();
    internal event Action? GameDetailChanged;
    private void NotifyNativeGameDetailChanged() => GameDetailChanged?.Invoke();
    internal Control[] WpfSessionModules => [];
    internal string WpfSessionTitle => GameTitleText;
    internal string WpfSessionSubtitle => GameChineseNameText;
    internal Image? WpfSessionArtwork => GameCoverImage;
    internal CoverFraming WpfSessionCoverFrame => _libraryArtworkRecord?.CoverFrame??CoverFraming.Centered;
    internal async Task<bool> NativeSaveCoverFrame(CoverFraming frame)
    {
        try
        {
            var record=_libraryArtworkRecord;
            if(record is null||!SameGame(record.ExePath,GamePathText))return false;
            var store=await RecentStore();
            bool saved=await Task.Run(()=>store.SaveCoverFrame(record,frame));
            if(!saved)AppDialog.Show(this,"封面位置","封面已改变，请重新调整位置。",AppDialogKind.Warning);
            else
            {
                // Only advance the crop of the image the user actually edited.
                // A concurrent game/image change must keep its own snapshot.
                if(_libraryArtworkRecord is { } visible&&visible.Id==record.Id&&visible.Cover==record.Cover)
                    _libraryArtworkRecord=visible with{CoverFrame=frame.Normalize()};
                NotifyNativeGameDetailChanged();
            }
            return saved;
        }
        catch(Exception ex){AppDialog.Show(this,"封面位置","无法保存封面位置，请重试。",AppDialogKind.Error,SafeDiagnosticOutput.ExceptionSummary(ex));return false;}
    }
}
