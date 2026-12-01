using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    internal static void AddHoverOverlay(C.Grid viewport, params W.FrameworkElement[] grids)
    {
        var overlay = new HoverOverlay();
        C.Panel.SetZIndex(overlay, int.MaxValue);
        viewport.Children.Add(overlay);
        foreach (var view in grids.OfType<WpfLibraryCanvas>())
            view.AttachOverlay(overlay);
    }

    // Keep ownership of the actual retained visual. A second drawing or VisualBrush
    // would sample the cover again and could expose two versions during the blend.
    private sealed class HoverOverlay : W.FrameworkElement
    {
        internal readonly M.ContainerVisual Layers = new();
        internal HoverOverlay()
        {
            IsHitTestVisible = false;
            Focusable = false;
            ClipToBounds = true;
            AddVisualChild(Layers);
        }
        protected override int VisualChildrenCount => 1;
        protected override M.Visual GetVisualChild(int index) =>
            index == 0 ? Layers : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private sealed partial class WpfLibraryCanvas
    {
        private readonly M.ContainerVisual localRaised = new();
        private HoverOverlay? overlay;
        internal void AttachOverlay(HoverOverlay host)
        {
            if (ReferenceEquals(overlay,host)) return;
            if (overlay == null)
            {
                localRaised.Children.Remove(raisedVisual);
                LayoutUpdated += (_,_) => SyncOverlay();
            }
            else overlay.Layers.Children.Remove(raisedVisual);
            overlay = host;
            raisedVisual.Clip = null;
            host.Layers.Children.Add(raisedVisual);
            SyncOverlay();
        }

        private bool HiddenBefore(W.DependencyObject ancestor)
        {
            for(W.DependencyObject? visual=this;visual!=null && visual!=ancestor;visual=M.VisualTreeHelper.GetParent(visual))
                if(visual is W.UIElement element && element.Visibility!=W.Visibility.Visible)return true;
            return false;
        }

        private void SyncOverlay()
        {
            if (overlay == null || raisedVisual.Children.Count == 0) return;
            if (FindCommonVisualAncestor(overlay) is not W.DependencyObject common || HiddenBefore(common))
            {
                raisedVisual.Opacity = 0;
                return;
            }
            var origin = TranslatePoint(new W.Point(),overlay);
            var offset = new W.Vector(origin.X,origin.Y);
            if (raisedVisual.Offset != offset) raisedVisual.Offset = offset;
            if (raisedVisual.Opacity != 1) raisedVisual.Opacity = 1;
        }
    }
}
