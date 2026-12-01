using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ScreenshotTranslationUiTester;

namespace FusionCoverCapture;

// Called only inside the short-lived capture worker. Some games can paint their
// own window even when the desktop compositor does not supply a frame.
internal static class WindowReviewFrame
{
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out CoverClientArea.Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window,out CoverClientArea.Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window,ref Point point);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr device, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    internal static Reply EncodeClient(CoverTarget target, Bitmap frame, DateTime time, string method, Rectangle? paintedClient = null)
    {
        var client = paintedClient.GetValueOrDefault();
        if (!paintedClient.HasValue && !CoverClientArea.TryGet(target.Window, frame.Size, out client))
            return new("size-changed", "游戏窗口正在调整，请稍后重新截取");
        using var content = frame.Clone(client, PixelFormat.Format32bppRgb);
        using var small = CoverQuality.VisibleThumbnail(content);
        if (!CoverQuality.Analyze(small).Usable)
            return new("blank-frame", "尚未取得有效画面");
        var reply = Program.EncodeOcrFrame(content);
        return CoverWindowIdentity.Matches(target) ? reply with { Quality = method, CapturedUtc = time }
            : new("window-changed", "游戏窗口已退出或改变");
    }

    internal static Reply Paint(CoverTarget target)
    {
        if (!CoverWindowIdentity.Matches(target)) return new("window-changed", "游戏窗口已退出或改变");
        // PrintWindow paints in the owner's DPI context. A per-monitor canvas for
        // a DPI-unaware game can otherwise include a large unpainted right edge.
        var previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(target.Window));
        try
        {
            if (!GetWindowRect(target.Window, out var rect)) return new("no-rect", "无法取得游戏窗口大小");
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (!Program.IsCaptureSizeAllowed(width, height, true)) return new("invalid-size", "游戏窗口尺寸不可用或超过上限");
            var origin = new Point();
            if (!GetClientRect(target.Window, out var client) || !ClientToScreen(target.Window,ref origin))
                return new("no-client", "无法取得游戏窗口大小");
            client.Right+=origin.X; client.Bottom+=origin.Y; client.Left+=origin.X; client.Top+=origin.Y;
            if (!CoverClientArea.TryMap(rect,client,new Size(width,height),out var crop))
                return new("size-changed","游戏窗口正在调整，请稍后重新截取");
            using var pixels = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            var captured = DateTime.UtcNow;
            using (var graphics = Graphics.FromImage(pixels))
            {
                var device = graphics.GetHdc();
                try { if (!PrintWindow(target.Window, device, 2)) return new("print-failed", "窗口未返回游戏画面"); }
                finally { graphics.ReleaseHdc(device); }
            }
            return EncodeClient(target, pixels, captured, "PrintWindow-client", crop);
        }
        finally { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
    }
}
