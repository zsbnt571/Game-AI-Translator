namespace ScreenshotTranslationUiTester;

internal sealed record ScreenTraceRow(string Source, string Status, string Failure)
{
    internal static string Stage(bool languageAllowed, bool enabledProvider, string? requestStage, bool readOnly,
        bool ready, string? failure, bool receipt, bool stillOriginal, bool providerPaused)
    {
        if (!languageAllowed) return "按所选源语言保留原文";
        if (ready && stillOriginal) return "已有译文 · 仍观察到原文";
        if (ready && readOnly) return "已取词 · 当前控件只读";
        if (ready) return receipt ? "游戏组件已接收 · 画面待核对" : "已有译文 · 尚无此句回填回执";
        if (requestStage != null) return requestStage;
        if (!string.IsNullOrEmpty(failure))
            return TranslationAttemptStatus.ContentRejected(failure) ? "此句译文未通过校验" : "翻译请求失败";
        if (!enabledProvider) return "已取词 · 此版本缺译";
        if (providerPaused) return "翻译服务暂停，等待重连";
        return "已取词 · 等待翻译调度";
    }
}
