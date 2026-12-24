using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// One renderer, one random loopback port, no debugger and no file API.
// Limit the upgrade to the bundled WebView origin and a single launch.
internal sealed class ConstructLocalSession : IDisposable
{
    private readonly TcpListener listener=new(IPAddress.Loopback,0);
    private readonly string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string proof=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly CancellationTokenSource done=new();
    private readonly string executable;
    private readonly WebGame bundle;
    private readonly bool enabled;
    private TcpClient? client;
    private WebSocket? socket;
    private Process? process;
    private int disposed,reset;
    private readonly string sessionHash;
    private readonly TaskCompletionSource restored=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool Connected=>socket?.State==WebSocketState.Open;
    internal ConstructLocalSession(string exe,WebGame game,bool enabled)
    {
        executable=exe;bundle=game;this.enabled=enabled;
        listener.Server.ExclusiveAddressUse=true;
        listener.Start(1);
        try
        {
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            string header="""
                await (async()=>{
                  if(location.origin!=="https://app.localhost")return;
                  let ws;
                  try {
                """+"\n"+$"ws=new WebSocket('ws://127.0.0.1:{port}/{nonce}');\n"+"""
                    const startup=await new Promise((ok,bad)=>{
                        const timer=setTimeout(bad,5000);
                        ws.onerror=bad;
                        ws.onmessage=e=>{clearTimeout(timer);ok(JSON.parse(e.data));};
                    });
                """+$"\nif(startup.proof!=='{proof}')throw Error();\n"+"""
                    let pending=null,closed=false;
                    ws.onmessage=e=>{pending=e.data;};
                    ws.onclose=()=>{closed=true;};
                    self.__fusionWebTransport={
                        startup:()=>JSON.stringify(startup),hello:()=>ws.send('{"ready":true}'),
                        request:()=>{if(closed)return '{"op":"translationDisable","id":-1}';
                            const q=pending;pending=null;return q;},
                        reply:value=>{if(!closed)ws.send(value);}
                    };
                """;
            sessionHash=WebGameAdapter.BundleStage(exe,game,header+"\n"+WebGameAdapter.Renderer(game)+
                "\nif(self.__fusionWebInstall)self.__fusionWebInstall();\n}catch(e){if(ws)ws.close();}})();\n");
        }
        catch{listener.Stop();throw;}
    }
    internal void Launched(int pid)
    {
        process=Process.GetProcessById(pid);
        process.Exited+=(_,_)=>{CloseChannel();Reset();};
        process.EnableRaisingEvents=true;
    }
    internal async Task AcceptAsync(string startup,string secret,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,done.Token);
        var ct=linked.Token;
        try
        {
            client=await listener.AcceptTcpClientAsync(ct);
            client.NoDelay=true;
            var stream=client.GetStream();
            using var handshake=CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshake.CancelAfter(3500);
            byte[] data=new byte[8192];int size=0;
            while(!data.AsSpan(0,size).EndsWith("\r\n\r\n"u8)){
                int read=await stream.ReadAsync(data.AsMemory(size),handshake.Token);
                if(read==0)throw new IOException("网页翻译连接校验失败。");size+=read;
            }
            string[] headers=Encoding.ASCII.GetString(data,0,size).Split("\r\n");
            string Field(string key)=>headers.SingleOrDefault(x=>x.StartsWith(key+":",StringComparison.OrdinalIgnoreCase))?[(key.Length+1)..].Trim()??"";
            string key=Field("Sec-WebSocket-Key");
            if(headers[0]!="GET /"+nonce+" HTTP/1.1"||Field("Origin")!="https://app.localhost"||
                Field("Host")!=listener.LocalEndpoint.ToString()||Field("Sec-WebSocket-Version")!="13"||
                !Field("Upgrade").Equals("websocket",StringComparison.OrdinalIgnoreCase)||
                key.Length!=24||!Convert.TryFromBase64String(key,new byte[16],out int bytes)||bytes!=16||
                process==null||process.HasExited||!string.Equals(process.MainModule?.FileName,executable,StringComparison.OrdinalIgnoreCase))
                throw new IOException("网页翻译连接校验失败。");
            string accept=Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "+accept+"\r\n\r\n"),ct);
            socket=WebSocket.CreateFromStream(stream,true,null,TimeSpan.FromSeconds(10));
            object entries=new {};
            if(enabled&&File.Exists(startup)){
                if(new FileInfo(startup).Length>32*1024*1024)throw new IOException("启动译文缓存超过限制，未启动游戏。");
                using var seed=JsonDocument.Parse(await File.ReadAllBytesAsync(startup,ct));
                if(seed.RootElement.GetProperty("secret").GetString()!=secret)throw new IOException("网页翻译连接校验失败。");
                entries=seed.RootElement.GetProperty("entries").Clone();
            }
            await Send(JsonSerializer.SerializeToUtf8Bytes(new {enabled,entries,proof}),ct);
            if(!((await Receive(ct)).GetProperty("ready").GetBoolean()))throw new IOException("网页翻译连接校验失败。");
        }
        catch{Dispose();throw;}
        finally{listener.Stop();}
    }
    private async Task Send(byte[] bytes,CancellationToken token)=>
        await socket!.SendAsync(bytes.AsMemory(),WebSocketMessageType.Text,true,token);
    private async Task<JsonElement> Receive(CancellationToken token)
    {
        byte[] bytes=new byte[16384];
        using var result=new MemoryStream();
        while(true){
            var segment=await socket!.ReceiveAsync(bytes.AsMemory(),token);
            if(segment.MessageType!=WebSocketMessageType.Text||result.Length+segment.Count>1048576)
                throw new IOException("游戏连接响应校验失败。");
            result.Write(bytes,0,segment.Count);
            if(segment.EndOfMessage)break;
        }
        using var doc=JsonDocument.Parse(result.ToArray());return doc.RootElement.Clone();
    }
    internal async Task<JsonElement> RequestAsync(JsonObject request,int id,CancellationToken token)
    {
        request["id"]=id;
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(request);
        if(bytes.Length>262144)throw new IOException("翻译请求超过限制。");
        await Send(bytes,token);
        while(true){
            var response=await Receive(token);int current=response.GetProperty("id").GetInt32();
            if(current<id)continue;
            if(current==id&&!response.GetProperty("ok").GetBoolean()&&request["op"]?.GetValue<string>()=="translationApply")
                throw new GameDataOperationException("componentRejected");
            if(current!=id||!response.GetProperty("ok").GetBoolean())throw new IOException("游戏未接受翻译请求。");
            return response.GetProperty("result").Clone();
        }
    }
    private void CloseChannel()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        done.Cancel();listener.Stop();socket?.Dispose();client?.Dispose();
    }
    public void Dispose()
    {
        CloseChannel();
        if(process!=null&&!process.HasExited)return;
        Reset();
        // The exit event may already be copying the verified backup.
        // Do not let the host exit halfway through that transaction.
        restored.Task.GetAwaiter().GetResult();
    }
    private void Reset()
    {
        if(Interlocked.Exchange(ref reset,1)!=0)return;
        try{WebGameAdapter.BundleStage(executable,bundle,null,sessionHash);}
        catch(Exception e){AppLog.Write("webview-restore",e.GetType().Name);}
        finally{restored.TrySetResult();}
    }
}
