namespace ScreenshotTranslationUiTester;

internal sealed class LibraryWorkspaceState
{
    internal string Search = "", Engine = "全部引擎", Folder = "全部文件夹";
    internal int Filter;
    internal string Heading = "游戏库", Count = "", Retention = "保留数量", UpperSection = "我的游戏", LowerSection = "我的游戏";
    internal string GameTitle = "", GamePath = "", ChineseName = "", Note = "";
    internal Image? Cover;
}

public sealed partial class MainForm
{
    internal LibraryWorkspaceState LibraryState { get; } = new();
    private void LibraryFilterChanged() { if (!_libraryFiltersLoading) ScheduleLibraryRefresh(); }
    internal string LibrarySearchText
    { get => LibraryState.Search; set { if (LibraryState.Search == value) return; LibraryState.Search = value; LibraryFilterChanged(); } }
    internal int LibraryFilterIndex
    { get => LibraryState.Filter; set { value = Math.Clamp(value, 0, 3); if (LibraryState.Filter == value) return; LibraryState.Filter = value; LibraryFilterChanged(); } }
    internal string LibraryEngineChoice
    { get => LibraryState.Engine; set { if (LibraryState.Engine == value) return; LibraryState.Engine = value; LibraryFilterChanged(); } }
    internal string LibraryFolderChoice
    { get => LibraryState.Folder; set { if (LibraryState.Folder == value) return; LibraryState.Folder = value; LibraryFilterChanged(); } }
    private int LibraryEngineIndex { get => LibraryState.Engine == "全部引擎" ? 0 : 1; set { if (value == 0) LibraryEngineChoice = "全部引擎"; } }
    private int LibraryFolderIndex { get => LibraryState.Folder == "全部文件夹" ? 0 : 1; set { if (value == 0) LibraryFolderChoice = "全部文件夹"; } }
    private string LibraryHeadingText { get => LibraryState.Heading; set { LibraryState.Heading = value; } }
    private string LibraryCountText { get => LibraryState.Count; set { LibraryState.Count = value; } }
    private string LibraryRetentionText { get => LibraryState.Retention; set { LibraryState.Retention = value; } }
    private string LibraryUpperSectionText { get => LibraryState.UpperSection; set { LibraryState.UpperSection = value; } }
    private string LibraryLowerSectionText { get => LibraryState.LowerSection; set { LibraryState.LowerSection = value; } }
    internal string GameTitleText { get => LibraryState.GameTitle; set { LibraryState.GameTitle = value; } }
    internal string GamePathText { get => LibraryState.GamePath; set { LibraryState.GamePath = value; } }
    internal string GameChineseNameText { get => LibraryState.ChineseName; set { LibraryState.ChineseName = value; } }
    private string GameNoteText { get => LibraryState.Note; set { LibraryState.Note = value; } }
    internal Image? GameCoverImage { get => LibraryState.Cover; set { LibraryState.Cover = value; } }
}
