using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Store response bodies only for failed translations. Nested retries own their own capture.
internal sealed class TranslationFailureReplies : IDisposable
{
    private static readonly AsyncLocal<TranslationFailureReplies?> current=new();
    private readonly TranslationFailureReplies? previous;
    private string? body;
    private string model="";
    private int status;
    internal TranslationFailureReplies(){previous=current.Value;current.Value=this;}
    internal static void Received(ApiSettings profile,int status,string response)
    {
        if(current.Value is not {} attempt)return;
        attempt.model=profile.Model;attempt.status=status;
        attempt.body=string.IsNullOrEmpty(profile.ApiKey)?response:response.Replace(profile.ApiKey,"[redacted]",StringComparison.Ordinal);
    }
    internal static bool InBatch => current.Value != null;
    internal bool PolicyBlocked
    {
        get
        {
            if(body==null)return false;
            if(TranslationService.ProviderRejectedBody(body))return true;
            try
            {
                using var response=JsonDocument.Parse(body);
                return response.RootElement.ValueKind==JsonValueKind.Object &&
                    response.RootElement.TryGetProperty("choices",out var choices) && choices.ValueKind==JsonValueKind.Array &&
                    choices.EnumerateArray().Any(TranslationService.IsFilteredChoice);
            }
            catch(JsonException){return false;}
        }
    }
    internal static TranslationFailureReplies? ForStandalone() => current.Value == null ? new() : null;
    internal void Save(IReadOnlyDictionary<string,string> failures)
    {
        if(body==null||failures.Count==0)return;
        var selected=failures.Where(p=>!p.Value.StartsWith("provider-",StringComparison.Ordinal)||p.Value=="provider-refusal").ToDictionary();
        if(selected.Count==0)return;
        string folder=Path.Combine(AppDataPaths.Root,"diagnostics","translation-replies",DateTime.UtcNow.ToString("yyyy-MM-dd"));
        string id=Guid.NewGuid().ToString("N");
        try{CatalogPersistence182.Write(Path.Combine(folder,id+".json"),new{AtUtc=DateTime.UtcNow,Model=model,HttpStatus=status,Sentences=selected,Response=body});}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){AppLog.Write("translation-replies",SafeDiagnosticOutput.ExceptionSummary(e));}
    }
    public void Dispose(){current.Value=previous;}
}

