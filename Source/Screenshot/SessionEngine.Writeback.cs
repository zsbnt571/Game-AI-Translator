using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    // A provider result and a game cache receipt are independent. Keep failures
    // session-local, never evict a paid translation or record a false receipt.
    private sealed record RefusedPair(int Epoch,string Text,string Reason);
    private readonly ConcurrentDictionary<string,RefusedPair> refusedPairs=new(StringComparer.Ordinal);
    private sealed record WritebackPage(JsonElement Receipt,JsonArray Rows,bool Recovered);
    private string bridgeOperation="";

    private static string RefusalReason(string? message)
    {
        foreach(var code in new[]{"TypeError","ReferenceError","NameError","RangeError","ValueError","KeyError","AttributeError","UnicodeError","UnicodeEncodeError","IndexError","RuntimeError","SyntaxError"})
            if(message?.StartsWith(code,StringComparison.Ordinal)==true||message?.EndsWith(", "+code+")",StringComparison.Ordinal)==true)return code;
        return UiLanguage.Text("游戏组件拒绝了请求");
    }

    private string BridgeStage => bridgeOperation switch {
        "translationApply"=>UiLanguage.Text("译文回填"),
        "translationPoll"=>UiLanguage.Text("读取游戏文字"),
        "translationCatalog"=>UiLanguage.Text("读取文本目录"),
        "translationEnable" or "translationPrepare"=>UiLanguage.Text("启动翻译"),
        _=>UiLanguage.Text("游戏连接")
    };
    private string EngineName=>UsesRenpy?"Ren’Py":options.Adapter.Length>0?options.Adapter:options.Syntax.ToString();
    private string WritebackWarning()
    {
        if(refusedPairs.IsEmpty)return "";
        var first=refusedPairs.FirstOrDefault().Value;
        return first is null?"":UiLanguage.FormatTemplate("{0} · 译文回填 · {1}。已跳过 {2} 句，其他翻译继续，可重试。",EngineName,first.Reason,refusedPairs.Count);
    }

    private static bool IsOperationRefusal(string message)
    {
        // Do not probe a different session, a revoked bridge or a protocol failure.
        foreach(string marker in new[]{"stale","epoch","auth","secret","protocol","unsupported","disconnect","session","identity","token","过期","会话","断开","校验","协议","不支持"})
            if(message.Contains(marker,StringComparison.OrdinalIgnoreCase))return false;
        return true;
    }

    // Only an explicit operation refusal or a well-formed undercount permits
    // subdivision. A lost transport, wrong epoch or bad proof is not a bad row.
    private async Task<WritebackPage> WritePageAsync(JsonObject request,JsonArray rows)
    {
        int epoch=request["epoch"]!.GetValue<int>();
        bool replace=request["replaceExact"]?.GetValue<bool>()==true;
        bool prime=request["prime"]?.GetValue<bool>()==true;
        bool legacy=options.CatalogBoundOnly&&!prime;
        static string Source(JsonNode? row)=>row!["source"]!.GetValue<string>();
        static string Text(JsonNode? row)=>row!["text"]!.GetValue<string>();
        bool Blocked(JsonNode? row)=>refusedPairs.TryGetValue(Source(row),out var old)&&old.Epoch==epoch&&old.Text==Text(row);
        if(!refusedPairs.IsEmpty&&rows.Any(Blocked))
        {
            rows=new JsonArray(rows.Where(row=>!Blocked(row)).Select(row=>row!.DeepClone()).ToArray());
            if(rows.Count==0&&!replace)return new(default,rows,true);
        }
        JsonArray confirmed=[];
        JsonElement last=default;
        bool recovered=false;
        async Task<bool> Send(JsonArray part,bool split,bool retry)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            var payload=request.DeepClone().AsObject();
            if(payload.ContainsKey("replaceExact"))payload["replaceExact"]=replace;
            payload["entries"]=part.Parent is null?part:part.DeepClone();
            if(!prime)lineHistory.Delivery(part,LineState.Sent);
            string reason;
            try
            {
                var answer=await ScheduledRequest(payload);
                last=answer;
                if(TranslationRequestReceipt.Stale(answer))return false;
                bool counted=!legacy||EmbeddedWritebackReceipt.Count(answer,"stored")!=null;
                bool correctEpoch=!prime||EmbeddedWritebackReceipt.Count(answer,"epoch")==epoch;
                // Older Unreal peers report control identities, never source
                // pairs. A successful call still must not mint a pair receipt.
                if(!counted)return true;
                if(correctEpoch&&EmbeddedWritebackReceipt.SourcePairsStored(answer,epoch,part,options.Syntax,legacy))
                {
                    if(!prime)foreach(var row in part)presentation.Step("stored",Source(row));
                    if(split)foreach(var row in part)confirmed.Add(row!.DeepClone());
                    if(!refusedPairs.IsEmpty)foreach(var row in part)refusedPairs.TryRemove(Source(row),out _);
                    replace=false;
                    return true;
                }
                var count=EmbeddedWritebackReceipt.Count(answer,"stored")??EmbeddedWritebackReceipt.Count(answer,"accepted")??EmbeddedWritebackReceipt.Count(answer,"applied");
                if(!correctEpoch||count is null||count>=part.Count||!EmbeddedWritebackReceipt.SourcePairsStored(answer,epoch,count.Value)
                    ||answer.TryGetProperty("sourcePairsHash",out var proof)&&
                      (proof.ValueKind!=JsonValueKind.String||proof.GetString() is not {Length:64} hash||!hash.All(Uri.IsHexDigit)))
                {
                    if(!split)return false;
                    throw TranslationRequestReceipt.Rejected("splitApply","translationApply",epoch,answer,"unconfirmed");
                }
                // A partial hash describes an unknown subset. Trust none of it:
                // each smaller batch must supply its own matching proof.
                reason=UiLanguage.Text("游戏组件未确认写入");
            }
            catch(GameDataOperationException e)when(part.Count>0&&connection.Connected&&!lifetime.IsCancellationRequested&&IsOperationRefusal(e.Message))
            {
                reason=RefusalReason(e.Message);
            }
            recovered=true;
            if(part.Count==1)
            {
                if(!retry)return await Send(part,true,true);
                // At most two attempts per singleton. Even consecutive bad
                // entries cannot cancel the session or block a later good row.
                string source=Source(part[0]);
                refusedPairs[source]=new(epoch,Text(part[0]),reason);
                lineHistory.Delivery(source,Text(part[0]),LineState.Rejected);
                presentation.Discard("bridgeRejected",source);
                AppLog.Write("translation",$"bridgeApply engine={EngineName} epoch={epoch} skipped=1 reason={reason}");
                return true;
            }
            int half=part.Count/2;
            JsonArray Slice(int start,int length)=>new(part.Skip(start).Take(length).Select(row=>row!.DeepClone()).ToArray());
            return await Send(Slice(0,half),true,false)&&await Send(Slice(half,part.Count-half),true,false);
        }
        if(!await Send(rows,false,false))return new(last,rows,false);
        // A normal success returns the original validated receipt. After splitting,
        // expose only rows that got their own proof, never manufacture a count.
        if(!recovered)return new(last,rows,false);
        if(replace&&!await Send([],true,false))return new(last,rows,false);
        return new(last,confirmed,true);
    }
}
