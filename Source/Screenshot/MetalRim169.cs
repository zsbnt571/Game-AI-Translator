using W=System.Windows;
using M=System.Windows.Media;

namespace ScreenshotTranslationUiTester;

// A continuous inset metal ring. Mutable reflection brushes are retained by WPF;
// animation changes their light field without redrawing the game library.
internal sealed class MetalRim169
{
    private readonly M.Geometry ring;
    private readonly M.RectangleGeometry outerContour,innerContour;
    private readonly M.LinearGradientBrush metal,reflection,crosslight;
    private readonly SeaWaterRim172? waterLine;
    private readonly LibraryRimSettings settings;
    private readonly M.Brush baseColor;
    private readonly LibraryRunningBorder mode;
    private readonly SurfaceWave178? surfaceWave;
    private readonly SunlightRim178? sunlight;
    internal void SetShadowVisible(bool visible)=>surfaceWave?.SetShadowVisible(visible);
    internal M.Geometry? MovingShadowCutout => waterLine?.ShadowCutout ?? surfaceWave?.ShadowCutout;
    internal MaterialClock178? Clock {get;}
    internal bool Animated=>mode switch {LibraryRunningBorder.SurfaceWave=>settings.WaveOuterMoving||(settings.WaveHighlightMoving&&settings.Material==LibraryRimMaterial.Metallic),LibraryRunningBorder.Sunlight=>settings.SunlightMoving,_=>mode>=LibraryRunningBorder.Flow};
    internal MetalRim169(W.Rect bounds,Color color,LibraryRunningBorder mode,LibraryRimSettings? preferences=null,MaterialClock178? clock=null,double scale=1,bool running=false,bool batch=false,double coverTop=0)
    {
        this.mode=mode;settings=LibraryRimSettings.Normalize(preferences);
        if(mode is LibraryRunningBorder.SurfaceWave or LibraryRunningBorder.Sunlight)
        {
            Clock=clock??new();Clock.Pause();
            if(mode==LibraryRunningBorder.SurfaceWave)surfaceWave=new(bounds,color,settings,scale);
            else sunlight=new(bounds,color,settings,running,batch,coverTop);
        }
        if(mode==LibraryRunningBorder.ThinStream)waterLine=new(bounds,color,settings);
        var outside=bounds;outside.Inflate(-.9,-.9);
        double inset=settings.InnerInset(mode);var inside=bounds;inside.Inflate(-inset,-inset);
        var geometry=new M.GeometryGroup{FillRule=M.FillRule.EvenOdd};
        outerContour=new(outside,11.1,11.1);
        innerContour=new(inside,Math.Max(0,12-inset),Math.Max(0,12-inset));
        geometry.Children.Add(outerContour);
        if(inside.Width>0&&inside.Height>0)geometry.Children.Add(innerContour);
        ring=geometry;
        metal=MetalBrush(color);
        baseColor=settings.Material==LibraryRimMaterial.Metallic?metal:new M.SolidColorBrush(M.Color.FromRgb(color.R,color.G,color.B));
        reflection=Reflection(color,.92);crosslight=Reflection(color,.56);
        Update(0);
    }
    internal static M.LinearGradientBrush MetalBrush(Color color)
    {
        var b=new M.LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,.86),ColorInterpolationMode=M.ColorInterpolationMode.SRgbLinearInterpolation};
        // Broad reflected surroundings plus a narrow warm highlight. The
        // selected pigment remains present even in the brightest reflection.
        foreach(var (offset,tone) in new(double,double)[]{(0,-.28),(.17,-.05),(.29,.18),(.335,.72),(.365,.24),(.44,-.30),(.61,-.04),(.755,.24),(.795,.64),(.835,.12),(1,-.24)})
            b.GradientStops.Add(new(Colors(color,tone),offset));
        return b;
    }
    internal static M.Geometry Bevel(W.Rect outside,W.Rect inside,double outerRadius,double innerRadius)
    {
        var shape=new M.GeometryGroup{FillRule=M.FillRule.EvenOdd};shape.Children.Add(new M.RectangleGeometry(outside,Math.Max(0,outerRadius),Math.Max(0,outerRadius)));
        shape.Children.Add(new M.RectangleGeometry(inside,Math.Max(0,innerRadius),Math.Max(0,innerRadius)));shape.Freeze();return shape;
    }
    internal static M.Brush BevelBrush(Color color,bool inner)
    {
        var b=new M.LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(.85,1)};
        foreach(var (offset,tone) in new(double,double)[]{(0,inner?.52:-.20),(.45,inner?.10:.40),(.55,inner?-.22:.20),(1,inner?-.34:-.28)})b.GradientStops.Add(new(Colors(color,tone),offset));
        b.Freeze();return b;
    }
    private static M.LinearGradientBrush Reflection(Color color,double opacity)
    {
        var pale=Colors(color,.30);var clear=M.Color.FromArgb(0,pale.R,pale.G,pale.B);
        return new(){StartPoint=new(0,0),EndPoint=new(1,1),Opacity=opacity,SpreadMethod=M.GradientSpreadMethod.Reflect,
            GradientStops=new(){new(clear,0),new(clear,.21),new(M.Color.FromArgb(80,pale.R,pale.G,pale.B),.36),new(pale,.43),new(clear,.56),new(clear,1)}};
    }
    private static M.Color Colors(Color c,double tone)
    {
        var mixed=Mix(c,tone>=0?Color.FromArgb(255,252,235):Color.Black,Math.Abs(tone));
        return M.Color.FromRgb(mixed.R,mixed.G,mixed.B);
    }
    private static Color Mix(Color a,Color b,double t)=>Color.FromArgb((int)Math.Round(a.R+(b.R-a.R)*t),(int)Math.Round(a.G+(b.G-a.G)*t),(int)Math.Round(a.B+(b.B-a.B)*t));
    internal void Draw(M.DrawingContext dc)
    {
        DrawBorder(dc);
        DrawGlass(dc);
    }
    internal void DrawGlass(M.DrawingContext dc)=>sunlight?.DrawGlass(dc);
    internal bool HasMovingEdge=>waterLine!=null || surfaceWave!=null;
    internal static void PlaceContour(M.RectangleGeometry geometry,W.Rect bounds,double radius)
    {
        if(geometry.Rect!=bounds)geometry.Rect=bounds;
        if(geometry.RadiusX!=radius)geometry.RadiusX=geometry.RadiusY=radius;
    }
    internal void SetFaceContours(W.Rect outer,double outerRadius,W.Rect inner,double innerRadius)
    {
        if(sunlight is not null)
        {
            sunlight.SetGlassArea(inner,innerRadius);
            sunlight.SetBorderArea(outer,outerRadius,inner,innerRadius);
        }
        else if(!HasMovingEdge)
        {
            PlaceContour(outerContour,outer,outerRadius);
            PlaceContour(innerContour,inner,innerRadius);
        }
    }
    internal void DrawBorder(M.DrawingContext dc)
    {
        if(surfaceWave is not null){surfaceWave.Draw(dc);return;}
        if(sunlight is not null){sunlight.DrawBorder(dc);return;}
        if(waterLine is not null){waterLine.Draw(dc);return;}
        dc.DrawGeometry(baseColor,null,ring);
        dc.DrawGeometry(reflection,null,ring);
        dc.DrawGeometry(crosslight,null,ring);
    }
    internal void Update(double seconds)
    {
        if(Clock is not null){if(seconds>0)Clock.Advance(seconds,mode,settings);surfaceWave?.Update(Clock);sunlight?.Update(Clock);return;}
        if(waterLine is not null){waterLine.Update(seconds);return;}
        double cycle=settings.Cycle(mode),t=(seconds%cycle)/cycle*Math.PI*2;
        double strength=settings.Strength(mode);
        baseColor.Opacity=1;reflection.Opacity=strength;crosslight.Opacity=0;
        switch(mode)
        {
            case LibraryRunningBorder.Water:
                // Two broad, crossing reflected waves sway and change spacing like a liquid surface.
                metal.StartPoint=new(-.15+.35*Math.Sin(t),-.12+.3*Math.Sin(t*2));
                metal.EndPoint=new(.88+.35*Math.Sin(t),.96+.3*Math.Cos(t));
                reflection.StartPoint=new(-.38+.6*Math.Sin(t),-.25+.4*Math.Cos(t));
                reflection.EndPoint=new(.55+.38*Math.Cos(t),.75+.4*Math.Sin(t));
                crosslight.StartPoint=new(1.2+.3*Math.Sin(t*2),-.4+.4*Math.Cos(t));
                crosslight.EndPoint=new(-.12+.4*Math.Cos(t),1.12+.35*Math.Sin(t*2));
                reflection.Opacity=strength*(.7+.3*Math.Sin(t));crosslight.Opacity=strength*(.5+.3*Math.Cos(t));break;
            case LibraryRunningBorder.Flow:
                reflection.StartPoint=new(.5+.8*Math.Cos(t),.5+.8*Math.Sin(t));reflection.EndPoint=new(.5-.8*Math.Cos(t),.5-.8*Math.Sin(t));break;
            case LibraryRunningBorder.Sweep:
                double x=1.1*Math.Sin(t);reflection.StartPoint=new(-.3+x,-.3);reflection.EndPoint=new(.65+x,1.2);break;
            case LibraryRunningBorder.Breathe:
                double breath=.5+.5*Math.Sin(t);baseColor.Opacity=1-.3*strength*(1-breath);
                reflection.Opacity=strength*breath;break;
            default:reflection.Opacity=settings.Material==LibraryRimMaterial.Metallic?.28:0;crosslight.Opacity=0;break;
        }
    }
}
