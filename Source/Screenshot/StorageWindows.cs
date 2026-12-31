using W=System.Windows;
using C=System.Windows.Controls;
using A=System.Windows.Automation.AutomationProperties;
using static ScreenshotTranslationUiTester.NativeDialogControls;
using static ScreenshotTranslationUiTester.FusionGameFolders;

namespace ScreenshotTranslationUiTester;

internal enum StorageCommand { None, Open, Relocate, LocateMany, Restore, Stage, Purge, Cache, Compress, Refresh }

internal sealed class StorageManagerWindow : NativeDialogWindow
{
    private static readonly string[] Filters=["全部游戏资料","找不到游戏程序","已移除的卡片","无关联的历史资料","缓存与临时文件","回收站"];
    private readonly C.ListBox list=new(){SelectionMode=C.SelectionMode.Extended,Margin=new(0,4,0,6)};
    private readonly C.TextBlock total=Text("",localize:false),selection=Text("",localize:false);
    private readonly C.ComboBox filter=Choice(Filters),sort=Choice(["占用空间","游戏名称","游戏编号"]);
    private readonly C.TextBox search=Input();
    private readonly StorageRow[] rows;
    private readonly C.Button open,restore,relocate,many,stage,purge,cache,compress;
    internal StorageRow[] Chosen {get;private set;}=[];
    internal int Section=>filter.SelectedIndex;
    internal StorageCommand Command {get;private set;}
    private static string T(string text)=>UiLanguage.Text(text);
    internal StorageManagerWindow(StorageRow[] data,int start=0):base("存储管理",970,680)
    {
        rows=data;
        filter.SelectedIndex=start;
        MinWidth=Math.Min(640,W.SystemParameters.WorkArea.Width);
        A.SetAutomationId(filter,"StorageSections");A.SetAutomationId(list,"StorageRows");
        A.SetAutomationId(search,"StorageSearch");A.SetAutomationId(sort,"StorageSort");
        C.Button Do(string title,StorageCommand command)
        {
            var b=Button(title,()=>{Command=command;Finish(System.Windows.Forms.DialogResult.OK);});
            A.SetAutomationId(b,"Storage"+command);return b;
        }
        open=Do("打开文件夹",StorageCommand.Open);
        restore=Do("恢复所选",StorageCommand.Restore);
        relocate=Do("重新定位",StorageCommand.Relocate);
        many=Do("批量重新定位",StorageCommand.LocateMany);
        stage=Do("删除游戏资料",StorageCommand.Stage);
        purge=Do("永久删除所选资料",StorageCommand.Purge);
        cache=Do("清理封面缓存",StorageCommand.Cache);
        compress=Do("压缩本地缓存",StorageCommand.Compress);
        var toolbar=Row(open,restore,relocate,many,stage,purge,cache,compress,Do("刷新",StorageCommand.Refresh),ResultButton("关闭",System.Windows.Forms.DialogResult.Cancel));
        var head=new C.Grid();
        foreach(var width in new[]{2.6,1.9,3.0})head.ColumnDefinitions.Add(new(){Width=new(width,W.GridUnitType.Star)});
        void Field(int col,string name,W.FrameworkElement el)
        {
            var wrap=Column(Text(name),el);wrap.Margin=new(0,0,col==2?0:12,0);C.Grid.SetColumn(wrap,col);head.Children.Add(wrap);
        }
        Field(0,"分类",filter);Field(1,"排序",sort);Field(2,"搜索",search);
        var body=new C.DockPanel();
        var top=Column(head,total);C.DockPanel.SetDock(top,C.Dock.Top);body.Children.Add(top);
        C.DockPanel.SetDock(selection,C.Dock.Bottom);body.Children.Add(selection);body.Children.Add(list);
        Content=Layout(body,toolbar,false);
        list.SelectionChanged+=(_,_)=>UpdateActions();
        search.TextChanged+=(_,_)=>RefreshList();
        filter.SelectionChanged+=(_,_)=>RefreshList();sort.SelectionChanged+=(_,_)=>RefreshList();
        RefreshList();
    }

    private void RefreshList()
    {
        list.Items.Clear();
        var query=search.Text.Trim();
        var records=rows.Where(r=>(Section switch{
            0=>r.Game!=null,5=>r.Section is 2 or 5,_=>r.Section==Section})&&
            (query.Length==0||($"{r.Label} {r.Game?.Name} {r.Location}").Contains(query,StringComparison.OrdinalIgnoreCase)));
        var entries=(sort.SelectedIndex switch{
            1=>records.OrderBy(r=>r.Game?.Name??r.Label),
            2=>records.OrderBy(r=>r.Game==null?"~":FolderNumber(r.Label)),
            _=>records.OrderByDescending(r=>r.Bytes)}).ToArray();
        foreach(var item in entries)
        {
            var grid=new C.Grid{Margin=new(8,5,8,5)};
            grid.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star)});
            grid.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto,MaxWidth=200});
            var title=new C.TextBlock{Text=item.Label,FontWeight=W.FontWeights.SemiBold,TextTrimming=W.TextTrimming.CharacterEllipsis};
            var path=new C.TextBlock{Text=item.Location,Opacity=.72,FontSize=12,TextTrimming=W.TextTrimming.CharacterEllipsis,Margin=new(0,3,8,0)};
            var sub=item.Section==0?"":T(Filters[item.Section]);
            if(item.Section==5&&item.Removed?.Plan is {} plan)sub=T("已选择")+" · "+PartNames(plan.Parts);
            if(item.Blocked!=0&&item.Game!=null)sub+=" · "+T("受保护");
            var right=new C.TextBlock{Text=Amount(item.Bytes)+"\n"+sub,TextAlignment=W.TextAlignment.Right,TextTrimming=W.TextTrimming.CharacterEllipsis};
            C.Grid.SetColumn(right,1);
            grid.Children.Add(Column(title,path));grid.Children.Add(right);
            var row=new C.ListBoxItem{Content=grid,Tag=item,HorizontalContentAlignment=W.HorizontalAlignment.Stretch,ToolTip=item.Home+"\n"+item.Location+"\n"+sub};
            A.SetName(row,item.Label);list.Items.Add(row);
        }
        string hint=Section switch{
            1=>"路径可能已变更或磁盘未连接。不会自动清理。",
            3=>"归属不明的资料仅供查看。",
            4=>"只清理可重新下载的封面缓存。",
            5=>"确认永久删除前可恢复全部资料。",_=>"按住 Ctrl 或 Shift 可多选。"};
        total.Text=entries.Length+"   ·   "+Amount(entries.Sum(e=>e.Bytes))+"     "+T(hint);
        UpdateActions();
    }

    private void UpdateActions()
    {
        Chosen=list.SelectedItems.Cast<C.ListBoxItem>().Select(i=>(StorageRow)i.Tag).ToArray();
        bool any=Chosen.Length!=0,one=Chosen.Length==1;
        void Set(C.Button b,bool show,bool enable=true){b.Visibility=show?W.Visibility.Visible:W.Visibility.Collapsed;b.IsEnabled=enable;}
        Set(open,true,one);
        Set(restore,Section is 0 or 2 or 3 or 5,any&&Chosen.All(r=>r.Game!=null&&r.Section is 2 or 3 or 5));
        Set(relocate,Section is 0 or 1,one&&Chosen[0].Section is 0 or 1);
        Set(many,Section is 0 or 1);
        Set(stage,Section is 0 or 1 or 2 or 5,any&&Chosen.All(r=>r.Game!=null&&r.Section is 0 or 1 or 2&&r.Blocked!=DataPart.All));
        Set(purge,Section==5,any&&Chosen.All(r=>r.Removed?.Plan!=null));
        Set(cache,Section==4);Set(compress,Section==4);
        selection.Text=any?T("已选择")+" "+Chosen.Length+"   ·   "+Amount(Chosen.Sum(r=>r.Removed?.Plan?.Bytes??r.Bytes))+
            (Chosen.Any(r=>r.Game!=null&&r.Blocked!=0)?"    "+T("共享译文、关联设置或无法核实的文件已受保护。"):""):"";
    }
}

internal sealed class StoragePlanWindow:NativeDialogWindow
{
    internal DataPart Selected {get;private set;}
    internal StoragePlanWindow(StorageRow[] rows):base("删除游戏资料",680,615)
    {
        var names=Text(string.Join("\n",rows.Select(r=>r.Label)),localize:false);
        var body=Column(Text("仅移入回收站，不会删除游戏本体或游戏存档。"),names);
        var hint=Text("",localize:false);
        var choices=new Dictionary<DataPart,C.CheckBox>();
        var cancel=ResultButton("取消",System.Windows.Forms.DialogResult.Cancel);
        var queue=ResultButton("移入回收站",System.Windows.Forms.DialogResult.OK);
        queue.IsEnabled=false;A.SetAutomationId(queue,"StageSelection");cancel.IsDefault=true;
        var blocked=rows.Aggregate(DataPart.None,(v,row)=>v|row.Blocked);
        if(blocked!=0)body.Children.Add(Text("共享译文、关联设置或无法核实的文件已受保护。"));
        foreach(var part in Groups)
        {
            long size=rows.Sum(r=>r.Contents.Size(part));
            bool allowed=(part&blocked)==0;
            var box=new C.CheckBox{Content=PartName(part)+"    "+Amount(size)+(allowed?"":"   ·   "+UiLanguage.Text("受保护")),
                IsChecked=false,IsEnabled=allowed&&part!=DataPart.Card,Margin=new(0,5,0,9)};
            A.SetAutomationId(box,"Part"+part);choices.Add(part,box);body.Children.Add(box);
            box.Click+=(_,_)=>{
                var card=choices[DataPart.Card];
                card.IsEnabled=blocked==0&&choices.All(p=>p.Key==DataPart.Card||p.Value.IsChecked==true);
                if(!card.IsEnabled)card.IsChecked=false;
                Selected=choices.Where(p=>p.Value.IsChecked==true).Aggregate(DataPart.None,(v,b)=>v|b.Key);
                queue.IsEnabled=Selected!=0&&rows.Any(r=>r.Contents.Roots.Any(n=>(Classify(n)&Selected)!=0));
                hint.Text=UiLanguage.Text("预计释放空间")+"    "+Amount(rows.Sum(r=>r.Contents.Size(Selected)));
            };
        }
        body.Children.Add(Text("如需永久停用编号，请先逐项勾选前五项，再选卡片资料。"));
        body.Children.Add(hint);
        Content=Layout(body,Row(cancel,queue));
    }
}

internal sealed class StoragePurgeWindow:NativeDialogWindow
{
    internal StoragePurgeWindow(StorageRow[] rows):base("永久删除所选资料",680,480)
    {
        var cancel=ResultButton("取消",System.Windows.Forms.DialogResult.Cancel);
        var confirm=DestructiveButton("永久删除所选资料",System.Windows.Forms.DialogResult.Yes,cancel);
        var body=Column(Text("此操作无法撤销。游戏本体、原存档和未勾选的资料将保留。",16));
        foreach(var row in rows)
        {
            var p=row.Removed!.Plan!;
            body.Children.Add(Text(row.Label+"    "+Amount(p.Bytes)+"\n"+PartNames(p.Parts),localize:false));
        }
        body.Children.Add(Text(UiLanguage.Text("预计释放空间")+"    "+Amount(rows.Sum(r=>r.Removed!.Plan!.Bytes)),localize:false));
        var agree=new C.CheckBox{Content=UiLanguage.Text("我已核对游戏编号和所选资料"),Margin=new(0,8,0,8)};
        A.SetAutomationId(agree,"PurgeReviewed");confirm.IsEnabled=false;agree.Click+=(_,_)=>confirm.IsEnabled=agree.IsChecked==true;body.Children.Add(agree);
        Content=Layout(body,Row(cancel,confirm));
    }
}
