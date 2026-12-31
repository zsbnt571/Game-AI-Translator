using W=System.Windows;
using C=System.Windows.Controls;
using P=System.Windows.Controls.Primitives;
using M=System.Windows.Media;

namespace ScreenshotTranslationUiTester;

// A local draft and the same card renderer used in the library. Preview never writes user data.
internal sealed partial class WpfAppearanceEditor168:C.Grid,IDisposable
{
    private readonly IDesktopSettingsHost host;
    private LibraryPreferences draft;
    private ThemeColorProfile custom;
    private ApplicationThemeMode mode;
    private bool updating,disposed;
    private System.Windows.Threading.DispatcherOperation? pendingRimPreview;
    private LibraryPreferences? previewDraft;
    private string? previewGameId;
    private ApplicationLanguage sampleLanguage=UiLanguage.Current;
    private readonly List<Action> updates=[];
    private readonly C.StackPanel sections=new(),previewContent=new(),advanced=new();
    private C.StackPanel controls=null!;
    private readonly C.Expander more=new(){IsExpanded=false,Margin=new(0,4,0,10)};
    private readonly M.TranslateTransform previewPin=new();
    private readonly C.ScrollViewer previewScroll=new(){VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled,Focusable=false,FocusVisualStyle=null};
    private bool stacked;
    private readonly C.Border preview=new(){Padding=new(14),FocusVisualStyle=null};
    private readonly NativeGameLibraryGrid upper=new(){ShelfMode=true,PauseRunningWhenClipped=true},lower=new(){PauseRunningWhenClipped=true};
    private readonly C.CheckBox running=new(),simulatedHover=new();
    private readonly List<(C.TextBlock View,string Source)> labels=[];
    internal LibraryPreferences Draft=>draft;
    internal ThemeColorProfile CustomDraft=>custom;
    internal static readonly string[] CommonColors=["#D6A83F","#E67E22","#D95763","#C65BA9","#8D69DC","#458BE2","#29A5A0","#53A86B","#FFFFFF","#DCE5EF","#546478","#171D29"];
    private ThemeColorProfile Current => mode==ApplicationThemeMode.Custom?custom:AppearanceThemeProfiles.Default(mode);
    internal WpfAppearanceEditor168(IDesktopSettingsHost host)
    {
        this.host=host;host.DesktopDraft.AppearanceSaved+=Refresh;draft=host.NativeLibraryPreferences;var s=host.NativeDraftSnapshot();custom=AppearanceThemeProfiles.Custom(s);mode=AppearanceThemeProfiles.ActiveMode(s);
        ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});
        RowDefinitions.Add(new(){Height=W.GridLength.Auto});RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        sections.Margin=new(0,0,20,0);Children.Add(sections);Children.Add(preview);SetColumn(preview,1);
        preview.VerticalAlignment=W.VerticalAlignment.Top;preview.RenderTransform=previewPin;previewScroll.Content=previewContent;var previewArea=new C.Grid();
        previewArea.Children.Add(previewScroll);
        NativeGameLibraryGrid.AddHoverOverlay(previewArea,upper.NativeView,lower.NativeView);
        preview.Child=previewArea;
        Section("游戏库外观");
        CoverRow("顶部游戏区",true);CoverRow("下方游戏库",false);
        Row(controls,"悬停效果",Choice("CardHoverEffect",LibraryCardHover.Effects.Select(x=>x.Label).ToArray(),
            ()=>LibraryCardHover.Index(draft.CardHoverEffect),i=>draft=draft with{CardHoverEffect=LibraryCardHover.Effects[i].Id}));
        Check("显示游戏名称",()=>draft.ShowNames,x=>draft=draft with{ShowNames=x});
        Help(controls,"隐藏名称后，悬停或键盘聚焦仍可查看完整名称；没有封面的游戏保留名称。");
        Check("显示卡片外框",()=>draft.ShowFrames,x=>draft=draft with{ShowFrames=x});
        Check("显示标签",()=>draft.ShowTags,x=>draft=draft with{ShowTags=x});
        BuildBorderScope();
        var effect=Choice("RunningBorderMode",["无边框","静态边框","环绕流光","水面反光","扫光","柔和呼吸","海浪外沿","波面金属反射","阳光照射与玻璃"],()=> (int)EditingBorder.Mode,i=>SetEditingBorder(EditingBorder with{Mode=(LibraryRunningBorder)i}));Row(controls,"效果边框",effect);
        Help(controls,"选择“无边框”后，卡片外观由“显示卡片外框”决定。");
        var material=Choice("RunningRimMaterial",["普通纯色","金属反光"],()=> (int)Rim.Material,i=>SetEditingRim(Rim with{Material=(LibraryRimMaterial)i}));Row(controls,"边框质感",material);
        updates.Add(()=>((W.FrameworkElement)material.Parent).Visibility=EditingBorder.Mode==LibraryRunningBorder.Sunlight||Rim.HideBorder?W.Visibility.Collapsed:W.Visibility.Visible);
        Row(controls,"边框颜色",ColorButton("RunningBorderColor",()=>EditingBorder.EffectColor,x=>{
            if(EditingBorder.Mode==LibraryRunningBorder.SurfaceWave)SetEditingRim(Rim with{WaveColor=x});
            else if(EditingBorder.Mode==LibraryRunningBorder.Sunlight)SetEditingRim(Rim with{SunlightColor=x});
            else SetEditingBorder(EditingBorder with{Color=x});}));
        var borderHint = Label("这个效果只在边框上，去掉边框后和『无边框』一样");
        Id(borderHint,"BorderOnlyEffectHint");
        borderHint.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");
        borderHint.FontSize=12; borderHint.Margin=new(0,0,0,7);
        controls.Children.Add(borderHint);
        updates.Add(()=>borderHint.Visibility=Rim.HideBorder && EditingBorder.Mode!=LibraryRunningBorder.Off && !EditingBorder.HasInteriorLight
            ? W.Visibility.Visible : W.Visibility.Collapsed);
        AddRimControls();
        Section("自定义主题");
        Row(controls,"配色方案",Choice("PaletteMode",["日间","夜间","自定义"],()=> (int)mode,i=>mode=(ApplicationThemeMode)i));
        Help(controls,"日间和夜间保持默认配色；调整颜色会切换到独立的自定义方案。切换主题保留自定义颜色，运行边框不受影响。");
        foreach(var item in new[]{("主背景",0),("次级背景",1),("正文",2),("次级文字",3),("强调色",4),("边框",5)})
        {
            int index=item.Item2;
            Row(controls,item.Item1,ColorButton("ThemeColor"+index,()=>GetColor(Current,index),x=>{custom=SetColor(Current,index,x) with{Enabled=true};mode=ApplicationThemeMode.Custom;}));
        }

        var reset=Button("恢复当前配色",()=>{custom=AppearanceThemeProfiles.Default(ApplicationThemeMode.Night) with{Enabled=true};mode=ApplicationThemeMode.Custom;Changed();});Id(reset,"ResetCustomPalette");updates.Add(()=>reset.IsEnabled=mode==ApplicationThemeMode.Custom);controls.Children.Add(reset);
        // Recovery copies are offered only to upgraded installations that had custom day/night colors.
        foreach(var old in new[]{(s.DayThemeProfile,"沿用旧日间配色"),(s.NightThemeProfile,"沿用旧夜间配色")})
            if(old.Item1 is {Enabled:true} savedProfile){var recover=Button(old.Item2,()=>{custom=AppearanceThemeProfiles.Normalize(savedProfile,ApplicationThemeMode.Custom) with{Enabled=true};mode=ApplicationThemeMode.Custom;Changed();});controls.Children.Add(recover);}
        Head(previewContent,"实时预览");
        running.Content=UiLanguage.Text("模拟游戏运行");running.IsChecked=true;running.Margin=new(0,8,0,12);Id(running,"PreviewGameRunning");running.Click+=(_,_)=>UpdatePreview();
        Id(simulatedHover,"PreviewMouseHover");simulatedHover.Margin=new(0,8,0,12);
        simulatedHover.IsChecked=false;simulatedHover.Click+=(_,_)=>UpdatePreview();
        var simulation=new C.WrapPanel();running.Margin=new(0,8,14,12);simulation.Children.Add(running);simulation.Children.Add(simulatedHover);previewContent.Children.Add(simulation);
        previewContent.Children.Add(Label("顶部游戏区"));previewContent.Children.Add(upper.NativeView);
        var divider=new C.Border{Height=1,Margin=new(0,16,0,12)};divider.SetResourceReference(C.Border.BackgroundProperty,"Fusion.Border");previewContent.Children.Add(divider);
        previewContent.Children.Add(Label("下方游戏库"));lower.NativeView.Height=310;previewContent.Children.Add(lower.NativeView);
        Help(previewContent,"预览中的游戏为示例。修改后点击“保存设置”，游戏库立即生效。");
        foreach(var grid in new[]{upper,lower})
        {
            // These are embedded samples. Vertical wheel input belongs to the
            // settings page; the samples' scrollbars remain directly draggable.
            grid.NativeView.PreviewMouseWheel+=(_,e)=>{grid.EndBoxSelection();WpfScrollRouting.RouteToParent(grid.NativeView,e);};
            grid.SetTiles(Samples(),null);grid.NativeView.SizeChanged+=(_,_)=>ResizeShelf();
            grid.SelectionInteractionStarted+=()=>{foreach(var other in new[]{upper,lower})if(other!=grid)other.ClearSelection();};
        }
        SizeChanged+=(_,e)=>
        {
            stacked=e.NewSize.Width<850;ColumnDefinitions[1].Width=stacked?new(0):new(.88,W.GridUnitType.Star);
            SetColumn(preview,stacked?0:1);SetRow(preview,stacked?1:0);sections.Margin=new(0,0,stacked?0:20,0);preview.Margin=new(0,stacked?16:0,0,12);
        };
        // The containing settings page runs our initial Refresh with the
        // other controls, after all callbacks have been registered.
    }
    private void CoverRow(string title,bool shelf)
    {
        var panel=new C.WrapPanel();var style=Choice(shelf?"ShelfCoverStyle":"LibraryCoverStyle",["横向封面","海报封面"],()=> (shelf?draft.ShelfPortrait:draft.Portrait)?1:0,i=>draft=shelf?draft with{ShelfPortrait=i==1}:draft with{Portrait=i==1});
        var size=Choice(shelf?"ShelfCoverSize":"LibraryCoverSize",LibraryCoverSizes.Labels,()=>LibraryCoverSizes.IndexFor(shelf?draft.ShelfCoverWidth??draft.CoverWidth:draft.CoverWidth),i=>draft=shelf?draft with{ShelfCoverWidth=LibraryCoverSizes.Widths[i]}:draft with{ShelfCoverWidth=draft.ShelfCoverWidth??draft.CoverWidth,CoverWidth=LibraryCoverSizes.Widths[i]});
        style.Width=double.NaN;size.Width=double.NaN;panel.Children.Add(style);panel.Children.Add(size);Row(controls,title,panel);
    }
    private C.ComboBox Choice(string id,string[] choices,Func<int> read,Action<int> write,bool edit=true)
    {
        var c=new C.ComboBox{MaxWidth=290,MinHeight=32,Margin=new(0,3,6,5),HorizontalAlignment=W.HorizontalAlignment.Stretch};Id(c,id);
        ApplicationLanguage? choiceLanguage=null;
        updates.Add(()=>{if(choiceLanguage!=UiLanguage.Current){choiceLanguage=UiLanguage.Current;c.ItemsSource=choices.Select(UiLanguage.Text).ToArray();}c.SelectedIndex=read();});
        c.SelectionChanged+=(_,_)=>{if(updating||c.SelectedIndex<0)return;write(c.SelectedIndex);if(edit)Changed();else Refresh();};
        c.PreviewMouseWheel+=(_,e)=>{if(!c.IsDropDownOpen){WpfScrollRouting.RouteToParent(c,e);e.Handled=true;}};return c;
    }
    private C.CheckBox Check(string text,Func<bool> read,Action<bool> write,string? id=null)
    {
        var c=new C.CheckBox{Margin=new(0,5,0,5),MinHeight=24};Id(c,id??(text switch{"显示游戏名称"=>"ShowGameNames","显示卡片外框"=>"ShowCardFrames","显示标签"=>"AppearanceShowTags",_=>"CustomPaletteEnabled"}));
        updates.Add(()=>{c.Content=UiLanguage.Text(text);c.IsChecked=read();});c.Click+=(_,_)=>{if(updating)return;write(c.IsChecked==true);Changed();};controls.Children.Add(c);return c;
    }
    private C.Button ColorButton(string id,Func<string> read,Action<string> write)
    {
        bool border=id=="RunningBorderColor";
        var b=Button("",()=>{});b.MinWidth=126;Id(b,id);
        (string Color,bool Hidden,bool Metallic,ApplicationLanguage Language)? last=null;
        updates.Add(()=>
        {
            bool hidden=border&&Rim.HideBorder;
            bool metallic=border&&EditingBorder.Mode!=LibraryRunningBorder.Sunlight&&Rim.Material==LibraryRimMaterial.Metallic;
            var code=read();
            var key=(code,hidden,metallic,UiLanguage.Current);
            if(last==key)return;
            var row=new C.StackPanel{Orientation=C.Orientation.Horizontal};
            var color=UiTheme.Parse(code,Color.Black);
            var tile=hidden?NoBorderSwatch(false):new C.Border{CornerRadius=new(4),
                Background=metallic?MetalRim169.MetalBrush(color):WpfDrawing.Brush(color), BorderBrush=M.Brushes.Gray,BorderThickness=new(1)};
            tile.Width=20;tile.Height=20;tile.Margin=new(0,0,8,0);row.Children.Add(tile);
            row.Children.Add(new C.TextBlock{Text=hidden?UiLanguage.Text("无边框"):code,VerticalAlignment=W.VerticalAlignment.Center});
            b.Content=row;b.ToolTip=UiLanguage.Text("选择颜色");last=key;
        });
        b.Click+=(_,_)=>
        {
            var popup=new P.Popup{PlacementTarget=b,Placement=P.PlacementMode.Bottom,StaysOpen=false,AllowsTransparency=true};
            popup.Child=ColorChoices(read(),border,write,()=>popup.IsOpen=false);
            popup.IsOpen=true;
        };
        return b;
    }
    private static C.Border NoBorderSwatch(bool selected)
    {
        var squares=new M.DrawingGroup();
        using(var dc=squares.Open())
        {
            dc.DrawRectangle(M.Brushes.WhiteSmoke,null,new(0,0,8,8));
            dc.DrawRectangle(M.Brushes.LightGray,null,new(0,0,4,4));
            dc.DrawRectangle(M.Brushes.LightGray,null,new(4,4,4,4));
        }
        var checkers=new M.DrawingBrush(squares){TileMode=M.TileMode.Tile,ViewportUnits=M.BrushMappingMode.Absolute,Viewport=new(0,0,8,8)};
        checkers.Freeze();
        var slash=new System.Windows.Shapes.Line{X1=0,Y1=1,X2=1,Y2=0,Stretch=M.Stretch.Fill,Stroke=M.Brushes.DimGray,StrokeThickness=2,Margin=new(3)};
        return new C.Border{CornerRadius=new(4),Background=checkers,Child=slash,
            BorderBrush=selected?WpfDrawing.Brush(UiTheme.Current.Accent):M.Brushes.Gray,BorderThickness=new(selected?2:1)};
    }
    private C.Border ColorChoices(string current,bool border,Action<string> write,Action close)
    {
        void Choose(string color)
        {
            if(border)SetEditingRim(Rim with{HideBorder=false});
            write(color);
            draft=draft with{RecentAppearanceColors=new[]{color}.Concat(draft.RecentAppearanceColors??[]).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray()};
            Changed();
        }
        bool runningColor=border&&EditingBorder.Mode!=LibraryRunningBorder.Sunlight;
        var content=new C.StackPanel{Width=240};var frame=new C.Border{Child=content,Padding=new(12),CornerRadius=new(8),BorderThickness=new(1),Background=WpfDrawing.Brush(UiTheme.Current.Secondary),BorderBrush=WpfDrawing.Brush(UiTheme.Current.Border)};
        if(border)
        {
            var none=new C.Button{Content=NoBorderSwatch(Rim.HideBorder),Width=34,Height=34,MinWidth=0,MinHeight=0,Padding=new(0),
                HorizontalAlignment=W.HorizontalAlignment.Left,HorizontalContentAlignment=W.HorizontalAlignment.Stretch,
                VerticalContentAlignment=W.VerticalAlignment.Stretch,Margin=new(0,0,6,6),ToolTip=UiLanguage.Text("不画边框，只保留光效")};
            none.Template=new(typeof(C.Button)){VisualTree=new W.FrameworkElementFactory(typeof(C.ContentPresenter))};
            Id(none,"NoBorderColor");W.Automation.AutomationProperties.SetName(none,UiLanguage.Text("无边框"));
            none.Click+=(_,_)=>{close();SetEditingRim(Rim with{HideBorder=!Rim.HideBorder});Changed();};
            content.Children.Add(none);
        }
        void Group(string name,IEnumerable<string> values,bool metallic)
        {
            content.Children.Add(new C.TextBlock{Text=UiLanguage.Text(name),Margin=new(0,0,0,6),Foreground=WpfDrawing.Brush(UiTheme.Current.Text)});var row=new C.WrapPanel();
            foreach(var value in values)
            {
                bool selected=(!border||!Rim.HideBorder)&&current.Equals(value,StringComparison.OrdinalIgnoreCase)&&(!runningColor||metallic==(Rim.Material==LibraryRimMaterial.Metallic));
                var color=UiTheme.Parse(value,Color.Black);
                var tile=new C.Border{CornerRadius=new(6),Background=metallic?MetalRim169.MetalBrush(color):WpfDrawing.Brush(color),BorderBrush=selected?WpfDrawing.Brush(UiTheme.Current.Accent):M.Brushes.Gray,BorderThickness=new(selected?2:1)};
                if(selected)tile.Child=new C.TextBlock{Text="✓",FontSize=17,FontWeight=W.FontWeights.Bold,Foreground=M.Brushes.White,Background=new M.SolidColorBrush(M.Color.FromArgb(135,20,26,36)),Padding=new(2,0,2,0),HorizontalAlignment=W.HorizontalAlignment.Center,VerticalAlignment=W.VerticalAlignment.Center};
                var b=new C.Button{Width=34,Height=34,MinWidth=0,MinHeight=0,Padding=new(0),Margin=new(0,0,6,6),Content=tile,ToolTip=value,HorizontalContentAlignment=W.HorizontalAlignment.Stretch,VerticalContentAlignment=W.VerticalAlignment.Stretch};
                b.Template=new(typeof(C.Button)){VisualTree=new W.FrameworkElementFactory(typeof(C.ContentPresenter))};
                W.Automation.AutomationProperties.SetName(b,value);Id(b,(metallic?"Metallic_":"Plain_")+value);b.Click+=(_,_)=>{close();if(runningColor)SetEditingRim(Rim with{Material=metallic?LibraryRimMaterial.Metallic:LibraryRimMaterial.Plain});Choose(value);};row.Children.Add(b);
            }
            content.Children.Add(row);
        }
        if(runningColor){content.Children.Add(new C.TextBlock{Text=UiLanguage.Text("常用颜色"),Margin=new(0,0,0,8),Foreground=WpfDrawing.Brush(UiTheme.Current.Text)});Group("普通纯色",CommonColors,false);Group("金属反光",CommonColors,true);}
        else Group("常用颜色",CommonColors,false);
        if(draft.RecentAppearanceColors is {Length:>0} recent)Group("最近使用的颜色",recent,runningColor&&Rim.Material==LibraryRimMaterial.Metallic);
        var more=WpfThemeResources.Button("更多颜色…",null,()=>{close();var color=host.NativePickAppearanceColor(current);if(color is not null)Choose(color);});Id(more,"MoreAppearanceColors");content.Children.Add(more);return frame;
    }
    private static string GetColor(ThemeColorProfile p,int i)=>i switch{0=>p.Main,1=>p.Secondary,2=>p.Text,3=>p.Muted,4=>p.Accent,_=>p.Border};
    private static ThemeColorProfile SetColor(ThemeColorProfile p,int i,string c)=>i switch{0=>p with{Main=c},1=>p with{Secondary=c},2=>p with{Text=c},3=>p with{Muted=c},4=>p with{Accent=c},_=>p with{Border=c}};
    private void Changed(){host.DesktopDraft.StageAppearance(draft,custom,mode);Refresh();}
    private void RimChanged()
    {
        previewDraft=null;
        host.DesktopDraft.StageAppearance(draft,custom,mode);
        // Keep the latest value available to the settings footer immediately;
        // coalesce only the expensive preview work.
        if(pendingRimPreview is not null)return;
        pendingRimPreview=Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,new Action(()=>
        {pendingRimPreview=null;if(!disposed){upper.ApplyAppearance(PreviewPreferences());lower.ApplyAppearance(PreviewPreferences());}}));
    }
    internal void Refresh()
    {
        if(disposed)return;
        pendingRimPreview?.Abort();pendingRimPreview=null;
        if(host.DesktopDraft.PendingAppearance is {} pending){draft=pending.Preferences;custom=pending.Custom;mode=pending.Mode;}
        else{draft=host.NativeLibraryPreferences;var saved=host.NativeDraftSnapshot();custom=AppearanceThemeProfiles.Custom(saved);mode=saved.ThemeMode;}
        if(sampleLanguage!=UiLanguage.Current){sampleLanguage=UiLanguage.Current;previewDraft=null;foreach(var grid in new[]{upper,lower})grid.SetTiles(Samples(),null);}
        updating=true;
        try{foreach(var update in updates)update();foreach(var label in labels)label.View.Text=UiLanguage.Text(label.Source);running.Content=UiLanguage.Text("模拟游戏运行");simulatedHover.Content=UiLanguage.Text("一直显示悬停样子");simulatedHover.ToolTip=UiLanguage.Text("勾选后，两块预览里的第一张卡片会一直显示悬停样子，方便调整时查看。");UpdatePreview();}
        finally{refreshBorder=null;updating=false;}
    }
    private void UpdatePreview()
    {
        var palette=AppearanceThemeProfiles.Resolve(Current,mode);preview.Background=WpfDrawing.Brush(palette.Main);running.Foreground=simulatedHover.Foreground=WpfDrawing.Brush(palette.Text);
        foreach(var label in labels.Where(x=>IsInPreview(x.View)))label.View.Foreground=WpfDrawing.Brush(palette.Text);
        // Preferences are replaced on edit. Returning to the same page should
        // resume the preview, without rebuilding its two sets of materials.
        var preferences=ReferenceEquals(previewDraft,draft)&&previewGameId==borderGameId&&upper.PreviewPalette==palette&&lower.PreviewPalette==palette
            ? null : PreviewPreferences();
        foreach(var grid in new[]{upper,lower})
        {
            if(preferences!=null)
            {
                grid.PreviewPalette=palette;
                grid.ApplyAppearance(preferences);
            }
            grid.UpdateRunning(running.IsChecked==true?["preview://harbor"]:[]);
            grid.SetSimulatedHover(simulatedHover.IsChecked==true);
            grid.RefreshPointerPosition();
        }
        previewDraft=draft;previewGameId=borderGameId;
        ResizeShelf();
    }
    private bool IsInPreview(W.DependencyObject node){for(var p=node;p is not null;p=M.VisualTreeHelper.GetParent(p))if(p==preview)return true;return false;}
    private void ResizeShelf(){double h=Math.Clamp(upper.ShelfContentHeight*96d/upper.DeviceDpi,90,500);if(Math.Abs(upper.NativeView.Height-h)>.1||double.IsNaN(upper.NativeView.Height))upper.NativeView.Height=h;double lowerHeight=Math.Clamp(lower.PageContentHeight*96d/lower.DeviceDpi,90,410);if(Math.Abs(lower.NativeView.Height-lowerHeight)>.1)lower.NativeView.Height=lowerHeight;}
    private C.TextBlock Label(string text){var t=new C.TextBlock{Text=UiLanguage.Text(text),TextWrapping=W.TextWrapping.Wrap,Margin=new(0,0,0,4)};t.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Text");labels.Add((t,text));return t;}
    private void Head(C.Panel p,string text){var t=Label(text);t.FontWeight=W.FontWeights.Bold;t.FontSize=15;t.Margin=new(0,12,0,12);p.Children.Add(t);}
    private void Help(C.Panel p,string text){var t=Label(text);t.FontSize=12;t.Margin=new(0,5,0,8);t.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");p.Children.Add(t);}
    private void Section(string title)
    {
        controls=new();
        var card=new C.Border{Child=controls,Padding=new(14,10,14,12),CornerRadius=new(8),BorderThickness=new(1),Margin=new(0,0,0,12)};
        card.SetResourceReference(C.Border.BorderBrushProperty,"Fusion.Border");
        card.SetResourceReference(C.Border.BackgroundProperty,"Fusion.Secondary");
        sections.Children.Add(card);Head(controls,title);
    }
    private C.Grid Row(C.Panel parent,string label,W.FrameworkElement value)
    {
        var row=new C.Grid{Margin=new(0,0,0,7)};
        // Stretch directly from the common label column. A MaxWidth on a
        // stretched WPF control otherwise centers it in the available space.
        if(value is C.ComboBox choice){choice.MaxWidth=double.PositiveInfinity;choice.Margin=new(0,3,0,5);}
        row.ColumnDefinitions.Add(new(){Width=new(0.36,W.GridUnitType.Star),MaxWidth=182});
        row.ColumnDefinitions.Add(new(){Width=new(0.64,W.GridUnitType.Star)});
        var caption=Label(label);caption.Margin=new(0,4,10,4);caption.VerticalAlignment=W.VerticalAlignment.Center;
        row.Children.Add(caption);SetColumn(value,1);row.Children.Add(value);parent.Children.Add(row);
        return row;
    }
    internal void PinPreview(C.ScrollViewer viewport)
    {
        if(!viewport.IsAncestorOf(this)||viewport.ViewportHeight<=0)return;
        double height=stacked?double.PositiveInfinity:Math.Max(90,viewport.ViewportHeight-16);
        if(preview.MaxHeight!=height)preview.MaxHeight=height;
        var top=TranslatePoint(new W.Point(),viewport).Y;
        previewPin.Y=stacked?0:Math.Clamp(8-top,0,Math.Max(0,sections.ActualHeight-preview.ActualHeight));
    }
    private static void Id(W.DependencyObject x,string value)=>W.Automation.AutomationProperties.SetAutomationId(x,value);
    private C.Button Button(string label,Action action,bool primary=false){var b=WpfThemeResources.Button(label,null,action,primary);b.HorizontalAlignment=W.HorizontalAlignment.Left;b.MinHeight=32;b.Padding=new(10,5,10,5);b.Margin=new(0,0,10,4);if(label.Length>0)updates.Add(()=>b.Content=UiLanguage.Text(label));return b;}
    private static LibraryTile[] Samples()=>Enumerable.Range(0,2).Select(i=>
    {
        var title=i==0?"Harbor Letters":"Moonlit Inn";var path=i==0?"preview://harbor":"preview://moon";var image=new Bitmap(520,320);
        using(var g=Graphics.FromImage(image))using(var brush=new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0,0,520,320),i==0?Color.FromArgb(33,89,105):Color.FromArgb(79,55,113),Color.FromArgb(17,27,46),45))
        using(var font=new Font(FontFamily.GenericSansSerif,28,FontStyle.Bold))
        {g.FillRectangle(brush,0,0,520,320);g.DrawString(title,font,Brushes.White,new RectangleF(22,145,480,150));using var pen=new Pen(Color.FromArgb(65,220,235,255),3);for(int j=0;j<4;j++)g.DrawArc(pen,200+j*30,25+j*20,180,180,180,260);}
        return new LibraryTile(new("preview"+i,title,path,DateTimeOffset.MinValue),new(),"Ren’Py",image,null){DisplayTags=[new("engine","","Ren’Py"),new("example","",UiLanguage.Text("已完成"))]};
    }).ToArray();
    public void Dispose(){if(disposed)return;disposed=true;pendingRimPreview?.Abort();pendingRimPreview=null;host.DesktopDraft.AppearanceSaved-=Refresh;upper.Dispose();lower.Dispose();}
}
