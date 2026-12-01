namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private bool? _nativeMediaCapture;
    string IDesktopSettingsHost.NativeMediaBindingText(bool recording)=>_nativeMediaCapture==recording?"按下快捷键，Esc 取消":(recording?MediaController.Preferences.Recording:MediaController.Preferences.Screenshot).DisplayName;
    void IDesktopSettingsHost.NativeBeginMediaBinding(bool recording)
    {
        CancelBindingCapture("MediaKeyCapture");_nativeMediaCapture=recording;_inputRuntime.Disable();MediaController.SuspendKeys(true);NativeShortcutsChanged?.Invoke();
    }
    void IDesktopSettingsHost.NativeSetMediaBinding(bool recording,InputBinding binding)=>NativeCommitMediaBinding(recording,binding);
    private void NativeCommitMediaBinding(bool recording,InputBinding binding)
    {
        CancelBindingCapture("MediaKeyCommit");
        try
        {
            var prefs=MediaController.Preferences;
            var error=MediaController.SavePreferences(recording?prefs with{Recording=binding}:prefs with{Screenshot=binding});
            if(error is not null){DesktopStatus=error;AppDialog.Show(this,"快捷键",error,AppDialogKind.Warning);}
            else UpdateSettingsSaveState("快捷键已保存");
        }
        catch(Exception ex){ShowFusionError(ex);}
        NativeShortcutsChanged?.Invoke();
    }
}
