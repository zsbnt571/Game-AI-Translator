using ScreenshotTranslationUiTester.CorePipelineV2;

namespace ScreenshotTranslationUiTester;

internal static class ScreenshotOriginalMarkers
{
    // Mark only the preview copy, outside the text box when room permits.
    // Never put the untranslated source into the accepted translation cache.
    internal static void Draw(Bitmap image,CorePipelineDocument document)
    {
        Graphics? g=null;
        try
        {
            foreach(var block in document.VisualBlocks)
            {
                if(!document.Translations.TryGetValue(block.BlockId,out var state)||state.State!=BlockTranslationState.Failed)continue;
                var area=Rectangle.Intersect(Rectangle.Ceiling(block.Bounds),new Rectangle(Point.Empty,image.Size));
                if(area.IsEmpty||area.Width<=0||area.Height<=0)continue;
                int x=area.Left>=6?area.Left-6:Math.Min(image.Width-3,area.Right+2);
                int height=Math.Min(20,area.Height);
                g??=Graphics.FromImage(image);
                g.FillRectangle(Brushes.Black,x-1,area.Top-1,5,height+2);
                g.FillRectangle(Brushes.Orange,x,area.Top,3,height);
            }
        }
        finally{g?.Dispose();}
    }
}
