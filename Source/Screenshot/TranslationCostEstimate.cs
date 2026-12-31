using System.Collections.Concurrent;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class TranslationCostEstimate
{
    internal static readonly AsyncLocal<int> RequestedSentences=new();
    internal static readonly AsyncLocal<Action<decimal?>?> Receipt=new();
    private sealed record Sample(long Sentences,decimal Cost,long Input,long Cached);
    private static readonly ConcurrentDictionary<(string,string,string,GameBatchPolicy,GameBatchPolicy),Sample> totals=new();
    private static (string,string,string,GameBatchPolicy,GameBatchPolicy) Key(ApiSettings settings)=>
        (AiModelPrice.Fingerprint(settings),settings.Model,settings.TargetLanguage,GameBatchPolicy.For(settings),GameBatchPolicy.For(settings,true));
    private static AiModelPrice? Price(ApiSettings settings)
    {
        var model=new AiModelDescriptor{Id=settings.Model};
        AiProviderServices.ApplyVerifiedMetadata(model,AiProviderServices.InferProvider(settings));
        return model.Price is {Currency:"USD"} price?price:null;
    }
    private static long? Count(JsonElement obj,string field)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(field,out var token)&&
        token.ValueKind==JsonValueKind.Number&&token.TryGetInt64(out long value)&&value>=0?value:null;

    internal static void Observe(ApiSettings settings,JsonElement usage)
    {
        decimal? cost=null;
        long? input=Count(usage,"prompt_tokens"),output=Count(usage,"completion_tokens");
        long cached=Count(usage,"prompt_cache_hit_tokens")??
            (usage.ValueKind==JsonValueKind.Object&&usage.TryGetProperty("prompt_tokens_details",out var details)?Count(details,"cached_tokens"):null)??0;
        if(usage.ValueKind==JsonValueKind.Object&&usage.TryGetProperty("cost",out var charge)&&charge.ValueKind==JsonValueKind.Number&&
            charge.TryGetDecimal(out var reported)&&reported is >=0 and <=100000&&usage.TryGetProperty("currency",out var currency)&&
            currency.ValueKind==JsonValueKind.String&&string.Equals(currency.GetString(),"USD",StringComparison.OrdinalIgnoreCase))cost=reported;
        else if(input.HasValue&&output.HasValue&&cached<=input&&Price(settings) is {InputPerMillion:decimal normal,OutputPerMillion:decimal generated} price&&
                (cached==0||price.CachedInputPerMillion.HasValue))
            cost=((input.Value-cached)*normal+cached*(price.CachedInputPerMillion??normal)+output.Value*generated)/1000000m;
        TranslationRequestUsage.Receipt(input,output,cached);
        Receipt.Value?.Invoke(cost);
        int sentences=RequestedSentences.Value;
        if(cost.HasValue&&sentences>0)
            totals.AddOrUpdate(Key(settings),new Sample(sentences,cost.Value,input??0,cached),
                (_,s)=>new(s.Sentences+sentences,s.Cost+cost.Value,s.Input+(input??0),s.Cached+cached));
    }

    internal static decimal? Quote(ApiSettings settings,string[] lines)
    {
        if(lines.Length==0)return 0;
        if(totals.TryGetValue(Key(settings),out var history)&&history.Sentences>0)return lines.LongLength*history.Cost/history.Sentences;
        if(Price(settings) is not {InputPerMillion:decimal normal,OutputPerMillion:decimal generated} price)return null;
        // Only the identical instruction prefix of later batches is potentially reusable.
        var single=ApiSettingsSnapshot.Copy(settings);var batch=ApiSettingsSnapshot.Copy(settings);
        RpgTranslationPrompts.Configure(settings,single,batch);
        static int Tokens(string s)=>Math.Max(1,(int)Math.Ceiling(s.Sum(c=>c<128?.28:1.1)));
        var policy=GameBatchPolicy.For(settings);
        int prefix=Tokens(TranslationPromptBuilder.BuildPlainSystemPrompt(policy.Limit==1?single:batch))+20;
        long batches=policy.CountBatches(lines),body=lines.Sum(s=>(long)Tokens(s)+6);
        long cached=prefix>=1024&&price.CachedInputPerMillion.HasValue?(batches-1)*(prefix/128*128):0;
        return ((body+batches*prefix-cached)*normal+cached*(price.CachedInputPerMillion??normal)+(body*1.35m)*generated)/1000000m;
    }
    internal static decimal? ChoiceCost(ApiSettings settings,IEnumerable<GameChoiceGroup> groups)
    {
        if(FreeTranslationProfiles.IsFree(settings.TranslationProviderKind))return 0;
        if(Price(settings) is not {InputPerMillion:decimal input} price)return null;
        decimal result=0;
        foreach(var group in groups)
        {
            if(Quote(settings,group.Options) is not {} ordinary)return null;
            string references=JsonSerializer.Serialize(group.Previous,TranslationLanguageSpans.MessageJson);
            result+=ordinary+input*(decimal)Math.Ceiling(references.Sum(c=>c<128?.28:1.1))/1000000m;
        }
        return result;
    }
    internal static string Display(decimal? cost)=>cost.HasValue?UiLanguage.FormatTemplate("预计费用 {0} 美元",cost.Value.ToString("0.000000")):
        UiLanguage.Text("当前接口没有提供可用于估价的单价。");
    internal static string ForSelection(ApiSettings settings,string[] lines)=>Display(Quote(settings,lines));
    internal static decimal? Estimate(ApiSettings settings,int pending)=>pending==0?0:totals.TryGetValue(Key(settings),out var s)?pending*s.Cost/s.Sentences:null;
}
