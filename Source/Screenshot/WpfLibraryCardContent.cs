using W = System.Windows;
using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private sealed partial class WpfLibraryCanvas
    {
        // A retained card has just one copy of each displayed item. Its cover is cropped
        // at the current bounds; text and badges move in DIPs without stretching glyphs.
        private sealed class CardContentMotion
        {
            internal readonly M.DrawingGroup Body=new(), Frame=new();
            internal W.Rect TagOverflow=W.Rect.Empty;
            internal M.RectangleGeometry? Outside;
            private readonly List<Action<double>> changes=[];
            private double applied=double.NaN;
            internal void Apply(double progress)
            {
                if(progress==applied)return;
                foreach(var change in changes)change(progress);
                applied=progress;
            }
            internal void Interpolate(bool different,Action<double> update)
            {
                update(0);
                if(different)changes.Add(update);
            }
            internal static double Mix(double a,double b,double t)=>a+(b-a)*t;
            internal static W.Rect Mix(W.Rect a,W.Rect b,double t)=>new(
                Mix(a.X,b.X,t),Mix(a.Y,b.Y,t),Mix(a.Width,b.Width,t),Mix(a.Height,b.Height,t));
            internal M.RectangleGeometry Contour(W.Rect from,W.Rect to,double radius,double endRadius)
            {
                var result=new M.RectangleGeometry(from,radius,radius);
                Interpolate(from!=to||radius!=endRadius,t=>{
                    if(from!=to)result.Rect=Mix(from,to,t);
                    if(radius!=endRadius)result.RadiusX=result.RadiusY=Mix(radius,endRadius,t);
                });
                return result;
            }
            internal M.TranslateTransform Position(W.Point from,W.Point to)
            {
                var offset=new M.TranslateTransform(from.X,from.Y);
                Interpolate(from!=to,t=>{
                    if(from.X!=to.X)offset.X=Mix(from.X,to.X,t);
                    if(from.Y!=to.Y)offset.Y=Mix(from.Y,to.Y,t);
                });
                return offset;
            }
            // Only one shaped text/tag drawing is attached at any time. Width-dependent
            // ellipsis and overflow layouts are prepared once, at physical pixel steps.
            // Their exact endpoint widths are included even at fractional DPI.
            internal void Widths(M.DrawingContext dc,double from,double to,double dpi,
                Func<double,M.DrawingGroup> shape,Action<int>? onSelect=null)
            {
                int steps=(int)Math.Ceiling(Math.Abs(to-from)*dpi);
                if(steps==0){dc.DrawDrawing(shape(from));onSelect?.Invoke(0);return;}
                var variants=new M.DrawingGroup[steps+1];
                for(int i=0;i<=steps;i++)
                    variants[i]=shape(Mix(from,to,(double)i/steps));
                var displayed=new M.DrawingGroup();
                displayed.Children.Add(variants[0]);
                Interpolate(true,t=>{
                    int i=Math.Clamp((int)Math.Round(t*steps),0,steps);
                    if(displayed.Children[0]!=variants[i])displayed.Children[0]=variants[i];
                    onSelect?.Invoke(i);
                });
                dc.DrawDrawing(displayed);
            }
        }
        private CardContentMotion PrepareMovingContent(CardVisual layer,LibraryBorderProfile idle,LibraryBorderProfile hot,bool running)
        {
            var tile=layer.Tile;
            var holder=drawings.GetValue(tile,_=>new TileDrawing());
            var bounds=new W.Rect(layer.Bounds.Size);
            bool selected=grid.selection.Contains(tile.Game.Id);
            int key=HashCode.Combine(presentation,bounds,idle,hot,selected,running,grid.BatchSelection,
                HashCode.Combine(grid.Portrait,grid.ShelfMode,grid.ListMode));
            if(holder.ContentMotion is {} saved && holder.MotionKey==key)return saved;

            var motion=new CardContentMotion();
            var a=ContentContour(idle);var b=ContentContour(hot);
            var inner=motion.Contour(a.Bounds(bounds),b.Bounds(bounds),a.Radius,b.Radius);
            var outerA=TransitionOutside(idle,hot,0);var outerB=TransitionOutside(idle,hot,1);
            motion.Outside=motion.Contour(outerA.Bounds(bounds),outerB.Bounds(bounds),outerA.Radius,outerB.Radius);
            using(var dc=motion.Frame.Open())
            {
                if(grid.ShowFrames)
                {
                    // The fill reaches beneath the anti-aliased inner rim, never past the outside.
                    double overlapA=idle.HasColoredRim?.5/Scale:0,overlapB=hot.HasColoredRim?.5/Scale:0;
                    var ca=new Contour(a.Inset-overlapA,a.Radius+overlapA);
                    var cb=new Contour(b.Inset-overlapB,b.Radius+overlapB);
                    var fill=motion.Contour(ca.Bounds(bounds),cb.Bounds(bounds),ca.Radius,cb.Radius);
                    dc.PushClip(motion.Outside);dc.DrawGeometry(Brush(grid.Palette.Secondary),null,fill);dc.Pop();
                }
                if((grid.ShowFrames||selected)&&(!idle.HasColoredRim||!hot.HasColoredRim))
                {
                    var line=new M.DrawingGroup();
                    using(var outline=line.Open())
                    {
                        outline.PushClip(motion.Outside);
                        outline.DrawGeometry(null,selected?Pen(grid.Palette.Accent,2):Pen(grid.Palette.Border),motion.Outside);
                        outline.Pop();
                    }
                    double start=idle.HasColoredRim?0:1,end=hot.HasColoredRim?0:1;
                    motion.Interpolate(start!=end,t=>line.Opacity=CardContentMotion.Mix(start,end,t));
                    dc.DrawDrawing(line);
                }
            }
            using(var dc=motion.Body.Open())
            {
                dc.PushClip(inner);
                DrawRetainedTile(dc,motion,tile,LayoutOf(tile,bounds,idle,layer.Index),
                    LayoutOf(tile,bounds,hot,layer.Index),layer.Index,false);
                DrawBatchSelection(dc,selected);dc.Pop();
                if(running)DrawStatus(dc,bounds);
            }
            holder.MotionKey=key;holder.ContentMotion=motion;holder.TagOverflow=motion.TagOverflow;
            return motion;
        }
        private static M.DrawingGroup Artwork(Action<M.DrawingContext> paint)
        {
            var artwork=new M.DrawingGroup();
            using(var dc=artwork.Open())paint(dc);
            artwork.Freeze();
            return artwork;
        }
        private sealed record TileLayout(W.Rect Cover,double CoverRadius,double Padding,double TextY,
            double TextX,double TextWidth,double TagX,double TagY,double TagWidth);

        private TileLayout LayoutOf(LibraryTile tile,W.Rect bounds,LibraryBorderProfile profile,int index)
        {
            var cover=TileCoverBox(bounds,profile);
            double pad=MaterialPadding(profile);
            double font=grid.fontPixelHeight/Scale;
            if(grid.ListMode)
            {
                grid.EnsureListRows();
                var tags=grid.listTagLayouts[index];
                double lines=grid.ShowNames?(tile.Annotation.Note.Length>0?3:2):0;
                double height=font+6;
                double y=Math.Max(Math.Max(8,pad),(bounds.Height-height*lines-(tags.Height>0?tags.Height+10:0))/2);
                double x=cover.Right+15;
                return new(cover,5,pad,y,x,Math.Max(1,bounds.Width-x-Math.Max(20,pad)),
                    x,y+height*lines+10,0);
            }
            double ty=cover.Bottom+6,tx=Math.Max(8,pad)+33,tagX=Math.Max(10,pad);
            return new(cover,profile.HasColoredRim?0:5,pad,ty,tx,Math.Max(1,bounds.Width-tx-Math.Max(14,pad)),
                tagX,ty+(grid.ShowNames?Math.Max(20,font+1)*2+4:0),Math.Max(1,bounds.Width-2*tagX));
        }

        private void DrawRetainedTile(M.DrawingContext dc,CardContentMotion motion,LibraryTile tile,
            TileLayout a,TileLayout b,int index,bool cachedCover)
        {
            var p=grid.Palette;
            var c=a.Cover;var d=b.Cover;
            if(!cachedCover)
            {
                var clip=motion.Contour(c,d,a.CoverRadius,b.CoverRadius);
                dc.PushClip(clip);
                dc.DrawGeometry(Brush(p.Control),null,clip);
                if(tile.Cover is {} cover)
                {
                    var bitmap=WpfDrawing.Image(cover);
                    var image=new M.ImageDrawing{ImageSource=bitmap};
                    motion.Interpolate(c!=d,t=>{
                        var box=CardContentMotion.Mix(c,d,t);
                        double ratio=Math.Max(box.Width/bitmap.PixelWidth,box.Height/bitmap.PixelHeight);
                        double w=bitmap.PixelWidth*ratio,h=bitmap.PixelHeight*ratio;
                        image.Rect=new(box.X+(box.Width-w)/2,box.Y+(box.Height-h)/2,w,h);
                    });
                    dc.DrawDrawing(image);
                }
                else if(grid.ListMode)
                {
                    Icon(dc,"game",new(c.X+(c.Width-32)/2,c.Y+(c.Height-32)/2,32,32),p.Accent);
                }
                else if(grid.ImageLoadCompleted(tile.Game))
                    Label(grid.ShowNames?UiLanguage.Text("尚无封面"):tile.Game.Name,c,d,p.SecondaryText,center:true);
                dc.Pop();
            }

            void Label(string value,W.Rect start,W.Rect end,Color color,bool bold=false,bool center=false,double? size=null)
            {
                if(string.IsNullOrEmpty(value))return;
                double width=start.Width,endWidth=end.Width;
                // Center the native-size drawing as its box moves; only the available text
                // width can affect trimming. Common short titles need a single glyph run.
                double glyphSize=size??grid.Font.SizeInPoints*96/72;
                if(width!=endWidth)
                {
                    var measured=LibraryTagLayout.Text(value,bold?boldTypeface:regularTypeface,glyphSize,Scale);
                    if(measured.WidthIncludingTrailingWhitespace+1<Math.Min(width,endWidth))
                        width=endWidth=Math.Min(width,endWidth);
                }
                double h=Math.Min(start.Height,end.Height);
                var first=new W.Point(start.X+(center?(start.Width-width)/2:0),start.Y+(start.Height-h)/2);
                var last=new W.Point(end.X+(center?(end.Width-endWidth)/2:0),end.Y+(end.Height-h)/2);
                dc.PushTransform(motion.Position(first,last));
                motion.Widths(dc,width,endWidth,Scale,w=>Artwork(local=>
                    Text(local,value,new(0,0,w,h),color,bold,center,size:size)));
                dc.Pop();
            }
            string second=tile.Annotation.DisplayName.Length>0?tile.Annotation.DisplayName:LibraryDisplayText.Engine(tile.Engine);
            double font=grid.fontPixelHeight/Scale;
            if(grid.ListMode)
            {
                double height=font+6;
                if(grid.ShowNames)
                {
                    ListLabel(tile.Game.Name,0,height,p.Text,true);
                    ListLabel(second,height,height,p.SecondaryText);
                    ListLabel(tile.Annotation.Note,2*height,font+4,p.SecondaryText);
                }
                else if(tile.Cover is null)Label(tile.Game.Name,c,d,p.Text,center:true);
                void ListLabel(string text,double offset,double h,Color color,bool bold=false)=>
                    Label(text,new(a.TextX,a.TextY+offset,a.TextWidth,h),new(b.TextX,b.TextY+offset,b.TextWidth,h),color,bold);
            }
            else if(grid.ShowNames)
            {
                dc.PushTransform(motion.Position(new(Math.Max(8,a.Padding),a.TextY),new(Math.Max(8,b.Padding),b.TextY)));
                if(tile.Icon is {} icon) Image(dc,icon,new(0,0,24,24),false);
                else Icon(dc,"game",new(5,5,14,14),p.Accent);
                dc.Pop();
                double h=Math.Max(20,font+1);
                Label(tile.Game.Name,new(a.TextX,a.TextY-1,Math.Max(1,a.TextWidth-2),h),
                    new(b.TextX,b.TextY-1,Math.Max(1,b.TextWidth-2),h),p.Text,bold:true);
                if (tile.Annotation.DisplayName.Length == 0 && second != tile.Engine &&
                    LibraryTagLayout.Text(second,regularTypeface,grid.Font.SizeInPoints*96/72,Scale).WidthIncludingTrailingWhitespace > Math.Min(a.TextWidth,b.TextWidth)-8)
                    second = LibraryDisplayText.CompactEngine(tile.Engine);
                Label(second,new(a.TextX,a.TextY+h,Math.Max(1,a.TextWidth-8),h),
                    new(b.TextX,b.TextY+h,Math.Max(1,b.TextWidth-8),h),p.SecondaryText);
            }
            if(grid.ListMode||grid.ShowTags&&tile.DisplayTags.Length>0)
            {
                var position=motion.Position(new(a.TagX,a.TagY),new(b.TagX,b.TagY));
                dc.PushTransform(position);
                var overflow=new List<W.Rect>();int current=0;
                motion.Widths(dc,a.TagWidth,b.TagWidth,Scale,width=>{
                    var tags=grid.ListMode?grid.listTagLayouts[index]:
                        LibraryTagLayout.Create(tile.DisplayTags,width,regularTypeface,grid.TagFontSize,Scale,false);
                    overflow.Add(tags.Hidden>0?tags.Chips[^1].Bounds:W.Rect.Empty);
                    return Artwork(local=>DrawTags(local,tags,0,0));
                },i=>current=i);
                motion.Interpolate(a.TagWidth!=b.TagWidth||a.TagX!=b.TagX||a.TagY!=b.TagY,_=>{
                    var box=overflow[current];
                    if(!box.IsEmpty)box.Offset(position.X,position.Y);
                    motion.TagOverflow=box;
                });
                dc.Pop();
            }
            if(grid.ListMode)return;
            if(tile.Annotation.Note.Length>0)
            {
                double limit=Math.Max(76,tile.Annotation.Note.Length*grid.Font.SizeInPoints+18);
                double width=Math.Min(c.Width*2/3,limit),endWidth=Math.Min(d.Width*2/3,limit);
                dc.PushTransform(motion.Position(new(c.Right-width-5,c.Bottom-33),new(d.Right-endWidth-5,d.Bottom-33)));
                dc.PushTransform(new M.RotateTransform(-5));
                motion.Widths(dc,width,endWidth,Scale,w=>Artwork(local=>DrawNote(local,tile,w)));
                dc.Pop();dc.Pop();
            }
            if(tile.Annotation.Bookmark)
            {
                dc.PushTransform(motion.Position(new(c.Right-22,c.Top),new(d.Right-22,d.Top)));
                var shape=new M.StreamGeometry();
                using(var path=shape.Open()){
                    path.BeginFigure(new(0,0),true,true);
                    path.PolyLineTo([new(10,0),new(10,16),new(5,12),new(0,16)],true,false);
                }
                shape.Freeze();dc.DrawGeometry(Brush(p.Accent),null,shape);dc.Pop();
            }
        }
        private void DrawNote(M.DrawingContext dc,LibraryTile tile,double width)
        {
            var paper=tile.Annotation.Color=="lavender"?Color.FromArgb(231,226,252):
                tile.Annotation.Color=="mint"?Color.FromArgb(220,244,229):Color.FromArgb(255,243,178);
            dc.DrawRectangle(Brush(Color.FromArgb(30,0,0,0)),null,new(2,2,width,32));
            dc.DrawRectangle(Brush(paper),null,new(0,0,width,32));
            Text(dc,tile.Annotation.Note,new(6,0,Math.Max(1,width-12),32),Color.FromArgb(68,61,46),
                size:Math.Max(8,grid.Font.SizeInPoints*.9)*96/72);
        }
    }
}
