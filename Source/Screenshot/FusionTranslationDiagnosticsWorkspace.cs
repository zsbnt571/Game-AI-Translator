using System.IO.Compression;
using System.Text;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private void ShowTranslationDiagnostics()
    {
        if(_selectedGame is not {} game)return;
        var input=GameDiagnosticInput(game);
        {ShowNativeTranslationDiagnostics(input.Capture,input.Retry,input.Origins);return;}
    }

    private (Func<TranslationDiagnosticReport> Capture,Action Retry,string? Origins) GameDiagnosticInput(GameInfo game)
    {
        string[] PrefixPaths()=>Enum.GetValues<TranslationCacheScope>().SelectMany(scope=>
            RemovedTypingPrefixes.Paths(game.ExePath,NativeGameTextProfile(game.ExePath),scope)).ToArray();
        TranslationDiagnosticReport Capture()
        {
            var data=TranslationSessionFor(game);
            return new(DateTimeOffset.Now,BuildIdentity.ProductVersion,TranslationDiagnosticReport.EngineLabel(game.AdapterId),
                data?.Connection.Connected==true,data?.Translation?.Enabled==true,data?.Translation?.RestorePending==true,
                _fusion is null?0:MixedGameTranslation.Read(game.ExePath).Mix is null?
                    FusionConfiguration.Missing(_fusion.GameSettings(UiSettings,game.ExePath)).Count:GameTranslationReady(game)?0:1,
                data?.Translation?.Snapshot){RemovedPrefixCount=_fusion is null?null:()=>RemovedTypingPrefixes.Count(PrefixPaths()),
                RestorePrefixes=_fusion is null?null:()=>{RemovedTypingPrefixes.Restore(PrefixPaths());TranslationSessionFor(game)?.Translation?.ReloadRestoredPrefixes();},
                UsageSummary=_fusion is null?"":TranslationRequestUsage.Summary(TranslationWorkspaceStore.For(game.ExePath,NativeGameTextProfile(game.ExePath)).FilePath),
                ObservedDetails=_fusion is null?null:()=>PreloadObservations.Describe(game.ExePath,NativeGameTextProfile(game.ExePath))};
        }
        void Retry()
        {
            var data=TranslationSessionFor(game);
            if(data?.Connection.Connected==true&&data.Translation?.Enabled==true)data.Translation.RetryFailures();
        }
        return (Capture,Retry,_fusion is null?null:TranslationOriginIndex.PathFor(game.ExePath,NativeGameTextProfile(game.ExePath)));
    }

    internal void ShowGameRuntimeTranslation(string path)
    {
        var game=_gameSessions.Find(path)?.Game;
        var window=new NativeDialogWindow("游戏取词与回填",700,550);
        var status=NativeDialogControls.Text("");
        var lines=NativeDialogControls.Input("",multiline:true,readOnly:true);
        lines.VerticalContentAlignment=System.Windows.VerticalAlignment.Top;
        System.Windows.Automation.AutomationProperties.SetAutomationId(lines,"RuntimeTranslationEvidence");
        void Refresh()
        {
            var runtime=game is null?null:TranslationSessionFor(game)?.Translation;
            status.Text=runtime?.Enabled==true
                ?UiLanguage.Format($"{game!.Name} · 最近取到的游戏文字")
                :"此游戏当前没有启用内嵌翻译。";
            var observed=runtime?.RuntimeLines??[];
            lines.Text=observed.Length==0?UiLanguage.Text("暂未取到游戏文字。可在游戏中打开菜单或推进对白后刷新。"):
                string.Join("\n\n",observed.Select(row=>UiLanguage.Text(row.Status)+"\n"+UiLanguage.Format($"原文　{row.Source}")+
                    (row.Translation.Length>0?"\n"+UiLanguage.Format($"译文　{row.Translation}"):"")));
        }
        var body=new System.Windows.Controls.DockPanel();
        System.Windows.Controls.DockPanel.SetDock(status,System.Windows.Controls.Dock.Top);body.Children.Add(status);body.Children.Add(lines);
        window.Content=NativeDialogControls.Layout(body,NativeDialogControls.Row(
            NativeDialogControls.Button("刷新",Refresh),NativeDialogControls.Button("关闭",window.Close)),scroll:false);
        void ChangeLanguage(object? sender,EventArgs e)=>Refresh();
        UiLanguage.LanguageChanged+=ChangeLanguage;
        try{Refresh();window.ShowDialog(this);}finally{UiLanguage.LanguageChanged-=ChangeLanguage;}
    }
}
