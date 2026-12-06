using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private bool UsesRenpy => options.Syntax == EmbeddedTextSyntax.Renpy;

    private void PrepareRenpyContracts(JsonObject prepare)
    {
        if(UsesRenpy)prepare["characterBindingContract"]=GameCharacterProfiles.Contract;
        if(UsesRenpy&&GameDialogueRoles.Applies(cacheSettings))prepare["speakerAttributionContract"]=GameDialogueRoles.Contract;
    }
}
