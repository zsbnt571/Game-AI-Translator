using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal static class TranslationFrameCommands
{
    // The receipt belongs to the connection, which survives the closed translation session.
    // A rapid off/on cannot let a late restore overwrite the new session.
    private sealed class Restore { internal Task Receipt = Task.CompletedTask; }
    private static readonly ConditionalWeakTable<IGameDataConnection, Restore> restores = new();

    internal static Task PublishRestoreIntentAsync(string folder,string secret,CancellationToken token)
    {
        var command=System.Text.Json.JsonSerializer.Serialize(new {secret,token=Guid.NewGuid().ToString("N")});
        return GodotFileTransport.PublishAsync(Path.Combine(folder,"restore-intent.json"),command,token);
    }

    internal static bool WaitForFrame(JsonObject request) =>
        request["op"]?.GetValue<string>() is "translationPrepare" or "translationEnable" or "translationDisable"
            or "translationApply" or "translationPoll" or "translationCatalog" or "translationLocalizedShells" or "fontPreferences" or "fontState";

    internal static void AcceptDisable(IGameDataConnection connection,Action<System.Text.Json.JsonElement>? accepted=null)
    {
        var state = restores.GetOrCreateValue(connection);
        lock (state)
        {
            if (!state.Receipt.IsCompleted) return;
            var delivery = DeliverDisableAsync(connection,accepted);
            state.Receipt = delivery;
            if (delivery.IsCompleted) delivery.GetAwaiter().GetResult();
            else _ = ObserveAsync(delivery);
        }
    }

    internal static string OffStatus(IGameDataConnection connection) =>
        restores.TryGetValue(connection,out _) ? "已关闭翻译" : "游戏已连接，翻译关闭。可在游玩时开启，无需重启。";

    internal static Task BeforePrepareAsync(IGameDataConnection connection, CancellationToken token)
    {
        if (!restores.TryGetValue(connection, out var state)) return Task.CompletedTask;
        lock (state)
        {
            // A failed transport from an earlier session may have recovered since.
            if(state.Receipt.IsFaulted||state.Receipt.IsCanceled)state.Receipt=DeliverDisableAsync(connection);
            return state.Receipt.WaitAsync(token);
        }
    }

    private static async Task DeliverDisableAsync(IGameDataConnection connection,Action<System.Text.Json.JsonElement>? accepted=null)
    {
        while (connection.Connected)
        {
            try
            {
                var receipt=await connection.RequestAsync(new() { ["op"] = "translationDisable" }).ConfigureAwait(false);
                accepted?.Invoke(receipt);
                return;
            }
            catch (UnrealCulturePendingException)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        throw new IOException("游戏连接已关闭。");
    }

    private static async Task ObserveAsync(Task receipt)
    {
        try { await receipt.ConfigureAwait(false); }
        catch (Exception error) { AppLog.Write("translation-restore", SafeDiagnosticOutput.ExceptionSummary(error)); }
    }
}
