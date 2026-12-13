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
            foreach(var pair in updates)
                if(!readOnlySources.Contains(pair.Key)||writableSources.Contains(pair.Key))
                {
                    bool manual=session.TryManual(pair.Key,session.EffectiveWorkspace(),out var manualValue);
                    if(manual)manualWritebackSources.Add(pair.Key);else manualWritebackSources.Remove(pair.Key);
                    string display=AuthoredMessage.DisplayWithSkippedLines(pair.Key,manual?manualValue:pair.Value,userSkipped,
                        line=>session.TryNativeUnwrapped(line,out var knownLine)?knownLine:null);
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
                    applyWork=session.ScheduledRequest(new(){["op"]="translationApply",["epoch"]=epoch,["qualityChecked"]=true,["entries"]=entries});
                }
            }
        }
    }
}
