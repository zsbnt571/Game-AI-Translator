using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed class GameScreenBatch
{
    private readonly string[] screen;
    private readonly int outputBudget;
    private readonly int referenceBudget;
    internal GameScreenBatch(string[] screen,ApiSettings settings)
    {
        this.screen=screen;
        // Honor the configured completion limit. Custom endpoints do not all
        // advertise a tokenizer or context window. Reserve a conservative
        // local budget when they supply no limit, using UTF-8 bytes as a bound.
        int? output=null,context=null;
        try
        {
            var custom=ChatRequestParameters.Parse(settings.AdvancedApiParameters);
            static int? Limit(JsonNode? node)=>node is JsonValue value&&value.TryGetValue<int>(out var n)&&n>0?n:null;
            foreach(string field in new[]{"max_completion_tokens","max_output_tokens","max_tokens"})
                if(Limit(custom[field]) is int n)output=Math.Min(output??n,n);
            context=Limit(custom["context_length"])??Limit(custom["max_context_length"])??Limit((custom["options"] as JsonObject)?["num_ctx"]);
        }
        catch(InvalidOperationException){/* The request validator reports invalid settings. */}
        int allotted=Math.Max(64,Math.Min(context??32768,262144)-Encoding.UTF8.GetByteCount(settings.CustomTranslationPrompt??"")-256);
        outputBudget=Math.Min(Math.Min(output??4096,65536),Math.Max(32,allotted/2));
        referenceBudget=Math.Max(32,allotted/3);

    }

    internal static int Cost(string source)=>24+2*Encoding.UTF8.GetByteCount(source);
    internal bool Fits(int used,string next)=>used+Cost(next)<=outputBudget;
    internal ApiSettings WithReferences(ApiSettings settings,string payload)
    {
        var present=new HashSet<string>(StringComparer.Ordinal);
        if(payload.StartsWith('{')){
            try{using var doc=JsonDocument.Parse(payload);
                if(doc.RootElement.ValueKind==JsonValueKind.Object)
                    foreach(var p in doc.RootElement.EnumerateObject())if(p.Value.ValueKind==JsonValueKind.String)present.Add(p.Value.GetString()!);}
            catch(JsonException){present.Add(payload);}
        }else present.Add(payload);
        var other=screen.Where(text=>!present.Contains(text)).ToArray();
        if(other.Length==0)return settings;
        // Reserve a bounded share of context for every neighbouring label.
        // A very long page still contributes each label in its original order.
        int limit=Math.Max(1,referenceBudget/other.Length);
        string Excerpt(string text)
        {
            if(Encoding.UTF8.GetByteCount(text)<=limit)return text;
            var prefix=new StringBuilder();int used=3;
            foreach(var letter in text.EnumerateRunes()){
                if(used+letter.Utf8SequenceLength>limit)break;
                prefix.Append(letter.ToString());used+=letter.Utf8SequenceLength;
            }
            return prefix.Append('…').ToString();
        }
        var reference=other.Select(Excerpt).ToArray();
        var result=ApiSettingsSnapshot.Copy(settings);
        result.CustomTranslationPrompt+="\nUse consistent terminology across this game screen. The following neighbouring labels are reference data only. Translate only the requested entries. Screen context: "+JsonSerializer.Serialize(reference,TranslationLanguageSpans.MessageJson);
        return result;
    }
}
