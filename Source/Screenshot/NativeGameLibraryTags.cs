using W = System.Windows;
using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private bool showTags = true;
    internal bool ShowTags { get => showTags; set { if (showTags == value) return; showTags = value; Reflow(); } }
    private (LibraryTile[] Tiles, int Width, int Cover, string Font, float Size, int Dpi, bool Show, bool Names, int Geometry)? listRowsKey;
    private int[] listStarts = [], listHeights = [];
    private LibraryTagLayout[] listTagLayouts = [];
    private int listExtent;
    private M.Typeface TagTypeface => new(new M.FontFamily(Font.FontFamily.Name), W.FontStyles.Normal, W.FontWeights.Normal, W.FontStretches.Normal);
    private double TagFontSize => Math.Max(11, Font.SizeInPoints * 96d / 72 * .9);
    private (string Font,float Size,int Dpi)? tagHeightKey;
    private int cardTagHeight;
    private int CardTagHeight
    {
        get
        {
            if(!ShowTags)return 0;
            var key=(Font.FontFamily.Name,Font.SizeInPoints,DeviceDpi);
            if(tagHeightKey!=key){tagHeightKey=key;cardTagHeight=(int)Math.Ceiling((LibraryTagLayout.Text("Ag国",TagTypeface,TagFontSize,DeviceDpi/96d).Height+14)*DeviceDpi/96d);}
            return cardTagHeight;
        }
    }
    private int ListTextLines(LibraryTile tile) => ShowNames
        ? 1 + (tile.AlternateName.Length > 0 ? 1 : 0) + (tile.Annotation.Note.Length > 0 ? 1 : 0)
        : 0;
    private void EnsureListRows()
    {
        var key = (tiles, ListWidth, ListCoverWidth, Font.FontFamily.Name, Font.SizeInPoints, DeviceDpi, ShowTags,ShowNames,LibraryBorderProfiles.GeometryKey(borderPreferences));
        if (listRowsKey == key) return;
        listRowsKey = key; listStarts = new int[tiles.Length]; listHeights = new int[tiles.Length]; listTagLayouts = new LibraryTagLayout[tiles.Length];
        double scale = DeviceDpi / 96d, width = Math.Max(1, (ListWidth - ListCoverWidth) / scale - 41);
        var face = TagTypeface; double size = TagFontSize, line = fontPixelHeight / scale + 6;
        int start = 0;
        for (int i = 0; i < tiles.Length; i++)
        {
            double padding=12;
            foreach(var state in Enum.GetValues<LibraryBorderState>()){var profile=BorderFor(tiles[i].Game,state==LibraryBorderState.Running,state==LibraryBorderState.Hover);if(profile.HasColoredRim && profile.Mode is (LibraryRunningBorder.SurfaceWave or LibraryRunningBorder.Sunlight))padding=Math.Max(padding,profile.Rim!.InnerInset(profile.Mode)+6);}
            var layout = LibraryTagLayout.Create(ShowTags ? tiles[i].DisplayTags : [], Math.Max(1,width-Math.Max(0,padding-20)), face, size, scale, false);
            double textHeight = line * ListTextLines(tiles[i]) + (layout.Height > 0 ? layout.Height + 10 : 0);
            listTagLayouts[i] = layout; listStarts[i] = start;
            listHeights[i] = Math.Max(ListCoverHeight + S(12), (int)Math.Ceiling((textHeight + 2*padding) * scale));
            start += listHeights[i] + S(12);
        }
        listExtent = S(6) + Math.Max(0, start - S(12));
    }
    private int ListIndexAt(int position)
    {
        EnsureListRows();
        int left = 0, right = listStarts.Length;
        while (left < right) { int mid = (left + right) / 2; if (listStarts[mid] <= position) left = mid + 1; else right = mid; }
        return Math.Clamp(left - 1, 0, Math.Max(0, tiles.Length - 1));
    }
}
