using System.Security.Cryptography;
using System.Text;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private Task<RpgTextCatalogResult> ReadCatalog(string hint)
        {
            var snapshot=ApiSettingsSnapshot.Copy(session.cacheSettings);snapshot.CatalogLanguageHint=hint;if(hint.Length>0&&!session.UsesRenpy)snapshot.SourceLanguage=SourceLanguageMode.Auto;
            return session.options.ConfiguredDesktopCatalog is {} configured?Task.Run(()=>configured(snapshot,session.lifetime.Token),session.lifetime.Token):
                session.options.DesktopCatalog is {} reader?Task.Run(()=>reader(session.lifetime.Token),session.lifetime.Token):Task.FromResult(new RpgTextCatalogResult([],0,[]));
        }

        private void AdmitDesktop(string text)=>AddCatalog(text,trustedDesktop&&(extraction.TrustedSourceTexts is null||extraction.TrustedSourceTexts.Contains(text)),
            extraction.UnlocalizedSourceTexts?.Contains(text)==true,language.AllowsSelectedResource(text,extraction.SelectedLanguage,extraction.TrustedSourceTexts?.Contains(text)==true));

        private void AddCatalog(string text,bool trusted=false,bool unlocalizedSource=false,bool selectedResource=false,bool approvedByOfflineReader=false)
        {
            unlocalizedSource |= remoteActiveSources.Contains(text);
            selectedResource |= remoteSelectedResourceSources.Contains(text);
            // Electron has a complete, physical source list. Its coverage
            // answers membership, independent of the translation work queue.
            bool rawCoverage=session.options.Adapter==ElectronDialogueCatalog.Id;
            if(discoveredCatalog.Add(text)&&rawCoverage)session.coverage.AddCatalog(text);
            if(GameResourcePath.IsProgram(text)||GameResourcePath.IsFile(text)||userSkipped.Contains(text)||
                GameBrandNames.Keep(text,session.cacheSettings)||extraction.SkippedSourceTexts?.Contains(text)==true||
                !RpgTranslationText.HasTranslatableText(text,session.options.Syntax)||
                nativeMissing is not null)
            {excludedResources.Add(text);return;}
            bool scriptAlreadyTarget=language.ScriptCatalogConfirmed(extraction.ScriptSourceLanguage)&&
                TranslationLanguagePolicy.Canonical(session.cacheSettings.TargetLanguage)==extraction.ScriptSourceLanguage;
            if(!language.AllowsSelectedText(text)||scriptAlreadyTarget){languageExcluded.Add(text);return;}
            string activeLocale=language.Tracker.LiveLocale.Length>0?language.Tracker.LiveLocale:visiblePacks.LocaleFor(text);
            if(activeLocale.Length==0)activeLocale=confirmedResourceLanguage.Length>0 ? confirmedResourceLanguage : soleResourceLanguage;
            if(activeLocale.Length>0 && languageBranches.Contains(text) && languageBranches.Allows(text,activeLocale))
                selectedResource=true;
            if(!languageBranches.Allows(text,activeLocale,observed.Contains(text)||aheadObserved.Contains(text)))
            {
                if(activeLocale.Length>0)languageExcluded.Add(text);else deferredCatalog.Add(text);
                return;
            }
            bool predictionAllowed=RpgPredictionAllowed(text);
            if(!predictionAllowed&&!observed.Contains(text)&&!remoteActiveSources.Contains(text))
            {deferredCatalog.Add(text);return;}
            bool matchedPack=visiblePacks.Allows(text)&&(!language.Tracker.HasDeclaredLocale||visiblePacks.LocaleFor(text)==language.Tracker.Locale);
            if(!unlocalizedSource&&!selectedResource&&!matchedPack&&!language.AllowsActiveCatalog(text,trusted)&&
                !language.AllowsScriptCatalog(text,extraction.ScriptSourceLanguage)&&
                !language.AllowsReadAhead(text,activeLocale,extraction.ScriptSourceLanguage))
            {if(!observed.Contains(text)&&!aheadObserved.Contains(text))deferredCatalog.Add(text);return;}
            deferredCatalog.Remove(text);
            if(!catalog.Contains(text))ReuseDisplayTranslation(text);
            if(!catalog.Add(text))return;
            if(session.rpgFeatures.PaintCatalog&&predictionAllowed)session.paintCatalog.Add(text);
            if(!rawCoverage)session.coverage.AddCatalog(text);
            language.ObserveCatalogSource(text);
            session.selectedCatalogueSources.TryAdd(text,0);
            writableSources.Add(text);
            bool translated=session.TryNative(text,out var effective);
            if(translated)TrackReusedQuality(text,effective);
            if(translated)cachedCatalogUpdates[text]=effective;
            additional.Remove(text);
            SetCompletion(text,translated&&!session.provisional.Contains(text));
            if(NeedsTranslation(text))backlog.Enqueue(text);
        }

        private string CatalogIdentity()=>visiblePacks.Revision+"|"+language.CatalogHint+"|"+language.Tracker.HasDeclaredLocale+"|"+language.ScriptCatalogConfirmed(extraction.ScriptSourceLanguage);

        private void RefreshActiveCatalog()
        {
            string identity=CatalogIdentity();
            if(identity==catalogIdentity)return;
            catalogIdentity=identity;
            _=session.CheckEntryCatalog();
            bool initialConfirmation=confirmedLocale.Length==0 && session.SourceLocale.Length>0 && ObserveLocale()==0;
            ResetConfirmingAnswers(initialConfirmation);
            if(session.SourceLocale.Length>0)confirmedLocale=session.SourceLocale;
            if(catalogLocale!=language.CatalogHint)
            {
                if(!session.UsesRenpy)session.dialogueContexts.Clear();
                session.localeTranslations.Begin(session.SourceLocale);
                session.workspaceDocument=session.EffectiveWorkspace(true);session.skippedMessageLines=userSkipped=session.workspace.UserSkippedSources();session.RefreshBoundaryAliases();
                if(session.SourceLocale.Length>0)session.dirty=true;
                ObserveLocale();
                session.requestBudget.ChangeLocale(session.workspace,session.cacheSettings,session.options.Syntax,session.SourceLocale,session.workspaceDocument.Terms);
                if(!initialConfirmation)
                {
                    foreach(var job in jobs)job.Cancellation.Cancel();
                    visible.Clear();spokenMenuHomonyms.Clear();observed.Clear();writableSources.Clear();readOnlySources.Clear();session.failures.Clear();forced.Clear();
                    completedObserved.Clear();additional.Clear();completedAdditional.Clear();pendingWritebacks.Clear();
                    visibleStability.Clear();observedStability.Clear();readOnlyStability.Clear();reportedSlots.Clear();
                    aheadObserved.Clear();upcoming.Clear();
                }
                session.InvalidatePrime();
                catalogLocale=language.CatalogHint;
            }
            nativeMissing=GameNativeLocalization.Missing(session.exe,session.cacheSettings,extraction,language.Tracker.LiveLocale);
            language.NativeTargetVisible=GameNativeLocalization.TargetOnScreen(session.exe,session.cacheSettings,language.Tracker.LiveLocale,extraction);
            // An explicit declaration can confirm an inferred locale without changing its code.
            if(session.rpgFeatures.LocalizedPrediction)aheadObserved.RemoveWhere(text=>!RpgPredictionAllowed(text));
            // Apply this in the same poll that reports a new locale, before
            // any old catalogue backlog can dispatch another provider call.
            if(!initialConfirmation)
                foreach(var job in jobs.Where(j=>!j.Foreground&&!j.PendingSources.Any(s=>observed.Contains(s)||aheadObserved.Contains(s))))job.Cancellation.Cancel();
            catalog.Clear();session.ClearPaintCatalog();session.selectedCatalogueSources.Clear();backlog.Clear();cachedCatalogUpdates.Clear();waitingCatalog.Clear();
            discoveredCatalog.Clear();deferredCatalog.Clear();cacheableResources.Clear();excludedResources.Clear();remoteActiveSources.Clear();remoteSelectedResourceSources.Clear();
            remoteOrigins=new();
            completedCatalog.Clear();declaredLanguageSkipped=0;languageExcluded.Clear();pendingWritebacks.Clear();
            language.ResetCatalogEvidence();session.coverage.ResetCatalog();
            wordRepairs=null;
            if(hasDesktopCatalog)
            {
                extractionLoaded=false;remainingDesktop=null;catalogNames=null;
            }
            if(remote){catalogCursor=0;session.remoteOriginsIndexed=false;catalogDone=false;remoteScan=new(false,0);nextCatalogPoll=DateTime.MinValue;}
        }

        private void ObserveCatalogRevision(RemoteCatalogRevision? revision)
        {
            if(revision is null||revision.Value<=remoteCatalogRevision)return;
            bool changed=remoteCatalogRevision>=0;
            remoteCatalogRevision=revision.Value;
            if(!changed)return;
            visiblePacks.Reset();
            _=session.CheckEntryCatalog();
            // The bridge keeps its rendered-text/cache epoch. Only unseen
            // resource work from the old selection loses scheduling authority.
            foreach(var job in jobs.Where(j=>!j.Foreground&&!j.PendingSources.Any(s=>observed.Contains(s)||aheadObserved.Contains(s))))job.Cancellation.Cancel();
            catalog.Clear();session.ClearPaintCatalog();session.selectedCatalogueSources.Clear();backlog.Clear();waitingCatalog.Clear();cachedCatalogUpdates.Clear();
            discoveredCatalog.Clear();deferredCatalog.Clear();cacheableResources.Clear();excludedResources.Clear();remoteActiveSources.Clear();remoteSelectedResourceSources.Clear();
            remoteOrigins=new();completedCatalog.Clear();declaredLanguageSkipped=0;languageExcluded.Clear();
            language.ResetCatalogEvidence();session.coverage.ResetCatalog();
            catalogCursor=0;catalogTotal=0;catalogSkipped=0;session.remoteOriginsIndexed=false;catalogDone=false;
            remoteScan=new(false,0);catalogFailures=0;remoteFailed=false;nextCatalogPoll=DateTime.MinValue;
        }

        private (long Ticks,long Bytes) StampPrepared()
        {
            if(preparedFile.Length==0)return default;
            try{var f=new FileInfo(preparedFile);return f.Exists?(f.LastWriteTimeUtc.Ticks,f.Length):default;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){return default;}
        }

        // Keep synchronous script reads responsive while a large offline
        // catalogue is admitted. Only pure discovery runs off the session
        // worker. Neither a stale locale nor cancellation can publish names.
        private bool ScriptCatalog=>session.connection is IScriptTranslationActivity&&extraction.Texts.Length>=512;
        private bool ScriptRequested=>session.connection is IScriptTranslationActivity script&&script.Activity.IsCompleted;
        private bool DesktopReady=>extractionLoaded&&remainingDesktop is null&&catalogNames is null;
        private Task<(string[] Sources,GameTerminology.Name[] Names)>? catalogNames;
        private void BeginScriptNames()
        {
            var snapshot=catalog.ToHashSet(StringComparer.Ordinal);
            var sources=snapshot.Where(s=>!terminologyObserved.Contains(s)).ToArray();
            var input=extraction;
            var token=session.lifetime.Token;
            catalogNames=Task.Run(()=>
            {
                var origins=input.Origins.Where(o=>snapshot.Contains(o.Text)).Concat(GameTerminologyClassification.SpeakerOrigins(input));
                IEnumerable<string> ActiveSources()
                {
                    foreach(string source in sources)
                    {
                        token.ThrowIfCancellationRequested();
                        yield return source;
                    }
                }
                return (sources,GameTerminology.Discover(ActiveSources(),origins));
            },token);
            _=catalogNames.ContinueWith(t=>{_=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
        }

        private async Task ReadDesktopCatalogAsync()
        {
            if(session.options.ConfiguredDesktopCatalog is not null&&extractionHint!=language.CatalogHint&&extractionTask.IsCompleted)
            {
                _=extractionTask.Exception;
                extractionHint=language.CatalogHint;extractionLoaded=false;
                if(session.UsesRenpy){desktopLookupRevision++;desktopLookupReply=null;}
                extractionTask=ReadCatalog(extractionHint);
                _=extractionTask.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            }
            if(!extractionLoaded&&extractionTask.IsCompleted&&hasPoll)
            {
                try{extraction=await extractionTask;soleResourceLanguage=CatalogConfirmedLanguage.Sole(extraction);}
                catch(OperationCanceledException)when(session.lifetime.IsCancellationRequested){throw;}
                catch(Exception ex){extraction=new([],0,[SafeDiagnosticOutput.ExceptionSummary(ex)]){Report=new(false,[new(CatalogIssueKind.Failed,"文本目录","读取发生错误，当前结果不代表目录为空")])};}
                extractionLoaded=true;
                session.fieldFormats.ProtectedWords=UntranslatedGameWords.Exclusions(session.workspace,session.workspaceDocument,session.characters,extraction);
                session.fieldFormats.ManualExamples=session.workspaceDocument.Manual;
                session.sentFormats=null;

                pageOrder=null;pendingOrder=null;
                if(!extraction.OriginsTruncated&&extraction.Origins.Count>0&&
                    (session.UsesWolf||session.UsesRenpy||session.rpgFeatures.Lookahead||session.connection is WebTranslationConnection||extraction.DialogueContexts.Count>0))
                {
                    var captured=extraction;
                    var token=session.lifetime.Token;
                    pendingOrder=Task.Run(()=>new DialoguePageLookahead(captured.Origins,captured.DialogueContexts,token),token);
                    _=pendingOrder.ContinueWith(t=>{_=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
                }
                if(session.UsesRenpy){desktopLookupSources=extraction.Texts.ToHashSet(StringComparer.Ordinal);desktopLookupRevision++;desktopLookupReply=null;}
                language.Tracker.ObserveConfiguration(extraction.ConfiguredSourceLocale);
                session.localeTranslations.Begin(session.SourceLocale);
                session.decorations.AddCatalog(extraction.Texts);
                session.decorations.UsePreparedLiterals(hasDesktopCatalog&&extraction.ReadCompleted&&extraction.Unreadable.Length==0&&extraction.Report?.Completed!=false
                    ?null:session.preparedDecorationLiterals);
                originPositions.Clear();
                if(session.rpgFeatures.PaintCatalog)
                    foreach(var file in extraction.Origins.Where(o=>o.Kind=="system-term").GroupBy(o=>(o.File,o.Container))){
                        var rows=file.ToArray();
                        for(int i=0;i<rows.Length;i++)if(!originPositions.TryAdd(rows[i].Text,(rows,i)))originPositions[rows[i].Text]=null;
                    }
                var choiceOrigins=extraction.Origins;
                if(session.options.Syntax==EmbeddedTextSyntax.Rpg)
                    session.dualChoiceSources=DualChoiceSources(choiceOrigins);
                session.plainChoiceGroups=new(()=>GameChoiceGroup.FromCatalog(choiceOrigins,false));
                session.contextChoiceGroups=new(()=>GameChoiceGroup.FromCatalog(choiceOrigins,true));
                session.catalogueMenuOptions=LanguageOptionNames.VerifiedOptions(extraction.Origins);
                languageBranches=new CatalogLanguageBranches(extraction.LanguageBranches);
                nativeMissing=GameNativeLocalization.Missing(session.exe,session.cacheSettings,extraction,language.Tracker.LiveLocale);language.NativeTargetVisible=GameNativeLocalization.TargetOnScreen(session.exe,session.cacheSettings,language.Tracker.LiveLocale,extraction);
                visiblePacks.Add(extraction);
                // Historical name rows must not bypass the same resource
                // gate through their separate preparation queue.
                terminologyOwnership.Add(extraction.LanguageBranches.Select(b=>b.Source));
                // Admission below uses this extraction's evidence already;
                // do not cancel/requeue its first batches on the next poll.
                catalogIdentity=CatalogIdentity();
                if(hasDesktopCatalog)
                {
                    session.QueueOriginIndex(extraction);
                    if(extraction.Report is {} report)
                    {
                        extractionSummary=report.Summary(extraction.Files,extraction.Texts.Length);
                        try
                        {
                            string identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(session.exe).ToUpperInvariant()))).ToLowerInvariant();
                            string reportPath=Path.Combine(AppDataPaths.Root,"diagnostics","catalogs",identity+".json");
                            TranslationStorage.WriteJson(reportPath,new{version=1,scannedAtUtc=DateTime.UtcNow,files=extraction.Files,texts=extraction.Texts.Length,skippedByLanguage=extraction.SkippedByLanguage,skippedPlaceholders=extraction.SkippedSourceTexts?.Count??0,summary=extractionSummary,report});
                            AppLog.Write("translation-catalog",extractionSummary+"；详细记录：diagnostics/catalogs/"+identity+".json");
                        }
                        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                        {AppLog.Write("translation-catalog","提取报告未能保存；当前读取和翻译继续",ex);}
                    }
                    language.StandaloneDialogue=extraction.StandaloneDialogue;
                    session.singleSettings.RequestDialogueCharacters=session.batchSettings.RequestDialogueCharacters=
                        extraction.StandaloneDialogue;
                    language.SelectCatalog(extraction.Texts,extraction.SelectedLanguage);
                    declaredLanguageSkipped+=extraction.SkippedByLanguage;
                    trustedDesktop=extraction.SelectedLanguage.Length>0&&language.CatalogHint==GameSourceLanguageTracker.CanonicalLocale(extraction.SelectedLanguage);
                    // Optional static roles arrive before catalogue jobs are
                    // queued. Failed ordinary requests retain their retry path.
                    foreach(string source in session.failures.Keys)if(!session.HasRoleContext(source))session.roleBlockedSources.Add(source);
                    if(TargetNameGrammar.Language(session.cacheSettings.TargetLanguage)=="ko")
                        session.singleSettings.RequestActorNames=session.batchSettings.RequestActorNames=extraction.FixedActorNames;
                    session.singleSettings.RequestSkillHints=session.batchSettings.RequestSkillHints=
                        session.cacheSettings.RequestSkillHints=session.options.Syntax==EmbeddedTextSyntax.Rpg?SkillLabelContext.Read(extraction):null;
                    session.characters.ObserveCatalogInBackground(extraction,session.lifetime.Token);
                    session.dialogueContexts.ReadCatalog(extraction,session.cacheSettings,session.roleBlockedSources);
                    var ordered=extraction.Texts.OrderBy(t=>extraction.PrioritySourceTexts?.Contains(t)==true?0:1);
                    if(session.rpgFeatures.PaintCatalog||ScriptCatalog){
                        if(session.rpgFeatures.PaintCatalog)
                            foreach(var source in extraction.Texts)session.paintCatalog.Add(source);
                        remainingDesktop=new Queue<string>(ordered);
                    }else{
                        foreach(var text in ordered)AdmitDesktop(text);
                        ObserveNames(catalog,extraction.Origins.Where(o=>catalog.Contains(o.Text)).Concat(GameTerminologyClassification.SpeakerOrigins(extraction)));
                        if(extraction.PrioritySourceTexts is {} uiSources)backlog.Promote(uiSources.ToArray());
                        if(session.options.Syntax==EmbeddedTextSyntax.Wolf)
                            backlog.Promote(WolfGameAdapter.PictureSources(extraction.Origins).ToArray());
                    }
                }
                if(!supplementStarted&&session.options.SupplementalDesktopCatalog is {} supplement)
                {
                    supplementStarted=true;extractionTask=Task.Run(()=>supplement(session.lifetime.Token),session.lifetime.Token);extractionLoaded=false;
                    _=extractionTask.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
                }
            }
            // The offline reader may expose originals absent from the bridge's own
            // catalogue. Its source list has already passed pack and native-language
            // checks. The session loop owns admission, priority and cache accounting.
            if(remainingDesktop!=null&&extractionLoaded){
                var slice=System.Diagnostics.Stopwatch.StartNew();
                int limit=ScriptCatalog?768:256;
                for(int i=0;i<limit&&remainingDesktop.TryDequeue(out var source);i++)
                {
                    AdmitDesktop(source);
                    if(ScriptCatalog&&(i&15)==15&&(slice.ElapsedMilliseconds>=8||ScriptRequested))break;
                }
                if(remainingDesktop.Count==0){
                    remainingDesktop=null;
                    if(ScriptCatalog)BeginScriptNames();
                    else ObserveNames(catalog,extraction.Origins.Where(o=>catalog.Contains(o.Text)).Concat(GameTerminologyClassification.SpeakerOrigins(extraction)));
                }
            }
            if(catalogNames is {IsCompleted:true} finished)
            {
                var (sources,names)=await finished;
                catalogNames=null;
                var fresh=sources.Where(terminologyObserved.Add).ToArray();
                terminologyOwnership.Add(fresh);terminology.ObserveDiscovered(names);
                terminology.RejectOrdinary(session.exe,fresh,session.options.Syntax,false);terminologyDirty=true;
                nextCoverage=0;
            }
            var entryBatch=Volatile.Read(ref session.entryRead);
            if(extractionLoaded && entryBatch!=null && entryBatch!=consumedEntry && entryBatch.Version==Volatile.Read(ref session.entryCheckVersion))
            {
                consumedEntry=entryBatch;
                session.decorations.AddCatalog(entryBatch.Sources);
                foreach(string source in entryBatch.Sources)
                {
                    session.lifetime.Token.ThrowIfCancellationRequested();
                    AddCatalog(source,selectedResource:true,approvedByOfflineReader:true);
                }
                ObserveNames(entryBatch.Sources.Where(catalog.Contains));
            }
        }
    }
}
