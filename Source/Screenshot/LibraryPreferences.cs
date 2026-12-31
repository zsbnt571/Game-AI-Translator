using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Preserve the stored width field for older libraries; use four stable density levels.
internal static class LibraryCoverSizes
{
    internal static readonly int[] Widths=[120,158,220,300];
    internal static readonly int[] ShelfWidths=[172,212,260,308];
    internal static readonly int[] ListWidths=[144,176,208,240];
    internal static readonly string[] Labels=["小","标准","大","特大"];
    internal static int IndexFor(int width)
    {
        // Called for every visible tile. Keep the smaller preset on a tie.
        int best=0;
        long distance=Math.Abs((long)Widths[0]-width);
        for(int i=1;i<Widths.Length;i++)
        {
            long next=Math.Abs((long)Widths[i]-width);
            if(next<distance){best=i;distance=next;}
        }
        return best;
    }
    internal static int Normalize(int width)=>Widths[IndexFor(width)];
}

internal enum ArtworkSource { Automatic, Online }
internal sealed record LibraryFolder(string Id,string Name,string? Root=null,string[]? Games=null,string[]? ExcludedGames=null);
internal sealed record LibraryPreferences(ArtworkSource IconSource=ArtworkSource.Automatic,
    ArtworkSource CoverSource=ArtworkSource.Automatic, bool Portrait=true, int CoverWidth=158,
    bool Compact=true, string[]? Categories=null, string RecentSection="recent", string MainSection="all",bool AutomaticChineseNames=true,LibraryFolder[]? Folders=null,int SidebarWidth=206,bool ShowTags=true,
    bool ShelfPortrait=false,int? ShelfCoverWidth=null,bool ShowNames=true,bool ShowFrames=true,LibraryRunningBorder RunningBorder=LibraryRunningBorder.Water,string RunningBorderColor="#D6A83F",string[]? RecentAppearanceColors=null,LibraryRimSettings? RunningRim=null,LibraryBorderProfile? IdleBorder=null,LibraryGameBorders[]? GameBorders=null,
    bool LargeDetailCover=false,bool StackDetailTranslationCards=false,LibraryBorderProfile? HoverBorder=null,bool UseHoverBorderWhileRunning=false)
{
    public bool DarkenHoverFrame { get; init; }
    public string CardHoverEffect { get; init; } = LibraryCardHover.None;
}

[AttributeUsage(AttributeTargets.Field)]
internal sealed class InteriorLightAttribute : Attribute { }

internal enum LibraryRunningBorder { Off, Static, Flow, Water, Sweep, Breathe, ThinStream, SurfaceWave, [InteriorLight] Sunlight }

internal static class LibraryPreferencesStore
{
    internal static string FilePath=>Path.Combine(AppDataPaths.Root,"library-preferences.json");
    internal static LibraryPreferences Load()
    {
        if(!File.Exists(FilePath))return new();
        if(new FileInfo(FilePath).Length>4194304)throw new InvalidDataException("游戏库设置文件过大，原文件已保留。");
        var value=JsonSerializer.Deserialize<LibraryPreferences>(File.ReadAllText(FilePath))??throw new InvalidDataException("游戏库设置无法读取。");
        return value with {HoverBorder=value.HoverBorder is null?null:LibraryBorderProfile.Normalize(value.HoverBorder),IdleBorder=LibraryBorderProfile.Normalize(value.IdleBorder),GameBorders=LibraryBorderProfiles.Normalize(value.GameBorders),RunningRim=LibraryRimSettings.Normalize(value.RunningRim),ShelfCoverWidth=value.ShelfCoverWidth is {} sw?LibraryCoverSizes.Normalize(sw):null,RunningBorder=Enum.IsDefined(value.RunningBorder)?value.RunningBorder:LibraryRunningBorder.Water,RunningBorderColor=AppearanceThemeProfiles.Valid(value.RunningBorderColor)?value.RunningBorderColor:"#D6A83F",RecentAppearanceColors=(value.RecentAppearanceColors??[]).Where(AppearanceThemeProfiles.Valid).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray(),SidebarWidth=Math.Clamp(value.SidebarWidth,190,460),CoverWidth=LibraryCoverSizes.Normalize(value.CoverWidth),Categories=(value.Categories??[]).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct().Take(100).ToArray(),RecentSection=LibrarySections.Normalize(value.RecentSection,"recent"),MainSection=LibrarySections.Normalize(value.MainSection,"all")};
    }
    internal static void Save(LibraryPreferences value)=>PortableDataStorage.WriteJson(FilePath,value);
}
