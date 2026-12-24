using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace ScreenshotTranslationUiTester;

// Input is restricted to counts, timings and product-defined codes. Never capture UI strings.
internal enum FluencyPage { Other, Library, Details, Settings, Screenshot, Test, Ai }
internal enum FluencyAction { Idle, Wheel, Scrollbar, CardHover, CardTilt, PageChange, OpenDetails, ReturnToLibrary, WindowResize }
internal readonly record struct FluencyLocation(FluencyPage Page, int SettingsSection = -1)
{
    public override string ToString() => Page == FluencyPage.Settings ? $"Settings/{SettingsSection}" : Page.ToString();
    internal static FluencyLocation From(string page, bool library, int section) => new(page switch {
        "内嵌翻译" => library ? FluencyPage.Library : FluencyPage.Details, "设置" => FluencyPage.Settings,
        "主页" => FluencyPage.Screenshot, "测试区" => FluencyPage.Test, "AI工具" => FluencyPage.Ai, _ => FluencyPage.Other
    }, page == "设置" ? Math.Clamp(section, 0, 10) : -1);
}

internal sealed class FluencySamples
{
    private readonly Action<object> emit;
    private readonly List<int> intervals = new(256);
    private readonly List<int> contextChanges = new(32);
    private long previous, bucket;
    private readonly long origin;
    private double hz;
    private int overOne, overThree, longest, previousContext = -1;

    internal FluencySamples(Action<object> emit, long start, double hz)
    { this.emit = emit; previous = bucket = origin = start; this.hz = hz; }

    internal static double Milliseconds(long delta) => delta * 1000d / Stopwatch.Frequency;
    internal void CloseElapsedSeconds(long now)
    {
        long seconds = (now - bucket) / Stopwatch.Frequency;
        if (seconds < 1) return;
        if (intervals.Count > 0) { Flush(bucket + Stopwatch.Frequency); seconds--; }
        if (seconds > 0)
        {
            // A suspended or blocked UI cannot post anything during the gap. One compact
            // record describes the exact number of whole seconds with zero render callbacks.
            emit(new { type = "noFrames", atMs = Milliseconds(bucket - origin), seconds, fps = 0, refreshHz = hz });
            bucket += seconds * Stopwatch.Frequency;
        }
    }

    internal void SetRate(long now, double rate)
    {
        if (hz == rate) return;
        Flush(now); hz = rate;
    }

    internal void Frame(long now, FluencyLocation page, FluencyAction action)
    {
        long ticks = now - previous;
        if (ticks <= 0) return;
        previous = now;
        CloseElapsedSeconds(now);
        double ms = Milliseconds(ticks);
        int us = (int)Math.Clamp(Math.Round(ms * 1000), 0, int.MaxValue);
        int context = (((int)page.Page * 12 + (page.SettingsSection + 1)) * 16) + (int)action;
        if (context != previousContext)
        {
            contextChanges.Add(intervals.Count); contextChanges.Add((int)page.Page);
            contextChanges.Add(page.SettingsSection); contextChanges.Add((int)action); previousContext = context;
        }
        intervals.Add(us);
        longest = Math.Max(longest, us);
        if (hz > 0 && ms > 1000 / hz) overOne++;
        if (hz > 0 && ms > 3000 / hz) overThree++;

    }

    internal void UiBusy(long started, long ended, FluencyLocation page, FluencyAction action, System.Windows.Threading.DispatcherPriority priority)
    {
        double duration = Milliseconds(ended - started);
        if (hz > 0 && duration > 2000 / hz)
            emit(new { type = "uiBusy", atMs = Milliseconds(started - origin), durationMs = duration, refreshHz = hz,
                page = page.ToString(), action = action.ToString(), priority = priority.ToString() });
    }
    internal void Navigation(long started, long ended, FluencyLocation page, FluencyAction action) =>
        emit(new { type = "navigation", atMs = Milliseconds(ended - origin), page = page.ToString(), action = action.ToString(),
            firstRenderCallbackMs = Milliseconds(ended - started) });

    internal void Reset(long now) { Flush(now); previous = now; }

    internal void Flush(long now)
    {
        double duration = Milliseconds(now - bucket);
        if (intervals.Count > 0)
            emit(new { type = "frames", intervalUs = intervals.ToArray(), contextChanges = contextChanges.ToArray(),
                atMs = Milliseconds(bucket - origin), spanMs = duration, refreshHz = hz, fps = Math.Round(intervals.Count * 1000 / duration, 3), longestUs = longest,
                overOne = hz > 0 ? (int?)overOne : null, overThree = hz > 0 ? (int?)overThree : null });
        intervals.Clear(); contextChanges.Clear(); previousContext = -1;
        overOne = overThree = longest = 0; bucket = now;
    }
}

// JSON encoding and writes happen on one background reader per session.
internal sealed class FluencyLog : IDisposable
{
    internal const int MaxFiles = 5, MaxBytes = 20_000_000;
    private readonly string folder;
    private readonly int limit;
    private readonly Channel<object> channel = Channel.CreateBounded<object>(new BoundedChannelOptions(512) { SingleReader = true });
    private readonly Task writer;
    private FileStream? stream;
    private int lost;
    internal Task Completion => writer;
    internal volatile Exception? Failure;

    internal FluencyLog(string folder, int maxBytes = MaxBytes)
    {
        this.folder = folder; limit = Math.Clamp(maxBytes, 256, MaxBytes);
        AppDataPaths.RejectReparsePoints(folder);
        Directory.CreateDirectory(folder);
        // Surface an inaccessible directory while the user is still enabling recording.
        OpenNext();
        writer = Task.Run(WriteLoop);
    }
    internal void Add(object record) { if (!channel.Writer.TryWrite(record)) Interlocked.Increment(ref lost); }
    internal void Close() => channel.Writer.TryComplete();
    public void Dispose() { Close(); writer.GetAwaiter().GetResult(); }

    private async Task WriteLoop()
    {
        try
        {
            await foreach (object value in channel.Reader.ReadAllAsync())
            {
                byte[] line = JsonSerializer.SerializeToUtf8Bytes(value);
                WriteLine(line);
                int count = Interlocked.Exchange(ref lost, 0);
                if (count > 0) WriteLine(JsonSerializer.SerializeToUtf8Bytes(new { type = "droppedRecords", count }));
                if (!channel.Reader.TryPeek(out _)) stream!.Flush();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { Failure = error; channel.Writer.TryComplete(); }
        finally { stream?.Dispose(); }
    }

    private void WriteLine(byte[] line)
    {
        if (line.Length + 1 > limit) { Interlocked.Increment(ref lost); return; }
        if (stream!.Length + line.Length + 1 > limit) OpenNext();
        stream!.Write(line); stream.WriteByte(10);
    }
    private void OpenNext()
    {
        stream?.Dispose();
        var owned = new DirectoryInfo(folder).EnumerateFiles("fluency-*.jsonl").Where(f =>
            Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name).Split('-').Last(), "N", out _))
            .OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        foreach (var old in owned.Take(Math.Max(0, owned.Count - MaxFiles + 1))) old.Delete();
        string name = $"fluency-{DateTime.UtcNow:yyyyMMddTHHmmssfffffff}-{Guid.NewGuid():N}.jsonl";
        stream = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }
}
