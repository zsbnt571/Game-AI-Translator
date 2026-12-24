using W=System.Windows;
using WC=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    internal async void OpenComponentInventory()
    {
        try
        {
            var store=await RecentStore();
            var games=store.SnapshotAll();
            var dialog=new ComponentInventoryWindow(games){Owner=W.Application.Current.MainWindow};
            dialog.ShowDialog();
        }
        catch(Exception e){W.MessageBox.Show(SafeDiagnosticOutput.ExceptionSummary(e),UiLanguage.Text("旧组件清单"));}
    }
}

internal sealed class ComponentInventoryWindow:W.Window
{
    private readonly RecentGame[] games;
    private readonly WC.ListBox list=new(){SelectionMode=WC.SelectionMode.Extended,HorizontalContentAlignment=W.HorizontalAlignment.Stretch};
    private readonly WC.TextBlock feedback=new(){TextWrapping=W.TextWrapping.Wrap};
    private readonly WC.StackPanel buttons=new(){Orientation=WC.Orientation.Horizontal};
    private sealed record Row(LibraryComponentInventory.Entry? Entry,GameInfo Game,string Name,bool Undo)
    {
        public override string ToString()=>Name+"　"+UiLanguage.Text(Entry?.Action??"不动")+"　"+
            UiLanguage.Text(Entry?.Evidence??"已备份")+"　"+UiLanguage.Text(Entry?.CanRestore==true?Entry.Action==LibraryComponentInventory.Leave?"请到游戏页的「···」选择删除软件注入（保留译文）。":"可以还原":"缺少可核对的原始记录")+"　"+string.Join(" · ",Entry?.Files??[]);
    }
    internal ComponentInventoryWindow(RecentGame[] games)
    {
        this.games=games;Title=UiLanguage.Text("旧组件清单");Width=940;Height=590;
        WindowStartupLocation=W.WindowStartupLocation.CenterOwner;
        WpfThemeResources.Apply(Resources);
        var layout=new WC.DockPanel{Margin=new W.Thickness(16)};
        var apply=WpfThemeResources.Button("备份后处理所选项",null,()=>_=Process(false));buttons.Children.Add(apply);
        list.SelectionChanged+=(_,_)=>WpfThemeResources.SetButton(apply,list.SelectedItems.Count==1 &&
            list.SelectedItem is Row{Entry.Action:LibraryComponentInventory.Update}?"备份后更新":"备份后处理所选项",null);
        buttons.Children.Add(WpfThemeResources.Button("撤销所选项",null,()=>_=Process(true)));
        WC.DockPanel.SetDock(buttons,WC.Dock.Bottom);layout.Children.Add(buttons);
        var messages=new WC.ScrollViewer{Content=feedback,MaxHeight=126,VerticalScrollBarVisibility=WC.ScrollBarVisibility.Auto};
        WC.DockPanel.SetDock(messages,WC.Dock.Bottom);layout.Children.Add(messages);
        layout.Children.Add(list);Content=layout;
        Loaded+=async (_,_)=>await DesktopActionErrors.Run(LoadRows);
    }
    private async Task LoadRows()
    {
        list.IsEnabled=buttons.IsEnabled=false;
        var result=await Task.Run(()=>
        {
            var rows=new List<Row>();var errors=new List<string>();
            foreach(var g in games)
                try
                {
                    if(!File.Exists(g.ExePath))continue;
                    var game=GameDetector.Detect(g.ExePath);var entry=LibraryComponentInventory.Inspect(game);
                    bool undo=LibraryComponentChanges.CanUndo(game);
                    if(entry!=null||undo)rows.Add(new(entry,game,g.Name,undo));
                }
                catch(Exception e){errors.Add(g.Name+" · "+SafeDiagnosticOutput.ExceptionSummary(e));}
            return (rows,errors);
        });
        list.ItemsSource=result.rows.OrderBy(row=>row.Entry?.Action switch{"建议更新"=>0,"建议还原"=>1,_=>2}).ThenBy(row=>row.Name).ToArray();
        list.IsEnabled=buttons.IsEnabled=true;
        if(result.errors.Count>0)feedback.Text=string.Join(Environment.NewLine,result.errors);
    }
    private async Task Process(bool undo)
    {
        var rows=list.SelectedItems.Cast<Row>().ToArray();
        if(rows.Length==0)return;
        if(rows.Any(row=>undo?!row.Undo||rows.Length>1&&!LibraryComponentChanges.CanBatchUndo(row.Game):row.Entry==null||row.Entry.Action==LibraryComponentInventory.Leave||
                    rows.Length>1 && !row.Entry.Batch))
        {feedback.Text=UiLanguage.Text(!undo&&rows.Any(r=>r.Entry?.CanRestore==true&&r.Entry.Action==LibraryComponentInventory.Leave)?"请到游戏页的「···」选择删除软件注入（保留译文）。":"所选项无法一起处理，请查看单款详情。");return;}
        string description=string.Join(Environment.NewLine,rows.Select(row=>row.ToString()));
        string confirm=UiLanguage.Text(undo?"撤销所选项":"先备份并核对，再处理所列文件。");
        if(W.MessageBox.Show(this,confirm+Environment.NewLine+description,Title,W.MessageBoxButton.OKCancel)!=W.MessageBoxResult.OK)return;
        list.IsEnabled=buttons.IsEnabled=false;
        try
        {
            var results=await Task.Run(()=>
            {
                var lines=new List<string>();
                foreach(var row in rows)
                    try
                    {
                        if(undo)LibraryComponentChanges.Undo(row.Game);else LibraryComponentChanges.Apply(row.Entry!,rows.Length==1);
                        lines.Add(row.Name+" · "+UiLanguage.Text("已完成"));
                    }
                    catch(Exception e){lines.Add(row.Name+" · "+SafeDiagnosticOutput.ExceptionSummary(e));}
                return lines;
            });
            await LoadRows();feedback.Text=string.Join(Environment.NewLine,results);
        }
        catch(Exception e){feedback.Text=SafeDiagnosticOutput.ExceptionSummary(e);}
        finally{list.IsEnabled=buttons.IsEnabled=true;}
    }
}
