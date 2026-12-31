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
        internal readonly M.ContainerVisual Selections = new();
        internal HoverOverlay()
        {
            IsHitTestVisible = false;
            Focusable = false;
            ClipToBounds = true;
            AddVisualChild(Layers);
            AddVisualChild(Selections);
        }
        protected override int VisualChildrenCount => 2;
        protected override M.Visual GetVisualChild(int index) =>
            index switch { 0 => Layers, 1 => Selections, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
    }

    private sealed partial class WpfLibraryCanvas
    {
        private readonly M.ContainerVisual localRaised = new();
        private readonly M.DrawingVisual selectionVisual = new();
        private HoverOverlay? overlay;
        private bool selectionPainted;

        private Rectangle lastSelection;
        private Color selectionColor;
        internal void UpdateSelectionDrawing()
        {
            var box=grid.selectionBox;
            if(!grid.selecting||box.Width<1||box.Height<1){ClearSelectionDrawing();return;}
            SyncOverlay();
            Color accent=grid.Palette.Accent;
            if(selectionPainted&&box==lastSelection&&accent==selectionColor)return;
            using var draw=selectionVisual.RenderOpen();
            draw.DrawRectangle(Brush(Color.FromArgb(35,accent)),Pen(accent),Rect(box));
            lastSelection=box;selectionColor=accent;selectionPainted=true;
        }
        internal void ClearSelectionDrawing()
        {
            if(!selectionPainted)return;
            using var clear=selectionVisual.RenderOpen();
            selectionPainted=false;
        }
        internal void AttachOverlay(HoverOverlay host)
        {
            if (ReferenceEquals(overlay,host)) return;
            if (overlay == null)
            {
                localRaised.Children.Remove(raisedVisual);
                localRaised.Children.Remove(selectionVisual);
                LayoutUpdated += (_,_) => SyncOverlay();
            }
            else
            {
                overlay.Layers.Children.Remove(raisedVisual);
                overlay.Selections.Children.Remove(selectionVisual);
            }
            overlay = host;
            raisedVisual.Clip = null;
            host.Layers.Children.Add(raisedVisual);
            host.Selections.Children.Add(selectionVisual);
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
            if (overlay == null || (raisedVisual.Children.Count == 0 && !grid.selecting)) return;
            if (FindCommonVisualAncestor(overlay) is not W.DependencyObject common || HiddenBefore(common))
            {
                raisedVisual.Opacity = 0;
                selectionVisual.Opacity = 0;
                return;
            }
            var origin = TranslatePoint(new W.Point(),overlay);
            var offset = new W.Vector(origin.X,origin.Y);
            if (raisedVisual.Offset != offset) raisedVisual.Offset = offset;
            if (raisedVisual.Opacity != 1) raisedVisual.Opacity = 1;
            if (!grid.selecting) return;
            // The pointer is tracked in grid coordinates. Project both axes into
            // the page overlay so layout transforms and DPI changes preserve the corners.
            var projection=TransformToVisual(overlay);
            var x=projection.Transform(new W.Point(1,0));
            var y=projection.Transform(new W.Point(0,1));
            var matrix=new M.Matrix(x.X-origin.X,x.Y-origin.Y,y.X-origin.X,y.Y-origin.Y,origin.X,origin.Y);
            if(selectionVisual.Transform?.Value!=matrix)selectionVisual.Transform=new M.MatrixTransform(matrix);

            if (selectionVisual.Opacity != 1) selectionVisual.Opacity = 1;
        }
    }
}
