using System.IO.Compression;
using System.Text;
using WC=System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal sealed class NativeDiagnosticDialog : NativeDetailToolWindow
{
    private readonly WpfDiagnosticPane pane;
    internal NativeDiagnosticDialog(string title,Func<IWin32Window,Action,WpfDiagnosticPane> create):base(title,840,650)
    {pane=create(this,Close);Host(pane);}
    internal NativeDiagnosticDialog(string title,(byte[] Text,byte[] Json) initial,Func<Task<(byte[] Text,byte[] Json)>> capture,string textName,string jsonName,string archiveName,Func<bool>? canRetry=null,Action? retryAction=null,Func<byte[],byte[]>? localizeText=null,Action<IWin32Window>? sourceDetails=null):base(title,840,650)
    {
        pane=new(this,Close,title,initial,capture,textName,jsonName,archiveName,canRetry,retryAction,localizeText,sourceDetails);
        Host(pane);
    }
    internal void ExportSnapshot(string path)=>pane.ExportSnapshot(path);
}

internal sealed class WpfDiagnosticPane : WpfDetailTool
{
    private readonly WC.TextBox body=NativeDialogControls.Input("",true,true);
    private (byte[] Text,byte[] Json) snapshot;
    private readonly string textName,jsonName,archiveName;
    private readonly Func<Task<(byte[] Text,byte[] Json)>> capture;
    internal WpfDiagnosticPane(IWin32Window owner,Action dismiss,string title,(byte[] Text,byte[] Json) initial,Func<Task<(byte[] Text,byte[] Json)>> capture,string textName,string jsonName,string archiveName,Func<bool>? canRetry=null,Action? retryAction=null,Func<byte[],byte[]>? localizeText=null,Action<IWin32Window>? sourceDetails=null,Action? restorePrefixes=null,Func<int>? removedCount=null,Func<string>? inspection=null,Func<TranslationLine[]>? recent=null):base(owner,dismiss)
    {
        this.capture=capture;this.textName=textName;this.jsonName=jsonName;this.archiveName=archiveName;snapshot=initial;body.Text=inspection?.Invoke()??Encoding.UTF8.GetString(initial.Text);
        body.VerticalContentAlignment=System.Windows.VerticalAlignment.Top;
        System.Windows.Automation.AutomationProperties.SetAutomationId(body,"DiagnosticReportBody");
        WpfLineInspector? history=null;
        System.Windows.UIElement content=body;
        if(recent!=null)
        {
            var tabs=new WC.TabControl{Margin=new(0,0,0,6)};
            body.SetResourceReference(WC.Control.ForegroundProperty,"Fusion.Text");
            var overview=new WC.TabItem{Header=NativeDialogControls.Text("翻译状态与排查"),Content=body};
            history=new WpfLineInspector{Margin=new(10)};
            var lines=new WC.TabItem{Header=NativeDialogControls.Text("逐句排查"),Content=history};
            System.Windows.Automation.AutomationProperties.SetAutomationId(lines,"TranslationLineHistory");
            tabs.Items.Add(overview);tabs.Items.Add(lines);tabs.SelectedIndex=0;content=tabs;
            tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,tabs)&&lines.IsSelected)history.Present(recent());};
        }
        void UpdateHistory(){if(history?.IsVisible==true&&recent!=null)history.Present(recent());}
        var refresh=NativeDialogControls.Button("刷新状态",()=>{});var export=NativeDialogControls.Button("导出报告包…",()=>{});var retry=NativeDialogControls.Button("重试失败",()=>{});retry.IsEnabled=canRetry?.Invoke()==true;
        var close=NativeDialogControls.Button("关闭",Dismiss);
        var restore=NativeDialogControls.Button("恢复已移除的半句译文",()=>{});
        restore.IsEnabled=removedCount?.Invoke()>0;
        restore.Click+=(_,_)=>{try{restorePrefixes?.Invoke();refresh.RaiseEvent(new System.Windows.RoutedEventArgs(WC.Button.ClickEvent));}
            catch(Exception ex){AppDialog.Show(DialogOwner,"读取失败",UiOperationText.Error(ex),AppDialogKind.Error);}};
        string retryLabel="重试失败",exportLabel="导出报告包…";
        System.Windows.Automation.AutomationProperties.SetAutomationId(refresh,"RefreshDiagnosticReport");
        refresh.Click+=async(_,_)=>{refresh.IsEnabled=false;try{var updated=await capture();if(!IsDisposed){snapshot=updated;UpdateHistory();body.Text=inspection?.Invoke()??Encoding.UTF8.GetString(updated.Text);retryLabel="重试失败";retry.Content=UiLanguage.Text(retryLabel);retry.IsEnabled=canRetry?.Invoke()==true;restore.IsEnabled=removedCount?.Invoke()>0;}}catch(Exception ex){if(!IsDisposed)AppDialog.Show(DialogOwner,"读取失败",UiOperationText.Error(ex),AppDialogKind.Error);}finally{if(!IsDisposed)refresh.IsEnabled=true;}};
        retry.Click+=(_,_)=>{retryAction?.Invoke();retry.IsEnabled=false;retryLabel="已安排重试";retry.Content=UiLanguage.Text(retryLabel);};
        export.Click+=(_,_)=>{using var save=new SaveFileDialog{Filter=UiLanguage.Text("诊断报告包 (*.zip)|*.zip"),FileName=archiveName+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip",OverwritePrompt=true};if(save.ShowDialog(DialogOwner)!=System.Windows.Forms.DialogResult.OK)return;
            try{ExportSnapshot(save.FileName);exportLabel="报告已导出";export.Content=UiLanguage.Text(exportLabel);}catch(Exception ex){AppDialog.Show(DialogOwner,"导出失败",UiOperationText.Error(ex),AppDialogKind.Error);}};
        void Localize(object? sender,EventArgs args)
        {
            if(IsDisposed)return;
            if(DialogOwner is NativeDiagnosticDialog window)window.Title=UiLanguage.Text(title);refresh.Content=UiLanguage.Text("刷新状态");retry.Content=UiLanguage.Text(retryLabel);export.Content=UiLanguage.Text(exportLabel);close.Content=UiLanguage.Text("关闭");
            UpdateHistory();if(localizeText is not null){snapshot.Text=localizeText(snapshot.Json);body.Text=inspection?.Invoke()??Encoding.UTF8.GetString(snapshot.Text);}
        }
        UiLanguage.LanguageChanged+=Localize;Released+=()=>UiLanguage.LanguageChanged-=Localize;
        var actions=NativeDialogControls.Row(refresh);if(retryAction is not null)actions.Children.Add(retry);
        if(sourceDetails is not null){var sources=NativeDialogControls.Button(SourceDiagnostics179.Title,()=>sourceDetails(DialogOwner));System.Windows.Automation.AutomationProperties.SetAutomationId(sources,"ShowSourceDiagnostics");actions.Children.Add(sources);}
        if(restorePrefixes is not null)actions.Children.Add(restore);
        actions.Children.Add(export);actions.Children.Add(close);Content=NativeDialogControls.Layout(content,actions,false);
    }
    internal void ExportSnapshot(string path)
    {
        using var file=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None);
        using var zip=new ZipArchive(file,ZipArchiveMode.Create);
        using(var entry=zip.CreateEntry(textName).Open())entry.Write(snapshot.Text);
        using(var entry=zip.CreateEntry(jsonName).Open())entry.Write(snapshot.Json);
    }
}

public sealed partial class MainForm
{
    private void ShowNativeTranslationDiagnostics(Func<TranslationDiagnosticReport> capture,Action retryAction,string? originPath=null)
    {
        using var dialog=BuildNativeTranslationDiagnostics(capture,retryAction,originPath);dialog.ShowDialog(this);
    }
    internal NativeDiagnosticDialog BuildNativeTranslationDiagnostics(Func<TranslationDiagnosticReport> capture,Action retryAction,string? originPath=null)
        =>new("翻译状态与排查",(owner,close)=>TranslationStatusPane(owner,close,capture,retryAction,originPath));
    private WpfDiagnosticPane TranslationStatusPane(IWin32Window owner,Action dismiss,Func<TranslationDiagnosticReport> capture,Action retryAction,string? originPath)
    {
        var report=capture();(byte[] Text,byte[] Json) Bytes()=>(Encoding.UTF8.GetBytes(report.Text()),Encoding.UTF8.GetBytes(report.Json()));
        return new WpfDiagnosticPane(owner,dismiss,"翻译状态与排查",Bytes(),()=>{report=capture();return Task.FromResult(Bytes());},"translation-status.txt","translation-status.json","Fusion-translation-status",()=>report.Connected&&report.Enabled&&report.Sample is {} sample&&sample.RetryScheduledTexts+sample.RetryStoppedTexts>0,retryAction,_=>Encoding.UTF8.GetBytes(report.Text()),parent=>{using var detail=new SourceDiagnosticDialog179(()=>capture().Sample?.SourceDiagnostics,originPath);detail.ShowDialog(parent);},report.RestorePrefixes,report.RemovedPrefixCount,()=>report.InspectText()+PageStatisticsForSelected(),()=>report.Sample?.RecentLines??[]);
    }
}
