using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using D = System.Windows.Threading;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    internal void RefreshPointerPosition() => wpfCanvas?.SchedulePointerCheck();

    private sealed partial class WpfLibraryCanvas
    {
        private W.Window? pointerWindow;
        private D.DispatcherOperation? pointerCheck;
        private Func<Point?>? pointerPosition;

        private void AttachPointerWindow()
        {
            DetachPointerWindow();
            pointerWindow = W.Window.GetWindow(this);
            if (pointerWindow is null) return;
            pointerPosition = ReadWindowPointer;
            pointerWindow.Activated += OnPointerWindowActivated;
            pointerWindow.Deactivated += OnPointerWindowDeactivated;
            pointerWindow.AddHandler(C.ScrollViewer.ScrollChangedEvent, new C.ScrollChangedEventHandler(OnAncestorScroll), true);
            pointerWindow.AddHandler(I.Mouse.GotMouseCaptureEvent, new I.MouseEventHandler(OnCaptureChanged), true);
            pointerWindow.AddHandler(I.Mouse.LostMouseCaptureEvent, new I.MouseEventHandler(OnCaptureChanged), true);
            SchedulePointerCheck();
        }

        private void DetachPointerWindow()
        {
            pointerCheck?.Abort();
            pointerCheck = null;
            pointerPosition = null;
            if (pointerWindow is null) return;
            pointerWindow.Activated -= OnPointerWindowActivated;
            pointerWindow.Deactivated -= OnPointerWindowDeactivated;
            pointerWindow.RemoveHandler(C.ScrollViewer.ScrollChangedEvent, new C.ScrollChangedEventHandler(OnAncestorScroll));
            pointerWindow.RemoveHandler(I.Mouse.GotMouseCaptureEvent, new I.MouseEventHandler(OnCaptureChanged));
            pointerWindow.RemoveHandler(I.Mouse.LostMouseCaptureEvent, new I.MouseEventHandler(OnCaptureChanged));
            pointerWindow = null;
        }

        private void OnPointerWindowActivated(object? sender, EventArgs e) => SchedulePointerCheck();
        private void OnPointerWindowDeactivated(object? sender, EventArgs e) => ApplyPointerPosition(null);
        private void OnAncestorScroll(object sender, C.ScrollChangedEventArgs e)
        {
            if (e.OriginalSource is C.ScrollViewer scroll && scroll.IsAncestorOf(this)) SchedulePointerCheck();
        }

        private void OnCaptureChanged(object sender, I.MouseEventArgs e)
        {
            if (I.Mouse.Captured is not null && I.Mouse.Captured != this) ApplyPointerPosition(null);
            SchedulePointerCheck();
        }

        // A stationary mouse gets no MouseMove when scrolling changes the card underneath it.
        // Coalesce layout changes, then hit-test the actual window once after layout.
        internal void SchedulePointerCheck()
        {
            if (pointerPosition is null || pointerCheck is not null) return;
            pointerCheck = Dispatcher.BeginInvoke(D.DispatcherPriority.Loaded, new Action(() =>
            {
                pointerCheck = null;
                ApplyPointerPosition(pointerPosition?.Invoke());
            }));
        }

        private Point? ReadWindowPointer()
        {
            var window = pointerWindow;
            if (window?.IsActive != true || !IsVisible || I.Mouse.Captured is { } capture && capture != this ||
                I.Mouse.DirectlyOver is W.Media.Visual visual && W.PresentationSource.FromVisual(visual) != W.PresentationSource.FromVisual(this))
                return null;
            var mouse = I.Mouse.GetPosition(window);
            return window.InputHitTest(mouse) == this ? Point(window.TranslatePoint(mouse, this)) : null;
        }

        internal void ApplyPointerPosition(Point? point)
        {
            if (point is not { } p || grid.scrollDragging || grid.selecting || grid.ScrollTrack.Contains(p))
            {
                if (grid.hover >= 0) grid.SyncPointerHover(-1, System.Drawing.Point.Empty);
                if (grid.scrollHover && (point is null || !grid.ScrollTrack.Contains(point.Value)))
                {
                    grid.scrollHover=false;
                    grid.Invalidate();
                }
                return;
            }
            grid.SyncPointerHover(grid.Hit(p), p);
        }
    }
}
