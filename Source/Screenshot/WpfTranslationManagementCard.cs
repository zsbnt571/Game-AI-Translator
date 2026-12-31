using W=System.Windows;
using WC=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed class WpfTranslationManagementCard : WC.StackPanel,IDisposable
{
    private readonly List<Action> bindings=[];
    private bool disposed,visible,refreshing;
    private CancellationTokenSource? choiceScan;
    private string choiceScanKey="";
    private ChoiceRetranslation? choicePreview;
    internal WpfTranslationManagementCard(IGameDetailsHost host,W.FrameworkElement heading,
        IEnumerable<WC.Button> buttons,IEnumerable<WC.Button> tools,W.FrameworkElement coverage,Action refresh)
    {
        var manage=this;VerticalAlignment=W.VerticalAlignment.Top;
        Children.Add(heading);
        var management=new WC.WrapPanel();
        var maintenance=new WC.WrapPanel{Margin=new(0,4,0,0)};
        foreach(var (row,actions) in new[]{(management,buttons),(maintenance,tools)})
        foreach(var action in actions)
        {
            action.Margin=new(0,0,8,6);action.MinWidth=104;action.Height=double.NaN;
            row.Children.Add(action);
        }
        Children.Add(management);
        Children.Add(maintenance);

        var help=new WC.Expander {Content=coverage,Margin=new(0,5,0,8)};
        help.SetResourceReference(W.FrameworkElement.StyleProperty,"Fusion.DetailDisclosure");
        manage.Children.Add(help);
        help.Expanded+=(_,_)=>{if(!refreshing)host.SetManagementHelp(true);};
        help.Collapsed+=(_,_)=>{if(!refreshing)host.SetManagementHelp(false);};
        bindings.Add(()=>{help.Header=UiLanguage.Text("ⓘ 说明");help.IsExpanded=host.ManagementHelp;});
        var title=new WC.TextBlock {FontSize=16,FontWeight=W.FontWeights.Bold,Margin=new(0,4,0,5),TextWrapping=W.TextWrapping.Wrap};
        bindings.Add(()=>title.Text=UiLanguage.Text("本游戏设置"));manage.Children.Add(title);
        void Preference(string id,string label)
        {
            var check=new WC.CheckBox {VerticalAlignment=W.VerticalAlignment.Center,Margin=new(0,2,0,2)};
            var caption=new WC.TextBlock {TextWrapping=W.TextWrapping.Wrap};
            check.Content=caption;
            if(id=="japaneseLocale")W.Automation.AutomationProperties.SetAutomationId(check,"GameJapaneseLocale");
            manage.Children.Add(check);
            async void ApplyPreference(object sender,W.RoutedEventArgs args)
            {
                if(refreshing||host.GameDetail.SelectionPending||!check.IsEnabled||host.GameDetail.ScreenTranslationPrimary)return;
                await host.SetManagementPreference(id,check.IsChecked==true);
            }
            // The accessibility Toggle pattern changes IsChecked without raising Click.
            // Ignore programmatic refresh and persist each user toggle exactly once.
            if(id=="japaneseLocale"){check.Checked+=ApplyPreference;check.Unchecked+=ApplyPreference;}
            else check.Click+=ApplyPreference;
            bindings.Add(()=>
            {
                string exe=host.GamePathText;
                if(!visible||string.IsNullOrWhiteSpace(exe)){Visible(check,false);return;}
                string target=host.NativeTranslationTarget;
                if(id=="japaneseLocale"&&!host.GameDetail.CanUseJapaneseLocale){Visible(check,false);return;}
                if(id=="wolfSteam"&&host.GameDetail.WolfSteamOption is null){Visible(check,false);return;}
                bool bundled=id=="bundled";
                Visible(check,!bundled||GameNativeLocalization.FindForPage(exe,target).Length>0);
                if(check.Visibility==W.Visibility.Collapsed)return;
                var (value,defaultValue)=host.ManagementPreference(id);
                caption.Text=bundled?UiLanguage.FormatTemplate("游戏自带 {0} 时也照常翻译",TargetLanguageDisplay.DisplayFromCode(target)):UiLanguage.Text(label);
                check.IsEnabled=!host.GameDetail.ScreenTranslationPrimary;
                check.IsChecked=value??defaultValue;
            });
        }
        var fontSize=new WpfGameFontSize(host);manage.Children.Add(fontSize);bindings.Add(fontSize.Refresh);
        var wolfHelp=new WC.TextBlock { TextWrapping=W.TextWrapping.Wrap, Margin=new(0,6,0,4) };
        var wolfCommand=new WC.TextBox { IsReadOnly=true,TextWrapping=W.TextWrapping.Wrap,Margin=new(0,0,0,4) };
        manage.Children.Add(wolfHelp);manage.Children.Add(wolfCommand);
        bindings.Add(()=>
        {
            var option=host.GameDetail.WolfSteamOption;
            Visible(wolfHelp,option!=null);Visible(wolfCommand,option!=null);
            if(option==null)return;
            wolfHelp.Text=UiLanguage.Text("WOLF 需要专用启动器。仅当此游戏的 Steam 属性中启动选项为空时，复制下方命令到该处。移动或删除 Fusion 前请先移除该命令。");
            if(wolfCommand.Text!=option)wolfCommand.Text=option;
        });
        Preference("wolfSteam","已在 Steam 中设置此游戏的 WOLF 启动命令");
        Preference("japaneseLocale","翻译启动时使用日文环境（修复标题和标点乱码）");
        Preference("gender","使用角色性别");
        Preference("choices","选项带上下文");
        var choiceHint = new WC.TextBlock {TextWrapping=W.TextWrapping.Wrap, Margin=new(0,0,0,4)};
        bindings.Add(()=>choiceHint.Text=host.GameDetail.ScreenTranslationPrimary?"":UiLanguage.Text("把选项前 1–3 句对白一起发给 AI 翻译服务作参考；谷歌、必应只发选项。"));
        manage.Children.Add(choiceHint);
        Preference("bundled","");
        var estimate=new WC.TextBlock();estimate.TextWrapping=W.TextWrapping.Wrap;
        var retryChoices=WpfThemeResources.Button("按上下文重翻选项","refresh",async()=>
        {
            if(choicePreview is not {} preview)return;
            if(await host.RetranslateChoiceGroups(preview)){choiceScanKey="";refresh();}
        });
        async Task ScanChoices(string key,CancellationToken token)
        {
            try
            {
                var result=await host.ChoicePreview(token);
                if(!disposed&&!token.IsCancellationRequested&&key==choiceScanKey){choicePreview=result;refresh();}
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch(Exception error){AppLog.Write("choice-preview",SafeDiagnosticOutput.ExceptionSummary(error));}
        }
        manage.Children.Add(estimate);manage.Children.Add(retryChoices);
        bindings.Add(()=>
        {
            bool enabled=false;
            if(visible&&!host.GameDetail.ScreenTranslationPrimary&&!string.IsNullOrEmpty(host.GamePathText)){var (val,def)=host.ManagementPreference("choices");enabled=val??def;}
            string key=enabled?host.ChoicePreviewIdentity:"";
            if(key!=choiceScanKey)
            {
                choiceScan?.Cancel();choiceScan?.Dispose();choiceScan=null;
                choicePreview=null;choiceScanKey=key;
                if(key.Length>0){choiceScan=new();_=ScanChoices(key,choiceScan.Token);}
            }
            Visible(estimate,choicePreview!=null);Visible(retryChoices,choicePreview!=null);
            if(choicePreview!=null)estimate.Text=choicePreview.Summary;
        });
    }
    internal void Refresh(bool shown)
    {
        refreshing=true;visible=shown;
        try{foreach(var binding in bindings)binding();}finally{refreshing=false;}
    }
    private static void Visible(W.UIElement element,bool show)=>element.Visibility=show?W.Visibility.Visible:W.Visibility.Collapsed;
    public void Dispose(){disposed=true;choiceScan?.Cancel();choiceScan?.Dispose();}
}
