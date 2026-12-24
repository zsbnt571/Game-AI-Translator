using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        private long ObserveLocale()=>sourceEpoch.Observe(session.SourceLocale);

        private bool RuntimeAllowed(string source)=>!userSkipped.Contains(source)&&
            (!session.decorations.IsReveal(source,false)||session.TryManual(source,session.workspaceDocument,out _))&&RpgTranslationText.HasTranslatableText(source,session.options.Syntax)&&language.AllowsRuntime(source)&&RuntimeFragmentAllowed(source);

        private bool MayTranslate(string source)=>!userSkipped.Contains(source)&&(nativeMissing is null&&catalog.Contains(source)||(observed.Contains(source)||nativeMissing is null&&aheadObserved.Contains(source)||readOnlySources.Contains(source))&&RuntimeAllowed(source));

        private bool HasTranslation(string source)=>session.TryNative(source,out _)||(!writableSources.Contains(source)||session.HasRoleContext(source))&&session.LookupDisplay(source).Length>0;

        private bool Complete(string source)=>session.TryManual(source,session.workspaceDocument,out _)||!session.provisional.Contains(source)&&session.TryNative(source,out _);

        // Context and terminology changes can invalidate a lookup before its
        // replacement arrives. Count each source once, regardless of receipts.
        private void SetCompletion(string source,bool ready)
        {
            if(ready&&catalog.Contains(source))completedCatalog.Add(source);else completedCatalog.Remove(source);
            if(ready&&observed.Contains(source))completedObserved.Add(source);else completedObserved.Remove(source);
            if(ready&&additional.Contains(source))completedAdditional.Add(source);else completedAdditional.Remove(source);
        }

        private void TrackReusedQuality(string source,string text)
        {
            if(session.TryManual(source,session.workspaceDocument,out _)||session.provisional.Contains(source))return;
            if(AutomaticTranslationQuality.Soft(AutomaticTranslationQuality.Reason(source,text,session.cacheSettings,session.workspaceDocument.Terms,session.options.Syntax,session.skippedMessageLines)))
            {session.provisional.Add(source);forced.Add(source);}
        }

        private bool NeedsTranslation(string source)=>!waitingFields.ContainsKey(source)&&!session.catalogueMenuOptions.Contains(source)&&!userSkipped.Contains(source)&&session.AllowProvider&&RuntimeFragmentAllowed(source)&&
            (session.paintFallbackPending.Contains(source)||!HasTranslation(source)||forced.Contains(source)&&!session.TryManual(source,session.workspaceDocument,out _));

        private void ReuseDisplayTranslation(string source)
        {
            if(session.dialogueContexts.TryGet(source,out _)||!session.localeTranslations.IsDefault(session.SourceLocale))return;
            if(session.TryManual(source,session.workspaceDocument,out _))return;
            if(session.displayCache.TryGetValue(source,out var reusable)&&session.displayGlossary.Matches(source,reusable,session.workspaceDocument.Terms)
                &&(!session.cache.TryGetValue(source,out var current)||!AutomaticTranslationQuality.Valid(source,current,session.cacheSettings,session.workspaceDocument.Terms,session.options.Syntax,session.skippedMessageLines)&&
                   AutomaticTranslationQuality.Valid(source,reusable,session.cacheSettings,session.workspaceDocument.Terms,session.options.Syntax,session.skippedMessageLines))
                &&(!session.options.CatalogBoundOnly||UnrealTranslationConnection.ValidPair(source,reusable)))
            {
                session.RememberNative(source,reusable,true);session.dirty=true;
                session.nativeGlossary.Accept(source,reusable,session.workspaceDocument.Terms);
                if(AutomaticTranslationQuality.Valid(source,reusable,session.cacheSettings,session.workspaceDocument.Terms,session.options.Syntax,session.skippedMessageLines))
                {session.provisional.Remove(source);forced.Remove(source);session.failures.Remove(source);}
                SetCompletion(source,Complete(source));
            }
        }

        private void ReadDialogueContexts(JsonElement receipt)
        {
            if(receipt.TryGetProperty("texts",out _) && !receipt.TryGetProperty("next",out _))session.activeChoices=GameChoiceGroup.FromReceipt(receipt,session.dualChoiceSources);
            if(!session.UsesRenpy)return;
            session.characters.ReadReceipt(receipt);
            // Metadata readiness never blocks the ordinary translation
            // queue. No readiness state is retained across bridge epochs.
            // A failure already recorded for an ordinary request keeps its
            // original retry/evidence path even if attribution arrives later.
            foreach(string source in session.failures.Keys)if(!session.HasRoleContext(source))session.roleBlockedSources.Add(source);
            foreach(string source in session.dialogueContexts.Read(receipt,session.cacheSettings,session.roleBlockedSources))
            {
                if(session.TryNative(source,out var ready))cachedCatalogUpdates[source]=ready;
                else if(session.HasRoleContext(source)&&session.displayCache.TryGetValue(source,out var display))cachedCatalogUpdates[source]=display;
                // Preserve the displayed ordinary result while optional
                // enhancement is pending; never replace it with source text.
                if(!NeedsTranslation(source))continue;
                if(!MayTranslate(source)||active.Contains(source))continue;
                if(observed.Contains(source))visible.Enqueue(source);
                else backlog.Enqueue(source);
            }
        }
    }
}
