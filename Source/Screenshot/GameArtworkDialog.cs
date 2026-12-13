using System.Drawing.Drawing2D;
using System.Net.Http;

namespace ScreenshotTranslationUiTester;

internal sealed partial class ArtworkCropPreview:Control
{
    private Bitmap? image;
    internal double Aspect {get;set;}=16d/9;
    private float zoom=1,centerX=.5f,centerY=.5f;
    private Point? dragging;
    internal ArtworkCropPreview(){DoubleBuffered=true;TabStop=true;Cursor=Cursors.Hand;AccessibleName="图片裁剪预览，可拖动位置并用滚轮缩放";UiLanguage.Bind(this);}
    internal void SetImage(Bitmap? value){var old=image;image=value;old?.Dispose();zoom=1;centerX=centerY=.5f;Invalidate();}
    internal bool HasImage=>image is not null;
    internal RectangleF CropRectangle()
    {
        if(image is null)return RectangleF.Empty;double aspect=Aspect>0?Aspect:(double)image.Width/image.Height;
        float w=image.Width,h=(float)(w/aspect);if(h>image.Height){h=image.Height;w=(float)(h*aspect);}w/=zoom;h/=zoom;
        return new(Math.Clamp(image.Width*centerX-w/2,0,image.Width-w),Math.Clamp(image.Height*centerY-h/2,0,image.Height-h),w,h);
    }
    internal Bitmap Export(int maxSide)
    {
        if(image is null)throw new InvalidOperationException("请先选择图片。");var crop=CropRectangle();var scale=Math.Min(1f,maxSide/Math.Max(crop.Width,crop.Height));
        var result=new Bitmap(Math.Max(1,(int)(crop.Width*scale)),Math.Max(1,(int)(crop.Height*scale)));
        using var g=Graphics.FromImage(result);g.Clear(UiTheme.Current.Secondary);g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.DrawImage(image,new Rectangle(0,0,result.Width,result.Height),crop,GraphicsUnit.Pixel);return result;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var p=UiTheme.Current;e.Graphics.Clear(p.Control);var bounds=Rectangle.Inflate(ClientRectangle,-12,-12);
        if(image is null){WorkspaceDrawing.Text(e.Graphics,UiLanguage.Text("选择图片后在这里预览"),Font,bounds,p.SecondaryText,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);return;}
        var crop=CropRectangle();var dest=WorkspaceDrawing.Fit(new(Math.Max(1,(int)crop.Width),Math.Max(1,(int)crop.Height)),bounds);
        e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;e.Graphics.DrawImage(image,dest,crop,GraphicsUnit.Pixel);using var pen=new Pen(p.Accent,2);e.Graphics.DrawRectangle(pen,dest);
    }
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button==MouseButtons.Left){Focus();dragging=e.Location;Capture=true;}}
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(dragging is not { } old||image is null)return;centerX=Math.Clamp(centerX-(e.X-old.X)/(float)Math.Max(1,Width)/zoom,0,1);centerY=Math.Clamp(centerY-(e.Y-old.Y)/(float)Math.Max(1,Height)/zoom,0,1);dragging=e.Location;Invalidate();}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);dragging=null;Capture=false;}
    protected override void OnMouseWheel(MouseEventArgs e){base.OnMouseWheel(e);zoom=Math.Clamp(zoom+(e.Delta>0?.15f:-.15f),1,5);Invalidate();}
    protected override void Dispose(bool disposing){if(disposing)image?.Dispose();base.Dispose(disposing);}
}
