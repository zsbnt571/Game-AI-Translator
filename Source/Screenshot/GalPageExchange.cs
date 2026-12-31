using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// A dictionary hit alone cannot say which text the player has already
// requested. Keep this distinction local to one live display epoch.
internal interface IGalCaptionHistory
{
    bool SummaryBeforeDialogue(string summary,string dialogue);
}

// One exchange per game process. The script catalogue is not an allow-list
// for text that came from a live display callback.
internal sealed class GalPageExchange
{
    private sealed record Page(long Number,string Line,bool Redraw,DateTime DeadlineUtc,ScriptReplyTurn Turn,TaskCompletionSource<string> Answer)
    {
        internal bool Deferred,Filtered;
        internal readonly TaskCompletionSource KeepOriginal=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly object gate=new();
    private readonly ScriptTranslationActivity signal=new();
    private readonly object conversation=new();
    private readonly record struct Entry(string Answer,long PageNumber);
    private readonly Dictionary<string,Entry> known=new(StringComparer.Ordinal);
    private Page? current;
    private int epoch;
    private int reports;
    private void Mark(long number,string stage)
    {
        if(reports++<512)AppLog.Write("gal-session",$"epoch={epoch} page={number} stage={stage}");
    }
    private long last;
    private bool enabled,closed;
    internal bool Enabled { get {lock(gate)return enabled&&!closed;} }
    internal Task Activity { get {lock(gate)return signal.Activity;} }
    internal bool SummaryBeforeDialogue(string summary,string dialogue)
    {
        lock(gate)
        {
            if(closed||!enabled||!known.TryGetValue(summary,out var slot))return false;
            return !known.TryGetValue(dialogue,out var body)||body.PageNumber>=slot.PageNumber||
                body.Answer.Length==0||body.Answer==dialogue;
        }
    }
    internal static bool Literal(string? s)=>ArtemisLiveConnection.Literal(s)&&
        s!.IndexOfAny(['[',']','<','>','{','}','\\','%'])<0;
    internal ScriptReplyTurn? PendingTurn(int requestEpoch,string source)
    {
        lock(gate)return enabled&&!closed&&epoch==requestEpoch&&current is {} page&&
            page.Line==source&&!page.Answer.Task.IsCompleted&&!page.KeepOriginal.Task.IsCompleted?page.Turn:null;
    }
    private void Supersede()
    {
        current?.Turn.Finish();
        current?.Answer.TrySetResult("");
        current=null;
    }
    private void Clear()
    {
        Supersede();
        known.Clear();
        signal.Reset();
    }
    internal void Stop(){lock(gate){closed=true;Clear();}}
    internal bool SkipUnsent(int requestEpoch,long number,string source)
    {
        lock(gate)
        {
            if(!enabled||closed||requestEpoch!=epoch||current is not {} page||
               number<=0||page.Number!=number||page.Line!=source||page.KeepOriginal.Task.IsCompleted||
               !page.Answer.TrySetResult(""))return false;
            // Leave the source eligible for a future redraw if the filter changes.
            page.Filtered=true;
            return true;
        }
    }
    internal bool RetryScheduled(int requestEpoch,string source,DateTime eligibleUtc)
    {
        lock(gate)
        {
            if(!enabled||closed||requestEpoch!=epoch||current is not {} page||
               page.Line!=source||page.KeepOriginal.Task.IsCompleted)return false;
            // On a first draw a short retry can still provide the answer. A
            // slot or choice can be measured and painted repeatedly. Once
            // it has already waited, do not hold the game for another backoff.
            // A ready or active attempt must always get a chance to reply.
            if(eligibleUtc<page.DeadlineUtc&&(!page.Redraw||eligibleUtc<=DateTime.UtcNow))return false;
            // Leave the entry pending for the normal retry path. A late
            // answer may populate the cache but cannot change another page.
            if(!page.Answer.TrySetResult(""))return false;
            page.Deferred=true;
            return true;
        }
    }
    internal Task<string> TranslateAsync(long number,string line,TimeSpan timeout,CancellationToken stop)
    {
        int ticket;
        lock(gate)
        {
            if(closed||!enabled||number<=last)return Task.FromResult("");
            last=number;
            ticket=epoch;
            Supersede();
        }
        if(Literal(line))return Resolve(number,ticket,line,timeout,stop);
        if(GalDisplayLines.Parse(line) is {} block)
            return TranslateBlock(number,ticket,block,timeout,stop);
        lock(gate)Mark(number,"protected");
        return Task.FromResult("");
    }

    private async Task<string> TranslateBlock(long number,int ticket,GalDisplayLines block,TimeSpan timeout,CancellationToken stop)
    {
        var start=System.Diagnostics.Stopwatch.StartNew();
        foreach(string part in block.Sources)
        {
            var remaining=timeout==Timeout.InfiniteTimeSpan?timeout:timeout-start.Elapsed;
            if(remaining!=Timeout.InfiniteTimeSpan&&remaining<=TimeSpan.Zero)break;
            string reply=await Resolve(number,ticket,part,remaining,stop).ConfigureAwait(false);
            if(reply.Length!=0)block.Put(part,reply);
            lock(gate)if(closed||!enabled||last!=number||ticket!=epoch||stop.IsCancellationRequested)return "";
        }
        lock(gate)
        {
            if(closed||!enabled||last!=number||ticket!=epoch||stop.IsCancellationRequested)return "";
            var result=block.Render();
            Mark(number,result.Length>0?"lines":"lines-original");
            return result;
        }
    }

    private async Task<string> Resolve(long number,int ticket,string line,TimeSpan timeout,CancellationToken stop)
    {
        Page page;
        lock(gate)
        {
            if(closed||!enabled||last!=number||ticket!=epoch||stop.IsCancellationRequested)return "";
            if(known.TryGetValue(line,out var entry)&&entry.Answer.Length!=0)
            {
                var saved=entry.Answer;
                Mark(number,saved==line?"identity-cache":"cache");
                signal.Returned(line,saved!=line);
                return saved==line?"":saved;
            }
            // Save slots include dates and counters. The translation worker
            // will never queue these as prose, so holding up the renderer
            // until a reply timeout would stall every newly displayed slot.
            // Preserve cached overrides and any words mixed with numbers.
            if(RpgTranslationText.IsNumericLabel(line)||
               (line.Any(char.IsDigit)&&!line.EnumerateRunes().Any(Rune.IsLetter)))
            {
                Mark(number,"numeric");
                return "";
            }
            bool redraw=known.ContainsKey(line);
            if(!redraw&&known.Count>=65536)known.Remove(known.Keys.First());
            // A late apply belongs to the last draw of this source, not to
            // whatever happens to be on screen when the response arrives.
            known[line]=new("",number);
            Mark(number,"queued");
            current=page=new(number,line,redraw,timeout==Timeout.InfiniteTimeSpan?DateTime.MaxValue:DateTime.UtcNow+timeout,
                new(conversation,ticket,number),new(TaskCreationOptions.RunContinuationsAsynchronously));
            signal.Wake();
        }
        string result="";
        try
        {
            // A provisional identity (for example a name) can arrive in
            // the same worker turn as its real translation. Allow that
            // reply to win, without holding a preserved name for 6 seconds.
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(timeout);
            var winner=await Task.WhenAny(page.Answer.Task,page.KeepOriginal.Task).WaitAsync(deadline.Token).ConfigureAwait(false);
            if(winner==page.KeepOriginal.Task&&!page.Answer.Task.IsCompleted)
                result=await page.Answer.Task.WaitAsync(TimeSpan.FromMilliseconds(140),deadline.Token).ConfigureAwait(false);
            else result=await page.Answer.Task.ConfigureAwait(false);
        }
        catch(TimeoutException){}
        catch(OperationCanceledException){}
        lock(gate)
        {
            if(current!=page||closed||!enabled)return "";
            if(stop.IsCancellationRequested){Supersede();return "";}
            if(page.KeepOriginal.Task.IsCompleted&&known.TryGetValue(line,out var resolved))
            {
                if(resolved.Answer.Length==0)known[line]=new(line,number);
                else if(resolved.Answer!=line)result=resolved.Answer;
            }
            if(page.Deferred&&known.TryGetValue(line,out var late)&&late.Answer.Length!=0&&late.Answer!=line)result=late.Answer;
            bool expired=result.Length==0&&!page.Filtered&&!page.Deferred&&!page.KeepOriginal.Task.IsCompleted;
            page.Turn.Finish(expired);
            Mark(number,result.Length!=0?"answered":page.Filtered?"filtered":page.Deferred?"deferred":expired?"timeout":"preserve");
            current=null;
            signal.Returned(line,result.Length!=0);
            return result;
        }
    }
    internal JsonElement Request(JsonObject request)
    {
        lock(gate)
        {
            if(closed)throw new IOException("Game session ended");
            object result;
            switch(request["op"]?.GetValue<string>())
            {
                case "translationPrepare":
                    Clear();epoch++;enabled=false;result=new{epoch};break;
                case "translationEnable":
                    enabled=true;result=new{epoch,enabled};break;
                case "translationDisable":
                    Clear();epoch++;enabled=false;result=new{epoch,enabled,restorePending=0};break;
                case "translationPoll":
                    var line=current?.Line??"";
                    string[] texts=line.Length==0?[]:[line];
                    result=new{epoch,texts,galPage=current?.Number??0L,currentMessage=line,scriptReplies=signal.Take(),ahead=Array.Empty<string>()};break;
                case "translationApply":
                    if(!enabled||request["epoch"]?.GetValue<int>()!=epoch){result=new{epoch,stale=true,stored=0};break;}
                    int stored=0;
                    if(request["entries"] is JsonArray entries)
                        foreach(var item in entries.OfType<JsonObject>())
                            if(item["source"]?.GetValue<string>() is {} source&&known.TryGetValue(source,out var seen)&&
                               item["text"]?.GetValue<string>() is {} answer&&Literal(answer))
                            {
                                if(answer==source)
                                {
                                    if(current?.Line==source)current.KeepOriginal.TrySetResult();
                                    continue;
                                }
                                known[source]=new(answer,seen.PageNumber);stored++;
                                if(current is {} page&&page.Line==source)page.Answer.TrySetResult(answer);
                                else Mark(seen.PageNumber,"cache-only");
                            }
                    result=new{epoch,stored};break;
                case "translationCatalog":
                    result=new{epoch,total=0,next=0,done=true,skipped=0,texts=Array.Empty<string>()};break;
                default:throw new NotSupportedException();
            }
            return JsonSerializer.SerializeToElement(result);
        }
    }
}
