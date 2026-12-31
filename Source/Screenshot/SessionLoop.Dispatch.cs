namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private readonly Dictionary<string,GameScreenBatch> screenBatches=new(StringComparer.Ordinal);
        private GameBatchPolicy? backgroundPolicy;
        private GameBatchPolicy BackgroundBatch=>backgroundPolicy??=GameBatchPolicy.For(session.cacheSettings,background:true);
        private Queue<string>? wordRepairs;
        private List<string> TakeWordRepairs()
        {
            var batch=new List<string>();
            if(wordRepairs is {Count:0} || jobs.Any(j=>j.Lookahead) || !extractionLoaded
                || !session.localeTranslations.IsDefault(session.SourceLocale) || nativeMissing!=null)return batch;
            var doc=session.EffectiveWorkspace();
            bool AttestedPrefix(string word,string rendered)
            {
                int matches=0;
                foreach(var key in session.cache.Keys)
                {
                    if(key.Length>80 || !key.StartsWith(word+" ",StringComparison.Ordinal))continue;
                    if(session.ReadFormatOwner(key,doc)?.StartsWith(rendered,StringComparison.Ordinal)==true && ++matches==2)return true;
                }
                return false;
            }
            ILookup<string,string>? headings=null;
            IEnumerable<string> Siblings(string body)
            {
                headings??=session.cache.Keys.Where(k=>k.Length<=240 && k.IndexOf('\n') is >=3 and <=24)
                    .ToLookup(k=>k[(k.IndexOf('\n')+1)..],k=>k[..k.IndexOf('\n')],StringComparer.Ordinal);
                return headings[body];
            }
            bool ObservedRepair(string source,string text)=>
                UntranslatedGameWords.IncompletePairedLabel(source,text,k=>session.ReadFormatOwner(k,doc),session.fieldFormats.ProtectedWords,AttestedPrefix)
                || UntranslatedGameWords.IncompleteHeading(source,text,k=>session.ReadFormatOwner(k,doc),session.fieldFormats.ProtectedWords,Siblings,AttestedPrefix);
            bool NeedsRepair(string source)=>!doc.Manual.ContainsKey(source) && !doc.ManualBySource.Values.Any(group=>group.Manual.ContainsKey(source)) && !doc.Requests.ContainsKey(source)
                && session.cache.TryGetValue(source,out var text) && session.nativeGlossary.Matches(source,text,doc.Terms)
                && (session.fieldFormats.HasCorroboratedUntranslatedLabel(source,k=>session.ReadFormatOwner(k,doc))
                    || ObservedRepair(source,text));
            wordRepairs??=new Queue<string>(session.cache.Keys.Where(NeedsRepair).Order(StringComparer.Ordinal));
            int remaining=wordRepairs.Count,chars=0;
            while(remaining-->0 && wordRepairs.TryPeek(out var next)&&BackgroundBatch.Fits(batch.Count,chars,next)&&wordRepairs.TryDequeue(out var source))
            {
                if(!observed.Contains(source) && !readOnlySources.Contains(source)
                    && session.cache.TryGetValue(source,out var cachedPair)
                    && ObservedRepair(source,cachedPair))
                {
                    wordRepairs.Enqueue(source);
                    continue;
                }
                if(!MayTranslate(source))
                {
                    if(remainingDesktop is {Count:>0})wordRepairs.Enqueue(source);
                    continue;
                }
                if(active.Contains(source)||session.failures.ContainsKey(source)||!NeedsRepair(source))continue;
                active.Add(source);forced.Add(source);batch.Add(source);chars+=GameBatchPolicy.Weight(source);
            }
            return batch;
        }
        private bool openingAheadDispatched;
        private bool SplitOpeningLine()
        {
            // A cold script preview may include the first line, subsequent
            // pages and several choices. Allow one independent opening line
            // per session, only for proven ahead text and never for a menu.
            if(openingAheadDispatched||seenDialogue||!reportsCurrentDialogue||upcoming.Count<2)return false;
            var lead=upcoming.Peek();
            // A verified scenario hint has at most two lines. A slow second
            // request must not delay the first just because both arrived together.
            if(session.connection is ArtemisLiveConnection)
                return aheadObserved.Contains(lead)&&session.FindChoices(lead)==null;
            if(upcoming.Count<3)return false;
            if(!aheadObserved.Contains(lead)||session.FindChoices(lead)!=null)return false;
            var text=lead.AsSpan().TrimEnd();
            return text.Length>=3 && text[^1] is '.' or '?' or '!' or '。' or '？' or '！' or '…' or '」' or '』' or '”';
        }
        private async Task DispatchBatchesAsync(Dictionary<string,string> updates, List<string> currentPriority)
        {
            // A later draw of a failed line gets a new renderer deadline.
            // The original failure may already have scheduled a retry, so
            // there may be no new result to wake this particular page.
            // A ready or in-flight translation must still get its chance.
            if(session.connection is IScriptTranslationActivity script)
                foreach(string source in currentPriority)
                    if(session.failures.TryGetValue(source,out var pending)&&!active.Contains(source)&&
                       !updates.ContainsKey(source)&&!session.provisional.Contains(source)&&
                       !session.TryNativeUnwrapped(source,out _)&&!session.displayCache.ContainsKey(source))
                        script.RetryScheduled(epoch,source,pending.Due);
            if(session.failures.Scheduled!=0)
            {
                // Do not make a reappearing line wait for a full rotation of
                // a large failed catalogue. Both lanes still check backoff,
                // provider state, cached translations and in-flight requests.
                var now=DateTime.UtcNow;
                foreach(string source in currentPriority)
                    if(session.failures.TryGetValue(source,out var retry)&&retry.Due<=now&&!active.Contains(source)&&MayTranslate(source))
                        visible.Enqueue(source);
                foreach(string source in session.failures.Due(now,2*ForegroundQueue.PreviewLimit))
                {
                    if(active.Contains(source)||visible.Contains(source)||upcoming.Contains(source))continue;
                    bool onScreen=observed.Contains(source)||readOnlySources.Contains(source);
                    if(!onScreen&&upcoming.Count>=ForegroundQueue.PreviewLimit||!MayTranslate(source))continue;
                    if(onScreen)visible.Enqueue(source);
                    else upcoming.Enqueue(source);
                }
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
            var awaitingNames=new List<(string Source,bool Foreground,bool Preview)>();
            // A first poll or locale change can make an already-completed
            // catalogue ready for admission on the next worker turn. Keep
            // processing this receipt and its one-shot texts normally, but
            // don't start a redundant provider job ahead of that cache lookup.
            // An unfinished scan does not hold visible translation work.
            if(session.AllowProvider&&session.characterRuntimeNegotiated&&session.characterRuntime is not null)
                await session.characterRuntime.Advance(session.providerPause.Reconnecting||session.providerPause.Blocked(DateTime.UtcNow)?0:Math.Max(0,4-jobs.Count-(visible.Count>0?1:0)-(upcoming.Count>0?1:0)));
            bool ai=!FreeTranslationProfiles.IsFree(session.cacheSettings.TranslationProviderKind);
            foreach(var key in screenBatches.Keys.Where(key=>!visible.Contains(key)).ToArray())screenBatches.Remove(key);
            if(ai&&currentPriority.Count>1&&visible.Count>0){
                var screen=currentPriority.Distinct(StringComparer.Ordinal).ToArray();
                var batch=new GameScreenBatch(screen,session.batchSettings);
                foreach(string source in screen)if(visible.Contains(source))screenBatches[source]=batch;
            }
            bool drainVisible=visible.Count>4;
            while(session.AllowProvider&&jobs.Count+(session.characterRuntime?.ActiveCount??0)<4&&!session.providerPause.Blocked(DateTime.UtcNow)&&(extractionLoaded||!extractionTask.IsCompleted))
            {
                // Check connectivity with one real pending line. Do not turn
                // the first screen after an outage into a multi-line probe.
                bool probing=session.providerPause.Reconnecting;
                var work=probing||visible.Count>0?new List<string>():TakeWordRepairs();
                bool repairingWords=work.Count>0;
                bool foreground=false,lookahead=repairingWords;
                // A Ren'Py menu can expose many short labels at once. Group the
                // already-queued labels without delaying the first request.
                bool reserveAhead=!probing&&upcoming.Count>0&&!jobs.Any(j=>j.Lookahead)&&jobs.Count+(session.characterRuntime?.ActiveCount??0)>=3&&
                    !currentPriority.Any(visible.Contains);
                int visibleLimit=probing||visible.Count>0&&currentPriority.FirstOrDefault()==visible.Peek()?1:
                    drainVisible?8:Math.Clamp(session.options.ForegroundBatchSize,1,8);
                var page=!probing&&!repairingWords&&visible.Count>0&&visible.Peek()!=authoredPage?screenBatches.GetValueOrDefault(visible.Peek()):null;
                int used=0;
                while(!repairingWords&&!reserveAhead&&visible.Count>0&&(page!=null||work.Count<visibleLimit&&work.Sum(s=>s.Length)<2400))
                {
                    // Retry a failed visible item alone so one malformed
                    // batch response cannot repeatedly hold the whole menu.
                    if(work.Count>0&&(session.failures.ContainsKey(visible.Peek())||session.FindChoices(work[0])!=null||session.FindChoices(visible.Peek())!=null))break;
                    if(work.Count>0&&page!=null&&(!ReferenceEquals(page,screenBatches.GetValueOrDefault(visible.Peek()))||!page.Fits(used,visible.Peek())))break;
                    var source=visible.Dequeue();screenBatches.Remove(source);
                    if(session.AwaitDisplayProof(source)){waitingForDisplayProof.Add(source);continue;}
                    if(nativeMissing is null&&terminology.IsPreparing(source,session.cacheSettings)){awaitingNames.Add((source,true,false));continue;}
                    if(MayTranslate(source)&&NeedsTranslation(source)&&(!session.failures.TryGetValue(source,out var failure)||failure.Due<=DateTime.UtcNow)&&active.Add(source)){work.Add(source);used+=GameScreenBatch.Cost(source);foreground=true;if(session.failures.ContainsKey(source))break;}
                }
                if(work.Count==0)
                {
                    page=null;
                    if(jobs.Count(j=>!j.Foreground)>=3||upcoming.Count==0&&(reserveAhead||jobs.Count(j=>!j.Foreground&&!j.Lookahead)>=2))break;
                    if(upcoming.Count==0&&ScriptCatalog&&!DesktopReady)break;
                    bool takeAhead=upcoming.Count>0;
                    bool separate=takeAhead&&!probing&&SplitOpeningLine();
                    if(takeAhead)openingAheadDispatched=true;
                    int chars=0;
                    while((takeAhead?upcoming.Count>0:backlog.Count>0)&&work.Count<(probing||separate?1:BackgroundBatch.Limit))
                    {
                        var next=upcoming.Count>0?upcoming.Peek():backlog.Peek();
                        if(!BackgroundBatch.Fits(work.Count,chars,next))break;
                        bool singleRetry=session.failures.TryGetValue(next,out var retry)&&TranslationAttemptStatus.RetryIndividually(retry.Code);
                        if(work.Count>0&&(singleRetry||session.FindChoices(work[0])!=null||session.FindChoices(next)!=null))break;
                        bool fromLookahead=upcoming.Count>0;
                        var source=fromLookahead?upcoming.Dequeue():backlog.Dequeue();
                        if(session.AwaitDisplayProof(source)){waitingForDisplayProof.Add(source);continue;}
                        if(terminology.IsPreparing(source,session.cacheSettings)){awaitingNames.Add((source,false,fromLookahead));continue;}
                        if(!MayTranslate(source)||!NeedsTranslation(source)||session.failures.TryGetValue(source,out var failure)&&failure.Due>DateTime.UtcNow||!active.Add(source))continue;
                        lookahead|=fromLookahead;work.Add(source);chars+=GameBatchPolicy.Weight(source);if(singleRetry)break;
                    }
                }
                if(work.Count==0){if(reserveAhead&&visible.Count>0&&upcoming.Count==0)continue;break;}
                var choice=repairingWords?null:session.FindChoices(work[0]);
                if(!probing&&choice is not null&&work[0]!=authoredPage)
                    foreach(string option in choice.Options)
                        if(ReferenceEquals(session.FindChoices(option),choice)&&
                            (foreground?(page!=null?page.Fits(used,option):work.Count<8):BackgroundBatch.Fits(work.Count,work.Sum(GameBatchPolicy.Weight),option))&&
                            MayTranslate(option)&&NeedsTranslation(option)&&!session.AwaitDisplayProof(option)&&!terminology.IsPreparing(option,session.cacheSettings)&&
                            (!session.failures.TryGetValue(option,out var retry)||retry.Due<=DateTime.UtcNow)&&active.Add(option)){work.Add(option);used+=GameScreenBatch.Cost(option);}
                var sources=work.ToArray();if(lookahead)outcomes.Ahead(sources);session.latency.Dispatched(sources);session.pageEvidence.SetLane(sources,foreground?"live":lookahead?"ahead":"background");var jobCancellation=CancellationTokenSource.CreateLinkedTokenSource(session.lifetime.Token);var progress=new RpgTranslationBatchProgress();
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
                var bypassTemplates=sources.Where(s=>forced.Contains(s)||session.decorations.IsAuthored(s)).ToHashSet(StringComparer.Ordinal);
                var familyExamples=sources.SelectMany(source=>session.fieldFormats.FamilyExamples(source,s=>session.ReadFormatOwner(s,doc))).DistinctBy(pair=>pair.Key).Take(4).ToArray();
                var wordReferences=sources.SelectMany(s=>UntranslatedGameWords.References(s,k=>session.ReadFormatOwner(k,doc),session.fieldFormats.ProtectedWords))
                    .GroupBy(p=>p.Key,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First().Value,StringComparer.Ordinal);
                var replyTurn=foreground&&sources.Length==1&&session.connection is IScriptTranslationActivity bridge
                    ?bridge.PendingTurn(epoch,sources[0]):null;
                Task<string> Provider(string prompt,ApiSettings settings,CancellationToken token)
                {
                    settings=UntranslatedGameWords.WithReferences(settings,wordReferences);
                    if(page!=null)settings=page.WithReferences(settings,prompt);
                    settings=TranslationFieldFormats.WithFamilyExamples(settings,familyExamples);
                    settings=session.characters.WithProtagonistHint(settings,sources,contexts.Keys.ToHashSet(StringComparer.Ordinal));
                    async Task<string> Call(){
                        progress.BeginProvider();
                        bool received=false;
                        try{
                            var lane=foreground?FreeServiceTraffic.Lane.Current:lookahead?FreeServiceTraffic.Lane.Upcoming:FreeServiceTraffic.Lane.Background;
                            var result=await session.latency.MeasureAsync(TranslationLatency.Stage.Provider,()=>FreeServiceTraffic.Run(lane,()=>Interlocked.Increment(ref session.providerRequests[(int)lane]),()=>TranslationFlightPool.Shared.Request(session.translate,prompt,choice?.WithContext(settings)??settings,token,outcomes.Request),replyTurn));
                            received=true;
                            if(!string.IsNullOrWhiteSpace(result))session.openingFailed=false;
                            return result;
                        }catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
                        catch{session.openingFailed=true;throw;}
                        finally{progress.EndProvider(received);}
                    }
                    return foreground?CatalogApiDispatch.WithCurrentPriority(()=>session.latency.MeasureAsync(TranslationLatency.Stage.ForegroundProvider,Call)):Call();
                }
                if(session.providerPause.BeginProbe())session.providerProbe=progress;
                jobs.Add(new(sources,RpgTranslationBatch.TranslateBudgeted(sources,prompts.Single,prompts.Batch,Provider,jobCancellation.Token,session.UsesRenpy,session.options.Syntax,doc.Terms,session.templates,progress:progress,bypassTemplates:bypassTemplates,dialogueContexts:contexts,standalone:s=>TranslationWorkspaceStore.WithTerms(doc,[s],currentSingle,currentBatch,session.options.Syntax),retryNamesSeparately:true,knownPages:knownPages,budget:session.requestBudget),foreground,jobCancellation,sources.ToDictionary(s=>s,s=>doc.Requests.GetValueOrDefault(s,""),StringComparer.Ordinal),doc.Terms,progress,contexts){Locale=session.SourceLocale,LocaleGeneration=ObserveLocale(),Lookahead=lookahead,Slots=sources.Where(reportedSlots.ContainsKey).ToDictionary(k=>k,k=>reportedSlots[k],StringComparer.Ordinal),SourcePaths=sources.ToDictionary(s=>s,s=>sourcePaths.GetValueOrDefault(s,foreground?"bridge.visible":"catalog"),StringComparer.Ordinal)});
            }
            foreach(var waiting in awaitingNames)
                if(waiting.Foreground)visible.Enqueue(waiting.Source);
                else if(waiting.Preview)upcoming.Enqueue(waiting.Source);
                else backlog.Enqueue(waiting.Source);
            // Dispatch current-screen work and apply ready results before
            // asking for another directory page. Pace pages without starving
            // them while the foreground is active; an in-flight IPC request
            // itself is still serialized by the connection.
        }
    }
}
