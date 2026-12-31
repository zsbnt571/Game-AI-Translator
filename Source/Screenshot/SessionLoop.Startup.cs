namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private async Task InitializeAsync()
        {
            await session.workspace.FollowPeoplePreference(session.cacheSettings,session.options.Syntax);session.workspaceDocument=session.EffectiveWorkspace();
            remote=session.options.RemoteCatalog;
            extraction=new RpgTextCatalogResult([],0,[]);
            // Catalogue I/O must never block polling or current-screen translation.
            hasDesktopCatalog=session.options.ConfiguredDesktopCatalog is not null||session.options.DesktopCatalog is not null;
            language=session.languagePolicy;
            visiblePacks=new VisibleResourcePacks(session.exe,remember:true);
            extractionHint=language.CatalogHint;
            session.activeChoices=null;session.dualChoiceSources=new(StringComparer.Ordinal);session.plainChoiceGroups=null;session.contextChoiceGroups=null;
            extractionTask=ReadCatalog(extractionHint);
            _=extractionTask.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            nextSightingsFlush=Environment.TickCount64+5000;
            lastDialogue=Environment.TickCount64;lastCatalogProgress=Environment.TickCount64;
            blueprintWaiting=session.options.CatalogBoundOnly?UnrealTranslationConnection.BlueprintSources(session.exe,session.cacheSettings):new HashSet<string>(StringComparer.Ordinal);
            if(blueprintWaiting.Count>0)
            {
                var native=RpgTranslationCache.Effective(session.exe,session.cacheSettings,unreal:true);
                var display=RpgTranslationCache.Effective(session.exe,session.cacheSettings,display:true,unreal:true);
                UnrealTranslationConnection.RouteBlueprintText(session.exe,session.cacheSettings,native,display);
                blueprintReady.UnionWith(blueprintWaiting.Where(k=>native.ContainsKey(k)||display.ContainsKey(k)));
            }
            languageBranches=new CatalogLanguageBranches([]);
            // Until extraction finishes, a bundled target locale authorizes only witnessed text.
            nativeMissing=GameNativeLocalization.Missing(session.exe,session.cacheSettings,extraction,language.Tracker.LiveLocale);language.NativeTargetVisible=GameNativeLocalization.TargetOnScreen(session.exe,session.cacheSettings,language.Tracker.LiveLocale,extraction);
            session.recentRuntimeSources.Clear();
            userSkipped=session.skippedMessageLines;
            session.provisional.UnionWith(session.staleGlossary);
            forced=new HashSet<string>(session.provisional,StringComparer.Ordinal);
            confirmedResourceLanguage=CatalogConfirmedLanguage.Manual(session.exe);
            catalogDone=!remote;
            remoteScan=new(!remote,0);
            session.requestBudget.OnSend=keys=>{session.lineHistory.Submitted(keys);session.pageEvidence.Sent(keys);};
            session.requestBudget.OnDiscard=(reason,source)=>{session.presentation.Discard(reason,source);session.pageEvidence.Reply(source,false);session.pageEvidence.Problem("quality",source);};
            visibleStability=new VisibleTextStability(s=>session.presentation.Block("host.visible",s));
            observedStability=new VisibleTextStability(s=>session.presentation.Block("host.observed",s));
            readOnlyStability=new VisibleTextStability(s=>session.presentation.Block("host.readOnly",s));
            bridgePaused=!session.bridgeEnabled;
            saved=DateTime.UtcNow;
            fullNative=GameNativeLocalization.FullTranslation(session.exe);
            catalogIdentity=CatalogIdentity();
            catalogLocale=language.CatalogHint;
            confirmedLocale=session.SourceLocale;
            terminology=GameTerminology.For(session.workspace);terminologyDirty=true;
            terminologyOwnership=terminology.OwnSources(session.cacheSettings);
            preparedFile=CatalogTranslationPreparation.PathFor(session.exe,session.cacheSettings);
        }
    }
}
