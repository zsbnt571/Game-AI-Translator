namespace ScreenshotTranslationUiTester;

internal sealed class TranslationHttpException(int status,string message,DateTime retryAt=default):InvalidOperationException(message)
{
    internal int StatusCode {get;}=status;
    internal DateTime RetryAt {get;}=retryAt;
}
internal sealed class ProviderRefusalException(string message):Exception(message);
internal sealed class ProviderEmptyTranslationException(string message):BatchJsonException(message);
internal static class TranslationAttemptStatus
{
    internal static bool Refusal(string text)
    {
        if (text.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(text);
                var fields = document.RootElement.EnumerateObject();
                if (fields.MoveNext())
                {
                    var field = fields.Current;
                    if (field.Name is "error" or "refusal" && !fields.MoveNext() &&
                        field.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                        text = field.Value.GetString()!;
                }
            }
            catch (System.Text.Json.JsonException) { return false; }
        }
        return System.Text.RegularExpressions.Regex.IsMatch(text,
        @"^\s*(?:(?:(?:I(?:'m| am) sorry|Sorry|抱歉|很抱歉|对不起|申し訳).{0,100})?(?:I (?:can't|cannot|am unable to) (?:translate|provide (?:this|a translation)|assist with|help with)|我(?:无法|不能)(?:翻译|提供这段|协助翻译))|申し訳.{0,60}翻訳.{0,12}できません)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Singleline);
    }
    // A malformed batch should not be resubmitted in the same shape forever.
    // Transport/auth failures retain ordinary batching and the same backoff.
    internal static bool ContentRejected(string code)=>code is "incomplete-message" or "message-width" or "placeholder-mismatch" or "quality-rejected" or "numeric-mismatch" or "term-mismatch" or "protected-term-mismatch" or "menu-name-mismatch" or "language-boundary" or "untranslated-prose" or "untranslated-content" or "target-script-mismatch" or "nontranslation-output" or "format-artifact";
    internal static bool RetryIndividually(string code)=>ContentRejected(code)||code is "missing-entry" or "invalid-response" or "empty-result" or "empty-entry" or "empty-batch";
    internal static string Http(int? status,ApiSettings settings)=>status switch
    {
        429=>"provider-rate-limited",
        401 or 403 when FreeTranslationProfiles.IsFree(settings.TranslationProviderKind)=>"provider-unavailable",
        401 or 403=>"provider-authentication",
        null or 408 or >=500=>"provider-unavailable",
        _=>"provider-failed"
    };
    internal static string Reason(string code)=>code switch
    {
        "request-limit"=>"已达到本句请求上限",
        "provider-refusal"=>"模型拒绝",
        "provider-rate-limited"=>"翻译接口限流",
        "provider-unavailable"=>"翻译接口暂时无法连接",
        "provider-authentication"=>"翻译接口身份验证或权限失败",
        "provider-timeout"=>"翻译接口超时",
        "provider-failed"=>"翻译接口请求失败",
        "empty-result"=>"翻译接口返回空译文",
        "empty-batch"=>"接口为整批请求返回了空内容",
        "empty-entry"=>"批量回复中这一句的译文是空的",
        "missing-entry"=>"批量回复缺少本条译文",
        "invalid-response"=>"翻译回复格式不正确",
        "placeholder-mismatch"=>"译文缺少、重复或改动了保护标记（变量、数字或控制符）",
        "numeric-mismatch"=>"译文中的数字与原文不一致",
        "term-mismatch"=>"译文未使用统一译名，或改动了要求保留原文的词语",
        "protected-term-mismatch"=>"译文改动了明确要求保留原文的标识",
        "menu-name-mismatch"=>"译文改动了菜单中应保留的名称",
        "language-boundary"=>"译文改动了不应翻译的语言片段",
        "incomplete-message" or "untranslated-content"=>"需要翻译的内容仍保留原文",
        "target-script-mismatch"=>"译文出现与目标语言不符的文字",
        "nontranslation-output"=>"接口只返回了标点、解释或拒答，未得到正文译文",
        "format-artifact"=>"译文存在格式残留",
        "quality-rejected"=>"译文未通过自动质量检查",
        _=>"未得到可用译文"
    };
    internal static string Issue(string code,int attempts)=>Reason(code)+
        (code is "provider-refusal" or "provider-authentication"?"；等待用户处理。":
            attempts>=4||code=="request-limit"?"；自动重试已停止，可在译文管理中重试。":
            TranslationProviderPause.Transient(code)?"；实时翻译按重连间隔重试。":"；将自动重试。")+"原有译文保留。";
    internal static TranslationWorkspaceStore.Issue Evidence(string source,string code,int attempts,string reply,
        IReadOnlyDictionary<string,string> terms,bool soft=false,string? displayValue=null)
    {
        string detail=code=="term-mismatch"
            ?"本次适用词条："+System.Text.Json.JsonSerializer.Serialize(TranslationGlossary.Applicable(terms,[source]))
            :code=="untranslated-content"?"检查仍未翻译的外语片段；可用部分保留，完整原文照抄不视为完成。"
            :Reason(code);
        return new(source,(soft?"已有可用译文，待改善：":"")+Issue(code,attempts),DateTime.UtcNow)
            {Code=code,Reply=reply,Detail=detail,Attempts=attempts,Soft=soft,
             TextHash=TextHash(displayValue??reply),TermStamp=TranslationGlossary.Stamp(terms,source)};
    }
    internal static string TextHash(string text)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    internal static string Summary(int retrying,int exhausted)=>
        (retrying>0?$" · 自动重试中 {retrying} 条":"")+
        (exhausted>0?$" · 自动重试已停止 {exhausted} 条，可手动重试":"");
}
