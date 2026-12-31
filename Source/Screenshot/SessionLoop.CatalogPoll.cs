using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private bool bulkCatalogPages;
        private bool catalogScanning;
        private long remoteCatalogScanWork;
        private long nextCatalogProgressLog;
        private long lastCatalogRequest;
        private bool catalogNeedsPoll;
        // Old bridges can keep the foreground poll continuously ready. Give
        // them a bounded turn too, without starving the next epoch poll.
        private bool CatalogTurnDue => session.UsesRenpy && hasPoll && !catalogNeedsPoll && !bridgePaused && !catalogDone &&
            DateTime.UtcNow >= nextCatalogPoll && Environment.TickCount64-lastCatalogRequest >= (bulkCatalogPages?200:800);

        private int CatalogPageLimit => !session.UsesRenpy?0:catalogFailures switch{0=>0,1=>64,2=>8,_=>1};

        private async Task<bool> PollCatalogAsync()
        {
            if(remote&&hasPoll&&!catalogNeedsPoll&&!bridgePaused&&(!catalogDone||!session.UsesRenpy)&&DateTime.UtcNow>=nextCatalogPoll&&pollWork is null&&applyWork is null&&catalogWork is null)
            {
                writebackPagesSinceCatalog=0;
                catalogRequestCursor=catalogCursor;
                var request = new System.Text.Json.Nodes.JsonObject { ["op"]="translationCatalog", ["cursor"]=catalogCursor };
                if(bulkCatalogPages)request["bulkContexts"]=true;
                if(CatalogPageLimit>0)request["maxRows"]=CatalogPageLimit;
                lastCatalogRequest=Environment.TickCount64;
                catalogWork=session.ScheduledRequest(request);
            }
            if(catalogWork?.IsCompleted==true)
            {
                try
                {
                var page=await catalogWork;
                if(session.UsesRenpy&&(!page.TryGetProperty("epoch",out var pageEpoch)||!pageEpoch.TryGetInt32(out _)))
                    throw new IOException("游戏文本目录没有正确继续返回数据。");
                if(session.UsesRenpy&&page.GetProperty("epoch").GetInt32()!=epoch)
                {
                    // A chapter can load between poll and catalogue reply.
                    // Wait for the next epoch poll before admitting new offsets.
                    catalogNeedsPoll=true;nextPollAt=DateTime.MinValue;
                    catalogWork=null;nextCatalogPoll=DateTime.UtcNow.AddMilliseconds(25);return false;
                }
                if(session.options.RemoteActiveSources&&RemoteCatalogRevision.Read(page) is {} revision)
                {
                    bool stale=revision.Value<remoteCatalogRevision;
                    bool replaced=remoteCatalogRevision>=0&&revision.Value>remoteCatalogRevision;
                    ObserveCatalogRevision(revision);
                    // A request issued against an earlier directory offset
                    // must restart at zero; do not admit the tail of a new
                    // selection or resurrect a late page from the old one.
                    if(stale||replaced&&catalogRequestCursor!=0||revision.Rebuilding)
                    {
                        catalogWork=null;
                        nextCatalogPoll=DateTime.UtcNow.AddMilliseconds(revision.Rebuilding?100:25);
                        return false;
                    }
                }
                int total=page.GetProperty("total").GetInt32(),skipped=page.GetProperty("skipped").GetInt32();
                int next=page.GetProperty("next").GetInt32();
                bool scanning=page.TryGetProperty("scanning",out var scanningValue)&&scanningValue.GetBoolean()
                    ||page.TryGetProperty("done",out var doneValue)&&!doneValue.GetBoolean();
                var rows=page.GetProperty("texts");
                if(total<0||skipped<0||next<0||next>total||next<catalogCursor||next==catalogCursor&&next<total&&!scanning
                    ||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>2048
                    ||rows.EnumerateArray().Any(item=>item.ValueKind!=JsonValueKind.String))
                    throw new IOException("游戏文本目录没有正确继续返回数据。");
                if(session.UsesRenpy && (next-catalogRequestCursor!=rows.GetArrayLength()
                    ||next==catalogRequestCursor&&next>0&&next<total))
                    throw new IOException("游戏文本目录没有正确继续返回数据。");
                // Only opted-in bridges publish selected-source provenance.
                // Require the matching generation and an exact subset of
                // this page; neither language inference nor a source label
                // alone authorizes translating unused language resources.
                var activeSources=session.UsesRenpy||session.options.RemoteActiveSources?RemoteSourceCatalog.ActiveSources(page,rows,epoch):[];
                var selectedResources=session.options.RemoteActiveSources?RemoteSourceCatalog.SelectedResources(page,rows,epoch):[];
                var originPage=RemoteCatalogOrigins.Read(page,rows,session.UsesRenpy?"renpy":"");
                var scanState=RemoteCatalogScanState.Read(page,next>=total&&!scanning);
                ReadDialogueContexts(page);
                // Validate a whole page before letting it affect language,
                // translation scheduling or native writeback eligibility.
                catalogTotal=total;catalogSkipped=skipped;
                if(session.UsesRenpy&&page.TryGetProperty("scanWork",out var work)&&work.ValueKind==JsonValueKind.Number&&
                    work.TryGetInt64(out long steps)&&steps>remoteCatalogScanWork)
                {
                    remoteCatalogScanWork=steps;
                    lastCatalogProgress=Environment.TickCount64;
                }
                string selected=page.TryGetProperty("selectedLanguage",out var selectedValue)&&selectedValue.ValueKind==JsonValueKind.String?selectedValue.GetString()??"":"";
                if(selected.Length>0)
                {
                    language.SelectCatalog([],selected);
                }
                // A mixed-origin catalogue can filter identified locale
                // branches without assigning one locale to every source.
                if(page.TryGetProperty("skippedByLanguage",out var filteredValue)&&filteredValue.TryGetInt32(out int filtered))declaredLanguageSkipped=Math.Max(declaredLanguageSkipped,filtered);
                var cacheable=session.options.CatalogBoundOnly?RemoteSourceCatalog.CacheableSources(page,rows,epoch):[];
                cacheableResources.UnionWith(cacheable);
                visiblePacks.Add(selectedResources.Select(r=>new CatalogLanguageBranch(r.Text,r.Resource,r.Locale)));
                remoteActiveSources.UnionWith(activeSources);
                remoteSelectedResourceSources.UnionWith(selectedResources.Where(source=>language.AllowsSelectedResource(source.Text,source.Locale,true)).Select(source=>source.Text));
                remoteOrigins.Add(originPage);
                session.decorations.AddCatalog(rows.EnumerateArray().Select(item=>item.GetString()!));
                foreach(var item in rows.EnumerateArray())
                {
                    var text=item.GetString()!;
                    if(!language.CatalogResolved)waitingCatalog.Add(text);
                    AddCatalog(text,selectedResources.Any(row=>row.Text==text&&row.Locale==language.Tracker.Locale));
                }
                ObserveNames(rows.EnumerateArray().Select(item=>item.GetString()!).Where(catalog.Contains),originPage.Origins.Where(o=>catalog.Contains(o.Text)));
                catalogCursor=next;catalogDone=next>=catalogTotal&&!scanning;
                catalogScanning=scanning;
                if(session.UsesRenpy && Environment.TickCount64>=nextCatalogProgressLog)
                {
                    AppLog.Write("translation","session="+session.latencySession+" game="+session.latencyGameId+
                        " catalogReceived="+next+" catalogTotal="+total+" scanning="+scanning+" scanWork="+remoteCatalogScanWork+" complete="+catalogDone);
                    nextCatalogProgressLog=Environment.TickCount64+60000;
                }
                if(scanState.IssueCount>remoteScan.IssueCount)
                    AppLog.Write("translation-catalog","session="+session.latencySession+" game="+session.latencyGameId+" remote-read-incomplete issues="+scanState.IssueCount);
                remoteScan=scanState;
                if(catalogDone&&!session.remoteOriginsIndexed)
                {
                    session.remoteOriginsIndexed=true;
                    session.QueueOriginIndex(remoteOrigins.Complete(discoveredCatalog));
                }
                if(remoteFailed)AppLog.Write("translation-catalog","session="+session.latencySession+" game="+session.latencyGameId+" remote-read-resumed cursor="+catalogCursor);
                catalogFailures=0;remoteFailed=false;
                // Drain pages already produced by the game promptly. Empty
                // pages while its bounded scan runs retain a slower cadence.
                // Polls and ready screen writebacks still get their turn above.
                nextCatalogPoll=DateTime.UtcNow.AddMilliseconds(catalogDone?2000:next<total && (!scanning || next>catalogRequestCursor)?(bulkCatalogPages?10:25):scanning?100:250);
                }
                catch(OperationCanceledException)when(session.lifetime.IsCancellationRequested){throw;}
                catch(Exception ex)when(BridgeTemporarilyBusy(ex))
                {bridgePaused=true;nextBridgeAttempt=DateTime.UtcNow.AddMilliseconds(500);}
                catch(Exception ex)when(session.connection.Connected)
                {
                    catalogFailures=Math.Min(catalogFailures+1,6);
                    int delayMs=session.UsesRenpy?catalogFailures switch{1=>150,2=>300,3=>600,4=>1500,5=>3000,_=>8000}
                        :1000*Math.Min(30,1<<(catalogFailures-1));
                    if(!remoteFailed||session.UsesRenpy&&catalogFailures<=4)
                        AppLog.Write("translation-catalog","session="+session.latencySession+" game="+session.latencyGameId+
                            " remote-read-pending cursor="+catalogCursor+" error="+ex.GetType().Name+" retryRows="+CatalogPageLimit+" retryMs="+delayMs);
                    remoteFailed=true;catalogDone=false;nextCatalogPoll=DateTime.UtcNow.AddMilliseconds(delayMs);
                }
                finally{catalogWork=null;}
            }
            bool partial=extractionLoaded&&hasDesktopCatalog&&(!extraction.ReadCompleted||extraction.Report?.Completed==false||extraction.Unreadable.Length>0);
            if(!prefixesReviewed&&DesktopReady&&catalogDone&&!remoteFailed&&
                (!remote||remoteScan.Complete&&remoteScan.IssueCount==0&&remoteOrigins.IssueCount==0)&&
                (!partial||extraction.Texts.Length>0)&&
                (extraction.Texts.Length>0||discoveredCatalog.Count>0))
            {
                prefixesReviewed=true;
                var authored=extraction.Texts.Concat(discoveredCatalog).ToArray();
                session.originIndexWork=session.originIndexWork.ContinueWith(previous=>
                {
                    _=previous.Exception;
                    if(session.lifetime.IsCancellationRequested)return;
                    try{session.InspectTypingPrefixes(authored,partial);}
                    catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException)
                    {AppLog.Write("translation-cache","Prefix review deferred",ex);}
                },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            }
            return true;
        }
    }
}
