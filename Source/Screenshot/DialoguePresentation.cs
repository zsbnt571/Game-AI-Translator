using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal sealed class DialoguePresentation
{
    private sealed class Counter
    {
        internal long Total;
        internal readonly List<object> Samples=[];
        internal int Reported;
    }
    private readonly Dictionary<string,Counter> paths=new(StringComparer.Ordinal);
    private readonly Dictionary<string,Counter> discards=new(StringComparer.Ordinal){
        ["context"]=new(),["terms"]=new(),["requestToken"]=new(),["fragment"]=new(),["bridgeRejected"]=new()
    };
    internal void Discard(string reason,string source,string? location=null,string? longer=null)
    {
        lock(this)
        {
            if(!discards.TryGetValue(reason,out var c))discards[reason]=c=new();
            c.Total++;revision++;
            if(c.Samples.Count>=5)return;
            static object Sample(string text)=>new{length=text.EnumerateRunes().Count(),start=string.Concat(text.EnumerateRunes().Take(20))};
            c.Samples.Add(Sample(source));
        }
    }
    private readonly Dictionary<string,Counter> unsent=new(StringComparer.Ordinal);
    internal void NotSent(string reason,string source)
    {
        lock(this){
            if(!unsent.TryGetValue(reason,out var counter))unsent[reason]=counter=new();
            counter.Total++;revision++;
            if(counter.Samples.Count>=3)return;
            string sample=string.Concat(SafeDiagnosticOutput.Redact(source).EnumerateRunes().Take(60));
            if(!counter.Samples.Contains(sample))counter.Samples.Add(sample);
        }
    }
    private readonly List<int> lateDurations=[];
    private long readyAtFinish,skipTranslated,skipOriginal;
    private bool completionReported;
    private int receivedNotPainted;
    private (int Pages,int Catalog,int First,int Late,int Translated,int NoCandidate,int Ambiguous,int Diverged) custom;
    private readonly Dictionary<string,Counter> paintExamples=new(){["ambiguousExamples"]=new(),["divergedExamples"]=new(),["unpaintedExamples"]=new()};
    private long revision, finalRevision=-1;
    private long nextReport=Environment.TickCount64+60000;
    internal static bool PathName(string path)=>path.Length is >0 and <=80&&path.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_');
    private Counter? For(string path)
    {
        if(!PathName(path))return null;
        if(!paths.TryGetValue(path,out var value)&&paths.Count<72)paths[path]=value=new();
        return value;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    internal void Block(string path,string source)
    {
        if(For(path) is not {} c)return;
        c.Total++;revision++;
        if(c.Samples.Count<5){var chars=source.EnumerateRunes().ToArray();c.Samples.Add(new{length=chars.Length,start=string.Concat(chars.Take(20))});}
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    internal void Read(JsonElement receipt)
    {
        if(receipt.ValueKind!=JsonValueKind.Object||!receipt.TryGetProperty("revealReport",out var data)||data.ValueKind!=JsonValueKind.Object)return;
        if(data.TryGetProperty("customPaint",out var paint)&&paint.ValueKind==JsonValueKind.Object){
            int Count(string name)=>paint.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out var n)?Math.Max(0,n):0;
            int missed=Count("receivedNotPainted");
            if(missed>receivedNotPainted){receivedNotPainted=missed;revision++;}
            var counts=(Count("pages"),Count("catalog"),Count("first"),Count("late"),Count("translated"),Count("noCandidate"),Count("ambiguous"),Count("diverged"));
            foreach(var (label,examples) in paintExamples){
                if(!paint.TryGetProperty(label,out var samples)||samples.ValueKind!=JsonValueKind.Array)continue;
                foreach(var sample in samples.EnumerateArray().Skip(examples.Samples.Count).Take(5-examples.Samples.Count))
                    if(sample.ValueKind==JsonValueKind.Object&&sample.TryGetProperty("length",out var length)&&length.ValueKind==JsonValueKind.Number&&length.TryGetInt32(out int size)&&size>0&&
                        sample.TryGetProperty("start",out var start)&&start.ValueKind==JsonValueKind.String&&start.GetString() is {} text)
                        examples.Samples.Add(new{length=size,start=string.Concat(text.EnumerateRunes().Take(20))});
            }
            if(custom!=counts){custom=counts;revision++;}
        }
        if(data.TryGetProperty("blocks",out var blocks)&&blocks.ValueKind==JsonValueKind.Object)
            foreach(var row in blocks.EnumerateObject().Take(72))
            {
                var v=row.Value;
                if(v.ValueKind!=JsonValueKind.Object||!v.TryGetProperty("n",out var n)||n.ValueKind!=JsonValueKind.Number||!n.TryGetInt32(out int count)||count<=0||For(row.Name) is not {} c)continue;
                c.Total+=count;revision++;
                if(!v.TryGetProperty("s",out var examples)||examples.ValueKind!=JsonValueKind.Array)continue;
                foreach(var x in examples.EnumerateArray().Take(5-c.Samples.Count))
                    if(x.ValueKind==JsonValueKind.Object&&x.TryGetProperty("length",out var length)&&length.ValueKind==JsonValueKind.Number&&length.TryGetInt32(out var size)&&size>0&&
                        x.TryGetProperty("start",out var prefix)&&prefix.ValueKind==JsonValueKind.String&&prefix.GetString() is {Length:<=80} text)
                        c.Samples.Add(new{length=size,start=string.Concat(text.EnumerateRunes().Take(20))});
            }
        if(!data.TryGetProperty("pages",out var rows)||rows.ValueKind!=JsonValueKind.Array)return;
        foreach(var row in rows.EnumerateArray().Take(512))
        {
            if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("result",out var reason)||reason.ValueKind!=JsonValueKind.String)continue;
            string? kind=reason.GetString();
            switch(kind)
            {
                case "readyAtFinish": readyAtFinish++;break;
                case "skipTranslated": skipTranslated++;break;
                case "skipOriginal": skipOriginal++;break;
                case "late":
                    if(row.TryGetProperty("ms",out var delay)&&delay.TryGetInt32(out int ms)&&ms>=0)lateDurations.Add(ms);
                    break;
                default:continue;
            }
            revision++;
        }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
    internal void Report(string session,string game,bool final=false)
    {
        long now=Environment.TickCount64;
        if(final ? revision==finalRevision : now<nextReport)return;
        if(final)finalRevision=revision;
        nextReport=now+60000;
        string id="session="+session+" game="+game+" final="+final;
        if(final&&!completionReported)
        {
            completionReported=true;
            lateDurations.Sort();
            int n=lateDurations.Count;
            double median=n==0?0:(lateDurations[(n-1)/2]+(double)lateDurations[n/2])/2;
            AppLog.Write("translation-latency",id+" dialogueComplete="+JsonSerializer.Serialize(new {
                readyAtFinish,late=n,lateMedianMs=median,lateMaxMs=n==0?0:lateDurations[n-1],skipTranslated,skipOriginal,receivedNotPainted,unpaintedExamples=paintExamples["unpaintedExamples"].Samples}));
        }
        AppLog.Write("translation-latency",id+" customPaint="+JsonSerializer.Serialize(new{pages=custom.Pages,catalogMatched=custom.Catalog,firstGlyphTranslated=custom.First,afterComplete=custom.Late,neverTranslated=Math.Max(0,custom.Pages-custom.Translated),noCandidate=custom.NoCandidate,ambiguous=custom.Ambiguous,diverged=custom.Diverged,
            ambiguousExamples=paintExamples["ambiguousExamples"].Samples.Skip(paintExamples["ambiguousExamples"].Reported),divergedExamples=paintExamples["divergedExamples"].Samples.Skip(paintExamples["divergedExamples"].Reported)}));
        foreach(var examples in paintExamples.Values)examples.Reported=examples.Samples.Count;
        foreach(var (reason,counter) in unsent)
        {
            AppLog.Write("translation",id+" visibleNotSent reason="+reason+" count="+counter.Total+" examples="+JsonSerializer.Serialize(counter.Samples.Skip(counter.Reported)));
            counter.Reported=counter.Samples.Count;
        }
        foreach(var (reason,count) in discards)
        {
            AppLog.Write("translation",id+" replyDiscard reason="+reason+" count="+count.Total+(reason=="fragment"?" 漏网半句":"")+" examples="+JsonSerializer.Serialize(count.Samples.Skip(count.Reported)));
            count.Reported=count.Samples.Count;
        }
        foreach(var (path,c) in paths)
        {
            AppLog.Write("translation",id+" fragmentBlocked path="+path+" count="+c.Total+" examples="+JsonSerializer.Serialize(c.Samples.Skip(c.Reported)));
            c.Reported=c.Samples.Count;
        }
        if(paths.Count==0)AppLog.Write("translation",id+" fragmentBlocked count=0");
    }
}
