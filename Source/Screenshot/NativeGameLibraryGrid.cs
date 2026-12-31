namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid:ILibraryGridSession
{
    private LibraryTile[] tiles=[];
    private string? selected;
    private int hover=-1;
    private bool keyboardFocus;
    private LibraryCardHover.Effect HoverEffect=LibraryCardHover.Get(null);
    private HashSet<string> runningPaths=new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> screenPaths=new(StringComparer.OrdinalIgnoreCase);
    internal void UpdateScreens(IEnumerable<string> paths)
    {
        var next=paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(!screenPaths.SetEquals(next)){screenPaths=next;Invalidate();}
    }
    public void UpdateRunning(IEnumerable<string> paths){var next=paths.ToHashSet(StringComparer.OrdinalIgnoreCase);if(!runningPaths.SetEquals(next)){runningPaths=next;Invalidate();wpfCanvas?.UpdateRunningAnimation();}}
    public bool ShelfMode {get;set;}
    public bool Portrait {get;set;}=true;
    public int CoverWidth {get;set;}=158;
    public bool ListMode {get;private set;}
    public void SetListMode(bool value){ListMode=value;ScrollToStart();Reflow();Invalidate();}
    public event Action<RecentGame>? GameSelected;
    public event Action<RecentGame>? GameActivated;
    public event Action<RecentGame,Point>? ContextRequested;
    public string EmptyText {get;set;}="把游戏拖到这里\n或点击右上角“导入游戏”";
    internal NativeGameLibraryGrid(){InitializeWpfCanvas();}
    public void SetTiles(LibraryTile[] next,string? selectedPath,Func<RecentGame,(Bitmap? Cover,Bitmap? Icon)>? loader=null){var old=tiles;RetainTileImages(next,loader);tiles=next;if(!BatchSelection)selected=selectedPath;int oldSelectionCount=selection.Count;selection.IntersectWith(next.Select(t=>t.Game.Id));foreach(var tile in old)tile.Dispose();Reflow();Invalidate();if(oldSelectionCount!=selection.Count)SelectionChanged?.Invoke();}
    public void SelectPath(string? path){if(BatchSelection||SamePath(selected,path))return;selected=path;Invalidate();}
    private int S(int n)=>(int)Math.Round(n*DeviceDpi/96f);
    // Reserve a stable scrollbar lane so appearing/disappearing scrollbars cannot
    // change the column count. Share remaining pixels across columns, not a blank strip.
    private int GridWidth=>Math.Max(1,ViewportSize.Width-S(16+HorizontalInset*2));
    // Beyond the normal window width, spend some extra space on the artwork
    // and the rest on more games. Keep each user's four density settings.
    private int ResponsiveWidth(int preference, int viewportWidth)
    {
        double extra = Math.Max(0, viewportWidth * 96d / DeviceDpi - 1100);
        double scale = 1 + Math.Min(.32, extra / 2500);
        return (int)Math.Round(S(preference) * scale);
    }
    private int Columns=>ListMode?1:ShelfMode?Math.Max(1,tiles.Length):Math.Max(1,(GridWidth+S(12))/(ResponsiveWidth(LibraryCoverSizes.Normalize(CoverWidth),GridWidth)+S(12)));
    private int ListWidth=>GridWidth;
    private bool CoverOnlyList=>ListMode&&!ShowNames&&!ShowFrames&&!ShowTags;
    private int ListCoverWidth=>Math.Min(Math.Max(S(72),ListWidth-S(180)),(int)Math.Round(S(LibraryCoverSizes.ListWidths[LibraryCoverSizes.IndexFor(CoverWidth)])*Math.Clamp(ListWidth/(double)S(1200),.9,1.2)));
    private int ListCoverHeight=>(int)Math.Round(ListCoverWidth*9d/16);
    private int ShelfCellWidth(int viewportWidth)=>Math.Min(Math.Max(1,viewportWidth-S(16+HorizontalInset*2)),ResponsiveWidth(LibraryCoverSizes.ShelfWidths[LibraryCoverSizes.IndexFor(CoverWidth)],viewportWidth));
    // The icon and title share one line. Engine information lives in the tag strip.
    private double CardNameHeight=>Math.Max(24,fontPixelHeight*96d/DeviceDpi+1);
    private int CoverCellHeight(int width)=>(int)(width*(Portrait?1.24f:.52f))+(ShowNames?(int)Math.Ceiling((CardNameHeight+12)*DeviceDpi/96d):(ShowTags||ShowFrames?S(6):0))+CardTagHeight;
    private Size Cell=>CellFor(Columns);
    private Size CellFor(int columns)
    {
        int width=ShelfMode?ShelfCellWidth(ViewportSize.Width):ListMode?ListWidth:Math.Max(1,(GridWidth-(columns-1)*S(12))/columns);
        return new(width,ListMode?Math.Max(ListCoverHeight+S(12),fontPixelHeight*3+S(24)):CoverCellHeight(width));
    }
    private int ShelfContentWidthForCell(int cellWidth)=>S(4+HorizontalInset*2)+tiles.Length*cellWidth+Math.Max(0,tiles.Length-1)*S(12);
    private int ShelfContentWidth=>ShelfContentWidthForCell(Cell.Width);
    public int ShelfContentHeight=>ShelfHeightForWidth(ViewportSize.Width);
    private int ShelfHeightForWidth(int viewportWidth)
    {
        if(tiles.Length==0)return S(64);
        int width=ShelfCellWidth(viewportWidth);
        return CoverCellHeight(width)+S(6)+(ShelfContentWidthForCell(width)>viewportWidth?S(12):0);
    }
    private Rectangle BoundsFor(int i)
    {
        if(ListMode){EnsureListRows();return new(S(2+HorizontalInset),S(3)+listStarts[i]+(pageScrollEnabled?pageLeadingHeight:0)-scrollOffset.Y,CoverOnlyList?ListCoverWidth+S(12):ListWidth,listHeights[i]);}
        int columns=Columns;
        return CardBounds(i,columns,CellFor(columns));
    }
    private Rectangle CardBounds(int i,int columns,Size c)
    {
        int column=i%columns;
        int remainder=ShelfMode?0:Math.Max(0,GridWidth-(columns-1)*S(12)-columns*c.Width);
        return new(S(2+HorizontalInset)+column*(c.Width+S(12))+Math.Min(column,remainder)-scrollOffset.X,
            S(3)+(i/columns)*(c.Height+S(12))+(pageScrollEnabled?pageLeadingHeight:0)-scrollOffset.Y,c.Width+(column<remainder?1:0),c.Height);
    }
    private void Reflow(){resizeAnchor=null;pageHeaderResizeAnchor=null;UpdateScrollRange();wpfCanvas?.InvalidateMeasure();Invalidate();NotifyPageScroll();RefreshPointerPosition();}

    private int Hit(Point point){if(!ContentViewport.Contains(point))return -1;if(wpfCanvas?.HitRetainedCard(point) is int hit && hit>=-1)return hit;foreach(int i in VisibleTileIndices(ContentViewport))if(BoundsFor(i).Contains(point))return i;return -1;}
    private void OnMouseMove(MouseEventArgs e){if(activateOnRelease&&(Math.Abs(e.X-pressedPoint.X)>S(5)||Math.Abs(e.Y-pressedPoint.Y)>S(5)))activateOnRelease=false;if(selecting){UpdateBoxSelection(e.Location);return;}if(MoveScroll(e.Location))return;var i=Hit(e.Location);PointerHover(i,e.Location);}
    private void OnMouseLeave(EventArgs e){PointerHover(-1,Point.Empty);if(scrollHover){scrollHover=false;wpfCanvas?.DrawScrollBar();}}
    private void PointerHover(int index,Point point)
    {
        ClearKeyboardFocus();
        SyncPointerHover(index,point);
    }
    private void SyncPointerHover(int index,Point point)
    {
        if (WpfFluencyRecorder.Enabled && index >= 0)
            WpfFluencyRecorder.Mark(HoverEffect.FollowsPointer ? FluencyAction.CardTilt : FluencyAction.CardHover);
        int previous=hover;
        hover=index;
        Cursor=index>=0?Cursors.Hand:Cursors.Default;
        wpfCanvas?.PointerHover(previous,index,point);
    }
    private void ClearKeyboardFocus()
    {
        if(!keyboardFocus)return;
        keyboardFocus=false;
        wpfCanvas?.RefreshFocus();
    }
    private int pressedTile=-1;
    private Point pressedPoint;
    private bool activateOnRelease;
    private void OnMouseDown(MouseEventArgs e)
    {
        pressedTile=-1;activateOnRelease=false;
        if(e.Button is not (MouseButtons.Left or MouseButtons.Right))return;
        ClearKeyboardFocus();Focus();if(BeginScroll(e))return;int i=Hit(e.Location);
        if(e.Button==MouseButtons.Right){if(BatchSelection)return;if(i>=0&&!selection.Contains(tiles[i].Game.Id)&&selection.Count>0)ClearSelection();return;}
        if(i<0){BeginBoxSelection(e.Location,Control.ModifierKeys);return;}
        pressedTile=i;pressedPoint=e.Location;
        activateOnRelease=!BatchSelection&&Control.ModifierKeys==Keys.None&&e.Clicks==1;
        SelectIndex(i,Control.ModifierKeys);
    }
    private void OnMouseUp(MouseEventArgs e)
    {
        bool activate=activateOnRelease;activateOnRelease=false;
        if(selecting&&e.Button==MouseButtons.Left){UpdateBoxSelection(e.Location);EndBoxSelection();return;}
        if(EndScroll())return;int i=Hit(e.Location);
        if(!BatchSelection&&e.Button==MouseButtons.Left&&i>=0)
        {
            if(wpfCanvas?.OpenTagOverflow(i,e.Location)==true)return;
            if(activate&&i==pressedTile&&Control.ModifierKeys==Keys.None&&Math.Abs(e.X-pressedPoint.X)<=S(5)&&Math.Abs(e.Y-pressedPoint.Y)<=S(5))GameActivated?.Invoke(tiles[i].Game);
        }
        if(!BatchSelection&&e.Button==MouseButtons.Right&&i>=0)ContextRequested?.Invoke(tiles[i].Game,e.Location);
    }
    private void OnMouseDoubleClick(MouseEventArgs e) { } // First release already opened details.

    private void OnKeyDown(KeyEventArgs e)
    {
        if(selecting && e.KeyCode==Keys.Escape){EndBoxSelection();ClearSelection();e.Handled=e.SuppressKeyPress=true;return;}
        if(tiles.Length==0){if(pageScrollEnabled&&e.KeyCode is Keys.Home or Keys.End){SetScrollValue(e.KeyCode==Keys.Home?0:scrollMaximum);e.Handled=e.SuppressKeyPress=true;}return;}if(e.Control&&e.KeyCode==Keys.A){SelectAllVisible();e.Handled=e.SuppressKeyPress=true;return;}if(e.KeyCode==Keys.Escape){ClearSelection();e.Handled=true;return;}
        int i=Array.FindIndex(tiles,x=>StringComparer.OrdinalIgnoreCase.Equals(x.Game.ExePath,selected));
        if(BatchSelection&&i>=0&&e.KeyCode is Keys.Enter or Keys.Space){SelectIndex(i,Keys.Control);e.Handled=e.SuppressKeyPress=true;return;}
        if(i>=0&&e.KeyCode==Keys.Enter){GameActivated?.Invoke(tiles[i].Game);e.Handled=e.SuppressKeyPress=true;return;}
        if(!BatchSelection&&i>=0&&(e.KeyCode==Keys.Apps||e.Shift&&e.KeyCode==Keys.F10)){var r=BoundsFor(i);ContextRequested?.Invoke(tiles[i].Game,new(r.Left+S(20),r.Top+S(20)));e.Handled=e.SuppressKeyPress=true;return;}
        int page=Math.Max(1,(ShelfMode?ViewportSize.Width:ViewportSize.Height)/(ShelfMode?Cell.Width:Cell.Height))*(ShelfMode?1:Columns);
        int n=e.KeyCode switch{Keys.Left=>i-1,Keys.Right=>i+1,Keys.Up=>i-Columns,Keys.Down=>i+Columns,Keys.Home=>0,Keys.End=>tiles.Length-1,Keys.PageUp=>i-page,Keys.PageDown=>i+page,_=>i};
        if(e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown)
        {n=Math.Clamp(n,0,tiles.Length-1);keyboardFocus=true;if(n!=i){if(BatchSelection&&(e.Modifiers&Keys.Shift)==0){selected=tiles[n].Game.ExePath;Invalidate();}else SelectIndex(n,e.Modifiers);}if(pageScrollEnabled&&e.KeyCode is Keys.Home or Keys.End)SetScrollValue(e.KeyCode==Keys.Home?0:scrollMaximum);else EnsureTileVisible(n);wpfCanvas?.RefreshFocus();e.Handled=e.SuppressKeyPress=true;}
    }
    public void Dispose(){if(!IsDisposed){IsDisposed=true;wpfCanvas?.ResetHover();wpfCanvas?.StopRunningAnimation();wpfCanvas?.StopWheelMotion();ResetTileImages(null);DisposeInactiveImages();boxScrollTimer?.Stop();foreach(var tile in tiles)tile.Dispose();tiles=[];}}
}
