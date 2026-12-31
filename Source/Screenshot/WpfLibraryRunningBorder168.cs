using W=System.Windows;
using C=System.Windows.Controls;
using M=System.Windows.Media;
using T=System.Windows.Threading;
using System.Diagnostics;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private sealed partial class WpfLibraryCanvas
    {
        private readonly M.DrawingVisual runningVisual=new();
        private readonly List<MetalRim169> runningSurfaces=[];
        private readonly Dictionary<(string,LibraryRunningBorder),MaterialClock178> materialClocks=[];
        private W.Window? runningWindow;
        private readonly List<C.ScrollViewer> runningScrollParents=[];
        private C.ToolTip? keyboardName;
        private T.DispatcherTimer? nameTimer;
        private bool runningRendering;
        private TimeSpan lastRenderingTime;
        private readonly Dictionary<int,(MetalRim169? Normal,MetalRim169? Hover)> rims = [];
        private sealed record RimEntry(M.DrawingVisual Visual, string GameId, W.Rect Bounds,
            LibraryBorderProfile Profile, double Scale, bool Running, bool Selected, bool Batch, Color Accent,
            double CoverTop, MetalRim169? Surface)
        {
            internal ContourPlacement? WavePlacement;
        }
        internal long RimBuildCount {get;private set;}
        internal long RimRenderCount { get; private set; }
        internal bool RunningAnimationActive=>runningRendering;
        internal long RunningFrameCount {get;private set;}
        internal long StaticRenderCount {get;private set;}
        internal double RunningFrameWorkMilliseconds {get;private set;}
        internal void AttachRunningAnimation()
        {
            var window=W.Window.GetWindow(this);
            if(runningWindow!=window){if(runningWindow is not null)runningWindow.StateChanged-=RunningWindowChanged;runningWindow=window;if(window is not null)window.StateChanged+=RunningWindowChanged;}
            foreach(var parent in runningScrollParents)parent.ScrollChanged-=RunningViewportChanged;
            runningScrollParents.Clear();
            if(grid.PauseRunningWhenClipped)
                for(var parent=M.VisualTreeHelper.GetParent(this);parent is not null;parent=M.VisualTreeHelper.GetParent(parent))
                    if(parent is C.ScrollViewer scroll){runningScrollParents.Add(scroll);scroll.ScrollChanged+=RunningViewportChanged;}
            UpdateRunningAnimation();
        }
        private void RunningWindowChanged(object? sender,EventArgs e)=>UpdateRunningAnimation();
        private void RunningViewportChanged(object sender,C.ScrollChangedEventArgs e)=>UpdateRunningAnimation();
        private bool InRunningViewport()
        {
            if(!grid.PauseRunningWhenClipped)return true;
            if(ActualWidth<=0||ActualHeight<=0)return false;
            var bounds=new W.Rect(RenderSize);
            for(var parent=M.VisualTreeHelper.GetParent(this);parent is not null;parent=M.VisualTreeHelper.GetParent(parent))
                if(parent is C.ScrollContentPresenter viewport)
                {
                    var visible=TransformToAncestor(viewport).TransformBounds(bounds);
                    if(!visible.IntersectsWith(new W.Rect(viewport.RenderSize)))return false;
                }
            return true;
        }
        internal void UpdateRunningAnimation()
        {
            bool visible=IsVisible&&IsLoaded&&!grid.IsDisposed&&runningWindow?.WindowState!=W.WindowState.Minimized&&InRunningViewport();
            bool animate=visible&&runningSurfaces.Any(x=>x.Animated);
            if(animate==runningRendering)return;
            runningRendering=animate;
            if(animate)M.CompositionTarget.Rendering+=AdvanceRunningSurface;
            else {M.CompositionTarget.Rendering-=AdvanceRunningSurface;foreach(var surface in runningSurfaces)surface.Clock?.Pause();}
        }
        private void AdvanceRunningSurface(object? sender,EventArgs args)
        {
            if(!IsVisible||grid.IsDisposed||runningWindow?.WindowState==W.WindowState.Minimized){UpdateRunningAnimation();return;}
            if(args is M.RenderingEventArgs frame){if(lastRenderingTime==frame.RenderingTime)return;lastRenderingTime=frame.RenderingTime;}
            long started=Stopwatch.GetTimestamp();
            double time=started/(double)Stopwatch.Frequency;
            // Only retained border brushes/curves change. Covers/text/layout stay cached.
            AdvanceMaterials(time);
            RunningFrameCount++;
            RunningFrameWorkMilliseconds+=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        internal void AdvanceMaterials(double time)
        {
            foreach(var surface in runningSurfaces)if(surface.Animated)surface.Update(time);
        }
        internal void StopRunningAnimation()
        {
            if(runningRendering)M.CompositionTarget.Rendering-=AdvanceRunningSurface;
            runningRendering=false;nameTimer?.Stop();if(keyboardName is not null)keyboardName.IsOpen=false;
            foreach(var clock in materialClocks.Values)clock.Pause();
            if(grid.IsDisposed)materialClocks.Clear();
            foreach(var parent in runningScrollParents)parent.ScrollChanged-=RunningViewportChanged;
            runningScrollParents.Clear();
            if(runningWindow is not null)runningWindow.StateChanged-=RunningWindowChanged;runningWindow=null;
        }
        private void RebuildRunningOverlay()
        {
            var visible=grid.VisibleTileIndices(grid.ContentViewport).ToHashSet();
            foreach(int index in rims.Keys.Where(i=>!visible.Contains(i)).ToArray()) RemoveSurface(index);
            foreach(int index in visible) if(HasCardLayers(index)) DrawRim(index);
            UpdateRunningAnimation();
        }

        private void RemoveSurface(int index)
        {
            if(!rims.Remove(index,out var entries))return;
            DetachSurface(entries.Normal);
            DetachSurface(entries.Hover);
        }
        private void DetachSurface(MetalRim169? surface)
        {
            if(surface is null)return;
            runningSurfaces.Remove(surface);
            // Two faces can share a material clock while they crossfade.
            if(surface.Clock is {} clock && !runningSurfaces.Exists(s=>ReferenceEquals(s.Clock,clock)))clock.Pause();
        }
        private void SyncRimClocks(CardVisual layer)
        {
            // Both visual trees were prepared at layout. While blending, advance
            // both visible materials; retire the outgoing clock only at the endpoint.
            bool fading=layer.Progress!=layer.Target;
            var normal=(!layer.HasHoverRim || fading || layer.Target==0)?layer.NormalMaterial?.Surface:null;
            var hover=(layer.HasHoverRim && (fading || layer.Target==1))?layer.HoverMaterial?.Surface:null;
            rims.TryGetValue(layer.Index,out var old);
            if(ReferenceEquals(normal,old.Normal) && ReferenceEquals(hover,old.Hover))return;
            if(normal!=null && !ReferenceEquals(normal,old.Normal))runningSurfaces.Add(normal);
            if(hover!=null && !ReferenceEquals(hover,old.Hover))runningSurfaces.Add(hover);
            if(!ReferenceEquals(normal,old.Normal))DetachSurface(old.Normal);
            if(!ReferenceEquals(hover,old.Hover))DetachSurface(old.Hover);
            if(normal is null && hover is null)rims.Remove(layer.Index);
            else rims[layer.Index]=(normal,hover);
            RimRenderCount++;
            UpdateRunningAnimation();
        }
        private void DrawRim(int index)
        {
            var layer=CardLayers(index);
            bool running=grid.runningPaths.Contains(layer.Tile.Game.ExePath);
            var normal=grid.BorderFor(layer.Tile.Game,running);
            var hover=grid.BorderFor(layer.Tile.Game,running,true);
            layer.HasHoverRim=normal!=hover;
            PrepareRim(layer,normal,running,false);
            if(layer.HasHoverRim)PrepareRim(layer,hover,running,true);
            using(var mark=layer.SelectionMark.RenderOpen())
            {
                if(!grid.BatchSelection && grid.selection.Contains(layer.Tile.Game.Id))
                {
                    var box=layer.LocalBounds;var tick=new W.Rect(box.Right-29,box.Top+9,20,20);
                    mark.DrawRoundedRectangle(Brush(grid.Palette.Accent),null,tick,5,5);
                    mark.DrawLine(Pen(Color.White,2),new(tick.X+5,tick.Y+10),new(tick.X+9,tick.Y+14));
                    mark.DrawLine(Pen(Color.White,2),new(tick.X+9,tick.Y+14),new(tick.X+16,tick.Y+6));
                }
            }
            PrepareCardShadow(layer);
            SwitchFace(layer);
            SyncRimClocks(layer);
        }

        private RimEntry PrepareRim(CardVisual layer, LibraryBorderProfile profile, bool running, bool alternate)
        {
            bool selected = grid.selection.Contains(layer.Tile.Game.Id);
            var box = layer.LocalBounds;
            double coverTop = grid.ListMode ? CoverBox(new(0,0,box.Width,box.Height)).Top : 0;
            var entry = alternate ? layer.HoverMaterial : layer.NormalMaterial;
            if (entry is not null && entry.Bounds == box && entry.Profile == profile && entry.Scale == Scale &&
                entry.Running == running && entry.Selected == selected && entry.Batch == grid.BatchSelection &&
                entry.Accent == grid.Palette.Accent && entry.CoverTop == coverTop) return entry;

            var visual = alternate ? layer.HoverRim : layer.Rim;
            entry = BuildRim(new(visual, layer.Tile.Game.Id, box, profile, Scale, running, selected,
                grid.BatchSelection, grid.Palette.Accent, coverTop, null));
            if (alternate) layer.HoverMaterial = entry;
            else layer.NormalMaterial = entry;
            return entry;
        }
        private RimEntry BuildRim(RimEntry entry)
        {
            using var dc=entry.Visual.RenderOpen();
            var profile=entry.Profile;
            if(!profile.HasVisibleEffect)return entry;
            MaterialClock178? clock=null;
            if(profile.Mode is LibraryRunningBorder.SurfaceWave or LibraryRunningBorder.Sunlight)
            {
                var identity=(entry.GameId,profile.Mode);
                if(!materialClocks.TryGetValue(identity,out clock))materialClocks[identity]=clock=new();
            }
            var box=entry.Bounds;
            var surface=new MetalRim169(box,ColorTranslator.FromHtml(profile.EffectColor),profile.Mode,
                profile.Rim,clock,entry.Scale,entry.Running,entry.Batch,entry.CoverTop);
            entry=entry with{Surface=surface};
            if(surface.HasMovingEdge)
            {
                var drawing=new M.DrawingGroup();
                using(var wave=drawing.Open())surface.DrawBorder(wave);
                entry.WavePlacement=new ContourPlacement(drawing,box,box,OuterContour(profile));
                dc.DrawDrawing(entry.WavePlacement.Drawing);
            }
            else surface.DrawBorder(dc);
            surface.DrawGlass(dc);
            RimBuildCount++;
            return entry;
        }

        private static void ApplyRimTransition(CardVisual layer,double blend)
        {
            if(layer.NormalMaterial is not {} normal)return;
            var hover=layer.HasHoverRim && layer.HoverMaterial is {} alternate?alternate:normal;
            var outside=TransitionOutside(normal.Profile,hover.Profile,blend);
            var inside=MixContours(ContentContour(normal.Profile),ContentContour(hover.Profile),blend);
            var box=layer.LocalBounds;
            var outerBox=outside.Bounds(box);var innerBox=inside.Bounds(box);
            Place(normal);
            if(hover!=normal)Place(hover);
            // A selection mark belongs to a game, even while two materials are fading.
            if(normal.Selected && !normal.Batch)
                SetOpacity(layer.SelectionMark,normal.Profile.HasVisibleEffect || hover.Profile.HasVisibleEffect?1:0);
            void Place(RimEntry entry)
            {
                entry.Surface?.SetFaceContours(outerBox,outside.Radius,innerBox,inside.Radius);
                entry.WavePlacement?.Move(outside);
            }
        }

        internal void RefreshRunningAppearance()=>RebuildRunningOverlay();
        private void UpdateNameTooltip(bool keyboard)
        {
            if(keyboardName?.IsOpen==true)HideName(this,EventArgs.Empty);
            int index=keyboard?Array.FindIndex(grid.tiles,t=>SamePath(t.Game.ExePath,grid.selected)):grid.hover;
            if(index<0||index>=grid.tiles.Length){ToolTip=null;return;}
            var tile=grid.tiles[index];
            var alternate=tile.AlternateName;
            if(grid.ShowNames&&(grid.ListMode||alternate.Length==0)){ToolTip=null;return;}
            string name=tile.Game.Name+(alternate.Length>0?"\n"+alternate:"");
            ToolTip=name;
            if(!keyboard)return;
            keyboardName??=new(){PlacementTarget=this,Placement=System.Windows.Controls.Primitives.PlacementMode.Relative};
            var bounds=grid.BoundsFor(index);keyboardName.Content=name;keyboardName.HorizontalOffset=bounds.Left/Scale;keyboardName.VerticalOffset=Math.Max(0,bounds.Top/Scale);keyboardName.IsOpen=true;
            nameTimer??=new(){Interval=TimeSpan.FromSeconds(2)};nameTimer.Tick-=HideName;nameTimer.Tick+=HideName;nameTimer.Stop();nameTimer.Start();
        }
        private void HideName(object? sender,EventArgs e){nameTimer?.Stop();if(keyboardName is not null)keyboardName.IsOpen=false;}
    }
}
