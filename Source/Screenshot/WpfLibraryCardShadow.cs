using W = System.Windows;
using M = System.Windows.Media;
using I = System.Windows.Media.Imaging;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private sealed partial class WpfLibraryCanvas
    {
        // Only the edges have pixels. The four straight strips stretch along their
        // constant axis; the four corners are sampled at the current display DPI.
        private readonly record struct ShadowKey(W.Size Size, double Scale, bool Dark,double Radius);
        private readonly record struct Contour(double Inset,double Radius)
        {
            internal W.Rect Bounds(W.Rect box) { box.Inflate(-Inset,-Inset);return box; }
            internal M.RectangleGeometry Geometry(W.Rect box) => new(Bounds(box),Radius,Radius);
        }
        private readonly record struct ShadowFace(Contour Outside, Contour Inside, M.Geometry? MovingEdge);
        private sealed record CardShadowPair(W.Rect Bounds,double Scale,Color Background,ShadowFace Idle,ShadowFace Hover)
        {
            internal M.DrawingGroup? IdleShadow,HoverShadow;
            internal ContourPlacement? IdleContact,HoverContact;
            internal M.RectangleGeometry? Backing;
        }
        [ThreadStatic] private static Dictionary<ShadowKey, M.DrawingGroup>? shadowCache;
        [ThreadStatic] private static Dictionary<ShadowKey, I.BitmapSource?[,]>? shadowPatches;
        internal long ShadowBuildCount { get; private set; }

        private static Contour OuterContour(LibraryBorderProfile profile)
        {
            if(!profile.HasColoredRim)return new(0,12);
            var settings=profile.Rim!;
            double inset=settings.InnerInset(profile.Mode);
            // Wave crests extend beyond the trough, the stable point of registration.
            return profile.Mode switch {
                LibraryRunningBorder.Sunlight=>new(inset-settings.SunlightWidth,12+settings.SunlightWidth),
                LibraryRunningBorder.ThinStream=>new(inset-settings.SeaFloor,12+settings.SeaFloor),
                LibraryRunningBorder.SurfaceWave=>new(inset-2.4*settings.WaveWidth/3.6,12+2.4*settings.WaveWidth/3.6),
                _=>new(.9,11.1)};
        }

        private static Contour MixContours(Contour a,Contour b,double t) => t<=0?a:t>=1?b:
            new(a.Inset+(b.Inset-a.Inset)*t,a.Radius+(b.Radius-a.Radius)*t);
        private static Contour TransitionOutside(LibraryBorderProfile normal,LibraryBorderProfile hover,double progress)=>
            MixContours(OuterContour(normal),OuterContour(hover),progress);
        private static ShadowFace Face(RimEntry entry)=>new(OuterContour(entry.Profile),
            ContentContour(entry.Profile),entry.Surface?.MovingShadowCutout);

        private M.DrawingGroup ShadowDrawing(ShadowFace face,W.Rect box,bool dark)
        {
            var contour=face.Outside.Bounds(box);
            var key=new ShadowKey(contour.Size,Scale,dark,face.Outside.Radius);
            shadowCache??=new();
            if(!shadowCache.TryGetValue(key,out var texture))
            {
                texture=CreateCardShadow(key);
                if(shadowCache.Count>=64)shadowCache.Remove(shadowCache.Keys.First());
                shadowCache.Add(key,texture);
            }
            var group=new M.DrawingGroup();
            if(face.MovingEdge is {} edge)
            {
                var region=box;
                region.Inflate(LibraryCardHover.ShadowSides+2,LibraryCardHover.ShadowBelow+2);
                var exterior=new M.GeometryGroup{FillRule=M.FillRule.EvenOdd};
                exterior.Children.Add(new M.RectangleGeometry(region));
                exterior.Children.Add(edge);
                group.ClipGeometry=exterior;
            }
            using var dc=group.Open();
            dc.PushTransform(new M.TranslateTransform(contour.X,contour.Y));
            dc.DrawDrawing(texture);dc.Pop();
            return group;
        }

        private void PrepareCardShadow(CardVisual layer)
        {
            var box=layer.LocalBounds;
            if(box.IsEmpty||box.Width<=0||box.Height<=0)return;
            if(grid.ListMode||grid.HoverEffect.Id is LibraryCardHover.None or "zoom")
            {
                layer.NormalMaterial?.Surface?.SetShadowVisible(false);
                layer.HoverMaterial?.Surface?.SetShadowVisible(false);
                layer.Shadows=null;
                return;
            }
            if(layer.NormalMaterial is not {} normal)return;
            var alternate=layer.HasHoverRim?layer.HoverMaterial:normal;
            var background=grid.Palette.Main;
            var idle=Face(normal);
            var hover=alternate!=null && alternate!=normal?Face(alternate):idle;
            if(layer.Shadows is {} old && old.Bounds==box && old.Scale==Scale && old.Background==background &&
                old.Idle==idle && old.Hover==hover)return;
            var pair=new CardShadowPair(box,Scale,background,idle,hover);
            layer.Shadows=pair;
            using(var dc=layer.Shadow.RenderOpen())
            {
                bool dark=background.GetBrightness()<.5f;
                bool register=idle.Outside!=hover.Outside;
                var area=box;
                area.Inflate(LibraryCardHover.ShadowSides+2,LibraryCardHover.ShadowBelow+2);
                pair.IdleShadow=Contact(idle,out pair.IdleContact);
                dc.DrawDrawing(pair.IdleShadow);
                if(hover!=idle)
                {
                    pair.HoverShadow=Contact(hover,out pair.HoverContact);
                    dc.DrawDrawing(pair.HoverShadow);
                }
                M.DrawingGroup Contact(ShadowFace face,out ContourPlacement? placement)
                {
                    var drawing=ShadowDrawing(face,box,dark);
                    placement=register?new ContourPlacement(drawing,box,area,face.Outside):null;
                    return placement?.Drawing??drawing;
                }
            }
            using(var dc=layer.Backing.RenderOpen())
            {
                // The raised card has one continuous backing. Two translucent backings
                // used to show through as a grey stripe as the content inset changed.
                pair.Backing=idle.Inside.Geometry(box);
                dc.DrawGeometry(Brush(background),null,pair.Backing);
            }
            SetShadowBlend(layer,layer.Progress);
        }

        private static void SetShadowBlend(CardVisual layer,double hover)
        {
            if(layer.Shadows is not {} pair)return;
            layer.NormalMaterial?.Surface?.SetShadowVisible(hover>0 && (!layer.HasHoverRim || hover<1));
            if(layer.HasHoverRim)layer.HoverMaterial?.Surface?.SetShadowVisible(hover>0);
            if(pair.HoverShadow!=null && (pair.HoverShadow.Opacity!=hover || pair.IdleShadow!.Opacity!=1-hover))
            {
                pair.IdleShadow!.Opacity=1-hover;
                pair.HoverShadow.Opacity=hover;
            }
            var outside=MixContours(pair.Idle.Outside,pair.Hover.Outside,hover);
            pair.IdleContact?.Move(outside);
            pair.HoverContact?.Move(outside);
            var inside=MixContours(pair.Idle.Inside,pair.Hover.Inside,hover);
            if(pair.Backing is {} backing)MetalRim169.PlaceContour(backing,inside.Bounds(pair.Bounds),inside.Radius);
        }

        private M.DrawingGroup CreateCardShadow(ShadowKey key)
        {
            // Beyond 64 DIP the two corners no longer meet. All larger cards can
            // reuse those very same pixels, including after repeated window resizes.
            var template = key with { Size = new W.Size(Math.Min(64, key.Size.Width), Math.Min(64, key.Size.Height)) };
            shadowPatches ??= new();
            if (!shadowPatches.TryGetValue(template, out var patches))
            {
                patches = CreateShadowPatches(template);
                shadowPatches.Add(template, patches);
                ShadowBuildCount++;
            }
            var regions = PatchRegions(key.Size,key.Radius);
            var drawing = new M.DrawingGroup();
            using (var dc = drawing.Open())
                for (int row = 0; row < 3; row++)
                    for (int column = 0; column < 3; column++)
                        if (patches[row,column] is {} image)
                            dc.DrawImage(image, regions[row,column]);
            drawing.Freeze();
            return drawing;
        }

        private static W.Rect[,] PatchRegions(W.Size size,double radius)
        {
            double margin=Math.Max(24,radius+12);
            double cornerX = Math.Min(margin, size.Width / 2), cornerY = Math.Min(margin, size.Height / 2);
            double[] xs = [-LibraryCardHover.ShadowSides, cornerX, size.Width - cornerX, size.Width + LibraryCardHover.ShadowSides];
            double[] ys = [-LibraryCardHover.ShadowAbove, cornerY, size.Height - cornerY, size.Height + LibraryCardHover.ShadowBelow];
            var regions = new W.Rect[3,3];
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 3; column++)
                    regions[row,column] = new W.Rect(xs[column], ys[row], xs[column+1]-xs[column], ys[row+1]-ys[row]);
            return regions;
        }

        private static I.BitmapSource?[,] CreateShadowPatches(ShadowKey key)
        {
            var patches = new I.BitmapSource?[3,3];
            var regions = PatchRegions(key.Size,key.Radius);
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 3; column++)
                {
                    if (row == 1 && column == 1) continue;
                    var rect = regions[row,column];
                    if (rect.Width <= 0 || rect.Height <= 0) continue;
                    int width = column == 1 ? 1 : (int)Math.Ceiling(rect.Width * key.Scale);
                    int height = row == 1 ? 1 : (int)Math.Ceiling(rect.Height * key.Scale);
                    var pixels = new byte[width * height * 4];
                    for (int y = 0; y < height; y++)
                        for (int x = 0; x < width; x++)
                        {
                            double px = rect.X + (x + .5) * rect.Width / width;
                            double py = rect.Y + (y + .5) * rect.Height / height;
                            double edge = RoundedDistance(px, py, key.Size, key.Radius);
                            if (edge <= 0) continue;
                            // Match the broad cast shadow and short contact shadow in the reference.
                            double cast = ShadowFalloff(RoundedDistance(px, py - 12, key.Size, key.Radius, 8), 10) * (key.Dark ? .52 : .30);
                            double contact = ShadowFalloff(RoundedDistance(px, py - 3, key.Size, key.Radius, 2), 3) * (key.Dark ? .23 : .12);
                            double alpha = (cast + contact * (1 - cast)) * Math.Min(1, edge * key.Scale);
                            int i = (y * width + x) * 4;
                            pixels[i + 3] = (byte)Math.Round(alpha * 255);
                            if (key.Dark) continue;
                            pixels[i] = (byte)Math.Round(alpha * 90);
                            pixels[i + 1] = (byte)Math.Round(alpha * 50);
                            pixels[i + 2] = (byte)Math.Round(alpha * 30);
                        }
                    var image = I.BitmapSource.Create(width, height, 96, 96, M.PixelFormats.Pbgra32, null, pixels, width * 4);
                    image.Freeze();
                    patches[row,column] = image;
                }
            return patches;
        }

        private static double RoundedDistance(double x, double y, W.Size size, double outerRadius, double inset = 0)
        {
            double halfWidth = size.Width / 2, halfHeight = size.Height / 2;
            double radius = Math.Max(0, Math.Min(outerRadius, Math.Min(halfWidth, halfHeight)) - inset);
            double dx = Math.Abs(x - halfWidth) - (halfWidth - inset - radius);
            double dy = Math.Abs(y - halfHeight) - (halfHeight - inset - radius);
            return Math.Sqrt(Math.Max(0, dx) * Math.Max(0, dx) + Math.Max(0, dy) * Math.Max(0, dy))
                + Math.Min(0, Math.Max(dx, dy)) - radius;
        }

        private static double ShadowFalloff(double distance, double sigma) =>
            1 / (1 + Math.Exp(1.702 * distance / sigma));
    }
}
