namespace ScreenshotTranslationUiTester;

// Owned by the session loop. A stopped entry keeps its history but has no
// polling cost. Due items rotate even when the current language, a pending
// request, or a full queue temporarily prevents dispatch. Only the result,
// a correction or an explicit reset removes an entry.
internal sealed class TranslationRetrySchedule
{
    private sealed class Entry(int attempts,DateTime due,string code)
    {
        internal readonly (int Attempts,DateTime Due,string Code) Value=(attempts,due,code);
        internal LinkedListNode<string>? Ready;
    }
    private readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    private readonly Dictionary<string,int> reasons=new(StringComparer.Ordinal);
    private readonly LinkedList<string> ready=new();
    private readonly SortedSet<(DateTime Due,string Source)> waiting=new(
        Comparer<(DateTime Due,string Source)>.Create((left,right)=>
            left.Due==right.Due?StringComparer.Ordinal.Compare(left.Source,right.Source):left.Due.CompareTo(right.Due)));
    internal int Count=>entries.Count;
    internal int Scheduled=>waiting.Count+ready.Count;
    internal int Stopped=>entries.Count-Scheduled;
    internal IEnumerable<string> Codes=>reasons.Keys;
    internal IEnumerable<string> Keys=>entries.Keys;
    internal bool ContainsKey(string source)=>entries.ContainsKey(source);
    internal bool TryGetValue(string source,out (int Attempts,DateTime Due,string Code) value)
    {
        if(entries.TryGetValue(source,out var row)){value=row.Value;return true;}
        value=default;return false;
    }
    internal (int Attempts,DateTime Due,string Code) GetValueOrDefault(string source)=>
        entries.TryGetValue(source,out var row)?row.Value:default;
    internal (int Attempts,DateTime Due,string Code) this[string source]
    {
        get=>entries[source].Value;
        set
        {
            Remove(source);
            entries.Add(source,new(value.Attempts,value.Due,value.Code));
            reasons[value.Code]=reasons.GetValueOrDefault(value.Code)+1;
            if(value.Due!=DateTime.MaxValue)waiting.Add((value.Due,source));
        }
    }
    internal void Clear()
    {
        entries.Clear();reasons.Clear();ready.Clear();waiting.Clear();
    }
    internal void Remove(string source)
    {
        if(!entries.Remove(source,out var entry))return;
        if(entry.Ready!=null)ready.Remove(entry.Ready);
        else if(entry.Value.Due!=DateTime.MaxValue)waiting.Remove((entry.Value.Due,source));
        string reason=entry.Value.Code;
        if(--reasons[reason]==0)reasons.Remove(reason);
    }
    internal IEnumerable<string> Due(DateTime now,int limit)
    {
        for(int i=0;i<limit&&waiting.Count>0&&waiting.Min.Due<=now;i++)
        {
            var item=waiting.Min;
            waiting.Remove(item);
            entries[item.Source].Ready=ready.AddLast(item.Source);
        }
        int remaining=Math.Min(limit,ready.Count);
        while(remaining-->0&&ready.First is {} node)
        {
            ready.RemoveFirst();ready.AddLast(node);
            if(entries[node.Value].Value.Due<=now)yield return node.Value;
        }
    }
}
