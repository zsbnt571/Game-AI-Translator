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
            using var timing=new LoopTiming(session);
            ObserveLocale();
            try
            {
                timing.Enter("initialize","bridge negotiation and cache priming","正在准备已有译文…");
                await InitializeAsync();
                while (!session.lifetime.IsCancellationRequested && session.connection.Connected)
                {
                    timing.Enter("proof-terms","display proof and terminology work","正在准备统一名称，当前对白继续翻译。");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    if (!await RefreshProofAndTermsAsync()) continue;
                    var loopStarted = System.Diagnostics.Stopwatch.StartNew();
                    var updates = new Dictionary<string,string>(StringComparer.Ordinal);
                    timing.Enter("workspace","local translations and terminology revisions","正在准备已有译文…");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    await RefreshWorkspaceAsync(updates);
                    timing.Enter("desktop-catalog","offline extraction and catalogue admission","正在读取游戏文字");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    await ReadDesktopCatalogAsync();
                    timing.Enter("screen-poll","bridge screen reply","等待游戏提供文字");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    var poll = await PollAsync();
                    var currentPriority = new List<string>();
                    timing.Enter("screen-observe","screen bindings and cache lookup","正在处理，请稍候…");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    await ObserveScreenAsync(poll, updates, currentPriority);
                    timing.Enter("accept-results","provider responses and translation validation","正在翻译");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    await AcceptResultsAsync(updates);
                    timing.Enter("writeback","dispatch and acknowledge game entries","翻译进度　等待游戏应用译文");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    WriteBack(updates, currentPriority);
                    timing.Enter("dispatch","screen priority and provider scheduling","等待翻译调度");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    await DispatchBatchesAsync(updates, currentPriority);
                    timing.Enter("bridge-catalog","bridge catalogue page and language admission","正在读取游戏文字");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    if (!await PollCatalogAsync()) continue;
                    timing.Enter("progress","coverage and progress calculation","正在处理，请稍候…");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    PublishProgress(poll, currentPriority);
                    timing.Enter("save","persist translation changes and metrics","正在保存…");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    SaveProgress();
                    timing.Enter("wait","next bridge or service completion","等待翻译调度");
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    await WaitForWorkAsync(loopStarted);
                }
                if(!session.lifetime.IsCancellationRequested&&session.ScriptPeerExited)session.Status=UiLanguage.Text("已关闭翻译");
                else if(!session.lifetime.IsCancellationRequested){session.TransportLost=true;session.Status=UiLanguage.Text("翻译连接已断开，已有译文缓存保留。");AppLog.Write("translation",session.Status);}
            }
            catch(OperationCanceledException)when(session.lifetime.IsCancellationRequested||CharacterGenderEnhancementPolicy.Revoked(session.cacheSettings)){}
            catch(IOException ex)when(ReferenceEquals(ex,Volatile.Read(ref session.lastTransportError))&&session.ScriptPeerExited)
            {session.Status=UiLanguage.Text("已关闭翻译");}
            catch(Exception ex)
            {
                session.TransportLost=ReferenceEquals(ex,Volatile.Read(ref session.lastTransportError))||!session.connection.Connected;
                restoreAfterFailure=!session.TransportLost;
                session.Status=session.EngineName+" · "+session.BridgeStage+" · "+(session.TransportLost?UiLanguage.Text("翻译连接已停止：")+SafeDiagnosticOutput.ExceptionSummary(ex):
                    UiLanguage.FormatTemplate("翻译出错，已停止：{0}",ex is GameDataOperationException?RefusalReason(ex.Message):SafeDiagnosticOutput.ExceptionSummary(ex)));
                AppLog.Write("translation",session.Status);
            }
            finally
            {
                timing.Enter("finish","session cache and origin index writes","正在保存…");
                await FinishAsync();
            }
        }

        private async Task FinishAsync()
        {
            unrealHistory?.Flush();
            session.preloadObservations.Flush(true);
            session.lifetime.Cancel();
            if(session.characterRuntime?.PendingTask is {} roleWork)_=roleWork.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            terminologyOwnership?.Dispose();
            if(terminologyWork is not null)_=terminologyWork.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            foreach(var request in new Task?[]{pollWork,applyWork,catalogWork})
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
            else if(restoreAfterFailure&&session.options.StartupCache&&!session.ScriptPeerExited){session.RestorePending=true;session.Status+=" · 连接已断开，原文恢复未确认";}
            await session.FlushCacheAsync();
            session.sightings.Flush(session.workspace);
            var sendCounts=session.requestBudget.Counts();
            AppLog.Write("translation",$"session={session.latencySession} requestCounts current={session.providerRequests[0]} upcoming={session.providerRequests[1]} background={session.providerRequests[2]} overTwo={sendCounts.OverTwo} maximum={sendCounts.Maximum}");
            AppLog.Write("translation",$"session={session.latencySession} fieldFormats quantity={session.fieldFormats.Statistics()} host={hostFieldHits} component={componentFieldHits} exactFallback={fieldFallbacks.Values.Sum()} reasons={System.Text.Json.JsonSerializer.Serialize(fieldFallbacks)} examples={System.Text.Json.JsonSerializer.Serialize(fieldSamples)}");
            session.pageEvidence.Save();if(!session.stopOwnsFinalReport)session.presentation.Report(session.latencySession,session.latencyGameId,true);
            if(!session.stopOwnsFinalReport)session.Status=session.WithCacheWarning(session.Status);
            session.Enabled=false;
        }

        private async Task WaitForWorkAsync(System.Diagnostics.Stopwatch loopStarted)
        {
            // Wake when a provider or bridge reply is ready, while retaining
            // the 100 ms polling cadence and a small anti-spin loop floor.
            var signals=new List<Task>();
            if(session.connection is IScriptTranslationActivity script&&!CatalogTurnDue&&DateTime.UtcNow>=nextBridgeAttempt&&
                pollWork is null&&applyWork is null&&catalogWork is null&&!pendingWritebacks.Ready&&!jobs.Any(j=>j.HasResults))
                signals.Add(script.Activity);
            if(pollWork is not null)signals.Add(pollWork);if(applyWork is not null)signals.Add(applyWork);if(catalogWork is not null)signals.Add(catalogWork);
            if(session.displayProofWork is {} proofPending)signals.Add(proofPending);
            if(session.characterRuntime?.PendingTask is {} characterWork)signals.Add(characterWork);
            signals.AddRange(jobs.Select(j=>(Task)j.Work));if(!extractionLoaded)signals.Add(extractionTask);if(session.cacheSaveWork is not null)signals.Add(session.cacheSaveWork);
            signals.AddRange(jobs.Select(j=>(Task)j.Progress.Accepted));
            int wakeAfter=100;
            if(pollWork is null&&applyWork is null&&catalogWork is null&&nextPollAt>DateTime.UtcNow)
                wakeAfter=Math.Clamp((int)Math.Ceiling((nextPollAt-DateTime.UtcNow).TotalMilliseconds),10,100);
            if(remote&&!catalogDone&&!catalogNeedsPoll&&!bridgePaused&&pollWork is null&&applyWork is null&&catalogWork is null)
                wakeAfter=Math.Min(wakeAfter,Math.Clamp((int)Math.Ceiling((nextCatalogPoll-DateTime.UtcNow).TotalMilliseconds),10,100));
            // The previous turn already consumed a bounded slice. There is
            // more ready work, so yield without paying a Windows timer tick
            // for every group of 256 lines. Poll and drain replies next.
            if(remainingDesktop is {Count:>0}&&extractionLoaded&&ScriptCatalog)
            {
                await Task.Yield();
                return;
            }
            if(catalogNames!=null)signals.Add(catalogNames);
            signals.Add(Task.Delay(wakeAfter,session.lifetime.Token));
            await Task.WhenAny(signals).WaitAsync(session.lifetime.Token);
            int pause=10-(int)loopStarted.ElapsedMilliseconds;if(pause>0)await Task.Delay(pause,session.lifetime.Token);
        }
    }
}
