namespace ScreenshotTranslationUiTester;

// A source can acquire a manual translation later. Only label the text that the provider returned.
internal static class TranslationFallbackReceipts
{
    internal sealed record Receipt(string Model,string TranslationHash);
    internal static Dictionary<string,Receipt> Read(TranslationWorkspaceStore store) =>
        CatalogPersistence182.Read<Dictionary<string,Receipt>>(store.FilePath+".models.json") ?? new(StringComparer.Ordinal);

    internal static void Record(TranslationWorkspaceStore store, IReadOnlyDictionary<string,string> translations,
        IReadOnlyDictionary<string,string>? models)
    {
        if(models is null || models.Count==0)return;
        var path=store.FilePath+".models.json";
        using var mutex=new Mutex(false,@"Local\FusionR1.TranslatedBy."+CatalogPersistence182.Hash(path.ToUpperInvariant()));
        try { mutex.WaitOne(); } catch(AbandonedMutexException) { }
        try
        {
            var rows=Read(store);
            foreach(var pair in models)
                if(translations.TryGetValue(pair.Key,out var text))rows[pair.Key]=new(pair.Value,CatalogPersistence182.Hash(text));
            CatalogPersistence182.Write(path,rows);
        }
        finally {mutex.ReleaseMutex();}
    }
}
