using W=System.Windows;
using M=System.Windows.Media;
using B=System.Windows.Media.Imaging;

namespace ScreenshotTranslationUiTester;

// Unwrapped clocks are retained across profile edits and layout rebuilds.
// Changing a period changes future increments, never the current position.
internal sealed class MaterialClock178
{
    internal double Outer,Highlight=142.55034261528962,Sunlight=.102649633870925;
    private double? last;
    internal void Pause()=>last=null;
    internal void Advance(double seconds,LibraryRunningBorder mode,LibraryRimSettings s)
    {
        double elapsed=last is {} previous?Math.Max(0,seconds-previous):0;last=seconds;
        if(mode==LibraryRunningBorder.SurfaceWave)
        {if(s.WaveOuterMoving)Outer+=elapsed*Math.Tau/s.WaveOuterCycle;if(s.WaveHighlightMoving)Highlight+=elapsed*Math.Tau/s.WaveHighlightCycle;}
        else if(s.SunlightMoving)Sunlight+=elapsed/s.SunlightCycle;
    }
}

// Exact v13 height derivatives and fixed area-light groups. A small cached
// light-environment table removes exponentials from the per-pixel frame loop.
// It stores RGB only: silhouette, alpha and the two phases stay independent.
internal sealed class WaveEnvironment178
{
    internal const int Side=192;
    private static readonly Dictionary<(int,double),WaveEnvironment178> Cache=[];
    private readonly uint[] pixels=new uint[Side*Side];
    internal static WaveEnvironment178 Get(Color color,double width)
    {
        var key=(color.ToArgb(),width);
        if(Cache.TryGetValue(key,out var found))return found;
        if(Cache.Count>=16)Cache.Clear();
        var created=new WaveEnvironment178(color,width);Cache[key]=created;return created;
    }
    private WaveEnvironment178(Color color,double width)
    {for(int y=0;y<Side;y++)for(int x=0;x<Side;x++)pixels[y*Side+x]=Evaluate(color,width,x*2f/(Side-1)-1,y*2f/(Side-1)-1);}
    private static readonly (float Weight,float X,float Y,float Sx,float Sy)[] Panels=[
        (.24f,-.50f,.06f,.26f,.62f),(.21f,.06f,-.49f,.62f,.25f),(.27f,.49f,-.04f,.25f,.61f),(.20f,-.05f,.51f,.61f,.26f),
        (.46f,-.47f,.045f,.15f,.48f),(.35f,.045f,-.46f,.49f,.14f),(.47f,.46f,-.025f,.15f,.47f),(.39f,-.035f,.48f,.48f,.15f),
        (.11f,-.66f,.07f,.30f,.64f),(.10f,.07f,-.64f,.64f,.29f),(.13f,.64f,-.05f,.31f,.63f),(.10f,-.06f,.66f,.62f,.30f)];
    private static float Smooth(float x){x=Math.Clamp(x,0,1);return x*x*(3-2*x);}
    internal static uint Evaluate(Color selected,double highlightWidth,float rx,float ry)
    {
        float rough=MathF.Sqrt((float)highlightWidth/1.6f),wide=0,narrow=0,shoulder=0,baseWide=0;
        for(int j=0;j<Panels.Length;j++)
        {
            var p=Panels[j];float x=(rx-p.X)/(p.Sx*rough),y=(ry-p.Y)/(p.Sy*rough);
            float energy=p.Weight*MathF.Exp(-x*x-y*y);
            if(j<4)
            {
                baseWide+=energy;float length=MathF.Sqrt(p.X*p.X+p.Y*p.Y),ax=p.X/length,ay=p.Y/length;
                float along=x*ax+y*ay,across=-x*ay+y*ax,falloff=1.30f-.48f*Smooth((along+.35f)/.70f);
                wide+=p.Weight*MathF.Exp(-across*across-along*along/(falloff*falloff));
            }
            else if(j<8)narrow+=energy;else shoulder+=energy;
        }
        float response=1-MathF.Exp(-3.15f*(.012f+baseWide+narrow+shoulder));
        float face=.92f*MathF.Pow(1-MathF.Exp(-13*MathF.Max(wide-.12f,0)),2.2f);
        float peak=.85f*MathF.Pow(1-MathF.Exp(-5*narrow),3.6f);
        float value=Math.Max(selected.R,Math.Max(selected.G,selected.B))/255f,low=Math.Min(selected.R,Math.Min(selected.G,selected.B))/255f;
        float chroma=Smooth((value-low-.02f)/.10f);
        uint Channel(byte channel)
        {
            float body=channel/255f*.96f,hue=channel/255f/Math.Max(value,.0001f);
            float tint=1+(hue-1)*.72f*chroma,pale=1+(hue-1)*.16f*chroma,hot=1+(hue-1)*.055f*chroma;
            float c=body+(tint-body)*response;c+=(pale-c)*face;c+=(hot-c)*peak;
            return (uint)Math.Clamp((int)MathF.Round(c*255),0,255);
        }
        return Channel(selected.B)|(Channel(selected.G)<<8)|(Channel(selected.R)<<16);
    }
    internal uint Sample(float x,float y)
    {
        float px=Math.Clamp((x+1)*.5f*(Side-1),0,Side-1),py=Math.Clamp((y+1)*.5f*(Side-1),0,Side-1);
        int ix=Math.Min((int)px,Side-2),iy=Math.Min((int)py,Side-2);float fx=px-ix,fy=py-iy;
        uint a=pixels[iy*Side+ix],b=pixels[iy*Side+ix+1],c=pixels[(iy+1)*Side+ix],d=pixels[(iy+1)*Side+ix+1];
        uint Mix(int shift)
        {float aa=(a>>shift)&255,bb=(b>>shift)&255,cc=(c>>shift)&255,dd=(d>>shift)&255;return (uint)(aa+(bb-aa)*fx+(cc+(dd-cc)*fx-aa-(bb-aa)*fx)*fy+.5f);}
        return Mix(0)|(Mix(8)<<8)|(Mix(16)<<16);
    }
}

// Four narrow bitmap strips cover only the rim. Cached sample coordinates and
// sin/cos addition identities avoid rebuilding geometry or repainting covers.
// This path also works when WPF falls back to software rendering.
internal sealed class SurfaceWave178
{
    private sealed class Strip
    {
        internal required B.WriteableBitmap Bitmap;internal required W.Rect Box;
        internal required uint[] Pixels;internal required Sample[] Samples;
    }
    private readonly record struct Sample(int Index,float Distance,float Nx,float Ny,float BaseRadial,float BaseAlong,
        float C1,float S1,float C2,float S2,float Co,float So,float Co2,float So2,float Inner);
    private readonly Strip[] strips;
    private readonly LibraryRimSettings settings;
    private readonly WaveEnvironment178? environment;
    private readonly uint plain;
    private readonly float aa,rate,crest;
    private readonly W.Rect track;
    private readonly double radius,perimeter;
    private float lastOuterPhase,shadowPhase=float.NaN;
    private M.StreamGeometry? shadowContour;
    private readonly record struct ShadowSample(W.Point Base,W.Vector Normal,float S1,float C1,float S2,float C2);
    private ShadowSample[] shadowSamples=[];
    private bool shadowVisible;
    internal M.Geometry ShadowCutout
    {
        get
        {
            if(shadowContour!=null)return shadowContour;
            shadowContour=new();
            // A two-DIP step keeps the chord error of the rounded corners below 0.05 DIP.
            int count=Math.Max(16,(int)Math.Ceiling(perimeter/2));
            shadowSamples=new ShadowSample[count];
            for(int i=0;i<count;i++)
            {
                double distance=i*perimeter/count;
                var (basis,normal)=SeaWaterRim172.At(track,radius,distance);
                double theta=distance*rate;
                shadowSamples[i]=new(basis,normal,(float)Math.Sin(theta),(float)Math.Cos(theta),
                    (float)Math.Sin(2*theta+.55),(float)Math.Cos(2*theta+.55));
            }
            UpdateShadowContour(lastOuterPhase);
            return shadowContour;
        }
    }

    private float Depth(float sea) => (2.4f+(crest-2.4f)*Math.Clamp((sea-.0265461928f)/.8639214587f,0,1))*(float)settings.WaveWidth/3.6f;

    internal void SetShadowVisible(bool visible)
    {
        if(visible==shadowVisible)return;
        shadowVisible=visible;
        if(visible)UpdateShadowContour(lastOuterPhase);
    }

    private void UpdateShadowContour(float phase)
    {
        lastOuterPhase=phase;
        if(shadowContour==null || phase==shadowPhase || !shadowVisible && !float.IsNaN(shadowPhase))return;
        shadowPhase=phase;
        float c=MathF.Cos(phase),s=MathF.Sin(phase),c2=MathF.Cos(2*phase),s2=MathF.Sin(2*phase);
        using var path=shadowContour.Open();
        for(int i=0;i<shadowSamples.Length;i++)
        {
            var sample=shadowSamples[i];
            float sea=(sample.S1*c-sample.C1*s+.28f*(sample.S2*c2-sample.C2*s2)+1.28f)/2.56f;
            var point=sample.Base+sample.Normal*Depth(sea);
            if(i==0)path.BeginFigure(point,true,true);else path.LineTo(point,false,true);
        }
    }
    internal SurfaceWave178(W.Rect bounds,Color color,LibraryRimSettings s,double scale)
    {
        settings=s;scale=Math.Clamp(scale,1,4);aa=(float)(1/scale);
        environment=s.Material==LibraryRimMaterial.Metallic?WaveEnvironment178.Get(color,s.WaveHighlightWidth):null;
        plain=(uint)(color.B|(color.G<<8)|(color.R<<16));
        double inset=s.InnerInset(LibraryRunningBorder.SurfaceWave),w=Math.Max(1,bounds.Width-2*inset),h=Math.Max(1,bounds.Height-2*inset),r=Math.Min(12,Math.Min(w,h)/2);
        track=new(bounds.X+inset,bounds.Y+inset,w,h);radius=r;
        perimeter=2*(w+h-4*r)+2*Math.PI*r;int waves=2*Math.Max(3,(int)Math.Round(perimeter/330));rate=(float)(Math.Tau*waves/perimeter);
        crest=(float)Math.Max(2.9,1.6+s.WaveAmplitude*.8904676515);
        int pw=Math.Max(1,(int)Math.Ceiling(bounds.Width*scale)),ph=Math.Max(1,(int)Math.Ceiling(bounds.Height*scale));
        int band=Math.Min(Math.Min(pw,ph)/2,(int)Math.Ceiling((inset+r+2)*scale));
        var boxes=new[]{new W.Int32Rect(0,0,pw,band),new(0,ph-band,pw,band),new(0,band,band,ph-2*band),new(pw-band,band,band,ph-2*band)};
        var result=new List<Strip>();
        foreach(var box in boxes.Where(x=>x.Width>0&&x.Height>0))
        {
            var samples=new List<Sample>();
            for(int y=0;y<box.Height;y++)for(int x=0;x<box.Width;x++)
            {
                double px=(box.X+x+.5)/scale-inset,py=(box.Y+y+.5)/scale-inset;
                var p=Nearest(px,py,w,h,r);
                if(p.Distance< -aa||p.Distance>inset+aa)continue;
                float t=(float)(p.Distance/s.WaveWidth),cx=t-.5f,slow=(float)(2*Math.Tau*p.S+.35),theta=(float)(p.S*Math.Tau*waves);
                float cross=1.4f*cx+.3f*MathF.Sin(slow),cosSlow=MathF.Cos(slow);
                samples.Add(new(y*box.Width+x,(float)p.Distance,(float)p.Nx,(float)p.Ny,
                    .025f+.030f*MathF.Sin(slow)+.028f*MathF.Cos(cross),
                    (float)(s.WaveWidth*2*Math.Tau/perimeter)*(.030f*cx*cosSlow+.006f*MathF.Cos(cross)*cosSlow),
                    MathF.Cos(theta+1.25f*cx),MathF.Sin(theta+1.25f*cx),MathF.Cos(2*theta-.65f*cx+.55f),MathF.Sin(2*theta-.65f*cx+.55f),
                    MathF.Cos(theta),MathF.Sin(theta),MathF.Cos(2*theta+.55f),MathF.Sin(2*theta+.55f),Smooth(((float)p.Distance+aa)/aa)));
            }
            result.Add(new(){Bitmap=new(box.Width,box.Height,96*scale,96*scale,M.PixelFormats.Pbgra32,null),Box=new(bounds.X+box.X/scale,bounds.Y+box.Y/scale,box.Width/scale,box.Height/scale),Pixels=new uint[box.Width*box.Height],Samples=samples.ToArray()});
        }
        strips=result.ToArray();
    }
    private static float Smooth(float x){x=Math.Clamp(x,0,1);return x*x*(3-2*x);}
    internal static (double Distance,double S,double Nx,double Ny) Nearest(double x,double y,double w,double h,double r)
    {
        double cx=Math.Clamp(x,r,w-r),cy=Math.Clamp(y,r,h-r),dx=x-cx,dy=y-cy,d=Math.Sqrt(dx*dx+dy*dy),nx=dx/Math.Max(d,.0001),ny=dy/Math.Max(d,.0001);
        double horizontal=w-2*r,vertical=h-2*r,arc=Math.PI*r/2,along;
        if(y<r)along=x<r?2*horizontal+2*vertical+3*arc+(Math.Atan2(ny,nx)+Math.PI)*r:x>w-r?horizontal+(Math.Atan2(ny,nx)+Math.PI/2)*r:x-r;
        else if(y>h-r)along=x<r?2*horizontal+vertical+2*arc+(Math.Atan2(ny,nx)-Math.PI/2)*r:x>w-r?horizontal+vertical+arc+Math.Atan2(ny,nx)*r:horizontal+vertical+2*arc+w-r-x;
        else along=x>w-r?horizontal+arc+y-r:2*horizontal+vertical+3*arc+h-r-y;
        double length=2*(horizontal+vertical)+4*arc;return(d-r,((along%length)+length)%length/length,nx,ny);
    }
    internal void Draw(M.DrawingContext dc){foreach(var strip in strips)dc.DrawImage(strip.Bitmap,strip.Box);}
    internal void Update(MaterialClock178 clock)
    {
        float outer=(float)(clock.Outer%Math.Tau),phase=(float)(clock.Highlight%Math.Tau);
        float co=MathF.Cos(outer),so=MathF.Sin(outer),co2=MathF.Cos(2*outer),so2=MathF.Sin(2*outer);
        float c=MathF.Cos(phase),s=MathF.Sin(phase),c2=MathF.Cos(2*phase),s2=MathF.Sin(2*phase);
        UpdateShadowContour(outer);
        float width=(float)settings.WaveWidth,ripple=(float)settings.WaveHighlightAmplitude;
        foreach(var strip in strips)
        {
            foreach(var p in strip.Samples)
            {
                float sea=(p.So*co-p.Co*so+.28f*(p.So2*co2-p.Co2*so2)+1.28f)/2.56f;
                float depth=Depth(sea);
                float alpha=p.Inner*(1-Smooth((p.Distance-depth+.5f*aa)/aa));
                if(alpha<=0){strip.Pixels[p.Index]=0;continue;}
                uint rgb=plain;
                if(environment is not null)
                {
                    float first=p.C1*c+p.S1*s,second=p.C2*c2+p.S2*s2;
                    float radial=p.BaseRadial+ripple/width*(.70f*first-.02925f*second),along=p.BaseAlong+ripple*rate*(.56f*first+.09f*second);
                    float nx=-p.Nx*radial+p.Ny*along,ny=-p.Ny*radial-p.Nx*along,gain=2/(1+nx*nx+ny*ny);
                    rgb=environment.Sample(nx*gain,ny*gain);
                }
                uint a=(uint)(alpha*255+.5f),b=(uint)((rgb&255)*alpha+.5f),g=(uint)(((rgb>>8)&255)*alpha+.5f),rr=(uint)(((rgb>>16)&255)*alpha+.5f);
                strip.Pixels[p.Index]=b|(g<<8)|(rr<<16)|(a<<24);
            }
            strip.Bitmap.WritePixels(new(0,0,strip.Bitmap.PixelWidth,strip.Bitmap.PixelHeight),strip.Pixels,strip.Bitmap.PixelWidth*4,0);
        }
    }
}

internal sealed class SunlightRim178
{
    private readonly record struct GradientKey(int Color, LibrarySunDirection Direction, int Count,
        double Spread, double Intensity, double Softness, bool Glass, double Strength);
    private sealed record Gradients(M.GradientStopCollection Rim, M.GradientStopCollection Glass);

    // The palette is independent of a card's bounds, animation phase, and DPI.
    // Each card retains its own brush coordinates and motion.
    [ThreadStatic] private static Dictionary<GradientKey, Gradients>? palettes;
    private static Gradients Colors(Color color, LibraryRimSettings settings)
    {
        var key = new GradientKey(color.ToArgb(), settings.SunlightDirection, settings.SunlightCount,
            settings.SunlightSpread, settings.SunlightIntensity, settings.SunlightSoftness,
            settings.GlassEnabled, settings.GlassStrength);
        var cache = palettes ??= new();
        if (cache.TryGetValue(key, out var existing)) return existing;
        var rim = new M.GradientStopCollection(257);
        var glass = new M.GradientStopCollection(257);
        for (int i = 0; i <= 256; i++)
        {
            double offset = i / 256d;
            var sample = Sample(offset, color, settings);
            rim.Add(new(sample.Rim, offset));
            glass.Add(new(sample.Glass, offset));
        }
        rim.Freeze();
        glass.Freeze();
        if (cache.Count == 16) cache.Remove(cache.Keys.First());
        return cache[key] = new(rim, glass);
    }
    private readonly M.Geometry? ring;
    private readonly M.RectangleGeometry? rimOutside,rimInside;
    private readonly M.Geometry glass;
    private readonly M.RectangleGeometry glassArea;
    private readonly M.LinearGradientBrush rimBrush,glassBrush;
    private readonly M.TranslateTransform motion=new();
    private readonly double dx,dy,extent;
    internal SunlightRim178(W.Rect bounds,Color color,LibraryRimSettings s,bool running,bool batch,double coverTop)
    {
        var inside=bounds;inside.Inflate(-s.InnerInset(LibraryRunningBorder.Sunlight),-s.InnerInset(LibraryRunningBorder.Sunlight));
        if (!s.HideBorder)
        {
            var outside=inside;outside.Inflate(s.SunlightWidth,s.SunlightWidth);
            var underlap=inside;underlap.Inflate(-1,-1);
            rimOutside=new(outside,12+s.SunlightWidth,12+s.SunlightWidth);
            rimInside=new(underlap,11,11);
            ring=new M.GeometryGroup{FillRule=M.FillRule.EvenOdd,Children={rimOutside,rimInside}};
        }
        glassArea=new M.RectangleGeometry(inside,12,12);
        M.Geometry glassShape=glassArea;
        if(running)glassShape=new M.CombinedGeometry(M.GeometryCombineMode.Exclude,glassShape,new M.EllipseGeometry(new(bounds.Left+24+(batch?30:0),bounds.Top+coverTop+24),6.2,6.2));
        if(batch)glassShape=new M.CombinedGeometry(M.GeometryCombineMode.Exclude,glassShape,new M.RectangleGeometry(new(bounds.Left+10,bounds.Top+10,24,24),5,5));
        glass=glassShape;
        (dx,dy)=Direction(s.SunlightDirection);double w=inside.Width,h=inside.Height;
        double low=Math.Min(dx,0)*w+Math.Min(dy,0)*h,high=Math.Max(dx,0)*w+Math.Max(dy,0)*h,center=w/2*dx+h/2*dy;extent=high-low;
        W.Point start=new(inside.Left+w/2+(low-center)*dx,inside.Top+h/2+(low-center)*dy),end=new(inside.Left+w/2+(high-center)*dx,inside.Top+h/2+(high-center)*dy);
        rimBrush=new(){StartPoint=start,EndPoint=end,MappingMode=M.BrushMappingMode.Absolute,SpreadMethod=M.GradientSpreadMethod.Repeat,Transform=motion};
        glassBrush=new(){StartPoint=start,EndPoint=end,MappingMode=M.BrushMappingMode.Absolute,SpreadMethod=M.GradientSpreadMethod.Repeat,Transform=motion};
        var gradients = Colors(color, s);
        rimBrush.GradientStops = gradients.Rim;
        glassBrush.GradientStops = gradients.Glass;
    }
    internal static (double X,double Y) Direction(LibrarySunDirection d)=>d switch{
        LibrarySunDirection.NorthEast=>(Math.Sqrt(.5),-Math.Sqrt(.5)),LibrarySunDirection.SouthWest=>(-Math.Sqrt(.5),Math.Sqrt(.5)),
        LibrarySunDirection.SouthEast=>(Math.Sqrt(.5),Math.Sqrt(.5)),LibrarySunDirection.NorthWest=>(-Math.Sqrt(.5),-Math.Sqrt(.5)),
        LibrarySunDirection.East=>(1,0),LibrarySunDirection.West=>(-1,0),LibrarySunDirection.South=>(0,1),_=>(0,-1)};
    internal static (M.Color Rim,M.Color Glass) Sample(double q,Color color,LibraryRimSettings s)
    {
        double spread=s.SunlightSpread/100/Math.Sqrt(s.SunlightCount),energy=0,glassEnergy=0;var dir=Direction(s.SunlightDirection);
        double orientation=dir.X<0||(dir.X==0&&dir.Y<0)?-1:1;
        for(int i=0;i<s.SunlightCount;i++)
        {
            double raw=q-i/(double)s.SunlightCount+.5,d=(raw-Math.Floor(raw)-.5)/spread;
            energy+=.78*Math.Exp(-(4.8-2.4*s.SunlightSoftness)*d*d)+.22*Math.Exp(-12*d*d);
            d*=orientation;double broad=Math.Exp(-Math.Pow(d/(d<0?1.08:.64),2)*1.55);
            double shoulder=Math.Exp(-Math.Pow((Math.Abs(d)-.35)/.15,2))*Math.Exp(-1.7*d*d);glassEnergy+=.83*broad+.17*shoulder;
        }
        double exposure=1-Math.Exp(-s.SunlightIntensity*energy);
        byte Channel(byte c,int warm)=>(byte)Math.Clamp((int)Math.Round(c+(Math.Max(c,.94*warm+.06*c)-c)*exposure),0,255);
        byte alpha=(byte)Math.Round((s.GlassEnabled?.57*s.GlassStrength/100*(1-Math.Exp(-s.SunlightIntensity*glassEnergy)):0)*255);
        return(M.Color.FromRgb(Channel(color.R,255),Channel(color.G,252),Channel(color.B,241)),M.Color.FromArgb(alpha,255,252,243));
    }
    internal void Draw(M.DrawingContext dc)
    {
        DrawBorder(dc);
        DrawGlass(dc);
    }
    internal void DrawBorder(M.DrawingContext dc)
    {
        if(ring is not null)dc.DrawGeometry(rimBrush,null,ring);
    }
    internal void DrawGlass(M.DrawingContext dc)=>dc.DrawGeometry(glassBrush,null,glass);
    internal void SetBorderArea(W.Rect outer,double outerRadius,W.Rect inner,double innerRadius)
    {
        if(rimOutside==null || rimInside==null)return;
        MetalRim169.PlaceContour(rimOutside,outer,outerRadius);
        inner.Inflate(-1,-1);
        MetalRim169.PlaceContour(rimInside,inner,Math.Max(0,innerRadius-1));
    }
    internal void SetGlassArea(W.Rect area,double radius)
    {
        if(glassArea.Rect!=area)glassArea.Rect=area;
        if(glassArea.RadiusX!=radius)glassArea.RadiusX=glassArea.RadiusY=radius;
    }
    internal void Update(MaterialClock178 clock){double phase=clock.Sunlight-Math.Floor(clock.Sunlight);motion.X=dx*extent*phase;motion.Y=dy*extent*phase;}
}
