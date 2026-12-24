namespace ScreenshotTranslationUiTester;

// Incremental polls need not repeat an unchanged display. Hold unknown strings
// until their prefixes stop growing, before observation, cache or provider lookup.
internal sealed class VisibleTextStability(Action<string>? blocked=null)
{
    private readonly Dictionary<string,long> pending=new(StringComparer.Ordinal);
    private readonly HashSet<string> settled=new(StringComparer.Ordinal);
    internal void Clear(){pending.Clear();settled.Clear();}
    internal void SawGrowth(string prefix)
    {
        if(pending.Remove(prefix)|settled.Remove(prefix))blocked?.Invoke(prefix);
    }
    internal string[] Read(IEnumerable<string> values,string current,Func<string,bool> complete,long now,Func<string,bool>? independent=null)
    {
        var result=new List<string>();
        // Free mature rows before admitting this poll. Incremental bridges
        // may only report a label once, including on the rollover poll.
        var ready=new List<string>();
        foreach(var pair in pending.ToArray())
        {
            if(now-pair.Value<350)continue;
            pending.Remove(pair.Key);if(settled.Count>=2048)settled.Clear();settled.Add(pair.Key);ready.Add(pair.Key);
        }
        foreach(string text in values)
        {
            if(text==current||complete(text)||independent?.Invoke(text)==true||settled.Contains(text)){pending.Remove(text);result.Add(text);}
            else if(!pending.ContainsKey(text))
            {
                if(pending.Count<512)pending[text]=now;
            }
        }
        result.AddRange(ready);
        return result.Distinct(StringComparer.Ordinal).ToArray();
    }
}

// A sample can contain several controls with the same value. Suppress an old
// partial only when the same control grew and nobody still displays the shorter text.
internal sealed class UnrealWidgetTextGrowth
{
    private Dictionary<(string Class,string Path),string> previous=[];
    private int epoch=-1;
    internal string[] Advance(SourceDiagnosticSnapshot observation,IEnumerable<string> displayed)
    {
        if(!observation.Supported || observation.Partial){previous.Clear();return [];}
        var current=observation.Entries.Where(row=>row.Kind=="umg-visible" && !string.IsNullOrWhiteSpace(row.Path))
            .GroupBy(row=>(row.Class,row.Path))
            .Where(group=>group.Select(row=>row.Source).Distinct(StringComparer.Ordinal).Take(2).Count()==1)
            .ToDictionary(group=>group.Key,group=>group.First().Source);
        var stillVisible=displayed.Concat(observation.Entries.Select(row=>row.Source)).ToHashSet(StringComparer.Ordinal);
        var retired=new HashSet<string>(StringComparer.Ordinal);
        if(epoch==observation.Epoch)
            foreach(var (slot,text) in current)
                if(previous.TryGetValue(slot,out var old) && text.Length>old.Length && text.StartsWith(old,StringComparison.Ordinal)
                    && !stillVisible.Contains(old))retired.Add(old);
        previous=current;epoch=observation.Epoch;
        return retired.ToArray();
    }
}
