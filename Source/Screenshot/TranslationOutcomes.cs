namespace ScreenshotTranslationUiTester;

internal readonly record struct TranslationOutcomes(int Seen,int Ready,int Predicted,int Reached,int Hits,
    int Requests,int Repeated,int Joined,bool Sampled)
{
    internal int Unseen=>Math.Max(0,Predicted-Reached);
    internal string Description()
    {
        static string Percent(int n,int total)=>total==0?"—":(n*100d/total).ToString("0.#")+"%";
        var a=UiLanguage.Format($"首次显示时已有译文 {Ready}/{Seen}（{Percent(Ready,Seen)}）。提前翻译命中 {Hits}/{Reached}（{Percent(Hits,Reached)}），预读后尚未显示 {Unseen} 条。");
        var b=UiLanguage.Format($"翻译请求 {Requests} 次，其中相同请求再次发出 {Repeated} 次，合并等待 {Joined} 次。包含重试，不等于计费次数。");
        return a+"\n"+b+(Sampled?"\n"+UiLanguage.Text("统计已达到采样上限。"):"");
    }
}

// First visibility per distinct source, not polls or frames. Only issued
// lookahead counts. A running request is not a cache hit. Never export keys.
internal sealed class TranslationOutcomeTracker
{
    private const int Capacity=50000;
    private readonly HashSet<string> issued=new(StringComparer.Ordinal);
    private readonly HashSet<string> visible=new(StringComparer.Ordinal);
    private readonly HashSet<string> predicted=new(StringComparer.Ordinal);
    private int ready,reached,hits,requests,repeated,joined;
    private bool sampled;
    internal void FirstDisplay(string text,bool cached)
    {
        if(visible.Count>=Capacity){sampled=true;return;}
        if(!visible.Add(text))return;
        if(cached)ready++;
        if(!predicted.Contains(text))return;
        reached++;
        if(cached)hits++;
    }
    internal void Ahead(IEnumerable<string> texts)
    {
        foreach(var text in texts)
        {
            if(predicted.Count>=Capacity){sampled=true;break;}
            if(!visible.Contains(text))predicted.Add(text);
        }
    }
    internal void Request(string digest,bool shared)
    {
        lock(issued)
        {
            if(shared){joined++;return;}
            requests++;
            if(issued.Count<Capacity){if(!issued.Add(digest))repeated++;}
            else if(issued.Contains(digest))repeated++;
            else sampled=true;
        }
    }
    internal TranslationOutcomes Snapshot()
    {
        lock(issued)return new(visible.Count,ready,predicted.Count,reached,hits,requests,repeated,joined,sampled);
    }
}

internal sealed class DialoguePace
{
    private string? last;
    private long time;
    private int streak;
    internal void Reset(){last=null;time=0;streak=0;}
    internal int Window(string? current,long now,DialoguePageLookahead? order)
    {
        if(order==null||current==null){Reset();return 3;}
        if(current!=last)
        {
            // Jumping or loading a save starts a fresh, short prediction.
            // Repeated empty polls and duplicated frames do not signal speed.
            streak=last!=null&&now>=time&&now-time<1500&&order.Next(last).FirstOrDefault()==current
                ? Math.Min(streak+1,3):0;
            last=current;time=now;
        }
        if(now-time>6000)streak=0;
        return streak>=2?8:streak==1?5:3;
    }
}
