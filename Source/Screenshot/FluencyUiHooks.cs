using System.Diagnostics;
using System.Windows.Threading;
using C = System.Windows.Controls.Primitives;
using I = System.Windows.Input;
using W = System.Windows;

namespace ScreenshotTranslationUiTester;

// Both paths attach only during a recording. No dispatcher work is posted by these hooks.
internal sealed class FluencyUiHooks : IDisposable
{
    private readonly W.FrameworkElement root;
    private readonly Func<FluencyLocation> page;
    private readonly Func<long, FluencyAction> activity;
    private readonly Action<FluencyAction> mark;
    private readonly FluencySamples samples;
    private readonly Stack<(DispatcherOperation Operation, long At, FluencyAction Activity, FluencyLocation Page, bool Nested)> operations = new();
    internal long LastClick { get; private set; }

    internal FluencyUiHooks(W.FrameworkElement root, Func<FluencyLocation> page, Func<long, FluencyAction> activity,
        Action<FluencyAction> mark, FluencySamples samples)
    {
        this.root = root; this.page = page; this.activity = activity; this.mark = mark; this.samples = samples;
        root.PreviewMouseDown += MouseDown;
        root.SizeChanged += SizeChanged;
        root.AddHandler(I.Mouse.PreviewMouseWheelEvent, new I.MouseWheelEventHandler(Wheel), true);
        root.AddHandler(C.ScrollBar.ScrollEvent, new C.ScrollEventHandler(Scroll), true);
        root.Dispatcher.Hooks.OperationStarted += Started;
        root.Dispatcher.Hooks.OperationCompleted += Completed;
    }
    private void MouseDown(object sender, I.MouseButtonEventArgs e) => LastClick = Stopwatch.GetTimestamp();
    private void SizeChanged(object sender, W.SizeChangedEventArgs e) => mark(FluencyAction.WindowResize);
    private void Wheel(object sender, I.MouseWheelEventArgs e) => mark(FluencyAction.Wheel);
    private void Scroll(object sender, C.ScrollEventArgs e)
    { if (e.ScrollEventType == C.ScrollEventType.ThumbTrack) mark(FluencyAction.Scrollbar); }
    private void Started(object? sender, DispatcherHookEventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        // Modal windows can run nested message loops for minutes while the UI is responsive.
        // Attribute work to the individual nested operations, not the whole outer modal wait.
        if (operations.TryPeek(out var parent) && !parent.Nested)
        { operations.Pop(); operations.Push((parent.Operation, parent.At, parent.Activity, parent.Page, true)); }
        operations.Push((e.Operation, now, activity(now), page(), false));
    }
    private void Completed(object? sender, DispatcherHookEventArgs e)
    {
        if (!operations.TryPeek(out var entry) || entry.Operation != e.Operation) return;
        operations.Pop();
        if (entry.Nested) return;
        long ended = Stopwatch.GetTimestamp();
        var current = activity(ended);
        samples.UiBusy(entry.At, ended, entry.Page, current == FluencyAction.Idle ? entry.Activity : current, entry.Operation.Priority);
    }
    public void Dispose()
    {
        root.Dispatcher.Hooks.OperationStarted -= Started;
        root.Dispatcher.Hooks.OperationCompleted -= Completed;
        root.SizeChanged -= SizeChanged; root.PreviewMouseDown -= MouseDown;
        root.RemoveHandler(I.Mouse.PreviewMouseWheelEvent, new I.MouseWheelEventHandler(Wheel));
        root.RemoveHandler(C.ScrollBar.ScrollEvent, new C.ScrollEventHandler(Scroll));
    }
}
