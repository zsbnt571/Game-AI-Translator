using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Steam normally owns the EXE. WOLF instead requires its existing, verified
// launcher before the game starts. The user can opt in via this title's launch
// options. Fusion never changes the Steam configuration or replaces the EXE.
internal static class WolfSteamLaunch
{
    internal const string Switch="--steam-wolf";
    private static readonly string[] Keys=["FUSION_WOLF_SESSION","FUSION_WOLF_SECRET","FUSION_WOLF_OWNER_PID",
        "FUSION_WOLF_TRANSLATION","FUSION_WOLF_FONT_HASH","FUSION_WOLF_FONT_FAILED","FUSION_GAME_FONT_PATH",
        "FUSION_GAME_FONT_FAMILY","FUSION_GAME_FONT_INDEPENDENT","FUSION_GAME_FONT_PERCENT","FUSION_WOLF_GAME"];
    private static string Pipe(string id)=>"fusion-wolf-steam-"+id;
    internal static string? Option(string id)=>Environment.ProcessPath is {} host&&(Path.GetFileName(host).Equals("GameTranslator.exe",StringComparison.OrdinalIgnoreCase)
        ||FusionPortableLayout.Enabled&&Path.GetFileName(host).Equals("Fusion.exe",StringComparison.OrdinalIgnoreCase))
        &&!host.Contains('%')?$"\"{host}\" {Switch} {id} %command%":null;
    internal static async Task<Process> LaunchAsync(string exe,ProcessStartInfo start,CancellationToken token)
    {
        string id=SteamTranslationLaunch.RequireId(exe);
        if(Option(id)==null)throw new IOException(SteamTranslationLaunch.Unavailable);
        start.Environment["FUSION_WOLF_GAME"]=Path.GetFullPath(exe);
        using var broker=new UnityLaunchBroker175(Environment.ProcessPath!,start,Pipe(id),Keys,[]);
        using var player=await UnitySteamLaunch175.LaunchAsync(exe,id,token).ConfigureAwait(false);
        // Don't accept a plain Steam launch or a different process. Never
        // terminate it or start another game when the option is missing.
        var folder=start.Environment["FUSION_WOLF_SESSION"]!;
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed<TimeSpan.FromSeconds(12)&&!player.HasExited)
        {
            if(await GodotFileTransport.ReadJsonAsync(Path.Combine(folder,"launch.json"),token) is {} reply)
            {
                if(reply.GetProperty("secret").GetString()!=start.Environment["FUSION_WOLF_SECRET"]||
                    !reply.GetProperty("ok").GetBoolean()||reply.GetProperty("pid").GetInt32()!=player.Id)
                    throw new IOException("游戏启动记录验证失败。");
                return Process.GetProcessById(player.Id);
            }
            await Task.Delay(50,token).ConfigureAwait(false);
        }
        throw new IOException("未收到 WOLF 翻译启动确认，请检查此游戏的 Steam 启动选项。");
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle handle,out uint pid);
    private static Dictionary<string,string>? Request(string id,string exe)
    {
        using var pipe=new NamedPipeClientStream(".",Pipe(id),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try{pipe.Connect(0);}
        catch(TimeoutException){return null;}
        if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid))throw new IOException();
        using var server=Process.GetProcessById(checked((int)pid));
        if(!string.Equals(server.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))throw new IOException();
        using var timeout=new CancellationTokenSource(2500);
        byte[] Read(int n){var b=new byte[n];pipe.ReadExactlyAsync(b,timeout.Token).AsTask().GetAwaiter().GetResult();return b;}
        var size=BitConverter.ToInt32(Read(4));
        if(size is <1 or >16384)throw new InvalidDataException();
        var values=JsonSerializer.Deserialize<Dictionary<string,string>>(Read(size))??throw new InvalidDataException();
        if(!string.Equals(values["FUSION_WOLF_GAME"],exe,StringComparison.OrdinalIgnoreCase)||
            values["FUSION_WOLF_OWNER_PID"]!=server.Id.ToString()||values["FUSION_WOLF_SECRET"].Length!=64||
            values["FUSION_WOLF_TRANSLATION"]!="1")throw new IOException();
        pipe.WriteByte(1);
        return values;
    }

    // Invoked only by explicit Steam launch options. No Fusion UI, settings,
    // data root, account, API or other switches are processed in this mode.
    internal static int Run(string[] args)
    {
        try
        {
            if(args.Length<3||args[0]!=Switch||args[1]!=Environment.GetEnvironmentVariable("SteamAppId")||
               !Path.IsPathFullyQualified(args[2])||!args[2].EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return 2;
            string exe=Path.GetFullPath(args[2]);
            if(exe.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)||SteamTranslationLaunch.RequireId(exe)!=args[1])return 2;
            var start=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
            GameLaunchEnvironment.ClearSession(start);
            var request=Request(args[1],exe);
            if(request==null)
            {
                foreach(var argument in args.Skip(3))start.ArgumentList.Add(argument);
            }
            else
            {
                if(args.Length!=3||!WolfGameAdapter.IsInstalled(exe))return 3;
                var component=GameMakerGameAdapter.InGame(exe,WolfGameAdapter.Folder);
                start.FileName=Path.Combine(component,"FusionWolfLaunch.exe");
                start.ArgumentList.Add(exe);start.ArgumentList.Add(Path.Combine(component,"FusionWolf.dll"));
                start.CreateNoWindow=true;
                foreach(var key in Keys)if(key!="FUSION_WOLF_GAME"&&request.TryGetValue(key,out var value))start.Environment[key]=value;
            }
            using var child=Process.Start(start)??throw new IOException();
            child.WaitForExit();
            return child.ExitCode;
        }
        catch(Exception){return 1;}
    }
}
