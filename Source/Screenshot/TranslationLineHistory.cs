using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// The session keeps only a bounded set of witnessed sources, never the directory.
// Diagnostics are sampled on change. Only Export() may leave the running session.
internal enum LineOrigin { Unknown, Cache, Glossary, Manual, Provider, Local }
internal enum LineState
{
    Observed, Filtered, Queued, Requested, Ready, Sent, Accepted, StillOriginal,
    Failed, Rejected, ReadOnly, Skipped, Disabled, Waiting, Replaced, Menu
}
internal sealed record TranslationLine(
    long Number,string Source,LineState State,LineOrigin Origin,int Attempts,
    int? ReadyMs,int? AcceptedMs,string Failure,bool Dialogue,bool Late)
{
    internal bool BeforeDisplay {get;init;}
    internal int OriginalReturns {get;init;}
    internal bool? LastReturnedTranslation {get;init;}
    internal bool NeedsAttention=>LastReturnedTranslation==false||Late||Failure.Length>0||State is not (LineState.Accepted or LineState.Skipped or LineState.Filtered or LineState.Menu);
    internal object Export()=>new
    {
        Number,State=State.ToString(),Origin=Origin.ToString(),Attempts,ReadyMs,AcceptedMs,Dialogue,Late,BeforeDisplay,
        OriginalReturns,LastReturnedTranslation,
        Reason=Failure.Length==0?null:TranslationAttemptStatus.Reason(Failure)
    };
    internal string Caption=>UiLanguage.Text(State switch
    {
        LineState.Menu=>"菜单控件已匹配",
        LineState.Observed=>"已取词",LineState.Queued=>"已排队",LineState.Requested=>"已发起请求",
        LineState.Ready=>"译文已就绪",LineState.Sent=>"等待组件回执",LineState.Accepted=>"组件已接收",
        LineState.StillOriginal=>"已有译文 · 仍观察到原文",LineState.Failed=>"翻译请求失败",
        LineState.Rejected=>"游戏组件未确认写入",LineState.ReadOnly=>"已取词 · 当前控件只读",
        LineState.Skipped=>"已跳过",LineState.Disabled=>"已取词 · 此版本缺译",
        LineState.Waiting=>"翻译服务暂停，等待重连",LineState.Replaced=>"等待重新翻译",
        _=>"已过滤"
    });
    internal string Via=>UiLanguage.Text(Origin switch
    {
        LineOrigin.Glossary=>"词库命中",LineOrigin.Manual=>"手动译文",LineOrigin.Cache=>"已有译文",
        LineOrigin.Provider=>"翻译服务",LineOrigin.Local=>"本地处理",_=>"尚无译文"
    });
    internal string Details()
    {
        List<string> parts=[Via,UiLanguage.FormatTemplate("请求 {0} 次",Attempts)];
        if(BeforeDisplay)parts.Add(UiLanguage.Text("显示前已请求"));
        if(ReadyMs is {} ready)parts.Add(UiLanguage.FormatTemplate("就绪 {0} ms",ready));
        if(AcceptedMs is {} accepted)parts.Add(UiLanguage.FormatTemplate("接收 {0} ms",accepted));
        if(Late)parts.Add(UiLanguage.Text("翻页后返回"));
        if(LastReturnedTranslation is {} translated)
            parts.Add(UiLanguage.Text(!translated?"本次向脚本返回原文":OriginalReturns>0?"重读时向脚本返回译文":"本次向脚本返回译文"));
        if(Failure.Length>0)parts.Add(UiLanguage.Text(TranslationAttemptStatus.Reason(Failure)));
        return string.Join("  ·  ",parts);
    }
}

internal sealed class TranslationLineHistory(TranslationRequestBudget? budget=null)
{
    internal const int Capacity=64;
    private sealed class Entry(long start,TranslationLine row)
    {
        internal readonly long Start=start;
        internal TranslationLine Row=row;
        internal string? Value;
        internal bool ReadOnly;
        internal bool Left;
        internal int Elapsed=>(int)Math.Clamp(Environment.TickCount64-Start,0,int.MaxValue);
    }
    private readonly object gate=new();
    private readonly LinkedList<Entry> order=new();
    private readonly Dictionary<string,LinkedListNode<Entry>> entries=new(StringComparer.Ordinal);
    private long number;
    private string current="";
    private TranslationLine[]? snapshot;

    internal void Reset()
    {
        lock(gate){order.Clear();entries.Clear();current="";snapshot=null;}
    }
    internal TranslationLine[] Snapshot()
    {
        lock(gate)return snapshot??=order.Select(x=>x.Row).ToArray();
    }
    private void Change(Entry e,TranslationLine row)
    {
        if(row==e.Row)return;
        e.Row=row;snapshot=null;
    }
    private Entry Get(string source,bool menu=false)
    {
        if(entries.TryGetValue(source,out var existing))return existing.Value;
        if(order.Count>=Capacity)
        {
            entries.Remove(order.Last!.Value.Row.Source);order.RemoveLast();
        }
        // Ahead and catalogue requests can start before the bridge observes
        // the line. Read the existing session counter without retaining a
        // second copy of the catalogue or counting a send/observe race twice.
        int prior=menu?0:budget?.Attempts(source)??0;
        var entry=new Entry(Environment.TickCount64,new(++number,source,LineState.Observed,LineOrigin.Unknown,prior,null,null,"",false,false){BeforeDisplay=prior>0});
        // A single poll may contain more than a full history of labels.
        // Keep the active dialogue slot until the page changes so its late
        // receipt and request count survive even on a busy settings screen.
        var lead=order.First;
        entries[source]=lead!=null&&lead.Value.Row.Source==current&&source!=current
            ?order.AddAfter(lead,entry):order.AddFirst(entry);
        snapshot=null;
        return entry;
    }
    internal void Page(string source)
    {
        lock(gate)
        {
            // A blank tick is not evidence of a page turn. Some engines
            // only report a message while waiting for a synchronous reply.
            if(source.Length==0||current==source&&entries.ContainsKey(source))return;
            if(entries.TryGetValue(current,out var old))old.Value.Left=true;
            current=source;
            var e=Observed(source);
            e.Left=false;
            var node=entries[source];order.Remove(node);order.AddFirst(node);
            Change(e,e.Row with {Dialogue=true});snapshot=null;
        }
    }
    internal void ScriptReply(string source,bool translated)
    {
        if(string.IsNullOrEmpty(source))return;
        lock(gate)
        {
            Page(source);
            var e=entries[source].Value;
            var row=e.Row;
            // An exact startup hit may never have entered the provider queue.
            if(translated&&row.State==LineState.Observed)
                row=row with {State=LineState.Accepted,Origin=LineOrigin.Cache};
            Change(e,row with {OriginalReturns=row.OriginalReturns+(translated?0:1),LastReturnedTranslation=translated});
        }
    }
    internal void Menu(string source)
    {
        lock(gate)
        {
            if(entries.ContainsKey(source))return;
            var e=Get(source,true);
            Change(e,e.Row with {State=LineState.Menu,Origin=LineOrigin.Glossary});
        }
    }
    private Entry Observed(string source)
    {
        var e=Get(source);
        // The same word in dialogue is an independent observation. A button
        // hit cannot satisfy or hide a later request for the dialogue.
        if(e.Row.State!=LineState.Menu)return e;
        order.Remove(entries[source]);entries.Remove(source);
        return Get(source);
    }
    internal void Observe(string source,bool readOnly=false)
    {
        lock(gate)
        {
            var e=Observed(source);
            e.ReadOnly=readOnly;
            if(!readOnly&&e.Row.State==LineState.ReadOnly)Change(e,e.Row with {State=LineState.Ready});
        }
    }
    internal void Note(string source,LineState state,string failure="")
    {
        lock(gate)
        {
            if(!entries.TryGetValue(source,out var node))return;
            var e=node.Value;
            if(state is LineState.Queued or LineState.Waiting or LineState.Disabled or LineState.Filtered
                &&e.Row.State is not (LineState.Observed or LineState.Waiting or LineState.Queued or LineState.Disabled or LineState.Filtered))return;
            if(state==LineState.StillOriginal&&e.Row.ReadyMs is null)return;
            if(state==e.Row.State&&failure==e.Row.Failure)return;
            Change(e,e.Row with {State=state,Failure=failure});
        }
    }
    internal void Submitted(IEnumerable<string> sources)
    {
        lock(gate)
        {
            foreach(var source in sources)
            {
                if(!entries.TryGetValue(source,out var node))continue;
                var e=node.Value;
                if(e.Row.State==LineState.Menu)continue;
                int sent=budget?.Attempts(source)??e.Row.Attempts+1;
                Change(e,e.Row with {State=LineState.Requested,Attempts=Math.Max(sent,e.Row.Attempts),Failure=""});
            }
        }
    }
    internal bool NeedsOrigin(string source,string value)
    {
        lock(gate)return entries.TryGetValue(source,out var node)&&node.Value.Value!=value;
    }
    internal void Ready(string source,string value,LineOrigin via,string failure="")
    {
        lock(gate)
        {
            if(!entries.TryGetValue(source,out var node)||value.Length==0||value==source)return;
            var e=node.Value;
            if(e.Row.State==LineState.Menu)return;
            bool same=e.Value==value;
            if(same&&via==LineOrigin.Cache&&e.Row.State is not (LineState.Observed or LineState.Queued))return;
            if(same&&e.Row.Origin==via&&e.Row.Failure==failure&&e.Row.State is LineState.Ready or LineState.ReadOnly or LineState.Accepted or LineState.Sent or LineState.Rejected)return;
            e.Value=value;
            Change(e,e.Row with {Origin=via,State=e.ReadOnly?LineState.ReadOnly:LineState.Ready,
                ReadyMs=e.Elapsed,AcceptedMs=null,Failure=failure,Late=e.Left&&via==LineOrigin.Provider});
        }
    }
    internal void Delivery(string source,string value,LineState state)
    {
        lock(gate)
        {
            if(!entries.TryGetValue(source,out var node)||source==value)return;
            var e=node.Value;
            if(e.Row.State==LineState.Menu)return;
            if(e.Value!=value&&state!=LineState.Sent)return; // stale writeback
            e.Value=value;
            Change(e,e.Row with {State=state,AcceptedMs=state==LineState.Accepted?e.Elapsed:null});
        }
    }
    internal void Delivery(JsonArray rows,LineState state)
    {
        foreach(var row in rows)
            if(row?["source"]?.GetValue<string>() is {} source&&row["text"]?.GetValue<string>() is {} value)
                Delivery(source,value,state);
    }
}
