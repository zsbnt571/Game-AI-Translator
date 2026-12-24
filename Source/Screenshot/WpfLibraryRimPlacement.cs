using W=System.Windows;
using M=System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private sealed partial class WpfLibraryCanvas
    {
        // Register the texture of a wave or a soft shadow to the common outline.
        // Uniformly scale each corner and stretch the straight sections between its
        // tangencies. A whole-rectangle scale would leave the two corner radii apart.
        private sealed class ContourPlacement
        {
            internal readonly M.DrawingGroup Drawing=new();
            private readonly M.DrawingGroup native,slices=new();
            private readonly M.MatrixTransform[,] transforms=new M.MatrixTransform[3,3];
            private readonly W.Rect box,source;
            private readonly Contour original;
            private readonly double radius;
            private Contour current;

            internal ContourPlacement(M.DrawingGroup native,W.Rect box,W.Rect area,Contour original)
            {
                this.native=native;this.box=box;current=this.original=original;
                source=original.Bounds(box);
                radius=ClampedRadius(source,original.Radius);
                Drawing.Children.Add(native);
                // Fill all nine regions, including the centre for wide effects on small tiles.
                double[] x=[area.Left,source.Left+radius,source.Right-radius,area.Right];
                double[] y=[area.Top,source.Top+radius,source.Bottom-radius,area.Bottom];
                for(int row=0;row<3;row++)
                for(int column=0;column<3;column++)
                {
                    var transform=transforms[row,column]=new M.MatrixTransform();
                    if(x[column+1]<=x[column] || y[row+1]<=y[row])continue;
                    var clip=new M.RectangleGeometry(new W.Rect(x[column],y[row],x[column+1]-x[column],y[row+1]-y[row]));
                    clip.Freeze();
                    var segment=new M.DrawingGroup{ClipGeometry=clip,Transform=transform};
                    segment.Children.Add(native);
                    slices.Children.Add(segment);
                }
            }
            private static double ClampedRadius(W.Rect bounds,double radius)=>
                Math.Max(.001,Math.Min(radius,Math.Min(bounds.Width,bounds.Height)/2));
            internal void Move(Contour target)
            {
                if(target==current)return;
                current=target;
                if(target==original)
                {
                    Drawing.Children[0]=native;
                    return;
                }
                W.Rect dest=target.Bounds(box);
                double newRadius=ClampedRadius(dest,target.Radius);
                double cornerScale=newRadius/radius;
                var x=Axis(source.Left,source.Right,dest.Left,dest.Right);
                var y=Axis(source.Top,source.Bottom,dest.Top,dest.Bottom);
                for(int row=0;row<3;row++)
                for(int column=0;column<3;column++)
                {
                    var h=column==0?x.First:column==1?x.Middle:x.Last;
                    var v=row==0?y.First:row==1?y.Middle:y.Last;
                    var next=new M.Matrix(h.Scale,0,0,v.Scale,h.Offset,v.Offset);
                    var transform=transforms[row,column];
                    if(transform.Matrix!=next)transform.Matrix=next;
                }
                if(Drawing.Children[0]!=slices)Drawing.Children[0]=slices;

                ((double Scale,double Offset) First,(double Scale,double Offset) Middle,(double Scale,double Offset) Last)
                    Axis(double lo,double hi,double toLo,double toHi)
                {
                    double width=hi-lo-2*radius;
                    double scale=width>1e-6?(toHi-toLo-2*newRadius)/width:1;
                    return ((cornerScale,toLo-cornerScale*lo),(scale,toLo+newRadius-scale*(lo+radius)),
                        (cornerScale,toHi-cornerScale*hi));
                }
            }
        }
    }
}
