using System.Windows.Forms;
using W = System.Windows;
using C = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed class NativeTranslationEditions : NativeDetailToolWindow
{
    internal NativeTranslationEditions(GameInfo game,FusionConfiguration configuration,CatalogJobs182 jobs,
        Func<string,ApiSettings> profile,Func<GameTranslationMix?,Task> apply,Action showJobs)
        :base("译文文本",730,666)
    {
        Host(new WpfTranslationEditions(this,Close,game,configuration,jobs,profile,apply,showJobs));
    }
}

internal sealed partial class WpfTranslationEditions : WpfDetailTool
{
    private readonly GameInfo game;
    private readonly FusionConfiguration configuration;
    private readonly Func<string,ApiSettings> profile;
    private readonly Func<GameTranslationMix?,Task> apply;
    private readonly C.ComboBox current=new(){MinWidth=200,MaxWidth=520,Height=36,HorizontalContentAlignment=W.HorizontalAlignment.Stretch};
    private readonly C.TextBlock feedback=NativeDialogControls.Text("");
    private readonly C.StackPanel form=new();
    private readonly C.TextBox name=NativeDialogControls.Input("");
    private readonly C.WrapPanel actions=new();
    private readonly C.Button export,delete,rename;
    private string? renameId;
    private bool refreshing,busy;
    internal override bool RetainWork=>busy;

    internal WpfTranslationEditions(IWin32Window owner,Action dismiss,GameInfo game,FusionConfiguration configuration,CatalogJobs182 jobs,
        Func<string,ApiSettings> profile,Func<GameTranslationMix?,Task> apply,Action showJobs):base(owner,dismiss)
    {
        this.game=game;this.configuration=configuration;this.profile=profile;this.apply=apply;
        W.Automation.AutomationProperties.SetAutomationId(this,"GameTranslationEditions");
        W.Automation.AutomationProperties.SetAutomationId(current,"EditionDisplayChoice");
        current.DisplayMemberPath="Name";
        var root=new C.StackPanel{HorizontalAlignment=W.HorizontalAlignment.Left};
        var row=new C.WrapPanel();
        var caption=NativeDialogControls.Text("当前文本");caption.VerticalAlignment=W.VerticalAlignment.Center;caption.Margin=new(0,0,12,0);
        row.Children.Add(caption);row.Children.Add(current);root.Children.Add(row);
        actions.Margin=new(0,8,0,0);
        void Action(string title,string icon,string id,Func<Task> run,out C.Button button)
        {
            button=WpfThemeResources.Button(title,icon,()=>_=Run(run));
            W.Automation.AutomationProperties.SetAutomationId(button,id);
            button.Margin=new(0,0,8,4);actions.Children.Add(button);
        }
        Task EditName(GameTranslationEdition? text)
        {
            renameId=text?.Id;
            name.Text=text?.Name??MixedGameTranslation.DefaultName(Profile());
            form.Visibility=W.Visibility.Visible;name.Focus();name.SelectAll();
            return Task.CompletedTask;
        }
        Action("新建","plus","EditionNew",()=>EditName(null),out _);
        Action("导入","folder","EditionImportText",Import,out _);
        Action("导出","export","EditionExportText",Export,out export);
        Action("重命名","edit","EditionRename",()=>EditName(current.SelectedItem as GameTranslationEdition),out rename);
        Action("删除","trash","EditionDelete",Delete,out delete);
        Action("关联版本","folder","EditionVersions",ChooseVersion,out _);
        root.Children.Add(actions);root.Children.Add(versionForm);
        form.Visibility=W.Visibility.Collapsed;name.MaxLength=100;
        form.Children.Add(NativeDialogControls.Text("文本名称"));form.Children.Add(name);
        form.Children.Add(WpfActionLayout.Row(WpfThemeResources.Button("确定","check",()=>_=Run(Create),true),
            WpfThemeResources.Button("取消","back",()=>form.Visibility=W.Visibility.Collapsed)));
        root.Children.Add(form);root.Children.Add(feedback);
        if(owner is NativeTranslationEditions)root.Children.Add(NativeDialogControls.Button("关闭",Dismiss));
        Content=root;Refresh();
        current.SelectionChanged+=(_,_)=>{
            if(!refreshing&&!busy&&current.SelectedItem is GameTranslationEdition selected)
                _=Run(()=>Use(selected));
        };
    }

    private string ProfileId=>configuration.GameProfileId(game.ExePath);
    private ApiSettings Profile()=>profile(ProfileId);
    private async Task Run(Func<Task> action)
    {
        if(busy)return;
        busy=true;IsEnabled=false;feedback.Text="";
        try{await action();}
        catch(Exception ex){if(!IsDisposed)feedback.Text=SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally{busy=false;if(!IsDisposed){IsEnabled=true;Refresh();}}
    }
    private void Refresh()
    {
        refreshing=true;
        try
        {
            var settings=MixedGameTranslation.ForGame(game.ExePath,Profile(),ProfileId,configuration.Name(ProfileId),selectLanguage:true);
            var available=MixedGameTranslation.Read(game.ExePath).Editions.Where(e=>MixedGameTranslation.SameLanguage(e.Settings,settings)).ToArray();
            current.ItemsSource=available;
            current.SelectedItem=available.FirstOrDefault(e=>e.Id==settings.TranslationEditionId);
            current.IsEnabled=available.Length>0;
            ClearStaleComparison(settings);
            export.IsEnabled=delete.IsEnabled=rename.IsEnabled=current.SelectedItem!=null;
        }
        finally{refreshing=false;}
    }
    private Task Use(GameTranslationEdition text)=>apply(new(text.Id,text.Id,true));

    private async Task Create()
    {
        string title=name.Text.Trim();
        if(renameId is {} selectedId)
        {
            MixedGameTranslation.Rename(game.ExePath,selectedId,title);
            form.Visibility=W.Visibility.Collapsed;
            return;
        }
        var settings=Profile();string id=ProfileId;
        var text=await Task.Run(()=>MixedGameTranslation.Create(game,title,id,settings,false));
        await Use(text);form.Visibility=W.Visibility.Collapsed;
    }
    private async Task Import()
    {
        var settings=Profile();
        using var dialog=new OpenFileDialog{Filter=UiLanguage.Text("Fusion 译文文件 (*.json)|*.json"),Title=UiLanguage.Text("导入译文到")+" · "+game.Name};
        if(dialog.ShowDialog(DialogOwner)!=DialogResult.OK)return;
        var text=await Task.Run(()=>MixedGameTranslation.ImportText(game,dialog.FileName,settings));
        await Use(text);
        await Task.Run(()=>GameTranslationFiles.Save(game.ExePath,game.Name,text.Settings,text.ExportTitle));
    }
    private async Task Export()
    {
        if(current.SelectedItem is not GameTranslationEdition text)return;
        var settings=text.Bind(Profile());
        var store=TranslationWorkspaceStore.For(game.ExePath,settings);
        string folder=await Task.Run(()=>GameTranslationFiles.Save(game.ExePath,game.Name,settings,text.ExportTitle,true));
        using var dialog=new SaveFileDialog{Filter=UiLanguage.Text("Fusion 译文文件 (*.json)|*.json"),InitialDirectory=folder,RestoreDirectory=true,
            FileName=GameTranslationFiles.ExportName(game.Name,text.ExportTitle,store.Language)};
        if(dialog.ShowDialog(DialogOwner)!=DialogResult.OK)return;
        await Task.Run(()=>{
            var entries=RpgTranslationCache.Load(game.ExePath,settings).Entries;
            foreach(var p in RpgTranslationCache.LoadDisplay(game.ExePath,settings).Entries)entries.TryAdd(p.Key,p.Value);
            store.Export(dialog.FileName,entries,text.ExportTitle);
        });
    }
    private async Task Delete()
    {
        if(current.SelectedItem is not GameTranslationEdition text)return;
        if(AppDialog.Show(DialogOwner,"删除译文文本？",text.Name+"\n"+UiLanguage.Text("删除后无法在 Fusion 中撤销。请先导出需要保留的译文。"),
            AppDialogKind.DestructiveConfirmation,actionLabel:"删除译文")!=DialogResult.Yes)
        {feedback.Text=UiLanguage.Text("没有删除。");return;}
        var other=MixedGameTranslation.Read(game.ExePath).Editions.FirstOrDefault(e=>e.Id!=text.Id&&MixedGameTranslation.SameLanguage(e.Settings,text.Settings));
        if(other!=null)await Use(other);
        else await apply(null);
        MixedGameTranslation.Remove(game.ExePath,text.Id);
    }
}

public sealed partial class MainForm
{
    internal bool NativeEditionAvailable=>!_gameDetecting&&MixedGameTranslation.Supports(_selectedGame);

    private ApiSettings EditionProfile(string profileId)
    {
        var config=_fusion!;
        if(!config.State.Profiles.TryGetValue(profileId,out var profile))throw new IOException("翻译方案已变更，请重新打开窗口。");
        var settings=ApiSettingsSnapshot.Copy(UiSettings);
        FusionConfiguration.ApplyConnection(settings,profile);
        config.State.TranslationContent!.ApplyTo(settings);
        return settings;
    }
    internal void OpenTranslationEditions(GameInfo game,IWin32Window? owner=null)
    {
        if(!MixedGameTranslation.Supports(game))return;
        var dialog=new NativeTranslationEditions(game,_fusion!,OfflineJobs(),EditionProfile,choice=>ApplyTranslationView(game,choice),
            ()=>_=OpenCatalogJobs182(showRecords:true));
        dialog.ShowDialog(owner??this);
    }
}
