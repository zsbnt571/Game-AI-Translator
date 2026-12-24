using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

// All rectangles and OCR results used for a decision are in original window
// pixels, even when the helper only sent a strip of that window.
internal static class ScreenLineReview
{
    internal static bool SameLine(ScreenTranslationBlock before,ScreenTranslationBlock after)
    {
        if(!string.Equals(before.Source,after.Source,StringComparison.Ordinal))return false;
        var a=before.Bounds;var b=after.Bounds;
        var overlap=RectangleF.Intersect(a,b);
        return overlap.Width>=Math.Max(a.Width,b.Width)*.70f
            &&overlap.Height>=Math.Max(a.Height,b.Height)*.52f;
    }

    internal static ScreenTranslationBlock[] Confirm(ScreenTranslationBlock[] candidates,ScreenTranslationBlock[] recognized)
    {
        var available=new List<ScreenTranslationBlock>(recognized);
        var result=new List<ScreenTranslationBlock>();
        foreach(var line in candidates)
        {
            int match=available.FindIndex(item=>SameLine(line,item));
            if(match<0)continue;
            result.Add(available[match]);
            available.RemoveAt(match);
        }
        return result.ToArray();
    }

    internal static Rectangle Area(ScreenTranslationBlock block,Size canvas)
    {
        var r=Rectangle.FromLTRB((int)Math.Floor(block.Bounds.Left),(int)Math.Floor(block.Bounds.Top),
            (int)Math.Ceiling(block.Bounds.Right),(int)Math.Ceiling(block.Bounds.Bottom));
        int margin=Math.Clamp((int)Math.Round(r.Height*.55),8,96);
        r.Inflate(margin,margin);
        return Rectangle.Intersect(new(Point.Empty,canvas),r);
    }

    internal static Rectangle Cover(ScreenTranslationBlock[] blocks,Size canvas)
    {
        if(blocks.Length==0)return Rectangle.Empty;
        var box=blocks.Select(b=>Area(b,canvas)).Aggregate(Rectangle.Union);
        box.Inflate(24,24);
        box=Rectangle.Intersect(box,new(Point.Empty,canvas));
        return (long)box.Width*box.Height*10<=(long)canvas.Width*canvas.Height*6?box:Rectangle.Empty;
    }

    // Merge adjacent lines before recognition. An empty plan means use the
    // entire window, never an unbounded series of independent OCR jobs.
    internal static Rectangle[] Plan(ScreenTranslationBlock[] changed,Size canvas)
    {
        var boxes=new List<Rectangle>();
        foreach(var line in changed)
        {
            var box=Area(line,canvas);
            for(int i=0;i<boxes.Count;)
            {
                var near=box;
                near.Inflate(12,Math.Clamp((int)line.Bounds.Height,10,160));
                if(!boxes[i].IntersectsWith(near)){i++;continue;}
                box=Rectangle.Union(box,boxes[i]);
                boxes.RemoveAt(i);i=0;
            }
            boxes.Add(box);
        }
        return boxes.Count<=3&&boxes.Sum(b=>(long)b.Width*b.Height)*100<=(long)canvas.Width*canvas.Height*35
            ?boxes.ToArray():[];
    }

    // A material change hides a stale overlay immediately. Lesser changes also
    // require OCR. A low pixel delta alone can never authorize a translation.
    internal enum Difference{Same,Subtle,Changed}
    internal static Difference Compare(ScreenPixels before,ScreenPixels after,ScreenTranslationBlock line,CancellationToken token)
    {
        // Limit the equality check to this line. Neighboring lines and the
        // surrounding animation are useful OCR context only.
        var area=Rectangle.FromLTRB((int)Math.Floor(line.Bounds.Left),(int)Math.Floor(line.Bounds.Top),
            (int)Math.Ceiling(line.Bounds.Right),(int)Math.Ceiling(line.Bounds.Bottom));
        area.Inflate(Math.Clamp(area.Height/4,2,24),1);
        area=Rectangle.Intersect(area,new(Point.Empty,after.Canvas));
        if(before.Canvas!=after.Canvas||area.IsEmpty||!new Rectangle(before.Origin,before.Image.Size).Contains(area)
            ||!new Rectangle(after.Origin,after.Image.Size).Contains(area))return Difference.Changed;
        static BitmapData Read(ScreenPixels p,Rectangle r)
        {
            r.Offset(-p.Origin.X,-p.Origin.Y);
            return p.Image.LockBits(r,ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
        }
        var a=Read(before,area);
        try
        {
            var b=Read(after,area);
            try
            {
                var left=new byte[area.Width*4];var right=new byte[left.Length];
                var difference=Difference.Same;
                for(int y=0;y<area.Height;y++)
                {
                    if((y&31)==0)token.ThrowIfCancellationRequested();
                    Marshal.Copy(a.Scan0+y*a.Stride,left,0,left.Length);
                    Marshal.Copy(b.Scan0+y*b.Stride,right,0,right.Length);
                    if(left.AsSpan().SequenceEqual(right))continue;
                    difference=Difference.Subtle;
                    for(int i=0;i<left.Length;i++)
                        if(Math.Abs(left[i]-right[i])>=42)return Difference.Changed;
                }
                return difference;
            }
            finally{after.Image.UnlockBits(b);}
        }
        finally{before.Image.UnlockBits(a);}
    }
}
