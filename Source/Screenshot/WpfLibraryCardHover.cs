using System.Diagnostics;
using W = System.Windows;
using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private sealed partial class WpfLibraryCanvas
    {
        private readonly M.ContainerVisual cardsViewport=new(), cardsVisual=new(), raisedVisual=new();
        private readonly M.DrawingVisual adornmentsVisual=new();
        private readonly Dictionary<int,CardVisual> cardLayers=[];
        private readonly HashSet<int> movingCards=[];
        private readonly List<int> movingFrame=[];
        private bool hoverRendering;
        private Point lastHoverPoint;
        private int presentation, focusedIndex=-1;
        private sealed class CardVisual : M.ContainerVisual
        {
            internal readonly int Index;
            internal readonly LibraryTile Tile;
            internal readonly M.DrawingVisual Shadow=new(), Body=new(), Frame=new(), Rim=new(), Focus=new();
            internal readonly M.DrawingVisual SelectionMark=new();
            internal readonly M.DrawingVisual Backing=new(){Opacity=0};
            internal CardShadowPair? Shadows;
            internal readonly M.DrawingVisual HoverRim=new(), HoverOutline=new();
            internal bool HasHoverRim, HasHoverOutline;
            internal CardContentMotion? ContentMotion;
            internal RimEntry? NormalMaterial, HoverMaterial;
            internal readonly M.MatrixTransform Motion=new();
            internal CardPerspective? Perspective;
            internal W.Rect Bounds;
            // All drawing, projection and rim geometry is local to this card.
            // Raised cards follow the viewport, other cards move as one surface.
            internal W.Rect LocalBounds => new(Bounds.Size);
            internal W.Vector ViewOffset=>new(Bounds.X,Bounds.Y);
            internal W.Vector ContentOffset;
            internal void Place()
            {
                var offset=Raised?ViewOffset:ContentOffset;
                if(Offset!=offset)Offset=offset;
            }
            internal bool NeedsPaint, Selected;
            internal double Progress, From, Target, X, Y, FromX, FromY, TargetX, TargetY, EntryPhase;
            internal long Started;
            internal bool Raised, EntryPending;
            internal CardVisual(int index,LibraryTile tile)
            {
                Index=index;Tile=tile;
                Children.Add(Shadow); Children.Add(Backing); Children.Add(Frame); Children.Add(Body); Children.Add(Rim); Children.Add(HoverOutline); Children.Add(HoverRim); Children.Add(SelectionMark); Children.Add(Focus);
                Transform=Motion;
            }
        }
        protected override int VisualChildrenCount=>3;
        protected override M.Visual GetVisualChild(int index)=>index switch
        {0=>cardsViewport,1=>localRaised,2=>adornmentsVisual,_=>throw new ArgumentOutOfRangeException(nameof(index))};
        private CardVisual CardLayers(int index)=>cardLayers[index];
        private bool HasCardLayers(int index)=>cardLayers.ContainsKey(index);
        private readonly HashSet<int> visibleCards=new();
        private readonly List<int> staleCards=new();
        private void SyncCardLayers(int[] visible,bool reuse)
        {
            paintedScroll=grid.scrollOffset;paintedViewport=grid.ViewportSize;paintedTiles=grid.tiles;
            SetViewportClip(cardsViewport,Rect(grid.ContentViewport));
            cardsVisual.Offset=new(-paintedScroll.X/Scale,-paintedScroll.Y/Scale);
            if (overlay == null) SetViewportClip(raisedVisual,Rect(grid.ContentViewport));
            else SyncOverlay();
            visibleCards.Clear();
            foreach(int index in visible)visibleCards.Add(index);
            staleCards.Clear();
            foreach(var (index,layer) in cardLayers)
                if(!visibleCards.Contains(index) || !ReferenceEquals(layer.Tile,grid.tiles[index]))staleCards.Add(index);
            foreach(int index in staleCards)
            {
                var layer=cardLayers[index];
                (layer.Raised?raisedVisual:cardsVisual).Children.Remove(layer);
                RemoveSurface(index);
                movingCards.Remove(index);cardLayers.Remove(index);
            }
            foreach(int index in visible)
            {
                if(!cardLayers.TryGetValue(index,out var layer))
                {
                    cardLayers[index]=layer=new(index,grid.tiles[index]);cardsVisual.Children.Add(layer);
                }
                var physical=grid.BoundsFor(index);
                var bounds=Rect(physical);
                bool selected=grid.selection.Contains(layer.Tile.Game.Id);
                layer.NeedsPaint=!reuse || layer.Bounds.Size!=bounds.Size || selected!=layer.Selected;
                layer.Selected=selected;
                layer.Bounds=bounds;
                layer.ContentOffset=new((physical.X+paintedScroll.X)/Scale,(physical.Y+paintedScroll.Y)/Scale);
                layer.Place();
                if(layer.NeedsPaint || layer.Target!=0 || layer.Progress!=0 || grid.IsBorderHovered(index))
                {
                    SetMotionTarget(index);
                    PoseCard(layer);
                }
            }
            RefreshFocus();
            StopHoverIfIdle();
        }
        private static void SetViewportClip(M.ContainerVisual target,W.Rect bounds)
        {
            if(target.Clip is M.RectangleGeometry previous && previous.Rect==bounds)return;
            var clip=new M.RectangleGeometry(bounds);clip.Freeze();target.Clip=clip;
        }
        private void SetRaised(CardVisual layer,bool raised)
        {
            if(layer.Raised==raised)return;
            (layer.Raised?raisedVisual:cardsVisual).Children.Remove(layer);
            (raised?raisedVisual:cardsVisual).Children.Add(layer);
            layer.Raised=raised;
            layer.Place();
            if (raised) SyncOverlay();
        }
        private Point paintedScroll;
        private Size paintedViewport;
        private LibraryTile[]? paintedTiles;
        internal int HitRetainedCard(Point point)
        {
            if(paintedTiles!=grid.tiles||paintedScroll!=grid.scrollOffset||paintedViewport!=grid.ViewportSize)return -2;
            int top=RaisedHit(point);
            if(top>=0)return top;
            var local=new W.Point(point.X/Scale,point.Y/Scale);
            foreach(var layer in cardLayers.Values)
                if(layer.Perspective is not { Active:true } && layer.Bounds.Contains(local))return layer.Index;
            return -1;
        }
        internal int RaisedHit(Point point)
        {
            var local=new W.Point(point.X/Scale,point.Y/Scale);
            for(int n=raisedVisual.Children.Count-1;n>=0;n--)
            {
                var layer=(CardVisual)raisedVisual.Children[n];
                if(layer.Progress<=0 || !layer.Bounds.Contains(Untransform(layer,local)))continue;
                return layer.Index;
            }
            return -1;
        }
        internal W.Point LogicalPoint(int index,Point point)
        {
            var local=new W.Point(point.X/Scale,point.Y/Scale);
            return cardLayers.TryGetValue(index,out var layer)?Untransform(layer,local):local;
        }
        private static W.Point Untransform(CardVisual layer,W.Point point)
        {
            point-=layer.ViewOffset;
            var matrix=layer.Motion.Matrix;
            if(!matrix.IsIdentity){matrix.Invert();point=matrix.Transform(point);}
            return (layer.Perspective is {Active:true} plane ? plane.Unproject(point) : point)+layer.ViewOffset;
        }
        internal long CardPaintCount {get;private set;}
        private void PaintCard(int index)
        {
            var layer=CardLayers(index);
            bool running=grid.runningPaths.Contains(layer.Tile.Game.ExePath);
            var normal=grid.BorderFor(layer.Tile.Game,running);
            var hover=grid.BorderFor(layer.Tile.Game,running,true);
            var idleContour=ContentContour(normal);var hotContour=ContentContour(hover);
            bool different=idleContour!=hotContour || normal.HasColoredRim!=hover.HasColoredRim ||
                MaterialPadding(normal)!=MaterialPadding(hover);
            layer.ContentMotion=different?PrepareMovingContent(layer,normal,hover,running):null;
            using(var body=layer.Body.RenderOpen())
            using(var frame=layer.Frame.RenderOpen())
            {
                if(layer.ContentMotion is {} content)
                {
                    body.DrawDrawing(content.Body);
                    frame.DrawDrawing(content.Frame);
                }
                else DrawTileAt(body,index,presentation,normal);
            }
            CardPaintCount++;
            layer.HasHoverOutline=grid.borderPreferences.DarkenHoverFrame && !hover.HasColoredRim &&
                grid.ShowFrames && !grid.selection.Contains(layer.Tile.Game.Id);
            using(var dc=layer.HoverOutline.RenderOpen())
                if(layer.HasHoverOutline)
                {
                    if(layer.ContentMotion?.Outside is {} edge)
                    {
                        dc.DrawGeometry(null,Pen(grid.Palette.SecondaryText),edge);
                    }
                    else dc.DrawRoundedRectangle(null,Pen(grid.Palette.SecondaryText),layer.LocalBounds,12,12);
                }
            SwitchFace(layer);
        }
        private static Contour ContentContour(LibraryBorderProfile profile) => profile.HasColoredRim
            ? new(profile.Rim!.InnerInset(profile.Mode),profile.Rim.InnerRadius(profile.Mode)) : new(0,12);

        private void SwitchFace(CardVisual layer)
        {
            double blend=layer.Progress;
            layer.ContentMotion?.Apply(blend);
            ApplyRimTransition(layer,blend);
            SetOpacity(layer.Rim,layer.HasHoverRim?1-blend:1);
            SetOpacity(layer.HoverRim,layer.HasHoverRim?blend:0);
            SetOpacity(layer.HoverOutline,layer.HasHoverOutline?blend:0);
            SetShadowBlend(layer,blend);
        }
        private static void SetOpacity(M.DrawingVisual visual,double opacity)
        {
            if(visual.Opacity!=opacity)visual.Opacity=opacity;
        }
        internal void RefreshFocus()
        {
            if(cardLayers.TryGetValue(focusedIndex,out var previous))
                using(previous.Focus.RenderOpen()){}
            focusedIndex=-1;
            if(!grid.keyboardFocus)return;
            foreach(var (index,layer) in cardLayers)
            {
                if(!SamePath(layer.Tile.Game.ExePath,grid.selected))continue;
                focusedIndex=index;
                var bounds=layer.LocalBounds;bounds.Inflate(-4,-4);
                var focus=new M.Pen(Brush(grid.Palette.Accent),2){DashStyle=M.DashStyles.Dash};focus.Freeze();
                using var dc=layer.Focus.RenderOpen();
                dc.DrawRoundedRectangle(null,focus,bounds,9,9);
                break;
            }
        }
        internal void PointerHover(int previous,int index,Point point)
        {
            lastHoverPoint=point;
            if(previous!=index)
            {
                if(previous>=0)SetMotionTarget(previous);
                if(index>=0)SetMotionTarget(index,pointerEntry:true);
            }
            else if(index>=0 && grid.HoverEffect.FollowsPointer)SetMotionTarget(index);
        }
        internal void RefreshPointerCard(int index)
        {
            SetMotionTarget(index);
        }
        private void SetMotionTarget(int index,bool pointerEntry=false)
        {
            var point=lastHoverPoint;
            if(grid.simulatedHover&&index==0&&grid.hover!=0 && cardLayers.TryGetValue(index,out var sample))
                point=new((int)((sample.Bounds.X+sample.Bounds.Width*.75)*Scale),(int)((sample.Bounds.Y+sample.Bounds.Height*.30)*Scale));
            TargetHover(index,grid.IsBorderHovered(index),point,pointerEntry);
        }
        private void TargetHover(int index,bool active,Point point,bool pointerEntry)
        {
            if(!cardLayers.TryGetValue(index,out var layer))return;
            // A pointer can cross several tiles before the next frame. No frame
            // has sampled this tile yet, so it needs no trailing fade or layer.
            if(!active && layer.EntryPending)
            {
                FinishHover(layer);
                StopHoverIfIdle();
                return;
            }
            var effect=grid.HoverEffect;
            bool motion=effect.Id!=LibraryCardHover.None;
            if(!motion && !layer.HasHoverRim && layer.ContentMotion==null && !layer.HasHoverOutline)
            {
                if(layer.Progress!=0 || layer.Target!=0 || layer.Raised)FinishHover(layer);
                return;
            }
            double x=0,y=0;
            if(active && effect.FollowsPointer)
            {
                var bounds=layer.Bounds;
                x=Math.Clamp(2*(point.X/Scale-bounds.Left)/Math.Max(1,bounds.Width)-1,-1,1);
                y=Math.Clamp(2*(point.Y/Scale-bounds.Top)/Math.Max(1,bounds.Height)-1,-1,1);
            }
            int target=active?1:0;
            if(layer.Target==target && layer.TargetX==x && layer.TargetY==y)return;
            // The lift has an easing clock. Pointer tracking only updates the angle
            // sampled on the next composition frame and must never restart that clock.
            layer.TargetX=x;layer.TargetY=y;
            if(layer.Target!=target)
            {
                layer.From=layer.Progress;
                layer.FromX=layer.X-x*layer.Progress;
                layer.FromY=layer.Y-y*layer.Progress;
                layer.Target=target;layer.Started=Stopwatch.GetTimestamp();
                // Give a new pointer entry a small visible pose (~4% of travel)
                // in this input pass. Keep the full duration for the remaining
                // curve. A reversal must start exactly at its current pose.
                layer.EntryPhase=pointerEntry && active && layer.From==0 ? .125 : 0;
                SyncRimClocks(layer);
                if(active && motion)
                {
                    SetRaised(layer,true);
                    if(raisedVisual.Children[raisedVisual.Children.Count-1]!=layer)
                    {raisedVisual.Children.Remove(layer);raisedVisual.Children.Add(layer);}
                }
                if(layer.EntryPhase>0)SampleHover(layer,layer.EntryPhase,entering:true);
            }
            movingCards.Add(index);
            if(!hoverRendering && IsLoaded && IsVisible)
            {M.CompositionTarget.Rendering+=HoverFrame;hoverRendering=true;}
        }
        private void HoverFrame(object? sender,EventArgs e)=>AdvanceHover(Stopwatch.GetTimestamp());
        private void AdvanceHover(long now)
        {
            SyncOverlay();
            movingFrame.Clear();
            movingFrame.AddRange(movingCards);
            foreach(int index in movingFrame)
            {
                var layer=cardLayers[index];
                double t=Math.Clamp(Stopwatch.GetElapsedTime(layer.Started,now).TotalMilliseconds/LibraryCardHover.DurationMs,0,1);
                SampleHover(layer,layer.EntryPhase+(1-layer.EntryPhase)*t);
                if(t>=1)
                {
                    movingCards.Remove(index);
                    if(layer.Progress==0)SetRaised(layer,false);
                    SyncRimClocks(layer);
                }
            }
            StopHoverIfIdle();
        }
        private void SampleHover(CardVisual layer,double t,bool entering=false)
        {
            layer.EntryPending=entering;
            // A moving glyph or rim edge changes pixel coverage even very close
            // to its endpoint. Ease its acceleration to zero on arrival as well.
            double smooth=t*t*(3-2*t);
            if(layer.ContentMotion!=null)
            {
                // Keep the ordinary first-frame response, then give the moving
                // geometry progressively gentler deceleration at the far end.
                double gentle=t*t*t*(10+t*(6*t-15));
                smooth+=(gentle-smooth)*t;
                // At sub-pixel coverage precision use the exact end geometry;
                // WPF may otherwise choose different antialias samples for it.
                const double coverageStep=1d/4096;
                if(1-smooth<coverageStep)smooth=1;
            }
            double previous=layer.Progress;
            layer.Progress=layer.From+(layer.Target-layer.From)*smooth;
            if(layer.Progress!=previous)SwitchFace(layer);
            // The input pass only starts the 2D lift, shadow and rim. Build a
            // perspective surface on the composition frame using the most recent
            // direction. A tile crossed between frames never needs a 3D surface.
            // On reversal, continue from the angle that was actually presented.
            layer.X=entering?0:layer.TargetX*layer.Progress+layer.FromX*(1-smooth);
            layer.Y=entering?0:layer.TargetY*layer.Progress+layer.FromY*(1-smooth);
            PoseCard(layer);
        }
        private void PoseCard(CardVisual layer)
        {
            if(layer.Progress<=0 || grid.HoverEffect.Id==LibraryCardHover.None)
            {
                layer.Perspective?.Hide(layer);
                if(!layer.Motion.Matrix.IsIdentity)layer.Motion.Matrix=M.Matrix.Identity;
                if(layer.Shadow.Opacity!=0)layer.Shadow.Opacity=0;
                if(layer.Backing.Opacity!=0)layer.Backing.Opacity=0;
                return;
            }
            var bounds=layer.LocalBounds;
            var pose=grid.HoverEffect.PoseAt(layer.Progress,layer.X,layer.Y);
            var center=new W.Point(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
            var matrix=M.Matrix.Identity;
            matrix.Translate(-center.X,-center.Y);matrix.Append(pose.Transform);matrix.Translate(center.X,center.Y);
            if(layer.Motion.Matrix!=matrix)layer.Motion.Matrix=matrix;
            if(grid.HoverEffect.FollowsPointer && (Math.Abs(layer.X)>.000001 || Math.Abs(layer.Y)>.000001))
            {
                if(layer.Perspective is not { Active:true })MakePerspectiveRoom(layer);
                (layer.Perspective??=new(this)).Show(layer,layer.X*LibraryCardHover.TiltYawDegrees,layer.Y*LibraryCardHover.TiltPitchDegrees);
            }
            else layer.Perspective?.Hide(layer);
            if(layer.Shadow.Opacity!=pose.Shadow)layer.Shadow.Opacity=pose.Shadow;
            double backing=pose.Shadow>0 && !grid.ShowFrames?1:0;
            if(layer.Backing.Opacity!=backing)layer.Backing.Opacity=backing;
        }
        internal long PerspectiveLimitCount {get;private set;}
        private void MakePerspectiveRoom(CardVisual entering)
        {
            // Only the tile under the pointer (or the preview sample) can enter.
            // Among departing planes the earliest departure finishes first.
            int active=0;
            CardVisual? oldest=null;
            foreach(CardVisual layer in raisedVisual.Children)
            {
                if(layer==entering || layer.Perspective is not { Active:true })continue;
                active++;
                if(layer.Target==0 && (oldest is null || layer.Started<oldest.Started))oldest=layer;
            }
            if(active<3 || oldest is null)return;
            PerspectiveLimitCount++;
            FinishHover(oldest);
        }
        private void FinishHover(CardVisual layer)
        {
            movingCards.Remove(layer.Index);
            layer.EntryPending=false;
            layer.EntryPhase=layer.From=layer.Target=layer.Progress=layer.X=layer.Y=layer.FromX=layer.FromY=layer.TargetX=layer.TargetY=0;
            SwitchFace(layer);
            PoseCard(layer);
            SetRaised(layer,false);
            SyncRimClocks(layer);
        }
        private void StopHoverIfIdle()
        {
            if(movingCards.Count!=0||!hoverRendering)return;
            M.CompositionTarget.Rendering-=HoverFrame;hoverRendering=false;
        }
        internal void ResetHover()
        {
            movingCards.Clear();StopHoverIfIdle();
            foreach(var layer in cardLayers.Values)
                if(layer.Raised || layer.Progress!=0 || layer.Target!=0)FinishHover(layer);
            grid.hover=-1;
        }
    }
}
