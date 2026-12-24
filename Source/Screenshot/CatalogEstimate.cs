namespace ScreenshotTranslationUiTester;

// A quote and the job share only the source catalogue. The job always reevaluates
// current translations, terminology and eligibility before making a paid request.
internal sealed class CatalogEstimate
{
    internal sealed record Lease(ExperimentalRpgCatalog.Result Catalog,string GameInputs,string CacheInputs,string Profile);
    private readonly TaskCompletionSource<Lease?> readable=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<Lease?> Readable=>readable.Task;
    internal Task<decimal?> Amount {get;}
    internal int? PendingCount {get;private set;}

    internal CatalogEstimate(GameInfo game,ApiSettings settings,SemaphoreSlim concurrency,CancellationToken token,
        Func<GameInfo,ApiSettings,CancellationToken,ExperimentalRpgCatalog.Result> read)
    {
        Amount=Task.Run(async()=>{
            try
            {
                await concurrency.WaitAsync(token).ConfigureAwait(false);
                try{return Calculate(game,settings,read,token);}
                finally{concurrency.Release();}
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
            catch(Exception){return null;}
            finally{readable.TrySetResult(null);}
        });
    }

    private static string? Inputs(GameInfo game,CancellationToken token,bool cache)
    {
        try
        {
            if(!cache)return CatalogPersistence182.Stamp(CatalogPersistence182.Inputs(game,token));
            string root=TranslationRoute.DataRoot(game.ExePath);
            // The catalogue reader creates its own scan and version records. These
            // are derived outputs. The worker rechecks game inputs and every
            // translation/configuration file that could affect the quote.
            var inputs=Directory.Exists(root)?CatalogPersistence182.Inputs(root,token):[];
            return CatalogPersistence182.Stamp(inputs.Where(i=>!i.Path.StartsWith("catalog-scan-182"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                &&!i.Path.StartsWith("catalog-versions-182"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)));
        }
        catch(OperationCanceledException){throw;}
        catch(Exception){return null;}
    }

    private decimal? Calculate(GameInfo game,ApiSettings settings,
        Func<GameInfo,ApiSettings,CancellationToken,ExperimentalRpgCatalog.Result> read,CancellationToken token)
    {
        string? before=Inputs(game,token,false),cacheBefore=Inputs(game,token,true);
        var catalog=read(game,settings,token);
        var pending=CatalogTranslationPreparation.PendingSources(game.ExePath,catalog,settings,token);
        string? cache=Inputs(game,token,true);
        var lease=catalog.Complete&&before!=null&&cache!=null&&cacheBefore==cache&&before==Inputs(game,token,false)
            ?new Lease(catalog,before,cache,CatalogJobs182.ProfileStamp(settings)):null;
        readable.TrySetResult(lease);
        token.ThrowIfCancellationRequested();
        var lines=pending.ToArray();
        PendingCount=lines.Length;
        token.ThrowIfCancellationRequested();
        return TranslationCostEstimate.Quote(settings,lines);
    }

    internal async Task<ExperimentalRpgCatalog.Result?> Reuse(GameInfo game,ApiSettings settings,CancellationToken token)
    {
        var lease=await Readable.WaitAsync(token).ConfigureAwait(false);
        if(lease==null||lease.Profile!=CatalogJobs182.ProfileStamp(settings))return null;
        return lease.GameInputs==Inputs(game,token,false)&&lease.CacheInputs==Inputs(game,token,true)?lease.Catalog:null;
    }
    internal static string Display(decimal? value)=>value.HasValue?TranslationCostEstimate.Display(value):UiLanguage.Text("无法估算");
}
