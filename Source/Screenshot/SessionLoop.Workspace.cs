namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        // A save caption may have been drawn from two complete cached fields
        // just before automatic name collection finished. It deliberately has
        // no receipt of its own. Only the newly confirmed, unchanged speaker
        // may be adopted here. Recheck the quote against the new document.
        private bool RetainGalCaption(string source,TranslationWorkspaceStore.Document previous,
            TranslationWorkspaceStore.Document current)
        {
            if(!source.StartsWith('【')||!GalRuntime.Handles(session.options.Adapter)||
                session.cache.ContainsKey(source)||session.displayCache.ContainsKey(source)||
                !session.nativeGlossary.IsUntracked(source)||session.decorations.IsAuthored(source)||
                previous.Manual.ContainsKey(source)||previous.Requests.ContainsKey(source)||
                TranslationGlossary.Applicable(previous.Terms,[source]).Count!=0)return false;
            int end=source.IndexOf('】');
            if(end is <2 or >41)return false;
            string actor=source[1..end];
            if(previous.Terms.ContainsKey(actor)||current.TermRules.GetValueOrDefault(actor)?.Origin!="automatic"||
                active.Contains(actor)||forced.Contains(actor)||session.failures.ContainsKey(actor)||
                session.provisional.Contains(actor)||session.dialogueContexts.TryGet(actor,out _)||
                !session.cache.TryGetValue(actor,out var name)||current.Terms.GetValueOrDefault(actor)!=name)return false;
            // A speaker seen before the restart can be absent from this run's
            // observed set. Use the same receipt rules as for a visible name.
            if(!session.nativeGlossary.Matches(actor,name,current.Terms))
            {
                if(!session.nativeGlossary.Matches(actor,name,previous.Terms)||
                    !session.TryGalCaption(source,previous,out var prior)||
                    !GalDisplayLines.UsesOnlySpeakerTerm(source,prior.Full,current.Terms)||
                    !terminology.CanRebaseExact(actor,name,session.cacheSettings,previous,current,session.options.Syntax))return false;
                session.nativeGlossary.Accept(actor,name,current.Terms);
                session.dirty=true;
            }
            return session.TryGalCaption(source,current,out var caption)&&
                GalDisplayLines.UsesOnlySpeakerTerm(source,caption.Full,current.Terms);
        }

        private async Task RefreshWorkspaceAsync(Dictionary<string,string> updates)
        {
            if(refreshPrepared is {IsCompleted:true})
            {
                var next=await refreshPrepared;refreshPrepared=null;
                newEntries?.Dispose();newEntries=next?.Syntax==session.options.Syntax?next.Entries.GetEnumerator():null;
            }
            for(int i=0;newEntries is not null && i<96;i++)
            {
                if(!newEntries.MoveNext()){newEntries.Dispose();newEntries=null;break;}
                var (source,entry)=newEntries.Current;
                if(session.TryNativeUnwrapped(source,out _) || active.Contains(source) || session.HasRoleContext(source) || !language.AllowsSelectedText(source) ||
                    entry.GlossaryStamp!=TranslationGlossary.Stamp(session.workspaceDocument.Terms,source) ||
                    !RpgTranslationText.ValidCachedPair(source,entry.Translation,session.options.Syntax) ||
                    session.options.CatalogBoundOnly&&!UnrealTranslationConnection.ValidPair(source,entry.Translation) ||
                    !AutomaticTranslationQuality.Valid(source,entry.Translation,session.cacheSettings,session.workspaceDocument.Terms,session.options.Syntax,session.skippedMessageLines))continue;
                session.RememberNative(source,entry.Translation);session.nativeGlossary.Accept(source,entry.Translation,session.workspaceDocument.Terms);
                SetCompletion(source,Complete(source));
                if(session.liveScriptLookahead||cacheableResources.Contains(source))AddCatalog(source);
                if(catalog.Contains(source)||observed.Contains(source)||aheadObserved.Contains(source))updates[source]=entry.Translation;
            }
            if(DateTime.UtcNow>=nextWorkspaceRefresh)
            {
                var stamp=StampPrepared();
                if(refreshPrepared is null && newEntries is null && stamp!=loadedPrepared)
                {
                    loadedPrepared=stamp;
                    if(stamp!=default)refreshPrepared=Task.Run(()=>CatalogTranslationPreparation.Read(session.exe,session.cacheSettings),session.lifetime.Token);
                }
                nextWorkspaceRefresh=DateTime.UtcNow.AddSeconds(1);
                bool currentFull=GameNativeLocalization.FullTranslation(session.exe);
                if(currentFull!=fullNative)
                {
                    fullNative=currentFull;
                    nativeMissing=GameNativeLocalization.Missing(session.exe,session.cacheSettings,extraction,language.Tracker.LiveLocale);language.NativeTargetVisible=GameNativeLocalization.TargetOnScreen(session.exe,session.cacheSettings,language.Tracker.LiveLocale,extraction);
                    catalogIdentity="";
                    RefreshActiveCatalog();
                }
                var previous=session.workspaceDocument;var latest=session.EffectiveWorkspace();
                System.Threading.Volatile.Write(ref session.workspaceDocument,latest);
                if(previous.Revision!=latest.Revision)
                {
                    session.RefreshBoundaryAliases();
                    var changedTerms=TranslationGlossary.Changed(previous.Terms,latest.Terms);
                    if(changedTerms.Length>0)
                    {
                        session.templates.Clear();
                        var removed=AutomaticGlossaryRemovals.For(session.workspace,latest);
                        foreach(string source in session.dialogueContexts.ChangedTerms(previous.Terms,latest.Terms))
                        {
                            if(session.TryManual(source,latest,out _)||!MayTranslate(source))continue;
                            forced.Add(source);session.failures.Remove(source);
                            session.provisional.Add(source);
                            if(observed.Contains(source))visible.Enqueue(source);else backlog.Enqueue(source);
                        }
                        foreach(var source in catalog.Concat(observed).Concat(aheadObserved).Concat(readOnlySources).Concat(session.cache.Keys).Concat(session.displayCache.Keys).Distinct(StringComparer.Ordinal))
                        {
                            if(session.TryManual(source,latest,out _)||!MayTranslate(source)||!TranslationGlossary.Affected(source,changedTerms))continue;
                            if(TranslationGlossary.Stamp(previous.Terms,source)!=TranslationGlossary.Stamp(latest.Terms,source))
                            {
                                session.requestBudget.RetryFailed(source);
                                session.failures.Remove(source);
                            }
                            bool native=session.cache.TryGetValue(source,out var stored)&&session.nativeGlossary.AdvanceRemoved(source,stored,removed,latest);
                            bool display=session.displayCache.TryGetValue(source,out var shown)&&session.displayGlossary.AdvanceRemoved(source,shown,removed,latest);
                            if(native||display)
                            {
                                session.dirty=true;
                                if(native&&AutomaticTranslationQuality.Valid(source,stored!,session.cacheSettings,latest.Terms,session.options.Syntax,session.skippedMessageLines))
                                {
                                    session.staleGlossary.Remove(source);
                                    if(!session.HasRoleContext(source)){forced.Remove(source);session.provisional.Remove(source);session.failures.Remove(source);}
                                    if(observed.Contains(source))updates[source]=stored!;
                                    continue;
                                }
                            }
                            // Adopting an exact verified name does not change
                            // that same cached result. Only this automatic
                            // addition may advance its existing receipt.
                            if(!active.Contains(source)&&!forced.Contains(source)&&!session.provisional.Contains(source)&&!session.failures.ContainsKey(source)
                                &&!session.dialogueContexts.TryGet(source,out _))
                            {
                                if(RetainGalCaption(source,previous,latest))continue;
                                if(session.cache.TryGetValue(source,out var exact)&&session.nativeGlossary.Matches(source,exact,previous.Terms)
                                    &&terminology.CanRebaseExact(source,exact,session.cacheSettings,previous,latest,session.options.Syntax))
                                {session.nativeGlossary.Accept(source,exact,latest.Terms);session.dirty=true;continue;}
                                if(!session.cache.ContainsKey(source)&&session.displayCache.TryGetValue(source,out exact)&&session.displayGlossary.Matches(source,exact,previous.Terms)
                                    &&terminology.CanRebaseExact(source,exact,session.cacheSettings,previous,latest,session.options.Syntax))
                                {session.displayGlossary.Accept(source,exact,latest.Terms);session.dirty=true;continue;}
                            }
                            if(session.cache.TryGetValue(source,out var currentNative)&&session.nativeGlossary.Matches(source,currentNative,latest.Terms)
                                ||!session.cache.ContainsKey(source)&&session.displayCache.TryGetValue(source,out var currentDisplay)&&session.displayGlossary.Matches(source,currentDisplay,latest.Terms))continue;
                            forced.Add(source);session.failures.Remove(source);
                            session.provisional.Add(source);
                            // Keep the readable old result until its replacement is
                            // ready. Visible work still takes priority over the catalogue.
                            if(observed.Contains(source)||readOnlySources.Contains(source))visible.Enqueue(source);else backlog.Enqueue(source);
                        }
                    }
                    // A correction can be shown and undone between two
                    // periodic snapshots. Remember the actual writeback
                    // sources even when neither snapshot contains that edit.
                    var manualChanges=previous.Manual.Keys.Concat(latest.Manual.Keys).Concat(manualWritebackSources);
                    if(session.UsesWolf&&previous.Manual.Keys.Concat(latest.Manual.Keys).Any(s=>s.Contains('\\')||WolfLanguageBranches.IsTemplate(s)||ClockDisplayTemplate.TrySource(s.Trim(),out _)))
                        manualChanges=manualChanges.Concat(observed).Concat(aheadObserved);
                    if(GalRuntime.Handles(session.options.Adapter))
                        manualChanges=manualChanges.Concat(observed.Concat(aheadObserved).Where(s=>s.StartsWith('【')));
                    if(session.options.DisplayBoundaryWhitespace)manualChanges=manualChanges.Concat(manualChanges.Select(DisplayBoundaryAliases.Key));
                    manualChanges=session.ExpandGenericEdits(manualChanges,catalog,observed,aheadObserved);
                    foreach(var source in manualChanges.Distinct(StringComparer.Ordinal))
                    {
                        if(!(catalog.Contains(source)||observed.Contains(source)||aheadObserved.Contains(source))||!MayTranslate(source))continue;
                        updates[source]=session.TryNative(source,out var value)?value:source;
                        if(session.TryManual(source,latest,out _)){session.failures.Remove(source);forced.Remove(source);session.provisional.Remove(source);}
                        else if(!HasTranslation(source))visible.Enqueue(source);
                    }
                    completedCatalog.Clear();completedCatalog.UnionWith(catalog.Where(Complete));
                    completedObserved.Clear();completedObserved.UnionWith(observed.Where(Complete));
                    completedAdditional.Clear();completedAdditional.UnionWith(additional.Where(Complete));
                }
                foreach(var request in latest.Requests)
                {
                    if(handledRequests.GetValueOrDefault(request.Key)==request.Value||!(catalog.Contains(request.Key)||observed.Contains(request.Key)||aheadObserved.Contains(request.Key)||readOnlySources.Contains(request.Key))
                        ||!MayTranslate(request.Key)||session.TryManual(request.Key,latest,out _))continue;
                    if(!active.Contains(request.Key)&&session.failures.ContainsKey(request.Key))session.requestBudget.RetryFailed(request.Key);
                    session.churnDisplay.TryRemove((session.SourceLocale,request.Key),out _);handledRequests[request.Key]=request.Value;forced.Add(request.Key);session.failures.Remove(request.Key);visible.Enqueue(request.Key);
                }
            }
            if(applyWork?.IsCompleted==true)
            {
                try
                {
                    var page=await applyWork;
                    if(page.Recovered)
                    {
                        session.retryingLive=false;
                        pendingWritebacks.Accepted(page.Rows);
                        session.RememberDelivered(page.Rows);
                        if(page.Receipt.ValueKind==System.Text.Json.JsonValueKind.Object)session.ReadWritebackCounts(page.Receipt);
                    }
                    else session.AcceptPending(page.Receipt,page.Rows,applyEpoch,pendingWritebacks);
                }
                catch(Exception ex)when(BridgeTemporarilyBusy(ex))
                {pendingWritebacks.Retry(applyEntries!);bridgePaused=true;nextBridgeAttempt=DateTime.UtcNow.AddMilliseconds(500);}
                finally{applyWork=null;applyEntries=null;}
            }
        }
    }
}
