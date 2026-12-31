using W=System.Windows;
using C=System.Windows.Controls;
using P=System.Windows.Controls.Primitives;
using System.Globalization;

namespace ScreenshotTranslationUiTester;

internal sealed partial class WpfAppearanceEditor168
{
    private static readonly C.ControlTemplate RimSliderTemplate=(C.ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
          <Grid Height="28" Background="Transparent">
            <Track x:Name="PART_Track" Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}" Value="{TemplateBinding Value}" Orientation="Horizontal">
              <Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge" Focusable="False" MinWidth="0" MinHeight="0"><RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"><Border Height="3" CornerRadius="1.5" Background="{DynamicResource Fusion.Accent}" VerticalAlignment="Center"/></Border></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Command="Slider.IncreaseLarge" Focusable="False" MinWidth="0" MinHeight="0"><RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"><Border Height="3" CornerRadius="1.5" Background="{DynamicResource Fusion.Border}" VerticalAlignment="Center"/></Border></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb Width="18" Height="18"><Thumb.Template><ControlTemplate TargetType="Thumb"><Ellipse Fill="{DynamicResource Fusion.Accent}"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
            </Track>
            <Border x:Name="KeyboardFocus" BorderBrush="{DynamicResource Fusion.Accent}" BorderThickness="1" CornerRadius="4" IsHitTestVisible="False" Visibility="Collapsed"/>
          </Grid>
          <ControlTemplate.Triggers><Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="KeyboardFocus" Property="Visibility" Value="Visible"/></Trigger></ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    // Resolve always returns a normalized profile, including its rim.
    private LibraryRimSettings Rim=>EditingBorder.Rim!;
    private void AddRimControls()
    {
        bool Sea()=>!Rim.HideBorder && EditingBorder.Mode==LibraryRunningBorder.ThinStream;
        bool Dynamic()=>!Rim.HideBorder && EditingBorder.Mode>=LibraryRunningBorder.Flow&&EditingBorder.Mode<=LibraryRunningBorder.ThinStream;
        RimSlider("SeaAmplitude","外沿浪高 (px)",1,5,.25,()=>Rim.SeaAmplitude,x=>Rim with{SeaAmplitude=x},Sea,3.25);
        RimSlider("SeaFloor","最低水位 (px)",2.4,4,.2,()=>Rim.SeaFloor,x=>Rim with{SeaFloor=x},Sea,2.4);
        RimSlider("SeaCycle","海浪周期 (秒)",2,6,.25,()=>Rim.SeaCycle,x=>Rim with{SeaCycle=x},Sea,2);
        RimSlider("RimWidth","边框宽度 (px)",1.5,5,.1,()=>Rim.Width,x=>Rim with{Width=x},()=>!Rim.HideBorder&&EditingBorder.Mode!=LibraryRunningBorder.Off&&!Sea()&&EditingBorder.Mode<LibraryRunningBorder.SurfaceWave,2.7);
        RimSlider("RimCycle","动态周期 (秒)",1,8,.25,()=>Rim.Cycle(EditingBorder.Mode),x=>Rim.WithCycle(EditingBorder.Mode,x),()=>Dynamic()&&!Sea());
        RimSlider("RimStrength","动态强度 (%)",15,100,5,()=>Rim.Strength(EditingBorder.Mode)*100,x=>Rim.WithStrength(EditingBorder.Mode,x/100),()=>Dynamic()&&!Sea());
        var seaHelp=Label("内侧圆角边线固定，外沿形成连续的海浪起伏。最低水位保留整圈厚度。");seaHelp.FontSize=12;seaHelp.Margin=new(0,2,0,8);controls.Children.Add(seaHelp);
        updates.Add(()=>seaHelp.Visibility=Sea()?W.Visibility.Visible:W.Visibility.Collapsed);
        AddApprovedMaterialControls();
        more.SetResourceReference(C.Control.StyleProperty,"Fusion.DetailDisclosure");more.Content=advanced;Id(more,"MoreBorderAdjustments");controls.Children.Add(more);
        updates.Add(()=>{more.Header=UiLanguage.Text("更多调整");more.Visibility=advanced.Children.OfType<C.Grid>().Any(x=>x.Visibility==W.Visibility.Visible)?W.Visibility.Visible:W.Visibility.Collapsed;});
        Help(advanced,"各动态效果分别保存速度和强度；颜色与质感可独立选择。");
        var reset=Button("恢复当前效果",()=>
        {
            var defaults=new LibraryRimSettings();var s=Rim;
            if(EditingBorder.Mode==LibraryRunningBorder.SurfaceWave)s=s with{WaveWidth=defaults.WaveWidth,WaveOuterMoving=defaults.WaveOuterMoving,WaveHighlightMoving=defaults.WaveHighlightMoving,WaveOuterCycle=defaults.WaveOuterCycle,WaveHighlightCycle=defaults.WaveHighlightCycle,WaveAmplitude=defaults.WaveAmplitude,WaveHighlightAmplitude=defaults.WaveHighlightAmplitude,WaveHighlightWidth=defaults.WaveHighlightWidth};
            else if(EditingBorder.Mode==LibraryRunningBorder.Sunlight)s=s with{SunlightWidth=defaults.SunlightWidth,SunlightMoving=defaults.SunlightMoving,SunlightDirection=defaults.SunlightDirection,SunlightCycle=defaults.SunlightCycle,SunlightCount=defaults.SunlightCount,SunlightSpread=defaults.SunlightSpread,SunlightIntensity=defaults.SunlightIntensity,SunlightSoftness=defaults.SunlightSoftness,GlassEnabled=defaults.GlassEnabled,GlassStrength=defaults.GlassStrength};
            else if(Sea())s=s with{SeaAmplitude=defaults.SeaAmplitude,SeaFloor=defaults.SeaFloor,SeaCycle=defaults.SeaCycle};
            else s=s.WithCycle(EditingBorder.Mode,defaults.Cycle(EditingBorder.Mode)).WithStrength(EditingBorder.Mode,defaults.Strength(EditingBorder.Mode)) with{Width=defaults.Width};
            SetEditingRim(s);Changed();
        });Id(reset,"ResetRunningEffect");updates.Add(()=>reset.Visibility=EditingBorder.Mode==LibraryRunningBorder.Off||(Rim.HideBorder&&!EditingBorder.HasInteriorLight)?W.Visibility.Collapsed:W.Visibility.Visible);controls.Children.Add(reset);

    }
    private void RimSlider(string id,string label,double min,double max,double step,Func<double> read,Func<double,LibraryRimSettings> write,Func<bool> visible,double? defaultValue=null)
    {
        var row=new C.Grid{MinHeight=30,HorizontalAlignment=W.HorizontalAlignment.Stretch};
        row.ColumnDefinitions.Add(new(){Width=new(1,W.GridUnitType.Star),MaxWidth=210});
        row.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto,MinWidth=34});
        row.ColumnDefinitions.Add(new(){Width=W.GridLength.Auto});
        var slider=new C.Slider{Minimum=min,Maximum=max,TickFrequency=step,SmallChange=step,LargeChange=step*4,IsSnapToTickEnabled=true,Template=RimSliderTemplate,VerticalAlignment=W.VerticalAlignment.Center,Margin=new(0,0,8,0)};Id(slider,id);W.Automation.AutomationProperties.SetName(slider,UiLanguage.Text(label));
        var value=new C.TextBlock{VerticalAlignment=W.VerticalAlignment.Center,HorizontalAlignment=W.HorizontalAlignment.Left,Margin=new(0,0,4,0)};value.SetResourceReference(C.TextBlock.ForegroundProperty,"Fusion.Text");
        var reset=new C.Button{Content="↺",MinHeight=26,MinWidth=26,Padding=new(0),VerticalAlignment=W.VerticalAlignment.Center};Id(reset,"Reset"+id);
        reset.Click+=(_,_)=>{var d=new LibraryRimSettings();double v=defaultValue??(id=="RimCycle"?d.Cycle(EditingBorder.Mode):d.Strength(EditingBorder.Mode)*100);SetEditingRim(write(v));Changed();};
        row.Children.Add(slider);row.Children.Add(value);C.Grid.SetColumn(value,1);row.Children.Add(reset);C.Grid.SetColumn(reset,2);
        bool primary=id is "RimWidth" or "SeaAmplitude" or "WaveWidth" or "SunlightWidth" or "GlassStrength";
        var block=Row(primary?controls:advanced,label,row);
        updates.Add(()=>{block.Visibility=visible()?W.Visibility.Visible:W.Visibility.Collapsed;var current=read();slider.Value=current;value.Text=current.ToString("0.##",UiLanguage.DisplayCulture);reset.ToolTip=UiLanguage.Text("恢复默认");W.Automation.AutomationProperties.SetName(reset,UiLanguage.Text("恢复默认")+" "+UiLanguage.Text(label));W.Automation.AutomationProperties.SetName(slider,UiLanguage.Text(label));});
        slider.ValueChanged+=(_,_)=>{if(updating)return;SetEditingRim(write(slider.Value));value.Text=slider.Value.ToString("0.##",UiLanguage.DisplayCulture);RimChanged();};
        slider.PreviewMouseWheel+=(_,e)=>{WpfScrollRouting.RouteToParent(slider,e);e.Handled=true;};
    }
}
