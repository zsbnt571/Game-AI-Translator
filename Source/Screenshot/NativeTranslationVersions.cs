using C=System.Windows.Controls;
using W=System.Windows;
using System.Windows.Forms;

namespace ScreenshotTranslationUiTester;

internal sealed partial class WpfTranslationEditions
{
    private readonly C.StackPanel versionForm=new();
    private (string Id, string Name)? comparisonEdition;
    private (string Id, string Name) CurrentEdition(ApiSettings settings) =>
        current.SelectedItem is GameTranslationEdition edition
            ? (edition.Id, edition.Name) : ("", MixedGameTranslation.DefaultName(settings));

    private void ClearStaleComparison(ApiSettings settings)
    {
        if (comparisonEdition == null || comparisonEdition == CurrentEdition(settings)) return;
        versionForm.Children.Clear();
        comparisonEdition = null;
    }
    private sealed record VersionChoice(RecentGame Game,GameTranslationEdition Text)
    {
        public override string ToString()=>Game.Name+" · "+Text.Name+"  ("+Path.GetFileName(Path.GetDirectoryName(Game.ExePath))+")";
    }
    private async Task ChooseVersion()
    {
        versionForm.Children.Clear();
        var lib=new RecentGameStore();
        var mine=lib.Find(game.ExePath);if(mine==null)return;
        var settings=Profile();
        var active = CurrentEdition(settings);
        comparisonEdition = active;
        var me = new TranslationVersionLinks.Text(mine.Id, active.Id);
        await Task.Run(()=>TranslationVersionLinks.CatchUp(me));
        var linked=TranslationVersionLinks.For(me);
        var games=lib.SnapshotAll();
        var candidates=await Task.Run(()=>TranslationVersionSuggestions.Find(mine,games,CancellationToken.None));
        var choices=games.Where(g=>candidates.Any(x=>x.Id==g.Id)||linked.Any(x=>x.A.GameId==g.Id||x.B.GameId==g.Id))
            .GroupBy(g => g.TranslationOrigin ?? g.ExePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(g => File.Exists(g.ExePath))
                .ThenByDescending(g => g.TranslationOrigin == null).First())
            .SelectMany(g=>MixedGameTranslation.Read(g.ExePath).Editions.Where(e=>MixedGameTranslation.SameLanguage(settings,e.Settings)).Select(e=>new VersionChoice(g,e))).ToArray();
        if(choices.Length==0){feedback.Text=UiLanguage.Text("没有找到可能相关的版本。请先读取两款游戏的原文。");return;}
        versionForm.Children.Add(NativeDialogControls.Text("可能是同一游戏的不同版本"));
        var list=new C.ComboBox{ItemsSource=choices,MinWidth=260,MaxWidth=660,SelectedIndex=0};
        versionForm.Children.Add(list);
        list.ToolTip=choices[0].Game.ExePath;
        var details=new C.StackPanel();
        var compare=WpfThemeResources.Button("比较原文","search",()=>_=Run(CompareSelected));
        compare.HorizontalAlignment=W.HorizontalAlignment.Left;
        versionForm.Children.Add(compare);
        versionForm.Children.Add(details);
        list.SelectionChanged+=(_,_)=>{details.Children.Clear();list.ToolTip=(list.SelectedItem as VersionChoice)?.Game.ExePath;};
        async Task CompareSelected()
        {
            details.Children.Clear();
            if(list.SelectedItem is not VersionChoice choice)return;
            var other=new TranslationVersionLinks.Text(choice.Game.Id,choice.Text.Id);
            var data=await Task.Run(()=>TranslationVersionLinks.Compare(other,me,settings));
            var here=active.Name;
            details.Children.Add(NativeDialogControls.Text(string.Format(UiLanguage.Text("将关联「{0}」的「{1}」与「{2}」的「{3}」。"),
                mine.Name,here,choice.Game.Name,choice.Text.Name)));
            details.Children.Add(NativeDialogControls.Text(string.Format(UiLanguage.Text("原文 {0} 句，可沿用 {1} 句，其中可补入 {2} 句。新增 {3} 句，未通过检查 {4} 句。"),
                data.Total,data.Shared-data.Invalid,data.Available,data.Missing,data.Invalid)));
            if(TranslationVersionLinks.Connected(me,other)){
                details.Children.Add(WpfThemeResources.Button("取消关联","close",()=>_=Run(async()=>{
                    await Task.Run(()=>TranslationVersionLinks.Disconnect(me,other));versionForm.Children.Clear();
                })));
                var a=MixedGameTranslation.Read(game.ExePath).Editions.First(e=>e.Id==me.EditionId);
                var left=TranslationWorkspaceStore.For(game.ExePath,a.Bind(settings));
                var right=TranslationWorkspaceStore.For(choice.Game.ExePath,choice.Text.Bind(choice.Text.Settings));
                foreach(string key in data.Conflicts){
                    string x=left.Snapshot().Terms[key],y=right.Snapshot().Terms[key];
                    var row=new C.WrapPanel();
                    row.Children.Add(NativeDialogControls.Text(key));
                    void Option(string value,TranslationWorkspaceStore target,ApiSettings profile,string exe){
                        row.Children.Add(WpfThemeResources.Button(value,"check",()=>_=Run(async()=>{
                            var syntax=await Task.Run(()=>EmbeddedGameAdapters.TextSyntax(GameDetector.Detect(exe)));
                            var kind=target.Snapshot(true).NameKinds.GetValueOrDefault(key)??"其他";
                            var changes=new Dictionary<string,(string,string,bool)>{{key,(kind,value,key==value)}};
                            if(await TermImpactDialog.EditAsync(DialogOwner,target,profile,syntax,changes,key,value,isClosed:()=>IsDisposed)!=null)
                                await CompareSelected();
                        })));
                    }
                    Option(x,right,choice.Text.Bind(choice.Text.Settings),choice.Game.ExePath);Option(y,left,a.Bind(settings),game.ExePath);details.Children.Add(row);
                }
            }else{
                if(data.Conflicts.Length>0)details.Children.Add(NativeDialogControls.Text(UiLanguage.Text("术语冲突")+ " · "+string.Join("、",data.Conflicts)));
                details.Children.Add(WpfThemeResources.Button("关联这两份文本","check",()=>_=Run(async()=>{
                    await Task.Run(()=>TranslationVersionLinks.Connect(other,me,settings,ProfileId));Refresh();await ChooseVersion();
                }),true));
            }
        }
    }
}

