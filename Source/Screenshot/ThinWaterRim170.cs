using W=System.Windows;
using M=System.Windows.Media;

namespace ScreenshotTranslationUiTester;

// Fixed inner metal frame and attached liquid outer edge. Both are filled,
// without a gap, transparent breaks or a second ordinary card outline.
internal sealed class ThinWaterRim170
{
    internal const double InnerInset=5.4;
    private const double FixedOuterInset=3.2;
    private readonly int count;
    private readonly W.Rect track;
    private readonly double radius,width,height,arc,perimeter,waveCount;
    private readonly W.Point[] basis;
    private readonly W.Vector[] normals;
    private readonly M.BezierSegment[] segments;
    private readonly M.PathFigure figure=new(){IsClosed=true,IsFilled=true};
    private readonly M.Geometry liquidRing,fixedRing;
    private readonly M.LinearGradientBrush metal,light,fixedMetal;
    internal ThinWaterRim170(W.Rect bounds,Color color)
    {
        track=bounds;track.Inflate(-FixedOuterInset,-FixedOuterInset);
        radius=Math.Min(12-FixedOuterInset,Math.Min(track.Width,track.Height)/2);
        width=Math.Max(0,track.Width-2*radius);height=Math.Max(0,track.Height-2*radius);arc=Math.PI*radius/2;
        perimeter=2*(width+height)+4*arc;waveCount=Math.Clamp(Math.Round(perimeter/180),3,10);
        count=Math.Clamp((int)Math.Ceiling(perimeter/7),64,320);
        basis=new W.Point[count];normals=new W.Vector[count];segments=new M.BezierSegment[count];
        for(int i=0;i<count;i++)
        {
            (basis[i],normals[i])=At(i*perimeter/count);
            segments[i]=new(){IsStroked=false};figure.Segments.Add(segments[i]);
        }
        var outside=new M.PathGeometry();outside.Figures.Add(figure);
        var inside=bounds;inside.Inflate(-InnerInset,-InnerInset);
        var innerGeometry=new M.RectangleGeometry(inside,12-InnerInset,12-InnerInset);innerGeometry.Freeze();
        var fluid=new M.GeometryGroup{FillRule=M.FillRule.EvenOdd};fluid.Children.Add(outside);fluid.Children.Add(innerGeometry);liquidRing=fluid;
        var stable=new M.GeometryGroup{FillRule=M.FillRule.EvenOdd};stable.Children.Add(new M.RectangleGeometry(track,radius,radius));stable.Children.Add(innerGeometry);stable.Freeze();fixedRing=stable;
        metal=MetalRim169.MetalBrush(color);fixedMetal=MetalRim169.MetalBrush(color);fixedMetal.Freeze();
        var pale=M.Color.FromRgb((byte)(color.R+(255-color.R)*.30),(byte)(color.G+(252-color.G)*.30),(byte)(color.B+(235-color.B)*.30));
        var clear=M.Color.FromArgb(0,pale.R,pale.G,pale.B);
        light=new(){StartPoint=new(0,0),EndPoint=new(1,1),SpreadMethod=M.GradientSpreadMethod.Reflect,
            GradientStops=new(){new(clear,0),new(clear,.22),new(pale,.43),new(clear,.64),new(clear,1)}};
        Update(0);
    }
    private (W.Point,W.Vector) At(double distance)
    {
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
            return part switch
            {
                0=>(new(track.Left+radius+distance,track.Top),new(0,-1)),
                2=>(new(track.Right,track.Top+radius+distance),new(1,0)),
                4=>(new(track.Right-radius-distance,track.Bottom),new(0,1)),
                _=>(new(track.Left,track.Bottom-radius-distance),new(-1,0))
            };
        }
        return(track.TopLeft,new(0,-1));
    }
    private double Wave(double distance,double phase)
    {
        double u=distance/perimeter*Math.PI*2;
        return 1.35+.95*Math.Sin(u*waveCount-phase*2)+.25*Math.Sin(u*(waveCount+1)+phase);
    }
    private W.Point Position(double distance,double phase)
    {var (p,n)=At(distance);return p+n*Wave(distance,phase);}
    private W.Vector Tangent(double distance,double phase)=> (Position(distance+.05,phase)-Position(distance-.05,phase))/.1;
    internal void Draw(M.DrawingContext dc)
    {
        dc.DrawGeometry(metal,null,liquidRing);dc.DrawGeometry(light,null,liquidRing);
        // Stable inner frame is painted last and never changes shape or color.
        dc.DrawGeometry(fixedMetal,null,fixedRing);
    }
    internal void Update(double seconds)
    {
        double phase=(seconds%6.4)/6.4*Math.PI*2,step=perimeter/count;
        figure.StartPoint=basis[0]+normals[0]*Wave(0,phase);
        for(int i=0;i<count;i++)
        {
            double from=i*step,to=(i+1)*step;int next=(i+1)%count;
            var a=basis[i]+normals[i]*Wave(from,phase);var b=basis[next]+normals[next]*Wave(to,phase);
            segments[i].Point1=a+Tangent(from,phase)*(step/3);
            segments[i].Point2=b-Tangent(to,phase)*(step/3);segments[i].Point3=b;
        }
        metal.StartPoint=new(-.2+.28*Math.Sin(phase),-.1+.22*Math.Cos(phase));
        metal.EndPoint=new(.95+.2*Math.Cos(phase),.95+.24*Math.Sin(phase));
        light.StartPoint=new(.5-.85*Math.Cos(phase),.5-.85*Math.Sin(phase));
        light.EndPoint=new(.5+.85*Math.Cos(phase),.5+.85*Math.Sin(phase));
    }
}
