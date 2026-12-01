using W=System.Windows;
using C=System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed partial class WpfAppearanceEditor168
{
    private void AddApprovedMaterialControls()
    {
        bool Wave()=>!Rim.HideBorder && EditingBorder.Mode==LibraryRunningBorder.SurfaceWave;
        bool Sun()=>EditingBorder.Mode==LibraryRunningBorder.Sunlight;
        void Toggle(string id,string text,Func<bool> read,Func<bool,LibraryRimSettings> write,Func<bool> visible)
        {
            var c=new C.CheckBox{Margin=new(0,5,0,7),MinHeight=24};Id(c,id);controls.Children.Add(c);
            updates.Add(()=>{c.Content=UiLanguage.Text(text);c.IsChecked=read();c.Visibility=visible()?W.Visibility.Visible:W.Visibility.Collapsed;});
            c.Click+=(_,_)=>{if(updating)return;SetEditingRim(write(c.IsChecked==true));Changed();};
        }
        void Select(string id,string text,string[] options,Func<int> read,Func<int,LibraryRimSettings> write)
        {
            var c=Choice(id,options,read,x=>SetEditingRim(write(x)));var row=Row(controls,text,c);
            updates.Add(()=>{row.Visibility=Sun()?W.Visibility.Visible:W.Visibility.Collapsed;});
        }
        RimSlider("WaveWidth","波纹边框宽度 (px)",2.4,7,.1,()=>Rim.WaveWidth,x=>Rim with{WaveWidth=x},Wave,7);
        Toggle("WaveOuterMoving","外沿海浪运动",()=>Rim.WaveOuterMoving,x=>Rim with{WaveOuterMoving=x},Wave);
        Toggle("WaveHighlightMoving","内部高光运动",()=>Rim.WaveHighlightMoving,x=>Rim with{WaveHighlightMoving=x},Wave);
        RimSlider("WaveOuterCycle","外沿海浪周期 (秒)",.8,20,.1,()=>Rim.WaveOuterCycle,x=>Rim with{WaveOuterCycle=x},Wave,4);
        RimSlider("WaveHighlightCycle","内部高光周期 (秒)",.8,20,.1,()=>Rim.WaveHighlightCycle,x=>Rim with{WaveHighlightCycle=x},Wave,3.6);
        RimSlider("WaveAmplitude","外沿浪高 (px)",0,5,.05,()=>Rim.WaveAmplitude,x=>Rim with{WaveAmplitude=x},Wave,3.25);
        RimSlider("WaveHighlightAmplitude","内部高光起伏",0,3,.05,()=>Rim.WaveHighlightAmplitude,x=>Rim with{WaveHighlightAmplitude=x},Wave,1.8);
        RimSlider("WaveHighlightWidth","内部宽反光面积",.8,2.4,.05,()=>Rim.WaveHighlightWidth,x=>Rim with{WaveHighlightWidth=x},Wave,1.6);
        RimSlider("SunlightWidth","阳光边框宽度 (px)",2.4,7,.1,()=>Rim.SunlightWidth,x=>Rim with{SunlightWidth=x},()=>Sun()&&!Rim.HideBorder,3.1);
        Toggle("SunlightMoving","阳光移动",()=>Rim.SunlightMoving,x=>Rim with{SunlightMoving=x},Sun);
        Select("SunlightDirection","照射方向",["左下 → 右上","右上 → 左下","左上 → 右下","右下 → 左上","左 → 右","右 → 左","上 → 下","下 → 上"],()=> (int)Rim.SunlightDirection,x=>Rim with{SunlightDirection=(LibrarySunDirection)x});
        Select("SunlightCount","光束数量",["1 束","2 束","3 束","4 束"],()=>Rim.SunlightCount-1,x=>Rim with{SunlightCount=x+1});
        RimSlider("SunlightCycle","照射周期 (秒)",.8,20,.1,()=>Rim.SunlightCycle,x=>Rim with{SunlightCycle=x},Sun,7.4);
        RimSlider("SunlightSpread","光束宽度 (%)",4,28,1,()=>Rim.SunlightSpread,x=>Rim with{SunlightSpread=x},Sun,12);
        RimSlider("SunlightIntensity","照射亮度",.2,3,.1,()=>Rim.SunlightIntensity,x=>Rim with{SunlightIntensity=x},Sun,1.8);
        RimSlider("SunlightSoftness","光束边缘柔和度",0,1,.05,()=>Rim.SunlightSoftness,x=>Rim with{SunlightSoftness=x},()=>Sun()&&!Rim.HideBorder,.7);
        Toggle("GlassEnabled","玻璃反光",()=>Rim.GlassEnabled,x=>Rim with{GlassEnabled=x},Sun);
        RimSlider("GlassStrength","玻璃反光强度 (%)",0,100,1,()=>Rim.GlassStrength,x=>Rim with{GlassStrength=x},()=>Sun()&&Rim.GlassEnabled,26);
    }
}
