using W=System.Windows;
using WC=System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal sealed class NativeCatalogVersions182:NativeDialogWindow
{
    private readonly GameInfo game;
    private readonly ApiSettings settings;
    private readonly WC.ComboBox version=new(){MinWidth=320};
    private readonly WC.TextBlock status=NativeDialogControls.Text("正在读取版本…"),pages=NativeDialogControls.Text("");
    private readonly NativeRecordGrid grid=new(("变化",16),("文件 / 字段",22),("以前",31),("当前",31));
    private CatalogVersions182.Header[] versions=[];
    private CatalogVersions182.Revision? chosenVersion;
    private int compareEpoch;
    private CatalogVersions182.Difference[] rows=[];
    private long expected;
    private string prepared="";
    private int page;
    private bool loading,busy;
    internal NativeCatalogVersions182(GameInfo game,ApiSettings settings):base(UiLanguage.Format($"来源与译文版本 · {game.Name}"),1120,780)
    {
        this.game=game;this.settings=ApiSettingsSnapshot.Copy(settings);
        W.Automation.AutomationProperties.SetAutomationId(this,"CatalogVersions182");
        var commands=NativeDialogControls.Row(version,Button("刷新",Load),Button("保存当前版本",async()=>{await Task.Run(()=>CatalogVersions182.Capture(game,settings,null,"手动保存版本"));await Load();}),Button("回退译文到所选版本…",Restore));
        var root=new WC.DockPanel();WC.DockPanel.SetDock(commands,WC.Dock.Top);root.Children.Add(commands);root.Children.Add(grid.View);
        Content=NativeDialogControls.Layout(root,NativeDialogControls.Column(status,NativeDialogControls.Row(Button("上一页",()=>{page=Math.Max(0,page-1);Render();return Task.CompletedTask;}),pages,Button("下一页",()=>{page++;Render();return Task.CompletedTask;})),NativeDialogControls.Text("比较所选版本与最近记录。部分扫描中未出现的文字不会被判为已删除。回退恢复手工更正、术语与预译缓存；不改游戏文件，也不撤销已运行的游戏。保留最近 24 个版本。")),false);
        version.SelectionChanged+=async(_,_)=>{if(!loading)await Compare();};Loaded+=async(_,_)=>{try{await Load();}catch(Exception e){if(!IsDisposed)status.Text=SafeDiagnosticOutput.ExceptionSummary(e);}};
    }
    private WC.Button Button(string title,Func<Task> action)
    {
        var b=NativeDialogControls.Button(title,()=>{});b.Click+=async(_,_)=>{if(busy)return;busy=true;b.IsEnabled=false;try{await action();}catch(Exception e){if(!IsDisposed)status.Text=SafeDiagnosticOutput.ExceptionSummary(e);}finally{busy=false;if(!IsDisposed)b.IsEnabled=true;}};return b;
    }
    private async Task Load()
    {
        var data=await Task.Run(()=>
        {
            var list=CatalogVersions182.Headers(game,settings);long revision=TranslationWorkspaceStore.For(game.ExePath,settings).Snapshot(true).Revision;
            return(list,revision,CatalogVersions182.PreparedStamp(game.ExePath,settings));
        });
        if(IsDisposed)return;versions=data.list;expected=data.revision;prepared=data.Item3;
        loading=true;version.ItemsSource=versions.Select(v=>UiLanguage.Format($"{v.At.ToLocalTime():g} · {UiLanguage.Text(v.Reason)} · {v.Sources:N0} 处")).ToArray();version.SelectedIndex=versions.Length>1?1:versions.Length-1;loading=false;await Compare();
    }
    private async Task Compare()
    {
        if(version.SelectedIndex<0||versions.Length==0){status.Text="尚无版本。读取资源或保存当前版本后可比较。";return;}
        int epoch=++compareEpoch;string selected=versions[version.SelectedIndex].Id,latest=versions[0].Id;chosenVersion=null;status.Text="正在比较两个版本…";
        try
        {
            var data=await Task.Run(()=>
            {
                var before=CatalogVersions182.Read(game,settings,selected);var after=CatalogVersions182.Read(game,settings,latest);
                var diff=CatalogVersions182.Compare(before,after);
                var manual=before.Manual.Keys.Union(after.Manual.Keys).Where(k=>before.Manual.GetValueOrDefault(k)!=after.Manual.GetValueOrDefault(k)).Select(k=>new CatalogVersions182.Difference("手工更正","译文",k,before.Manual.GetValueOrDefault(k,"")??"",after.Manual.GetValueOrDefault(k,"")??"")).ToArray();
                return(before,diff,manual);
            });
            if(IsDisposed||epoch!=compareEpoch)return;chosenVersion=data.before;rows=[..data.diff,..data.manual];page=0;
            status.Text=$"新增 {data.diff.Count(r=>r.State=="新增")} · 原文变化 {data.diff.Count(r=>r.State=="原文变化")} · 未再读到 {data.diff.Count(r=>r.After.Length==0)} · 手工更正差异 {data.manual.Length}。现有更正不会随资源变化被删除。";Render();
        }
        catch(Exception e){if(!IsDisposed&&epoch==compareEpoch)status.Text=SafeDiagnosticOutput.ExceptionSummary(e);}
    }
    private void Render()
    {
        int count=Math.Max(1,(rows.Length+199)/200);page=Math.Clamp(page,0,count-1);
        grid.Rows.Replace(rows.Skip(page*200).Take(200).Select(v=>{var row=new NativeRecordRow(4);string[] values=[v.State,v.File+" · "+v.Location,v.Before,v.After];for(int i=0;i<4;i++){row.Cells[i].Localized=i==0;row.Cells[i].Value=values[i];}return row;}));pages.Text=$"{page+1} / {count} · {rows.Length:N0} 项";
    }
    private async Task Restore()
    {
        if(chosenVersion is not {} chosen)return;
        if(AppDialog.Show(this,"回退译文版本？",$"将恢复 {chosen.At.ToLocalTime():g} 的手工更正、术语与预译缓存。当前内容先保存为版本；来源文件和游戏文件不变。",AppDialogKind.Confirmation)!=System.Windows.Forms.DialogResult.Yes)return;
        await Task.Run(()=>CatalogVersions182.Capture(game,settings,null,"回退前"));
        await Task.Run(()=>CatalogVersions182.RestoreAsync(game,settings,chosen,expected,prepared));await Load();status.Text="手工更正、术语与预译版本已恢复；引擎运行缓存和已显示内容未回退，可在文本列表核对。";
    }
}
