namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private void WriteBack(Dictionary<string,string> updates, List<string> currentPriority)
        {
            int currentWolfTemplateRevision=System.Threading.Volatile.Read(ref session.wolfTemplateRevision);
            int currentDisplayTemplateRevision=System.Threading.Volatile.Read(ref session.displayTemplateRevision);
            RefreshDisplayTemplates(currentDisplayTemplateRevision,updates);
            RefreshWolfTemplates(currentWolfTemplateRevision,updates);
            if(session.UsesWolf)UpdateWolfSelector(updates);
            if(session.retryRequested&&applyWork is null&&pollWork is null)
            {
                session.retryRequested=false;
                session.providerPause.Retry();session.providerProbe=null;
                session.characterRuntime?.Retry();
                foreach(var key in session.failures.Keys.ToArray())
                {
                    if(active.Contains(key))continue;
                    session.requestBudget.RetryFailed(key);
                    session.failures[key]=(0,DateTime.UtcNow,session.failures[key].Code);
                }
                foreach(var key in session.refusedPairs.Keys)
                {
                    if(!MayTranslate(key)||!session.TryNative(key,out var current))continue;
                    session.refusedPairs.TryRemove(key,out _);
                    updates[key]=current;
                }
            }
            foreach(var pair in updates)
                if(!readOnlySources.Contains(pair.Key)||writableSources.Contains(pair.Key))
                {
                    bool manual=session.TryManual(pair.Key,session.EffectiveWorkspace(),out var manualValue);
                    if(manual)manualWritebackSources.Add(pair.Key);else manualWritebackSources.Remove(pair.Key);
                    string display=AuthoredMessage.DisplayWithSkippedLines(pair.Key,manual?manualValue:pair.Value,userSkipped,
                        line=>session.TryNativeUnwrapped(line,out var knownLine)?knownLine:null);
                    if(!manual && session.dualChoiceSources.Contains(pair.Key))
                    {
                        if(!session.TryNativeUnwrapped(pair.Key,out var ordinary,ordinaryOnly:true))continue;
                        display=AuthoredMessage.DisplayWithSkippedLines(pair.Key,session.WrapNativeText(pair.Key,ordinary),userSkipped,
                            line=>session.TryNativeUnwrapped(line,out var knownLine,ordinaryOnly:true)?knownLine:null);
                    }
                    if(session.UsesWolf)display=WolfMenuText(pair.Key,display);
                    pendingWritebacks.Set(pair.Key,display);
                }
            string effectiveLanguage=language.RuntimePolicyIdentity;
            if(effectiveLanguage!=pendingLanguage)
            {
                // Scan only on a language transition, never on every poll of
                // a large pending cache. Stored translations remain intact.
                pendingWritebacks.ForgetAcceptance();pendingWritebacks.KeepOnly(MayTranslate);pendingLanguage=effectiveLanguage;
            }
            pendingWritebacks.Promote(currentPriority);
            bool catalogTurn=remote&&(!catalogDone||!session.UsesRenpy)&&DateTime.UtcNow>=nextCatalogPoll&&(writebackPagesSinceCatalog>=3||CatalogTurnDue);
            if(hasPoll&&!bridgePaused&&!catalogTurn&&pollWork is null&&applyWork is null&&catalogWork is null)
            {
                var entries=pendingWritebacks.TakePage();
                if(entries.Count>0)
                {
                    applyEntries=entries;applyEpoch=epoch;
                    writebackPagesSinceCatalog++;
                    applyWork=session.WritePageAsync(new(){["op"]="translationApply",["epoch"]=epoch,["qualityChecked"]=true},entries);
                }
            }
        }
    }
}
