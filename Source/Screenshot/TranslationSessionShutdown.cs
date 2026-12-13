namespace ScreenshotTranslationUiTester;

internal static class TranslationSessionShutdown
{
    internal static async Task DrainAsync(KeyValuePair<string,RpgTranslationSession>[] sessions)
    {
        var work=sessions.Select(pair=>(Session:pair,Work:Task.Run(async ()=>
        {
            try
            {
                await pair.Value.StopAsync().ConfigureAwait(false);
                if(pair.Value.UnsavedTranslationCount>0)
                    AppLog.Write("translation-cache","shutdown incomplete game="+pair.Key+" pending="+pair.Value.UnsavedTranslationCount);
            }
            catch(Exception e) { AppLog.Write("translation-cache","shutdown game="+pair.Key+" pending="+pair.Value.UnsavedTranslationCount,e); }
        }))).ToArray();
        var all=Task.WhenAll(work.Select(item=>item.Work));
        if(await Task.WhenAny(all,Task.Delay(TimeSpan.FromSeconds(3)))!=all)
            foreach(var item in work.Where(item=>!item.Work.IsCompleted))
                AppLog.Write("translation-cache","shutdown timeout game="+item.Session.Key+" pending="+item.Session.Value.UnsavedTranslationCount);
    }
}
