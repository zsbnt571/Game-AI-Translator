using W=System.Windows;
using M=System.Windows.Media;

namespace ScreenshotTranslationUiTester;

// Port of the accepted outer-sea-wave preview. The inner rounded rectangle is
// fixed; a single filled band rolls continuously around all four outer corners.
internal sealed class SeaWaterRim172
{
    internal const double InnerInset=9;
    private readonly int count;
    private readonly W.Rect track;
    private readonly double radius,width,height,arc,perimeter,waveCount,crest;
    private readonly LibraryRimSettings settings;
    private readonly W.Point[] basis,positions;
    private readonly W.Vector[] normals,basisDerivatives,normalDerivatives,tangents;
    // One batched path update instead of thousands of dependency-property
    // notifications propagating through the retained WPF drawing each frame.
    private readonly M.StreamGeometry ring=new(){FillRule=M.FillRule.EvenOdd};
    private readonly M.Brush material;
    internal SeaWaterRim172(W.Rect bounds,Color color,LibraryRimSettings? preferences=null)
    {
        settings=LibraryRimSettings.Normalize(preferences);
        track=bounds;track.Inflate(-InnerInset,-InnerInset);
        radius=Math.Min(12,Math.Min(track.Width,track.Height)/2);
        width=Math.Max(0,track.Width-2*radius);height=Math.Max(0,track.Height-2*radius);arc=Math.PI*radius/2;
        perimeter=2*(width+height)+4*arc;waveCount=2*Math.Max(3,Math.Round(perimeter/330));
        crest=Math.Max(settings.SeaFloor+.5,1.6+settings.SeaAmplitude*.8904676515);
        count=Math.Clamp((int)Math.Ceiling(perimeter/4),96,640);
        basis=new W.Point[count];positions=new W.Point[count];normals=new W.Vector[count];
        basisDerivatives=new W.Vector[count];normalDerivatives=new W.Vector[count];tangents=new W.Vector[count];
        for(int i=0;i<count;i++)
        {
            double s=i*perimeter/count;(basis[i],normals[i])=At(s);
            var a=At(s-.01);var b=At(s+.01);
            basisDerivatives[i]=(b.Item1-a.Item1)/.02;normalDerivatives[i]=(b.Item2-a.Item2)/.02;
        }
        material=settings.Material==LibraryRimMaterial.Metallic?MetalRim169.MetalBrush(color):WpfDrawing.Brush(color);

        Update(0);
    }
    private (W.Point,W.Vector) At(double distance) => At(track,radius,distance);
    internal static (W.Point,W.Vector) At(W.Rect track, double radius, double distance)
    {
        double width=Math.Max(0,track.Width-2*radius),height=Math.Max(0,track.Height-2*radius);
        double arc=Math.PI*radius/2,perimeter=2*(width+height)+4*arc;
        distance=(distance%perimeter+perimeter)%perimeter;
        for(int part=0;part<8;part++)
        {
            double length=part%2==1?arc:part is 0 or 4?width:height;
            if(distance>length&&part<7){distance-=length;continue;}
            if(part%2==1)
            {
                double angle=-Math.PI/2+(part-1)/2*Math.PI/2+distance/Math.Max(radius,.01);
                var center=part switch{1=>new W.Point(track.Right-radius,track.Top+radius),3=>new(track.Right-radius,track.Bottom-radius),5=>new(track.Left+radius,track.Bottom-radius),_=>new(track.Left+radius,track.Top+radius)};
                var normal=new W.Vector(Math.Cos(angle),Math.Sin(angle));return(center+normal*radius,normal);
            }
            return part switch {0=>(new(track.Left+radius+distance,track.Top),new(0,-1)),
                2=>(new(track.Right,track.Top+radius+distance),new(1,0)),
                4=>(new(track.Right-radius-distance,track.Bottom),new(0,1)),
                _=>(new(track.Left,track.Bottom-radius-distance),new(-1,0))};
        }
        return(track.TopLeft,new(0,-1));
    }
    internal void Draw(M.DrawingContext dc)
    {
        dc.DrawGeometry(material,null,ring);
    }
    internal void Update(double seconds)
    {
        double phase=(seconds%settings.SeaCycle)/settings.SeaCycle*Math.PI*2,step=perimeter/count;
        const double min=.0265461928,max=.8904676515;
        double gain=(crest-settings.SeaFloor)/(max-min),frequency=Math.PI*2*waveCount/perimeter;
        for(int i=0;i<count;i++)
        {
            double theta=i*step*frequency-phase;
            double sea=(Math.Sin(theta)+.28*Math.Sin(2*theta+.55)+1.28)/2.56;
            double depth=settings.SeaFloor+gain*Math.Clamp(sea-min,0,max-min);
            double derivative=gain*(Math.Cos(theta)+.56*Math.Cos(2*theta+.55))/2.56*frequency;
            positions[i]=basis[i]+normals[i]*depth;
            tangents[i]=basisDerivatives[i]+normalDerivatives[i]*depth+normals[i]*derivative;
        }
        using(var path=ring.Open())
        {
            WriteContour(path,step,0);
            // Half-pixel overlap under the content clip prevents antialiasing cracks.
            var inside=track;inside.Inflate(-.5,-.5);RoundedHole(path,inside,Math.Max(0,radius-.5));
        }
        if(material is M.LinearGradientBrush metal)
        {
            // A diagonal light field keeps reflections on both horizontal and
            // vertical faces. It drifts rather than turning a side completely flat.
            double x=.18*Math.Sin(phase),y=.13*Math.Cos(phase);
            metal.StartPoint=new(-.12+x,-.18+y);metal.EndPoint=new(1.02+x,1.12+y);
        }
    }
    // The source hole is harmless for an exterior-only shadow: its texture is
    // already transparent inside the fixed inner contour.
    internal M.Geometry ShadowCutout => ring;

    private void WriteContour(M.StreamGeometryContext path,double step,double inset)
    {
        path.BeginFigure(positions[0]-normals[0]*inset,true,true);
        for(int i=0;i<count;i++)
        {
            int next=(i+1)%count;var a=positions[i]-normals[i]*inset;var b=positions[next]-normals[next]*inset;
            path.BezierTo(a+(tangents[i]-normalDerivatives[i]*inset)*(step/3),b-(tangents[next]-normalDerivatives[next]*inset)*(step/3),b,false,true);
        }
    }
    private static void RoundedHole(M.StreamGeometryContext path,W.Rect r,double radius)
    {
        var size=new W.Size(radius,radius);
        path.BeginFigure(new(r.Left+radius,r.Top),true,true);
        path.LineTo(new(r.Right-radius,r.Top),false,true);path.ArcTo(new(r.Right,r.Top+radius),size,0,false,M.SweepDirection.Clockwise,false,true);
        path.LineTo(new(r.Right,r.Bottom-radius),false,true);path.ArcTo(new(r.Right-radius,r.Bottom),size,0,false,M.SweepDirection.Clockwise,false,true);
        path.LineTo(new(r.Left+radius,r.Bottom),false,true);path.ArcTo(new(r.Left,r.Bottom-radius),size,0,false,M.SweepDirection.Clockwise,false,true);
        path.LineTo(new(r.Left,r.Top+radius),false,true);path.ArcTo(new(r.Left+radius,r.Top),size,0,false,M.SweepDirection.Clockwise,false,true);
    }
}
