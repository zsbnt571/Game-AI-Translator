using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private bool UsesRenpy => options.Syntax == EmbeddedTextSyntax.Renpy;

    private void PrepareRenpyContracts(JsonObject prepare)
    {
        if(UsesRenpy){
            prepare["characterBindingContract"]=GameCharacterProfiles.Contract;
            if(options.ConfiguredDesktopCatalog is not null || options.DesktopCatalog is not null)prepare["desktopExactLookup"]=true;
            var selected=TranslationLanguagePolicy.Selected(cacheSettings);
            if(selected.Length>0)prepare["catalogSourceLocales"]=System.Text.Json.JsonSerializer.SerializeToNode(selected);
        }
        if(UsesRenpy&&GameDialogueRoles.Applies(cacheSettings))prepare["speakerAttributionContract"]=GameDialogueRoles.Contract;
    }
}
