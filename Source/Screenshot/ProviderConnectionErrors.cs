namespace ScreenshotTranslationUiTester;

internal static class ProviderConnectionErrors
{
    internal static string ClassifyException(Exception ex)
    {
        var message = ex.Message;
        if (message.Contains("401") || message.Contains("403")) return "Authentication failed：请检查 API Key。";
        if (message.Contains("404") || message.Contains("model", StringComparison.OrdinalIgnoreCase)) return "Model not found：请检查模型名称和 API 地址。";
        if (ex is TranslationTimeoutException or OperationCanceledException) return "Timeout：Provider 未在限制时间内完成。";
        return "Connection failed：" + message;
    }
}
