using System.Net;

namespace ScreenshotTranslationUiTester;

// One local inference server may have several profiles, paths and games. Keep
// speculative work out of its HTTP queue. A single current line may pass an
// already running background call, without cancelling or resending that call.
internal static class LocalModelTraffic
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, Server> Servers = new(StringComparer.Ordinal);
    private sealed class Server
    {
        internal readonly LinkedList<Slot> Waiting = new();
        internal Slot? Interactive, Bulk;
    }

    private static string? Endpoint(ApiSettings settings)
    {
        if (FreeTranslationProfiles.IsFree(settings.TranslationProviderKind) ||
            !Uri.TryCreate(settings.ApiUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https")) return null;
        if (uri.IsLoopback) return "loopback:" + uri.Port;
        // No DNS queries. A cloud service routed through a normal system proxy
        // retains its own endpoint and concurrency settings.
        if (!IPAddress.TryParse(uri.Host, out var ip)) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return "loopback:" + uri.Port;
        byte[] b = ip.GetAddressBytes();
        bool local = b.Length == 4
            ? b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168
            : (b[0] & 0xfe) == 0xfc;
        return local ? ip + ":" + uri.Port : null;
    }

    internal static bool Local(ApiSettings settings) => Endpoint(settings) != null;

    private sealed class Slot(string endpoint, Server server, FreeServiceTraffic.Lane priority) : IDisposable
    {
        internal readonly FreeServiceTraffic.Lane Lane = priority;
        internal readonly ScriptReplyTurn? Turn = priority == FreeServiceTraffic.Lane.Current
            ? FreeServiceTraffic.CurrentTurn : null;
        internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LinkedListNode<Slot>? Node;
        internal long Started;

        public void Dispose()
        {
            lock (Sync)
            {
                if (Node != null) { server.Waiting.Remove(Node); Node = null; }
                else if (server.Interactive == this) server.Interactive = null;
                else if (server.Bulk == this) server.Bulk = null;
                else return;
                Dispatch(server);
                if (server.Interactive == null && server.Bulk == null && server.Waiting.Count == 0)
                    Servers.Remove(endpoint);
            }
        }
    }

    private static void Dispatch(Server server)
    {
        if (server.Waiting.First is not { Value: var slot }) return;
        if (server.Interactive is { } prior)
        {
            // The old draw already returned the original. Its in-flight call
            // still fills history, using the existing bulk allowance. Never
            // create a third slot, cancel an old call or bypass the queue.
            if (server.Bulk != null || prior.Turn?.CanYieldTo(slot.Turn) != true) return;
            server.Bulk = prior;
            server.Interactive = null;
        }
        if (slot.Lane == FreeServiceTraffic.Lane.Current) server.Interactive = slot;
        else if (server.Bulk == null) server.Bulk = slot;
        else return;
        server.Waiting.RemoveFirst();
        slot.Node = null;
        slot.Started = Environment.TickCount64;
        slot.Ready.TrySetResult();
    }

    internal static async ValueTask<IDisposable?> Enter(ApiSettings settings, FreeServiceTraffic.Lane lane, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (settings.RequestKind == TranslationRequestKind.PlainOrScreenshot || Endpoint(settings) is not { } key) return null;
        Slot slot;
        lock (Sync)
        {
            if (!Servers.TryGetValue(key, out var server)) Servers[key] = server = new();
            slot = new Slot(key, server, lane);
            // FIFO within each lane. A visible request never waits behind
            // speculative batches that haven't been sent yet.
            var at = server.Waiting.Last;
            while (at != null && at.Value.Lane > lane) at = at.Previous;
            slot.Node = at == null ? server.Waiting.AddFirst(slot) : server.Waiting.AddAfter(at, slot);
            Dispatch(server);
        }
        try
        {
            await slot.Ready.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return slot;
        }
        catch { slot.Dispose(); throw; }
    }

    internal readonly record struct Activity(int Active, int Waiting, int OldestSeconds);
    internal static Activity Observe(ApiSettings settings)
    {
        if (Endpoint(settings) is not { } key) return default;
        lock (Sync)
        {
            if (!Servers.TryGetValue(key, out var server)) return default;
            long now = Environment.TickCount64;
            long first = Math.Min(server.Interactive?.Started ?? now, server.Bulk?.Started ?? now);
            return new((server.Interactive == null ? 0 : 1) + (server.Bulk == null ? 0 : 1),
                server.Waiting.Count, (int)Math.Min(int.MaxValue, Math.Max(0, now - first) / 1000));
        }
    }
}
