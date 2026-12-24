using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed record ScreenTranslationBlock(string Source,RectangleF Bounds);
internal sealed record ScreenTranslationFrame(CoverTarget Target,Size Pixels,Rectangle WindowBounds,
    ScreenTranslationBlock[] Blocks,DateTime CapturedUtc,long Sample=0);

// This adapter has no native write permission. It can only publish screen text
// after an explicit manual request, independently of the native bridge.
internal sealed class ScreenTranslationConnection : IGameDataConnection
{
    internal readonly ScreenSampleLog Trace=new();
    private readonly string exe;
    private readonly string ocrMode;
    private readonly ApiSettings settings;
    private readonly OcrRuntimeManager ocr;
    private readonly CancellationTokenSource lifetime=new();
    private readonly object gate=new();
    private CancellationTokenSource? capture;
    private Task? worker;
    private volatile bool enabled,connected=true;
    private ScreenTranslationFrame? frame;
    private volatile ScreenTranslationFrame? sampling;
    internal ScreenTranslationFrame? IndicatorFrame()
    {
        var active=sampling;
        return active is not null&&IsForeground(active.Target)&&BoundsOf(active.Target)==active.WindowBounds
            ?active with{CapturedUtc=DateTime.UtcNow}:null;
    }
    private string status="正在准备屏幕翻译…";
    private int epoch=1;

    [DllImport("user32.dll")]private static extern uint GetDpiForWindow(nint hwnd);
    private int disposed;
    internal ScreenTranslationFrame? Frame=>System.Threading.Volatile.Read(ref frame);
    internal string Status=>System.Threading.Volatile.Read(ref status);
    public bool Connected=>connected&&!lifetime.IsCancellationRequested;
    internal ScreenTranslationConnection(string exe,ApiSettings settings)
    {
        this.exe=exe;this.settings=ApiSettingsSnapshot.Copy(settings);
        var tracker=new GameSourceLanguageTracker(exe);
        ocrMode=OcrRecognitionLanguages.Mode(settings,tracker.LastDeclared?tracker.Locale:null);
        ocr=new(AppContext.BaseDirectory,new OcrService());
    }
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("dwmapi.dll")]private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out NativeRect rectangle,int size);
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
    internal static bool IsForeground(CoverTarget target)=>GetForegroundWindow()==target.Window&&GameLibraryWindowIdentity.Matches(target);
    internal static bool IsFresh(DateTime capturedUtc,DateTime now)=>now>=capturedUtc&&now-capturedUtc<TimeSpan.FromSeconds(8);
    internal static bool CanDisplay(ScreenTranslationFrame frame)=>frame.Pixels.Width>0&&frame.Pixels.Height>0&&!frame.WindowBounds.IsEmpty&&IsFresh(frame.CapturedUtc,DateTime.UtcNow)
        &&IsForeground(frame.Target)&&frame.WindowBounds==BoundsOf(frame.Target);
    private static Rectangle BoundsOf(CoverTarget target)
    {
        if(DwmGetWindowAttribute(target.Window,9,out var r,Marshal.SizeOf<NativeRect>())!=0)return Rectangle.Empty;
        return Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
    }
    public Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();if(!Connected)throw new IOException("屏幕翻译会话已结束。");
        object reply;
        switch(request["op"]?.GetValue<string>())
        {
            case "translationPrepare":
                lock(gate){if(!Connected)throw new IOException("屏幕翻译会话已结束。");enabled=false;epoch++;capture?.Cancel();Clear();}
                reply=new{epoch};break;
            case "translationEnable":
                lock(gate){if(!Connected)throw new IOException("屏幕翻译会话已结束。");enabled=true;StartWorker();}reply=new{enabled=true};break;
            case "translationDisable":
                lock(gate){if(!Connected)throw new IOException("屏幕翻译会话已结束。");enabled=false;epoch++;capture?.Cancel();Clear();}
                reply=new{restored=true,restorePending=0};break;
            case "translationPoll":
                if(enabled)StartWorker();
                var current=Frame;
                string[] texts=enabled&&current is not null&&CanDisplay(current)?current.Blocks.Select(b=>b.Source).Distinct().ToArray():[];
                if(current!=null)Trace.Offer(current,texts.Length);
                reply=new{epoch,texts=Array.Empty<string>(),readOnlyTexts=texts,displayOnly=true,
                    runtimeWarning=System.Threading.Volatile.Read(ref status)};break;
            case "translationCatalog":reply=new{total=0,skipped=0,next=0,texts=Array.Empty<string>(),done=true};break;
            case "translationApply":throw new InvalidOperationException("屏幕译文没有游戏内部写回权限。");
            default:throw new NotSupportedException("屏幕翻译不支持此游戏操作。");
        }
        return Task.FromResult(JsonSerializer.SerializeToElement(reply));
    }
    private int manualHolds;
    internal void HoldForScreenshot()
    {
        lock(gate)
        {
            if(++manualHolds!=1||!enabled||!Connected)return;
            Trace.Write(Frame?.Sample??0,"hold","sender=manual-screenshot");
            capture?.Cancel();
            Clear();
        }
    }
    internal void ReleaseScreenshot()
    {
        lock(gate)
        {
            if(manualHolds==0||--manualHolds!=0||!enabled||!Connected)return;
            // Never change the user's enable/pause state. If the cancelled
            // worker is draining, the next regular poll starts its successor.
            Trace.Write(0,"resume","sender=manual-screenshot");
            StartWorker();
        }
    }
    private void StartWorker()
    {
        lock(gate)
        {
            if(!enabled||manualHolds!=0||!Connected||worker is {IsCompleted:false})return;
            capture?.Dispose();var source=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);capture=source;
            var token=source.Token;var generation=epoch;
            worker=Task.Run(()=>CaptureLoopAsync(token,generation));
        }
    }
    internal static bool Current(int generation,int active,long sample,long latest,bool focused,Size start,Size now,uint dpi,uint currentDpi)=>
        generation==active&&sample>=latest&&focused&&!start.IsEmpty&&start==now&&dpi==currentDpi;

    private void Clear()
    {
        sampling=null;
        Volatile.Write(ref frame,null);
    }

    private async Task WatchAsync(CoverTarget target,Rectangle bounds,uint dpi,CancellationTokenSource operation,long sample)
    {
        try
        {
            while(true)
            {
                await Task.Delay(75,operation.Token);
                var next=BoundsOf(target);
                string? reason=!GameLibraryWindowIdentity.Matches(target)?"identity":
                    GetForegroundWindow()!=target.Window?"focus":next.Size!=bounds.Size?"resize":
                    dpi!=GetDpiForWindow(target.Window)?"dpi":null;
                if(reason!=null)
                {
                    Trace.Write(sample,"cancel","sender=window reason="+reason);
                    operation.Cancel();Clear();break;
                }
                if(next.Location==bounds.Location)continue;
                lock(gate)
                {
                    if(operation.IsCancellationRequested)return;
                    if(Frame is {} old&&old.Target==target)Volatile.Write(ref frame,old with{WindowBounds=next});
                    if(sampling is {} indicator)sampling=indicator with{WindowBounds=next};
                }
                bounds=next;
                Trace.Write(sample,"move","action=reproject");
            }
        }
        catch(OperationCanceledException)when(operation.IsCancellationRequested){}
    }

    private async Task<ScreenTranslationBlock[]> ReadTextAsync(Bitmap image,Point offset,long sample,string stage,CancellationToken token)
    {
        long begin=Stopwatch.GetTimestamp();
        var result=await ocr.RecognizeWithFallbackAsync(settings.OcrEngine,image,ocrMode,token,
            requestId:"screen-"+sample,allowAutomaticWindowsFallback:true);
        token.ThrowIfCancellationRequested();
        if(!string.IsNullOrWhiteSpace(result.Error))throw new IOException("屏幕文字识别未完成。");
        var blocks=new List<ScreenTranslationBlock>();
        foreach(var b in result.Blocks.OrderBy(b=>b.ReadingOrder))
        {
            var r=b.BoundingBox;
            if(string.IsNullOrWhiteSpace(b.NormalizedText)||b.NormalizedText.Length>6000||
                !float.IsFinite(r.X)||!float.IsFinite(r.Y)||!float.IsFinite(r.Right)||!float.IsFinite(r.Bottom))continue;
            r=RectangleF.Intersect(r,new(Point.Empty,image.Size));
            if(r.Width<=0||r.Height<=0)continue;
            r.Offset(offset);
            blocks.Add(new(b.NormalizedText,r));
            if(blocks.Count==64)break;
        }
        Trace.Write(sample,stage,$"ms={ScreenSampleLog.Ms(begin)} found={result.Blocks.Count} invalidOrOverLimit={result.Blocks.Count-blocks.Count}");
        return blocks.ToArray();
    }

    private sealed class Run(CoverTarget target,Rectangle bounds,uint dpi,ScreenSampleLog trace):IDisposable
    {
        public readonly CoverTarget Target=target;
        public readonly uint Dpi=dpi;
        public readonly Size Size=bounds.Size;
        public readonly ScreenCaptureStream Stream=new(target,trace);
        public ScreenPixels? Previous;
        public ScreenTranslationBlock[] Lines=[];
        public long SearchAfter;
        public string Hash="";
        public void Dispose(){Previous?.Dispose();Stream.Dispose();}
    }

    private void Publish(Run run,ScreenPixels pixels,ScreenTranslationBlock[] lines,int generation,long sample,CancellationToken token)
    {
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            var bounds=BoundsOf(run.Target);
            if(!enabled||!Current(generation,epoch,sample,Frame?.Sample??0,IsForeground(run.Target),
                run.Size,bounds.Size,run.Dpi,GetDpiForWindow(run.Target.Window))||!IsFresh(pixels.CheckedUtc,DateTime.UtcNow))
            {
                Trace.Write(sample,"reject","reason=obsolete");
                throw new IOException();
            }
            Volatile.Write(ref frame,new(run.Target,pixels.Canvas,bounds,lines,pixels.CheckedUtc,sample));
            Volatile.Write(ref status,lines.Length==0?"屏幕翻译：当前画面未识别到稳定文字，将继续检查。":"屏幕翻译：已识别文字，译文将在游戏画面上显示。");
        }
    }

    private async Task SampleAsync(Run run,int generation,long sample,CancellationToken token)
    {
        var previous=run.Previous;
        bool search=previous==null||run.Lines.Length==0||Environment.TickCount64>=run.SearchAfter;
        ScreenPixels? pixels=await run.Stream.ReadAsync(sample,
            search?Rectangle.Empty:ScreenLineReview.Cover(run.Lines,previous!.Canvas),token);
        try
        {
            var began=pixels.CheckedUtc;
            var lines=run.Lines;
            var reference=previous;
            if(previous!=null&&previous.Canvas!=pixels.Canvas)throw new IOException();
            if(previous!=null&&lines.Length!=0)
            {
                var changes=lines.Select(b=>(line:b,delta:ScreenLineReview.Compare(previous,pixels,b,token))).ToArray();
                int affected=changes.Count(x=>x.delta==ScreenLineReview.Difference.Changed);
                if(affected>0)
                {
                    // Withdraw the affected rows before any expensive work.
                    var pinned=changes.Where(x=>x.delta==ScreenLineReview.Difference.Same).Select(x=>x.line).ToArray();
                    Publish(run,pixels,pinned,generation,sample,token);
                    Trace.Write(sample,"withdraw",$"affected={affected} pinned={pinned.Length}");
                    search=true;run.Hash="";
                    if(pixels.Origin!=Point.Empty||pixels.Image.Size!=pixels.Canvas)
                    {
                        pixels.Dispose();
                        pixels=await run.Stream.ReadAsync(sample,Rectangle.Empty,token);
                    }
                }
            }
            bool discovered=false;
            if(search)
            {
                string hash=SessionServices.ComputeImageHash(pixels.Image);
                if(hash!=run.Hash)
                {
                    if(Frame==null)Volatile.Write(ref status,"屏幕翻译：正在识别当前游戏文字…");
                    lines=await ReadTextAsync(pixels.Image,Point.Empty,sample,"search",token);
                    discovered=true;run.Hash=hash;
                }
                run.SearchAfter=Environment.TickCount64+2600;
            }
            using var original=discovered?pixels:null;
            if(discovered)
            {
                reference=original;
                // Always ask again after inference, including a completely idle scene.
                pixels=await run.Stream.ReadAsync(sample,ScreenLineReview.Cover(lines,pixels.Canvas),token);
                if(pixels.Canvas!=reference!.Canvas)throw new IOException();
            }
            var exact=new List<ScreenTranslationBlock>();
            var dirty=new List<ScreenTranslationBlock>();
            foreach(var line in lines)
            {
                if(ScreenLineReview.Compare(reference!,pixels,line,token)==ScreenLineReview.Difference.Same)exact.Add(line);
                else dirty.Add(line);
            }
            int matched=0,late=0;
            if(dirty.Count>0)
            {
                var changed=dirty.ToArray();
                var regions=ScreenLineReview.Plan(changed,pixels.Canvas);
                var found=new List<ScreenTranslationBlock>();
                if(regions.Length==0)
                {
                    if(pixels.Origin!=Point.Empty||pixels.Image.Size!=pixels.Canvas)
                    {
                        pixels.Dispose();
                        pixels=await run.Stream.ReadAsync(sample,Rectangle.Empty,token);
                    }
                    found.AddRange(await ReadTextAsync(pixels.Image,Point.Empty,sample,"review-full",token));
                    changed=lines;exact.Clear();
                }
                else foreach(var rect in regions)
                {
                    var local=rect;local.Offset(-pixels.Origin.X,-pixels.Origin.Y);
                    using var tile=pixels.Image.Clone(local,PixelFormat.Format32bppPArgb);
                    found.AddRange(await ReadTextAsync(tile,rect.Location,sample,"review-region",token));
                }
                var verified=ScreenLineReview.Confirm(changed,found.ToArray());
                matched=verified.Length;
                exact.AddRange(verified);
                // Even a matching reply must not land over a subsequent page flip.
                using var reviewed=pixels;
                pixels=await run.Stream.ReadAsync(sample,ScreenLineReview.Cover(exact.ToArray(),reviewed.Canvas),token);
                if(pixels.Canvas!=reviewed.Canvas)throw new IOException();
                late=exact.RemoveAll(line=>ScreenLineReview.Compare(reviewed,pixels,line,token)==ScreenLineReview.Difference.Changed);
            }
            var display=exact.OrderBy(b=>b.Bounds.Top).ThenBy(b=>b.Bounds.Left).ToArray();
            if(display.Length!=lines.Length){run.Hash="";run.SearchAfter=0;}
            Trace.Write(sample,"confirm",$"candidates={lines.Length} changed={dirty.Count} matched={matched} mismatch={lines.Length-display.Length-late} late={late} kept={display.Length} initialMs={ScreenSampleLog.Age(began)} ageMs={ScreenSampleLog.Age(pixels.CheckedUtc)}");
            Publish(run,pixels,display,generation,sample,token);
            previous?.Dispose();run.Previous=pixels;pixels=null;run.Lines=display;
        }
        finally{pixels?.Dispose();}
    }

    private async Task CaptureLoopAsync(CancellationToken token,int generation)
    {
        bool sawWindow=false;var started=Stopwatch.StartNew();
        Run? run=null;
        try
        {
            while(enabled&&!token.IsCancellationRequested)
            {
                long sample=Trace.Start();
                try
                {
                    var found=GameLibraryWindowIdentity.Find(exe);
                    var target=found.Target;
                    if(target==null||!IsForeground(target))
                    {
                        if(run!=null)Trace.Write(sample,"suspend","reason="+(target==null?"identity":"focus"));
                        run?.Dispose();run=null;Clear();
                        if(target!=null)sawWindow=true;
                        Volatile.Write(ref status,target==null?"屏幕翻译："+found.Message:"屏幕翻译已等待；回到该游戏窗口后自动继续。");
                        if(found.Code=="process-not-found"&&(sawWindow||started.Elapsed>TimeSpan.FromSeconds(30))){connected=false;break;}
                        await Task.Delay(300,token);continue;
                    }
                    sawWindow=true;
                    var bounds=BoundsOf(target);var dpi=GetDpiForWindow(target.Window);
                    if(bounds.IsEmpty||dpi==0)throw new IOException();
                    if(run!=null&&(run.Target!=target||run.Size!=bounds.Size||run.Dpi!=dpi))
                    {
                        Trace.Write(sample,"reset","reason=target-size-or-dpi");
                        run.Dispose();run=null;Clear();
                    }
                    run??=new Run(target,bounds,dpi,Trace);
                    sampling=new(target,bounds.Size,bounds,[],DateTime.UtcNow,sample);
                    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,limit.Token);
                    var watch=WatchAsync(target,bounds,dpi,operation,sample);
                    try
                    {
                        await SampleAsync(run,generation,sample,operation.Token);
                        await Task.Delay(run.Lines.Length==0?650:180,operation.Token);
                    }
                    catch(OperationCanceledException)when(operation.IsCancellationRequested)
                    {
                        if(token.IsCancellationRequested||limit.IsCancellationRequested)
                            Trace.Write(sample,"cancel","sender="+(token.IsCancellationRequested?"session":"deadline-45s"));
                        run.Dispose();run=null;Clear();
                        if(limit.IsCancellationRequested)Volatile.Write(ref status,"屏幕识别超时，将自动重试。");
                    }
                    finally{operation.Cancel();await watch;}
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){break;}
                catch(Exception ex)
                {
                    Trace.Write(sample,"failure",$"type={ex.GetType().Name} matched={run!=null&&IsForeground(run.Target)}");
                    run?.Dispose();run=null;Clear();
                    Volatile.Write(ref status,"屏幕翻译暂未完成，将重试："+SafeDiagnosticOutput.ExceptionSummary(ex));
                    await Task.Delay(900,token);
                }
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        finally{run?.Dispose();Clear();}
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        lock(gate){enabled=false;connected=false;epoch++;lifetime.Cancel();capture?.Cancel();Clear();}
        _=DisposeWorkerAsync();
    }
    private async Task DisposeWorkerAsync()
    {
        var running=worker;try{if(running is not null)await running;}catch{}
        try{await ocr.DisposeAsync();}finally{capture?.Dispose();lifetime.Dispose();}
    }
}
