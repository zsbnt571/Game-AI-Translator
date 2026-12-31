using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    // MV/MZ, RGSS and web RPG currently share these host-side capabilities.
    private readonly record struct RpgSessionFeatures(bool Startup, bool Lookahead, bool PaintCatalog, bool LocalizedPrediction)
    {
        internal static RpgSessionFeatures For(EmbeddedTranslationOptions options)
        {
            if (options.Syntax != EmbeddedTextSyntax.Rpg) return default;
            return options.Adapter switch
            {
                "rpg-maker-mv" or "rpg-maker-mz" => new(true, true, true, true),
                "rgss" => new(true, true, true, true),
                "web-rpg" => new(true, true, true, true),
                _ => new(true, true, true, true) // Legacy callers can specify a syntax without an adapter.
            };
        }
    }
    private readonly RpgSessionFeatures rpgFeatures;

    private string StartupLogCategory => connection is RpgGameDataConnection && UsesRenpy ? "renpy-session" :
        rpgFeatures.Startup && connection is not RgssTranslationConnection ? "rpg-session" : connection.GetType().Name+"-session";

    private sealed partial class SessionLoop
    {
        private bool RpgPredictionAllowed(string text)
        {
            if(!session.rpgFeatures.LocalizedPrediction)return true;
            var tracker=language.Tracker;
            if(!tracker.HasDeclaredLocale&&!tracker.LastDeclared&&tracker.Evidence!="game-settings")return true;
            if(languageBranches.Contains(text))return languageBranches.Allows(text,tracker.Locale);
            if(visiblePacks.Allows(text)&&visiblePacks.LocaleFor(text)==tracker.Locale)return true;
            if(trustedDesktop&&extraction.TrustedSourceTexts?.Contains(text)==true&&
                tracker.Locale==GameSourceLanguageTracker.CanonicalLocale(extraction.SelectedLanguage))return true;
            return EmbeddedSourceLanguagePolicy.Matches(text,tracker.Locale);
        }

        private void AddConfirmedDisplayCandidates(JsonElement poll, ref string[] currentTexts)
        {
            if(session.rpgFeatures.PaintCatalog && poll.TryGetProperty("displayCandidates",out var candidates) &&
                candidates.ValueKind==JsonValueKind.Array)
            {
                var confirmed=candidates.EnumerateArray().Take(8).Where(item=>item.ValueKind==JsonValueKind.String)
                    .Select(item=>item.GetString()!).Where(source=>source.Length is >0 and <=6000 &&
                        (catalog.Contains(source)||session.cache.ContainsKey(source)||session.displayCache.ContainsKey(source)||
                         extractionLoaded&&extraction.PrioritySourceTexts?.Contains(source)==true&&RuntimeAllowed(source)));
                currentTexts=currentTexts.Concat(confirmed).Distinct(StringComparer.Ordinal).ToArray();
            }
        }

        private void ReadWatchedRows(JsonElement poll)
        {
            if(session.rpgFeatures.PaintCatalog&&poll.TryGetProperty("watchedRows",out var watched)&&watched.ValueKind==JsonValueKind.Array){
                foreach(var row in watched.EnumerateArray().Take(128)){
                    if(row.ValueKind!=JsonValueKind.String||row.GetString() is not {Length:>0 and <=6000} raw||
                        !session.failures.TryGetValue(raw,out var failure)||failure.Due!=DateTime.MaxValue)continue;
                    session.terminalPaintRows.Add(new JsonObject{["source"]=raw,["reason"]=failure.Code});
                    if(session.reportedTerminalPaintRows.Add(raw)){
                        var lead=string.Concat(raw.EnumerateRunes().Take(20));
                        AppLog.Write("translation",$"session={session.latencySession} paintRowFailed reason={failure.Code} length={raw.EnumerateRunes().Count()} start={JsonSerializer.Serialize(lead)}");
                    }
                }
            }
        }

        private List<string> ReadPaintPrefixes(JsonElement poll, ref string currentMessage, ref string[] currentTexts)
        {
            var paintAhead=new List<string>();
            if(session.rpgFeatures.PaintCatalog&&poll.TryGetProperty("paintPrefixes",out var prefixes)&&prefixes.ValueKind==JsonValueKind.Array)
            {
                bool modern=poll.TryGetProperty("paintCatalogVersion",out var version)&&version.TryGetInt32(out var protocol)&&protocol==1;
                if(modern&&poll.TryGetProperty("paintFallback",out var fallback)&&fallback.ValueKind==JsonValueKind.Array){
                    foreach(var item in fallback.EnumerateArray().Take(16)){
                        if(item.ValueKind!=JsonValueKind.String||item.GetString() is not {Length:>0 and <=6000} stable||
                            !RuntimeAllowed(stable)||userSkipped.Contains(stable)||!RuntimeFragmentAllowed(stable))continue;
                        if(session.TryManual(stable,session.workspaceDocument,out var edit)){session.AnswerPaintFallback(stable,edit);continue;}
                        if(!session.AllowProvider||session.paintFallbackPending.Count>=256||!session.paintFallbackPending.Add(stable))continue;
                        observed.Add(stable);visible.Enqueue(stable);
                    }
                }
                if(modern&&!session.paintCatalog.Negotiated){session.paintCatalog.Negotiated=true;session.paintCatalog.RestartDelivery();}
                if(modern&&poll.TryGetProperty("paintResync",out var reset)&&reset.ValueKind==JsonValueKind.True)session.paintCatalog.RestartDelivery();
                string? source=null;
                if(modern&&poll.TryGetProperty("paintConfirmed",out var confirmed)&&confirmed.ValueKind==JsonValueKind.String
                    &&confirmed.GetString() is {} raw&&session.paintCatalog.Contains(raw)&&RpgPredictionAllowed(raw))source=raw;
                foreach(var node in prefixes.EnumerateArray().Take(16))
                {
                    if(node.ValueKind!=JsonValueKind.String||node.GetString() is not {Length:>0 and <=6000} prefix)continue;
                    var hits=session.paintCatalog.Candidates(prefix,modern).Take(modern?65:2).ToArray();
                    if(modern){
                        if(hits.Length<=64&&hits.Sum(x=>x.Length)<=32000)
                            session.paintMatches.Add(new JsonObject{["prefix"]=prefix,["candidates"]=new JsonArray(hits.Where(RpgPredictionAllowed).Select(x=>(JsonNode?)JsonValue.Create(x)).ToArray())});
                        continue;
                    }
                    if(hits.Length!=1||!RpgPredictionAllowed(hits[0]))continue;
                    source=hits[0];session.paintMatches.Add(new JsonObject{["prefix"]=prefix,["source"]=source});break;
                }
                if(source!=null){
                    if(!catalog.Contains(source)&&remainingDesktop!=null)AdmitDesktop(source);
                    if(catalog.Contains(source)){
                        if(currentMessage.Length==0)currentMessage=source;
                        currentTexts=currentTexts.Append(source).ToArray();
                        // A file can contain many independent events. A confirmed
                        // paint prefix never proves a choice or a different event.
                        // Dialogue uses the verified command graph in Receive.
                        if(originPositions.TryGetValue(source,out var spot)&&spot is {} location&&
                            location.Rows[location.Offset] is { Kind:"system-term" } anchor)
                            foreach(var following in location.Rows.Skip(location.Offset+1).Take(8)
                                .TakeWhile(row=>row.Kind==anchor.Kind&&row.Language==anchor.Language)
                                .Select(o=>o.Text).Distinct(StringComparer.Ordinal).Where(RpgPredictionAllowed)){
                                if(!catalog.Contains(following)&&remainingDesktop!=null)AdmitDesktop(following);
                                if(catalog.Contains(following))paintAhead.Add(following);
                            }
                    }
                }
            }
            return paintAhead;
        }
    }
}
