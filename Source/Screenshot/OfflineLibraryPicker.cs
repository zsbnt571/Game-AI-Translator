using W = System.Windows;
using WC = System.Windows.Controls;
using WD = System.Windows.Data;
using A = System.Windows.Automation.AutomationProperties;

namespace ScreenshotTranslationUiTester;

internal enum OfflineRoute { Pending, InGame, Export, Live, Unsupported, Missing, Error }

internal sealed record OfflineLibraryItem(RecentGame Record, GameInfo? Game, OfflineRoute Route, string Reason = "")
{
    internal static OfflineRoute Classify(GameInfo game, OfflineTranslationCapability? capability = null)
    {
        bool catalog = (capability ?? OfflineTranslationCapabilities.Inspect(game)).CanRead;
        bool launch = GameCapabilities.EmbeddedTranslation(game);
        if (catalog) return launch ? OfflineRoute.InGame : OfflineRoute.Export;
        return launch ? OfflineRoute.Live : OfflineRoute.Unsupported;
    }

    internal string Label => Route switch
    {
        OfflineRoute.InGame when GalRuntime.Handles(Game?.AdapterId) => "按扫描结果预译",
        OfflineRoute.Export when Game?.NeedsGalComponent==true => "按扫描结果预译",
        OfflineRoute.InGame => "可预译并翻译启动",
        OfflineRoute.Export => "可预译与导出",
        OfflineRoute.Live => "仅游戏内翻译",
        OfflineRoute.Missing => "需重新定位",
        OfflineRoute.Error => "识别失败",
        OfflineRoute.Pending => "正在识别",
        _ => "暂无接入"
    };
}

internal sealed class OfflineLibraryPicker
{
    private readonly NativeRecordGrid grid = new(("游戏", 43), ("引擎", 18), ("译文用法", 17), ("上次任务", 22));
    private readonly WC.TextBox search = NativeDialogControls.Input();
    private readonly WC.ComboBox scope = NativeDialogControls.Choice(["可离线预译", "全部游戏", "可预译与导出", "仅游戏内翻译", "其他游戏", "可预译并翻译启动"]);
    private readonly WC.TextBlock count = NativeDialogControls.Text("");
    private readonly WC.TextBlock resource=NativeDialogControls.Text("",null,false);
    private readonly Func<RecentGame, Task<GameInfo>>? detect;
    private readonly Func<RecentGame,string>? displayName;
    private readonly Dictionary<string, NativeRecordRow> byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> history = new(StringComparer.OrdinalIgnoreCase);
    private int revision;
    private bool filtering;
    internal WC.DockPanel Content { get; } = new();
    internal WC.DataGrid View => grid.View;
    internal OfflineLibraryItem[] Selection => grid.SelectedRows.Select(r => (OfflineLibraryItem)r.Tag!).ToArray();

    internal OfflineLibraryPicker(Func<RecentGame, Task<GameInfo>>? detect, W.UIElement actions, Func<RecentGame,string>? displayName)
    {
        this.detect = detect; this.displayName=displayName;
        grid.View.SelectionMode = WC.DataGridSelectionMode.Extended;
        grid.LocalizeColumns(2);
        A.SetAutomationId(grid.View, "OfflineGameList");
        A.SetAutomationId(scope, "OfflineGameFilter");
        A.SetAutomationId(search, "OfflineGameSearch");
        A.SetName(search, UiLanguage.Text("搜索游戏名称或引擎"));
        A.SetName(scope, UiLanguage.Text("译文用法"));
        var fields = new WC.Grid();
        fields.ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        search.MinWidth=90; scope.MinWidth=140; scope.Margin=new(12,0,0,12);
        search.Margin=new(0,0,0,8);scope.Margin=new(12,0,0,8);
        fields.Children.Add(WpfModificationLayout.Search(search,"搜索游戏名称或引擎"));
        WpfSearchInteraction.EnableFind(Content,search);
        WC.Grid.SetColumn(scope,1);fields.Children.Add(scope);
        var header=NativeDialogControls.Column(fields,actions);
        WC.DockPanel.SetDock(header,WC.Dock.Top);Content.Children.Add(header);
        var footer=new WC.DockPanel{LastChildFill=true,Margin=new(0,5,0,0)};
        count.Margin=new(0,0,16,0);resource.Margin=new(0);
        resource.SetResourceReference(WC.TextBlock.ForegroundProperty,"Fusion.Muted");
        WC.DockPanel.SetDock(count,WC.Dock.Left);footer.Children.Add(count);footer.Children.Add(resource);
        WC.DockPanel.SetDock(footer,WC.Dock.Bottom);Content.Children.Add(footer);Content.Children.Add(grid.View);
        grid.SelectionChanged+=(_,_)=>ShowResource();
        search.TextChanged += (_, _) => Filter();
        scope.SelectionChanged += (_, _) => Filter();
        if (detect is null) scope.SelectedIndex = 1;
    }

    internal async Task Load(RecentGame[] games, RecentGame[] selected, Func<bool> closed)
    {
        int mine = ++revision;
        byId.Clear();
        var rows = games.Select(record =>
        {
            var row = new NativeRecordRow(4);
            row.Tag = new OfflineLibraryItem(record, null, OfflineRoute.Pending);
            string alias=displayName?.Invoke(record)??"";
            row.Cells[0].Value=alias.Length>0 && !alias.Equals(record.Name,StringComparison.OrdinalIgnoreCase) ? record.Name+" · "+alias : record.Name; row.Cells[2].Localized=true;
            row.Cells[2].Value="正在识别";row.Cells[3].Value=history.GetValueOrDefault(record.ExePath,"");
            byId.Add(record.Id,row);return row;
        }).ToArray();
        grid.Rows.Replace(rows);
        if(selected.Length>0) scope.SelectedIndex=1;
        Filter();
        Select(selected);
        if(detect is null) return;
        int checkedRows = 0;
        foreach (var row in rows)
        {
            if (closed() || mine != revision) return;
            var record = ((OfflineLibraryItem)row.Tag!).Record;
            OfflineLibraryItem item;
            try
            {
                var game = await detect(record);
                var capability=OfflineTranslationCapabilities.Inspect(game);
                item = new(record, game, OfflineLibraryItem.Classify(game,capability), capability.Summary);
            }
            catch (Exception ex)
            {
                item = new(record, null, File.Exists(record.ExePath) ? OfflineRoute.Error : OfflineRoute.Missing, SafeDiagnosticOutput.ExceptionSummary(ex));
            }
            if (closed() || mine != revision) return;
            row.Tag=item;row.Cells[1].Value=item.Game is { } selectedGame ? LibraryDisplayText.Engine(selectedGame.Engine) : null;row.Cells[2].Value=item.Label;
            if (++checkedRows % 12 == 0) Filter();
        }
        Filter();
    }

    internal void RefreshCapabilities()
    {
        bool changed=false;
        foreach(var row in byId.Values)
        {
            if(row.Tag is not OfflineLibraryItem {Game: {} game} old || !OfflineTranslationCapabilities.TracksOfflineResource(game))continue;
            var capability=OfflineTranslationCapabilities.Inspect(game);
            var current=old with {Route=OfflineLibraryItem.Classify(game,capability),Reason=capability.Summary};
            if(current==old)continue;
            row.Tag=current;row.Cells[2].Value=current.Label;changed=true;
        }
        if(changed){Filter();ShowResource();}
    }

    internal void Select(RecentGame[] selected)
    {
        if (selected.Length == 0) return;
        scope.SelectedIndex=1;search.Clear();grid.View.SelectedItems.Clear();
        foreach(var record in selected)
            if(byId.TryGetValue(record.Id,out var row)) grid.View.SelectedItems.Add(row);
        if(grid.CurrentRow is {} first) grid.View.ScrollIntoView(first);
    }

    private void ShowResource()
    {
        var selected=Selection;
        resource.Text=selected.Length==1?selected[0].Reason:"";
        resource.ToolTip=resource.Text;
    }

    private void Filter()
    {
        if(filtering) return;
        filtering=true;
        try
        {
            // Refresh resets the current item on some WPF views. Keep visible multi-selections.
            var selected=grid.SelectedRows.ToArray();
            string query=search.Text.Trim();int filter=scope.SelectedIndex;
            bool Visible(object value)
            {
                if(value is not NativeRecordRow { Tag: OfflineLibraryItem item } row) return false;
                bool inScope=filter switch {0=>item.Route is OfflineRoute.InGame or OfflineRoute.Export,5=>item.Route==OfflineRoute.InGame,2=>item.Route==OfflineRoute.Export,3=>item.Route==OfflineRoute.Live,
                    4=>item.Route is OfflineRoute.Unsupported or OfflineRoute.Missing or OfflineRoute.Error,_=>true};
                return inScope && (query.Length==0 || row.Cells[0].Text.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                    (item.Game?.Engine.Contains(query,StringComparison.OrdinalIgnoreCase)??false) || item.Record.ExePath.Contains(query,StringComparison.OrdinalIgnoreCase));
            }
            var view=WD.CollectionViewSource.GetDefaultView(grid.Rows);
            view.Filter=Visible;
            foreach(var row in selected)
                if(view.Contains(row) && !grid.View.SelectedItems.Contains(row)) grid.View.SelectedItems.Add(row);
            int pending=byId.Values.Count(r=>((OfflineLibraryItem)r.Tag!).Route==OfflineRoute.Pending);
            count.Text=$"{grid.View.Items.Count} / {byId.Count} "+UiLanguage.Text("款游戏")+
                (pending>0 && detect is not null?$" · {UiLanguage.Text("正在识别")} {pending}":"");
        }
        finally{filtering=false;ShowResource();}
    }

    internal void SetHistory(CatalogJob182[] jobs)
    {
        history.Clear();
        foreach(var job in jobs.OrderBy(j=>j.Updated))
        {
            string state=UiLanguage.Text(NativeCatalogJobs182.State(job.State));
            string value=job.Kind==CatalogJobKind182.Read ? UiLanguage.Text("仅读取") : UiLanguage.Text("预译");
            if(job.Kind==CatalogJobKind182.Read && job.Eligible is {} eligible) value+=$" · {UiLanguage.Text("可预译")} {eligible:N0}";
            else if(!job.ReviewingNames && job.Total>0) value+=$" · {job.Ready:N0} / {job.Total:N0}";
            history[job.Game.ExePath]=value+" · "+state;
        }
        foreach(var row in byId.Values)
        {
            string value=history.GetValueOrDefault(((OfflineLibraryItem)row.Tag!).Record.ExePath,"");
            if (!Equals(row.Cells[3].Value, value)) row.Cells[3].Value=value;
        }
    }
}
