using System.Diagnostics;
using WM = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

// Each wheel notch contributes its own 150 ms displacement. A second notch adds
// to the first one without changing its velocity or pushing its arrival time back.
internal sealed class WpfWheelMotion(Func<double> position, Func<double> limit, Action<double> set)
{
    internal const double DurationMilliseconds = 150;
    internal static bool Enabled { get; set; } = true;
    private readonly List<(double Distance, long Start)> strokes = new();
    private double origin, target;
    private bool subscribed;
    private double? preciseOffset;

    internal void Wheel(int delta, double notch, long timestamp)
    {
        if (delta == 0 || notch == 0) return;
        double distance = -delta / 120d * notch;
        double maximum = Math.Max(0, limit());
        if (!Enabled || delta % 120 != 0)
        {
            double actual = position();
            double from = preciseOffset is double prior && Math.Abs(actual - prior) <= .500001 ? prior : actual;
            Stop();
            double nextOffset = Math.Clamp(from + distance, 0, maximum);
            set(nextOffset);
            preciseOffset = nextOffset;
            return;
        }
        preciseOffset = null;
        if (strokes.Count == 0) origin = target = position();
        double next = Math.Clamp(target + distance, 0, maximum);
        if (next == target) return;
        strokes.Add((next - target, timestamp));
        target = next;
        if (subscribed) return;
        subscribed = true;
        WM.CompositionTarget.Rendering += OnFrame;
    }

    internal void Wheel(int delta, double notch) => Wheel(delta, notch, Stopwatch.GetTimestamp());
    private void OnFrame(object? sender, EventArgs e) => Advance(Stopwatch.GetTimestamp());
    internal void Advance(long timestamp)
    {
        if (!subscribed) return;
        double offset = origin;
        for (int i = strokes.Count - 1; i >= 0; i--)
        {
            var stroke = strokes[i];
            double t = Math.Clamp(Stopwatch.GetElapsedTime(stroke.Start, timestamp).TotalMilliseconds / DurationMilliseconds, 0, 1);
            double remaining = 1 - t;
            offset += stroke.Distance * (1 - remaining * remaining * remaining);
            if (t < 1) continue;
            origin += stroke.Distance;
            strokes.RemoveAt(i);
        }
        bool done = strokes.Count == 0 || !Enabled;
        set(Math.Clamp(done ? target : offset, 0, Math.Max(0, limit())));
        if (done) Stop();
    }
    internal void Stop()
    {
        if (subscribed) WM.CompositionTarget.Rendering -= OnFrame;
        subscribed = false;
        preciseOffset = null;
        strokes.Clear();
    }
}
