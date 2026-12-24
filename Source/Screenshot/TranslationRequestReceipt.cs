using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal static class TranslationRequestReceipt
{
    internal static bool Stale(JsonElement receipt) =>
        receipt.ValueKind==JsonValueKind.Object && receipt.TryGetProperty("stale",out var flag) && flag.ValueKind==JsonValueKind.True;

    internal static IOException Rejected(string site,string op,int? epoch,JsonElement receipt=default,string reason="")
    {
        var fields=new List<string>();
        if(receipt.ValueKind==JsonValueKind.Object)
            foreach(string key in new[]{"ok","epoch","stale","applied","accepted","stored","enabled","reason","error"})
                if(receipt.TryGetProperty(key,out var value)){
                    if(value.ValueKind==JsonValueKind.String)
                        fields.Add(key+"=present");
                    else if(value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                        fields.Add(key+"="+value.GetRawText());
                }
        AppLog.Write("translation", $"bridgeReceipt site={site} op={op} epoch={epoch?.ToString()??"-"} reason={reason} receipt=[{string.Join(", ",fields)}]");
        return new IOException("游戏未接受翻译请求。");
    }

    internal static Exception Transport(string site,JsonObject request,JsonElement receipt,bool identity=true) =>
        identity&&request["op"]?.GetValue<string>()=="translationApply"
            ?new GameDataOperationException(receipt.TryGetProperty("error",out var error)&&error.ValueKind==JsonValueKind.String?error.GetString()!:"componentRejected")
            :
        Rejected(site,request["op"]?.GetValue<string>()??"",request["epoch"]?.GetValue<int>(),identity?receipt:default,
            identity?"componentRejected":"responseIdentityMismatch");
}
