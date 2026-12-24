using C=System.Windows.Controls;
using W=System.Windows;
using Microsoft.Win32;

namespace ScreenshotTranslationUiTester;

internal static class MissingLibrarySearch
{
    internal static (string[] Paths,bool Limited) Find(string folder,string filename,CancellationToken token)
    {
        var matches=new List<string>();var folders=new Stack<string>();folders.Push(Path.GetFullPath(folder));int count=0;
        while(folders.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            if(++count>30000||matches.Count>=200)return(matches.Order(StringComparer.OrdinalIgnoreCase).ToArray(),true);
            try{
                foreach(string path in Directory.EnumerateFileSystemEntries(current,"*",new EnumerationOptions{RecurseSubdirectories=false,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint}))
                {
                    token.ThrowIfCancellationRequested();
                    if(Directory.Exists(path))folders.Push(path);
                    else if(Path.GetFileName(path).Equals(filename,StringComparison.OrdinalIgnoreCase)&&File.Exists(path))matches.Add(path);
                    if(matches.Count>=200)return(matches.Order(StringComparer.OrdinalIgnoreCase).ToArray(),true);
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        return(matches.Order(StringComparer.OrdinalIgnoreCase).ToArray(),false);
    }
}

internal sealed class MissingLibraryWindow : NativeDialogWindow
{
    private readonly RecentGame[] records;
    private readonly C.ComboBox games,found=new(){MinHeight=34};
    private readonly C.TextBlock oldPath=NativeDialogControls.Text("",localize:false),note=NativeDialogControls.Text("");
    private readonly C.Button confirm;
    private CancellationTokenSource? searching;
    internal (string Id,string Path)? Choice{get;private set;}

    internal MissingLibraryWindow(RecentGame[] records):base("找回失效游戏",720,430)
    {
        this.records=records;games=NativeDialogControls.Choice(records.Select(g=>g.Name));games.ItemTemplate=null;
        var search=NativeDialogControls.Button("在文件夹中查找…",()=>_=Search());
        var manual=NativeDialogControls.Button("手动选择程序…",SelectFile);
        confirm=NativeDialogControls.Button("使用所选路径",Confirm,true);confirm.IsEnabled=false;
        games.SelectionChanged+=(_,_)=>SelectRecord();found.SelectionChanged+=(_,_)=>confirm.IsEnabled=found.SelectedItem is string;
        Content=NativeDialogControls.Layout(NativeDialogControls.Column(games,oldPath,NativeDialogControls.Row(search,manual),found,note),
            NativeDialogControls.Row(ResultButton("取消",System.Windows.Forms.DialogResult.Cancel),confirm));
        SelectRecord();Closed+=(_,_)=>searching?.Cancel();
    }
    private RecentGame? Selected=>games.SelectedIndex>=0?records[games.SelectedIndex]:null;
    private void SelectRecord(){searching?.Cancel();oldPath.Text=Selected?.ExePath??"";found.ItemsSource=null;note.Text="";}
    private void SelectFile()
    {
        if(Selected is not {} game)return;
        using var file=new System.Windows.Forms.OpenFileDialog{Filter="*.exe|*.exe",FileName=Path.GetFileName(game.ExePath),CheckFileExists=true,Multiselect=false};
        if(file.ShowDialog(this)!=System.Windows.Forms.DialogResult.OK)return;
        searching?.Cancel();found.ItemsSource=new[]{file.FileName};found.SelectedIndex=0;note.Text="";
    }
    private async Task Search()
    {
        if(Selected is not {} game)return;
        var picker=new OpenFolderDialog{Multiselect=false,Title=UiLanguage.Text("在文件夹中查找…")};
        if(picker.ShowDialog(this)!=true)return;
        searching?.Cancel();using var request=new CancellationTokenSource();searching=request;found.ItemsSource=null;note.Text=UiLanguage.Text("正在查找同名程序…");
        try{
            var result=await Task.Run(()=>MissingLibrarySearch.Find(picker.FolderName,Path.GetFileName(game.ExePath),request.Token));
            if(request.IsCancellationRequested||IsDisposed)return;
            found.ItemsSource=result.Paths;found.SelectedIndex=result.Paths.Length==1?0:-1;
            note.Text=UiLanguage.Text(result.Limited?"已达到搜索上限，请缩小文件夹范围。":result.Paths.Length==0?"没有找到同名程序，可以手动选择。":"请选择与这条游戏记录对应的程序。");
        }catch(OperationCanceledException)when(request.IsCancellationRequested){}
        catch(Exception e){if(!IsDisposed&&!request.IsCancellationRequested)note.Text=SafeDiagnosticOutput.ExceptionSummary(e);}
        finally{if(ReferenceEquals(searching,request))searching=null;}
    }
    private void Confirm()
    {
        if(Selected is not {} record||found.SelectedItem is not string path)return;
        if(!File.Exists(path)){note.Text=UiLanguage.Text("找不到所选程序。");return;}
        Choice=(record.Id,path);Finish(System.Windows.Forms.DialogResult.OK);
    }
}
public sealed partial class MainForm
{
    private async Task FindMissingLibraryGames()
    {
        try{
            var store=await RecentStore();
            var missing=await Task.Run(()=>store.SnapshotAll().Where(g=>!File.Exists(g.ExePath)).OrderBy(g=>g.Name,StringComparer.CurrentCultureIgnoreCase).ToArray());
            if(IsDisposed)return;
            if(missing.Length==0){AppDialog.Show(this,"找回失效游戏","游戏库中的程序均可找到。");return;}
            using var view=new MissingLibraryWindow(missing);
            if(view.ShowDialog(this)==System.Windows.Forms.DialogResult.OK && view.Choice is {} choice)await RelocateLibraryRecordAsync(choice.Id,choice.Path);
        }catch(Exception e){ShowFusionError(e);}
    }
}
