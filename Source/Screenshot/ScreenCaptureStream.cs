using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
namespace ScreenshotTranslationUiTester;

internal sealed record ScreenPixels(Bitmap Image,Size Canvas,Point Origin,DateTime CheckedUtc):IDisposable
{
    public void Dispose()=>Image.Dispose();
}

// One foreground run, one process. A cancelled read invalidates the entire
// pipe. No interrupted payload can be consumed by a subsequent sample.
internal sealed class ScreenCaptureStream(CoverTarget target,ScreenSampleLog log):IDisposable
{
    private readonly GameWindowCover.CaptureJob job=new();
    private readonly Process process=new();
    private BinaryReader? input;
    private long sequence;
    private void Open()
    {
        string path=Path.Combine(AppContext.BaseDirectory,"tools","cover-capture","FusionCoverCapture.exe");
        var info=new ProcessStartInfo(path){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            RedirectStandardInput=true,RedirectStandardOutput=true,WorkingDirectory=Path.GetDirectoryName(path)!};
        info.ArgumentList.Add(target.Window.ToInt64().ToString());info.ArgumentList.Add(target.ProcessId.ToString());
        info.ArgumentList.Add(target.ExePath);info.ArgumentList.Add(target.StartedUtcTicks.ToString());
        info.ArgumentList.Add("--screen-session");
        process.StartInfo=info;
        if(!process.Start())throw new IOException();
        if(!job.Assign(process.Handle)){try{process.Kill();}catch{}throw new IOException();}
        input=new(new BufferedStream(process.StandardOutput.BaseStream,128*1024));
        process.StandardInput.WriteLine("GO");
    }

    internal async Task<ScreenPixels> ReadAsync(long sample,Rectangle area,CancellationToken token)
    {
        await GameWindowCover.CaptureGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            long start=Stopwatch.GetTimestamp();
            token.ThrowIfCancellationRequested();
            if(!ScreenTranslationConnection.IsForeground(target))throw new IOException();
            if(input==null)Open();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(7000);
            using var cancel=timeout.Token.Register(job.Dispose);
            try
            {
                process.StandardInput.WriteLine(FormattableString.Invariant($"{sample} {area.X} {area.Y} {area.Width} {area.Height}"));
                var pipe=input!;
                if(pipe.ReadInt64()!=sample)throw new InvalidDataException();
                var stamp=new DateTime(pipe.ReadInt64(),DateTimeKind.Utc);
                var seq=pipe.ReadInt64();
                var canvas=new Size(pipe.ReadInt32(),pipe.ReadInt32());
                var rect=new Rectangle(pipe.ReadInt32(),pipe.ReadInt32(),pipe.ReadInt32(),pipe.ReadInt32());
                int helperMs=pipe.ReadInt32();
                if(canvas.Width is <=0 or >8192||canvas.Height is <=0 or >8192||(long)canvas.Width*canvas.Height>32_000_000||
                    rect!=(area.IsEmpty?new Rectangle(Point.Empty,canvas):area)||rect.IsEmpty||!new Rectangle(Point.Empty,canvas).Contains(rect)||
                    seq<sequence||seq<=0)throw new InvalidDataException();
                var bmp=new Bitmap(rect.Width,rect.Height,PixelFormat.Format32bppPArgb);
                try
                {
                    var bits=bmp.LockBits(new(Point.Empty,rect.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppPArgb);
                    try
                    {
                        var row=new byte[rect.Width*4];
                        for(int y=0;y<rect.Height;y++)
                        {
                            pipe.BaseStream.ReadExactly(row);
                            Marshal.Copy(row,0,bits.Scan0+y*bits.Stride,row.Length);
                        }
                    }
                    finally{bmp.UnlockBits(bits);}
                    timeout.Token.ThrowIfCancellationRequested();
                    log.Write(sample,"capture",$"canvas={canvas.Width}x{canvas.Height} rect={rect.X},{rect.Y},{rect.Width},{rect.Height} stream={process.Id} border=system seq={seq} idle={seq==sequence} helperMs={helperMs} totalMs={ScreenSampleLog.Ms(start)} matched={ScreenTranslationConnection.IsForeground(target)}");
                    sequence=seq;
                    return new(bmp,canvas,rect.Location,stamp);
                }
                catch{bmp.Dispose();throw;}
            }
            catch(Exception)when(timeout.IsCancellationRequested)
            {
                token.ThrowIfCancellationRequested();
                throw new TimeoutException();
            }
        }
        finally{GameWindowCover.CaptureGate.Release();}
    }
    public void Dispose()
    {
        job.Dispose();input?.Dispose();process.Dispose();
    }
}
