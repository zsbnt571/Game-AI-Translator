using W=System.Windows;
using M=System.Windows.Media;
namespace ScreenshotTranslationUiTester;

internal static class ScreenActivityBadge
{
    internal static W.Rect Draw(M.DrawingContext dc,W.Point at,double available,double fontSize,bool empty=false)
    {
        if(available<24)return W.Rect.Empty;
        string caption=UiLanguage.Text(empty?"屏幕翻译中 · 暂未认出文字":"屏幕翻译中");
        var text=new M.FormattedText(caption,UiLanguage.DisplayCulture,W.FlowDirection.LeftToRight,
            new M.Typeface(new M.FontFamily("Segoe UI, Microsoft YaHei UI"),W.FontStyles.Normal,W.FontWeights.SemiBold,W.FontStretches.Normal),
            fontSize,M.Brushes.White,1);
        double scale=Math.Min(1,(available-20)/Math.Max(text.Width,1));
        double h=Math.Ceiling(fontSize*1.75);
        var box=new W.Rect(at.X,at.Y,Math.Ceiling(text.Width*scale)+20,h);
        dc.DrawRoundedRectangle(WpfDrawing.Brush(Color.FromArgb(13,65,72)),null,box,h*.32,h*.32);
        dc.DrawEllipse(WpfDrawing.Brush(Color.FromArgb(116,241,200)),null,new(at.X+8,at.Y+h/2),3,3);
        dc.PushTransform(new M.TranslateTransform(at.X+14,at.Y+(h-text.Height)/2));
        dc.PushTransform(new M.ScaleTransform(scale,1));
        dc.DrawText(text,new(0,0));dc.Pop();dc.Pop();
        return box;
    }
    internal static void Corner(M.DrawingContext dc,W.Size size,IReadOnlyList<W.Rect> occupied,bool empty)
    {
        if(size.Width<110||size.Height<45)return;
        var item=new M.DrawingGroup();
        W.Rect area;
        using(var layer=item.Open())area=Draw(layer,new(0,0),Math.Min(size.Width-20,440),14,empty);
        W.Rect best=W.Rect.Empty;double least=double.PositiveInfinity;
        foreach(double y in new[]{10d,size.Height-area.Height-10})
        foreach(double x in new[]{size.Width-area.Width-10,10d,(size.Width-area.Width)/2})
        {
            var test=new W.Rect(x,y,area.Width,area.Height);
            double overlap=0;
            foreach(var r in occupied){var hit=W.Rect.Intersect(r,test);if(!hit.IsEmpty)overlap+=hit.Width*hit.Height;}
            if(overlap<least){least=overlap;best=test;}
        }
        if(least>0)return;
        dc.PushTransform(new M.TranslateTransform(best.X,best.Y));dc.DrawDrawing(item);dc.Pop();
    }
}
