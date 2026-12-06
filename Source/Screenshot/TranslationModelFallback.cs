using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class TranslationModelFallback
{
    internal const string Default = "gpt-6-luna";
    private static IReadOnlyDictionary<string,ApiSettings> profiles = new Dictionary<string,ApiSettings>();

    internal static void Configure(FusionState state)
    {
        // Apply once in memory. The next normal settings save persists this migration.
        if (!state.ProfileFallbackMigrated)
        {
            foreach (var profile in state.Profiles.Values)
            {
                if (profile.Model.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
                    profile.RefusalModel = state.UnsupportedLanguageFallbackModel ?? Default;
            }
            state.ProfileFallbackMigrated = true;
        }
        Volatile.Write(ref profiles, state.Profiles);
    }

    internal static ApiSettings? Next(ApiSettings source)
    {
        if (FreeTranslationProfiles.IsFree(source.TranslationProviderKind)) return null;
        var next = ApiSettingsSnapshot.Copy(source);
        if (!string.IsNullOrWhiteSpace(source.RefusalProfileId))
        {
            if (!Volatile.Read(ref profiles).TryGetValue(source.RefusalProfileId, out var selected) ||
                FusionConfiguration.MissingConnection(selected).Count != 0) return null;
            FusionConfiguration.ApplyConnection(next, selected);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(source.RefusalModel)) return null;
            next.Model = source.RefusalModel.Trim();
        }
        next.RefusalModel = "";
        next.RefusalProfileId = "";
        if (source.ApiUrl == next.ApiUrl && source.ApiKey == next.ApiKey &&
            string.Equals(source.Model, next.Model, StringComparison.OrdinalIgnoreCase) &&
            source.AdvancedApiParameters == next.AdvancedApiParameters) return null;
        return next;
    }
    internal sealed class UnsupportedLanguage : Exception { }

    // A technical refusal is distinguishable from a safety refusal only when the provider says why.
    internal static bool LanguageUnsupported(int status,string body)
    {
        if(status is not (400 or 422))return false;
        try
        {
            using var response=JsonDocument.Parse(body);
            return response.RootElement.TryGetProperty("error",out var error) && error.ValueKind==JsonValueKind.Object &&
                error.TryGetProperty("code",out var code) && code.ValueKind==JsonValueKind.String &&
                code.GetString() is "unsupported_language" or "unsupported_language_pair" or "model_language_not_supported";
        }
        catch(JsonException){return false;}
    }

    internal static async Task<T> Run<T>(ApiSettings settings,Func<ApiSettings,Task<T>> request)
    {
        try{return await request(settings).ConfigureAwait(false);}
        catch(Exception error) when(error is UnsupportedLanguage or ProviderRefusalException)
        {
            // Game translation splits a refused batch and retries at sentence scope.
            if (TranslationFailureReplies.InBatch || Next(settings) is not {} fallback)
                throw new ProviderRefusalException(error is UnsupportedLanguage ? "模型不支持所选语言。" : error.Message);
            try { return await request(fallback).ConfigureAwait(false); }
            catch(UnsupportedLanguage) { throw new ProviderRefusalException("后备模型不支持所选语言。"); }
        }
    }
}
