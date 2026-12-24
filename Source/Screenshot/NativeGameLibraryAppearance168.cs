namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private LibraryPreferences borderPreferences=new();
    private Dictionary<string,LibraryGameBorders> gameBorders=new(StringComparer.Ordinal);
    private bool simulatedHover;
    private readonly Dictionary<(string,LibraryBorderState),LibraryBorderProfile> resolvedBorders=[];
    internal void SetSimulatedHover(bool value)
    {
        if(simulatedHover==value)return;
        simulatedHover=value;
        wpfCanvas?.RefreshPointerCard(0);
    }
    internal bool IsBorderHovered(int index)=>index>=0&&(index==hover||(simulatedHover&&index==0));
    internal LibraryBorderProfile BorderFor(RecentGame game,bool running,bool hovered=false)
    {
        var state=LibraryBorderProfiles.State(running,hovered,borderPreferences.UseHoverBorderWhileRunning);
        var key=(game.Id,state);
        if(resolvedBorders.TryGetValue(key,out var cached))return cached;
        gameBorders.TryGetValue(game.Id,out var own);
        return resolvedBorders[key]=LibraryBorderProfiles.Resolve(borderPreferences,own,state);
    }
    internal bool ShowNames {get;private set;}=true;
    internal bool ShowFrames {get;private set;}=true;
    internal LibraryRunningBorder RunningBorder {get;private set;}=LibraryRunningBorder.Water;
    internal Color RunningBorderColor {get;private set;}=Color.FromArgb(214,168,63);
    internal LibraryRimSettings RunningRim {get;private set;}=new();
    internal ThemePalette? PreviewPalette {get;set;}
    internal bool PauseRunningWhenClipped {get;set;}
    internal ThemePalette Palette=>PreviewPalette??UiTheme.Current;
    private ThemePalette? appliedPalette;
    internal int HorizontalInset {get;private set;}
    internal event Action? SelectionInteractionStarted;
    internal void ApplyAppearance(LibraryPreferences p)
    {
        bool oldPortrait=Portrait,oldNames=ShowNames,oldTags=ShowTags,oldFrames=ShowFrames;
        bool paletteChanged=appliedPalette!=Palette;appliedPalette=Palette;
        bool outlineChanged=borderPreferences.DarkenHoverFrame!=p.DarkenHoverFrame;
        var oldHover=HoverEffect;
        HoverEffect=LibraryCardHover.Get(p.CardHoverEffect);
        int oldGeometry=LibraryBorderProfiles.GeometryKey(borderPreferences);
        borderPreferences=p with{IdleBorder=LibraryBorderProfile.Normalize(p.IdleBorder),GameBorders=LibraryBorderProfiles.Normalize(p.GameBorders)};
        resolvedBorders.Clear();
        gameBorders=borderPreferences.GameBorders!.ToDictionary(x=>x.GameId,StringComparer.Ordinal);
        int oldWidth=CoverWidth;
        Portrait=ShelfMode?p.ShelfPortrait:p.Portrait;
        CoverWidth=LibraryCoverSizes.Normalize(ShelfMode?p.ShelfCoverWidth??p.CoverWidth:p.CoverWidth);
        ShowNames=p.ShowNames;ShowFrames=p.ShowFrames;ShowTags=p.ShowTags;
        RunningBorder=Enum.IsDefined(p.RunningBorder)?p.RunningBorder:LibraryRunningBorder.Water;
        RunningBorderColor=AppearanceThemeProfiles.Valid(p.RunningBorderColor)?ColorTranslator.FromHtml(p.RunningBorderColor):Color.FromArgb(214,168,63);
        RunningRim=LibraryRimSettings.Normalize(p.RunningRim);
        bool layoutChanged=oldHover!=HoverEffect||oldPortrait!=Portrait||oldWidth!=CoverWidth||oldNames!=ShowNames||oldTags!=ShowTags||oldFrames!=ShowFrames||(ListMode&&oldGeometry!=LibraryBorderProfiles.GeometryKey(borderPreferences));
        if(layoutChanged){listRowsKey=null;Reflow();}
        else if(outlineChanged||paletteChanged||oldGeometry!=LibraryBorderProfiles.GeometryKey(borderPreferences))Invalidate();
        // Tuning wave height/speed/material must not remeasure the whole page.
        else wpfCanvas?.RefreshRunningAppearance();
        wpfCanvas?.UpdateRunningAnimation();
        RefreshPointerPosition();
    }
    internal void SetHorizontalInset(int value){value=Math.Clamp(value,0,64);if(HorizontalInset==value)return;HorizontalInset=value;Reflow();}
    internal void BeginBlankSelection(System.Windows.Point point)
    {Focus();BeginBoxSelection(new((int)Math.Round(point.X*DeviceDpi/96d),(int)Math.Round(point.Y*DeviceDpi/96d)),Control.ModifierKeys);}
}
