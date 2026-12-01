using System.Runtime.CompilerServices;
using W = System.Windows;
using WC = System.Windows.Controls;
using WI = System.Windows.Input;
using WM = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal static class WpfScrollRouting
{
    private static readonly ConditionalWeakTable<WC.ScrollViewer, ViewerMotion> viewers = new();

    internal static void Initialize()
    {
        // The content presenter receives bubbling wheel input after the actual
        // child (e.g. map zoom), but before ScrollViewer's built-in line jump.
        W.EventManager.RegisterClassHandler(typeof(WC.ScrollContentPresenter), WI.Mouse.MouseWheelEvent,
            new WI.MouseWheelEventHandler((sender, e) =>
            {
                if (((WC.ScrollContentPresenter)sender).TemplatedParent is WC.ScrollViewer viewer)
                    Route(viewer, e);
            }));
        W.EventManager.RegisterClassHandler(typeof(WC.ScrollViewer), WI.Mouse.PreviewMouseWheelEvent,
            new WI.MouseWheelEventHandler((sender, e) =>
            {
                var viewer = (WC.ScrollViewer)sender;
                for (var node = e.OriginalSource as W.DependencyObject; node != null; node = Parent(node))
                {
                    if (node is WC.ScrollContentPresenter) return;
                    if (node is WC.ScrollViewer nearest)
                    {
                        if (nearest == viewer) Route(viewer, e);
                        return;
                    }
                }
            }));
        W.EventManager.RegisterClassHandler(typeof(WC.ItemsControl), W.FrameworkElement.LoadedEvent,
            new W.RoutedEventHandler((sender, _) => ConfigureList((WC.ItemsControl)sender)));
    }

    internal static void ConfigureList(WC.ItemsControl items)
    {
        if (WC.ScrollViewer.GetCanContentScroll(items) && WC.VirtualizingPanel.GetIsVirtualizing(items)
            && WC.VirtualizingPanel.GetScrollUnit(items) == WC.ScrollUnit.Item)
            items.SetCurrentValue(WC.VirtualizingPanel.ScrollUnitProperty, WC.ScrollUnit.Pixel);
    }

    private sealed class ViewerMotion
    {
        private readonly WC.ScrollViewer viewer;
        internal WpfWheelMotion Motion { get; }
        private double? requested;
        internal ViewerMotion(WC.ScrollViewer viewer)
        {
            this.viewer = viewer;
            Motion = new(() => requested ?? viewer.VerticalOffset, () => viewer.ScrollableHeight, Store);
            viewer.Unloaded += (_, _) => Stop();
            viewer.PreviewMouseDown += (_, _) => Stop();
            viewer.PreviewKeyDown += (_, _) => Stop();
            viewer.ScrollChanged += (_, e) =>
            {
                if (e.OriginalSource == viewer && requested is double next && Math.Abs(next - viewer.VerticalOffset) < .01)
                    requested = null;
            };
        }
        private void Store(double offset)
        {
            requested = offset;
            viewer.ScrollToVerticalOffset(offset);
        }
        internal void Stop() { Motion.Stop(); requested = null; }
    }

    private static bool HasSpace(WC.ScrollViewer viewer, int delta) =>
        delta > 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight;

    private static double LineSize(WC.ScrollViewer viewer)
    {
        if (!viewer.CanContentScroll) return 16;
        if (viewer.Template?.FindName("PART_ScrollContentPresenter", viewer) is WC.ScrollContentPresenter presenter
            && WM.VisualTreeHelper.GetChildrenCount(presenter) > 0
            && WM.VisualTreeHelper.GetChild(presenter, 0) is WC.ItemsPresenter host
            && WM.VisualTreeHelper.GetChildrenCount(host) > 0
            && WM.VisualTreeHelper.GetChild(host, 0) is WC.Panel panel
            && WC.ItemsControl.GetItemsOwner(panel) is WC.ItemsControl items)
        {
            if (panel is WC.VirtualizingPanel && WC.VirtualizingPanel.GetScrollUnit(items) == WC.ScrollUnit.Pixel)
            {
                // Only realized containers are touched; preserve one row per
                // system line even in a virtualized list measured in pixels.
                if (items is WC.DataGrid grid && double.IsFinite(grid.RowHeight) && grid.RowHeight > 0)
                    return grid.RowHeight;
                foreach (W.UIElement child in panel.Children)
                    if (child is W.FrameworkElement { ActualHeight: > 0 } row) return row.ActualHeight;
            }
            else if (panel is WC.Primitives.IScrollInfo) return 1;
        }
        return 16;
    }

    internal static void Scroll(WC.ScrollViewer viewer, int delta, double? lineSize = null)
    {
        int lines = W.SystemParameters.WheelScrollLines;
        double notch = lines < 0 ? viewer.ViewportHeight : lines * (lineSize ?? LineSize(viewer));
        viewers.GetValue(viewer, static v => new ViewerMotion(v)).Motion.Wheel(delta, notch);
    }

    private static void Route(WC.ScrollViewer first, WI.MouseWheelEventArgs e)
    {
        for (W.DependencyObject? node = first; node != null; node = Parent(node))
        {
            if (node is not WC.ScrollViewer viewer || !HasSpace(viewer, e.Delta)) continue;
            Scroll(viewer, e.Delta);
            e.Handled = true;
            return;
        }
    }
    private static W.DependencyObject? Parent(W.DependencyObject node) => node is WM.Visual or System.Windows.Media.Media3D.Visual3D
        ? WM.VisualTreeHelper.GetParent(node) : W.LogicalTreeHelper.GetParent(node);

    internal static void BubbleAtBoundary(WC.ScrollViewer outer, WI.MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        for (var node = e.OriginalSource as W.DependencyObject; node != null; node = Parent(node))
        {
            if (node is WC.ScrollViewer viewer && HasSpace(viewer, e.Delta))
            {
                Scroll(viewer, e.Delta); e.Handled = true; return;
            }
            if (node == outer) return;
        }
    }

    internal static void RouteToParent(W.DependencyObject from, WI.MouseWheelEventArgs e)
    {
        for (var node = Parent(from); node != null; node = Parent(node))
        {
            if (node is not WC.ScrollViewer { ScrollableHeight: > 0 } viewer) continue;
            Scroll(viewer, e.Delta); e.Handled = true; return;
        }
    }
}
