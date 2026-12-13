namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private MediaShortcut? _nativeMediaCapture;
    string IDesktopSettingsHost.NativeMediaBindingText(MediaShortcut action)=>_nativeMediaCapture==action?"按下快捷键，Esc 取消":MediaController.Preferences.Get(action).DisplayName;
    void IDesktopSettingsHost.NativeBeginMediaBinding(MediaShortcut action)
    {
        CancelBindingCapture("MediaKeyCapture");_nativeMediaCapture=action;_inputRuntime.Disable();MediaController.SuspendKeys(true);NativeShortcutsChanged?.Invoke();
    }
    void IDesktopSettingsHost.NativeSetMediaBinding(MediaShortcut action,InputBinding binding)=>NativeCommitMediaBinding(action,binding);
    private void NativeCommitMediaBinding(MediaShortcut action,InputBinding binding)
    {
        CancelBindingCapture("MediaKeyCommit");
        try
        {
            var prefs=MediaController.Preferences;
            var error=MediaController.SavePreferences(prefs.With(action,binding));
            if(error is not null){DesktopStatus=error;AppDialog.Show(this,"快捷键",error,AppDialogKind.Warning);}
            else UpdateSettingsSaveState(MediaController.RegistrationWarning()??"快捷键已保存");
        }
        catch(Exception ex){ShowFusionError(ex);}
        NativeShortcutsChanged?.Invoke();
    }
}
