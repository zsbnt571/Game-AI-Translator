namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private static bool BridgeTemporarilyBusy(Exception error) =>
        error is UnityMainThreadPausedException or UnrealCulturePendingException or EmbeddedTransportBusyException;

    private static bool PreserveConnectionAfterRestore(Exception error) =>
        error is UnityRestoreUnconfirmedException or UnityMainThreadPausedTimeoutException or UnrealCulturePendingException;
}
