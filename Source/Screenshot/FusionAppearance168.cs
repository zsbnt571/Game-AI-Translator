namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    string? IDesktopSettingsHost.NativePickAppearanceColor(string color)
    {
        using var picker=new ColorDialog{FullOpen=true,Color=UiTheme.Parse(color,Color.Goldenrod)};
        return picker.ShowDialog(this)==DialogResult.OK?AppearanceThemeProfiles.Hex(picker.Color):null;
    }
    void IDesktopSettingsHost.NativeApplyAppearance(LibraryPreferences preferences,ThemeColorProfile custom,ApplicationThemeMode mode)
    {
        _desktopDraft.StageAppearance(preferences,custom,mode);
        _settingsDirty=true;SaveSettings(false);
        if(_settingsDirty)throw new IOException("保存失败，修改仍然保留");
    }
    private void SavePendingLibraryAppearance()
    {
        if(_desktopDraft.PendingAppearance is not {} pending)return;
        var preferences=pending.Preferences;
        // Merge only appearance fields: section/filter changes made while previewing are retained.
        var merged=_libraryPreferences with{Portrait=preferences.Portrait,CoverWidth=preferences.CoverWidth,
            ShelfPortrait=preferences.ShelfPortrait,ShelfCoverWidth=preferences.ShelfCoverWidth,
            CardHoverEffect=preferences.CardHoverEffect,ShowNames=preferences.ShowNames,ShowFrames=preferences.ShowFrames,ShowTags=preferences.ShowTags,
            RunningBorder=preferences.RunningBorder,RunningBorderColor=preferences.RunningBorderColor,
            DarkenHoverFrame=preferences.DarkenHoverFrame,HoverBorder=preferences.HoverBorder,UseHoverBorderWhileRunning=preferences.UseHoverBorderWhileRunning,
            IdleBorder=LibraryBorderProfile.Normalize(preferences.IdleBorder),GameBorders=LibraryBorderProfiles.Normalize(preferences.GameBorders),RecentAppearanceColors=preferences.RecentAppearanceColors,RunningRim=LibraryRimSettings.Normalize(preferences.RunningRim)};
        SaveLibraryPreferencesCore(merged);
    }
}
