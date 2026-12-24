using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using ScreenshotTranslationUiTester;
using static Vortice.Direct3D11.D3D11;

namespace FusionCoverCapture;

// A private lockstep pipe. Only the latest WGC surface is retained. The
// parent owns the kill-on-close Job and times out each request independently.
internal static partial class Program
{
    [DllImport("user32.dll",EntryPoint="GetForegroundWindow")]
    private static extern nint ScreenForeground();
    private static int StreamScreen(string[] args)
    {
        try
        {
            if(Console.ReadLine()!="GO")return 2;
            var target=new CoverTarget(new IntPtr(long.Parse(args[0])),int.Parse(args[1]),Path.GetFullPath(args[2]),long.Parse(args[3]));
            if(!CoverWindowIdentity.Matches(target)||ScreenForeground()!=target.Window)return 3;
            Marshal.ThrowExceptionForHR(RoInitialize(1));
            try{return Serve(target);}finally{RoUninitialize();}
        }
        catch(Exception){return 4;}
    }

    private static int Serve(CoverTarget target)
    {
        if(!GraphicsCaptureSession.IsSupported())return 5;
        D3D11CreateDevice(null!,DriverType.Hardware,DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0,FeatureLevel.Level_10_1,FeatureLevel.Level_10_0],out ID3D11Device device,out ID3D11DeviceContext context).CheckError();
        using(device)using(context)
        using(var dxgi=device!.QueryInterface<IDXGIDevice>())
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer,out var abi));
            IDirect3DDevice winrtDevice;
            try{winrtDevice=MarshalInterface<IDirect3DDevice>.FromAbi(abi);}finally{Marshal.Release(abi);}
            using(winrtDevice)
            {
                var item=Item(target.Window);var size=item.Size;
                if(!IsCaptureSizeAllowed(size.Width,size.Height,true))return 6;
                using var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice,DirectXPixelFormat.B8G8R8A8UIntNormalized,3,size);
                using var session=pool.CreateCaptureSession(item);
                if(OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))session.IsCursorCaptureEnabled=false;
                // Unpackaged builds have no graphicsCaptureWithoutBorder grant.
                // Keep the system indicator, never prompt from a background helper.
                using var staging=device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,(uint)size.Width,(uint)size.Height,1,1,
                    BindFlags.None,ResourceUsage.Staging,CpuAccessFlags.Read));
                using var writer=new BinaryWriter(Console.OpenStandardOutput());
                var sync=new object();
                Direct3D11CaptureFrame? latest=null;
                bool stopped=false;
                long sequence=0;
                void Arrived(Direct3D11CaptureFramePool sender,object _)
                {
                    lock(sync)
                    {
                        if(stopped)return;
                        try
                        {
                            var next=sender.TryGetNextFrame();
                            if(next is null)return;
                            latest?.Dispose();latest=next;sequence++;
                        }
                        catch(Exception){stopped=true;}
                        Monitor.PulseAll(sync);
                    }
                }
                pool.FrameArrived+=Arrived;
                try
                {
                    session.StartCapture();
                    var row=new byte[size.Width*4];
                    while(Console.ReadLine() is {} command)
                    {
                        var args=command.Split(' ');
                        if(args.Length!=5||!CoverWindowIdentity.Matches(target)||ScreenForeground()!=target.Window)return 7;
                        long sample=long.Parse(args[0]);
                        var rect=new Rectangle(int.Parse(args[1]),int.Parse(args[2]),int.Parse(args[3]),int.Parse(args[4]));
                        var full=new Rectangle(0,0,size.Width,size.Height);
                        if(rect.IsEmpty)rect=full;
                        if(rect.Width<=0||rect.Width>size.Width||rect.Height<=0||rect.Height>size.Height||!full.Contains(rect))return 8;
                        var clock=Stopwatch.StartNew();
                        long stamp,seq;
                        lock(sync)
                        {
                            if(latest==null&&!stopped)Monitor.Wait(sync,4000);
                            if(stopped||latest==null||latest.ContentSize.Width!=size.Width||latest.ContentSize.Height!=size.Height)return 9;
                            var access=latest.Surface.As<ISurfaceAccess>();var textureId=new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
                            access.GetInterface(ref textureId,out var native);
                            using var texture=new ID3D11Texture2D(native);
                            var desc=texture.Description;
                            if(desc.Format!=Format.B8G8R8A8_UNorm||desc.Width!=size.Width||desc.Height!=size.Height)return 10;
                            stamp=DateTime.UtcNow.Ticks;seq=sequence;
                            context!.CopyResource(staging,texture);
                        }
                        var map=context.Map(staging,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
                        try
                        {
                            writer.Write(sample);writer.Write(stamp);writer.Write(seq);
                            writer.Write(size.Width);writer.Write(size.Height);
                            writer.Write(rect.X);writer.Write(rect.Y);writer.Write(rect.Width);writer.Write(rect.Height);
                            writer.Write((int)clock.ElapsedMilliseconds);
                            for(int y=rect.Top;y<rect.Bottom;y++)
                            {
                                Marshal.Copy(map.DataPointer+checked(y*(int)map.RowPitch+rect.Left*4),row,0,rect.Width*4);
                                writer.Write(row,0,rect.Width*4);
                            }
                            writer.Flush();
                        }
                        finally{context.Unmap(staging,0);}
                    }
                    return 0;
                }
                finally
                {
                    pool.FrameArrived-=Arrived;
                    lock(sync){stopped=true;latest?.Dispose();}
                }
            }
        }
    }
}
