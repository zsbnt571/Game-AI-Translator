namespace ScreenshotTranslationUiTester;

// One instance belongs to one running translation session, shared by every priority lane.
internal sealed partial class TranslationRequestBudget
{
    private sealed class Entry
    {
        internal int Sent, Previous, Repeated;
        internal string LastBad="";
        internal string? Held;
        internal string? DeterministicFailure;
        internal bool Repaired;
        internal bool NameRetried;
    }
    private readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    private readonly object gate=new();
    internal Action<string[]>? OnSend {get;set;}
    internal Action<string,string>? OnDiscard {get;set;}
    internal int Attempts(string source)
    {
        lock(gate)return entries.TryGetValue(source,out var entry)?entry.Sent+entry.Previous:0;
    }
    internal string? Blocked(string source,bool changedStrategy)
    {
        lock(gate)
        {
            if(!entries.TryGetValue(source,out var entry))return null;
            if(entry.Held!=null)return entry.Held;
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
    // A deliberate retry or changed translation inputs start a fresh window.
    // A timer, unrelated success or new poll never replenishes an exhausted source.
    internal void RetryFailed(string source)
    {
        lock(gate)
        {
            if(!entries.TryGetValue(source,out var item))return;
            restored.Remove(source);
            entries[source]=new Entry{Previous=item.Previous+item.Sent};
        }
    }
    internal void ChangeLocale(TranslationWorkspaceStore workspace,ApiSettings settings,EmbeddedTextSyntax syntax,
        string locale,IReadOnlyDictionary<string,string> terms)
    {
        if(activeLocale==locale)return;
        var history=workspace.Issues();
        lock(gate)
        {
            restored.Clear();
            foreach(var key in entries.Keys.ToArray())RetryFailed(key);
            Attach(workspace,settings,syntax,locale,history,terms);
        }
    }
    internal void Succeeded(string source)
    {
        lock(gate)
        {
            restored.Remove(source);
            if(entries.TryGetValue(source,out var entry))
            {
                entry.Held=null;entry.Repeated=0;entry.LastBad="";entry.DeterministicFailure=null;
            }
        }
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
    internal void Rejected(string source,string reason,string? reply=null)
    {
        lock(gate)
        {
            if(entries.TryGetValue(source,out var entry))
            {
                if(reason is "placeholder-mismatch" or "numeric-mismatch")entry.DeterministicFailure=reason;
                if(ContentFailure(reason)&&!string.IsNullOrWhiteSpace(reply)&&reply.Length<2048)
                {
                    var tag=TranslationAttemptStatus.TextHash(reason+"\n"+reply.Trim());
                    entry.Repeated=entry.LastBad==tag?entry.Repeated+1:1;
                    entry.LastBad=tag;
                    if(entry.Repeated>=2)entry.Held=reason;
                }
                else{entry.LastBad="";entry.Repeated=0;}
            }
        }
        OnDiscard?.Invoke(reason,source);
    }
    internal (int OverTwo,int Maximum) Counts()
    {
        lock(gate)return(entries.Values.Count(e=>e.Sent+e.Previous>2),entries.Count==0?0:entries.Values.Max(e=>e.Sent+e.Previous));
    }
}
