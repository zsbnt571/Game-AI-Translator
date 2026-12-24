using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// A translation launch may use the game's own Chromium interface. Do not
// attach to an existing browser, change fuses or edit any game resources.
internal sealed class ElectronDisplaySession(string exe) : IEmbeddedTranslationConnection
{
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly CancellationTokenSource lifetime=new();
    private readonly ClientWebSocket socket=new(){Options={Proxy=null}};
    private Process? peer;
    private string? receiver;
    private int port,sequence;
    private bool enabled,disposed,adoptable;
    private IReadOnlyDictionary<string,string>? startup;
    private const string Unavailable="此游戏未提供本地网页翻译连接，请使用屏幕翻译。";
    private const string Disconnected="网页翻译连接已断开。";
    public bool Connected=>!disposed&&receiver!=null&&peer is {HasExited:false}&&socket.State==WebSocketState.Open;
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)=>startup=entries;
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(port!=0||!ElectronDialogueCatalog.Registered(exe)||WebGameAdapter.Detect(exe)?.Engine!=ElectronDialogueCatalog.Engine)
            throw new IOException("网页翻译组件或资源包已变化，请重新应用翻译。");
        enabled=translationAtStartup;
        using var reserved=new TcpListener(IPAddress.Loopback,0);
        reserved.Start();
        port=((IPEndPoint)reserved.LocalEndpoint).Port;
        var info=new ProcessStartInfo(exe){WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false};
        GameLaunchEnvironment.ClearSession(info);
        info.ArgumentList.Add("--remote-debugging-address=127.0.0.1");
        info.ArgumentList.Add("--remote-debugging-port="+port);
        GameTestCopyEnvironment.Apply(info);
        if(File.Exists(WebGameAdapter.InGame(exe,GameTestCopyEnvironment.Marker)))
        {
            info.ArgumentList.Add("--user-data-dir="+WebGameAdapter.InGame(exe,".fusion-test-data/web-profile"));
            info.ArgumentList.Add("--mute-audio");
        }
        return info;
    }
    public void Launched(int pid)=>peer=Process.GetProcessById(pid);

    // A newly created process can still have an empty module list. Keep the
    // original process and deadline. Never discover a page until its path matches.
    internal static bool ModuleReady(string expected,string? actual)
    {
        if(string.IsNullOrEmpty(actual))return false;
        if(!string.Equals(actual,Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase))
            throw new IOException(Unavailable);
        return true;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table,ref int length,bool sort,int family,int tableClass,int reserved);
    private bool OwnsListener()
    {
        if(peer is null||peer.HasExited||port==0)return false;
        int size=0;
        GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,3,0);
        if(size<4||size>16*1024*1024)return false;
        var data=Marshal.AllocHGlobal(size);
        try
        {
            if(GetExtendedTcpTable(data,ref size,false,2,3,0)!=0)return false;
            int count=Marshal.ReadInt32(data);
            if(count<0||count>(size-4)/24)return false;
            for(int i=0;i<count;i++)
            {
                int row=4+i*24;
                if(Marshal.ReadByte(data,row+8)*256+Marshal.ReadByte(data,row+9)!=port)continue;
                return Marshal.ReadInt32(data,row+4)==0x0100007f && Marshal.ReadInt32(data,row+20)==peer.Id;
            }
            return false;
        }
        finally{Marshal.FreeHGlobal(data);}
    }
    private bool LocalPage(string? text)
    {
        if(!Uri.TryCreate(text,UriKind.Absolute,out var page)||page.UserInfo.Length>0)return false;
        if(page.IsFile&&!page.IsUnc)
        {
            string app=Path.Combine(Path.GetDirectoryName(exe)!,"resources");
            return Path.GetFullPath(page.LocalPath).StartsWith(app+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        }
        return page.Scheme=="app"&&page.Host=="localhost"&&page.IsDefaultPort;
    }
    private async Task<Uri?> Discover(HttpClient client,CancellationToken ct)
    {
        if(!OwnsListener())return null;
        using var document=JsonDocument.Parse(await client.GetByteArrayAsync($"http://127.0.0.1:{port}/json/list",ct).ConfigureAwait(false));
        foreach(var page in document.RootElement.EnumerateArray())
        {
            if(page.GetProperty("type").GetString()!="page"||!LocalPage(page.GetProperty("url").GetString()))continue;
            if(Uri.TryCreate(page.GetProperty("webSocketDebuggerUrl").GetString(),UriKind.Absolute,out var uri)&&uri.Scheme=="ws"&&
                uri.Host=="127.0.0.1"&&uri.Port==port&&uri.UserInfo.Length==0&&uri.AbsolutePath.StartsWith("/devtools/page/",StringComparison.Ordinal))
                return uri;
        }
        return null;
    }
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct=deadline.Token;
        using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){MaxResponseContentBufferSize=1048576};
        try
        {
            Uri? endpoint=null;
            while(endpoint is null)
            {
                ct.ThrowIfCancellationRequested();
                if(peer is not {HasExited:false})throw new IOException(Unavailable);
                peer.Refresh();
                string? module;
                try{module=peer.MainModule?.FileName;}
                catch(System.ComponentModel.Win32Exception e)when(e.NativeErrorCode==299){module=null;}
                if(!ModuleReady(exe,module)){await Task.Delay(60,ct).ConfigureAwait(false);continue;}
                try{endpoint=await Discover(client,ct).ConfigureAwait(false);}
                catch(HttpRequestException){}
                if(endpoint==null)await Task.Delay(155,ct).ConfigureAwait(false);
            }
            await socket.ConnectAsync(endpoint,ct).ConfigureAwait(false);
            if(!OwnsListener())throw new IOException(Unavailable);
            var tree=await Invoke("Page.getFrameTree",new{},ct).ConfigureAwait(false);
            var frame=tree.GetProperty("frameTree").GetProperty("frame");
            if(!LocalPage(frame.GetProperty("url").GetString()))throw new IOException(Unavailable);
            var world=await Invoke("Page.createIsolatedWorld",new{frameId=frame.GetProperty("id").GetString(),worldName="FusionDisplay"},ct).ConfigureAwait(false);
            var remote=await Invoke("Runtime.evaluate",new{expression="(()=>{"+WebGameAdapter.Resource("ComponentFieldFormats.js")+"\nreturn (\n"+WebGameAdapter.Resource("ElectronDisplay.js")+"\n);\n})()",contextId=world.GetProperty("executionContextId").GetInt32()},ct).ConfigureAwait(false);
            receiver=remote.GetProperty("result").GetProperty("objectId").GetString()??throw new IOException(Unavailable);
            if(enabled)
            {
                var prepare=await Command(new{op="translationPrepare"},ct).ConfigureAwait(false);
                int epoch=prepare.GetProperty("epoch").GetInt32();
                if(startup!=null)
                {
                    var receipt=await SendStartup(startup,epoch,Command,ct).ConfigureAwait(false);
                    AppLog.Write("translation-cache",$"Electron startup selected={startup.Count} confirmed={receipt.Confirmed} retriedPages={receipt.Retries}");
                }
                await Command(new{op="translationEnable",prepared=true},ct).ConfigureAwait(false);
                adoptable=true;startup=null;
            }
        }
        catch(Exception e)when(!cancellation.IsCancellationRequested&&e is OperationCanceledException or WebSocketException or HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException)
        {throw new IOException(Unavailable);}
    }
    // Verify each page before enabling the first walk. Retrying this exact
    // map only replays local pairs; it never invokes a translation provider.
    internal static async Task<(int Confirmed,int Retries)> SendStartup(IReadOnlyDictionary<string,string> entries,int epoch,
        Func<object,CancellationToken,Task<JsonElement>> send,CancellationToken token)
    {
        int confirmed=0,retries=0;
        foreach(var batch in entries.Take(150000).Chunk(128))
        {
            var page=new{op="translationApply",prime=true,epoch,entries=batch.Select(e=>new{source=e.Key,text=e.Value}).ToArray()};
            for(int attempt=0;attempt<2;attempt++)
            {
                token.ThrowIfCancellationRequested();
                var reply=await send(page,token).ConfigureAwait(false);
                if(reply.ValueKind==JsonValueKind.Object&&EmbeddedWritebackReceipt.Count(reply,"epoch")==epoch&&
                    !TranslationRequestReceipt.Stale(reply)&&EmbeddedWritebackReceipt.Count(reply,"accepted")==batch.Length)
                {confirmed+=batch.Length;break;}
                if(attempt==0)retries++;
            }
        }
        return(confirmed,retries);
    }
    // Request values are structured arguments. Neither game strings nor
    // provider output are ever assembled into executable expressions.
    private async Task<JsonElement> Command(object command,CancellationToken ct)
    {
        var response=await Invoke("Runtime.callFunctionOn",new{objectId=receiver,functionDeclaration="function(q){return this(q);}",
            arguments=new[]{new{value=command}},returnByValue=true},ct).ConfigureAwait(false);
        if(response.TryGetProperty("exceptionDetails",out _))throw new IOException(Disconnected);
        return response.GetProperty("result").GetProperty("value");
    }
    private async Task<JsonElement> Invoke(string method,object args,CancellationToken ct)
    {
        int id=++sequence;
        byte[] raw=JsonSerializer.SerializeToUtf8Bytes(new{id,method,@params=args});
        if(raw.Length>16*1024*1024)throw new IOException("翻译请求超过限制。");
        await socket.SendAsync(raw.AsMemory(),WebSocketMessageType.Text,true,ct).ConfigureAwait(false);
        byte[] buffer=new byte[16384];
        using var data=new MemoryStream();
        while(true)
        {
            var result=await socket.ReceiveAsync(buffer.AsMemory(),ct).ConfigureAwait(false);
            if(result.MessageType!=WebSocketMessageType.Text||data.Length+result.Count>2097152)throw new IOException(Disconnected);
            data.Write(buffer,0,result.Count);
            if(!result.EndOfMessage)continue;
            using var reply=JsonDocument.Parse(data.GetBuffer().AsMemory(0,(int)data.Length));
            data.SetLength(0);
            if(!reply.RootElement.TryGetProperty("id",out var n)||n.GetInt32()!=id)continue;
            if(!reply.RootElement.TryGetProperty("result",out var value))throw new IOException(Disconnected);
            return value.Clone();
        }
    }
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellation);
        linked.CancelAfter(10000);
        var ct=linked.Token;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(!Connected)throw new IOException(Disconnected);
            string? op=request["op"]?.GetValue<string>();
            if(op=="translationPrepare"&&adoptable)
            {
                adoptable=false;
                if(request["preserveStartup"]?.GetValue<bool>()==true)
                    return await Command(new{op="translationStatus"},ct).ConfigureAwait(false);
            }
            if(op=="translationDisable")adoptable=false;
            return await Command(request,ct).ConfigureAwait(false);
        }
        finally{gate.Release();}
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;lifetime.Cancel();
        _=FinishAsync();
    }
    private async Task FinishAsync()
    {
        try
        {
            using var exit=new CancellationTokenSource(800);
            await gate.WaitAsync(exit.Token).ConfigureAwait(false);
            try{if(receiver!=null&&socket.State==WebSocketState.Open)await Command(new{op="translationDispose"},exit.Token).ConfigureAwait(false);}
            finally{gate.Release();}
        }
        catch(Exception){}
        finally{socket.Dispose();peer?.Dispose();}
    }
}
