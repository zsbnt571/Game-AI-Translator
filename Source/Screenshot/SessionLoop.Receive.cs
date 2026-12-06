using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private async Task<JsonElement> PollAsync()
        {
            // A stalled game request must not stall provider completions,
            // cache persistence or background catalogue translation. Exactly
            // one bridge operation is in flight; all queue mutations remain
            // on this worker and all replies are consumed before another send.
            if(pollWork is null&&applyWork is null&&catalogWork is null&&DateTime.UtcNow>=nextBridgeAttempt&&DateTime.UtcNow>=nextPollAt
                &&(!hasPoll||!jobs.Any(j=>j.HasResults)&&(pendingWritebacks.Count==0||DateTime.UtcNow>=nextPollAt.AddMilliseconds(150))))
            {pollWork=session.PollBridgeAsync(session.paintCatalog.NextBatch(RpgPredictionAllowed));nextPollAt=DateTime.UtcNow.AddMilliseconds(!hasPoll||DateTime.UtcNow<fastPollUntil||jobs.Any(j=>j.Foreground)?50:100);}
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
            int polledEpoch=poll.GetProperty("epoch").GetInt32();
            if(epoch!=polledEpoch)
            {
                visibleStability.Clear();observedStability.Clear();readOnlyStability.Clear();reportedSlots.Clear();
                remoteCatalogRevision=-1;
                session.characters.BeginSession();
                session.dialogueContexts.Clear();
                if(extractionLoaded)session.dialogueContexts.ReadCatalog(extraction,session.cacheSettings,session.roleBlockedSources);
                pendingWritebacks.Clear();
                if(remote&&epoch>=0)
                {
                    _=session.CheckEntryCatalog();
                    foreach(var job in jobs.Where(j=>!j.Foreground&&!j.PendingSources.Any(s=>observed.Contains(s)||aheadObserved.Contains(s))))job.Cancellation.Cancel();
                    catalog.Clear();session.ClearPaintCatalog();session.selectedCatalogueSources.Clear();backlog.Clear();waitingCatalog.Clear();cachedCatalogUpdates.Clear();completed=0;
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
                // A new bridge epoch invalidates its cache acceptance. An
                // incremental poll may not repeat old source events.
                foreach(string source in catalog.Concat(observed).Concat(aheadObserved))
                    if(session.TryNative(source,out var cached)&&MayTranslate(source))cachedCatalogUpdates[source]=cached;
            }
            epoch=polledEpoch;
            sourceDiagnostics=SourceDiagnostics179.Read(poll,epoch);
            if(session.options.RemoteActiveSources)ObserveCatalogRevision(RemoteCatalogRevision.Read(poll));
            if(session.characterRuntimeNegotiated)session.characterRuntime?.Observe(poll,epoch);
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
            currentTexts=visibleStability.Read(currentTexts,currentMessage,CompleteSource,pollTime,discoveredCatalog.Contains);
            if(currentMessage.Length>0)currentPriority.Add(currentMessage);
            currentPriority.AddRange(currentTexts);
            foreach(string text in currentTexts){session.coverage.Observe(text);session.preloadObservations.Observe(text);}
            var painted=poll.TryGetProperty("observedDisplay",out var drawn)&&drawn.ValueKind==JsonValueKind.Array?
                drawn.EnumerateArray().Take(256).Where(i=>i.ValueKind==JsonValueKind.String).Select(i=>i.GetString()!)
                    .Where(s=>s.Length is >0 and <=6000):Enumerable.Empty<string>();
            foreach(string source in observedStability.Read(painted,currentMessage,CompleteSource,pollTime,discoveredCatalog.Contains))session.preloadObservations.Observe(source);
            session.preloadObservations.Flush();
            string localeBeforePoll=session.SourceLocale;
            if(poll.TryGetProperty("activeTextLanguage",out var activeLocale)&&activeLocale.ValueKind==JsonValueKind.String)
                language.ObserveGameLocale(activeLocale.GetString());
            visiblePacks.Observe(currentTexts);
            language.ObserveRuntime(currentTexts.Where(text=>RpgTranslationText.HasTranslatableText(text,session.options.Syntax)));
            RefreshActiveCatalog();
            ObserveLocale();
            if(session.SourceLocale!=localeBeforePoll)
            {
                // Clear the bridge's previously primed pairs before this screen is refreshed.
                if(session.bridgeExactPrime)await session.PrepareBridgeAsync();
                foreach(var source in currentTexts)
                    if(session.TryNative(source,out var localized))updates[source]=localized;
                    else updates[source]=source;
            }
            var reportedAhead=poll.TryGetProperty("ahead",out var ahead)&&ahead.ValueKind==JsonValueKind.Array?
                ahead.EnumerateArray().Where(item=>item.ValueKind==JsonValueKind.String).Select(item=>item.GetString()!):Enumerable.Empty<string>();
            if(nativeMissing is null)
                foreach(var text in paintAhead.Concat(reportedAhead).Distinct(StringComparer.Ordinal))
                {
                    if(string.IsNullOrWhiteSpace(text)||text.Length>6000||text.Contains('\0')||!RuntimeAllowed(text)||!RpgPredictionAllowed(text))continue;
                    // Ahead events identify real writable sources, even before
                    // their controls become visible. Send existing translations
                    // through the same epoch/receipt path as newly translated ones.
                    // Keep this separate from visible-text statistics.
                    sourcePaths.TryAdd(text,"bridge.ahead");
                    if(aheadObserved.Add(text))ObserveNames([text]);writableSources.Add(text);deferredCatalog.Remove(text);
                    ReuseDisplayTranslation(text);
                    if(session.TryNative(text,out var cachedAhead))updates[text]=cachedAhead;
                    if(NeedsTranslation(text)&&!active.Contains(text)&&!session.failures.ContainsKey(text)&&aheadQueued.Add(text))upcoming.Enqueue(text);
                }
            if(extractionLoaded&&catalogDone&&waitingCatalog.Count>0)
            {
                language.SelectCatalog(waitingCatalog);
                foreach(var text in waitingCatalog)AddCatalog(text);
                ObserveNames(waitingCatalog.Where(catalog.Contains));
                waitingCatalog.Clear();
            }
            foreach(var pair in cachedCatalogUpdates)updates[pair.Key]=pair.Value;
            cachedCatalogUpdates.Clear();
            bool languageMenu=currentTexts.Any(TranslationLanguagePolicy.IsLanguageChoice);
            // The bridge has already observed these strings. Use a known decoration
            // below when available, but never wait for an index to translate the screen.
            foreach(var text in currentTexts)
            {
                if(languageMenu&&LanguageOptionNames.AmbiguousChoice(TranslationLanguagePolicy.Plain(text))&&!session.TryManual(text,session.workspaceDocument,out _))
                {
                    updates[text]=text;
                    continue;
                }
                sourcePaths.TryAdd(text,"bridge.texts");
                rawObserved.Add(text);
                if(!RpgTranslationText.HasTranslatableText(text,session.options.Syntax)){runtimeNonText.Add(text);continue;}
                if(!language.AllowsVisibleText(text)||!catalog.Contains(text)&&!RuntimeAllowed(text)){runtimeExcluded.Add(text);continue;}
                writableSources.Add(text);
                deferredCatalog.Remove(text);
                if(session.decorations.Find(text) is {} alias && catalog.Contains(alias.Source) && !session.TryManual(text,session.workspaceDocument,out _))
                {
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
                    session.recentRuntimeSources.Enqueue(text);
                    if(session.recentRuntimeSources.Count>256)session.recentRuntimeSources.TryDequeue(out _);
                    ObserveNames([text]);
                    if(session.TryNative(text,out var reused))TrackReusedQuality(text,reused);
                    bool translated=Complete(text);
                    if(translated)observedDone++;
                    if(!catalog.Contains(text)&&additional.Add(text)&&translated)additionalDone++;
                }
                session.latency.ObserveVisible(text,HasTranslation(text)||active.Contains(text));
                if(session.TryNative(text,out var cached))updates[text]=cached;
                if(NeedsTranslation(text)&&!active.Contains(text)&&!session.failures.ContainsKey(text))visible.Enqueue(text);
            }
            // Read-only text translates while the session is enabled, even
            // if its window is closed. It remains separate from writeback.
            if(poll.TryGetProperty("readOnlyTexts",out var readOnly)&&readOnly.ValueKind==JsonValueKind.Array)
            {
                var current=readOnly.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String)
                    .Select(v=>v.GetString()!).Where(s=>!string.IsNullOrWhiteSpace(s)&&s.Length<=6000&&!s.Contains('\0'))
                    .Distinct(StringComparer.Ordinal).Take(128).ToArray();
                current=readOnlyStability.Read(current,currentMessage,CompleteSource,pollTime,discoveredCatalog.Contains);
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
                    if(RuntimeAllowed(text))session.latency.ObserveVisible(text,HasTranslation(text)||active.Contains(text));
                    if(RuntimeAllowed(text)&&NeedsTranslation(text)&&!active.Contains(text)&&!session.failures.ContainsKey(text))visible.Enqueue(text);
                }
            }
            else System.Threading.Volatile.Write(ref session.readOnlyTexts,Array.Empty<string>());
            }
        }
    }
}
