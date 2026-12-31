namespace ScreenshotTranslationUiTester;

internal sealed record TranslationProgressCapabilities(bool Catalog,bool Dialogue,bool Writeback,bool DisplayReceipt)
{
    internal static TranslationProgressCapabilities For(string? adapter)=>adapter switch
    {
        "rpg-maker-mv" or "rpg-maker-mz" or "renpy" or "web-rpg" or
        "web-tyrano" or "web-vnmaker" or "web-choicescript" or ElectronDialogueCatalog.Id=>new(true,true,true,false),
        "rgss"=>new(true,true,true,true),
        "unity-mono" or "unity-il2cpp" or "unreal"=>new(true,false,true,true),
        "web-construct2" or "web-gdevelop" or "web-construct" or "godot3" or "godot4" or "defold" or "gamemaker" or "visionaire"=>new(true,false,true,false),
        "wolf"=>new(true,false,true,true),
        "yukar-bakin"=>new(false,false,true,false),
        _=>new(false,false,false,false)
    };
}
