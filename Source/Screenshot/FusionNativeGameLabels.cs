namespace ScreenshotTranslationUiTester;
public sealed partial class MainForm
{
    private void SetGameInfoText(string value) { GameDetail.Info.Text=value; }
    private void SetGameFileStatusText(string value) { GameDetail.FileStatus.Text=value; }
    private void SetGameMediaText(string value) { GameDetail.Media.Text=value; }
    private void SetGameCoverDetailsText(string value) { GameDetail.CoverDetails.Text=value; }
    private void SetGameQueryText(string value) { GameDetail.Query.Text=value; }
    private void SetGameFeedbackText(string value) { GameDetail.Feedback.Text=value; }
    private void SetGameConfigurationText(string value) { GameDetail.Configuration.Text=value; }
    private void SetGameHintText(string value) { GameDetail.Hint.Text=value; }
}
