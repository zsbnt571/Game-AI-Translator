using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace ScreenshotTranslationUiTester;

internal sealed record CoverCaptureResult(Bitmap? Image,string Message,string Diagnostic,CoverTarget? Target=null,DateTime? CapturedUtc=null);
internal static class GameWindowCover
{
    private sealed record Reply(string Code,string Message,int Width,int Height,long ElapsedMs,string? Image,int Error,string Quality,int RejectedFrames,DateTime? CapturedUtc=null);
    private enum FrameKind { Cover, Raw, Review, Media }
    internal static readonly SemaphoreSlim CaptureGate=new(1,1);
    private static bool backendBlocked;
    internal static void NoteLaunch(string path,int pid)=>GameLibraryWindowIdentity.NoteLaunch(RecentGameStore.Normalize(path),pid);
    internal static Bitmap Thumbnail(Image image,int width,int height)
    {
        var scale=Math.Min(1d,Math.Min((double)width/image.Width,(double)height/image.Height));
        if(scale==1)return new Bitmap(image);
        var result=new Bitmap(Math.Max(1,(int)(image.Width*scale)),Math.Max(1,(int)(image.Height*scale)));
        using var g=Graphics.FromImage(result);g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.DrawImage(image,new Rectangle(Point.Empty,result.Size));return result;
    }
    // Driver notification panels are composited inside the game frame. Only
    // the automatic library cover may defer a frame, never OCR, review or media.
    internal static bool HasOverlayPanel(Bitmap frame)
    {
        if(frame.Width<320||frame.Height<180)return false;
        int step=Math.Max(1,frame.Width/960);
        foreach(bool right in new[]{true,false})
        {
            int green=0,white=0,dark=0,count=0;
            for(int y=0;y<Math.Min(frame.Height/4,Math.Max(110,frame.Width/10));y+=step)
                for(int x=0;x<Math.Min(frame.Width/2,Math.Max(320,frame.Width/4));x+=step)
                {
                    var c=frame.GetPixel(right?frame.Width-1-x:x,y);
                    count++;
                    if(c.G>115&&c.G>c.R*1.28&&c.B<c.G/2)green++;
                    if(Math.Min(c.R,Math.Min(c.G,c.B))>190)white++;
                    if(Math.Max(c.R,Math.Max(c.G,c.B))<55)dark++;
                }
            if(green>count/1000&&white>count/500&&dark>count/4)return true;
        }
        return false;
    }
    internal static async Task<CoverCaptureResult> CaptureAsync(string path,bool automatic,CancellationToken token,Action<string>? report=null)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,18362))return new(null,"需要 Windows 10 1903 或更新系统","backend=WGC code=unsupported-os");
        var exe=RecentGameStore.Normalize(path);var elapsed=Stopwatch.StartNew();
        // Reserve discovery and capture time separately from the overlay settling
        // interval. Increasing the latter must not penalise slow game windows.
        const int settleMs=12000;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(automatic?25000+settleMs:9000);
        var entered=false;var sawProcess=false;var workers=0;var attempts=0;string? lastStage=null;IntPtr settlingWindow=IntPtr.Zero;
        CoverCaptureResult last=new(null,"未找到对应游戏窗口","backend=WGC code=window-not-found");
        try
        {
            await CaptureGate.WaitAsync(deadline.Token);entered=true;
            if(backendBlocked)return new(null,"上次捕获进程无法结束，请重启软件后重试","backend=WGC code=worker-still-running");
            // Waiting for a game window does not consume a capture worker.
            // The total deadline bounds startup, including games whose window
            // appears after the former eight one-second discovery attempts.
            for(var attempt=0;;attempt++)
            {
                attempts=attempt+1;
                deadline.Token.ThrowIfCancellationRequested();
                var found=await Task.Run(()=>GameLibraryWindowIdentity.Find(exe),deadline.Token);
                if(found.Target is null)
                {
                    last=new(null,found.Message,"backend=WGC code="+found.Code+" attempt="+(attempt+1));
                    if(lastStage!=found.Code){report?.Invoke("stage="+found.Code+" attempt="+attempts);lastStage=found.Code;}
                    if(sawProcess&&found.Code=="process-not-found")return new(null,"游戏已退出","backend=WGC code=game-exited");
                    if(found.Code!="process-not-found")sawProcess=true;
                    if(found.Code=="ambiguous-child")return last;
                }
                else
                {
                    sawProcess=true;
                    if(automatic&&await Task.Run(()=>GameLibraryWindowIdentity.IsStartupWindow(found.Target),deadline.Token))
                    {
                        last=new(null,"正在等待游戏主窗口，暂不使用启动设置或加载窗口","backend=WGC code=startup-window");
                        report?.Invoke("stage=startup-window-skipped attempt="+attempts);
                        await Task.Delay(1000,deadline.Token);continue;
                    }
                    if(automatic&&settlingWindow!=found.Target.Window)
                    {
                        settlingWindow=found.Target.Window;
                        await Task.Delay(settleMs,deadline.Token);
                        if(!GameLibraryWindowIdentity.Matches(found.Target))continue;
                    }
                    // Up to four worker processes, each checks up to eight frames in its existing session.
                    if(workers>=(automatic?4:1))break;
                    workers++;report?.Invoke("stage=capture attempt="+attempts+" worker="+workers);
                    last=await Task.Run(()=>CaptureInProcessAsync(found.Target,deadline.Token),deadline.Token);
                    report?.Invoke("stage=result attempt="+attempts+" worker="+workers+" "+last.Diagnostic);
                    if(automatic&&last.Image is {} captured&&HasOverlayPanel(captured))
                    {
                        captured.Dispose();
                        last=new(null,"封面等待已到上限，请在游戏窗口可用时手动更新","backend=WGC code=overlay");
                        await Task.Delay(1500,deadline.Token);
                        continue;
                    }
                    if(last.Image is not null||backendBlocked||last.Diagnostic.Contains("code=unsupported")||last.Diagnostic.Contains("code=helper-missing"))return last;
                    if(last.Diagnostic.Contains("code=window-changed"))return last;
                }
                if(!automatic)break;
                await Task.Delay(1000,deadline.Token);
            }
            return last with{Diagnostic=last.Diagnostic+" stop="+(automatic?"worker-limit":"manual-attempt")+" attempts="+attempts+" workers="+workers+" totalMs="+elapsed.ElapsedMilliseconds};
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested){return new(null,"封面等待已到上限，请在游戏窗口可用时手动更新","backend=WGC code=total-timeout elapsedMs="+elapsed.ElapsedMilliseconds+" last="+last.Diagnostic);}
        finally{if(entered)CaptureGate.Release();}
    }
    internal static Task<CoverCaptureResult> CaptureOcrFrameAsync(CoverTarget target,CancellationToken token)=>
        CaptureSingleFrameAsync(target,token,FrameKind.Raw);
    internal static Task<CoverCaptureResult> CaptureReviewFrameAsync(CoverTarget target,CancellationToken token)=>
        CaptureSingleFrameAsync(target,token,FrameKind.Review);
    internal static Task<CoverCaptureResult> CaptureMediaFrameAsync(CoverTarget target,CancellationToken token)=>
        CaptureSingleFrameAsync(target,token,FrameKind.Media);
    private static async Task<CoverCaptureResult> CaptureSingleFrameAsync(CoverTarget target,CancellationToken token,FrameKind kind)
    {
        await CaptureGate.WaitAsync(token);
        try{return backendBlocked?new(null,"窗口捕获暂不可用","worker-still-running"):await CaptureInProcessAsync(target,token,kind);}
        finally{CaptureGate.Release();}
    }
    private static async Task<CoverCaptureResult> CaptureInProcessAsync(CoverTarget target,CancellationToken token,FrameKind kind=FrameKind.Cover)
    {
        bool ocrFrame=kind!=FrameKind.Cover;
        var requestedUtc=DateTime.UtcNow;
        var helper=Path.Combine(AppContext.BaseDirectory,"tools","cover-capture","FusionCoverCapture.exe");
        if(!File.Exists(helper))return new(null,"封面组件缺失，请使用完整候选目录","backend=WGC code=helper-missing");
        if(!GameLibraryWindowIdentity.Matches(target))return new(null,"游戏窗口已改变","backend=WGC code=window-changed");
        var info=new ProcessStartInfo(helper){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,WorkingDirectory=Path.GetDirectoryName(helper)!};
        info.ArgumentList.Add(target.Window.ToInt64().ToString());info.ArgumentList.Add(target.ProcessId.ToString());
        info.ArgumentList.Add(target.ExePath);info.ArgumentList.Add(target.StartedUtcTicks.ToString());
        if(ocrFrame)info.ArgumentList.Add(kind switch { FrameKind.Review=>"--review-frame", FrameKind.Media=>"--media-frame", _=>"--ocr-frame" });
        using var job=new CaptureJob();
        using var process=new Process{StartInfo=info};var started=false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(7000);
        try
        {
            token.ThrowIfCancellationRequested();if(!process.Start())throw new IOException("无法启动封面组件");started=true;
            if(!job.Assign(process.Handle))throw new IOException("无法为封面任务建立资源边界");
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);var errors=process.StandardError.ReadToEndAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            await process.StandardInput.WriteLineAsync("GO");process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            var text=await output;await errors; // stderr is not propagated; no paths or dumps in ordinary status.
            if(process.ExitCode!=0||text.Length>(ocrFrame?96_000_000:1_000_000))return new(null,"窗口组件未完成取图","backend=WGC code=helper-exit exit="+process.ExitCode);
            var reply=JsonSerializer.Deserialize<Reply>(text)??throw new InvalidDataException("封面组件返回值无法读取");
            var diagnostic=$"backend={(kind is FrameKind.Review or FrameKind.Media ? reply.Quality : "WGC")} code={reply.Code} hwnd={target.Window.ToInt64()} pid={target.ProcessId} size={reply.Width}x{reply.Height} elapsedMs={reply.ElapsedMs} error=0x{reply.Error:X8} rejectedFrames={reply.RejectedFrames} {reply.Quality}";
            if(reply.Image is null)return new(null,reply.Message,diagnostic);
            token.ThrowIfCancellationRequested();
            if(!GameLibraryWindowIdentity.Matches(target))return new(null,"游戏窗口已退出或改变",diagnostic+" final=window-changed");
            try{
                using var bytes=new MemoryStream(Convert.FromBase64String(reply.Image));using var image=Image.FromStream(bytes);
                if(image.Width<1||image.Height<1||image.Width>(ocrFrame?8192:640)||image.Height>(ocrFrame?8192:360)
                    ||(long)image.Width*image.Height>32_000_000)throw new InvalidDataException();
                if(ocrFrame)return new(new Bitmap(image),"已取得游戏窗口画面",diagnostic,target,reply.CapturedUtc is {} sampled&&sampled<=DateTime.UtcNow?sampled:requestedUtc);
                var quality=CoverQuality.Analyze(image);
                if(!quality.Usable)return new(null,"尚未取得有效画面",diagnostic+" parent-rejected "+quality.Diagnostic);
                return new(new Bitmap(image),"已取得有效窗口帧",diagnostic,target,reply.CapturedUtc is {} captured&&captured>=requestedUtc&&captured<=DateTime.UtcNow?captured:requestedUtc);
            }catch(Exception ex)when(ex is not OperationCanceledException){return new(null,"封面图像解码失败，可重试",diagnostic+" final=decode-failed");}
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested){return new(null,"窗口捕获超时，请稍后更新","backend=WGC code=worker-timeout");}
        finally
        {
            if(started&&!process.HasExited)
            {
                // Only this newly created helper is terminated; never the game or an existing process.
                try{process.Kill(entireProcessTree:true);}catch{}
                job.Dispose();
                using var cleanup=new CancellationTokenSource(1000);
                try{await process.WaitForExitAsync(cleanup.Token);}catch{backendBlocked=true;}
            }
        }
    }
    internal sealed class CaptureJob:SafeHandleZeroOrMinusOneIsInvalid
    {
        [StructLayout(LayoutKind.Sequential)]private struct Basic
        {public long ProcessTime,JobTime;public uint Flags;public UIntPtr MinWorking,MaxWorking;public uint ActiveLimit;public UIntPtr Affinity;public uint Priority,Scheduling;}
        [StructLayout(LayoutKind.Sequential)]private struct Io {public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;}
        [StructLayout(LayoutKind.Sequential)]private struct Extended
        {public Basic Basic;public Io Io;public UIntPtr ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;}
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr CreateJobObject(IntPtr attributes,string? name);
        [DllImport("kernel32.dll")]private static extern bool SetInformationJobObject(IntPtr job,int type,ref Extended info,uint size);
        [DllImport("kernel32.dll")]private static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
        internal CaptureJob():base(true)
        {
            SetHandle(CreateJobObject(IntPtr.Zero,null));
            var limits=new Extended{Basic=new Basic{Flags=0x2000}};
            if(IsInvalid||!SetInformationJobObject(handle,9,ref limits,(uint)Marshal.SizeOf<Extended>())){Dispose();throw new IOException("无法建立封面任务资源边界");}
        }
        internal bool Assign(IntPtr process)=>AssignProcessToJobObject(handle,process);
        protected override bool ReleaseHandle()=>CloseHandle(handle);
    }
}
