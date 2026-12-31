using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Counts original strings, never waits for a batch to fill. The weight is a
// conservative working budget for a translated JSON answer, not a token bill.
internal readonly record struct GameBatchPolicy(int Limit,int Capacity)
{
    internal const int Maximum=50;
    internal const int OfflineDefault=30,BackgroundDefault=12;
    internal static int Normalize(int value)=>value is >=1 and <=Maximum?value:0;
    internal static GameBatchPolicy For(ApiSettings settings,bool background=false)
    {
        bool free=FreeTranslationProfiles.IsFree(settings.TranslationProviderKind);
        int requested=Normalize(background?settings.BackgroundBatchSize:settings.OfflineBatchSize);
        int limit=requested==0?(background?BackgroundDefault:OfflineDefault):requested;
        // Keep transport-specific bounds for services without a JSON contract.
        if(free)limit=Math.Min(limit,background?8:24);
        int capacity=background?2400:3400;
        if(!free&&!string.IsNullOrWhiteSpace(settings.AdvancedApiParameters))
        {
            try
            {
                var parameters=ChatRequestParameters.Parse(settings.AdvancedApiParameters);
                foreach(string name in new[]{"max_tokens","max_completion_tokens"})
                    if(parameters[name] is System.Text.Json.Nodes.JsonValue value&&value.TryGetValue<int>(out int tokens)&&tokens is >0 and <2048)
                        capacity=Math.Min(capacity,Math.Max(64,tokens*2-64));
            }
            catch(Exception e)when(e is InvalidOperationException or JsonException)
            {
                // Invalid custom settings are surfaced by the normal API validator.
            }
        }
        return new(limit,capacity);
    }
    internal static int Weight(string text)
    {
        int units=16;
        foreach(char ch in text)units+=ch switch
        {
            '\\' or '%' or '[' or '{' or '<' or '\n'=>10,
            >= '\u0080'=>4,
            _=>1
        };
        return units;
    }
    internal bool Fits(int count,int used,string next)=>
        count==0||count<Limit&&used+Weight(next)<=Capacity;
    internal int CountBatches(IEnumerable<string> lines)
    {
        int groups=0,count=0,used=0;
        foreach(var line in lines)
        {
            if(!Fits(count,used,line)){count=0;used=0;}
            if(count++==0)groups++;
            used+=Weight(line);
        }
        return groups;
    }
}
