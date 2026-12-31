using System.Globalization;
using System.Runtime.CompilerServices;
using W = System.Windows;
using WM = System.Windows.Media;
using WI = System.Windows.Input;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private WpfLibraryCanvas? wpfCanvas;
    private Size? nativeViewport;
    internal Size ViewportSize => nativeViewport ?? new Size(1,1);
    private void SetNativeViewport(Size size)
    {
        if (nativeViewport == size) return;
        bool widthChanged = nativeViewport is { } previous && previous.Width != size.Width;
        if (widthChanged) CaptureResizeAnchor();
        nativeViewport = size;
        UpdateScrollRange();
        if (widthChanged) RestoreResizeAnchor();
        NotifyPageScroll();
        RefreshPointerPosition();
    }
    public W.FrameworkElement NativeView => wpfCanvas ??= new WpfLibraryCanvas(this);
    private void InitializeWpfCanvas() => wpfCanvas = new WpfLibraryCanvas(this);
    public bool NativeViewVisible => wpfCanvas?.IsVisible == true;
    private bool Capture { get => wpfCanvas?.IsMouseCaptured == true; set { if(value)wpfCanvas?.CaptureMouse();else wpfCanvas?.ReleaseMouseCapture(); } }
    private bool Focus() => wpfCanvas?.Focus() == true;
    public Point PointToScreen(Point point) { var p=NativeView.PointToScreen(new(point.X*96d/DeviceDpi,point.Y*96d/DeviceDpi));return new((int)Math.Round(p.X),(int)Math.Round(p.Y)); }
    public Point PointToClient(Point point) { var p=NativeView.PointFromScreen(new(point.X,point.Y));return new((int)Math.Round(p.X*DeviceDpi/96d),(int)Math.Round(p.Y*DeviceDpi/96d)); }
    internal Font Font {get;private set;} = SystemFonts.MessageBoxFont!;
    // Font.Height queries GDI+. Tile bounds and hit tests use it many times per
    // input/render pass, although it only changes with presentation settings.
    private int fontPixelHeight = SystemFonts.MessageBoxFont!.Height;
    public int DeviceDpi {get;private set;} = 96;
    internal bool IsDisposed {get;private set;}
    private Cursor Cursor {get;set;} = Cursors.Default;
    internal void UpdatePresentation(Font font,int dpi)
    {
        if(wpfCanvas is not null && W.PresentationSource.FromVisual(wpfCanvas) is not null)
            dpi=(int)Math.Round(WM.VisualTreeHelper.GetDpi(wpfCanvas).PixelsPerInchX);
        if(Font.Equals(font)&&DeviceDpi==dpi)return;
        if(pageScrollEnabled)
        {
            CaptureResizeAnchor();double ratio=dpi/(double)DeviceDpi;
            pageLeadingHeight=(int)Math.Round(pageLeadingHeight*ratio);pageTrailingHeight=(int)Math.Round(pageTrailingHeight*ratio);
            if(pendingPageRestore is { } restore)pendingPageRestore=(int)Math.Round(restore*ratio);
            Font=font;fontPixelHeight=font.Height;DeviceDpi=dpi;
            UpdateScrollRange();RestoreResizeAnchor();wpfCanvas?.InvalidateMeasure();Invalidate();NotifyPageScroll();
        }
        else{Font=font;fontPixelHeight=font.Height;DeviceDpi=dpi;Reflow();}
    }
    private void Invalidate() => wpfCanvas?.InvalidateVisual();
    private void RefreshVisibleCards()
    {
        if(wpfCanvas?.TryRefreshCards()!=true)Invalidate();
    }

    // O(visible rows), including overscan. BoundsFor remains the shared source of
    // truth for rendering, hit testing, box selection and keyboard navigation.
    private IEnumerable<int> VisibleTileIndices(Rectangle viewport)
    {
        if (tiles.Length == 0 || viewport.Width <= 0 || viewport.Height <= 0) yield break;
        if(ListMode)
        {
            int relative=viewport.Top+scrollOffset.Y-S(3)-(pageScrollEnabled?pageLeadingHeight:0);
            for(int i=ListIndexAt(relative);i<tiles.Length;i++){var bounds=BoundsFor(i);if(bounds.Top>viewport.Bottom)break;if(bounds.IntersectsWith(viewport))yield return i;}
            yield break;
        }
        int cardColumns = Columns;
        var cell = CellFor(cardColumns);
        int stride = ShelfMode ? cell.Width + S(12) : cell.Height + S(12);
        int start = ShelfMode ? viewport.Left + scrollOffset.X - S(2+HorizontalInset) : viewport.Top + scrollOffset.Y - S(3) - (pageScrollEnabled?pageLeadingHeight:0);
        int end = ShelfMode ? viewport.Right + scrollOffset.X : viewport.Bottom + scrollOffset.Y - (pageScrollEnabled?pageLeadingHeight:0);
        int firstRow = Math.Max(0, (int)Math.Floor(start / (double)Math.Max(1, stride)));
        int lastRow = Math.Max(firstRow, end / Math.Max(1, stride));
        int columns = ShelfMode ? 1 : cardColumns;
        int first = Math.Min(tiles.Length, firstRow * columns);
        int last = Math.Min(tiles.Length - 1, (lastRow + 1) * columns - 1);
        for (int i = first; i <= last; i++) if (CardBounds(i,cardColumns,cell).IntersectsWith(viewport)) yield return i;
    }

    private sealed partial class WpfLibraryCanvas : W.FrameworkElement, IFluencyCardView
    {
        private readonly NativeGameLibraryGrid grid;
        internal NativeGameLibraryGrid Owner => grid;
        int IFluencyCardView.VisibleCards(W.FrameworkElement owner)
        {
            if (Visibility != W.Visibility.Visible || !owner.IsAncestorOf(this)) return 0;
            var visible = Rect(grid.ContentViewport);
            for (W.DependencyObject? parent = WM.VisualTreeHelper.GetParent(this); parent is WM.Visual ancestor; parent = WM.VisualTreeHelper.GetParent(parent))
            {
                if (ancestor is W.UIElement { Visibility: not W.Visibility.Visible }) return 0;
                if (ancestor is W.FrameworkElement element && (element.ClipToBounds || element is W.Controls.ScrollContentPresenter || element == owner))
                {
                    var inverse = TransformToAncestor(ancestor).Inverse;
                    if (inverse == null) return 0;
                    visible.Intersect(inverse.TransformBounds(new W.Rect(element.RenderSize)));
                    if (visible.IsEmpty) return 0;
                }
                if (ancestor == owner) break;
            }
            return grid.VisibleTileIndices(Rectangle.FromLTRB((int)Math.Floor(visible.Left * Scale), (int)Math.Floor(visible.Top * Scale),
                (int)Math.Ceiling(visible.Right * Scale), (int)Math.Ceiling(visible.Bottom * Scale))).Count();
        }
        private readonly ConditionalWeakTable<LibraryTile, TileDrawing> drawings = new();
        private readonly WpfWheelMotion wheelMotion;
        private string? fontFamilyName;
        private WM.Typeface regularTypeface = null!, boldTypeface = null!;
        private System.Windows.Interop.HwndSource? inputSource;
        private sealed class TileDrawing
        {
            internal int Key, MotionKey;
            internal CardContentMotion? ContentMotion;
            internal WM.DrawingGroup? Drawing, CardDrawing, CoverDrawing;
            internal WM.Imaging.BitmapSource? CoverBitmap;
            internal W.Rect CoverRasterBounds, CoverPlacedBounds;
            internal W.Rect TagOverflow = W.Rect.Empty;
            internal bool UsesCoverRaster;
            internal CoverRasterKey? CoverKey, FailedCoverKey;
            internal long CoverBytes;
            internal LinkedListNode<TileDrawing>? CoverNode;
        }
        private readonly record struct CoverRasterKey(Bitmap Source, W.Rect Box, double Scale, int Background, int Control, bool SquareCorners);
        private readonly LinkedList<TileDrawing> coverRasters = new();
        private readonly HashSet<TileDrawing> visibleCoverRasters = new();
        private const long CoverRasterBudget = 32L * 1024 * 1024;
        private long coverRasterBytes;
        private bool coverPrewarmQueued;
        private bool SoftwareCoverRaster => WM.RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly
            || (W.PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.CompositionTarget?.RenderMode == System.Windows.Interop.RenderMode.SoftwareOnly;
        private double Scale => grid.DeviceDpi / 96d;
        private W.Rect Rect(Rectangle r) => new(r.X / Scale, r.Y / Scale, Math.Max(0, r.Width / Scale), Math.Max(0, r.Height / Scale));
        private static WM.SolidColorBrush Brush(Color c) => WpfDrawing.Brush(c);
        private static WM.Pen Pen(Color color, double width = 1) { var pen = new WM.Pen(Brush(color), width); pen.Freeze(); return pen; }
        internal WpfLibraryCanvas(NativeGameLibraryGrid grid)
        {
            this.grid = grid;
            Loaded += (_, _) => WpfFluencyRecorder.CardsChanged(); Unloaded += (_, _) => WpfFluencyRecorder.CardsChanged();
            wheelMotion = new(() => grid.ScrollValue, () => grid.ScrollMaximum,
                offset => grid.SetScrollValue((int)Math.Round(offset), animated: true));
            cardsViewport.Children.Add(cardsVisual);
            AddVisualChild(cardsViewport);
            localRaised.Children.Add(raisedVisual);
            localRaised.Children.Add(selectionVisual);
            AddVisualChild(localRaised);
            AddVisualChild(adornmentsVisual);
            
            Focusable = true; FocusVisualStyle = null; ClipToBounds = true; SnapsToDevicePixels = true; UseLayoutRounding = true;
            // This view is the only owner of the visible viewport.
            WM.TextOptions.SetTextFormattingMode(this, WM.TextFormattingMode.Display);
            WM.TextOptions.SetTextRenderingMode(this, WM.TextRenderingMode.ClearType);
            WM.RenderOptions.SetBitmapScalingMode(this, WM.BitmapScalingMode.LowQuality);
            W.Automation.AutomationProperties.SetName(this, "游戏库");
            WpfUiLanguage.Property(this,W.Automation.AutomationProperties.NameProperty,"游戏库");
            GotKeyboardFocus += (_,_)=>
            {
                if(grid.tiles.Length==0 || !(bool)GetValue(WpfFocusCues.KeyboardInputProperty))return;
                if(!grid.tiles.Any(t=>SamePath(t.Game.ExePath,grid.selected)))grid.selected=grid.tiles[0].Game.ExePath;
                grid.keyboardFocus=true;RefreshFocus();
            };
            LostKeyboardFocus += (_,_)=>grid.ClearKeyboardFocus();
            MouseDown += (_, e) =>
            {
                if (e.ChangedButton is WI.MouseButton.XButton1 or WI.MouseButton.XButton2) return;
                StopWheelMotion();
                var point = Point(e.GetPosition(this));
                var button = e.ChangedButton == WI.MouseButton.Right ? MouseButtons.Right : MouseButtons.Left;
                grid.OnMouseDown(new(button, e.ClickCount, point.X, point.Y, 0));
                if (e.ClickCount == 2) grid.OnMouseDoubleClick(new(button, 2, point.X, point.Y, 0));
                e.Handled = true;
            };
            MouseUp += (_, e) =>
            {
                if (e.ChangedButton is WI.MouseButton.XButton1 or WI.MouseButton.XButton2) return;
                var point = Point(e.GetPosition(this));
                grid.OnMouseUp(new(e.ChangedButton == WI.MouseButton.Right ? MouseButtons.Right : MouseButtons.Left, 1, point.X, point.Y, 0));
                e.Handled = true;
            };
            MouseMove += (_, e) =>
            {
                if (pointerWindow?.IsActive == false) { ApplyPointerPosition(null); return; }
                var point = Point(e.GetPosition(this));
                int last=grid.hover;
                grid.OnMouseMove(new(e.LeftButton == WI.MouseButtonState.Pressed ? MouseButtons.Left : MouseButtons.None, 0, point.X, point.Y, 0));
                if(last!=grid.hover)UpdateNameTooltip(false);
                Cursor = grid.Cursor == Cursors.Hand ? WI.Cursors.Hand : WI.Cursors.Arrow;
            };
            MouseLeave += (_, _) => ApplyPointerPosition(null);
            MouseEnter += (_, _) => SchedulePointerCheck();
            LostMouseCapture += (_, _) => { ClearSelectionDrawing();grid.scrollDragging = false; grid.selecting = false; grid.boxScrollTimer?.Stop(); SchedulePointerCheck(); InvalidateVisual(); };
            PreviewMouseWheel += (_,_)=>grid.ClearKeyboardFocus();
            MouseWheel += (_, e) =>
            {
                ScrollWheel(e.Delta);
                e.Handled = true;
            };
            Loaded += (_, _) =>
            {
                grid.UpdatePresentation(grid.Font,grid.DeviceDpi);
                inputSource= W.PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
                inputSource?.RemoveHook(HorizontalWheel);inputSource?.AddHook(HorizontalWheel);
                AttachPointerWindow();
                AttachRunningAnimation();
            };
            Unloaded += (_, _) => {ClearSelectionDrawing();DetachPointerWindow();ResetHover();StopRunningAnimation();StopWheelMotion();tagPopup?.SetCurrentValue(System.Windows.Controls.Primitives.Popup.IsOpenProperty,false);inputSource?.RemoveHook(HorizontalWheel);inputSource=null;};
            IsVisibleChanged += (_, _) => { if (!IsVisible) {ResetHover();StopWheelMotion();StopRunningAnimation();}else {AttachRunningAnimation();SchedulePointerCheck();} };
            KeyDown += (_, e) =>
            {
                StopWheelMotion();
                var key = (Keys)WI.KeyInterop.VirtualKeyFromKey(e.Key == WI.Key.System ? e.SystemKey : e.Key);
                var args = new KeyEventArgs(key | Control.ModifierKeys); grid.OnKeyDown(args); e.Handled = args.Handled;
                if(args.Handled)UpdateNameTooltip(true);
            };
        }
        protected override void OnDpiChanged(W.DpiScale oldDpi,W.DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi,newDpi);
            grid.UpdatePresentation(grid.Font,(int)Math.Round(newDpi.PixelsPerInchX));
            InvalidateMeasure();
        }
        private IntPtr HorizontalWheel(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if(message!=0x020e||!IsVisible||!IsMouseOver||!grid.ShelfMode||!grid.HasScrollBar)return IntPtr.Zero;
            int delta=(short)((wParam.ToInt64()>>16)&0xffff);
            wheelMotion.Wheel(-delta,grid.WheelNotch());handled=true;return IntPtr.Zero;
        }
        internal void ScrollWheel(int delta)
        {
            wheelMotion.Wheel(delta, grid.WheelNotch());
        }
        internal void StopWheelMotion() => wheelMotion.Stop();
        private Point Point(W.Point point) => new((int)Math.Round(point.X * Scale), (int)Math.Round(point.Y * Scale));
        protected override W.Size MeasureOverride(W.Size availableSize)
        {
            if (!grid.ShelfMode) return base.MeasureOverride(availableSize);
            // The recent shelf is an auto-sized row. Its height must already
            // reflect this measure's width, including whether its scrollbar is
            // needed, rather than waiting for a later workspace refresh.
            double width = double.IsInfinity(availableSize.Width) ? grid.ViewportSize.Width / Scale : availableSize.Width;
            int pixels = Math.Max(1, (int)Math.Round(width * Scale));
            return new(Math.Max(0, width), grid.ShelfHeightForWidth(pixels) / Scale);
        }
        protected override W.Size ArrangeOverride(W.Size finalSize)
        {
            // Arrange precedes OnRender; SizeChanged is delivered afterwards.
            // Updating here avoids first painting the old viewport and queuing
            // a second render at each resize step.
            grid.SetNativeViewport(new(Math.Max(1, (int)Math.Round(finalSize.Width * Scale)), Math.Max(1, (int)Math.Round(finalSize.Height * Scale))));
            return finalSize;
        }
        protected override W.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new LibraryPeer(this);
        private sealed class LibraryPeer(WpfLibraryCanvas owner) : W.Automation.Peers.FrameworkElementAutomationPeer(owner)
        {
            protected override string GetClassNameCore() => "FusionGameLibrary";
            protected override string GetNameCore() => UiLanguage.Text("游戏库");
            protected override W.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => W.Automation.Peers.AutomationControlType.List;
        }
        protected override void OnRender(WM.DrawingContext dc)
        {
            using var timing = DesktopRenderMetrics.Measure("library-wpf");
            StaticRenderCount++;
            var p = grid.Palette;
            // Resolve shared text state once per canvas paint, rather than
            // querying the native font and constructing faces for each label.
            string family = grid.Font.FontFamily.Name;
            if (fontFamilyName != family)
            {
                var fontFamily = WpfDrawing.FontFamily(family);
                regularTypeface = new(fontFamily, W.FontStyles.Normal, W.FontWeights.Normal, W.FontStretches.Normal);
                boldTypeface = new(fontFamily, W.FontStyles.Normal, W.FontWeights.Bold, W.FontStretches.Normal);
                fontFamilyName = family;
            }
            presentation = HashCode.Combine(HashCode.Combine(p, family, grid.Font.SizeInPoints, Scale, UiLanguage.Current, CultureInfo.CurrentUICulture.Name, SoftwareCoverRaster, grid.ShowTags),grid.ShowNames,grid.ShowFrames,grid.RunningBorder);
            dc.DrawRectangle(Brush(p.Main), null, new W.Rect(RenderSize));
            if (grid.tiles.Length == 0)
            {
                var empty=grid.pageScrollEnabled?new W.Rect(0,(grid.pageLeadingHeight-grid.scrollOffset.Y)/Scale,grid.ContentViewport.Width/Scale,grid.PageContentHeight/Scale):new W.Rect(0,0,ActualWidth,ActualHeight);
                Text(dc, UiLanguage.Text(grid.EmptyText), empty, p.SecondaryText, center: true, multiline: true);
            }
            RenderCards(reuse:false);
        }

        internal bool TryRefreshCards()
        {
            // A model change calls InvalidateVisual, which also invalidates arrange.
            // Never let a scroll or image completion overtake that paint, a resize,
            // or a new set of tiles. Individual image changes replace tile records.
            if(!IsArrangeValid || !IsMeasureValid || grid.tiles.Length==0 ||
                paintedTiles!=grid.tiles || paintedViewport!=grid.ViewportSize)return false;
            RenderCards(reuse:true);
            return true;
        }

        private void RenderCards(bool reuse)
        {
            var visible = grid.VisibleTileIndices(grid.ContentViewport).ToArray();
            SyncCardLayers(visible,reuse);
            visibleCoverRasters.Clear();
            foreach(int index in visible)visibleCoverRasters.Add(drawings.GetValue(grid.tiles[index], _ => new TileDrawing()));
            foreach(int index in visible)
            {
                if(!cardLayers[index].NeedsPaint)continue;
                PaintCard(index);
                DrawRim(index);
            }
            UpdateRunningAnimation();
            UpdateSelectionDrawing();
            DrawScrollBar();
            // Decoding happens on the worker and is bounded to the viewport.
            grid.QueueTileImages();
            QueueCoverPrewarm();
        }
        internal void DrawScrollBar()
        {
            using var overlay=adornmentsVisual.RenderOpen();
            if (grid.HasScrollBar)
            {
                var p=grid.Palette;
                var thumb = Rect(grid.ScrollThumb); double thickness = grid.scrollDragging || grid.scrollHover ? 6 : 4;
                var ink = grid.ShelfMode ? new W.Rect(thumb.X, thumb.Y + (thumb.Height - thickness) / 2, thumb.Width, thickness)
                    : new W.Rect(thumb.X + (thumb.Width - thickness) / 2, thumb.Y, thickness, thumb.Height);
                overlay.DrawRoundedRectangle(Brush(Color.FromArgb(grid.scrollDragging ? 230 : grid.scrollHover ? 185 : 115, p.SecondaryText)), null, ink, thickness / 2, thickness / 2);
            }
        }
        private void DrawTileAt(WM.DrawingContext dc,int i,int presentation,LibraryBorderProfile profile)
        {
            var p=grid.Palette;
            var tile = grid.tiles[i]; var r = cardLayers[i].LocalBounds;
            var holder = drawings.GetValue(tile, _ => new TileDrawing());
            bool selected = grid.selection.Contains(tile.Game.Id), running = grid.runningPaths.Contains(tile.Game.ExePath);
            bool decorated=profile.HasColoredRim;
            int key = HashCode.Combine(HashCode.Combine(r.Width, r.Height, grid.Portrait, grid.ShelfMode, grid.ListMode, selected, running),
                HashCode.Combine(presentation,decorated,MaterialPadding(profile),profile.Rim!.InnerInset(profile.Mode),profile.Rim.InnerRadius(profile.Mode)));
            if (holder.Drawing is null || holder.Key != key)
            {
                var localBounds = new W.Rect(0, 0, r.Width, r.Height);
                holder.UsesCoverRaster = CachedCover(tile, holder, TileCoverBox(localBounds,profile),decorated);
                if (holder.UsesCoverRaster)
                {
                    var card = new WM.DrawingGroup();
                    using (var local = card.Open()) DrawCard(local, localBounds, selected, decorated);
                    card.Freeze(); holder.CardDrawing = card;
                }
                var drawing = new WM.DrawingGroup();
                holder.TagOverflow=W.Rect.Empty;
                using (var local = drawing.Open()) DrawTile(local, tile, localBounds, selected, profile, holder.UsesCoverRaster, i,holder);
                drawing.Freeze(); holder.Drawing = drawing; holder.Key = key;
            }
            TouchCover(holder);
            // The content stays inside the fixed inner metal edge; only the outside flows.
            var contentBounds=r;double contentRadius=12;
            if(decorated)
            {
                double inset=profile.Rim!.InnerInset(profile.Mode);
                contentBounds.Inflate(-inset,-inset);contentRadius=profile.Rim.InnerRadius(profile.Mode);
            }
            if(decorated && grid.ShowFrames)
            {
                // Fill beneath the antialiased join as well. The face and rim still
                // use the same inner contour at fractional display scales.
                double overlap=.5/Scale;
                var backing=contentBounds;backing.Inflate(overlap,overlap);
                dc.DrawRoundedRectangle(Brush(p.Secondary),null,backing,contentRadius+overlap,contentRadius+overlap);
            }
            dc.PushClip(new WM.RectangleGeometry(contentBounds,contentRadius,contentRadius));
            if (holder.UsesCoverRaster)
            {
                dc.DrawDrawing(holder.CardDrawing);
                DrawPlacedCover(dc, holder, r);
            }
            dc.DrawDrawing(holder.Drawing);

            DrawBatchSelection(dc,selected);
            dc.Pop();
            if(running||grid.screenPaths.Contains(tile.Game.ExePath))DrawStatus(dc,r,grid.screenPaths.Contains(tile.Game.ExePath));
        }
        private void DrawBatchSelection(WM.DrawingContext dc,bool selected)
        {
            if(!grid.BatchSelection)return;
            var p=grid.Palette;
            dc.DrawRoundedRectangle(Brush(selected?p.Accent:p.Main),Pen(selected?p.Accent:p.Border,1.5),new W.Rect(10,10,24,24),5,5);
            if(selected){dc.DrawLine(Pen(Color.White,2),new(15,22),new(20,27));dc.DrawLine(Pen(Color.White,2),new(20,27),new(29,17));}
        }
        private void DrawStatus(WM.DrawingContext dc,W.Rect bounds,bool screen)
        {
            var cover=CoverBox(new(0,0,bounds.Width,bounds.Height));
            var center=new W.Point(bounds.Left+24+(grid.BatchSelection?30:0),bounds.Top+(grid.ListMode?cover.Top:0)+24);
            if(screen)
            {
                var width=Math.Max(50,(grid.ListMode?bounds.Width:cover.Width)-18);
                ScreenActivityBadge.Draw(dc,new(bounds.Left+9,bounds.Top+9),width,12);
                return;
            }
            dc.DrawEllipse(Brush(Color.FromArgb(210,19,31,36)),null,center,6,6);
            dc.DrawEllipse(Brush(Color.FromArgb(55,197,104)),null,center,4,4);
        }
        private W.Rect CoverBox(W.Rect r) => grid.ListMode
            ? new W.Rect(6, (r.Height - grid.ListCoverHeight / Scale) / 2, grid.ListCoverWidth / Scale, grid.ListCoverHeight / Scale)
            : new W.Rect(grid.ShowFrames?5:0, grid.ShowFrames?5:0, Math.Max(1, r.Width - (grid.ShowFrames?10:0)), Math.Max(1, r.Width * (grid.Portrait ? 1.24 : .52) - (grid.ShowFrames?5:0)));
        private static double MaterialPadding(LibraryBorderProfile profile)
        {
            return profile.HasColoredRim && profile.Mode is (LibraryRunningBorder.SurfaceWave or LibraryRunningBorder.Sunlight)?profile.Rim!.InnerInset(profile.Mode)+6:0;
        }
        private W.Rect TileCoverBox(W.Rect r,LibraryBorderProfile profile)
        {
            var box=CoverBox(r);double padding=MaterialPadding(profile);
            if(!grid.ListMode && profile.HasColoredRim)
            {
                // Bleed the rectangular cover through the card clip. The rim's inner
                // contour alone rounds the corners; an extra inset leaves a strip.
                box=new W.Rect(0,0,r.Width,Math.Max(1,r.Width*(grid.Portrait?1.24:.52)));
            }
            // Keep native text/tag sizes. Reserve space inside the thicker new
            // rims by shortening the image, never by clipping the metadata.
            if(!grid.ListMode&&padding>0&&(grid.ShowNames||grid.ShowTags))box.Height=Math.Max(1,box.Height-Math.Max(0,padding-5));
            return box;
        }
        private void TouchCover(TileDrawing holder)
        {
            if (holder.CoverNode is not { } node || node.List is null) return;
            coverRasters.Remove(node); coverRasters.AddFirst(node);
        }
        private void ReleaseCover(TileDrawing holder)
        {
            if (holder.CoverNode is { } node) coverRasters.Remove(node);
            coverRasterBytes -= holder.CoverBytes;
            holder.CoverNode = null; holder.CoverBytes = 0; holder.CoverDrawing = null; holder.CoverBitmap = null; holder.CoverKey = null; holder.Drawing = null;
        }
        private void DrawPlacedCover(WM.DrawingContext dc, TileDrawing holder, W.Rect tileBounds)
        {
            var source = holder.CoverBitmap!;
            int x = (int)Math.Round(tileBounds.X * Scale) + (int)Math.Round(holder.CoverRasterBounds.X * Scale);
            int y = (int)Math.Round(tileBounds.Y * Scale) + (int)Math.Round(holder.CoverRasterBounds.Y * Scale);
            var bounds = new W.Rect(x / Scale, y / Scale, source.PixelWidth / Scale, source.PixelHeight / Scale);
            if (holder.CoverDrawing is null || holder.CoverPlacedBounds != bounds)
            {
                var drawing = new WM.DrawingGroup();
                WM.RenderOptions.SetBitmapScalingMode(drawing, WM.BitmapScalingMode.NearestNeighbor);
                var guidelines = new WM.GuidelineSet();
                guidelines.GuidelinesX.Add(bounds.Left); guidelines.GuidelinesX.Add(bounds.Right);
                guidelines.GuidelinesY.Add(bounds.Top); guidelines.GuidelinesY.Add(bounds.Bottom);
                drawing.GuidelineSet = guidelines;
                using (var local = drawing.Open()) local.DrawImage(source, bounds);
                drawing.Freeze(); holder.CoverDrawing = drawing; holder.CoverPlacedBounds = bounds;
            }
            dc.DrawDrawing(holder.CoverDrawing);
        }
        private bool CachedCover(LibraryTile tile, TileDrawing holder, W.Rect box, bool decorated, bool allowEviction = true)
        {
            if (!SoftwareCoverRaster || tile.Cover is null) return false;
            var p = grid.Palette;
            var key = new CoverRasterKey(tile.Cover, box, Scale, (grid.ShowFrames?p.Secondary:p.Main).ToArgb(), p.Control.ToArgb(), decorated && !grid.ListMode);
            if (holder.FailedCoverKey == key) return false;
            if (holder.CoverBitmap is null || holder.CoverKey != key)
            {
                // The cached region is image-only. Text remains native vector text.
                // Integer physical bounds preserve the original fractional crop
                // and rounded clip while permitting an exact1:1 image copy.
                int left = (int)Math.Floor(box.Left * Scale), top = (int)Math.Floor(box.Top * Scale);
                int width = (int)Math.Ceiling(box.Right * Scale) - left, height = (int)Math.Ceiling(box.Bottom * Scale) - top;
                long bytes = (long)width * height * 4;
                if (width < 1 || height < 1 || bytes > CoverRasterBudget / 2) return false;
                if (!allowEviction && coverRasterBytes - holder.CoverBytes + bytes > CoverRasterBudget) return false;
                ReleaseCover(holder);
                while (coverRasterBytes + bytes > CoverRasterBudget)
                {
                    var victim = coverRasters.Last;
                    while (victim is not null && visibleCoverRasters.Contains(victim.Value)) victim = victim.Previous;
                    if (victim is null) return false;
                    ReleaseCover(victim.Value);
                }
                var bounds = new W.Rect(left / Scale, top / Scale, width / Scale, height / Scale);
                var visual = new WM.DrawingVisual();
                WM.RenderOptions.SetBitmapScalingMode(visual, WM.BitmapScalingMode.LowQuality);
                using (var local = visual.RenderOpen())
                {
                    local.PushTransform(new WM.TranslateTransform(-bounds.X, -bounds.Y));
                    local.DrawRectangle(Brush(grid.ShowFrames?p.Secondary:p.Main), null, bounds);
                    local.PushClip(new WM.RectangleGeometry(box, key.SquareCorners?0:5, key.SquareCorners?0:5));
                    local.DrawRectangle(Brush(p.Control), null, box);
                    Image(local, tile.Cover, box, true);
                    local.Pop(); local.Pop();
                }
                WM.Imaging.RenderTargetBitmap bitmap;
                try
                {
                    bitmap = new(width, height, grid.DeviceDpi, grid.DeviceDpi, WM.PixelFormats.Pbgra32);
                    bitmap.Render(visual); bitmap.Freeze();
                }
                catch (Exception ex) when (ex is OutOfMemoryException or System.Runtime.InteropServices.COMException)
                {
                    // Only this optional raster resource failed. The original
                    // vector image remains available, and this key is not retried
                    // on every scroll frame.
                    holder.FailedCoverKey = key; return false;
                }
                holder.CoverBitmap = bitmap; holder.CoverRasterBounds = bounds; holder.CoverKey = key; holder.FailedCoverKey = null; holder.CoverBytes = bytes;
                holder.CoverNode = coverRasters.AddFirst(holder); coverRasterBytes += bytes;
            }
            TouchCover(holder); return true;
        }
        private void QueueCoverPrewarm()
        {
            if (coverPrewarmQueued || !SoftwareCoverRaster || !IsVisible || grid.IsDisposed) return;
            coverPrewarmQueued = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                coverPrewarmQueued = false;
                if (!IsVisible || grid.IsDisposed || !SoftwareCoverRaster) return;
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                var nearby = Rectangle.Inflate(grid.ContentViewport, grid.Cell.Width, grid.Cell.Height);
                foreach (int index in grid.VisibleTileIndices(nearby))
                {
                    var tile = grid.tiles[index]; if (tile.Cover is null) continue;
                    var holder = drawings.GetValue(tile, _ => new TileDrawing());
                    var r = Rect(grid.BoundsFor(index));
                    var profile=grid.BorderFor(tile.Game,grid.runningPaths.Contains(tile.Game.ExePath));
                    CachedCover(tile,holder,TileCoverBox(new(0,0,r.Width,r.Height),profile),profile.HasColoredRim,allowEviction:false);
                    if (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 3) break;
                }
            }));
        }
        private void DrawCard(WM.DrawingContext dc, W.Rect r, bool active, bool decorated)
        {
            var p = grid.Palette;
            // Decorated tiles already have a continuous face under their inner metal edge.
            // Painting a second full-size frame also rasterizes a pale outer silhouette.
            if (!decorated)
                dc.DrawRoundedRectangle(grid.ShowFrames?Brush(p.Secondary):WM.Brushes.Transparent,
                    active?Pen(p.Accent,2):grid.ShowFrames?Pen(p.Border):null, r, 12, 12);
        }
        private void DrawTile(WM.DrawingContext dc, LibraryTile tile, W.Rect r, bool active, LibraryBorderProfile profile, bool cachedCover, int index,TileDrawing holder)
        {
            if(!cachedCover)DrawCard(dc,r,active,profile.HasColoredRim);
            var layout=LayoutOf(tile,r,profile,index);
            var content=new CardContentMotion();
            DrawRetainedTile(dc,content,tile,layout,layout,index,cachedCover);
            holder.TagOverflow=content.TagOverflow;
        }
        private readonly Dictionary<(string, int), WM.Imaging.BitmapSource> icons = [];
        private void Icon(WM.DrawingContext dc, string key, W.Rect rect, Color color)
        {
            if (!icons.TryGetValue((key, color.ToArgb()), out var image)) icons[(key, color.ToArgb())] = image = WpfDrawing.Icon(key, color);
            dc.DrawImage(image, rect);
        }
        private static void Image(WM.DrawingContext dc, Bitmap bitmap, W.Rect box, bool crop)
        {
            var source = WpfDrawing.Image(bitmap);
            double ratio = crop ? Math.Max(box.Width / source.PixelWidth, box.Height / source.PixelHeight) : Math.Min(box.Width / source.PixelWidth, box.Height / source.PixelHeight);
            double width = source.PixelWidth * ratio, height = source.PixelHeight * ratio;
            dc.DrawImage(source, new(box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height));
        }
        private void Text(WM.DrawingContext dc, string text, W.Rect box, Color color, bool bold = false, bool center = false, bool multiline = false, double? size = null)
        {
            if (string.IsNullOrEmpty(text) || box.Width <= 0 || box.Height <= 0) return;
            var typeface = bold ? boldTypeface : regularTypeface;
            var formatted = new WM.FormattedText(text, CultureInfo.CurrentUICulture, W.FlowDirection.LeftToRight, typeface,
                size ?? grid.Font.SizeInPoints * 96 / 72, Brush(color), Scale)
            { MaxTextWidth = Math.Max(1, box.Width), Trimming = W.TextTrimming.CharacterEllipsis, TextAlignment = center ? W.TextAlignment.Center : W.TextAlignment.Left };
            if (!multiline) formatted.MaxLineCount = 1;
            dc.PushClip(new WM.RectangleGeometry(box));
            dc.DrawText(formatted, new(box.X, box.Y + Math.Max(0, (box.Height - formatted.Height) / 2)));
            dc.Pop();
        }
    }
}
