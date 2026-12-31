using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A launch-scoped rendezvous for Steam-launched Mono players. Steam cannot pass
// Fusion's private environment to its child. No ticket or secret is left in the
// game directory. Only this Windows user and this newly-created executable may
// receive the existing, independently authenticated translation pipe identity.
internal sealed class UnityLaunchBroker175 : IDisposable
{
    internal static readonly string[] Keys = ["FUSION_UNITY_PIPE", "FUSION_UNITY_SECRET", "FUSION_UNITY_RESUME", "FUSION_UNITY_TRANSLATION_START", "FUSION_UNITY_STARTUP_FILE", "FUSION_GAME_FONT_PATH", "FUSION_GAME_FONT_FAMILY", "FUSION_GAME_FONT_INDEPENDENT"];
    internal static string NameFor(string exe) => "fusion-unity-launch-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant())));
    private readonly string executable;
    private readonly string[] runtimePaths;
    private readonly byte[] payload;
    private readonly NamedPipeServerStream pipe;
    private readonly CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(180));
    private readonly DateTime created = DateTime.UtcNow;
    internal Task Completion { get; }
    internal DateTime CreatedUtc => created;
    internal UnityLaunchBroker175(string exe, ProcessStartInfo start)
        :this(exe,start,NameFor(exe),Keys,[]) {}
    internal UnityLaunchBroker175(string exe,ProcessStartInfo start,string name,string[] allowed,string[] runtimes)
    {
        runtimePaths=runtimes;
        executable = Path.GetFullPath(exe);
        var values = allowed.Where(k => start.Environment.TryGetValue(k, out var value) && value is not null).ToDictionary(k => k, k => start.Environment[k]);
        payload = JsonSerializer.SerializeToUtf8Bytes(values);
        if (payload.Length > 16384) throw new IOException("游戏启动参数超过限制。");
        pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Completion = ServeAsync();
    }
    internal static bool Matches(string expected, DateTime since, string actual, DateTime started)
        => started >= since && started <= DateTime.UtcNow && string.Equals(GameLaunchPathIdentity.Canonical(actual), expected, StringComparison.OrdinalIgnoreCase);
    private async Task ServeAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false);
                try
                {
                    if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid)) continue;
                    using var client = Process.GetProcessById(checked((int)pid));
                    if(client.HasExited)continue;
                    var actual=client.MainModule?.FileName??"";
                    var started=client.StartTime.ToUniversalTime();
                    if(!Matches(executable,created,actual,started)&&!runtimePaths.Any(path=>Matches(path,created,actual,started)))continue;
                    using var write = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    write.CancelAfter(TimeSpan.FromSeconds(2));
                    await pipe.WriteAsync(BitConverter.GetBytes(payload.Length), write.Token).ConfigureAwait(false);
                    await pipe.WriteAsync(payload, write.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(write.Token).ConfigureAwait(false);
                    // Disconnecting immediately can discard unread pipe bytes.
                    await pipe.ReadAsync(new byte[1], write.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException) { }
                finally { if (!lifetime.IsCancellationRequested && pipe.IsConnected) pipe.Disconnect(); }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }
    public void Dispose() { lifetime.Cancel(); pipe.Dispose(); }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
}

internal static class UnitySteamLaunch175
{
    internal static bool HasRuntime(string exe,DateTime since,int excludedPid)
    {
        foreach(var candidate in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))using(candidate)
            try{if(candidate.Id!=excludedPid&&!candidate.HasExited&&UnityLaunchBroker175.Matches(exe,since,candidate.MainModule?.FileName??"",candidate.StartTime.ToUniversalTime()))return true;}
            catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){}
        return false;
    }
    // A Steam URL is used only for an unambiguous locally installed App ID.
    // The returned handle must be the requested image, never steam.exe or a
    // previously running game. A timeout does not terminate any process.
    internal static async Task<Process> LaunchAsync(string exe, string appId, CancellationToken cancellation, Action<string>? launch = null, TimeSpan? budget = null, string[]? runtimes = null, bool requirePlayerWindow = false)
    {
        string expected = Path.GetFullPath(exe);
        cancellation.ThrowIfCancellationRequested();
        if (!uint.TryParse(appId, out uint id) || id == 0 || id.ToString(System.Globalization.CultureInfo.InvariantCulture)!=appId) throw new ArgumentException("Invalid Steam App ID.", nameof(appId));
        var paths=new[]{expected}.Concat(runtimes??[]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(paths.Any(path=>HasRuntime(path,DateTime.MinValue,-1)))
            throw new IOException("游戏正在运行，请先退出游戏再通过 Steam 启动。");
        var since = DateTime.UtcNow;
        try { (launch ?? (uri => { using var handle = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }))("steam://run/" + id); }
        catch(System.ComponentModel.Win32Exception ex){throw new IOException("无法通过 Steam 启动游戏。请确认 Steam 已安装并登录，然后重试。",ex);}
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < (budget ?? TimeSpan.FromSeconds(120)))
        {
            cancellation.ThrowIfCancellationRequested();
            foreach(var path in paths)
            foreach (var candidate in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
            {
                bool keep = false;
                try
                {
                    if (!candidate.HasExited && UnityLaunchBroker175.Matches(path, since, candidate.MainModule?.FileName ?? "", candidate.StartTime.ToUniversalTime()))
                    {
                        if(requirePlayerWindow)
                        {
                            // A platform relay may use the same path, remain alive
                            // for seconds and then hand off to a different PID.
                            // Keep polling all matching images until one owns a
                            // responsive game window. Do not guess a startup delay.
                            if(GameLaunchTiming.ResponsiveWindow(candidate,requirePlayer:true)==IntPtr.Zero)continue;
                        }
                        else
                        {
                            // Other adapters may need their connection to create
                            // the first window. Preserve their pre-window handoff.
                            var remaining=(budget??TimeSpan.FromSeconds(120))-clock.Elapsed;
                            if(remaining>TimeSpan.FromMilliseconds(300))
                                await Task.Delay(300,cancellation).ConfigureAwait(false);
                        }
                        cancellation.ThrowIfCancellationRequested();
                        if(candidate.HasExited)continue;
                        keep = true; return candidate;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { if (!keep) candidate.Dispose(); }
            }
            await Task.Delay(100, cancellation).ConfigureAwait(false);
        }
        throw new IOException("等待 Steam 启动游戏超时。请确认 Steam 已登录且游戏可正常启动，然后重试。");
    }
}
