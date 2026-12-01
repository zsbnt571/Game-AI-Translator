using W=System.Windows;
using C=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed partial class WpfAppearanceEditor168
{
    private string? borderGameId;
    private LibraryBorderState borderState=LibraryBorderState.Running;
    private LibraryBorderProfile EditingBorder=>LibraryBorderProfiles.Resolve(draft,borderGameId??"",borderState);
    private void SetEditingBorder(LibraryBorderProfile profile)=>draft=LibraryBorderProfiles.Set(draft,borderGameId,borderState,profile);
    private void SetEditingRim(LibraryRimSettings value)=>SetEditingBorder(EditingBorder with{Rim=value});
    private LibraryPreferences PreviewPreferences()
    {
        // Real game IDs never enter the sample library. Only the first sample
        // adopts the selected game's overrides; the second stays global.
        if(borderGameId is null)return draft;
        return draft with{GameBorders=[new("preview0",
            LibraryBorderProfiles.Resolve(draft,borderGameId,LibraryBorderState.Idle),
            LibraryBorderProfiles.Resolve(draft,borderGameId,LibraryBorderState.Running),
            LibraryBorderProfiles.Resolve(draft,borderGameId,LibraryBorderState.Hover))]};
    }
    private void BuildBorderScope()
    {
        Section("游戏边框");
        var scope=new C.ComboBox{MinHeight=32,HorizontalAlignment=W.HorizontalAlignment.Stretch};
        Id(scope,"BorderGameScope");Row(controls,"应用范围",scope);
        string[] ids=[];string[] titles=[];
        updates.Add(()=>
        {
            var games=host.NativeAppearanceGames.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            var newIds=new[]{""}.Concat(games.Select(x=>x.Id)).ToArray();
            var newTitles=new[]{UiLanguage.Text("全部游戏（全局）")}.Concat(games.Select(x=>x.Name)).ToArray();
            if(!newIds.SequenceEqual(ids)||!newTitles.SequenceEqual(titles))
            {
                ids=newIds;titles=newTitles;
                scope.ItemsSource=games.Select(x=>new C.ComboBoxItem{Content=x.Name,ToolTip=x.ExePath})
                    .Prepend(new C.ComboBoxItem{Content=titles[0]}).ToArray();
            }
            int index=Array.IndexOf(ids,borderGameId??"");
            if(index<0){borderGameId=null;index=0;}scope.SelectedIndex=index;
        });
        scope.SelectionChanged+=(_,_)=>
        {
            if(updating||scope.SelectedIndex<0)return;
            borderGameId=scope.SelectedIndex==0?null:ids[scope.SelectedIndex];Refresh();
        };
        scope.PreviewMouseWheel+=(_,e)=>{if(!scope.IsDropDownOpen){WpfScrollRouting.RouteToParent(scope,e);e.Handled=true;}};
        Help(controls,"选择游戏可单独设置；修改下方选项会建立该状态的专属设置。勾选沿用可恢复全局设置。");
        var tabs=new C.TabControl{BorderThickness=new(0),Background=System.Windows.Media.Brushes.Transparent,Padding=new(0),Margin=new(0,5,0,10)};
        tabs.Template=(C.ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="TabControl">
                <UniformGrid Rows="1" Columns="3" IsItemsHost="True"/>
            </ControlTemplate>
            """);
        tabs.ItemContainerStyle=(W.Style)System.Windows.Markup.XamlReader.Parse("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TabItem">
              <Setter Property="Foreground" Value="{DynamicResource Fusion.Muted}"/>
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TabItem">
                <Border x:Name="Line" Background="Transparent" BorderBrush="{DynamicResource Fusion.Border}" BorderThickness="0,0,0,1" Padding="5,8">
                  <TextBlock Text="{TemplateBinding Header}" TextAlignment="Center" VerticalAlignment="Center" TextWrapping="Wrap"/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsSelected" Value="True"><Setter Property="Foreground" Value="{DynamicResource Fusion.Accent}"/><Setter TargetName="Line" Property="BorderBrush" Value="{DynamicResource Fusion.Accent}"/><Setter TargetName="Line" Property="BorderThickness" Value="0,0,0,2"/></Trigger>
                  <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Line" Property="BorderThickness" Value="1,1,1,2"/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
            """);
        Id(tabs,"BorderGameState");controls.Children.Add(tabs);
        ApplicationLanguage? tabLanguage=null;
        updates.Add(()=>{if(tabLanguage!=UiLanguage.Current){tabLanguage=UiLanguage.Current;tabs.ItemsSource=new[]{"未运行","运行中","鼠标悬停"}.Select(UiLanguage.Text).ToArray();}
            W.Automation.AutomationProperties.SetName(tabs,UiLanguage.Text("游戏状态"));tabs.SelectedIndex=(int)borderState;});
        tabs.SelectionChanged+=(_,_)=>{if(updating||tabs.SelectedIndex<0)return;borderState=(LibraryBorderState)tabs.SelectedIndex;Refresh();};
        var hint=Label("把鼠标移到示例卡片上，或勾选“一直显示悬停样子”，即可查看效果。");
        hint.FontSize=12;hint.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Muted");controls.Children.Add(hint);
        var priority=Row(controls,"运行时鼠标悬停",Choice("RunningHoverBorder",["运行中边框","悬停边框"],
            ()=>draft.UseHoverBorderWhileRunning?1:0,i=>draft=draft with{UseHoverBorderWhileRunning=i==1}));
        var darken=Check("悬停时加深卡片外框",()=>draft.DarkenHoverFrame,
            value=>draft=draft with{DarkenHoverFrame=value},"DarkenHoverFrame");
        updates.Add(()=>hint.Visibility=priority.Visibility=darken.Visibility=
            borderState==LibraryBorderState.Hover?W.Visibility.Visible:W.Visibility.Collapsed);
        var inherit=new C.CheckBox{Margin=new(0,5,0,10),MinHeight=24};Id(inherit,"InheritGlobalBorder");controls.Children.Add(inherit);
        updates.Add(()=>
        {
            inherit.Content=UiLanguage.Text("沿用此状态的全局设置");inherit.Visibility=borderGameId is null?W.Visibility.Collapsed:W.Visibility.Visible;
            var own=draft.GameBorders?.FirstOrDefault(x=>x.GameId==borderGameId);
            inherit.IsChecked=own?.For(borderState) is null;
        });
        inherit.Click+=(_,_)=>
        {
            if(updating||borderGameId is null)return;
            draft=LibraryBorderProfiles.Set(draft,borderGameId,borderState,inherit.IsChecked==true?null:EditingBorder);
            Changed();
        };
    }
}
