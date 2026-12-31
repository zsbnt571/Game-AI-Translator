using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private void PublishProgress(JsonElement poll, List<string> currentPriority)
        {
            if (poll.ValueKind == JsonValueKind.Object) screenTrace=[];
            if(currentPriority.Count>0)
            {
                var trace = new List<ScreenTraceRow>(8);
                var lines=currentPriority.Distinct(StringComparer.Ordinal).Take(32).Select(source=>
                {
                    string text=session.Lookup(source);
                    var evidence=sourceDiagnostics?.Entries.FirstOrDefault(row=>row.Source==source);
                    if(evidence?.Stage=="translated-source-still-visible")session.lineHistory.Note(source,LineState.StillOriginal);
                    string status=session.failures.ContainsKey(source)?"翻译请求失败":
                        !language.AllowsSelectedText(source)?"按所选源语言保留原文":
                        readOnlySources.Contains(source)&&!writableSources.Contains(source)?"已取词 · 当前控件只读":
                        text.Length==0?session.AllowProvider?"已取词 · 暂无译文":"已取词 · 此版本缺译":
                        evidence?.Stage=="translated-source-still-visible"?"已有译文 · 仍观察到原文":
                        pendingWritebacks.HasReceipt(source,text)?"游戏组件已接收 · 画面待核对":"已有译文 · 尚无此句回填回执";
                    if(trace.Count<8)
                    {
                        session.failures.TryGetValue(source,out var failure);
                        var job = active.Contains(source) ? jobs.FirstOrDefault(j=>j.Sources.Contains(source,StringComparer.Ordinal)) : null;
                        var stage=ScreenTraceRow.Stage(language.AllowsSelectedText(source),session.AllowProvider,job?.Progress.RequestStage,
                            readOnlySources.Contains(source)&&!writableSources.Contains(source),text.Length>0,failure.Code,
                            pendingWritebacks.HasReceipt(source,text),evidence?.Stage=="translated-source-still-visible",session.providerPause.Blocked(DateTime.UtcNow));
                        trace.Add(new(source,stage,failure.Code??""));
                    }
                    return new RuntimeTranslationLine(source,text,status);
                }).ToArray();
                System.Threading.Volatile.Write(ref session.runtimeLines,lines);
                screenTrace=trace.ToArray();
            }
            session.presentation.Report(session.latencySession,session.latencyGameId);
            int roleFailed=session.characterRuntime?.FailedCount??0,roleStopped=session.characterRuntime?.StoppedCount??0;
            string writebackWarning=session.WritebackWarning();
            int failed=session.failures.Count+roleFailed;System.Threading.Volatile.Write(ref session.failedCount,failed+session.refusedPairs.Count);
            if(Environment.TickCount64>=nextCoverage||pageCoverage is null)
            {
                pageCoverage=TranslationCoverage.Count(discoveredCatalog,additional,catalog,excludedResources,deferredCatalog,languageExcluded,completed+additionalDone);
                outsideCatalog=additional.Where(t=>!discoveredCatalog.Contains(t)).Take(3).Count()==3;
                nextCoverage=Environment.TickCount64+3000;
            }
            int readyBlueprints=blueprintWaiting.Count(k=>blueprintReady.Contains(k)||session.cache.ContainsKey(k)||session.displayCache.ContainsKey(k)||session.workspaceDocument.Manual.ContainsKey(k));
            var catalogProgress=(catalog.Count,discoveredCatalog.Count,DesktopReady,catalogCursor,catalogTotal);
            if(catalogProgress!=previousProgress){previousProgress=catalogProgress;lastCatalogProgress=Environment.TickCount64;}
            var liveActive=active.Where(source=>observed.Contains(source)||readOnlySources.Contains(source)).ToArray();
            string sample=active.Contains(authoredPage)?authoredPage:liveActive.FirstOrDefault()??active.FirstOrDefault()??"";
            var sampleJob=jobs.FirstOrDefault(j=>j.PendingSources.Contains(sample));
            System.Threading.Volatile.Write(ref session.snapshot,new EmbeddedTranslationQueueSnapshot(language.Label,language.EvidenceSource,catalog.Count,completed,
                rawObserved.Count,observed.Count,runtimeExcluded.Count,observedDone,additional.Count,additionalDone,
                session.ReadOnlyTexts.Length,active.Count,pendingWritebacks.AcceptedCount,pendingWritebacks.Count+(applyEntries?.Count??0),session.writebacksConfirmed,session.writebacksFailed,
                runtimeNonText.Count,session.nativeCapturedTexts,session.nativeBindings,session.lastVerifiedBindings,session.nativeWritebackPending,session.fontBlockedBindings,session.revealingBindings,
                session.nativeCaptureSemantics,session.fontStatus,session.fontsOwned,session.latency.Snapshot() with{Outcomes=outcomes.Snapshot()},
                CatalogReading:!catalogDone||!DesktopReady,BlueprintWaitingForWidget:readyBlueprints,BlueprintWithoutTranslation:blueprintWaiting.Count-readyBlueprints,Coverage:pageCoverage,
                CatalogIncomplete:hasDesktopCatalog&&DesktopReady&&outsideCatalog || hasDesktopCatalog&&DesktopReady&&(!extraction.ReadCompleted||extraction.Unreadable.Length>0||extraction.Report?.Completed==false)||remoteOrigins.IssueCount>0||remoteScan.IssueCount>0,
                CatalogIssueCount:(extraction.Report?.Issues.Count(i=>i.Kind!=CatalogIssueKind.Skipped)??extraction.Unreadable.Length)+remoteOrigins.IssueCount+remoteScan.IssueCount,
                CatalogExcludedTexts:languageExcluded.Count+declaredLanguageSkipped,
                RetryScheduledTexts:session.failures.Scheduled+roleFailed-roleStopped,RetryStoppedTexts:session.failures.Stopped+roleStopped,
                BridgePaused:bridgePaused,CatalogRetryPending:remoteFailed,ActiveRenderedBindings:session.activeRenderedBindings,ActiveCachedWaitingBindings:session.activeCachedWaitingBindings,
                FailureCodes:session.failures.Codes.Concat(session.characterRuntime?.FailureCodes??[]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),RuntimeNote:string.Join(" · ",new[]{runtimeWarning,writebackWarning,session.characterRuntime?.FailureHistoryWarning??""}.Where(s=>s.Length>0)),
                CatalogDiscoveredTexts:discoveredCatalog.Count,CatalogDeferredTexts:deferredCatalog.Count,ResourcePreparationPending:0,
                EstimatedPreparationUsd:null,
                CatalogLocaleUnconfirmed:deferredCatalog.Count>0&&!language.Tracker.HasDeclaredLocale&&!language.ScriptCatalogConfirmed(extraction.ScriptSourceLanguage),
                TerminologyPendingNames:pendingNames,TerminologyPreparing:terminologyWork is {IsCompleted:false},
                FontDeferredComponents:session.fontRuntimeStatus.DeferredComponents,FontWarning:session.fontRuntimeStatus.Warning,
                CurrentGameLocale:language.Tracker.Locale,ConfiguredSourceExcluded:language.OutsideConfiguredSource,SourceDiagnostics:SourceDiagnostics179.WithHost(sourceDiagnostics,text=>
                    !RpgTranslationText.HasTranslatableText(text,session.options.Syntax)?"non-text":
                    !language.AllowsSelectedText(text)||!catalog.Contains(text)&&!RuntimeAllowed(text)?"language-excluded":
                    session.failures.ContainsKey(text)?"failed":active.Contains(text)?"active":HasTranslation(text)?"ready":
                    writableSources.Contains(text)||readOnlySources.Contains(text)?"queued":"protected"))
            {
                LiveActiveTexts=liveActive.Length,
                TerminologyWarning=preparationWarning,
                LocalModel=active.Count>0||terminologyWork is {IsCompleted:false}?LocalModelTraffic.Observe(session.cacheSettings):default,
                ScreenActive=jobs.Where(j=>j.Foreground).Sum(j=>j.PendingSources.Count()),
                AheadActive=jobs.Where(j=>j.Lookahead).Sum(j=>j.PendingSources.Count()),
                CurrentDialogue=reportsCurrentDialogue&&!bridgePaused?authoredPage:null,
                VisibleTrace=bridgePaused ? [] : screenTrace,
                RecentLines=session.lineHistory.Snapshot(),
                SelectedService=session.singleSettings.Model,
                CheckingRenpyCatalog=session.UsesRenpy&&DesktopReady&&!catalogDone&&observedDone>0,
                RemoteCatalogReceived=catalogCursor,RemoteCatalogTotal=catalogTotal,RemoteCatalogScanning=catalogScanning,
                RemoteCatalogScanWork=remoteCatalogScanWork,
                ProviderKind=session.cacheSettings.TranslationProviderKind,Adapter=session.options.Adapter,CatalogStalled=Environment.TickCount64-lastCatalogProgress>=30000,
                WaitingForDialogue=seenDialogue && reportsCurrentDialogue && authoredPage.Length==0 && Environment.TickCount64-lastDialogue>=30000,
                ReadFailure=extraction.Report?.Issues.FirstOrDefault(i=>i.Kind==CatalogIssueKind.Failed)??remoteOrigins.FirstFailure,
                ActiveSample=sample,SampleLane=sample==authoredPage||sampleJob?.Foreground==true?"screen":sampleJob?.Lookahead==true?"ahead":"background"
            });
            session.Status=$"原文：{language.Label} · 目录文本 {catalog.Count} 条（已有译文 {completed} 条）";
            if(languageExcluded.Count+declaredLanguageSkipped>0)session.Status+=$" · 目录排除其他语言 {languageExcluded.Count+declaredLanguageSkipped} 条";
            if(rawObserved.Count>0)session.Status+=$" · 运行时收到 {rawObserved.Count} 条（可译 {observed.Count} 条，已有译文 {observedDone} 条）";
            else session.Status+=session.ReadOnlyTexts.Length>0?" · 运行时已读到文字，尚不能内嵌替换":" · 运行时尚未收到文本";
            if(runtimeExcluded.Count>0)session.Status+=$" · 运行时按源语言筛选 {runtimeExcluded.Count} 条";
            if(runtimeNonText.Count>0)session.Status+=$" · 仅变量或控制符 {runtimeNonText.Count} 条";
            if(additional.Count>0)session.Status+=$" · 目录外文本已有译文 {additionalDone} / {additional.Count} 条";
            if(session.ReadOnlyTexts.Length>0)session.Status+=session.options.CacheScope==TranslationCacheScope.Screen?" · 屏幕译文准备中":
                session.readOnlyWindowVisible?" · 实时补译中，译文窗已开启":" · 已读取文字，游戏内替换尚未确认；可手动开启屏幕翻译";
            session.Status+=$" · 处理中 {active.Count} 条";
            int awaitingCache=pendingWritebacks.Count+(applyEntries?.Count??0);
            if(awaitingCache>0)session.Status+=$" · 待桥接缓存确认 {awaitingCache} 条";
            if(bridgePaused)session.Status+=" · 游戏内文字刷新暂未应答，后台翻译继续；恢复后自动补写";
            if(session.activeRenderedBindings is {} rendered)session.Status+=$" · 活跃文字控件已取用译文 {rendered} 个";
            else if(session.nativePreprocessorHits is >0)session.Status+=" · 本次运行曾取用译文（不代表当前页面全部显示）";
            if(session.activeCachedWaitingBindings is >0)session.Status+=$" · 有缓存但尚未确认显示 {session.activeCachedWaitingBindings} 个控件";
            if(session.fontBlockedBindings is >0)session.Status+=$" · {session.fontBlockedBindings} 处文字的字体暂不能显示译文";
            if(session.writebacksConfirmed is {} nativeConfirmed&&(nativeConfirmed>0||session.nativePreprocessorHits is not >0))session.Status+=$" · 累计文字更新 {nativeConfirmed} 次（含重复刷新，非翻译请求数）";
            else if(session.nativePreprocessorHits is not >0&&pendingWritebacks.AcceptedCount>0)session.Status+=$" · 桥接缓存已接收 {pendingWritebacks.AcceptedCount} 条（控件写回未确认）";
            if(session.writebacksFailed is >0)session.Status+=$" · 原生写回失败 {session.writebacksFailed} 次";
            if(!catalogDone||!DesktopReady)session.Status+=" · 正在读取文本目录";
            if(remoteScan.IssueCount>0)session.Status+=$" · {remoteScan.IssueCount} 处目录未能完整读取，运行时继续补译";
            if(catalogSkipped>0)session.Status+=session.options.CatalogBoundOnly?$" · {catalogSkipped} 项保留原有译文或暂未提取":session.UsesGeneric?$" · 提取时跳过 {catalogSkipped} 项（资源或过长文本），运行时继续补译":$" · {catalogSkipped} 条过长文本未提取";
            if(failed>0)session.Status+=TranslationAttemptStatus.Summary(session.failures.Scheduled+roleFailed-roleStopped,session.failures.Stopped+roleStopped);
            else if(!bridgePaused&&runtimeWarning.Length==0&&catalogDone&&DesktopReady&&completed==catalog.Count&&additionalDone==additional.Count&&backlog.Count==0&&visible.Count==0&&jobs.Count==0&&awaitingCache==0)
                session.Status+=catalog.Count==0&&rawObserved.Count==0&&session.ReadOnlyTexts.Length==0?" · 等待可读取的游戏文字":
                    session.writebacksConfirmed==0&&session.nativePreprocessorHits is not >0&&rawObserved.Count>0?" · 译文已准备，游戏内写回尚未确认":
                    " · 当前已捕获文字的译文缓存已准备";
            if(session.Reconnecting||!session.providerPause.Reconnecting&&session.providerPause.Blocked(DateTime.UtcNow))session.Status+=" · "+session.ReconnectStatus;
            if(nameSaveWarning.Length>0)session.Status+=" · "+nameSaveWarning;
            if(preparationWarning.Length>0)session.Status+=" · "+preparationWarning;
            if(writebackWarning.Length>0)session.Status+=" · "+writebackWarning;
            if(runtimeWarning.Length>0)session.Status+=" · "+runtimeWarning;
            if(session.characterRuntime?.FailureHistoryWarning is {Length:>0} retryWarning)session.Status+=" · "+retryWarning;
            if(extractionSummary.Length>0)session.Status+=" · "+extractionSummary;
            else if(extraction.Unreadable.Length>0)session.Status+=$" · {extraction.Unreadable.Length} 处未能完整读取（不能据此判断没有文字）";
            if(remoteFailed)session.Status+=" · 游戏文本目录读取暂未完成，将自动重试；当前文字继续处理";
        }

        private void SaveProgress()
        {
            session.CompleteCacheSave();
            if((session.dirty||session.roleDirty||session.characterDirty)&&((DateTime.UtcNow-saved).TotalSeconds>=5||jobs.Count==0))
            {if(session.BeginCacheSave())saved=DateTime.UtcNow;}
            if(DateTime.UtcNow>=session.nextLatencyLog)
            {
                session.nextLatencyLog=DateTime.UtcNow.AddSeconds(10);
                AppLog.Write("translation-latency","session="+session.latencySession+" game="+session.latencyGameId+" timings="+JsonSerializer.Serialize(session.latency.Snapshot()));
                AppLog.Write("translation-coverage","session="+session.latencySession+" game="+session.latencyGameId+" coverage="+JsonSerializer.Serialize(session.coverage.Snapshot(DesktopReady&&catalogDone&&remoteScan.Complete&&!remoteFailed&&remoteOrigins.IssueCount==0&&(!hasDesktopCatalog||extraction.ReadCompleted&&extraction.Unreadable.Length==0&&extraction.Report?.Completed!=false))));
            }
            if(session.options.EditionPlayback is {} edition)session.Status+=" · "+edition.Label+(session.AllowProvider?" · 实时补译":" · 只用已保存译文");
            if(ApiBatchStream.Disabled(session.cacheSettings))session.Status+=" · "+UiLanguage.Text(ApiBatchStream.FallbackStatus);
            session.Status=session.WithCacheWarning(session.Status);
        }
    }
}
