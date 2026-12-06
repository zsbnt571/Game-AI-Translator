namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop(RpgTranslationSession session)
    {
        internal async Task RunAsync()
        {
            using var liveCatalogPriority=CatalogApiDispatch.ObserveGame(()=>session.Enabled && session.AllowProvider);
            using var renpyScope=RenpyTranslationText.ForGame(session.exe);
            using var wolfScope=GameTranslationLiterals.ForGame(session.exe);
            using var bounds=FixedMessageBounds.ForRuntime(session.exe,session.options.Syntax);
            ObserveLocale();
            try
            {
                await InitializeAsync();
                while (!session.lifetime.IsCancellationRequested && session.connection.Connected)
                {
                    if (!await RefreshProofAndTermsAsync()) continue;
                    var loopStarted = System.Diagnostics.Stopwatch.StartNew();
                    var updates = new Dictionary<string,string>(StringComparer.Ordinal);
                    await RefreshWorkspaceAsync(updates);
                    await ReadDesktopCatalogAsync();
                    var poll = await PollAsync();
                    var currentPriority = new List<string>();
                    await ObserveScreenAsync(poll, updates, currentPriority);
                    await AcceptResultsAsync(updates);
                    WriteBack(updates, currentPriority);
                    await DispatchBatchesAsync(updates, currentPriority);
                    if (!await PollCatalogAsync()) continue;
                    PublishProgress(poll, currentPriority);
                    SaveProgress();
                    await WaitForWorkAsync(loopStarted);
                }
                if(!session.lifetime.IsCancellationRequested){session.TransportLost=true;session.Status="翻译连接已断开，已有译文缓存保留。";}
            }
            catch(OperationCanceledException)when(session.lifetime.IsCancellationRequested||CharacterGenderEnhancementPolicy.Revoked(session.cacheSettings)){}
            catch(Exception ex)
            {
                session.TransportLost=ReferenceEquals(ex,Volatile.Read(ref session.lastTransportError))||!session.connection.Connected;
                restoreAfterFailure=!session.TransportLost;
                session.Status="翻译连接已停止："+SafeDiagnosticOutput.ExceptionSummary(ex);
            }
            finally
            {
                await FinishAsync();
            }
        }

        private async Task FinishAsync()
        {
            session.preloadObservations.Flush(true);
            session.lifetime.Cancel();
            if(session.characterRuntime?.PendingTask is {} roleWork)_=roleWork.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            terminologyOwnership?.Dispose();
            if(terminologyWork is not null)_=terminologyWork.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            foreach(var request in new[]{pollWork,applyWork,catalogWork})
                if(request is not null)_=request.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            foreach(var job in jobs)_=job.Work.ContinueWith(t=>{_ = t.Exception;job.Cancellation.Dispose();},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            // Keep Enabled until restoration finishes so a new UI session cannot
            // overtake this session's final Disable on a still-connected bridge.
            if(restoreAfterFailure&&session.connection.Connected)
                try{session.RestorePending=session.options.StartupCache;session.presentation.Read(await session.connection.RequestAsync(new(){["op"]="translationDisable"}));session.RestorePending=false;}
                catch(Exception restoreError)
                {
                    session.Status+=" · 原文恢复未确认："+SafeDiagnosticOutput.ExceptionSummary(restoreError);
                    if(!PreserveConnectionAfterRestore(restoreError))session.connection.Dispose();
                }
            else if(restoreAfterFailure&&session.options.StartupCache){session.RestorePending=true;session.Status+=" · 连接已断开，原文恢复未确认";}
            await session.FlushCacheAsync();
            session.sightings.Flush(session.workspace);
            var sendCounts=session.requestBudget.Counts();
            AppLog.Write("translation",$"session={session.latencySession} requestCounts current={session.providerRequests[0]} upcoming={session.providerRequests[1]} background={session.providerRequests[2]} overTwo={sendCounts.OverTwo} maximum={sendCounts.Maximum}");
            session.pageEvidence.Save();if(!session.stopOwnsFinalReport)session.presentation.Report(session.latencySession,session.latencyGameId,true);
            session.Status=session.WithCacheWarning(session.Status);
            session.Enabled=false;
        }

        private async Task WaitForWorkAsync(System.Diagnostics.Stopwatch loopStarted)
        {
            // Wake when a provider or bridge reply is ready, while retaining
            // the 100 ms polling cadence and a small anti-spin loop floor.
            var signals=new List<Task>();
            if(pollWork is not null)signals.Add(pollWork);if(applyWork is not null)signals.Add(applyWork);if(catalogWork is not null)signals.Add(catalogWork);
            if(session.displayProofWork is {} proofPending)signals.Add(proofPending);
            if(session.characterRuntime?.PendingTask is {} characterWork)signals.Add(characterWork);
            signals.AddRange(jobs.Select(j=>(Task)j.Work));if(!extractionLoaded)signals.Add(extractionTask);if(session.cacheSaveWork is not null)signals.Add(session.cacheSaveWork);
            signals.AddRange(jobs.Select(j=>(Task)j.Progress.Accepted));
            int wakeAfter=100;
            if(pollWork is null&&applyWork is null&&catalogWork is null&&nextPollAt>DateTime.UtcNow)
                wakeAfter=Math.Clamp((int)Math.Ceiling((nextPollAt-DateTime.UtcNow).TotalMilliseconds),10,100);
            if(remote&&!catalogDone&&!bridgePaused&&pollWork is null&&applyWork is null&&catalogWork is null)
                wakeAfter=Math.Min(wakeAfter,Math.Clamp((int)Math.Ceiling((nextCatalogPoll-DateTime.UtcNow).TotalMilliseconds),10,100));
            signals.Add(Task.Delay(wakeAfter,session.lifetime.Token));
            await Task.WhenAny(signals).WaitAsync(session.lifetime.Token);
            int pause=10-(int)loopStarted.ElapsedMilliseconds;if(pause>0)await Task.Delay(pause,session.lifetime.Token);
        }
    }
}
