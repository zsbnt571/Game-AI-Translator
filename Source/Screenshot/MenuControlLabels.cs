using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// Homonyms such as Save, Back and On never enter the ordinary glossary,
// prompt, translated pairs, or launch cache. Only a renderer that knows the
// control type can use them, and only with the selected language pack.
internal static class MenuControlLabels
{
    private static readonly Lazy<Dictionary<string,Dictionary<string,string>>> data=new(()=>
    {
        using var stream=typeof(MenuControlLabels).Assembly.GetManifestResourceStream("Fusion.MenuControlLabels.json")
            ?? throw new InvalidDataException(nameof(MenuControlLabels));
        return JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>>>(stream)!;
    });

    // These are action hints for image controls. They are deliberately not
    // added to the translation cache, general glossary or dialogue output.
    internal static Dictionary<string,string> PictureActions(ApiSettings settings,TranslationWorkspaceStore.Document doc,
        IReadOnlySet<string> skipped)
    {
        var labels=new Dictionary<string,string>(StringComparer.Ordinal);
        if(!(settings.LibraryPacks??TranslationLibrary.Resolve(settings)).Any(p=>p.Id=="menu-labels-en-zh"&&
            p.Scope=="label"&&TranslationLibrary.Compatible(p,settings)))return labels;
        var excluded=doc.Terms.Keys.Concat(doc.Manual.Keys).Concat(doc.Requests.Keys).Concat(skipped)
            .Where(s=>s.Length<=128).Select(s=>TranslationGlossary.FoldWidth(s.Trim())).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string key in new[]{"Start","Load","Quit","Exit","Help","About","Gallery","Options","Preferences","Settings"})
        {
            if(excluded.Contains(key))continue;
            string value=key is "Options" or "Preferences" or "Settings"?"设置":data.Value["menu-labels-en-zh"][key];
            labels.Add(key.ToLowerInvariant(),value);
        }
        return labels;
    }

    internal const string DialogCaption="確認";
    internal static bool DialogSource(string source)=>source is
        DialogCaption or "終了しますか？" or "ゲームを終了しますか？" or "ゲームを終了しますか" or "Are you sure you want to quit?";

    internal static Dictionary<string,string> Select(ApiSettings settings,TranslationWorkspaceStore.Document doc,
        IReadOnlySet<string> skipped,bool dialogs=false)
    {
        var labels=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var pack in settings.LibraryPacks??TranslationLibrary.Resolve(settings))
        {
            if(!TranslationLibrary.Compatible(pack,settings))continue;
            // Restrict native prompt substitution to exact labels from selected packs.
            // Unknown, parameterized and free-form text stays in the game.
            if(dialogs && pack.Id is "common-ja-zh" or "menu-labels-ja-zh" or "menu-labels-en-zh")
                foreach(var (source,target) in pack.Terms)
                    if(DialogSource(source))
                        labels.TryAdd(TranslationGlossary.FoldWidth(source).ToLowerInvariant(),target);
            if(pack.Scope!="label"||!data.Value.TryGetValue(pack.Id,out var rows))continue;
            foreach(var (key,value) in rows)labels.TryAdd(key.ToLowerInvariant(),value);
        }
        if(labels.Count==0)return labels;
        // Protect user choices (including explicit requests to keep the
        // original) even when the button renderer changes case or spacing.
        void Exclude(IEnumerable<string> sources)
        {
            foreach(string source in sources)
                if(source.Length<=128)labels.Remove(TranslationGlossary.FoldWidth(source.Trim()).ToLowerInvariant());
        }
        Exclude(doc.Terms.Keys);
        Exclude(doc.Manual.Keys);
        Exclude(doc.Requests.Keys);
        Exclude(skipped);
        return labels;
    }
}

internal sealed partial class RpgTranslationSession
{
    private (long Revision,string Locale,int Epoch,IReadOnlySet<string> Skipped)? sentMenu;
    private Dictionary<string,string> activeMenu=new(StringComparer.Ordinal);
    private bool activePictures;
    // Local KAG/Artemis control dictionaries are opt-in. A read-only,
    // imported, or different-profile edition still uses its saved text.
    internal static bool AllowEditionLabels(string adapter,EditionPlayback? edition)=>
        edition==null || (adapter is KiriLivePatch.Id or ArtemisScenario.LiveId or GalRuntime.Kiri or GalRuntime.Artemis &&
            edition is {LiveFill:true,SameProfile:true} &&
            MixedGameTranslation.SameLanguage(edition.Settings,edition.CurrentProfile));

    private void AttachMenu(JsonObject request,bool enabling)
    {
        if(options.Adapter is not ("godot4" or "godot3" or "rpg-maker-mz" or "rpg-maker-mv" or "renpy" or "web-tyrano" or "web-rpg" or "web-choicescript" or ArtemisScenario.LiveId or KiriLivePatch.Id or GalRuntime.Kiri or GalRuntime.Artemis)
            ||!AllowEditionLabels(options.Adapter,options.EditionPlayback))return;
        var doc=Volatile.Read(ref workspaceDocument);
        var stamp=(doc.Revision,SourceLocale,bridgePrepareEpoch,skippedMessageLines);
        if(!enabling&&sentMenu==stamp)return;
        // The effective workspace also contains the selected packs. Compare
        // dialog keys against the unmerged game document so the pack cannot
        // suppress its own labels; genuine game overrides still take priority.
        bool dialogs=options.Adapter is ArtemisScenario.LiveId or GalRuntime.Artemis;
        var next=options.Adapter==GalRuntime.Kiri
            ? KiriMenuLabels.Select(cacheSettings,workspace.Snapshot(),skippedMessageLines)
            : options.Adapter==KiriLivePatch.Id
            ? KiriSystemMenu.Select(cacheSettings,workspace.Snapshot(),skippedMessageLines)
            : MenuControlLabels.Select(cacheSettings,dialogs?workspace.Snapshot():doc,skippedMessageLines,dialogs);
        if(options.Adapter==GalRuntime.Artemis)
            next=ArtemisExitDialog.ForPrompt(next);
        if(options.Adapter=="renpy")
        {
            var pictures=MenuControlLabels.PictureActions(cacheSettings,workspace.Snapshot(),skippedMessageLines);
            if(pictures.Count>0||activePictures||(!enabling&&sentMenu==null))
                request["pictureLabels"]=JsonSerializer.SerializeToNode(pictures);
            activePictures=pictures.Count>0;
        }
        // A transport error invalidates the stamp. Retry even an empty
        // replacement so a revoked label cannot linger in the renderer.
        if(next.Count>0||activeMenu.Count>0||(!enabling&&sentMenu==null))
            request["menuLabels"]=JsonSerializer.SerializeToNode(next);
        activeMenu=next;
        sentMenu=stamp;
    }
    private void ReadMenuHits(JsonElement poll)
    {
        if(activeMenu.Count==0||!poll.TryGetProperty("menuHits",out var hits)||hits.ValueKind!=JsonValueKind.Array)return;
        foreach(var hit in hits.EnumerateArray().Take(96))
        {
            if(hit.ValueKind!=JsonValueKind.String||hit.GetString() is not {Length:>0 and <=128} source||
                !activeMenu.ContainsKey(TranslationGlossary.FoldWidth(source.Trim()).ToLowerInvariant()))continue;
            lineHistory.Menu(source);
        }
    }
}
