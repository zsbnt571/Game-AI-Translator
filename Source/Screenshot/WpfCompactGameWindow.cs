using System.Globalization;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using W = System.Windows;
using C = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfCompactGameWindow : NativeDialogWindow
{
    private sealed record Placement(double Left,double Top,double Width,double Height,bool Pinned);
    private readonly MainForm main;
    internal GameInfo Game {get;}
    private readonly bool rpg;
    private readonly WpfGalleryControls gallery;
    private readonly C.StackPanel body=new(){Margin=new(14,8,14,6)}, tools=new(), speedPanel=new();
    private readonly C.TextBlock status=NativeDialogControls.Text(""), message=NativeDialogControls.Text(""), amount=NativeDialogControls.Text("");
    private readonly C.TextBox search=NativeDialogControls.Input(), value=NativeDialogControls.Input();
    private readonly C.ComboBox scope=NativeDialogControls.Choice(["金币","物品","角色移速"]), items=new(){MinHeight=32}, rates=new(){MinHeight=32};
    private readonly C.ScrollViewer scroller=new(){VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled};
    private readonly C.Panel paging;
    private readonly WpfCompactTranslationReview review;
    private readonly C.StackPanel translationPanel=new(){Margin=new(14,8,14,6)};
    private readonly C.Button reviewButton,toolsButton,returnButton,applyEdition;
    private readonly C.ComboBox editions=NativeDialogControls.Choice([]);
    private GameTranslationEdition[] editionChoices=[];
    private double toolsOffset;
    private readonly C.TextBlock moveLabel=NativeDialogControls.Text("角色移速");
    private readonly C.Button moveDown,moveReset,moveUp;
    private CompactRpgRow? movement;
    private readonly C.Button connect, apply, undo, previous, next, translate, steamPlain, steamTranslate, speed;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private GameDataSession? observed;
    private CompactRpgPage? page;
    private int offset, revision;
    private bool busy, reading, closed, initialized;
    private string rateKey="";
    private double confirmedRate=double.NaN;
    private int ticks;
    private bool polling;
    private readonly string placementFile=Path.Combine(AppDataPaths.Root,"compact-game-window.json");

    internal WpfCompactGameWindow(MainForm main,GameInfo game):base("游戏小窗",420,560)
    {
        this.main=main;Game=game;
        rpg=game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz" or "web-rpg";
        MinWidth=350;MinHeight=300;ShowInTaskbar=true;WindowStartupLocation=W.WindowStartupLocation.CenterScreen;
        Topmost=true;RestorePlacement();
        AutomationProperties.SetAutomationId(this,"CompactGameWindow");
        Title=UiLanguage.Text("游戏小窗")+" · "+game.Name;
        var frame=new C.DockPanel();frame.SetResourceReference(C.Panel.BackgroundProperty,"Fusion.Main");
        var headBox=new C.Border{Padding=new(14,8,14,7),BorderThickness=new(0,0,0,1)};
        headBox.SetResourceReference(C.Border.BorderBrushProperty,"Fusion.Border");
        var header=new C.Grid();header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        header.RowDefinitions.Add(new(){Height=W.GridLength.Auto});header.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        var title=NativeDialogControls.Text(game.Name,18,false);
        title.FontWeight=W.FontWeights.SemiBold;title.TextWrapping=W.TextWrapping.NoWrap;title.TextTrimming=W.TextTrimming.CharacterEllipsis;
        title.Margin=new(0,0,8,0);title.VerticalAlignment=W.VerticalAlignment.Center;title.ToolTip=game.Name;header.Children.Add(title);
        status.Margin=new(0,4,8,0);status.FontSize=12;status.TextWrapping=W.TextWrapping.NoWrap;status.TextTrimming=W.TextTrimming.CharacterEllipsis;
        status.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");
        var pin=new C.CheckBox{Content=UiLanguage.Text("置顶"),IsChecked=Topmost,HorizontalAlignment=W.HorizontalAlignment.Right,VerticalAlignment=W.VerticalAlignment.Center,Margin=new(0,4,0,0)};
        AutomationProperties.SetAutomationId(pin,"CompactPin");pin.Checked+=(_,_)=>Topmost=true;pin.Unchecked+=(_,_)=>Topmost=false;
        var subhead=new C.DockPanel();C.DockPanel.SetDock(pin,C.Dock.Right);subhead.Children.Add(pin);subhead.Children.Add(status);
        C.Grid.SetRow(subhead,1);C.Grid.SetColumnSpan(subhead,2);header.Children.Add(subhead);headBox.Child=header;
        C.DockPanel.SetDock(headBox,C.Dock.Top);frame.Children.Add(headBox);
        toolsButton=Button("修改","CompactModificationTab",()=>ShowPage(false),true);
        reviewButton=Button("翻译","CompactReviewText",()=>ShowPage(true));
        var navigation=CompactGameLayout.Actions(toolsButton,reviewButton);
        navigation.Margin=new(10,10,10,0);
        C.DockPanel.SetDock(navigation,C.Dock.Top);frame.Children.Add(navigation);
        message.Margin=new(14,4,14,4);message.FontSize=12;message.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Text");
        var footer=new C.Border{Child=message,BorderThickness=new(0,1,0,0)};footer.SetResourceReference(C.Border.BorderBrushProperty,"Fusion.Border");
        var footerStyle=new W.Style(typeof(C.Border));
        var empty=new W.DataTrigger{Binding=new System.Windows.Data.Binding("Text"){Source=message},Value=""};
        empty.Setters.Add(new W.Setter(W.UIElement.VisibilityProperty,W.Visibility.Collapsed));footerStyle.Triggers.Add(empty);footer.Style=footerStyle;
        C.DockPanel.SetDock(footer,C.Dock.Bottom);frame.Children.Add(footer);
        review=new(main,game);
        var pages=new C.Grid();pages.Children.Add(body);pages.Children.Add(translationPanel);
        translationPanel.Visibility=W.Visibility.Collapsed;
        scroller.Content=pages;frame.Children.Add(scroller);Content=frame;
        connect=Button("修改并启动","CompactConnect",()=>Run(()=>main.CompactConnect(Game)));
        steamPlain=Button("Steam 启动","CompactSteamLaunch",()=>{if(main.CompactCurrent(Game))main.NativeGameAction(GameDetailAction.SteamLaunch);});
        steamTranslate=Button("Steam 翻译启动","CompactSteamTranslate",()=>{if(main.CompactCurrent(Game))main.NativeGameAction(GameDetailAction.SteamTranslateLaunch);});
        translate=Button("开启翻译","CompactTranslate",()=>{if(main.CompactCurrent(Game)){var s=main.GameDetail;main.NativeGameAction(s.ToggleTranslation.Visible?GameDetailAction.Toggle:GameDetailAction.TranslateLaunch);}});
        var full=Button("完整修改","CompactFull",()=>main.CompactFullWorkspace(Game));full.ToolTip=UiLanguage.Text("完整修改页");
        returnButton=Button("选回此游戏","CompactReturnToGame",()=>Run(()=>main.CompactReturnToGame(Game),currentRequired:false));
        body.Children.Add(returnButton);
        var toolsContent=new C.StackPanel();
        body.Children.Add(toolsContent);
        toolsContent.Children.Add(CompactGameLayout.Actions(connect,full));
        var versions=Button("译文文本…","CompactEditEditions",()=>
        {
            main.OpenTranslationEditions(Game,this);
            LoadEditions();
            review.Open();
        });
        versions.Visibility=Show(MixedGameTranslation.Supports(Game));
        translationPanel.Children.Add(CompactGameLayout.Actions(translate,versions));
        translationPanel.Children.Add(steamPlain);
        translationPanel.Children.Add(steamTranslate);
        applyEdition=Button("使用此文本","CompactApplyEdition",()=>Run(async()=>
        {
            if(editions.SelectedIndex<0||editions.SelectedIndex>=editionChoices.Length)return;
            var edition=editionChoices[editions.SelectedIndex];
            await main.CompactApplyView(Game,new(edition.Id,edition.Id,true));
            review.Open();
            message.Text="已切换所显示的译文。";
        },currentRequired:false));
        AutomationProperties.SetAutomationId(editions,"CompactEditionChoice");
        WpfUiLanguage.Property(editions,AutomationProperties.NameProperty,"已保存的译文版本");
        var editionRow=CompactGameLayout.FieldAction(editions,applyEdition);
        CompactGameLayout.Add(translationPanel,editionRow);
        editions.SelectionChanged+=(_,_)=>applyEdition.IsEnabled=!busy&&editions.SelectedIndex>=0;
        editionRow.Visibility=Show(GameCapabilities.EmbeddedTranslation(Game));
        CompactGameLayout.Add(translationPanel,review,12);
        returnButton.Margin=new(0,0,0,8);
        returnButton.IsVisibleChanged+=(_,_)=>toolsContent.IsEnabled=returnButton.Visibility!=W.Visibility.Visible;
        gallery=new WpfGalleryControls((IGameDetailsHost)main,"CompactGallery",compact:true,publish:note=>message.Text=note);CompactGameLayout.Add(toolsContent,gallery);
        speed=Button("应用倍速","CompactSpeed",()=>Run(async()=>{
            var host=(IGameDetailsHost)main;var now=host.NativeGameSpeedState;
            if(main.CompactCurrent(Game)&&rateKey==now.ContextKey&&rates.SelectedItem is double n&&now.Accepts(n))await host.NativeSetGameSpeed(n);
        }));
        WpfThemeResources.FitCaption(speed);
        speedPanel.Children.Add(CompactGameLayout.Setting(NativeDialogControls.Text("游戏倍速"),CompactGameLayout.Actions(rates,speed)));
        CompactGameLayout.Add(toolsContent,speedPanel);
        moveDown=Button("−","CompactMoveDown",()=>Run(()=>StepMovement(-1)));
        moveReset=Button("原速","CompactMoveReset",()=>Run(()=>StepMovement(0)));
        moveUp=Button("＋","CompactMoveUp",()=>Run(()=>StepMovement(1)));
        WpfThemeResources.FitCaption(moveReset);
        moveDown.ToolTip=UiLanguage.Text("减一档");moveUp.ToolTip=UiLanguage.Text("加一档");
        WpfUiLanguage.Property(moveDown,AutomationProperties.NameProperty,"减一档");WpfUiLanguage.Property(moveUp,AutomationProperties.NameProperty,"加一档");
        AutomationProperties.SetAutomationId(moveLabel,"CompactMovementValue");
        CompactGameLayout.Add(tools,CompactGameLayout.Setting(moveLabel,CompactGameLayout.Actions(moveDown,moveReset,moveUp)));
        CompactGameLayout.Add(tools,CompactGameLayout.Divider());
        var categories=CompactGameLayout.FieldAction(scope,Button("刷新","CompactRefresh",()=>_=ReadPage()));CompactGameLayout.Add(tools,categories);
        AutomationProperties.SetAutomationId(scope,"CompactCategory");AutomationProperties.SetAutomationId(items,"CompactItems");
        AutomationProperties.SetAutomationId(search,"CompactSearch");WpfUiLanguage.Property(search,AutomationProperties.NameProperty,"搜索道具");
        AutomationProperties.SetAutomationId(value,"CompactValue");WpfUiLanguage.Property(value,AutomationProperties.NameProperty,"目标数量");
        search.ToolTip=UiLanguage.Text("搜索原名、译名或编号");
        var find=CompactGameLayout.FieldAction(search,Button("搜索","CompactFind",()=>{offset=0;_=ReadPage();}));
        CompactGameLayout.Add(tools,find);CompactGameLayout.SizeControl(items);CompactGameLayout.Add(tools,items);
        previous=Button("上一页","CompactPrev",()=>{offset=Math.Max(0,offset-50);_=ReadPage();});
        next=Button("下一页","CompactNext",()=>{if(page is {} result&&offset+50<result.Total){offset+=50;_=ReadPage();}});
        paging=CompactGameLayout.Actions(previous,next);paging.Visibility=W.Visibility.Collapsed;CompactGameLayout.Add(tools,paging);
        amount.FontSize=12;amount.Margin=new(0);CompactGameLayout.Add(tools,amount);
        apply=Button("应用","CompactApply",()=>Run(Apply),true);
        undo=Button("撤销","CompactUndo",()=>Run(async()=>{if(page is {} snapshot){await main.CompactWrite(Game,snapshot,null,null);message.Text=UiLanguage.Text("已撤销上次修改。");await ReadPage();}}));
        undo.ToolTip=UiLanguage.Text("撤销上次修改");WpfUiLanguage.Property(undo,AutomationProperties.NameProperty,"撤销上次修改");
        CompactGameLayout.Add(tools,CompactGameLayout.Actions(value,apply,undo));toolsContent.Children.Add(tools);
        scope.SelectionChanged+=(_,_)=>{if(!initialized)return;find.Visibility=Show(scope.SelectedIndex==1);offset=0;_=ReadPage();};
        find.Visibility=W.Visibility.Collapsed;
        items.SelectionChanged+=(_,_)=>DisplayRow();
        search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){offset=0;_=ReadPage();e.Handled=true;}};
        value.KeyDown+=(_,e)=>{if(e.Key==Key.Enter&&apply.IsEnabled){Run(Apply);e.Handled=true;}else if(e.Key==Key.Escape){DisplayRow();e.Handled=true;}};
        timer.Tick+=(_,_)=>RefreshStatus();
        Loaded+=(_,_)=>{initialized=true;RefreshStatus();timer.Start();};
        Closed+=(_,_)=>{closed=true;revision++;review.CloseView();timer.Stop();SavePlacement();};
    }

    private static C.Button Button(string text,string id,Action action,bool primary=false)
    {
        var b=NativeDialogControls.Button(text,action,primary);AutomationProperties.SetAutomationId(b,id);return b;
    }
    private void ShowPage(bool show)
    {
        if(show==(translationPanel.Visibility==W.Visibility.Visible))return;
        if(show)toolsOffset=scroller.VerticalOffset;
        body.Visibility=Show(!show);translationPanel.Visibility=Show(show);
        WpfThemeResources.SetButton(toolsButton,"修改",null,!show,compact:true);
        WpfThemeResources.SetButton(reviewButton,"翻译",null,show,compact:true);
        if(show){message.Text="";LoadEditions();review.Open();scroller.ScrollToTop();}
        else{review.CloseView();scroller.ScrollToVerticalOffset(toolsOffset);}
    }
    private void LoadEditions()
    {
        try
        {
            var state=MixedGameTranslation.Read(Game.ExePath);
            var settings=main.NativeGameTextProfile(Game.ExePath);
            editionChoices=state.Editions.Where(e=>MixedGameTranslation.SameLanguage(e.Settings,settings)).ToArray();
            editions.ItemTemplate=editionChoices.Length==0?NativeDialogControls.LocalizedChoiceTemplate():null;
            editions.ItemsSource=editionChoices.Length==0?new[]{"暂无已保存版本"}:editionChoices.Select(v=>v.Label).ToArray();
            editions.SelectedIndex=Math.Max(0,Array.FindIndex(editionChoices,e=>e.Id==settings.TranslationEditionId));
            editions.IsEnabled=editionChoices.Length>0;
            applyEdition.IsEnabled=!busy&&editionChoices.Length>0;
        }
        catch(Exception e){message.Text=SafeDiagnosticOutput.ExceptionSummary(e);}
    }
    private static W.Visibility Show(bool visible)=>visible?W.Visibility.Visible:W.Visibility.Collapsed;
    private void RefreshStatus()
    {
        if(closed)return;
        bool current=main.CompactCurrent(Game);
        var state=main.CompactConnection(Game,rpg);var session=state.Session;var detail=main.GameDetail;
        var notice=current&&!detail.SelectionPending?detail.SourceNotice:null;
        string label=notice is not null?UiLanguage.Text(detail.Badge.Text):
            current?detail.Status.Text:UiLanguage.Text("小窗仍绑定此游戏");
        status.Text=LibraryDisplayText.Engine(Game.Engine)+" · "+label;
        status.ToolTip=notice is not null?UiLanguage.Text(notice):status.Text;
        returnButton.Visibility=Show(!current);
        if(translationPanel.Visibility==W.Visibility.Visible)review.CheckContext();
        gallery.Refresh(current);
        connect.Visibility=Show(state.Supported);connect.IsEnabled=!busy&&!state.Busy&&(session is not null||state.CanLaunch);
        connect.Content=UiLanguage.Text(session is null?"修改并启动":state.Enabled?"关闭修改":"开启修改");
        var action=detail.ToggleTranslation.Visible?detail.ToggleTranslation:detail.TranslateLaunch;
        steamPlain.Visibility=Show(current&&detail.SteamLaunch.Visible);
        steamPlain.IsEnabled=!busy&&current&&detail.SteamLaunch.Enabled;
        steamTranslate.Visibility=Show(current&&detail.Launch.Visible&&!detail.ScreenTranslationPrimary&&detail.SteamTranslateLaunch.Visible);
        steamTranslate.IsEnabled=!busy&&current&&detail.SteamTranslateLaunch.Enabled;
        translate.Visibility=Show(current&&action.Visible);translate.Content=UiLanguage.Text(action.Text);translate.IsEnabled=!busy&&current&&action.Enabled;
        applyEdition.IsEnabled=!busy&&editions.IsEnabled&&editions.SelectedIndex>=0;
        var velocity=((IGameDetailsHost)main).NativeGameSpeedState;
        speedPanel.Visibility=Show(current&&velocity.Supported);speed.IsEnabled=!busy&&velocity.Enabled&&!velocity.Busy;
        if(velocity.Supported)
        {
            if(rateKey!=velocity.ContextKey||rates.Items.Count==0){rates.ItemsSource=velocity.Presets;rates.SelectedItem=velocity.Value;rateKey=velocity.ContextKey;}
            else if(confirmedRate!=velocity.Value&&rates.SelectedItem is double selected&&selected==confirmedRate&&!rates.IsDropDownOpen)
                rates.SelectedItem=velocity.Value;
            confirmedRate=velocity.Value;
        }
        speed.ToolTip=UiLanguage.Text(velocity.Feedback.Length>0?velocity.Feedback:velocity.Reason);
        bool enabled=current&&rpg&&state.Enabled;
        tools.Visibility=Show(enabled);
        if(!enabled){SetMovement(null);if(page is not null||reading){revision++;reading=false;ClearPage();}observed=null;return;}
        if(!ReferenceEquals(observed,session)){observed=session;offset=0;_=ReadPage();}
        else if(!reading&&!busy&&!polling)
        {
            if(page is null)_=ReadPage();
            else if(++ticks%3==0 && IsVisible && !items.IsDropDownOpen)_=UpdateQuantities(page);
        }
    }
    private async Task UpdateQuantities(CompactRpgPage before)
    {
        int serial=revision;polling=true;
        try
        {
            var fresh=await main.CompactRows(Game,SelectedScope,scope.SelectedIndex==1?appliedQuery:"",offset);
            if(closed||busy||serial!=revision||!ReferenceEquals(before,page))return;
            if(fresh is null||!ReferenceEquals(fresh.Connection,before.Connection)||before.Generation!=fresh.Generation){await ReadPage();return;}
            await ReadMovement(fresh,serial);
            if(closed||busy||serial!=revision||!ReferenceEquals(before,page))return;
            if(before.Total==fresh.Total&&before.Rows.SequenceEqual(fresh.Rows))return;
            var old=items.SelectedItem as CompactRpgRow;string draft=value.Text;
            bool editing=old is not null&&draft!=old.Value.ToString(CultureInfo.CurrentCulture);
            page=fresh;items.ItemsSource=fresh.Rows;
            items.SelectedItem=fresh.Rows.FirstOrDefault(r=>r.Key==old?.Key)??fresh.Rows.FirstOrDefault();
            if(editing&&items.SelectedItem is CompactRpgRow selected&&selected.Key==old!.Key)value.Text=draft;
            next.Visibility=Show(offset+50<fresh.Total);paging.Visibility=Show(offset>0||offset+50<fresh.Total);
        }
        catch(Exception e){if(serial==revision&&!closed)message.Text=SafeDiagnosticOutput.ExceptionSummary(e);}
        finally{polling=false;}
    }
    private string SelectedScope => scope.SelectedIndex switch { 1 => "items", 2 => "movement", _ => "gold" };
    private string appliedQuery="";
    private void ClearPage()
    {
        page=null;items.ItemsSource=null;apply.IsEnabled=false;undo.IsEnabled=false;
        paging.Visibility=previous.Visibility=next.Visibility=W.Visibility.Collapsed;amount.Text="";value.Clear();
    }
    private async Task ReadPage()
    {
        if(closed)return;
        int serial=++revision;var selection=(items.SelectedItem as CompactRpgRow)?.Key;
        reading=true;ClearPage();
        try{
            appliedQuery=scope.SelectedIndex==1?search.Text.Trim():"";
            var result=await main.CompactRows(Game,SelectedScope,appliedQuery,offset);
            if(closed||serial!=revision)return;
            page=result;
            if(result is null){SetMovement(null);amount.Text=UiLanguage.Text("请先进入游戏或读取存档。");return;}
            items.ItemsSource=result.Rows;items.SelectedItem=result.Rows.FirstOrDefault(i=>i.Key==selection)??result.Rows.FirstOrDefault();
            previous.Visibility=Show(offset>0);next.Visibility=Show(offset+50<result.Total);paging.Visibility=Show(offset>0||offset+50<result.Total);DisplayRow();
            await ReadMovement(result,serial);
        }catch(Exception ex){if(serial==revision&&!closed)message.Text=SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally{if(serial==revision){reading=false;UpdateButtons();}}
    }
    private void DisplayRow()
    {
        if(items.SelectedItem is CompactRpgRow row){
            bool movement=row.Key=="option:move";
            WpfUiLanguage.Property(value,AutomationProperties.NameProperty,movement?"角色移速加值":"目标数量");
            amount.Text=string.Format(UiLanguage.Text(movement?"角色移速 {0:+0;-0;0}　范围 {1} 至 +{2}，0 为原速":"当前 {0}　可设范围 {1} – {2}"),row.Value,row.Minimum,row.Maximum);
            value.Text=row.Value.ToString(CultureInfo.CurrentCulture);
        }else{value.Clear();amount.Text=page is null?"":UiLanguage.Text(scope.SelectedIndex==2?"此游戏未提供角色移速。":"没有匹配的道具。");}
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        moveDown.IsEnabled=!busy && movement is {} low && low.Value>low.Minimum;
        moveReset.IsEnabled=!busy && movement is {Value:not 0};
        moveUp.IsEnabled=!busy && movement is {} high && high.Value<high.Maximum;
        apply.IsEnabled=!busy&&!reading&&items.SelectedItem is CompactRpgRow;
        undo.IsEnabled=!busy&&!reading&&page is not null;
    }
    private void SetMovement(CompactRpgRow? row)
    {
        movement=row;
        moveLabel.Text=row is null?UiLanguage.Text("角色移速"):UiLanguage.Format($"角色移速 {row.Value:+0;-0;0}");
        UpdateButtons();
    }
    private async Task ReadMovement(CompactRpgPage current,int serial)
    {
        var data=SelectedScope=="movement"?current:await main.CompactRows(Game,"movement","",0);
        if(closed||revision!=serial)return;
        SetMovement(data?.Generation==current.Generation && ReferenceEquals(data.Connection,current.Connection)
            ? data.Rows.FirstOrDefault(x=>x.Key=="option:move") : null);
    }
    private async Task StepMovement(int step)
    {
        var current=await main.CompactRows(Game,"movement","",0);
        if(current?.Rows.FirstOrDefault(x=>x.Key=="option:move") is not {} row){SetMovement(null);return;}
        int target=step==0 ? 0 : Math.Clamp(row.Value+step,row.Minimum,row.Maximum);
        if(target!=row.Value)await main.CompactWrite(Game,current,row,target);
        await ReadPage();
        if(page is {} fresh && ReferenceEquals(current.Connection,fresh.Connection) && current.Generation==fresh.Generation
            && movement is {} confirmed)
            message.Text=UiLanguage.Format($"角色移速 {row.Value:+0;-0;0} → {confirmed.Value:+0;-0;0}");
        else message.Text=UiLanguage.Text("等待游戏读回当前值。");
    }
    private async Task Apply()
    {
        if(page is not {} snapshot||items.SelectedItem is not CompactRpgRow row)return;
        if(!int.TryParse(value.Text,NumberStyles.Integer,CultureInfo.CurrentCulture,out var n)||n<row.Minimum||n>row.Maximum){
            message.Text=string.Format(UiLanguage.Text("请输入 {0} 到 {1} 之间的整数。"),row.Minimum,row.Maximum);value.Focus();return;}
        await main.CompactWrite(Game,snapshot,row,n);
        await ReadPage();
        var readback=page is {} fresh && ReferenceEquals(snapshot.Connection,fresh.Connection) && snapshot.Generation==fresh.Generation
            ? fresh.Rows.FirstOrDefault(x=>x.Key==row.Key) : null;
        message.Text=readback is null ? UiLanguage.Text("等待游戏读回当前值。") : UiLanguage.Format($"{row.Name}　{row.Value} → {readback.Value}");
    }
    private async void Run(Func<Task> action,bool currentRequired=true)
    {
        if(busy||currentRequired&&!main.CompactCurrent(Game))return;busy=true;UpdateButtons();message.Text="";
        try{await action();}catch(Exception ex){message.Text=SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally{busy=false;if(!closed){UpdateButtons();RefreshStatus();}}
    }
    private void RestorePlacement()
    {
        try{
            if(CatalogPersistence182.Read<Placement>(placementFile,4096) is not {} p)return;
            if(!double.IsFinite(p.Width)||!double.IsFinite(p.Height)||!double.IsFinite(p.Left)||!double.IsFinite(p.Top))return;
            Width=Math.Clamp(p.Width,MinWidth,Math.Max(MinWidth,W.SystemParameters.VirtualScreenWidth));Height=Math.Clamp(p.Height,MinHeight,Math.Max(MinHeight,W.SystemParameters.VirtualScreenHeight));
            var desktop=new W.Rect(W.SystemParameters.VirtualScreenLeft,W.SystemParameters.VirtualScreenTop,W.SystemParameters.VirtualScreenWidth,W.SystemParameters.VirtualScreenHeight);
            if(desktop.Contains(new W.Point(p.Left+40,p.Top+12))){Left=p.Left;Top=p.Top;WindowStartupLocation=W.WindowStartupLocation.Manual;}
            Topmost=p.Pinned;
        }catch(Exception ex){AppLog.Write("compact-window",SafeDiagnosticOutput.ExceptionSummary(ex));}
    }
    private void SavePlacement()
    {
        try{var r=WindowState==W.WindowState.Normal?new W.Rect(Left,Top,ActualWidth,ActualHeight):RestoreBounds;
            if(!r.IsEmpty&&double.IsFinite(r.Left)&&double.IsFinite(r.Top)&&r.Width>=MinWidth&&r.Height>=MinHeight)
                CatalogPersistence182.Write(placementFile,new Placement(r.X,r.Y,r.Width,r.Height,Topmost),4096);
        }catch(Exception ex){AppLog.Write("compact-window",SafeDiagnosticOutput.ExceptionSummary(ex));}
    }
}
