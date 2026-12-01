using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed partial class NativeGameLibraryGrid
{
    private sealed partial class WpfLibraryCanvas
    {
        private C.Primitives.Popup? tagPopup;
        private void DrawTags(M.DrawingContext dc, LibraryTagLayout layout, double x, double y)
        {
            var p = grid.Palette;
            foreach (var chip in layout.Chips)
            {
                var bounds = chip.Bounds; bounds.Offset(x, y);
                dc.DrawRoundedRectangle(Brush(p.Main), Pen(p.Border), bounds, 5, 5);
                Text(dc, chip.Text, new(bounds.X + 8, bounds.Y + 3, Math.Max(1, bounds.Width - 16), Math.Max(1, bounds.Height - 6)),
                    chip.Tag?.Group == "rating" ? p.Accent : p.Text, size: grid.TagFontSize);
            }
        }
        internal bool OpenTagOverflow(int index, Point point)
        {
            if(!grid.ShowTags)return false;
            var tile=grid.tiles[index];
            if(!drawings.TryGetValue(tile,out var drawing))return false;
            var overflow=cardLayers.TryGetValue(index,out var layer)&&layer.ContentMotion is {} moving
                ?moving.TagOverflow:drawing.TagOverflow;
            if(overflow.IsEmpty)return false;
            var tileBounds=Rect(grid.BoundsFor(index));
            var local=LogicalPoint(index,point);
            if(!overflow.Contains(new W.Point(local.X-tileBounds.X,local.Y-tileBounds.Y)))return false;
            tagPopup?.SetCurrentValue(C.Primitives.Popup.IsOpenProperty,false);
            var tags=new WpfGameTags();tags.SetTags(tile.DisplayTags,grid.Palette);
            var content=new C.StackPanel();
            content.Children.Add(new C.TextBlock{Text=UiLanguage.Text("全部标签"),FontWeight=W.FontWeights.SemiBold,Foreground=Brush(grid.Palette.Text)});
            content.Children.Add(new C.ScrollViewer{Content=tags,MaxHeight=320,VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=C.ScrollBarVisibility.Disabled});
            tagPopup=new(){PlacementTarget=this,Placement=C.Primitives.PlacementMode.MousePoint,StaysOpen=false,AllowsTransparency=true};
            var close=WpfThemeResources.Button("关闭",null,()=>tagPopup.IsOpen=false);close.Margin=new(0,10,0,0);content.Children.Add(close);
            tagPopup.Child=new C.Border{Child=content,Width=Math.Min(380,Math.Max(230,ActualWidth-24)),Padding=new(14),CornerRadius=new(8),BorderThickness=new(1),BorderBrush=Brush(grid.Palette.Border),Background=Brush(grid.Palette.Main)};
            tagPopup.Resources.MergedDictionaries.Add(WpfThemeResources.Create());WpfThemeResources.Apply(tagPopup.Resources,grid.Palette);
            tagPopup.IsOpen=true;close.Focus();return true;
        }
    }
}
