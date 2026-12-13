using C=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private async Task<WpfDetailTool?> CreateDetailTool(GameDetailAction action,Action dismiss)
    {
        if(_selectedGame is not {} game||!CompactCurrent(game)||_fusion is null)return null;
        var path=game.ExePath;
        switch(action)
        {
            case GameDetailAction.PrepareText:
                OfflineTranslationCapabilities.Inspect(game).RequireReadable();
                var current=_fusion.GameSettings(UiSettings,path);
                var text=NativeGameTextProfile(path);
                return new WpfCatalogPreparation(this,dismiss,game,UiSettings,text,async(source,scheme,token)=>{
                    var request=ApiSettingsSnapshot.Copy(scheme);
                    FusionConfiguration.ApplyConnection(request,current);
                    return (await _translationService.TranslatePlainAsync(source,request,token)).Text;
                },liveCoverage:()=>_selectedGame?.ExePath==path && SelectedTranslationSession()?.Translation is {Enabled:true} session ? session.Snapshot.Coverage : null,providerModel:current.Model,publishFiles:()=>{var active=NativeGameTextProfile(path);if(active.TranslationEditionId.Length>0)GameTranslationFiles.AfterSave(path,game.Name,active,MixedGameTranslation.Find(path,active.TranslationEditionId).Name);});
            case GameDetailAction.TranslationEditions:
                if(!MixedGameTranslation.Supports(game))return null;
                return new WpfTranslationEditions(this,dismiss,game,_fusion,OfflineJobs(),EditionProfile,
                    choice=>ApplyTranslationView(game,choice),()=>_=OpenCatalogJobs182(showRecords:true));
            case GameDetailAction.Manage:
                RequireTranslationManager(game);
                return new WpfTranslationManager(this,dismiss,game,NativeGameTextProfile(path));
            case GameDetailAction.Diagnostics:
                var input=GameDiagnosticInput(game);
                return TranslationStatusPane(this,dismiss,input.Capture,input.Retry,input.Origins);
            case GameDetailAction.MissingText:
            case GameDetailAction.Media:
                await _rememberSelectedTask;
                var store=await RecentStore();
                if(!CompactCurrent(game))return null;
                var record=store.Find(path)??new RecentGame("",game.Name,path,DateTimeOffset.UtcNow);
                if(action==GameDetailAction.Media)
                    return new WpfGameMediaPane(this,dismiss,record,MediaController,
                        ()=>_gameSessions.Find(path)?.Process==FusionGameProcessState.Running);
                var seen=CompactRecentSources(game,NativeGameTextProfile(path)).ToHashSet(StringComparer.Ordinal);
                var samples=new WpfGameTextSamples(()=>Task.FromResult(new[]{record}),_=>NativeGameTextProfile(path),
                    ()=>path,(_,_)=>{},_=>{},ConfirmMissingTranslation,()=>_=OpenCatalogJobs182([record],showRecords:true),
                    focusMissing:true,encountered:seen,inlineMissing:true);
                return new WpfDetailTool(this,dismiss,samples) {Content=samples};
            default:return null;
        }
    }
}
