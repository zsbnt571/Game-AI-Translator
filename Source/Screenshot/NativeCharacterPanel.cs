using W=System.Windows;
using WC=System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal sealed class NativeCharacterPanel : WC.StackPanel
{
    private readonly GameCharacterProfiles profiles;
    private readonly string executable;
    private readonly WC.ComboBox selection=NativeDialogControls.Choice(["不指定","男","女"]);
    private readonly WC.TextBlock feedback=NativeDialogControls.Text("");
    private string selected="";
    private bool syncing;
    internal NativeCharacterPanel(string executable)
    {
        this.executable=executable;profiles=GameCharacterProfiles.For(executable);
        Children.Add(NativeDialogControls.Text("角色性别"));Children.Add(selection);Children.Add(feedback);
        selection.SelectionChanged+=(_,_)=>{
            if(syncing||selected.Length==0||selection.SelectedIndex<0)return;
            TranslationReviewBackup.Create(executable);
            var ok=profiles.SetSelection(selected,GamePeoplePanel.FromIndex(selection.SelectedIndex));
            feedback.Text=ok?"已保存。":"角色设置未保存。";
            if(!ok)SelectCharacter(selected);
        };
    }
    internal void SelectCharacter(string id)
    {
        selected=id;syncing=true;
        try{var p=profiles.Snapshot().FirstOrDefault(p=>p.CharacterId==id);selection.IsEnabled=p!=null;
            selection.SelectedIndex=p==null?-1:p.Selection==CharacterGenderSelection.Male?1:p.Selection==CharacterGenderSelection.Female?2:0;}
        finally{syncing=false;}
    }
    internal static string Format(string key,params object[] values)=>UiLanguage.FormatTemplate(key,values);
}

internal sealed class NativeCharacterWindow : NativeDialogWindow
{
    internal Func<CharacterTrial,bool>? OpenTrial { get; init; }
    internal NativeCharacterWindow(GameInfo game,ApiSettings? settings=null) : base(UiLanguage.Format($"角色性别 · {game.Name}"),1060,740)
    {
        MinWidth=620;MinHeight=440;
        settings??=new FusionConfiguration().GameSettings(new ApiSettings(),game.ExePath);
        Content=new GamePeoplePanel(game,settings){Margin=new(18),OpenTrial=trial=>{
            if(OpenTrial?.Invoke(trial)!=true)return false;
            Close();return true;
        }};
    }
}
