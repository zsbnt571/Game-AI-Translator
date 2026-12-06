using System.Diagnostics;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private FusionConfiguration? _fusion;
    private string? _editingProfile;
    private bool _loadingFusion;
    private readonly FusionAdapterInstaller _adapter = new();
    private GameInfo? _selectedGame;
    private readonly DesktopUiTimer _gameStateTimer=new(){Interval=2000};
    private bool _gameActionRunning => _selectedGame is { } game && _gameSessions.Find(game.ExePath)?.Busy==true;
    private const string FollowCommon = "跟随公共方案";
    public ApiSettings CurrentSettings => _fusion?.Effective(UiSettings,false) ?? UiSettings;
    private ApiSettings EmbeddedSettings => _selectedGame is { } game ? _fusion!.GameSettings(UiSettings,game.ExePath) : _fusion!.Effective(UiSettings,true);

    private void BuildFusionShell() => InitializeNativeShell();
    private void RefreshFusionChrome() => RefreshNativeFusionChrome();
    private string _gameOperationResult="";
    private void ShowFusionError(Exception ex){var safe=SafeDiagnosticOutput.ExceptionSummary(ex);DesktopStatus=safe;AppLog.Write("fusion",safe);}
}

