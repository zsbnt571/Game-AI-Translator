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
        foreach(string text in values)
        {
            if(text==current||complete(text)||independent?.Invoke(text)==true||settled.Contains(text)){pending.Remove(text);result.Add(text);}
            else if(!pending.ContainsKey(text))
            {
                if(pending.Count<512)pending[text]=now;
            }
        }
        foreach(var pair in pending.ToArray())
        {
            if(now-pair.Value<350)continue;
            pending.Remove(pair.Key);if(settled.Count>=2048)settled.Clear();settled.Add(pair.Key);result.Add(pair.Key);
        }
        return result.Distinct(StringComparer.Ordinal).ToArray();
    }
}
