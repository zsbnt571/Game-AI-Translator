namespace ScreenshotTranslationUiTester;

// One instance belongs to one running translation session, shared by every priority lane.
internal sealed class TranslationRequestBudget
{
    private sealed class Entry
    {
        internal int Sent;
        internal string? DeterministicFailure;
        internal bool Repaired;
        internal bool NameRetried;
    }
    private readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    private readonly object gate=new();
    internal Action<string[]>? OnSend {get;set;}
    internal Action<string,string>? OnDiscard {get;set;}
    internal string? Blocked(string source,bool changedStrategy)
    {
        lock(gate)
        {
            if(!entries.TryGetValue(source,out var entry))return null;
            if(entry.DeterministicFailure!=null && (!changedStrategy||entry.Repaired))return entry.DeterministicFailure;
            return entry.Sent>=4?"request-limit":null;
        }
    }
    internal sealed class Limit(string reason):Exception(reason);
    internal void BeforeSend(IEnumerable<string> sources,bool changedStrategy)
    {
        var keys=sources.Distinct(StringComparer.Ordinal).ToArray();
        lock(gate)
        {
            foreach(var key in keys)if(Blocked(key,changedStrategy) is {} reason)throw new Limit(reason);
            foreach(var key in keys)
            {
                if(!entries.TryGetValue(key,out var entry))entries[key]=entry=new();
                entry.Sent++;
                if(entry.DeterministicFailure!=null)entry.Repaired=true;
            }
        }
        OnSend?.Invoke(keys);
    }
    internal bool TryRetryName(string source)
    {
        lock(gate)
        {
            if(!entries.TryGetValue(source,out var item) || item.NameRetried || Blocked(source,false)!=null)return false;
            item.NameRetried=true;
            return true;
        }
    }
    internal void Rejected(string source,string reason)
    {
        lock(gate)
            if(reason is "placeholder-mismatch" or "numeric-mismatch" && entries.TryGetValue(source,out var entry))
                entry.DeterministicFailure=reason;
        OnDiscard?.Invoke(reason,source);
    }
    internal (int OverTwo,int Maximum) Counts()
    {
        lock(gate)return(entries.Values.Count(e=>e.Sent>2),entries.Count==0?0:entries.Values.Max(e=>e.Sent));
    }
}
