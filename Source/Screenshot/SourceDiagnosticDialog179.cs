using W=System.Windows;
using WC=System.Windows.Controls;
namespace ScreenshotTranslationUiTester;

internal sealed class SourceDiagnosticDialog179:NativeDialogWindow
{
    internal SourceDiagnosticDialog179(Func<SourceDiagnosticSnapshot?> capture,string? originPath):base(SourceDiagnostics179.Title,960,720)
    {
        var search=NativeDialogControls.Input();var body=NativeDialogControls.Input("",true,true);
        body.VerticalContentAlignment=W.VerticalAlignment.Top;
        System.Windows.Automation.AutomationProperties.SetAutomationId(body,"SourceDiagnosticBody");
        System.Windows.Automation.AutomationProperties.SetAutomationId(search,"SourceDiagnosticSearch");
        System.Windows.Automation.AutomationProperties.SetName(search,UiLanguage.Text(SourceDiagnostics179.SearchHint));
        var sample=capture();TranslationOriginIndex.Document? index=null;string? error=null;
        void Render()=>body.Text=SourceDiagnostics179.LocalText(sample,index,search.Text,error);
        var debounce=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        debounce.Tick+=(_,_)=>{debounce.Stop();if(!IsDisposed)Render();};
        search.TextChanged+=(_,_)=>{debounce.Stop();debounce.Start();};
        var refresh=NativeDialogControls.Button("刷新状态",()=>{});
        async Task Reload()
        {
            refresh.IsEnabled=false;sample=capture();
            var loaded=await Task.Run(()=>SourceDiagnostics179.LoadIndex(originPath));
            if(IsDisposed)return;(index,error)=loaded;Render();refresh.IsEnabled=true;
        }
        refresh.Click+=async(_,_)=>await Reload();Loaded+=async(_,_)=>await Reload();
        void Localize(object? sender,EventArgs args){if(!IsDisposed){System.Windows.Automation.AutomationProperties.SetName(search,UiLanguage.Text(SourceDiagnostics179.SearchHint));Render();}}
        UiLanguage.LanguageChanged+=Localize;Closed+=(_,_)=>{debounce.Stop();UiLanguage.LanguageChanged-=Localize;};
        var panel=new WC.DockPanel();var top=NativeDialogControls.Column(NativeDialogControls.Text(SourceDiagnostics179.SearchHint),search);
        WC.DockPanel.SetDock(top,WC.Dock.Top);panel.Children.Add(top);panel.Children.Add(body);
        Content=NativeDialogControls.Layout(panel,NativeDialogControls.Row(refresh,ResultButton("关闭",System.Windows.Forms.DialogResult.Cancel)),false);Render();
    }
}
