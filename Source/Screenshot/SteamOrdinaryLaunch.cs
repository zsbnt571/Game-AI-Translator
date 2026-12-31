namespace ScreenshotTranslationUiTester;

// A plain Steam launch only needs an unambiguous local installation. Translation
// support, provider credentials and the selected translation tab are irrelevant.
internal static class SteamOrdinaryLaunch
{
    internal static void Validate(string exe,string expectedId)
    {
        if(string.IsNullOrEmpty(expectedId)||NativeGameSessionFiles.SteamAppIdFor(exe)!=expectedId)
            throw new IOException("Steam 安装信息已变化，请重新选择游戏。");
    }

    // Some launchers exit as soon as the platform-specific player starts.
    // Keep the same path rules as game detection, restricted to this Steam install.
    internal static string[] RuntimePaths(string exe,string expectedId)
    {
        Validate(exe,expectedId);
        return GameRuntimeExecutables.Resolve(exe)
            .Where(path=>!path.Equals(exe,StringComparison.OrdinalIgnoreCase)&&
                NativeGameSessionFiles.SteamAppIdFor(path)==expectedId).ToArray();
    }

    internal static async Task<int> LaunchAsync(GameInfo game,string expectedId,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var runtimes=RuntimePaths(game.ExePath,expectedId);
        using var process=await UnitySteamLaunch175.LaunchAsync(game.ExePath,expectedId,token,runtimes:runtimes).ConfigureAwait(false);
        if(ScenarioFilePatch.Handles(game))GameComponentSafety.ArmTextPatch(game,process);
        return process.Id;
    }
}
