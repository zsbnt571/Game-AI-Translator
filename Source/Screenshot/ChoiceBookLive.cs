using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A file: game can only read its current, explicitly selected translations.
// No request body, filename, API action, preferences or game text crosses back.
internal sealed class ChoiceBookLive : IDisposable
{
    internal static string Output(string file)=>Path.GetFileNameWithoutExtension(file)+".live.Fusion.html";
    private static string Record(GameInfo game)=>Path.Combine(WebGameAdapter.Storage(game.ExePath),"book-live","install.json");
    private const string Payload="choice-live-v1";
    private readonly GameInfo game;
    private readonly FileStream lease;
    private readonly HttpListener listener;
    private readonly string host,route;
    private sealed record Snapshot(string Revision,byte[] Data);
    private volatile Snapshot current=new("0",[]);
    private int closed;

    private ChoiceBookLive(GameInfo game,FileStream lease,HttpListener listener,Uri endpoint)
    {
        this.game=game;this.lease=lease;this.listener=listener;
        host=endpoint.Authority;route=endpoint.AbsolutePath;
    }

    internal static ChoiceBookLive Start(GameInfo game,IReadOnlyDictionary<string,string> saved,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!ChoiceBook.IsBook(game)||ChoiceBook.Detect(game.ExePath)==null)throw new InvalidDataException();
        string html=ChoiceBook.Source(game.ExePath),file=game.ExePath;
        int end=html.LastIndexOf("</body>",StringComparison.OrdinalIgnoreCase);
        if(end<0)end=html.Length;
        string record=Record(game),name=Output(file);
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        var lease=new FileStream(record+".session",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var listener=new HttpListener();
        try
        {
            if(File.Exists(record))Restore(game);
            using var lookup=new TcpListener(IPAddress.Loopback,0);
            lookup.Start();
            var endpoint=new Uri($"http://127.0.0.1:{((IPEndPoint)lookup.LocalEndpoint).Port}/{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}/");
            lookup.Stop();
            listener.Prefixes.Add(endpoint.AbsoluteUri);
            listener.Start();
            var session=new ChoiceBookLive(game,lease,listener,endpoint);
            session.Publish(saved);
            var bytes=new UTF8Encoding(false,true).GetBytes(html.Insert(end,BrowserScript(endpoint)));
            OwnedGameFiles.Install(file,record,Payload,new Dictionary<string,byte[]>{{name,bytes}},
                new HashSet<string>{name},()=>{
                    token.ThrowIfCancellationRequested();
                    if(ChoiceBook.Source(file)!=html)throw new IOException();
                });
            if(token.IsCancellationRequested){Restore(game);token.ThrowIfCancellationRequested();}
            _=session.ServeAsync();
            return session;
        }
        catch
        {
            listener.Close();lease.Dispose();throw;
        }
    }

    internal void Publish(IReadOnlyDictionary<string,string> saved)
    {
        if(saved.Count>150000||saved.Sum(p=>(long)p.Key.Length+(p.Value?.Length??0))>16*1024*1024)
            throw new InvalidDataException();
        string revision=Guid.NewGuid().ToString("N");
        var entries=saved.Where(k=>k.Key.Length is >0 and <=6000 && k.Value is {Length:>0 and <=12000})
            .Select(k=>new{source=k.Key,text=k.Value});
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new{revision,entries});
        if(bytes.Length>32*1024*1024)throw new InvalidDataException();
        current=new(revision,bytes);
    }

    private async Task ServeAsync()
    {
        while(Volatile.Read(ref closed)==0)
        {
            HttpListenerContext ctx;
            try{ctx=await listener.GetContextAsync().ConfigureAwait(false);}
            catch(Exception ex)when(ex is HttpListenerException or ObjectDisposedException or InvalidOperationException){return;}
            try
            {
                using var response=ctx.Response;
                var request=ctx.Request;
                if(request.HttpMethod!="GET"||request.HasEntityBody||request.RemoteEndPoint?.Address.Equals(IPAddress.Loopback)!=true||
                   request.Headers["Host"]!=host||request.Headers["Origin"]!="null"||request.RawUrl is not { } raw || !raw.StartsWith(route+"?v=",StringComparison.Ordinal))
                {response.StatusCode=403;continue;}
                response.Headers["Access-Control-Allow-Origin"]="null";
                response.Headers["Cache-Control"]="no-store";
                response.Headers["X-Content-Type-Options"]="nosniff";
                var item=current;
                var previous=raw[(route.Length+3)..];
                if(previous!="0"&&!Guid.TryParseExact(previous,"N",out _)){response.StatusCode=400;continue;}
                if(previous==item.Revision){response.StatusCode=204;continue;}
                response.ContentType="application/json; charset=utf-8";
                response.ContentLength64=item.Data.Length;
                await response.OutputStream.WriteAsync(item.Data).ConfigureAwait(false);
            }
            catch(Exception ex)when(ex is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
            { /* Closing the book can interrupt an outstanding browser read. */ }
        }
    }

    private static void Restore(GameInfo game)
    {
        string record=Record(game);
        if(!File.Exists(record))return;
        if(new FileInfo(record).Length>65536)throw new InvalidDataException();
        var row=JsonSerializer.Deserialize<OwnedGameFiles.Ledger>(File.ReadAllText(record));
        if(row is not {Payload:Payload,Files:[{Before:null} file]}||file.Path!=Output(game.ExePath))throw new InvalidDataException();
        OwnedGameFiles.Restore(game.ExePath,record,()=>{});
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref closed,1)!=0)return;
        try{listener.Close();Restore(game);}
        finally{lease.Dispose();}
    }

    private static string BrowserScript(Uri endpoint)
    {
        var adapter=WebGameAdapter.Resource("NovelWebTranslation.js");
        if(adapter.Contains("</script",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        return """
<script>
(function(module){
'use strict';
if(window.top!==window || location.protocol!=='file:')return;
""" + "\n" + adapter + "\nconst address=" + JsonSerializer.Serialize(endpoint.AbsoluteUri) + ";\n" + """
const bridge=createFusionNovelTranslation(window,'choicescript');
let version='0',ended=false,pending=null,timer,poll;
function restore(){
    clearInterval(poll);
    if(version!=='0')bridge.command({op:'translationDisable'});
    version='0';
}
async function read(){
    if(ended||pending)return;
    const abort=pending=new AbortController();
    const timeout=setTimeout(()=>abort.abort(),4000);
    try {
        const r=await fetch(address+'?v='+version,{signal:abort.signal,credentials:'omit',
            cache:'no-store',redirect:'error',referrerPolicy:'no-referrer'});
        if(ended||abort.signal.aborted)return;
        if(r.status===204)return;
        if(r.status!==200)throw Error();
        const data=await r.json();
        if(ended||abort.signal.aborted)return;
        if(!Array.isArray(data.entries)||data.entries.length>150000||!/^[0-9a-f]{32}$/.test(data.revision))throw Error();
        clearInterval(poll);
        version=data.revision;
        const epoch=bridge.command({op:'translationPrepare'}).epoch;
        for(let i=0;i<data.entries.length;i+=256)
            bridge.command({op:'translationApply',epoch,prime:true,entries:data.entries.slice(i,i+256)});
        bridge.command({op:'translationEnable',prepared:true,liveFill:false});
        poll=setInterval(()=>bridge.command({op:'translationPoll'}),150);
    }catch(_){ended=true;restore();}
    finally{
        clearTimeout(timeout);pending=null;
        if(!ended)timer=setTimeout(read,750);
    }
}
addEventListener('pagehide',()=>{ended=true;clearTimeout(timer);if(pending)pending.abort();restore();});
addEventListener('pageshow',e=>{if(e.persisted){ended=false;read();}});
read();
})(undefined);
</script>
""";
    }
}
