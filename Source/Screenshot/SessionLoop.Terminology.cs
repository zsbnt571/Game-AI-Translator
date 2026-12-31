namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private void ObserveNames(IEnumerable<string> values,IEnumerable<CatalogTextOrigin>? origins=null)
        {
            var fresh=values.Where(terminologyObserved.Add).ToArray();
            if(fresh.Length==0&&origins is null)return;
            terminologyOwnership.Add(fresh);
            terminology.Observe(fresh,origins);terminology.RejectOrdinary(session.exe,fresh,session.options.Syntax,false);terminologyDirty=true;
        }

        private void ReuseVerifiedNames()
        {
            var document=session.EffectiveWorkspace();var verified=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string source in terminology.PendingSources(session.cacheSettings))
            {
                if(active.Contains(source)||forced.Contains(source)||session.provisional.Contains(source)||session.failures.ContainsKey(source)
                    ||document.Manual.ContainsKey(source)||document.Requests.ContainsKey(source)||session.dialogueContexts.TryGet(source,out _))continue;
                if(session.cache.TryGetValue(source,out var text)&&session.nativeGlossary.Matches(source,text,document.Terms)
                    &&AutomaticTranslationQuality.Valid(source,text,session.cacheSettings,document.Terms,session.options.Syntax,session.skippedMessageLines))verified[source]=text;
                else if(!session.cache.ContainsKey(source)&&session.displayCache.TryGetValue(source,out text)&&session.displayGlossary.Matches(source,text,document.Terms)
                    &&AutomaticTranslationQuality.Valid(source,text,session.cacheSettings,document.Terms,session.options.Syntax,session.skippedMessageLines))verified[source]=text;
            }
            terminology.ReuseVerifiedTranslations(session.cacheSettings,verified,document,session.options.Syntax,session.lifetime.Token);
            // A name-only job can start before a later poll exposes that name
            // as a standalone source. Reuse its current-profile result, not
            // arbitrary global glossary mappings or contextual dialogue.
            document=session.EffectiveWorkspace();
            foreach(var pair in terminology.PreparedTranslations(session.cacheSettings,MayTranslate,document))
            {
                string source=pair.Key;
                if(!MayTranslate(source)||session.cache.ContainsKey(source)||session.displayCache.ContainsKey(source)||active.Contains(source)||forced.Contains(source)
                    ||session.provisional.Contains(source)||session.failures.ContainsKey(source)||session.dialogueContexts.TryGet(source,out _)
                    ||!AutomaticTranslationQuality.Valid(source,pair.Value,session.cacheSettings,document.Terms,session.options.Syntax,session.skippedMessageLines))continue;
                if(readOnlySources.Contains(source)&&!writableSources.Contains(source))
                {session.MarkTranslationChanged(source);session.displayCache[source]=pair.Value;session.displayGlossary.Accept(source,pair.Value,document.Terms);session.dirty=true;continue;}
                session.RememberNative(source,pair.Value);session.nativeGlossary.Accept(source,pair.Value,document.Terms);session.dirty=true;
                SetCompletion(source,Complete(source));
                cachedCatalogUpdates[source]=pair.Value;
            }
        }

        private async Task<bool> RefreshProofAndTermsAsync()
        {
            if(session.displayProofUnavailable&&session.displayProofWork is null&&Environment.TickCount64>=nextProofCheck)
            {
                // An offline scan elsewhere can finish after a failed read.
                // Only verify a new receipt; never keep rescanning the game.
                nextProofCheck=Environment.TickCount64+3000;
                try
                {
                    long revision=RenpyTranslationText.PlaybackProofStamp(session.exe);
                    if(revision!=lastProofStamp){lastProofStamp=revision;session.displayProofWork=Task.Run(()=>RenpyTranslationText.ReadPlaybackProof(session.exe),session.lifetime.Token);}
                }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){AppLog.Write("renpy-display-proof",SafeDiagnosticOutput.ExceptionSummary(ex));}
            }
            if(session.displayProofWork is {IsCompleted:true} proofWork)
            {
                IReadOnlySet<string>? formatters=null;
                try{formatters=await proofWork;}
                catch(OperationCanceledException)when(session.lifetime.IsCancellationRequested){throw;}
                catch(Exception ex){AppLog.Write("renpy-display-proof",SafeDiagnosticOutput.ExceptionSummary(ex));}
                RenpyTranslationText.UsePlaybackProof(formatters);
                session.displayProofUnavailable=formatters is null;
                session.displayProofWork=null;
                if(session.displayProofUnavailable){AppLog.Write("renpy-display-proof","Formatter evidence unavailable; preserving expressions and their existing translations.");return false;}
                foreach(var pair in session.uncheckedDisplayNative.ToArray())
                    if(TranslationWorkspaceStore.Valid(pair.Key,pair.Value,session.options.Syntax)&&
                        AutomaticTranslationQuality.Displayable(pair.Key,pair.Value,session.cacheSettings,session.workspaceDocument.Terms,session.options.Syntax,session.skippedMessageLines))
                    {
                        session.RememberNative(pair.Key,pair.Value);session.uncheckedDisplayNative.Remove(pair.Key);
                        if(observed.Contains(pair.Key)&&session.TryNative(pair.Key,out var ready))cachedCatalogUpdates[pair.Key]=ready;
                    }
                foreach(var pair in session.uncheckedDisplayCache.ToArray())
                    if(RpgTranslationText.ValidCachedPair(pair.Key,pair.Value,session.options.Syntax)&&
                        AutomaticTranslationQuality.Displayable(pair.Key,pair.Value,session.cacheSettings,session.workspaceDocument.Terms,session.options.Syntax,session.skippedMessageLines))
                    {
                        session.displayCache[pair.Key]=pair.Value;session.uncheckedDisplayCache.Remove(pair.Key);
                        if(observed.Contains(pair.Key)){ReuseDisplayTranslation(pair.Key);if(session.TryNative(pair.Key,out var ready))cachedCatalogUpdates[pair.Key]=ready;}
                    }
                foreach(var source in waitingForDisplayProof)
                {
                    if(session.TryNative(source,out string reused))cachedCatalogUpdates[source]=reused;
                    if(observed.Contains(source)||readOnlySources.Contains(source))visible.Enqueue(source);else backlog.Enqueue(source);
                }
                waitingForDisplayProof.Clear();
            }
            if(DateTime.UtcNow>=retryNamesAt)
            {
                try { ReuseVerifiedNames(); nameSaveWarning=""; }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                {
                    retryNamesAt=DateTime.UtcNow.AddSeconds(5);
                    nameSaveWarning=UiLanguage.Text("名称暂未保存，将自动重试。");
                    AppLog.Write("game-terminology",nameSaveWarning,ex);
                }
            }
            if(DateTime.UtcNow>=nextNameCount)
            {
                pendingNames=terminology.PendingCount(session.cacheSettings);
                preparationWarning=pendingNames>0?terminology.PreparationWarning(session.cacheSettings):"";
                nextNameCount=DateTime.UtcNow.AddSeconds(1);
            }
            if(terminologyWork?.IsCompleted==true)
            {
                try{await terminologyWork;}catch(OperationCanceledException)when(session.lifetime.IsCancellationRequested){throw;}
                catch(Exception ex){AppLog.Write("game-terminology","统一译名准备暂未完成；当前对白继续处理",ex);}
                terminologyWork=null;
            }
            if(nativeMissing is null&&session.AllowProvider&&terminologyWork is null&&hasPoll&&DesktopReady&&catalogDone&&
               !session.providerPause.Reconnecting&&!session.providerPause.Blocked(DateTime.UtcNow)&&
               (terminologyDirty||DateTime.UtcNow>=nextWorkspaceRefresh&&terminology.HasPending(session.cacheSettings)))
            {
                terminologyDirty=false;
                terminologyWork=Task.Run(()=>terminology.PrepareAsync(session.exe,session.options.Syntax,session.cacheSettings,(prompt,profile,ct)=>{
                    return FreeServiceTraffic.Run(FreeServiceTraffic.Lane.Background,()=>Interlocked.Increment(ref session.providerRequests[2]),()=>TranslationFlightPool.Shared.Request(session.translate,prompt,profile,ct));
                },session.lifetime.Token),session.lifetime.Token);
            }
            return true;
        }
    }
}
