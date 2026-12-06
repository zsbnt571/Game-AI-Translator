using W = System.Windows;
using WC = System.Windows.Controls;
using WA = System.Windows.Automation;
using WD = System.Windows.Data;

namespace ScreenshotTranslationUiTester;

internal sealed partial class WpfTranslationManager
{
    private readonly WC.TextBlock emptyTranslations=Note("没有符合筛选的译文");
    private readonly WC.Expander nameEvidence=new();
    private readonly WC.Expander characterOptions=new();
    private WC.MenuItem undoEntry=null!;
    private WC.Button saveTerm=null!, retranslate=null!, undoHistory=null!;
    private WC.MenuItem deleteTerm=null!, retryTerm=null!;
    private readonly List<WpfModificationColumns> editColumns=[];
    internal void SetAvailableHeight(double height)
    {
        if(!double.IsFinite(height))return;
        foreach(var columns in editColumns)
            columns.SetEditorViewport(height);
        history.View.Height=Math.Clamp(height-120,150,740);
    }
    private void RefreshHeading()
    {
        if(DialogOwner is NativeTranslationWorkspace window)window.Title=UiLanguage.Text("译文与术语")+" · "+game.Name;
        pageLabel.ToolTip=game.Name+" · "+settings.Model+" · "+UiTargetLanguageDisplay.DisplayFromCode(settings.TargetLanguage);
    }

    private void BuildWorkspace()
    {
        foreach(var input in new[]{search,original,translated,termSource,termText,termSearch})
        {
            input.Margin=new(0);
            input.MinHeight=input.AcceptsReturn?48:36;
            input.VerticalContentAlignment=input.AcceptsReturn?W.VerticalAlignment.Top:W.VerticalAlignment.Center;
        }
        original.MaxHeight=96;
        original.SetResourceReference(WC.Control.BackgroundProperty,"Fusion.Control");
        translated.MinHeight=94;translated.MaxHeight=156;
        translated.ToolTip=UiLanguage.Text("更正译文 · 保留变量和控制符");
        WpfUiLanguage.Property(translated,W.FrameworkElement.ToolTipProperty,"更正译文 · 保留变量和控制符");
        Identify(search,"TranslationSearch","搜索原文或译文");
        Identify(filter,"TranslationFilter","全部译文");
        Identify(original,"TranslationOriginal","完整原文 · 只读");
        Identify(translated,"TranslationEditor","更正译文");
        Identify(save,"TranslationSave","保存更正");
        Identify(restore,"TranslationRestore","恢复自动译文");
        save.ToolTip="Ctrl+S";
        Identify(termSource,"TermSource","原词");
        Identify(termText,"TermText","译名");
        Identify(previous,"TranslationPrevious","上一页");
        Identify(next,"TranslationNext","下一页");
        Identify(pageLabel,"TranslationPageInfo","");
        Identify(entryLabel,"TranslationEditStatus","");
        Identify(feedback,"TranslationFeedback","");
        ConfigureGrid(grid,"TranslationRows");
        foreach(var column in grid.View.Columns.OfType<WC.DataGridTextColumn>())WpfModificationLayout.KeepHeaderReadable(grid.View,column);
        ConfigureGrid(terms,"TerminologyRows");SizeNameColumns(terms.View);BuildNameStatus();
        ConfigureGrid(history,"TranslationHistoryRows");

        tabs.BorderThickness=new(0);tabs.Padding=new(0);
        AddTab("译文与问题",BuildTranslations());
        AddTab("词语与名称",BuildTerms());
        undoHistory=Action("撤销这条记录",()=>history.CurrentRow?.Tag is TranslationReviewHistory.Entry e?UndoReviewAsync(e,null):Task.CompletedTask,"undo");
        undoHistory.HorizontalAlignment=W.HorizontalAlignment.Left;
        Identify(undoHistory,"TranslationHistoryUndo","撤销上次译文修改");
        history.View.Height=332;
        ConfigureGrid(historyLines,"TranslationHistoryDetails");historyLines.View.Height=200;
        var undoLine=Action("只撤销此句",()=>history.CurrentRow?.Tag is TranslationReviewHistory.Entry e&&historyLines.CurrentRow?.Tag is TranslationReviewHistory.Line line?UndoReviewAsync(e,line.Source):Task.CompletedTask,"undo");
        AddTab("译文修改记录",NativeDialogControls.Column(history.View,Gap(historyLines.View),Gap(WpfActionLayout.Row(undoHistory,undoLine))));
        feedback.Margin=new(0,8,0,0);feedback.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        var hideEmpty=new W.Style(typeof(WC.TextBlock));
        var empty=new W.DataTrigger{Binding=new WD.Binding("Text"){RelativeSource=WD.RelativeSource.Self},Value=""};
        empty.Setters.Add(new W.Setter(W.UIElement.VisibilityProperty,W.Visibility.Collapsed));
        hideEmpty.Triggers.Add(empty);feedback.Style=hideEmpty;
        RefreshHeading();
        var layout=NativeDialogControls.Column(tabs,feedback,cancelPreparation);
        if(DialogOwner is NativeTranslationWorkspace)
            Content=new WC.ScrollViewer{Content=layout,Padding=new(18),VerticalScrollBarVisibility=WC.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=WC.ScrollBarVisibility.Disabled};
        else Content=layout;
    }

    private W.FrameworkElement BuildTranslations()
    {
        var imported=MenuAction("导入","TranslationImport",ImportAsync);
        var exported=MenuAction("导出","TranslationExport",ExportAsync);
        var origins=MenuAction("来源与译文版本","TranslationOrigins",()=>{new NativeCatalogVersions182(game,settings).Show(DialogOwner);return Task.CompletedTask;});
        var retryPage=MenuAction("重译本页问题","TranslationRetryPage",RetryPageAsync);
        undoEntry=MenuAction("撤销上次译文修改","TranslationUndo",UndoAsync);
        var more=MenuButton("更多","TranslationMore",imported,exported,origins,new WC.Separator(),retryPage,undoEntry);
        var refresh=Action("刷新",RefreshAsync,"refresh");
        Identify(refresh,"TranslationRefresh","刷新");
        var toolbar=SearchBar(search,filter,"搜索原文或译文",refresh,more);
        Identify(toolbar,"TranslationToolbar","");
        pageLabel.VerticalAlignment=W.VerticalAlignment.Center;pageLabel.Margin=new(0,0,8,0);
        pageLabel.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        var pages=WpfGameSessionWorkspace.BalancedRow(pageLabel,ControlsRow(previous,next));
        Identify(pages,"TranslationPagination","");
        emptyTranslations.Margin=new(10,20,10,20);
        var list=NativeDialogControls.Column(grid.View,emptyTranslations,Gap(pages));

        retranslate=MenuButton("重译","TranslationRetranslate",retry,retryNow);
        var actions=WpfActionLayout.Row(save,retranslate,restore);
        Identify(actions,"TranslationEditorActions","");
        var label=new NativeLocalizedTextBlock{Text="更正译文",VerticalAlignment=W.VerticalAlignment.Center,TextWrapping=W.TextWrapping.Wrap};
        WA.AutomationProperties.SetLabeledBy(translated,label);
        var correction=new WC.Grid();
        correction.ColumnDefinitions.Add(new());
        correction.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        for(int i=0;i<3;i++)correction.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        correction.Children.Add(label);correction.Children.Add(translated);correction.Children.Add(actions);
        WC.Grid.SetRow(translated,1);WC.Grid.SetColumnSpan(translated,2);
        var edit=NativeDialogControls.Column(Field("完整原文",original),Gap(correction),entryLabel);
        entryLabel.Margin=new(0,4,0,0);entryLabel.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        var editor=EditorBorder(edit);
        var columns=new WpfModificationColumns();editColumns.Add(columns);
        columns.Children.Add(list);columns.Children.Add(editor);
        void ArrangeActions()
        {
            bool stacked=WC.Grid.GetRow(editor)==1;
            WC.Grid.SetColumnSpan(label,stacked?1:2);
            WC.Grid.SetColumn(actions,stacked?1:0);WC.Grid.SetColumnSpan(actions,stacked?1:2);
            WC.Grid.SetRow(actions,stacked?0:2);
            actions.Margin=stacked?new(8,0,0,0):new W.Thickness(0,8,0,0);
            translated.Margin=new(0,5,0,0);
        }
        void SizeEditor()
        {
            ArrangeActions();
            bool stacked=WC.Grid.GetRow(editor)==1;
            double available=grid.View.ActualHeight;
            original.MaxHeight=stacked?96:double.PositiveInfinity;
            translated.MaxHeight=stacked?156:double.PositiveInfinity;
            original.Height=stacked||available<=0?double.NaN:Math.Max(60,(available-144)*.38);
            translated.Height=stacked||available<=0?double.NaN:Math.Max(94,(available-144)*.62);
        }
        ArrangeActions();columns.SizeChanged+=(_,_)=>SizeEditor();
        grid.View.SizeChanged+=(_,_)=>SizeEditor();
        void EditSelected()
        {
            if(selectedSource.Length==0)return;
            translated.Focus();translated.SelectAll();editor.BringIntoView();
        }
        translated.GotKeyboardFocus+=(_,_)=>editor.BringIntoView();
        grid.View.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter&&selectedSource.Length>0){e.Handled=true;EditSelected();}};
        grid.View.MouseDoubleClick+=(_,e)=>{if(e.OriginalSource is W.DependencyObject source&&WC.ItemsControl.ContainerFromElement(grid.View,source) is WC.DataGridRow)EditSelected();};
        return NativeDialogControls.Column(toolbar,columns);
    }

    private W.FrameworkElement BuildTerms()
    {
        Identify(termSearch,"TermSearch","搜索词语与名称");Identify(termKind,"TermCategory","名称分类");
        var add=Action("添加术语",NewTermAsync,"add");
        Identify(add,"TermNew","添加术语");
        var refresh=Action("刷新",AuditTermUsesAsync,"refresh");
        originalPeople=Action("人名使用原文 · 关",SwitchPeopleAsync,"translate");SetNameButton(originalPeople,"人名使用原文 · 关",false);Identify(originalPeople,"TermOriginalPeople","人名使用原文");
        var toolbar=SearchBar(termSearch,termKind,"搜索词语与名称",add,refresh,originalPeople);
        termCount.Margin=new(0,8,0,0);termCount.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        var list=NativeDialogControls.Column(terms.View,termCount);

        keepTerm.Margin=new(0,8,0,0);Identify(keepTerm,"TermKeepOriginal","保留原文");
        saveTerm=Action("保存统一译名",SaveTermAsync,"check",true);
        Identify(saveTerm,"TermSave","保存统一译名");
        deleteTerm=MenuAction("移除统一规则","TermRemove",DeleteTermAsync);
        retryTerm=MenuAction("重译相关原句","TermRetry",RetryTermAsync);
        var more=MenuButton("更多","TermMore",deleteTerm,retryTerm,MenuAction("重试待准备名称","TermRetryNames",RetryNamesAsync));
        restoreName=Action("恢复",async()=>{string key=termSource.Text;if(!termDocument.RemovedNames.TryGetValue(key,out string? old))return;termText.Text=old;await SaveTermAsync();},"undo");
        SetNameButton(restoreName,"恢复",true);Identify(restoreName,"TermRestore","恢复");restoreName.Visibility=W.Visibility.Collapsed;
        editKind.HorizontalAlignment=W.HorizontalAlignment.Stretch;editKind.VerticalContentAlignment=W.VerticalAlignment.Center;editKind.Height=termText.MinHeight;editKind.Padding=termText.Padding;editKind.Margin=termText.Margin;
        Identify(editKind,"TermEditKind","类型");
        editKind.Loaded+=(_,_)=>{
            editKind.ApplyTemplate();
            if(editKind.Template.FindName("FocusOutline",editKind) is WC.Border outline)outline.CornerRadius=new(6);
            if(System.Windows.Media.VisualTreeHelper.GetChildrenCount(editKind)>0 && System.Windows.Media.VisualTreeHelper.GetChild(editKind,0) is WC.Grid root)
                foreach(var button in root.Children.OfType<WC.Primitives.ToggleButton>())
                {
                    button.ApplyTemplate();
                    if(button.Template.FindName("DropDownChevron",button) is W.FrameworkElement{Parent:WC.Border frame})
                    {frame.CornerRadius=new(6);frame.SetResourceReference(WC.Border.BackgroundProperty,"Fusion.Main");}
                }
        };
        editKind.SetResourceReference(WC.Control.BackgroundProperty,"Fusion.Main");editKind.SetResourceReference(WC.Control.BorderBrushProperty,"Fusion.Border");
        var actions=WpfActionLayout.Row(saveTerm,more,restoreName);Identify(actions,"TerminologyActions","");
        termEvidence.MinHeight=58;termEvidence.MaxHeight=142;termEvidence.Margin=new(0,6,0,0);
        Identify(termEvidence,"TermEvidence","出现原句与译名冲突");
        BuildEvidenceList();
        var evidence=nameEvidence;
        evidence.Header="出现原句与译名冲突";evidence.Content=NativeDialogControls.Column(evidenceRows,termEvidence);
        evidence.Collapsed+=(_,_)=>{if(onlyUnresolved){onlyUnresolved=false;RefreshTermEvidence();}};
        evidence.SetResourceReference(WC.Control.ForegroundProperty,"Fusion.Text");
        WpfUiLanguage.Property(evidence,WC.HeaderedContentControl.HeaderProperty);
        Identify(evidence,"TermEvidenceToggle","出现原句与译名冲突");
        termCharacterNote.Margin=new(0,6,0,6);
        termCharacterNote.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        characterOptions.SetResourceReference(WC.Control.ForegroundProperty,"Fusion.Text");
        characterOptions.Header="角色资料";WpfUiLanguage.Property(characterOptions,WC.HeaderedContentControl.HeaderProperty);
        characterOptions.Content=NativeDialogControls.Column(termCharacterNote,termCharacter);
        Identify(characterOptions,"TermCharacterOptions","角色资料");
        var localized=Field("译名",termText);
        var note=Note("关闭人名使用原文后使用");
        note.SetBinding(W.UIElement.VisibilityProperty,new WD.Binding("IsChecked"){Source=keepTerm,Converter=new WC.BooleanToVisibilityConverter()});
        localized.Children.Add(note);
        var edit=NativeDialogControls.Column(Field("原词",termSource),Gap(localized),Gap(Field("类型",editKind)),keepTerm,Gap(actions),Gap(evidence),characterOptions);
        var columns=new WpfModificationColumns();editColumns.Add(columns);
        columns.Children.Add(list);columns.Children.Add(EditorBorder(edit));
        return NativeDialogControls.Column(toolbar,columns);
    }

    private static void SetNameButton(WC.Button button,string caption,bool restoreIcon)
    {
        WpfThemeResources.SetButton(button,caption,null);
        var content=(WC.Panel)button.Content;
        if(content.Children.OfType<System.Windows.Shapes.Path>().Any())return;
        var glyph=new System.Windows.Shapes.Path
        {
            Data=System.Windows.Media.Geometry.Parse(restoreIcon?"M7,2 L2,7 7,12 M3,7 H11 A5,5 0 0 1 11,17 H7":"M3,16 C3,12 5,11 9,11 C13,11 15,12 15,16 M12.5,6 A3.5,3.5 0 1 1 5.5,6 A3.5,3.5 0 1 1 12.5,6"),
            Width=16,Height=16,Stretch=System.Windows.Media.Stretch.Uniform,
            StrokeThickness=1.7,StrokeLineJoin=System.Windows.Media.PenLineJoin.Round,
            StrokeStartLineCap=System.Windows.Media.PenLineCap.Round,StrokeEndLineCap=System.Windows.Media.PenLineCap.Round,
            Margin=new(0,0,8,0),VerticalAlignment=W.VerticalAlignment.Center
        };
        glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Fusion.Accent");
        WC.DockPanel.SetDock(glyph,WC.Dock.Left);
        content.Children.Insert(0,glyph);
        button.HorizontalContentAlignment=W.HorizontalAlignment.Center;
        button.VerticalContentAlignment=W.VerticalAlignment.Center;
    }

    private void BuildEvidenceList()
    {
        Identify(evidenceRows,"TermEvidenceRows","出现原句与译名冲突");
        evidenceRows.MaxHeight=278;evidenceRows.Margin=new(0,6,0,0);
        WC.ScrollViewer.SetHorizontalScrollBarVisibility(evidenceRows,WC.ScrollBarVisibility.Disabled);
        WC.VirtualizingPanel.SetIsVirtualizing(evidenceRows,true);
        WC.VirtualizingPanel.SetVirtualizationMode(evidenceRows,WC.VirtualizationMode.Recycling);
        var item=new W.Style(typeof(WC.ListBoxItem));
        item.Setters.Add(new W.Setter(WC.Control.HorizontalContentAlignmentProperty,W.HorizontalAlignment.Stretch));
        item.Setters.Add(new W.Setter(WC.Control.PaddingProperty,new W.Thickness(0)));
        evidenceRows.ItemContainerStyle=item;
        var entry=new W.FrameworkElementFactory(typeof(WC.Button));
        entry.SetValue(WC.Control.HorizontalContentAlignmentProperty,W.HorizontalAlignment.Left);
        entry.SetValue(WC.Control.PaddingProperty,new W.Thickness(8,5,8,5));
        entry.SetValue(WC.Control.MarginProperty,new W.Thickness(0,1,0,1));
        entry.SetBinding(WA.AutomationProperties.NameProperty,new WD.Binding("Source"));
        var text=new W.FrameworkElementFactory(typeof(WC.TextBlock));
        text.SetBinding(WC.TextBlock.TextProperty,new WD.Binding("Display"));
        text.SetValue(WC.TextBlock.TextWrappingProperty,W.TextWrapping.Wrap);
        entry.AppendChild(text);
        evidenceRows.ItemTemplate=new W.DataTemplate { VisualTree=entry };
        evidenceRows.AddHandler(WC.Primitives.ButtonBase.ClickEvent,new W.RoutedEventHandler((_,e)=>
        {
            if(e.OriginalSource is WC.Button{DataContext:TranslationNameBody.Use use}){e.Handled=true;OpenEvidence(use);}
        }));
    }

    private void BuildNameStatus()
    {
        var view=terms.View;var old=view.Columns[3];
        var action=new W.FrameworkElementFactory(typeof(WC.Button));
        action.SetValue(WC.Control.HorizontalContentAlignmentProperty,W.HorizontalAlignment.Left);
        action.SetValue(WC.Control.PaddingProperty,new W.Thickness(5,1,5,1));
        action.SetValue(WC.Control.BorderThicknessProperty,new W.Thickness(0));
        action.SetValue(WC.Control.BackgroundProperty,System.Windows.Media.Brushes.Transparent);
        action.SetValue(WA.AutomationProperties.AutomationIdProperty,"TermUsageStatus");
        var label=new W.FrameworkElementFactory(typeof(WC.TextBlock));
        label.SetBinding(WC.TextBlock.TextProperty,new WD.Binding("Cells[3].Text"));
        label.SetValue(WC.TextBlock.TextWrappingProperty,W.TextWrapping.Wrap);action.AppendChild(label);
        action.AddHandler(WC.Primitives.ButtonBase.ClickEvent,new W.RoutedEventHandler((sender,args)=>
        {
            if(sender is not WC.Button{DataContext:NativeRecordRow record}||record.Tag is not GameCharacterWorkspaceRows.Row item||busy||!DiscardEdit())return;
            view.SelectedItem=record;
            if(!usages.TryGetValue(item.Term.Source,out var usage))return;
            onlyUnresolved=!usage.Lines.Any(l=>l.Conflict)&&usage.Lines.Any(l=>l.Unresolved);
            RefreshTermEvidence();nameEvidence.IsExpanded=true;
        }));
        view.Columns.RemoveAt(3);
        view.Columns.Add(new WC.DataGridTemplateColumn{Header=old.Header,Width=old.Width,MinWidth=old.MinWidth,CellTemplate=new W.DataTemplate{VisualTree=action}});
    }

    private static void SizeNameColumns(WC.DataGrid view)
    {
        view.RowHeight=double.NaN;view.MinRowHeight=34;
        for(int i=0;i<view.Columns.Count;i++)
        {
            var col=(WC.DataGridTextColumn)view.Columns[i];
            var style=new W.Style(typeof(WC.TextBlock),col.ElementStyle);
            style.Setters.Add(new W.Setter(WC.TextBlock.TextWrappingProperty,W.TextWrapping.Wrap));
            style.Setters.Add(new W.Setter(WC.TextBlock.TextTrimmingProperty,W.TextTrimming.None));
            col.ElementStyle=style;
            NativeRecordGrid.SetHeaderMinimum(view, col);
            col.MinWidth=Math.Max(col.MinWidth,i==2?50:85);
            col.Width=i==3?new WC.DataGridLength(1,WC.DataGridLengthUnitType.Star):WC.DataGridLength.Auto;
        }
        void Fit(){double area=view.ActualWidth;if(area<1)return;for(int i=0;i<2;i++)view.Columns[i].MaxWidth=Math.Max(view.Columns[i].MinWidth,area*.31);}
        view.SizeChanged+=(_,_)=>Fit();view.Loaded+=(_,_)=>Fit();
    }

    private static void ConfigureGrid(NativeRecordGrid records,string id)
    {
        var view=records.View;Identify(view,id,"");
        view.SetResourceReference(WC.DataGrid.ColumnHeaderStyleProperty,typeof(WC.Primitives.DataGridColumnHeader));
        // Dragging a header can leave every column at a fixed width. Give surplus
        // space back to the real text columns after a drag or viewport resize.
        void FitColumns()
        {
            if(id=="TerminologyRows"||!view.IsVisible||view.ActualWidth<1||view.Columns.Count==0)return;
            double usable=view.ActualWidth-view.BorderThickness.Left-view.BorderThickness.Right-W.SystemParameters.VerticalScrollBarWidth;
            double used=view.Columns.Sum(c=>c.ActualWidth);
            if(used<=0||usable-used<4)return;
            foreach(var c in view.Columns)
                c.Width=new WC.DataGridLength(Math.Max(1,c.ActualWidth),WC.DataGridLengthUnitType.Star);
        }
        void QueueFit()=>view.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(FitColumns));
        view.SizeChanged+=(_,_)=>QueueFit();
        view.AddHandler(WC.Primitives.Thumb.DragCompletedEvent,new WC.Primitives.DragCompletedEventHandler((_,_)=>QueueFit()),true);
        view.MinHeight=124;view.Height=360;view.RowHeight=double.NaN;view.MinRowHeight=34;
        view.SetResourceReference(WC.DataGrid.HorizontalGridLinesBrushProperty,"Fusion.Border");
        view.SetResourceReference(WC.DataGrid.VerticalGridLinesBrushProperty,"Fusion.Border");
        var row=new W.Style(typeof(WC.DataGridRow),W.Application.Current.TryFindResource(typeof(WC.DataGridRow)) as W.Style);
        row.Setters.Add(new W.Setter(WC.Control.BorderThicknessProperty,new W.Thickness(3,0,0,0)));
        row.Setters.Add(new W.Setter(WC.Control.BorderBrushProperty,System.Windows.Media.Brushes.Transparent));
        if(id is "TerminologyRows" or "TranslationRows")
        {
            row.Setters.Add(new W.Setter(WC.Control.BackgroundProperty,new W.DynamicResourceExtension("Fusion.Secondary")));
            row.Setters.Add(new W.Setter(WC.Control.ForegroundProperty,new W.DynamicResourceExtension("Fusion.Text")));
            var hover=new W.Trigger{Property=W.UIElement.IsMouseOverProperty,Value=true};
            hover.Setters.Add(new W.Setter(WC.Control.BackgroundProperty,new W.DynamicResourceExtension("Fusion.Control")));
            row.Triggers.Add(hover);
        }
        var selected=new W.Trigger{Property=WC.DataGridRow.IsSelectedProperty,Value=true};
        selected.Setters.Add(new W.Setter(WC.Control.BorderBrushProperty,new W.DynamicResourceExtension("Fusion.Accent")));
        selected.Setters.Add(new W.Setter(WC.Control.BackgroundProperty,new W.DynamicResourceExtension("Fusion.Control")));
        row.Triggers.Add(selected);view.RowStyle=row;
    }

    private static WC.Border EditorBorder(W.FrameworkElement content)
    {
        var border=new WC.Border{Child=content,Padding=new(12),CornerRadius=new(4),BorderThickness=new(1),VerticalAlignment=W.VerticalAlignment.Top};
        border.SetResourceReference(WC.Border.BorderBrushProperty,"Fusion.Border");
        return border;
    }

    private static TranslationCommandBar SearchBar(WC.TextBox input,WC.ComboBox category,string hint,params WC.Button[] actions)
    {
        input.MinWidth=132;category.MinHeight=36;category.MinWidth=128;category.Margin=new(8,0,0,0);
        var fields=new WC.Grid();
        fields.ColumnDefinitions.Add(new());fields.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        fields.Children.Add(WpfModificationLayout.Search(input,hint));WC.Grid.SetColumn(category,1);fields.Children.Add(category);
        return new(fields,ControlsRow(actions),()=>input.MinWidth+category.DesiredSize.Width){Margin=new(0,0,0,10)};
    }

    private WC.MenuItem MenuAction(string title,string id,Func<Task> action)
    {
        var item=new WC.MenuItem{Header=title};WpfUiLanguage.Property(item,WC.HeaderedItemsControl.HeaderProperty,title);
        Identify(item,id,title);item.Click+=async(_,_)=>await Run(action);return item;
    }

    private static WC.Button MenuButton(string label,string id,params W.UIElement[] items)
    {
        WC.Button? button=null;
        var menu=new WC.ContextMenu{Placement=WC.Primitives.PlacementMode.Bottom};
        foreach(var item in items)menu.Items.Add(item);
        button=WpfThemeResources.Button(label,"down",()=>{menu.PlacementTarget=button;menu.IsOpen=true;},trailingIcon:true);
        button.ContextMenu=menu;Identify(button,id,label);
        return button;
    }

    private void AddTab(string title,W.FrameworkElement body)
    {
        body.SetResourceReference(W.Documents.TextElement.ForegroundProperty,"Fusion.Text");
        body.Margin=new(0,10,0,0);
        var tab=new WC.TabItem{Header=title,Content=body};
        WpfUiLanguage.Property(tab,WC.HeaderedContentControl.HeaderProperty);tabs.Items.Add(tab);
    }

    private static void Identify(W.FrameworkElement view,string id,string name)
    {
        WA.AutomationProperties.SetAutomationId(view,id);
        if (view is WC.Primitives.ButtonBase { Content: string caption })
            WpfUiLanguage.Property(view, WC.ContentControl.ContentProperty, caption);
        if(name.Length>0)WpfUiLanguage.Property(view,WA.AutomationProperties.NameProperty,name);
    }

    private static WC.TextBlock Note(string text)
    {
        var note=new NativeLocalizedTextBlock{Text=text,TextWrapping=W.TextWrapping.Wrap};
        note.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");return note;
    }

    private static WC.StackPanel Field(string text,WC.Control input)
    {
        var caption=new NativeLocalizedTextBlock{Text=text,Margin=new(0,0,0,5),TextWrapping=W.TextWrapping.Wrap};
        caption.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Text");WA.AutomationProperties.SetLabeledBy(input,caption);
        return NativeDialogControls.Column(caption,input);
    }

    private static W.FrameworkElement Gap(W.FrameworkElement element)
    {
        element.Margin=new(0,10,0,0);return element;
    }

    private static WC.Grid ControlsRow(params W.FrameworkElement[] controls)
    {
        var row=new WC.Grid();
        for(int i=0;i<controls.Length;i++)
        {
            row.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
            controls[i].Margin=new(i==0?0:8,0,0,0);WC.Grid.SetColumn(controls[i],i);row.Children.Add(controls[i]);
        }
        return row;
    }
}

// Keep the table virtualized and filling spare height, while making the whole
// editor reachable when translated labels or larger fonts need more room.
internal sealed class TranslationPage : WC.ScrollViewer
{
    private readonly WC.Grid body;
    internal TranslationPage(WC.Grid body)
    {
        this.body = body; Content = body;
        VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = WC.ScrollBarVisibility.Disabled;
        HorizontalContentAlignment = W.HorizontalAlignment.Stretch;
        FocusVisualStyle = null; BorderThickness = new(0);
    }

    protected override W.Size MeasureOverride(W.Size constraint)
    {
        if (double.IsFinite(constraint.Height) && double.IsFinite(constraint.Width))
        {
            // Reserve scrollbar width during minimum-height measurement so a
            // newly visible scrollbar cannot cause an extra unmeasured wrap.
            double width = Math.Max(0, constraint.Width - W.SystemParameters.VerticalScrollBarWidth);
            var heights = new double[body.RowDefinitions.Count];
            foreach (W.FrameworkElement child in body.Children)
            {
                int row = WC.Grid.GetRow(child);
                if (body.RowDefinitions[row].Height.IsStar)
                    heights[row] = Math.Max(heights[row], child.MinHeight + child.Margin.Top + child.Margin.Bottom);
                else
                {
                    child.Measure(new(width, double.PositiveInfinity));
                    heights[row] = Math.Max(heights[row], child.DesiredSize.Height);
                }
            }
            body.Height = Math.Max(constraint.Height, heights.Sum());
        }
        return base.MeasureOverride(constraint);
    }
}

// Reflow whole search and command groups. Labels stay attached to their inputs.
internal sealed class TranslationCommandBar : WC.Grid
{
    private readonly W.FrameworkElement fields, commands;
    private readonly Func<double> minimumFieldsWidth;
    private bool stacked;
    internal TranslationCommandBar(W.FrameworkElement fields, W.FrameworkElement commands, Func<double> minimumFieldsWidth)
    {
        this.fields = fields; this.commands = commands;
        this.minimumFieldsWidth = minimumFieldsWidth;
        ColumnDefinitions.Add(new()); ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        RowDefinitions.Add(new() { Height = W.GridLength.Auto }); RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        Children.Add(fields); Children.Add(commands); WC.Grid.SetColumn(commands, 1); commands.Margin = new(12, 0, 0, 0);
    }

    protected override W.Size MeasureOverride(W.Size constraint)
    {
        commands.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        fields.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        // A query can scroll inside its input; its text length must not move
        // unrelated command buttons to another row.
        bool next = constraint.Width < Math.Max(420, minimumFieldsWidth()) + commands.DesiredSize.Width;
        if (stacked != next)
        {
            stacked = next;
            WC.Grid.SetColumnSpan(fields, stacked ? 2 : 1);
            WC.Grid.SetColumn(commands, stacked ? 0 : 1); WC.Grid.SetRow(commands, stacked ? 1 : 0);
            WC.Grid.SetColumnSpan(commands, stacked ? 2 : 1);
            commands.Margin = stacked ? new(0, 10, 0, 0) : new(12, 0, 0, 0);
            commands.HorizontalAlignment = stacked ? W.HorizontalAlignment.Left : W.HorizontalAlignment.Stretch;
        }
        return base.MeasureOverride(constraint);
    }
}
