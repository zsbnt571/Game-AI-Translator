namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private HashSet<string> selection=new(StringComparer.Ordinal);
    private HashSet<string> boxBefore=[];
    private HashSet<string> nextBoxSelection=new(StringComparer.Ordinal);
    private int selectionAnchor=-1;
    private bool plainAnchor;
    private bool selecting;
    private Point boxStart,boxPointer;
    private Rectangle selectionBox;
    private System.Windows.Threading.DispatcherTimer? boxScrollTimer;
    private static bool SamePath(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    public RecentGame[] SelectedGames=>tiles.Where(t=>selection.Contains(t.Game.Id)).Select(t=>t.Game).ToArray();
    internal bool BatchSelection { get; private set; }
    internal event Action? SelectionChanged;
    internal void SetBatchSelection(bool enabled)
    {
        if (BatchSelection == enabled) return;
        BatchSelection = enabled; ClearSelection();
    }
    internal void ClearSelection() { selection.Clear(); selectionAnchor = -1; plainAnchor=false; Invalidate(); SelectionChanged?.Invoke(); }
    internal void SelectAllVisible() { SelectionInteractionStarted?.Invoke();selection = tiles.Select(t => t.Game.Id).ToHashSet(); Invalidate(); SelectionChanged?.Invoke(); }
    public void SelectIndex(int index,Keys modifiers)
    {
        if(index<0||index>=tiles.Length)return;
        SelectionInteractionStarted?.Invoke();
        if(plainAnchor && (modifiers&Keys.Control)!=0 && selection.Count==0 &&
            selectionAnchor>=0 && selectionAnchor<tiles.Length && selectionAnchor!=index)
            selection.Add(tiles[selectionAnchor].Game.Id);
        plainAnchor=!BatchSelection && modifiers==Keys.None;
        if((modifiers&Keys.Shift)!=0&&selectionAnchor>=0&&selectionAnchor<tiles.Length)
        {if((modifiers&Keys.Control)==0)selection.Clear();for(int i=Math.Min(index,selectionAnchor);i<=Math.Max(index,selectionAnchor);i++)selection.Add(tiles[i].Game.Id);}
        else if(BatchSelection||(modifiers&Keys.Control)!=0){if(!selection.Add(tiles[index].Game.Id))selection.Remove(tiles[index].Game.Id);selectionAnchor=index;}
        else if((modifiers&Keys.Shift)!=0){selection.Clear();selection.Add(tiles[index].Game.Id);selectionAnchor=index;}
        else{selection.Clear();selectionAnchor=index;}
        selected=tiles[index].Game.ExePath;Invalidate();SelectionChanged?.Invoke();if(!BatchSelection)GameSelected?.Invoke(tiles[index].Game);
    }
    private void BeginBoxSelection(Point point,Keys modifiers)
    {
        SelectionInteractionStarted?.Invoke();
        plainAnchor=false;
        boxBefore=(modifiers&Keys.Control)!=0?new(selection):[];
        selection=new(boxBefore);boxStart=new(point.X+scrollOffset.X,point.Y+scrollOffset.Y);boxPointer=point;
        selecting=true;Capture=true;selectionBox=Rectangle.Empty;
        boxScrollTimer??=new(){Interval=TimeSpan.FromMilliseconds(40)};boxScrollTimer.Tick-=BoxScrollTick;boxScrollTimer.Tick+=BoxScrollTick;boxScrollTimer.Start();Invalidate();SelectionChanged?.Invoke();
    }
    internal void ParentScrolledWhileSelecting(int physicalDelta)
    {
        if(selecting && physicalDelta!=0)UpdateBoxSelection(new Point(boxPointer.X,boxPointer.Y+physicalDelta));
    }
    internal void EndBoxSelection()
    {
        if (!selecting) return;
        selecting = false;
        selectionBox = Rectangle.Empty;
        wpfCanvas?.ClearSelectionDrawing();
        boxScrollTimer?.Stop();
        Capture = false;
        Invalidate();
    }
    private void BoxScrollTick(object? sender,EventArgs e)
    {
        if(!selecting){boxScrollTimer?.Stop();return;}
        int position=ShelfMode?boxPointer.X:boxPointer.Y,extent=ShelfMode?ContentViewport.Width:ContentViewport.Height;
        int step=position<S(18)?-S(16):position>extent-S(18)?S(16):0;
        if(step!=0)SetScrollValue(ScrollValue+step);
    }
    private void UpdateBoxSelection(Point point)
    {
        boxPointer=point;var end=new Point(point.X+scrollOffset.X,point.Y+scrollOffset.Y);
        var box=Rectangle.FromLTRB(Math.Min(boxStart.X,end.X),Math.Min(boxStart.Y,end.Y),Math.Max(boxStart.X,end.X),Math.Max(boxStart.Y,end.Y));
        selectionBox=new(box.X-scrollOffset.X,box.Y-scrollOffset.Y,box.Width,box.Height);
        nextBoxSelection.Clear();
        nextBoxSelection.UnionWith(boxBefore);
        // Include offscreen rows crossed during auto-scroll. For a line or point,
        // use one pixel to find candidates and preserve the exact hit test.
        var scan=selectionBox;
        bool line=scan.Width==0||scan.Height==0;
        if(line){scan.Width=Math.Max(1,scan.Width);scan.Height=Math.Max(1,scan.Height);}
        foreach(int i in VisibleTileIndices(scan))
            if(!line||selectionBox.IntersectsWith(BoundsFor(i)))nextBoxSelection.Add(tiles[i].Game.Id);
        bool changed=!selection.SetEquals(nextBoxSelection);
        if(changed)(selection,nextBoxSelection)=(nextBoxSelection,selection);
        RefreshVisibleCards();
        if(changed)SelectionChanged?.Invoke();
    }

}
