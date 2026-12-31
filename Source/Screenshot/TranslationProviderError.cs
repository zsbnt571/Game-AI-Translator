using System.Net.Http.Headers;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class TranslationProviderError
{
    // A provider can send either seconds or an HTTP date. An untrusted,
    // malformed header must not turn into a busy retry loop or overflow a timer.
    internal static DateTime RetryAt(RetryConditionHeaderValue? header,DateTime now)
    {
        if(header==null)return default;
        TimeSpan duration=header.Delta??(header.Date?.UtcDateTime-now)??TimeSpan.Zero;
        if(duration<=TimeSpan.Zero)return default;
        return now.AddSeconds(Math.Min(86400,Math.Ceiling(duration.TotalSeconds)));
    }
    internal static int Envelope(JsonElement root)
    {
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("error",out var error)||error.ValueKind!=JsonValueKind.Object||
            root.TryGetProperty("choices",out var choices)&&choices.ValueKind==JsonValueKind.Array&&choices.GetArrayLength()>0||
            root.TryGetProperty("output",out var output)&&output.ValueKind==JsonValueKind.Array&&output.GetArrayLength()>0)return 0;
        foreach(string field in new[]{"code","type","status"})
        {
            if(!error.TryGetProperty(field,out var value))continue;
            string code=value.ToString().Trim().ToLowerInvariant();
            if(int.TryParse(code,out var status)&&status is >=400 and <=599)return status;
            int resolved=code switch
            {
                "invalid_api_key" or "authentication_error" or "unauthenticated" or "invalid_token"=>401,
                "permission_denied" or "permission_error"=>403,
                "rate_limit_exceeded" or "rate_limit_error" or "too_many_requests" or "resource_exhausted"=>429,
                "insufficient_quota" or "billing_hard_limit_reached" or "insufficient_balance" or "credit_balance_too_low"=>402,
                "server_error" or "internal" or "internal_server_error" or "service_unavailable" or "unavailable" or "overloaded_error"=>503,
                "timeout" or "request_timeout" or "deadline_exceeded"=>408,
                _=>0
            };
            if(resolved>0)return resolved;
        }
        return 400;
    }
    internal static void Check(string body,ApiSettings settings,DateTime retryAt=default)
    {
        if(!body.Contains("\"error\"",StringComparison.Ordinal))return;
        try
        {
            using var doc=JsonDocument.Parse(body);
            Check(doc.RootElement,body,settings,retryAt);
        }
        catch(JsonException){} // let the existing response validator decide
    }
    internal static void Check(JsonElement root,string body,ApiSettings settings,DateTime retryAt=default)
    {
        int status=Envelope(root);
        if(status==0)return;
        TranslationQuota.CheckResponse(status,body);
        if(status is 400 or 403 or 422&&TranslationService.ProviderRejectedBody(body))
            throw new ProviderRefusalException("接口拒绝翻译此请求。");
        // Never echo arbitrary diagnostic content or credentials.
        throw new TranslationHttpException(status,ApiConnectionPolicy.HttpFailure(status,ApiConnectionPolicy.HasKey(settings),""),retryAt);
    }
}
