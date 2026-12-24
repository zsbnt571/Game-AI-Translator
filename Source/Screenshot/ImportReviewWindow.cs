using C=System.Windows.Controls;
using Forms=System.Windows.Forms;
using static ScreenshotTranslationUiTester.NativeDialogControls;

namespace ScreenshotTranslationUiTester;

internal sealed class ImportReviewWindow:NativeDialogWindow
{
    internal string? ImportFile;
    internal string[] Restore=[];
    internal ImportCandidate[] Selected=[];
    internal ImportReviewWindow(ImportHistory history,ImportCandidate[] candidates):base("导入检查与恢复",820,580)
    {
        var items=Column(Text("只检查最近一次批量导入的新卡片。移除卡片不会删除游戏文件。"));
        var actions=Row();
        var picks=new List<(C.CheckBox Check,ImportCandidate Row)>();
        foreach(var row in candidates)
        {
            var box=new C.CheckBox{IsChecked=true,Content=Text(UiLanguage.Text(row.Sidecar.Reason)+"\n"+row.Game.ExePath+"\n→ "+row.Sidecar.Main,localize:false)};
            picks.Add((box,row));items.Children.Add(box);
        }
        if(picks.Count==0)items.Children.Add(Text("没有符合清理条件的新卡片。"));
        else actions.Children.Add(Button("一键清理非游戏入口",()=>{
            Selected=picks.Where(x=>x.Check.IsChecked==true).Select(x=>x.Row).ToArray();
            if(Selected.Length!=0)Finish(Forms.DialogResult.Yes);
        },true));
        if(history.Filtered.Length!=0)
        {
            var panel=Column();
            foreach(var row in history.Filtered)
            {
                panel.Children.Add(Text(UiLanguage.Text(row.Reason)+"\n"+row.Exe+"\n→ "+row.Main,localize:false));
                panel.Children.Add(Button("单独导入",()=>{ImportFile=row.Exe;Finish(Forms.DialogResult.OK);}));
            }
            items.Children.Add(new C.Expander{Header=UiLanguage.Text("已过滤程序")+" ("+history.Filtered.Length+")",Content=panel});
        }
        if(history.Removed.Length!=0)
        {
            var last=history.Removed.Last().Operation;
            actions.Children.Add(Button("撤销上次清理",()=>{
                Restore=history.Removed.Where(x=>x.Operation==last).Select(x=>x.Game.Id).ToArray();
                Finish(Forms.DialogResult.OK);
            }));
            var list=Column();
            foreach(var x in history.Removed.Reverse())
            {
                list.Children.Add(Text(x.Game.ExePath,localize:false));
                list.Children.Add(Button("恢复此项",()=>{Restore=[x.Game.Id];Finish(Forms.DialogResult.OK);}));
            }
            items.Children.Add(new C.Expander{Header=UiLanguage.Text("已移除的卡片")+" ("+history.Removed.Length+")",Content=list});
        }
        actions.Children.Add(ResultButton("关闭",Forms.DialogResult.Cancel));
        Content=Layout(items,actions);
    }
}

public sealed partial class MainForm
{
    private bool ImportCardUnused(RecentGame game)
    {
        if(_fusion==null)return false;
        var key=FusionConfiguration.GameProfileKey(game.ExePath);
        return !_fusion.State.GameProfiles.ContainsKey(key)&&!_fusion.State.GameContent.ContainsKey(key)
            && !SameGame(_fusion.State.LastGame,game.ExePath)
            &&FusionAdapterInstaller.ProcessState(GameDetector.Detect(game.ExePath))==FusionGameProcessState.Stopped;
    }
    private async Task ReviewLastImportAsync()
    {
        var store=await RecentStore();
        var history=store.Imports;
        var candidates=await Task.Run(()=>store.PreviewCleanup(ImportCardUnused));
        if(IsDisposed||history!=store.Imports)return;
        using var dialog=new ImportReviewWindow(history,candidates);
        var answer=dialog.ShowDialog(this);
        if(answer==Forms.DialogResult.Cancel)return;
        if(dialog.ImportFile is {} file){if(File.Exists(file))await ImportLibraryPathsAsync([file],false);return;}
        if(dialog.Selected.Length!=0)
        {
            var count=await Task.Run(()=>store.CleanBatch(dialog.Selected,ImportCardUnused));
            DesktopStatus=UiLanguage.Text("已移除的卡片")+" "+count+" / "+dialog.Selected.Length;
        }
        else if(dialog.Restore.Length!=0)await Task.Run(()=>store.RestoreBatch(dialog.Restore));
        if(!IsDisposed){RefreshLibraryImmediately();ScheduleLibraryRefresh();}
    }
    private async Task UseAlternateAsync(ImportSidecar row)
    {
        var store=await RecentStore();
        if(store.Find(row.Main)==null||!row.Alternate)return;
        var check=await Task.Run(()=>ImportStructure.Identify(row.Exe,new HashSet<string>(StringComparer.OrdinalIgnoreCase){row.Exe,row.Main}));
        if(check==row&&!IsDisposed)await RunLibraryActionAsync(row.Exe,"plain");
    }
}
