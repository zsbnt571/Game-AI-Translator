namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        // The first language confirmation rebuilds the Ren'Py catalogue. Its
        // old page can disappear between dispatch and reply even when the
        // exact same line is about to be admitted again. Only the session
        // loop owns these slots. A slot is bounded to a job already in flight.
        private sealed record HeldAnswer(Job Owner,Dictionary<string,string> Results);
        private readonly Dictionary<string,HeldAnswer?> confirming=new(StringComparer.Ordinal);

        private void ResetConfirmingAnswers(bool firstLocale=false)
        {
            foreach(var (source,answer) in confirming)
                if(answer!=null)active.Remove(source);
            confirming.Clear();
            if(firstLocale&&remote&&session.UsesRenpy)
                foreach(var source in active)
                    if(catalog.Contains(source))confirming[source]=null;
        }

        private bool AwaitingConfirmation(string source)=>
            !catalogDone&&!discoveredCatalog.Contains(source)&&!userSkipped.Contains(source)&&
            Environment.TickCount64-lastCatalogProgress<30000&&!MayTranslate(source);

        private async Task AcceptResultsAsync(Dictionary<string,string> updates)
        {
            // Cached directory entries can become ready even when the game
            // is paused. Keep them pending until a real poll confirms epoch.
            foreach(var pair in cachedCatalogUpdates)updates[pair.Key]=pair.Value;
            cachedCatalogUpdates.Clear();
            var resolvedIssues=new List<string>();var newIssues=new List<TranslationWorkspaceStore.Issue>();
            var completedRequests=new Dictionary<string,string>(StringComparer.Ordinal);
            long revisionBefore=Interlocked.Read(ref session.formatRevision);
            var readyJobs=jobs.Where(j=>j.HasResults).ToArray();
            var resumed=confirming.Count==0?[]:confirming.Where(item=>item.Value!=null&&!AwaitingConfirmation(item.Key)).ToArray();
            var previousLabels=readyJobs.Length>0||resumed.Length>0?session.generatedLabels.ToArray():[];
            foreach(var (source,answer) in resumed)
            {
                confirming.Remove(source);
                // Reuse only a re-admitted source. All normal language, term,
                // role, manual edit and retry checks still run on delivery.
                if(MayTranslate(source))Deliver(answer!.Owner,answer.Results,[source]);
                else active.Remove(source);
            }
            foreach(var job in readyJobs)
            {
                Dictionary<string,string> results;
                string[] deliveredSources;
                if(job.Work.IsCompleted)
                {
                    try{results=await job.Work;}
                    catch(OperationCanceledException)when(job.Cancellation.IsCancellationRequested&&!session.lifetime.IsCancellationRequested)
                    {results=new(StringComparer.Ordinal);}
                    catch(Exception ex) when(ex is not OperationCanceledException and not OutOfMemoryException)
                    {
                        var failed=RpgTranslationBatchResult.Copy(job.Progress.Take());
                        foreach(var source in job.PendingSources.Where(source=>!failed.ContainsKey(source)))
                            failed.Failures[source]="processing-error";
                        RpgTranslationBatch.LogUnexpected("session-result",job.PendingSources.FirstOrDefault()??"",ex);
                        results=failed;
                    }
                    finally{jobs.Remove(job);job.Cancellation.Dispose();}
                    deliveredSources=job.PendingSources.ToArray();
                    if(ReferenceEquals(session.providerProbe,job.Progress))
                    {
                        session.providerProbe=null;
                        var failures=(results as RpgTranslationBatchResult)?.Failures.Values;
                        // A local template hit, cancelled job or request limit
                        // tells us nothing about connectivity. Do not declare
                        // recovery or give a stale job ownership of a new probe.
                        if(!job.Progress.ProviderStarted||job.Work.IsCanceled)
                            session.providerPause.ReleaseUnusedProbe();
                        else
                            session.providerPause.EndProbe(failures?.Any(TranslationProviderPause.Transient)!=true&&
                                (job.Progress.ProviderReturned||failures?.Count>0),DateTime.UtcNow);
                    }
                }
                else
                {
                    results=RpgTranslationBatchResult.Copy(job.Progress.Take());
                    if(job.Cancellation.IsCancellationRequested)continue;
                    deliveredSources=job.PendingSources.Where(results.ContainsKey).ToArray();
                    // Final completion cannot remove or overwrite a newer job for these sources.
                    job.Delivered.UnionWith(deliveredSources);
                }
                Deliver(job,results,deliveredSources);
            }

            void Deliver(Job job,Dictionary<string,string> results,string[] deliveredSources)
            {
                if(!sourceEpoch.Accept(job.Locale,job.LocaleGeneration,session.SourceLocale)){foreach(var source in deliveredSources){confirming.Remove(source);active.Remove(source);if(results.ContainsKey(source))session.presentation.Discard("locale",source);}return;}
                foreach(var source in deliveredSources)
                {
                    CharacterGenderEnhancementPolicy.ThrowIfRevoked(session.cacheSettings);
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    if(confirming.Remove(source)&&results.ContainsKey(source)&&AwaitingConfirmation(source))
                    {
                        confirming[source]=new(job,results);
                        continue;
                    }
                    active.Remove(source);
                    // A newer retry must not be satisfied by an older request.
                    var currentDocument=session.EffectiveWorkspace();
                    bool hasManual=session.TryManual(source,currentDocument,out var corrected);
                    if(hasManual)
                    {forced.Remove(source);session.failures.Remove(source);session.provisional.Remove(source);SetCompletion(source,true);updates[source]=corrected;session.lineHistory.Ready(source,corrected,LineOrigin.Manual);resolvedIssues.Add(source);continue;}
                    string requestToken=currentDocument.Requests.GetValueOrDefault(source,"");
                    bool hadContext=job.Contexts.TryGetValue(source,out var previousContext);
                    // Late role metadata must not discard a usable ordinary
                    // request already in flight. It keeps its original cache
                    // identity; it is never accepted as a role-cache result.
                    var currentContext=session.EffectiveContext(source);
                    bool ordinaryRoleUpgrade=(!hadContext||!previousContext!.HasAgreement)
                        &&currentContext?.HasAgreement==true
                        &&(!hadContext||previousContext!.Previous.SequenceEqual(currentContext.Previous,StringComparer.Ordinal));
                    var acceptedTerms=job.Terms;
                    var beforeStamp=hadContext?previousContext!.TermsStamp(job.Terms,source):TranslationGlossary.Stamp(job.Terms,source);
                    var afterStamp=hadContext?previousContext!.TermsStamp(currentDocument.Terms,source):TranslationGlossary.Stamp(currentDocument.Terms,source);
                    if(beforeStamp!=afterStamp&&!currentDocument.Requests.ContainsKey(source))
                    {
                        var removals=AutomaticGlossaryRemovals.For(session.workspace,currentDocument);
                        var lines=hadContext?previousContext!.Previous.Append(source):new[]{source};
                        if(lines.All(line=>{
                            var stamp=TranslationGlossary.Stamp(job.Terms,line);
                            return stamp==TranslationGlossary.Stamp(currentDocument.Terms,line)||removals.Explains(line,stamp,currentDocument);
                        }))acceptedTerms=currentDocument.Terms;
                    }
                    string? changed=null;
                    if((currentContext?.Identity??"")!=(hadContext?previousContext!.Identity:"")&&!ordinaryRoleUpgrade)changed="context";
                    else if(beforeStamp!=afterStamp&&!ReferenceEquals(acceptedTerms,currentDocument.Terms))changed="terms";
                    else if(requestToken.Length>0&&requestToken!=job.RequestTokens.GetValueOrDefault(source,""))changed="requestToken";
                    if(changed!=null&&results.ContainsKey(source)&&churnRetries.GetValueOrDefault(source)<2)
                    {
                        churnRetries[source]=churnRetries.GetValueOrDefault(source)+1;
                        session.lineHistory.Note(source,LineState.Replaced);session.presentation.Discard(changed,source);forced.Add(source);visible.Enqueue(source);
                        if(changed=="terms"||changed=="context"&&!session.HasRoleContext(source)&&previousContext?.HasAgreement!=true)session.failures.Remove(source);
                        continue;
                    }
                    if(results.TryGetValue(source,out var text))
                    {
                        // A catalogue choice can arrive while a visible
                        // request is in flight. Do not apply another language.
                        if(!MayTranslate(source)){session.failures.Remove(source);continue;}
                        if(job.Growth.TryGetValue(source,out var witness)&&!catalog.Contains(source)&&!discoveredCatalog.Contains(source)&&source!=authoredPage)
                        {
                            string path=job.SourcePaths.GetValueOrDefault(source,"bridge.texts");
                            session.presentation.Discard("fragment",source,witness.Slot,witness.Longer);session.pageEvidence.Problem("fragment",source);
                            session.presentation.Block("write."+path,source);
                            session.failures.Remove(source);forced.Remove(source);continue;
                        }
                        var quality=results as RpgTranslationBatchResult;
                        string soft=quality?.SoftFailures.GetValueOrDefault(source,"")??"";
                        session.presentation.Step(soft.Length==0?"reply":"quality",source);session.pageEvidence.Reply(source,soft.Length==0);if(soft.Length>0)session.pageEvidence.Problem("quality",source);
                        if(session.paintFallbackPending.Contains(source)){
                            if(soft.Length>0){
                                int attempts=session.failures.GetValueOrDefault(source).Attempts+1;
                                session.failures[source]=(attempts,attempts<4?DateTime.UtcNow.AddSeconds(Math.Min(60,2*Math.Pow(3,attempts-1))):DateTime.MaxValue,soft);
                                continue;
                            }
                            // An ambiguous visual source has no durable catalogue identity.
                            // Deliver the validated answer to its visible surface only.
                            session.AnswerPaintFallback(source,text);session.failures.Remove(source);session.latency.Accepted(source);continue;
                        }
                        bool retainedPrevious=false;
                        if(soft.Length>0)
                        {
                            // Keep an earlier readable result when a repair
                            // comes back worse; it remains visibly pending.
                            if(session.TryNativeUnwrapped(source,out var previousValue)&&previousValue.Length>0)
                            {text=previousValue;retainedPrevious=true;}
                            else if(readOnlySources.Contains(source)&&session.displayCache.TryGetValue(source,out previousValue)&&previousValue.Length>0)
                            {text=previousValue;retainedPrevious=true;}
                            session.provisional.Add(source);forced.Add(source);
                            int count=session.failures.GetValueOrDefault(source).Attempts+1;
                            session.failures[source]=(count,count<4&&session.requestBudget.Blocked(source,false)==null?DateTime.UtcNow.AddSeconds(Math.Min(60,2*Math.Pow(3,count-1))):DateTime.MaxValue,soft);
                            newIssues.Add(session.requestBudget.Track(TranslationAttemptStatus.Evidence(source,soft,count,quality!.Replies.GetValueOrDefault(source,text),acceptedTerms,true,text)));
                        }
                        else{session.requestBudget.Succeeded(source);forced.Remove(source);session.provisional.Remove(source);session.failures.Remove(source);resolvedIssues.Add(source);}
                        session.lineHistory.Ready(source,text,retainedPrevious?LineOrigin.Cache:
                            job.Progress.ProviderStarted?LineOrigin.Provider:LineOrigin.Local,soft);
                        if(!retainedPrevious)session.MarkTranslationChanged(source);
                        session.latency.Accepted(source);
                        if(decoratedWaiting.Remove(source,out var views))
                            foreach(var view in views)
                                if(session.decorations.Find(view) is {} alias)
                                    updates[view]=session.TryManual(view,session.workspaceDocument,out var edited)?edited:alias.Render(text);
                        if(requestToken.Length>0&&soft.Length==0)completedRequests[source]=requestToken;
                        if(!retainedPrevious && quality?.Models.TryGetValue(source,out var usedModel)==true)
                            TranslationFallbackReceipts.Record(session.workspace,new Dictionary<string,string>{{source,text}},new Dictionary<string,string>{{source,usedModel}});
                        if(changed!=null&&soft.Length==0)session.churnDisplay[(session.SourceLocale,source)]=text;
                        if(!retainedPrevious && !job.Contexts.ContainsKey(source) && session.SourceLocale.Length>0)
                        {session.localeTranslations.Remember(session.SourceLocale,source,text,readOnlySources.Contains(source)&&!writableSources.Contains(source));session.dirty=true;}
                        if(!session.localeTranslations.IsDefault(session.SourceLocale) && !job.Contexts.ContainsKey(source))
                        {updates[source]=text;continue;}
                        if(readOnlySources.Contains(source)&&!writableSources.Contains(source)&&!(job.Contexts.TryGetValue(source,out var roleOnly)&&(roleOnly.HasAgreement||roleOnly.ChoiceScope is not null)))
                        {if(!retainedPrevious){session.displayCache[source]=text;session.displayGlossary.Accept(source,text,acceptedTerms);session.dirty=true;}continue;}
                        SetCompletion(source,soft.Length==0);
                        // A retained result keeps the receipt from the request
                        // that produced it; this repair did not translate it.
                        if(!retainedPrevious)
                        {
                            if(job.Contexts.TryGetValue(source,out var dialogue))
                            {
                                if(dialogue.Character is not null){session.characterCache.Accept(source,text,dialogue,acceptedTerms);session.characterDirty=true;}
                                else if(dialogue.Roles is null){session.dialogueCache.Accept(source,text,dialogue,acceptedTerms);session.dirty=true;}
                                else{session.dialogueRoleCache.Accept(source,text,dialogue,acceptedTerms);session.roleDirty=true;}
                            }
                            else{session.RememberNative(source,text,true);session.nativeGlossary.Accept(source,text,acceptedTerms);session.dirty=true;}
                        }
                        if(!retainedPrevious && soft.Length==0)
                        {
                            session.sightings.Answer(source,text);
                            if(quality?.NameChecks.GetValueOrDefault(source) is {} names)session.sightings.Review(names,source,text);
                        }
                        updates[source]=session.TryManual(source,session.EffectiveWorkspace(),out var manualValue)?manualValue:
                            retainedPrevious?session.WrapNativeText(source,text):text;
                    }
                    else if(!hasManual&&MayTranslate(source))
                    {int count=session.failures.GetValueOrDefault(source).Attempts+1;
                        string reason=results is RpgTranslationBatchResult detail?detail.Failures.GetValueOrDefault(source,"unknown"):"unknown";

                        session.pageEvidence.Reply(source,false);
                        if(count>=4||results is RpgTranslationBatchResult rejected&&rejected.Replies.ContainsKey(source))session.pageEvidence.Problem("quality",source);
                        session.providerPause.IntervalSeconds=session.ReconnectInterval();
                        session.openingFailed=true;session.providerPause.Observe(reason,DateTime.UtcNow,(results as RpgTranslationBatchResult)?.RetryAt??default);
                        session.lineHistory.Note(source,LineState.Failed,reason);session.presentation.Step("failed",source);
                        bool retry=count<4&&reason is not ("provider-refusal" or "provider-authentication" or "request-limit")
                            &&session.requestBudget.Blocked(source,false)==null;
                        var due=!retry?DateTime.MaxValue:TranslationProviderPause.Transient(reason)
                            ?session.providerPause.EligibleAt:DateTime.UtcNow.AddSeconds(Math.Min(60,2*Math.Pow(3,count-1)));
                        session.failures[source]=(count,due,reason);
                        string reply=results is RpgTranslationBatchResult evidence?evidence.Replies.GetValueOrDefault(source,""):"";
                        bool retainRoleFallback=job.Contexts.TryGetValue(source,out var failedContext)&&failedContext.HasAgreement;
                        string? retained=session.provisional.Contains(source)||retainRoleFallback
                            ?session.TryNativeUnwrapped(source,out var oldValue)?oldValue:session.displayCache.GetValueOrDefault(source):null;
                        if(retained is null&&session.connection is IScriptTranslationActivity script)
                            script.RetryScheduled(epoch,source,due);
                        newIssues.Add(session.requestBudget.Track(TranslationAttemptStatus.Evidence(source,reason,count,reply,acceptedTerms,session.provisional.Contains(source),retained)));}
                }
            }
            if(newIssues.Count>0||resolvedIssues.Count>0)session.workspace.RecordIssues(newIssues,resolvedIssues);
            if(revisionBefore!=Interlocked.Read(ref session.formatRevision))
            {
                foreach(var entry in previousLabels)
                {
                    var (locale,source)=entry.Key;
                    if(locale!=session.SourceLocale || (!catalog.Contains(source)&&!observed.Contains(source)))continue;
                    var value=session.TryNative(source,out var current)?current:source;
                    if(value!=entry.Value)updates[source]=value;
                    if(value==source || session.cache.ContainsKey(source) || session.workspaceDocument.Manual.ContainsKey(source))
                        session.generatedLabels.TryRemove(entry.Key,out _);
                }
            }
            if(completedRequests.Count>0)session.workspace.CompleteRequests(completedRequests);
            session.lifetime.Token.ThrowIfCancellationRequested();
        }
    }
}
