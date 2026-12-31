using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class TranslationQuota
{
    internal const string Message = "接口额度用完，已暂停";
    private sealed class QuotaReached : Exception { }
    private static readonly object gate = new();
    private static TaskCompletionSource? paused;
    private static bool loaded;
    private static string PauseFile => Path.Combine(AppDataPaths.Root,"translation-quota.pause");
    private static TaskCompletionSource? State()
    {
        // Read once under gate. An explicit Continue is required across normal restarts as well.
        if(!loaded && AppDataPaths.IsInitialized)
        {
            if(File.Exists(PauseFile))paused ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            loaded=true;
        }
        return paused;
    }
    internal static bool IsPaused { get { lock (gate) return State() is not null; } }
    internal static event Action? Paused;

    internal static bool Exhausted(int status, string body)
    {
        if (status == 402) return true;
        if (status is not (400 or 403 or 429)) return false;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind!=JsonValueKind.Object||!json.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object) return false;
            foreach (var key in new[] { "code", "type" })
            {
                if (!error.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String) continue;
                if (field.GetString()?.Trim().ToLowerInvariant() is "insufficient_quota" or "billing_hard_limit_reached" or "insufficient_balance" or "credit_balance_too_low" or "balance_not_enough" or "insufficient_funds") return true;
            }
            if (!error.TryGetProperty("message",out var message) || message.ValueKind!=JsonValueKind.String) return false;
            string detail=message.GetString()??"";
            return new[]{"insufficient balance","insufficient credits","billing hard limit","credit balance is too low","余额不足","额度已用完","账户欠费"}
                .Any(phrase=>detail.Contains(phrase,StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    internal static void CheckResponse(int status, string body)
    {
        if (!Exhausted(status, body)) return;
        bool notify;
        lock (gate)
        {
            notify = State() is null;
            paused ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            if(notify && AppDataPaths.IsInitialized)
            {
                try { Directory.CreateDirectory(AppDataPaths.Root); using var marker=File.Open(PauseFile,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){AppLog.Write("translation-quota","Could not persist the quota pause.",e);}
            }
        }
        if(notify && Paused is { } handlers)
            foreach(Action handler in handlers.GetInvocationList())
                try{handler();}catch(Exception e) when(e is IOException or UnauthorizedAccessException){AppLog.Write("translation-quota","Could not save queue progress during quota pause.",e);}
        throw new QuotaReached();
    }

    internal static bool Resume()
    {
        TaskCompletionSource? previous;
        lock (gate)
        {
            previous=State();
            if(previous is null)return false;
            if(AppDataPaths.IsInitialized && File.Exists(PauseFile))
            {
                try{File.Delete(PauseFile);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){AppLog.Write("translation-quota","Could not clear the saved quota pause.",e);return false;}
            }
            paused=null;
        }
        return previous?.TrySetResult() == true;
    }

    internal static void CheckBeforeSending()
    {
        if (IsPaused) throw new QuotaReached();
    }

    internal static async Task<T> Run<T>(Func<Task<T>> send, CancellationToken token)
    {
        while (true)
        {
            Task? waiting;
            lock (gate) waiting = State()?.Task;
            if (waiting is not null) await waiting.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            try { return await send().ConfigureAwait(false); }
            catch (QuotaReached) { }
        }
    }
}
