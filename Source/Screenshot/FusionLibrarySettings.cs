namespace ScreenshotTranslationUiTester;

internal sealed class ThemeChoiceButton:Button
{
    internal ApplicationThemeMode Mode {get;set;}
    internal ThemeChoiceButton(ApplicationThemeMode mode){Mode=mode;Size=new(96,36);FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;SetStyle(ControlStyles.OptimizedDoubleBuffer,true);Text=mode==ApplicationThemeMode.Night?"夜间":"日间";}
    protected override void OnPaint(PaintEventArgs e)
    {
        var p=UiTheme.Current;var g=e.Graphics;g.Clear(Parent?.BackColor??p.Main);var r=Rectangle.Inflate(ClientRectangle,-2,-2);
        bool selected=ReferenceEquals(p,Mode==ApplicationThemeMode.Night?ThemePalette.Night:ThemePalette.Day);
        using(var b=new SolidBrush(selected?WorkspaceSkin.SoftAccent:p.Secondary))g.FillRectangle(b,r);
        using(var border=new Pen(selected?p.Accent:p.Border,selected?2:1))g.DrawRectangle(border,r);
        TextRenderer.DrawText(g,Text,Font,r,selected?SettingsColors.AccentText:p.Text,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(r,-4,-4));
    }
}

public sealed partial class MainForm
{
    private void SaveLibraryPreferences(LibraryPreferences value)
    {
        try { SaveLibraryPreferencesCore(value); }
        catch(Exception ex) { ShowFusionError(ex); }
    }
    private void SaveLibraryPreferencesCore(LibraryPreferences value)
    {
        LibraryPreferencesStore.Save(value);
        if(value.IconSource!=_libraryPreferences.IconSource||value.CoverSource!=_libraryPreferences.CoverSource)_artworkAttempted.Clear();
        bool detailChanged=value.LargeDetailCover!=_libraryPreferences.LargeDetailCover ||
            value.StackDetailTranslationCards!=_libraryPreferences.StackDetailTranslationCards;
        _libraryPreferences=value;
        if(detailChanged)NotifyNativeGameDetailChanged();
        _libraryGrid.Portrait=value.Portrait;_libraryGrid.CoverWidth=_recentShelf.CoverWidth=value.CoverWidth;
        foreach(var native in new[]{_libraryGrid,_recentShelf}.OfType<NativeGameLibraryGrid>())native.ApplyAppearance(value);
        _libraryGrid.SetListMode(_libraryGrid.ListMode);_recentShelf.SetListMode(false);
        ScheduleLibraryRefresh();DesktopStatus="游戏库设置已保存。";UpdateSettingsSaveState("游戏库设置已保存。");
    }
}
