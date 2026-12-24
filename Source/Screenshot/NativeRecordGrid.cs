using System.Collections.ObjectModel;
using System.ComponentModel;
using W = System.Windows;
using WC = System.Windows.Controls;
using WD = System.Windows.Data;
namespace ScreenshotTranslationUiTester;

internal sealed class NativeRecordCell : INotifyPropertyChanged
{
    private object? value;
    internal NativeRecordRow Row { get; }
    internal NativeRecordCell(NativeRecordRow row) => Row = row;
    public bool IsHint {get;private set;}
    internal object? Value {get=>value;set=>Set(value,false);}
    internal void SetHint(string text)=>Set(text,true);
    private void Set(object? content,bool hint)
    {
        value=content;
        if(IsHint!=hint){IsHint=hint;PropertyChanged?.Invoke(this,new(nameof(IsHint)));}
        PropertyChanged?.Invoke(this,new(nameof(Text)));
    }
    internal bool Localized;
    public string Text => (Localized||IsHint)?UiLanguage.Text(value?.ToString()??""):value?.ToString()??"";
    internal void RefreshLanguage()=>PropertyChanged?.Invoke(this,new(nameof(Text)));
    public event PropertyChangedEventHandler? PropertyChanged;
}
internal sealed class NativeRecordRow
{
    public NativeRecordCell[] Cells { get; }
    internal object? Tag { get; set; }
    public W.FrameworkElement? Presentation { get; internal set; }
    internal NativeRecordRow(int count) => Cells = Enumerable.Range(0, count).Select(_ => new NativeRecordCell(this)).ToArray();
}
internal sealed class NativeRecordRows(int columns) : ObservableCollection<NativeRecordRow>
{
    internal HashSet<int> LocalizedColumns {get;}=[];
    internal int Add(params object?[] values) { var row = new NativeRecordRow(columns);for(int i=0;i<columns;i++)row.Cells[i].Localized=LocalizedColumns.Contains(i); for (int i = 0; i < Math.Min(columns, values.Length); i++) row.Cells[i].Value = values[i]; base.Add(row); return Count - 1; }
    internal void Replace(IEnumerable<NativeRecordRow> rows)
    {
        // Publish one complete snapshot. A reset avoids thousands of per-row
        // collection notifications and preserves the prior view until ready.
        CheckReentrancy();Items.Clear();foreach(var row in rows)Items.Add(row);
        OnPropertyChanged(new(nameof(Count)));OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
    }
}
// A grid can be loaded while its parent is collapsed. Its scroll template only
// exists later, when rows first become visible or the theme is reapplied.
internal sealed class NativeRecordView : WC.DataGrid
{
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if(Template.FindName("DG_ScrollViewer",this) is not WC.ScrollViewer viewer)return;
        viewer.ApplyTemplate();
        if(viewer.Template?.FindName("PART_ColumnHeadersPresenter",viewer) is WC.Primitives.DataGridColumnHeadersPresenter headers &&
            System.Windows.Media.VisualTreeHelper.GetParent(headers) is WC.Grid layout)
            WC.Grid.SetColumnSpan(headers,Math.Max(1,layout.ColumnDefinitions.Count-WC.Grid.GetColumn(headers)));
    }
}

internal sealed class NativeRecordGrid
{
    internal WC.DataGrid View { get; }
    internal NativeRecordRows Rows { get; }
    internal NativeRecordRow? CurrentRow => View.SelectedItem as NativeRecordRow;
    internal NativeRecordCell? CurrentCell { set => View.SelectedItem = value?.Row; }
    internal IReadOnlyList<NativeRecordRow> SelectedRows => View.SelectedItems.Cast<NativeRecordRow>().ToArray();
    internal event EventHandler? SelectionChanged;
    internal void LocalizeColumns(params int[] columns)
    {
        Rows.LocalizedColumns.UnionWith(columns);
        foreach(var row in Rows)for(int i=0;i<row.Cells.Length;i++){row.Cells[i].Localized=Rows.LocalizedColumns.Contains(i);row.Cells[i].RefreshLanguage();}
    }
    internal static void SetHeaderMinimum(WC.DataGrid grid, WC.DataGridColumn column)
    {
        if (column.Header is not string text || text.Length == 0) return;
        var label = new WC.TextBlock { Text = text, FontFamily = grid.FontFamily, FontSize = grid.FontSize };
        label.Measure(new W.Size(double.PositiveInfinity, double.PositiveInfinity));
        // Before the dialog is attached its grid can still have the system font.
        // Reserve the dialog text size and space for the header padding and sort indicator.
        double scale = Math.Max(1, 14 / grid.FontSize);
        column.MinWidth = Math.Min(360, Math.Ceiling(label.DesiredSize.Width * scale) + 36);
    }
    internal NativeRecordGrid(params (string Label, double Weight)[] columns)
    {
        Rows = new(columns.Length);
        View = new NativeRecordView() { ItemsSource = Rows, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = WC.DataGridSelectionMode.Single, SelectionUnit = WC.DataGridSelectionUnit.FullRow, EnableRowVirtualization = true, EnableColumnVirtualization = true, RowHeight = 42, HeadersVisibility = WC.DataGridHeadersVisibility.Column, GridLinesVisibility = WC.DataGridGridLinesVisibility.Horizontal, RowHeaderWidth = 0, MinHeight = 80 };
        View.SetResourceReference(WC.Control.BackgroundProperty, "Fusion.Secondary"); View.SetResourceReference(WC.Control.ForegroundProperty, "Fusion.Text"); View.SetResourceReference(WC.Control.BorderBrushProperty, "Fusion.Border");
        View.SetResourceReference(WC.DataGrid.HorizontalGridLinesBrushProperty, "Fusion.Border");
        var textStyle = new W.Style(typeof(WC.TextBlock)); textStyle.Setters.Add(new W.Setter(WC.TextBlock.TextTrimmingProperty, W.TextTrimming.CharacterEllipsis)); textStyle.Setters.Add(new W.Setter(W.FrameworkElement.VerticalAlignmentProperty, W.VerticalAlignment.Center)); textStyle.Setters.Add(new W.Setter(W.FrameworkElement.MarginProperty, new W.Thickness(6, 0, 6, 0)));
        for (int i = 0; i < columns.Length; i++)
        {
            var column = new WC.DataGridTextColumn { Binding = new WD.Binding($"Cells[{i}].Text"), Width = new(columns[i].Weight, WC.DataGridLengthUnitType.Star), ElementStyle = textStyle };
            WpfUiLanguage.Property(column, WC.DataGridColumn.HeaderProperty, columns[i].Label);
            SetHeaderMinimum(View, column);
            View.Columns.Add(column);
        }
        View.SetResourceReference(WC.DataGrid.ColumnHeaderStyleProperty, typeof(WC.Primitives.DataGridColumnHeader));
        View.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        void RefreshLanguage(object? sender,EventArgs e)
        {
            foreach(var column in View.Columns)
            {
                WpfUiLanguage.Property(column, WC.DataGridColumn.HeaderProperty);
                SetHeaderMinimum(View, column);
            }
            foreach(var row in Rows)foreach(var cell in row.Cells)if(cell.Localized||cell.IsHint)cell.RefreshLanguage();
        }
        bool listening=false;
        View.Loaded+=(_,_)=>{if(!listening){listening=true;UiLanguage.LanguageChanged+=RefreshLanguage;}RefreshLanguage(null,EventArgs.Empty);};
        View.Unloaded+=(_,_)=>{if(listening){listening=false;UiLanguage.LanguageChanged-=RefreshLanguage;}};
    }
}
