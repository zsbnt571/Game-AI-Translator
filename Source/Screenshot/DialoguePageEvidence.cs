using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed class DialoguePageEvidence
{
    private sealed class Line
    {
        internal int Attempts;
        internal readonly List<long> Sends=[];
        internal long? Sent, Reply, Validated;
        internal string Lane="";
        internal bool Accepted;
    }
    private sealed class Page
    {
        internal string Text="",Speaker="";
        internal long Seen,Finish,Paint;
        internal bool Ready,Catalog,ReportedUnpainted,ReportedNoReply;
        internal readonly Dictionary<string,long> PaintedLines=new(StringComparer.Ordinal);
    }
    internal sealed record Totals(long Pages,long Prepared,long Cached,long Ahead,long Live,long Waits,long SumMs,long MaxMs,long Used,long Unused);
    private readonly Dictionary<string,Line> lines=new(StringComparer.Ordinal);
    private readonly Dictionary<long,Page> pages=[];
    private readonly Dictionary<long,string> future=[];
    private readonly HashSet<string> aheadHits=new(StringComparer.Ordinal);
    private long used;
    private readonly Queue<(long At,string Event,string Text)> trail=new();
    private readonly string game,session,exe,engine,bridge;
    private readonly ApiSettings settings;
    private readonly long started;
    private readonly Func<long> clock;
    private long Now()=>clock();
    private long total,prepared,cached,ahead,live,waits,sum,max,lastSave,revision,saved;
    private Task save=Task.CompletedTask;
    internal IReadOnlySet<string>? Prepared;
    internal DialoguePageEvidence(string exe,string game,string session,string engine,string bridge,ApiSettings settings,Func<long>? clock=null)
    {this.clock=clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());started=Now();this.exe=exe;this.game=game;this.session=session;this.engine=engine;this.bridge=bridge;this.settings=settings;}
    private Line? Lookup(string text)
    {
        if(lines.TryGetValue(text,out var row))return row;
        if(lines.Count>=100000||text.Length is 0 or >6000)return null;
        return lines[text]=new();
    }
    private void Note(long at,string kind,string text)
    {
        trail.Enqueue((at,kind,text));while(trail.Count>512||trail.Count>0&&trail.Peek().At<at-22000)trail.Dequeue();
    }
    internal void SetLane(string[] texts,string lane)
    {
        lock(this)foreach(var text in texts)if(Lookup(text) is {} row)row.Lane=lane;
    }
    internal void Sent(string[] texts,string? lane=null)
    {
        lock(this)foreach(var text in texts)if(Lookup(text) is {} row){
            row.Sent=Now();if(row.Sends.Count<16)row.Sends.Add(row.Sent.Value);row.Attempts++;if(lane!=null)row.Lane=lane;Note(row.Sent.Value,"sent",text);
            if(row.Attempts==2)Problem("repeat",text);
        }
    }
    internal void Reply(string text,bool accepted)
    {
        lock(this)if(Lookup(text) is {} row){row.Reply=Now();row.Validated=row.Reply;row.Accepted=accepted;Note(row.Reply.Value,accepted?"accepted":"rejected",text);}
    }
    private UnrealDiagnosticHistory.Entry[] unrealVisible=[];
    internal void SetUnrealVisible(UnrealDiagnosticHistory.Entry[] value){lock(this)unrealVisible=value;}
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> capturedReasons=new(StringComparer.Ordinal);
    internal void Problem(string reason,string text="")
    {
        lock(this){
            if(!ProblemRecordStore.Wants(game,reason))return;
            long at=Now();
            var page=pages.Values.LastOrDefault(p=>p.Text==text||p.Text.Split('\n').Contains(text))??pages.Values.LastOrDefault();
            string[] visible=page?.Text.Split('\n')??[];
            var metadata=new{version=BuildIdentity.ProductVersion,engine,bridge,service=settings.TranslationProviderKind.ToString(),
                model=Scrub(settings.Model),target=Scrub(settings.TargetLanguage)};
            object Describe(string s){
                var owner=page!=null&&(page.Text==s||visible.Contains(s))?page:null;
                lines.TryGetValue(s,out var row);
                if(row==null&&owner!=null)lines.TryGetValue(owner.Text,out row);
                return new{text=Scrub(s),seen=owner?.Seen,finished=Positive(owner?.Finish),sent=row?.Sent,sends=row?.Sends.ToArray()??[],attempts=row?.Attempts??0,reply=row?.Reply,
                    validated=row?.Validated,accepted=row?.Accepted,painted=Positive(owner?.PaintedLines.GetValueOrDefault(s) is >0?owner.PaintedLines[s]:owner?.Paint),catalog=owner?.Catalog,
                    cache=owner==null?null:(bool?)(owner.Ready&&row?.Reply==null),ahead=aheadHits.Contains(s)};
            }
            var snapshot=new{time=at,session,reason,speaker=Scrub(page?.Speaker??""),metadata,lines=visible.Select(Describe).ToArray(),
                trigger=text.Length==0?null:Describe(text)};
            object[] Events(long from,long to){lock(this)return trail.Where(e=>e.At>=from&&e.At<=to)
                .Select(e=>(object)new{time=e.At,kind=e.Event,text=Scrub(e.Text)}).ToArray();}
            var before=Events(at-10000,at);
            bool imageAllowed=visible.All(s=>s==Scrub(s)) && (page==null||page.Speaker==Scrub(page.Speaker));
            ProblemRecordStore.Queue(game,exe,at,snapshot,before,()=>Events(at+1,at+10000),imageAllowed && !unrealVisible.Any(r=>r.Source.Contains("[redacted]",StringComparison.Ordinal)) && (reason=="manual"||capturedReasons.TryAdd(reason,0)),reason=="manual"?unrealVisible:[]);
        }
    }
    private static long? Positive(long? n)=>n>0?n:null;
    private string Scrub(string text)=>ProblemRecordStore.Scrub(text,settings.ApiKey);
    private void CountFinish(Page page)
    {
        total++;revision++;
        if(!page.Ready)return;
        var sources=lines.TryGetValue(page.Text,out var full)?new[]{full}:page.Text.Split('\n').Select(s=>lines.GetValueOrDefault(s)).Where(x=>x!=null).ToArray();
        var result=sources.Where(x=>x?.Accepted==true).OrderByDescending(x=>x!.Reply).FirstOrDefault();
        if(result!=null){if(result.Lane=="ahead")ahead++;else if(result.Lane=="background")prepared++;else live++;}
        else if(Prepared?.Contains(page.Text)==true||page.Text.Split('\n').All(s=>Prepared?.Contains(s)==true))prepared++;else cached++;
    }
    private void ReadOtherBridge(JsonElement receipt,JsonElement report)
    {
        const long key=-1;
        string current=receipt.TryGetProperty("currentMessage",out var c)&&c.ValueKind==JsonValueKind.String?c.GetString()??"":"";
        if(!report.TryGetProperty("pages",out var events)||events.ValueKind!=JsonValueKind.Array)return;
        long now=Now();
        foreach(var item in events.EnumerateArray().Take(512)){
            if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty("result",out var r)||r.ValueKind!=JsonValueKind.String||
               !item.TryGetProperty("text",out var t)||t.ValueKind!=JsonValueKind.String||t.GetString() is not {Length:>0 and <=6000} text)continue;
            string? kind=r.GetString();
            if(kind=="observedFinish"||kind=="skipTranslated"){
                var p=new Page{Text=text,Seen=pages.TryGetValue(key,out var old)&&old.Text==text&&old.Finish==0?old.Seen:now,Finish=now,
                    Ready=kind=="skipTranslated"||item.TryGetProperty("ready",out var ready)&&ready.ValueKind==JsonValueKind.True};
                pages[key]=p;CountFinish(p);Note(now,"finish",text);if(kind=="skipTranslated"){p.Paint=now;Note(now,"paint",text);}
            }else if(kind is "readyAtFinish" or "late"){
                long delay=item.TryGetProperty("ms",out var ms)&&ms.ValueKind==JsonValueKind.Number&&ms.TryGetInt64(out var elapsed)?Math.Max(0,elapsed):0;
                if(!pages.TryGetValue(key,out var p)||p.Text!=text||p.Finish==0){
                    pages[key]=p=new(){Text=text,Seen=now-delay,Finish=now-delay,Ready=kind=="readyAtFinish"};CountFinish(p);
                }
                if(p.Paint==0){p.Paint=now;Note(now,"paint",text);if(!p.Ready){waits++;sum+=delay;max=Math.Max(max,delay);revision++;}}
            }
        }
        if(pages.TryGetValue(key,out var visible)&&visible.Text!=current)pages.Remove(key);
        if(current.Length is >0 and <=6000&&!pages.ContainsKey(key))pages[key]=new(){Text=current,Seen=now};
    }
    internal void Poll(JsonElement receipt)
    {
        lock(this){
            if(receipt.TryGetProperty("revealReport",out var r)&&r.ValueKind==JsonValueKind.Object&&
               r.TryGetProperty("pageEvents",out var events)&&events.ValueKind==JsonValueKind.Array)
                foreach(var e in events.EnumerateArray().Take(512)){
                    if(e.ValueKind!=JsonValueKind.Object||!e.TryGetProperty("text",out var val)||val.ValueKind!=JsonValueKind.String||
                       val.GetString() is not {Length:>0 and <=6000} text||!e.TryGetProperty("kind",out var k)||k.ValueKind!=JsonValueKind.String||
                       !e.TryGetProperty("id",out var id)||!id.TryGetInt64(out long key)||!e.TryGetProperty("at",out var tm)||!tm.TryGetInt64(out long at))continue;
                    string kind=k.GetString()!;
                    if(kind=="ahead"){if(future.Count<100000&&future.TryAdd(key,text))revision++;continue;}
                    if(kind=="end"){pages.Remove(key);continue;}
                    if(kind is not ("finish" or "seen" or "mixed" or "paint"))continue;
                    if(!pages.TryGetValue(key,out var page)){if(pages.Count>=128)pages.Remove(pages.Keys.First());pages[key]=page=new(){Seen=at};}
                    page.Text=text;Note(at,kind,text);
                    if(e.TryGetProperty("speaker",out var sp)&&sp.ValueKind==JsonValueKind.String)page.Speaker=sp.GetString()??"";
                    // A plugin may replace the selected text between prediction
                    // and display. A matching event index alone is not a hit.
                    if(kind=="seen"&&e.TryGetProperty("ticket",out var predicted)&&predicted.ValueKind==JsonValueKind.Number&&
                        predicted.TryGetInt64(out long ticket)&&ticket>0&&future.TryGetValue(ticket,out var expected)&&expected==text&&future.Remove(ticket)){
                        aheadHits.Add(text);used++;revision++;
                    }
                    if(kind=="finish"&&page.Finish==0){
                        page.Finish=at;if(e.TryGetProperty("seen",out var seen)&&seen.TryGetInt64(out var start))page.Seen=start;
                        page.Ready=e.TryGetProperty("ready",out var ready)&&ready.ValueKind==JsonValueKind.True;
                        page.Catalog=e.TryGetProperty("catalog",out var cat)&&cat.ValueKind==JsonValueKind.True;
                        CountFinish(page);
                    }
                    if(kind=="paint"&&page.Paint==0){page.Paint=at;if(!page.Ready&&page.Finish>0){
                        long delay=Math.Max(0,at-page.Finish);waits++;sum+=delay;max=Math.Max(max,delay);revision++;}}
                    if(kind=="mixed"){
                        if(e.TryGetProperty("painted",out var painted)&&painted.ValueKind==JsonValueKind.Array)
                            foreach(var line in painted.EnumerateArray().Take(128))if(line.ValueKind==JsonValueKind.String&&line.GetString() is {} value)page.PaintedLines[value]=at;
                        Problem("mixed",text);
                    }
                }
            else if(r.ValueKind==JsonValueKind.Object)ReadOtherBridge(receipt,r);
            else if(receipt.TryGetProperty("currentMessage",out var current)&&current.ValueKind==JsonValueKind.String){
                string s=current.GetString()??"";if(!pages.TryGetValue(-1,out var p)||p.Text!=s){pages.Remove(-1);if(s.Length is >0 and <=6000)pages[-1]=new(){Text=s,Seen=Now()};}}
            long now=Now();
            foreach(var p in pages.Values.Where(x=>x.Finish>0&&x.Paint==0)){
                bool reply=p.Ready||lines.TryGetValue(p.Text,out var row)&&row.Accepted||
                    p.Text.Split('\n').All(s=>lines.TryGetValue(s,out var l)&&l.Accepted);
                if(reply&&now-p.Finish>2000&&!p.ReportedUnpainted){p.ReportedUnpainted=true;Problem("unpainted",p.Text);}
                if(!reply&&now-p.Finish>8000&&!p.ReportedNoReply){p.ReportedNoReply=true;Problem("no-reply",p.Text);}
            }
            if(now-lastSave>=15000)Save();
        }
    }
    internal Totals Snapshot()
    {
        lock(this)return new(total,prepared,cached,ahead,live,waits,sum,max,used,future.Count);
    }
    internal void Save()
    {
        lock(this){
            if(saved==revision)return;saved=revision;lastSave=Now();
            var v=Snapshot();
            var when=started;
            save=save.ContinueWith(_=>{
                try{string path=Path.Combine(AppDataPaths.Root,"diagnostics","page-statistics",game,when+"-"+session+".json");
                    AppDataPaths.RejectReparsePoints(path);TranslationStorage.WriteJson(path,v);
                    AppLog.Write("translation-latency","session="+session+" game="+game+" pageStatistics="+JsonSerializer.Serialize(v));}
                catch(Exception e){AppLog.Write("translation-latency","statistics "+e.GetType().Name);}
            },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
        }
    }
}
