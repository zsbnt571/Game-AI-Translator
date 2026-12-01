using WC = System.Windows.Controls;
using WI = System.Windows.Input;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private sealed partial class NativeRpgController
    {
        private readonly System.Windows.Threading.DispatcherTimer _dataSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
        private WI.Key? _dataSearchJump;
        private bool _settingSearch;

        private string DataRequestSignature() => $"{_dataEpoch}|{_dataRevision}|{ActiveDataScope}|{_dataSearch.Text}|{_dataLimit}|{_dataSelectedMapId}|{_dataMapFollowCurrent}";

        private void SetDataSearchQuery(string query)
        {
            _dataSearchTimer.Stop();
            _dataSearchJump = null;
            _settingSearch = true;
            try { _dataSearch.Text = query; }
            finally { _settingSearch = false; }
        }

        private void ConfigureDataSearch()
        {
            var input = (WC.TextBox)_dataSearch.View;
            WpfSearchInteraction.EnableFind(View, input);
            _dataSearch.TextChanged += (_, _) =>
            {
                if (_settingSearch || _dataRestoringView) return;
                _dataSearchTimer.Stop();
                _dataSearchJump = null;
                _dataRevision++;
                _dataLimit = 160;
                _dataTotal = 0;
                _dataSelecting = true;
                try { _dataGrid.Rows.Clear(); }
                finally { _dataSelecting = false; }
                ResetDataDetails();
                _dataPage.Text = "";
                if (input.IsVisible) _dataSearchTimer.Start();
            };
            _dataSearchTimer.Tick += async (_, _) =>
            {
                _dataSearchTimer.Stop();
                if (input.IsVisible) await RefreshGameDataAsync(preferCached:true);
            };
            input.PreviewKeyDown += async (_, e) =>
            {
                if (e.Key is not (WI.Key.Enter or WI.Key.Down) || WI.Keyboard.Modifiers != WI.ModifierKeys.None) return;
                e.Handled = true;
                _dataSearchTimer.Stop();
                _dataSearchJump = e.Key;
                if (_dataAppliedSignature == DataRequestSignature()) FinishSearchNavigation();
                else await RefreshGameDataAsync(preferCached:true);
            };
            _dataGrid.Grid.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == WI.Key.Enter && WI.Keyboard.Modifiers == WI.ModifierKeys.None && FocusDataValue()) e.Handled = true;
            };
            _dataGrid.Grid.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton != WI.MouseButton.Left || e.OriginalSource is not System.Windows.DependencyObject target) return;
                if (WC.ItemsControl.ContainerFromElement(_dataGrid.Grid, target) is WC.DataGridRow row
                    && Equals(row.Item, _dataGrid.Grid.SelectedItem) && _dataGrid.Grid.CurrentColumn != _dataGrid.Grid.Columns[2]
                    && FocusDataValue()) e.Handled = true;
            };
        }

        private bool FocusDataValue()
        {
            if (_dataValue.View.IsVisible && _dataValue.Enabled && _dataSelected?.GetProperty("type").GetString()=="number")
            {
                _dataValue.FocusEditor();
                return true;
            }
            return false;
        }

        private void FinishSearchNavigation()
        {
            var key = _dataSearchJump;
            _dataSearchJump = null;
            if (key is null || !_dataSearch.ContainsFocus || _dataGrid.Rows.Count==0) return;
            if (key == WI.Key.Enter && _dataGrid.Rows.Count==1 && FocusDataValue()) return;
            var grid = _dataGrid.Grid;
            var selected = grid.SelectedItem ?? _dataGrid.Rows[0];
            grid.CurrentCell = new WC.DataGridCellInfo(selected, grid.Columns[0]);
            grid.ScrollIntoView(selected, grid.Columns[0]);
            grid.UpdateLayout();
            System.Windows.DependencyObject? node = grid.Columns[0].GetCellContent(selected);
            while (node is not null && node is not WC.DataGridCell)
                node = System.Windows.Media.VisualTreeHelper.GetParent(node);
            if (node is not WC.DataGridCell cell || !cell.Focus()) grid.Focus();
        }
    }
}
