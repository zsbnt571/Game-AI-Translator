using System.Collections.Concurrent;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class TranslationCostEstimate
{
    internal static readonly AsyncLocal<int> RequestedSentences = new();
    private sealed record Sample(long Sentences,decimal Cost);
    private static readonly ConcurrentDictionary<(string Connection,string Model,string Target), Sample> totals = new();
    private static (string,string,string) Key(ApiSettings p)=>(AiModelPrice.Fingerprint(p),p.Model,p.TargetLanguage);
    // Use only a USD-denominated receipt. Providers without billing fields stay unknown.
    internal static void Observe(ApiSettings settings,JsonElement usage)
    {
        int sentences=RequestedSentences.Value;
        if(sentences<1 || usage.ValueKind!=JsonValueKind.Object || !usage.TryGetProperty("cost",out var charge) ||
            charge.ValueKind!=JsonValueKind.Number || !charge.TryGetDecimal(out var cost) || cost is <0 or >100000 ||
            !usage.TryGetProperty("currency",out var currency) || currency.ValueKind!=JsonValueKind.String ||
            !string.Equals(currency.GetString(),"USD",StringComparison.OrdinalIgnoreCase))return;
        totals.AddOrUpdate(Key(settings),new Sample(sentences,cost),(_,s)=>new(s.Sentences+sentences,s.Cost+cost));
    }
    internal static string ForSelection(ApiSettings settings,string[] lines)
    {
        decimal? cost=Estimate(settings,lines.Length);
        if(cost==null)
        {
            var model=new AiModelDescriptor{Id=settings.Model};
            AiProviderServices.ApplyVerifiedMetadata(model,AiProviderServices.InferProvider(settings));
            if(model.Price is {Currency:"USD",InputPerMillion:decimal input,OutputPerMillion:decimal output})
            {
                // Include prompt overhead per batch and allow for a longer target sentence.
                long chars=lines.Sum(s=>(long)s.Length);
                cost=((chars+((lines.Length+9)/10)*2400)*input+(chars*2+lines.Length*16)*output)/1000000m;
            }
        }
        return cost.HasValue?UiLanguage.FormatTemplate("预计费用 {0} 美元",cost.Value.ToString("0.0000")):
            UiLanguage.Text("当前接口没有提供可用于估价的单价。");
    }
    internal static decimal? Estimate(ApiSettings settings,int pending)
        =>pending==0?0:totals.TryGetValue(Key(settings),out var s)?pending*s.Cost/s.Sentences:null;
}
