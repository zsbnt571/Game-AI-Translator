namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private async Task DispatchBatchesAsync(Dictionary<string,string> updates, List<string> currentPriority)
        {
            if(session.retryRequested){session.retryRequested=false;session.providerPause.Retry();session.characterRuntime?.Retry();foreach(var key in session.failures.Keys.ToArray())session.failures[key]=(0,DateTime.UtcNow,session.failures[key].Code);}
            foreach(var pair in session.failures.ToArray())
                if(pair.Value.Due<=DateTime.UtcNow&&!active.Contains(pair.Key)&&MayTranslate(pair.Key))
                {
                    // A failed catalogue batch must not consume the slot
                    // reserved for text actually observed in the game.
                    if(observed.Contains(pair.Key)||readOnlySources.Contains(pair.Key))visible.Enqueue(pair.Key);
                    else if(aheadQueued.Add(pair.Key))upcoming.Enqueue(pair.Key);
                }
            // Keep retry backoff above; promoting an existing entry cannot
            // bypass it, cancel an active batch, or create a duplicate job.
            if(Interlocked.Exchange(ref session.prefixProjectionChanged,0)!=0)
            {
                foreach(var (path,values) in new[]{(session.cachePath,session.cache),(session.displayCachePath,session.displayCache)})
                {
                    if(RemovedTypingPrefixes.Archived(path,false) is {} removed)
                        foreach(var pair in removed)
                        {
                            if(values.TryRemove(pair)){updates[pair.Key]=pair.Key;pendingWritebacks.ForgetAcceptance();}
                        }
                    if(RemovedTypingPrefixes.Archived(path,true) is {} restored)
                        foreach(var pair in restored)
                            if(values.TryAdd(pair.Key,pair.Value)&&observed.Contains(pair.Key))updates[pair.Key]=pair.Value;
                }
            }
            visible.Promote(currentPriority);
            // Two bounded background requests leave two slots for visible text. No duplicate or cancelled batch replay.
            var awaitingNames=new List<(string Source,bool Foreground)>();
            // A first poll or locale change can make an already-completed
            // catalogue ready for admission on the next worker turn. Keep
            // processing this receipt and its one-shot texts normally, but
            // don't start a redundant provider job ahead of that cache lookup.
            // An unfinished scan does not hold visible translation work.
            if(session.AllowProvider&&session.characterRuntimeNegotiated&&session.characterRuntime is not null)
                await session.characterRuntime.Advance(session.providerPause.Reconnecting||session.providerPause.Blocked(DateTime.UtcNow)?0:Math.Max(0,4-jobs.Count-(visible.Count>0?1:0)-(upcoming.Count>0?1:0)));
            bool drainVisible=visible.Count>4;
            while(session.AllowProvider&&jobs.Count+(session.characterRuntime?.ActiveCount??0)<4&&!session.providerPause.Blocked(DateTime.UtcNow)&&(extractionLoaded||!extractionTask.IsCompleted))
            {
                var work=new List<string>();bool foreground=false,lookahead=false;
                // A Ren'Py menu can expose many short labels at once. Group the
                // already-queued labels without delaying the first request.
                bool reserveAhead=upcoming.Count>0&&!jobs.Any(j=>j.Lookahead)&&jobs.Count+(session.characterRuntime?.ActiveCount??0)>=3;
                int visibleLimit=visible.Count>0&&currentPriority.FirstOrDefault()==visible.Peek()?1:
                    drainVisible?8:Math.Clamp(session.options.ForegroundBatchSize,1,8);
                while(!reserveAhead&&visible.Count>0&&work.Count<visibleLimit&&work.Sum(s=>s.Length)<2400)
                {
                    // Retry a failed visible item alone so one malformed
                    // batch response cannot repeatedly hold the whole menu.
                    if(work.Count>0&&(session.failures.ContainsKey(visible.Peek())||session.FindChoices(work[0])!=null||session.FindChoices(visible.Peek())!=null))break;
                    var source=visible.Dequeue();
                    if(session.AwaitDisplayProof(source)){waitingForDisplayProof.Add(source);continue;}
                    if(nativeMissing is null&&terminology.IsPreparing(source,session.cacheSettings)){awaitingNames.Add((source,true));continue;}
                    if(MayTranslate(source)&&NeedsTranslation(source)&&(!session.failures.TryGetValue(source,out var failure)||failure.Due<=DateTime.UtcNow)&&active.Add(source)){work.Add(source);foreground=true;if(session.failures.ContainsKey(source))break;}
                }
                if(work.Count==0)
                {
                    if(jobs.Count(j=>!j.Foreground)>=3||upcoming.Count==0&&(reserveAhead||jobs.Count(j=>!j.Foreground&&!j.Lookahead)>=2))break;
                    bool takeAhead=upcoming.Count>0;
                    int chars=0;
                    while((takeAhead?upcoming.Count>0:backlog.Count>0)&&work.Count<8&&chars<2400)
                    {
                        var next=upcoming.Count>0?upcoming.Peek():backlog.Peek();
                        bool singleRetry=session.failures.TryGetValue(next,out var retry)&&TranslationAttemptStatus.RetryIndividually(retry.Code);
                        if(work.Count>0&&(singleRetry||session.FindChoices(work[0])!=null||session.FindChoices(next)!=null))break;
                        bool fromLookahead=upcoming.Count>0;
                        var source=fromLookahead?upcoming.Dequeue():backlog.Dequeue();aheadQueued.Remove(source);
                        if(session.AwaitDisplayProof(source)){waitingForDisplayProof.Add(source);continue;}
                        if(terminology.IsPreparing(source,session.cacheSettings)){awaitingNames.Add((source,false));continue;}
                        if(!MayTranslate(source)||!NeedsTranslation(source)||session.failures.TryGetValue(source,out var failure)&&failure.Due>DateTime.UtcNow||!active.Add(source))continue;
                        lookahead|=fromLookahead;work.Add(source);chars+=source.Length;if(singleRetry)break;
                    }
                }
                if(work.Count==0){if(reserveAhead&&visible.Count>0&&upcoming.Count==0)continue;break;}
                var choice=session.FindChoices(work[0]);
                if(choice is not null&&work[0]!=authoredPage)
                    foreach(string option in choice.Options)
                        if((!GameChoiceGroup.SendsPrevious(session.cacheSettings)||ReferenceEquals(session.FindChoices(option),choice))&&work.Count<8&&MayTranslate(option)&&NeedsTranslation(option)&&!session.AwaitDisplayProof(option)&&!terminology.IsPreparing(option,session.cacheSettings)&&
                            (!session.failures.TryGetValue(option,out var retry)||retry.Due<=DateTime.UtcNow)&&active.Add(option))work.Add(option);
                var sources=work.ToArray();session.latency.Dispatched(sources);session.pageEvidence.SetLane(sources,foreground?"live":lookahead?"ahead":"background");var jobCancellation=CancellationTokenSource.CreateLinkedTokenSource(session.lifetime.Token);var progress=new RpgTranslationBatchProgress();
                var doc=session.EffectiveWorkspace();var contexts=GameCharacterAgreement.Combine(session.characters,session.cacheSettings,sources,session.dialogueContexts.ForSources(sources),session.roleBlockedSources);
                contexts=GameChoiceGroup.Attach(contexts,sources,choice,session.cacheSettings);
                var currentSingle=SourceLocaleTranslations.ForRequest(session.singleSettings,session.SourceLocale);
                var currentBatch=SourceLocaleTranslations.ForRequest(session.batchSettings,session.SourceLocale);
                var knownPages=new Dictionary<string,IReadOnlyDictionary<string,string>>(StringComparer.Ordinal);
                foreach(string source in sources.Where(s=>s.Contains('\n')&&!forced.Contains(s)&&!doc.Requests.ContainsKey(s)))
                {
                    var knownLines=new Dictionary<string,string>(StringComparer.Ordinal);
                    foreach(string line in AuthoredMessage.Parts(source,doc.Terms,session.UsesWolf).Where((s,i)=>i%2==0 && s!=source))
                    {
                        if(userSkipped.Contains(line))knownLines[line]=line;
                        else if(!contexts.ContainsKey(source) && !knownLines.ContainsKey(line) && RpgTranslationText.HasTranslatableText(line,session.options.Syntax)
                            && session.TryNativeUnwrapped(line,out var value,doc))knownLines[line]=value;
                    }
                    if(knownLines.Count>0)knownPages[source]=knownLines;
                }
                var prompts=TranslationWorkspaceStore.WithTerms(doc,sources.Concat(contexts.Values.SelectMany(c=>c.Previous)).ToArray(),currentSingle,currentBatch,session.options.Syntax);
                var bypassTemplates=sources.Where(forced.Contains).ToHashSet(StringComparer.Ordinal);
                Task<string> Provider(string prompt,ApiSettings settings,CancellationToken token)
                {
                    async Task<string> Call(){
                        progress.BeginProvider();
                        bool received=false;
                        try{
                            var lane=foreground?FreeServiceTraffic.Lane.Current:lookahead?FreeServiceTraffic.Lane.Upcoming:FreeServiceTraffic.Lane.Background;
                            var result=await session.latency.MeasureAsync(TranslationLatency.Stage.Provider,()=>FreeServiceTraffic.Run(lane,()=>Interlocked.Increment(ref session.providerRequests[(int)lane]),()=>TranslationFlightPool.Shared.Request(session.translate,prompt,choice?.WithContext(settings)??settings,token)));
                            received=true;
                            if(!string.IsNullOrWhiteSpace(result))session.openingFailed=false;
                            return result;
                        }catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
                        catch{session.openingFailed=true;throw;}
                        finally{progress.EndProvider(received);}
                    }
                    return foreground?CatalogApiDispatch.WithCurrentPriority(()=>session.latency.MeasureAsync(TranslationLatency.Stage.ForegroundProvider,Call)):Call();
                }
                if(session.providerPause.BeginProbe())session.providerProbeSource=sources[0];
                jobs.Add(new(sources,RpgTranslationBatch.TranslateBudgeted(sources,prompts.Single,prompts.Batch,Provider,jobCancellation.Token,session.UsesRenpy,session.options.Syntax,doc.Terms,session.templates,progress:progress,bypassTemplates:bypassTemplates,dialogueContexts:contexts,standalone:s=>TranslationWorkspaceStore.WithTerms(doc,[s],currentSingle,currentBatch,session.options.Syntax),retryNamesSeparately:true,knownPages:knownPages,budget:session.requestBudget),foreground,jobCancellation,sources.ToDictionary(s=>s,s=>doc.Requests.GetValueOrDefault(s,""),StringComparer.Ordinal),doc.Terms,progress,contexts){Locale=session.SourceLocale,LocaleGeneration=ObserveLocale(),Lookahead=lookahead,Slots=sources.Where(reportedSlots.ContainsKey).ToDictionary(k=>k,k=>reportedSlots[k],StringComparer.Ordinal),SourcePaths=sources.ToDictionary(s=>s,s=>sourcePaths.GetValueOrDefault(s,foreground?"bridge.visible":"catalog"),StringComparer.Ordinal)});
            }
            foreach(var waiting in awaitingNames)if(waiting.Foreground)visible.Enqueue(waiting.Source);else backlog.Enqueue(waiting.Source);
            // Dispatch current-screen work and apply ready results before
            // asking for another directory page. Pace pages without starving
            // them while the foreground is active; an in-flight IPC request
            // itself is still serialized by the connection.
        }
    }
}
