using W = System.Windows;
using WC = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeTranslationLibraryDialog
{
    internal static void Compare(IWin32Window owner,TranslationPackCatalog catalog,TranslationContentEditorState state)
    {
        using var dialog=new NativeDialogWindow("找不同",1000,720);
        dialog.MinWidth=620;dialog.MinHeight=460;
        dialog.Content=CompareContent(dialog,catalog,state);
        dialog.ShowDialog(owner);
    }

    private sealed record Item(TranslationTermPack Pack)
    {
        public override string ToString()=>TranslationLibrary.DisplayName(Pack)+"  ·  "+Pack.SourceLanguage+" → "+Pack.TargetLanguage+"  ·  "+Pack.Terms.Count;
    }

    private static WC.Grid TablePage(W.UIElement header,WC.DataGrid table,W.UIElement footer)
    {
        var grid=new WC.Grid{Margin=new(22,16,22,18)};
        grid.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        grid.RowDefinitions.Add(new(){Height=new(1,W.GridUnitType.Star)});
        grid.RowDefinitions.Add(new(){Height=W.GridLength.Auto});
        grid.Children.Add(header);WC.Grid.SetRow(table,1);grid.Children.Add(table);
        WC.Grid.SetRow(footer,2);grid.Children.Add(footer);
        return grid;
    }

    private static WC.DataGrid ReadOnlyTable(string id,params (string Title,string Field,double Width)[] columns)
    {
        var table=new WC.DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
            CanUserDeleteRows=false,CanUserReorderColumns=false,HeadersVisibility=WC.DataGridHeadersVisibility.Column,
            EnableRowVirtualization=true,GridLinesVisibility=WC.DataGridGridLinesVisibility.Horizontal,
            MinRowHeight=36,RowHeaderWidth=0,ColumnHeaderHeight=38};
        Identify(table,id);
        table.SetResourceReference(WC.DataGrid.HorizontalGridLinesBrushProperty,"Fusion.Border");
        table.SetResourceReference(WC.DataGrid.BorderBrushProperty,"Fusion.Border");
        foreach(var col in columns)
        {
            var style=new W.Style(typeof(WC.TextBlock));
            style.Setters.Add(new W.Setter(WC.TextBlock.TextWrappingProperty,W.TextWrapping.Wrap));
            style.Setters.Add(new W.Setter(W.FrameworkElement.MarginProperty,new W.Thickness(9,7,8,7)));
            if(col.Field is "Kind" or "Translation")
            {
                style.Setters.Add(new W.Setter(WC.TextBlock.FontWeightProperty,W.FontWeights.SemiBold));
                var active=new W.DataTrigger{Binding=new System.Windows.Data.Binding("Highlight"),Value=true};
                active.Setters.Add(new W.Setter(WC.TextBlock.ForegroundProperty,new W.DynamicResourceExtension("Fusion.Accent")));
                if(col.Field=="Kind")style.Triggers.Add(active);
            }
            table.Columns.Add(new WC.DataGridTextColumn{Header=UiLanguage.Text(col.Title),
                Binding=new System.Windows.Data.Binding(col.Field){TargetNullValue="—"},ElementStyle=style,MinWidth=115,
                Width=new WC.DataGridLength(col.Width,WC.DataGridLengthUnitType.Star)});
        }
        return table;
    }

    private static WC.DockPanel Done(NativeDialogWindow dialog,string message)
    {
        var footer=new WC.DockPanel{Margin=new(0,14,0,0)};
        var close=dialog.ResultButton("关闭",System.Windows.Forms.DialogResult.OK);close.Margin=new(14,0,0,0);
        WC.DockPanel.SetDock(close,WC.Dock.Right);footer.Children.Add(close);
        var note=NativeDialogControls.Text(message,13);note.Margin=new(0);note.VerticalAlignment=W.VerticalAlignment.Center;
        note.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");footer.Children.Add(note);
        return footer;
    }

    internal static WC.Grid CompareContent(NativeDialogWindow dialog,TranslationPackCatalog catalog,TranslationContentEditorState state)
    {
        var cfg=state.Snapshot();
        var active=catalog.Resolve(state.PackIds);
        var packs=catalog.Packs.Select(p=>new Item(p)).ToArray();
        var left=new WC.ComboBox{ItemsSource=packs,MinHeight=38};var right=new WC.ComboBox{MinHeight=38};
        Identify(left,"CompareLeft");Identify(right,"CompareRight");
        var pair=new WC.Primitives.UniformGrid{Columns=2,Margin=new(0,0,0,14)};
        foreach(var (text,box) in new[]{("词库 A",left),("词库 B",right)})
        {
            var title=NativeDialogControls.Text(text,14);title.FontWeight=W.FontWeights.SemiBold;title.Margin=new(0,0,0,7);
            W.Automation.AutomationProperties.SetName(box,UiLanguage.Text(text));
            var pane=NativeDialogControls.Column(title,box);pane.Margin=box==left?new(0,0,8,0):new(8,0,0,0);
            pair.Children.Add(pane);
        }
        var search=NativeDialogControls.Input();Identify(search,"CompareQuery");search.Width=240;search.Margin=new(0,0,14,0);
        search.ToolTip=UiLanguage.Text("搜索原文或译文");W.Automation.AutomationProperties.SetName(search,search.ToolTip.ToString());
        var caption=NativeDialogControls.Text("搜索原文或译文",13);caption.VerticalAlignment=W.VerticalAlignment.Center;caption.Margin=new(0,0,10,0);
        var count=NativeDialogControls.Text("",13,false);count.VerticalAlignment=W.VerticalAlignment.Center;count.Margin=new(0);
        var table=ReadOnlyTable("CompareRows",("原文",nameof(GlossaryDifference.Original),1.2),
            ("词库 A",nameof(GlossaryDifference.Left),1),("词库 B",nameof(GlossaryDifference.Right),1),
            ("对比结果",nameof(GlossaryDifference.Kind),.7));
        // Display the localized status independently of the actual text in the two packs.
        var captions=new[]{"不同译法","仅 A","仅 B","重复同译","全部"};
        var filters=NativeDialogControls.Row();
        var buttons=new List<WC.Button>();
        GlossaryDifference[] rows=[];
        int selected=0;
        void Filter()
        {
            string query=search.Text.Trim();
            var shown=rows.Where(r=>(selected==4 || selected==(int)r.Kind) &&
                (query.Length==0 || r.Original.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                 r.Left?.Contains(query,StringComparison.OrdinalIgnoreCase)==true ||
                 r.Right?.Contains(query,StringComparison.OrdinalIgnoreCase)==true)).ToArray();
            table.ItemsSource=shown.Select(r=>new{r.Original,r.Left,r.Right,Highlight=r.Kind==TermDifference.Different,Kind=UiLanguage.Text(captions[(int)r.Kind])}).ToArray();
            count.Text=UiLanguage.Format($"{shown.Length} / {rows.Length} 条");
            for(int i=0;i<buttons.Count;i++)
            {
                int n=i==4 ? rows.Length : rows.Count(r=>(int)r.Kind==i);
                WpfThemeResources.SetButton(buttons[i],UiLanguage.Text(captions[i])+"  "+n,null,i==selected);
            }
        }
        for(int i=0;i<captions.Length;i++)
        {
            int index=i;var button=NativeDialogControls.Button(captions[i],()=>{selected=index;Filter();});
            Identify(button,"CompareGroup"+i);buttons.Add(button);filters.Children.Add(button);
        }
        void ChangePair()
        {
            if(left.SelectedItem is not Item a || right.SelectedItem is not Item b)return;
            rows=GlossaryDifference.Compare(a.Pack,b.Pack);
            selected=rows.Any(r=>r.Kind==TermDifference.Different)?0:4;
            Filter();
        }
        void ChangeLeft()
        {
            if(left.SelectedItem is not Item a)return;
            var alternatives=packs.Where(x=>x.Pack.Id!=a.Pack.Id)
                .OrderByDescending(x=>x.Pack.SourceLanguage==a.Pack.SourceLanguage && x.Pack.TargetLanguage==a.Pack.TargetLanguage)
                .ThenByDescending(x=>active.Contains(x.Pack))
                .ThenByDescending(x=>a.Pack.Terms.Keys.Intersect(x.Pack.Terms.Keys,StringComparer.OrdinalIgnoreCase).Count()).ToArray();
            right.ItemsSource=alternatives;right.SelectedIndex=0;
        }
        left.SelectionChanged+=(_,_)=>ChangeLeft();right.SelectionChanged+=(_,_)=>ChangePair();
        search.TextChanged+=(_,_)=>Filter();
        var language=cfg.SourceLanguage switch {
            SourceLanguageMode.English=>"en",SourceLanguageMode.Japanese=>"ja",
            _=>active.FirstOrDefault(p=>p.SourceLanguage is "en" or "ja")?.SourceLanguage??"ja"
        };
        left.SelectedItem=packs.FirstOrDefault(x=>x.Pack.Id=="menu-labels-"+language+"-zh")??packs[0];
        var lookup=new WC.DockPanel{Margin=new(0,7,0,0)};
        search.Width=double.NaN;
        WC.DockPanel.SetDock(count,WC.Dock.Right);lookup.Children.Add(count);lookup.Children.Add(caption);lookup.Children.Add(search);
        var head=NativeDialogControls.Column(pair,filters,lookup);head.Margin=new(0,0,0,12);
        return TablePage(head,table,Done(dialog,"仅对比词库内容，不会更改选用状态或调用翻译服务。"));
    }
}
