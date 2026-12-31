using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private long componentFieldHits,hostFieldHits;
        private readonly HashSet<string> spokenMenuHomonyms=new(StringComparer.Ordinal);
        private readonly UnrealWidgetTextGrowth widgetGrowth=new();
        private readonly Dictionary<string,string> revealSlots=new(StringComparer.Ordinal);
        private readonly Dictionary<string,int> fieldFallbacks=new();
        private readonly List<string> fieldSamples=[];
        private readonly Dictionary<string,(string Locale,string[] Words,long Started)> waitingFields=new(StringComparer.Ordinal);
        private readonly HashSet<string> fieldAttempts=new(StringComparer.Ordinal);
        private void AwaitArguments(string source)
        {
            if(waitingFields.Count>=128||fieldAttempts.Count>=4096||fieldAttempts.Contains(source)||HasTranslation(source)||!session.AllowProvider
                ||session.options.CacheScope!=TranslationCacheScope.Native||session.EffectiveContext(source)!=null)return;
            var words=session.fieldFormats.MissingArguments(source,s=>session.ReadFormatOwner(s,session.workspaceDocument));
            if(words.Length==0||!words.All(RuntimeAllowed)||session.fieldArguments.Count+words.Length>512)return;
            fieldAttempts.Add(source);waitingFields[source]=(session.SourceLocale,words,Environment.TickCount64);
            foreach(string word in words){
                session.fieldArguments.TryAdd((session.SourceLocale,word),0);readOnlySources.Add(word);
                if(NeedsTranslation(word))visible.Enqueue(word);
            }
        }
        private void ResumeFields(Dictionary<string,string> updates)
        {
            foreach(var (source,work) in waitingFields.ToArray()){
                if(work.Locale!=session.SourceLocale){waitingFields.Remove(source);fieldAttempts.Remove(source);continue;}
                if(session.TryNative(source,out var text)){
                    waitingFields.Remove(source);updates[source]=text;
                    System.Threading.Interlocked.Increment(ref session.formatRevision);
                }
                else if(Environment.TickCount64-work.Started>5000||work.Words.Any(session.failures.ContainsKey))
                {waitingFields.Remove(source);visible.Enqueue(source);}
            }
        }
        private void QueueVisible(string text)
        {
            string reason;
            if(!NeedsTranslation(text)){
                if(session.catalogueMenuOptions.Contains(text))reason="catalogueMenuOption";
                else if(userSkipped.Contains(text))reason="userSkipped";
                else if(!session.AllowProvider)reason="providerDisabled";
                else if(!RuntimeFragmentAllowed(text))reason="fragment";
                else reason="alreadyTranslated";
            }else if(active.Contains(text))reason="requestInFlight";
            else if(session.failures.ContainsKey(text))reason="previousFailure";
            else if(!visible.Enqueue(text))reason="alreadyQueued";else {session.presentation.Step("queued",text);
                session.lineHistory.Note(text,session.providerPause.Blocked(DateTime.UtcNow)?LineState.Waiting:LineState.Queued);return;}
            if(reason=="userSkipped"||reason=="catalogueMenuOption")session.lineHistory.Note(text,LineState.Skipped);
            else if(reason=="providerDisabled")session.lineHistory.Note(text,LineState.Disabled);
            else if(reason=="fragment")session.lineHistory.Note(text,LineState.Filtered);
            session.presentation.NotSent(reason,text);
        }
        private System.Text.Json.Nodes.JsonObject? desktopLookupReply;
        private HashSet<string> desktopLookupSources = new(StringComparer.Ordinal);
        private int desktopLookupRevision;

        private void AnswerDesktopLookups(JsonElement poll, Dictionary<string,string> updates)
        {
            if (!session.UsesRenpy || !hasDesktopCatalog || !poll.TryGetProperty("desktopCandidates", out var candidates)
                || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() > 24) return;
            var rows = new System.Text.Json.Nodes.JsonArray();
            foreach (var item in candidates.EnumerateArray())
            {
                if (!extractionLoaded || item.ValueKind != JsonValueKind.String || item.GetString() is not {Length: >0 and <=6000} source) continue;
                bool owned = desktopLookupSources.Contains(source);
                rows.Add(new System.Text.Json.Nodes.JsonArray(source, owned));
                if (owned && MayTranslate(source) && session.TryNative(source, out var target)) updates[source] = target;
            }
            desktopLookupReply = new() { ["epoch"]=epoch, ["revision"]=desktopLookupRevision, ["rows"]=rows };
        }

        private async Task<JsonElement> PollAsync()
        {
            // A stalled game request must not stall provider completions,
            // cache persistence or background catalogue translation. Exactly
            // one bridge operation is in flight; all queue mutations remain
            // on this worker and all replies are consumed before another send.
            if(!CatalogTurnDue&&pollWork is null&&applyWork is null&&catalogWork is null&&DateTime.UtcNow>=nextBridgeAttempt
                &&(DateTime.UtcNow>=nextPollAt||session.connection is IScriptTranslationActivity script&&script.Activity.IsCompleted)
                &&(!hasPoll||!jobs.Any(j=>j.HasResults)&&(!pendingWritebacks.Ready||DateTime.UtcNow>=nextPollAt.AddMilliseconds(150))))
            {pollWork=session.PollBridgeAsync(session.paintCatalog.NextBatch(RpgPredictionAllowed),desktopLookupReply);nextPollAt=DateTime.UtcNow.AddMilliseconds(!hasPoll||DateTime.UtcNow<fastPollUntil||jobs.Any(j=>j.Foreground)?50:100);}
            JsonElement poll=default;
            if(pollWork?.IsCompleted==true)
            {
                try{poll=await pollWork;hasPoll=true;bridgePaused=false;}
                catch(Exception ex)when(BridgeTemporarilyBusy(ex))
                {bridgePaused=true;nextBridgeAttempt=DateTime.UtcNow.AddMilliseconds(500);}
                finally{pollWork=null;}
            }
            return poll;
        }

        private async Task ObserveScreenAsync(JsonElement poll, Dictionary<string,string> updates, List<string> currentPriority)
        {
            if(poll.ValueKind==JsonValueKind.Object)
            {
            catalogNeedsPoll=false;
            ResumeFields(updates);
            int polledEpoch=poll.GetProperty("epoch").GetInt32();
            if(session.UsesWolf)ReadWolfMenu(poll);
            if(poll.TryGetProperty("fieldHits",out var hits)&&hits.TryGetInt64(out var total)&&total>=0)
                componentFieldHits=Math.Max(componentFieldHits,total);
            if(epoch!=polledEpoch)
            {
                ResetConfirmingAnswers();
                foreach(var pair in session.refusedPairs)
                    if(pair.Value.Epoch!=polledEpoch)session.refusedPairs.TryRemove(pair);
                if(polledEpoch!=session.bridgePrepareEpoch)session.deliveredText.Clear();
                revealSlots.Clear();visibleStability.Clear();observedStability.Clear();readOnlyStability.Clear();reportedSlots.Clear();
                remoteCatalogRevision=-1;
                session.characters.BeginSession();
                session.dialogueContexts.Clear();
                if(extractionLoaded)session.dialogueContexts.ReadCatalog(extraction,session.cacheSettings,session.roleBlockedSources);
                pendingWritebacks.Clear();session.lineHistory.Reset();
                System.Threading.Volatile.Write(ref session.runtimeLines,[]);
                if(remote&&epoch>=0)
                {
                    _=session.CheckEntryCatalog();
                    foreach(var job in jobs.Where(j=>!j.Foreground&&!j.PendingSources.Any(s=>observed.Contains(s)||aheadObserved.Contains(s))))job.Cancellation.Cancel();
                    catalog.Clear();session.ClearPaintCatalog();session.selectedCatalogueSources.Clear();backlog.Clear();waitingCatalog.Clear();cachedCatalogUpdates.Clear();completedCatalog.Clear();
                    discoveredCatalog.Clear();deferredCatalog.Clear();cacheableResources.Clear();excludedResources.Clear();remoteActiveSources.Clear();remoteSelectedResourceSources.Clear();
                    remoteOrigins=new();
                    declaredLanguageSkipped=0;languageExcluded.Clear();language.ResetCatalogEvidence();session.coverage.ResetCatalog();
                }
                // Readback belongs to one bridge generation. An older
                // control/font receipt cannot describe the rebuilt scene.
                session.writebacksConfirmed=session.writebacksFailed=session.nativePreprocessorHits=null;
                session.activeRenderedBindings=session.activeCachedWaitingBindings=null;
                session.nativeCapturedTexts=session.nativeBindings=session.lastVerifiedBindings=session.nativeWritebackPending=null;
                session.fontBlockedBindings=session.revealingBindings=session.fontsOwned=null;
                session.fontRuntimeStatus=new();
                session.nativeCaptureSemantics=session.fontStatus="unknown";runtimeWarning="";sourceDiagnostics=null;
                // A cursor belongs to one bridge generation. A rebuilt or
                // smaller catalogue must start at zero; cached translations
                // stay reusable and AddCatalog deduplicates earlier pages.
                catalogCursor=0;session.remoteOriginsIndexed=false;catalogDone=!remote;remoteScan=new(!remote,0);catalogFailures=0;remoteFailed=false;nextCatalogPoll=DateTime.MinValue;
                catalogScanning=false;catalogTotal=0;catalogSkipped=0;remoteCatalogScanWork=0;nextCatalogProgressLog=0;
                // A new bridge epoch invalidates its cache acceptance. An
                // incremental poll may not repeat old source events.
                foreach(string source in catalog.Concat(observed).Concat(aheadObserved))
                    if(session.TryNative(source,out var cached)&&MayTranslate(source))cachedCatalogUpdates[source]=cached;
            }
            if(epoch!=polledEpoch){pace.Reset();upcoming.Clear();}
            epoch=polledEpoch;
            bulkCatalogPages=session.UsesRenpy && poll.TryGetProperty("bulkCatalogPages",out var bulk) && bulk.ValueKind==JsonValueKind.True;
            AnswerDesktopLookups(poll,updates);
            sourceDiagnostics=SourceDiagnostics179.Read(poll,epoch);
            if(session.connection is UnrealTranslationConnection unreal)
            {
                var visible=UnrealDiagnosticHistory.Visible(sourceDiagnostics,text=>ProblemRecordStore.Scrub(text,session.cacheSettings.ApiKey));
                session.pageEvidence.SetUnrealVisible(visible);
                if(visible.Length>0)
                {
                    unrealHistory??=new UnrealDiagnosticHistory(unreal.SessionFolder);
                    unrealHistory.Observe(visible);
                }
            }
            if(session.options.RemoteActiveSources)ObserveCatalogRevision(RemoteCatalogRevision.Read(poll));
            if(session.characterRuntimeNegotiated)session.characterRuntime?.Observe(poll,epoch,session.connection is UnrealTranslationConnection);
            ReadDialogueContexts(poll);
            session.ReadWritebackCounts(poll);
            if(poll.TryGetProperty("runtimeWarning",out var runtimeNote)&&runtimeNote.ValueKind==JsonValueKind.String)
                runtimeWarning=SafeDiagnosticOutput.Summary(runtimeNote.GetString()??"");
            var currentTexts=poll.GetProperty("texts").EnumerateArray().Where(item=>item.ValueKind==JsonValueKind.String)
                .Select(item=>item.GetString()!).Where(text=>!string.IsNullOrWhiteSpace(text)&&text.Length<=6000&&!text.Contains('\0')).Distinct(StringComparer.Ordinal).ToArray();
            AddConfirmedDisplayCandidates(poll,ref currentTexts);
            if(currentTexts.Length>0)fastPollUntil=DateTime.UtcNow.AddMilliseconds(750);
            if(blueprintWaiting.Count>0 && poll.TryGetProperty("blueprintDisplayed",out var confirmedBlueprints) && confirmedBlueprints.ValueKind==JsonValueKind.Array)
                foreach(var source in confirmedBlueprints.EnumerateArray().Take(64))
                    if(source.ValueKind==JsonValueKind.String && source.GetString() is {} key)blueprintWaiting.Remove(key);
            string currentMessage=poll.TryGetProperty("currentMessage",out var messageValue)&&messageValue.ValueKind==JsonValueKind.String&&
                messageValue.GetString() is {Length:>0 and <=6000} page?page:"";
            if(poll.TryGetProperty("sourceSlots",out var slots)&&slots.ValueKind==JsonValueKind.Object)
                foreach(var pair in slots.EnumerateObject().Take(128))
                    if(pair.Name.Length is >0 and <=6000&&pair.Value.ValueKind==JsonValueKind.String&&pair.Value.GetString() is {} slot&&DialoguePresentation.PathName(slot)){
                        reportedSlots[pair.Name]=slot;
                        foreach(var job in jobs)if(job.Slots.GetValueOrDefault(pair.Name)!=slot)job.Growth.Remove(pair.Name);
                    }
            ReadWatchedRows(poll);
            var paintAhead=ReadPaintPrefixes(poll,ref currentMessage,ref currentTexts);
            session.presentation.Read(poll);
            try{session.pageEvidence.Poll(poll);}catch(Exception ex){AppLog.Write("translation","page-evidence "+ex.GetType().Name);}
            if(poll.TryGetProperty("growthEvidence",out var witnesses)&&witnesses.ValueKind==JsonValueKind.Array)
                foreach(var witness in witnesses.EnumerateArray().Take(128)){
                    if(witness.ValueKind!=JsonValueKind.Object||!witness.TryGetProperty("before",out var before)||before.ValueKind!=JsonValueKind.String||
                       !witness.TryGetProperty("after",out var after)||after.ValueKind!=JsonValueKind.String||
                       !witness.TryGetProperty("slot",out var slot)||slot.ValueKind!=JsonValueKind.String)continue;
                    string prefix=before.GetString()!,longer=after.GetString()!,place=slot.GetString()!;
                    if(!DialoguePresentation.PathName(place)||prefix.Length==0||longer.Length>6000||longer.Length<=prefix.Length||!longer.StartsWith(prefix,StringComparison.Ordinal))continue;
                    if(prefix==currentMessage||catalog.Contains(prefix)||reportedSlots.GetValueOrDefault(prefix)!=place)continue;
                    visibleStability.SawGrowth(prefix);readOnlyStability.SawGrowth(prefix);observedStability.SawGrowth(prefix);
                    currentTexts=currentTexts.Where(s=>s!=prefix).ToArray();visible.Remove(prefix);
                    foreach(var job in jobs.Where(j=>j.Slots.GetValueOrDefault(prefix)==place&&j.PendingSources.Contains(prefix,StringComparer.Ordinal)))job.Growth.TryAdd(prefix,(place,longer));
                }
            if(currentMessage.Length>0){
                if(poll.TryGetProperty("currentPaintSlot",out var slot)&&slot.ValueKind==JsonValueKind.String&&slot.GetString() is {} location&&DialoguePresentation.PathName(location))
                    reportedSlots[currentMessage]=location;
                else reportedSlots.Remove(currentMessage);
                foreach(var job in jobs)job.Growth.Remove(currentMessage);
            }
            session.sightings.Enter(currentMessage,session.workspaceDocument,source=>session.TryNativeUnwrapped(source,out var value)?value:TranslationGlossary.Exact(source,session.workspaceDocument.Terms));
            if(currentMessage.Length>0){lastDialogue=Environment.TickCount64;seenDialogue=true;}
            if(currentMessage.Length>0&&currentMessage!=authoredPage)session.presentation.Step("message",currentMessage);
            if(currentMessage.Length is >0 and <=360&&LanguageOptionNames.AmbiguousChoice(TranslationLanguagePolicy.Plain(currentMessage)))
                spokenMenuHomonyms.Add(currentMessage);
            bool changedPage=currentMessage.Length>0&&currentMessage!=authoredPage;
            authoredPage=currentMessage;
            if(Environment.TickCount64>=nextSightingsFlush){session.sightings.Flush(session.workspace);nextSightingsFlush=Environment.TickCount64+5000;}
            reportsCurrentDialogue=messageValue.ValueKind==JsonValueKind.String;
            if(currentMessage.Length>0){sourcePaths[currentMessage]="message.current";}
            if(poll.TryGetProperty("sourcePaths",out var signalsBySource)&&signalsBySource.ValueKind==JsonValueKind.Object)
                foreach(var item in signalsBySource.EnumerateObject().Take(128))
                    if(item.Name.Length<=6000&&item.Value.ValueKind==JsonValueKind.String&&item.Value.GetString() is {} path&&DialoguePresentation.PathName(path))
                        sourcePaths[item.Name]=path;
            session.openingKeep=currentMessage.Length>0&&(userSkipped.Contains(currentMessage)||!language.AllowsVisibleText(currentMessage)||session.catalogueMenuOptions.Contains(currentMessage))?currentMessage:"";
            bool CompleteSource(string text)=>catalog.Contains(text)||aheadObserved.Contains(text)||session.catalogueMenuOptions.Contains(text);
            long pollTime=Environment.TickCount64;
            // A locale transition can cancel a request after the bridge's one-shot
            // event. Its still-visible authored page remains eligible for a retry.
            if(currentMessage.Length>0&&!observed.Contains(currentMessage)&&!active.Contains(currentMessage))
                currentTexts=currentTexts.Append(currentMessage).ToArray();
            if(sourceDiagnostics is {Supported:true} evidence)
            {
                var rawReadOnly=poll.TryGetProperty("readOnlyTexts",out var rows) && rows.ValueKind==JsonValueKind.Array
                    ?rows.EnumerateArray().Where(r=>r.ValueKind==JsonValueKind.String).Select(r=>r.GetString()!).Take(128):[];
                foreach(var prefix in widgetGrowth.Advance(evidence,currentTexts.Concat(rawReadOnly)))
                {
                    if(prefix==currentMessage || CompleteSource(prefix) || discoveredCatalog.Contains(prefix))continue;
                    visibleStability.SawGrowth(prefix);observedStability.SawGrowth(prefix);readOnlyStability.SawGrowth(prefix);
                }
            }
            bool Reveal(string text)
            {
                bool grew=false;
                if(reportedSlots.TryGetValue(text,out var slot))
                {
                    grew=revealSlots.TryGetValue(slot,out var prior)&&prior.Length>0&&text.Length>prior.Length&&text.StartsWith(prior,StringComparison.Ordinal);
                    if(revealSlots.Count>4096)revealSlots.Clear();
                    revealSlots[slot]=text;
                }
                return !CompleteSource(text)&&!discoveredCatalog.Contains(text)&&
                    session.decorations.IsReveal(text,grew)&&!session.TryManual(text,session.workspaceDocument,out _);
            }
            bool ReadBack(string text)=>session.deliveredText.ContainsKey(DisplayBoundaryAliases.Key(text))&&
                !CompleteSource(text)&&!discoveredCatalog.Contains(text)&&!session.decorations.IsAuthored(text)&&
                !session.TryManual(text,session.workspaceDocument,out _);
            var beforeStability=currentTexts;
            currentTexts=visibleStability.Read(currentTexts,currentMessage,CompleteSource,pollTime,discoveredCatalog.Contains);
            foreach(string held in beforeStability.Except(currentTexts,StringComparer.Ordinal))session.presentation.NotSent("visibleStability",held);
            currentTexts=currentTexts.Where(text=>{
                if(ReadBack(text)){session.presentation.NotSent("readBack",text);return false;}
                if(Reveal(text)){session.presentation.NotSent("growingPrefix",text);return false;}
                return true;
            }).ToArray();
            if(currentMessage.Length>0)currentPriority.Add(currentMessage);
            currentPriority.AddRange(currentTexts);
            string Observation(string text)=>session.decorations.Find(text) is {Boundary:true} match&&catalog.Contains(match.Source)?match.Source:text;
            foreach(string text in currentTexts){string owner=Observation(text);session.coverage.Observe(owner);session.preloadObservations.Observe(owner);}
            var painted=poll.TryGetProperty("observedDisplay",out var drawn)&&drawn.ValueKind==JsonValueKind.Array?
                drawn.EnumerateArray().Take(256).Where(i=>i.ValueKind==JsonValueKind.String).Select(i=>i.GetString()!)
                    .Where(s=>s.Length is >0 and <=6000):Enumerable.Empty<string>();
            painted=painted.Where(t=>!ReadBack(t));
            // Exact Electron cache hits never enter the translation request
            // queue. Count the original that was painted, without resending it.
            if(session.options.Adapter==ElectronDialogueCatalog.Id)
            {
                foreach(string source in painted)
                {
                    session.coverage.Observe(Observation(source));
                    session.preloadObservations.Observe(Observation(source));
                }
            }
            else foreach(string source in observedStability.Read(painted,currentMessage,CompleteSource,pollTime,discoveredCatalog.Contains))session.preloadObservations.Observe(Observation(source));
            session.preloadObservations.Flush();
            string localeBeforePoll=session.SourceLocale;
            if(poll.TryGetProperty("activeTextLanguage",out var activeLocale)&&activeLocale.ValueKind==JsonValueKind.String)
                language.ObserveGameLocale(activeLocale.GetString());
            visiblePacks.Observe(currentTexts);
            language.ObserveRuntime(currentTexts.Where(text=>RpgTranslationText.HasTranslatableText(text,session.options.Syntax)));
            RefreshActiveCatalog();
            ObserveLocale();
            long PendingScriptPage(string source)=>
                source==currentMessage&&session.connection is IScriptTranslationActivity&&
                poll.TryGetProperty("galPage",out var ticket)&&ticket.ValueKind==JsonValueKind.Number&&
                ticket.TryGetInt64(out long number)&&number>0?number:0L;
            if(session.SourceLocale!=localeBeforePoll)
            {
                session.lineHistory.Reset();
                System.Threading.Volatile.Write(ref session.runtimeLines,[]);
                // Clear the bridge's previously primed pairs before this screen is refreshed.
                if(session.bridgeExactPrime)await session.PrepareBridgeAsync();
                foreach(var source in currentTexts)
                    if(session.TryNative(source,out var localized))updates[source]=localized;
                    // Persistent labels need their old translation cleared. A
                    // synchronous page is already waiting on its own reply.
                    // Sending an identity here would release it before the
                    // translation of the very line that confirmed the locale.
                    else if(PendingScriptPage(source)==0)updates[source]=source;
            }
            // Do not capture prefetch or the full directory. Keep the message
            // even when the bridge only supplied the source once.
            if(session.connection is IScriptTranslationActivity&&session.SourceLocale==localeBeforePoll&&
                poll.TryGetProperty("scriptReplies",out var replies)&&replies.ValueKind==JsonValueKind.Array)
            {
                string? returned=null;
                foreach(var item in replies.EnumerateArray().Take(TranslationLineHistory.Capacity))
                    if(item.ValueKind==JsonValueKind.Object&&item.TryGetProperty("Source",out var src)&&
                        src.ValueKind==JsonValueKind.String&&src.GetString() is {Length:>0 and <=6000} line&&
                        item.TryGetProperty("Translated",out var flag)&&flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        session.lineHistory.ScriptReply(line,flag.GetBoolean());
                        returned=flag.GetBoolean()?line:null;
                    }
                // A script page disappears from the poll immediately after the reply.
                // Refresh the review from that receipt, including cache hits, without
                // queuing it again or displacing a newer displayed source.
                if(returned!=null&&reportsCurrentDialogue&&currentPriority.Count==0&&
                   session.Lookup(returned) is {Length:>0} textReturned&&textReturned!=returned)
                    System.Threading.Volatile.Write(ref session.runtimeLines,
                        [new RuntimeTranslationLine(returned,textReturned,UiLanguage.Text("本次向脚本返回译文"))]);
            }
            if(reportsCurrentDialogue)session.lineHistory.Page(currentMessage);
            foreach(string text in currentTexts.Take(48))session.lineHistory.Observe(text);
            if(session.SourceLocale==localeBeforePoll)session.ReadMenuHits(poll);
            var reportedAhead=poll.TryGetProperty("ahead",out var ahead)&&ahead.ValueKind==JsonValueKind.Array?
                ahead.EnumerateArray().Where(item=>item.ValueKind==JsonValueKind.String).Select(item=>item.GetString()!)
                    .Where(s=>s.Length is >0 and <=6000).Take(128).ToArray():Array.Empty<string>();
            // Only this in-process adapter supplies a bounded table of proven
            // KAG bindings. Do not promote an arbitrary bridge's preview fields.
            HashSet<string>? captions=session.options.Adapter==KiriLivePatch.Id&&
                poll.TryGetProperty("captionHints",out var hints)&&hints.ValueKind==JsonValueKind.Array&&
                hints.GetArrayLength() is >0 and <=256?
                hints.EnumerateArray().Where(item=>item.ValueKind==JsonValueKind.String)
                    .Select(item=>item.GetString()!).ToHashSet(StringComparer.Ordinal):null;
            if(extractionLoaded&&pendingOrder is {IsCompletedSuccessfully:true} ready)
            {pageOrder=ready.Result;pendingOrder=null;}
            bool choicesVisible=poll.TryGetProperty("choices",out var choices)&&choices.ValueKind==JsonValueKind.Array&&choices.GetArrayLength()>0;
            bool liveBranch=reportedAhead.Length>0||nativeMissing!=null||choicesVisible;
            // Only discard speculative work. The visible queue and issued jobs
            // have independent acknowledgements, which must still be delivered.
            if(choicesVisible||localeBeforePoll!=session.SourceLocale)pace.Reset();
            if(localeBeforePoll!=session.SourceLocale)upcoming.Clear();
            else if(choicesVisible||changedPage&&reportsCurrentDialogue)upcoming.ClearPredictions();
            var pageStart=pageSignal.Anchor(extractionLoaded?pageOrder:null,!extractionLoaded||pendingOrder is {IsFaulted:false,IsCanceled:false},
                currentMessage,currentTexts,reportsCurrentDialogue,liveBranch,epoch,session.SourceLocale,pollTime);
            IEnumerable<string> PageHints()
            {
                // Live predictions include the chosen branch. Never append a
                // conflicting static guess. Only one current speaker can lead.
                if(pageStart==null||pageOrder==null)yield break;
                foreach(string following in pageOrder.Next(pageStart).Take(pace.Window(pageStart,pollTime,pageOrder)))
                {
                    if(!catalog.Contains(following)&&remainingDesktop!=null)AdmitDesktop(following);
                    if(!catalog.Contains(following)||!RpgPredictionAllowed(following))yield break;
                    yield return following;
                }
            }
            List<string>? latestPreview=null;
            if(nativeMissing is null)
                foreach(var text in (captions is null?reportedAhead:captions.Concat(reportedAhead))
                    .Concat(PageHints()).Concat(paintAhead).Distinct(StringComparer.Ordinal))
                {
                    if(string.IsNullOrWhiteSpace(text)||text.Length>6000||text.Contains('\0')||ReadBack(text)||!RuntimeAllowed(text)||!RpgPredictionAllowed(text))continue;
                    // Ahead events identify real writable sources, even before
                    // their controls become visible. Send existing translations
                    // through the same epoch/receipt path as newly translated ones.
                    // Keep this separate from visible-text statistics.
                    sourcePaths.TryAdd(text,"bridge.ahead");
                    if(aheadObserved.Add(text))ObserveNames([text]);writableSources.Add(text);deferredCatalog.Remove(text);
                    ReuseDisplayTranslation(text);
                    if(session.TryNative(text,out var cachedAhead))updates[text]=cachedAhead;
                    if(!NeedsTranslation(text)||active.Contains(text)||session.failures.ContainsKey(text))continue;
                    if(captions?.Contains(text)==true)upcoming.EnqueueBoundCaption(text);
                    else if((latestPreview?.Count??0)<ForegroundQueue.PreviewLimit)(latestPreview??=new()).Add(text);
                }
            // An empty poll is a delta, not a cancellation. A positive hint
            // moves the current branch in front of old, as yet unsent pages.
            if(latestPreview!=null)upcoming.PreferPreview(latestPreview);
            foreach(string source in currentPriority)upcoming.Remove(source);
            if(extractionLoaded&&catalogDone&&waitingCatalog.Count>0)
            {
                language.SelectCatalog(waitingCatalog);
                foreach(var text in waitingCatalog)AddCatalog(text);
                ObserveNames(waitingCatalog.Where(catalog.Contains));
                waitingCatalog.Clear();
            }
            foreach(var pair in cachedCatalogUpdates)updates[pair.Key]=pair.Value;
            cachedCatalogUpdates.Clear();
            void ReleaseFiltered(string source)
            {
                long number=PendingScriptPage(source);
                if(number>0&&session.connection is IScriptTranslationActivity activity&&
                   !active.Contains(source)&&!updates.ContainsKey(source))
                    activity.SkipUnsent(polledEpoch,number,source);
            }
            bool languageMenu=currentTexts.Any(TranslationLanguagePolicy.IsLanguageChoice);
            // The bridge has already observed these strings. Use a known decoration
            // below when available, but never wait for an index to translate the screen.
            foreach(var text in currentTexts)
            {
                // The authored message and an unrelated language label can share a poll.
                // Only sibling labels may borrow menu status from each other.
                if(text!=currentMessage&&languageMenu&&!spokenMenuHomonyms.Contains(text)&&LanguageOptionNames.AmbiguousChoice(TranslationLanguagePolicy.Plain(text))&&!session.TryManual(text,session.workspaceDocument,out _))
                {
                    session.lineHistory.Note(text,LineState.Skipped);session.presentation.NotSent("languageMenu",text);updates[text]=text;
                    continue;
                }
                sourcePaths.TryAdd(text,"bridge.texts");
                rawObserved.Add(text);
                if(!RpgTranslationText.HasTranslatableText(text,session.options.Syntax)){runtimeNonText.Add(text);session.lineHistory.Note(text,LineState.Filtered);session.presentation.NotSent("noTranslatableText",text);ReleaseFiltered(text);continue;}
                if(!language.AllowsVisibleText(text)||!catalog.Contains(text)&&!RuntimeAllowed(text)){runtimeExcluded.Add(text);session.lineHistory.Note(text,LineState.Filtered);session.presentation.NotSent("runtimeExcluded",text);ReleaseFiltered(text);continue;}
                // A live Gal renderer can deliver these unlabeled
                // Chinese pages while the game is expected to be Japanese.
                // Preserve existing translations, edits and explicit work.
                if(GalRuntime.Handles(session.options.Adapter)&&
                   GalDisplayLines.IsSimplifiedProse(text,session.cacheSettings.TargetLanguage)&&
                   !session.workspaceDocument.Requests.ContainsKey(text)&&
                   !session.TryNative(text,out _)&&
                   TranslationGlossary.Applicable(session.workspaceDocument.Terms,[text]).Count==0)
                {
                    session.lineHistory.Note(text,LineState.Skipped);
                    session.presentation.NotSent("alreadyTargetLanguage",text);
                    ReleaseFiltered(text);
                    continue;
                }
                writableSources.Add(text);
                deferredCatalog.Remove(text);
                if(session.decorations.Find(text) is {} alias && catalog.Contains(alias.Source) && !session.TryManual(text,session.workspaceDocument,out _))
                {
                    session.presentation.NotSent("decoratedSource",text);
                    if(session.TryNative(alias.Source,out var ownerText)){updates[text]=alias.Render(ownerText);continue;}
                    if(!decoratedWaiting.TryGetValue(alias.Source,out var views))decoratedWaiting[alias.Source]=views=new(StringComparer.Ordinal);
                    views.Add(text);
                    if(!active.Contains(alias.Source)&&NeedsTranslation(alias.Source))visible.Enqueue(alias.Source);
                    continue;
                }
                // The current bridge now recognizes this exact source. Reuse
                // its display translation through the normal validated apply
                // path; cache text itself never grants writeback authority.
                ReuseDisplayTranslation(text);
                if(!session.cache.ContainsKey(text) && TranslationGlossary.Exact(text,session.workspaceDocument.Terms) is {Length:>0} exact &&
                    session.TryManual(text,session.workspaceDocument,out var appliedTerm) && exact==appliedTerm)
                {
                    session.RememberNative(text,exact,true);
                    session.dirty=true;
                }
                if(observed.Add(text))
                {
                    outcomes.FirstDisplay(text,HasTranslation(text));
                    session.recentRuntimeSources.Enqueue(text);
                    if(session.recentRuntimeSources.Count>256)session.recentRuntimeSources.TryDequeue(out _);
                    ObserveNames([text]);
                    if(session.TryNative(text,out var reused))TrackReusedQuality(text,reused);
                    if(!catalog.Contains(text))additional.Add(text);
                    SetCompletion(text,Complete(text));
                }
                session.latency.ObserveVisible(text,HasTranslation(text),active.Contains(text));
                if(session.TryNative(text,out var cached))
                {
                    session.presentation.Step("cache",text);updates[text]=cached;
                    if(session.lineHistory.NeedsOrigin(text,cached))
                    {
                        var document=session.workspaceDocument;
                        var via=TranslationWorkspaceStore.Manual(document,text,session.options.Syntax,session.options.CatalogBoundOnly)!=null
                            ?LineOrigin.Manual:TranslationGlossary.Exact(text,document.Terms)==cached?LineOrigin.Glossary:LineOrigin.Cache;
                        session.lineHistory.Ready(text,cached,via);
                        if(pendingWritebacks.HasReceipt(text,cached))session.lineHistory.Delivery(text,cached,LineState.Accepted);
                    }
                }
                if(text.Any(char.IsDigit)&&!session.TryManual(text,session.workspaceDocument,out _)){
                    bool panel=text.Contains('\n');
                    if((panel||!session.cache.ContainsKey(text))&&session.FormatSource(text,session.workspaceDocument,panel,out _))hostFieldHits++;
                    else if(!HasTranslation(text)&&!session.cache.ContainsKey(text)){
                        string reason=panel?"incomplete-parts":TranslationFieldFormats.Analyze(text)==null?"unqualified-structure":"no-unambiguous-translation";
                        fieldFallbacks[reason]=fieldFallbacks.GetValueOrDefault(reason)+1;
                        if(fieldSamples.Count<5)fieldSamples.Add(SafeDiagnosticOutput.Redact(text)[..Math.Min(60,SafeDiagnosticOutput.Redact(text).Length)]);
                    }
                }
                AwaitArguments(text);QueueVisible(text);
            }
            // Read-only text translates while the session is enabled, even
            // if its window is closed. It remains separate from writeback.
            if(poll.TryGetProperty("readOnlyTexts",out var readOnly)&&readOnly.ValueKind==JsonValueKind.Array)
            {
                var current=readOnly.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String)
                    .Select(v=>v.GetString()!).Where(s=>!string.IsNullOrWhiteSpace(s)&&s.Length<=6000&&!s.Contains('\0'))
                    .Distinct(StringComparer.Ordinal).Take(128).ToArray();
                current=readOnlyStability.Read(current,currentMessage,CompleteSource,pollTime,discoveredCatalog.Contains);
                foreach(string text in current.Take(12))
                {
                    bool readOnlyOnly=!writableSources.Contains(text);
                    session.lineHistory.Observe(text,readOnlyOnly);
                    if(readOnlyOnly&&session.Lookup(text) is {Length:>0} known)
                        session.lineHistory.Ready(text,known,LineOrigin.Cache);
                }
                foreach(string visibleSource in current)session.preloadObservations.Observe(visibleSource);
                System.Threading.Volatile.Write(ref session.readOnlyTexts,current);
                foreach(var source in current){sourcePaths.TryAdd(source,"bridge.readOnly");}
                currentPriority.AddRange(current);
                visiblePacks.Observe(current);
                language.ObserveRuntime(current.Where(text=>RpgTranslationText.HasTranslatableText(text,session.options.Syntax)));
                RefreshActiveCatalog();
                foreach(var text in current)
                {
                    if(readOnlySources.Add(text)&&RuntimeAllowed(text))ObserveNames([text]);
                    if(RuntimeAllowed(text))session.latency.ObserveVisible(text,HasTranslation(text),active.Contains(text));
                    if(RuntimeAllowed(text))QueueVisible(text);else session.presentation.NotSent("runtimeExcluded",text);
                }
            }
            else System.Threading.Volatile.Write(ref session.readOnlyTexts,Array.Empty<string>());
            }
        }
    }
}
