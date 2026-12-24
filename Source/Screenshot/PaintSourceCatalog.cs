using System.Text;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// Queue only the source identities. Expansion of engine and plugin codes belongs to
// the renderer, which owns actor names, variables and the current game language.
internal sealed class PaintSourceCatalog
{
    private readonly SortedSet<string> keys=new(StringComparer.Ordinal);
    private readonly Dictionary<string,List<string>> plain=new(StringComparer.Ordinal);
    private readonly List<string> formatted=[];
    private readonly List<string> ordered=[];
    private readonly HashSet<string> registered=new(StringComparer.Ordinal);
    private int revision, scanned, delivered;
    private bool changed=true;
    internal bool Negotiated {get;set;}

    internal static string ComparisonKey(string value)
    {
        // ECMAScript WhiteSpace + LineTerminator; shared with paintKey in the bridge.
        var key=new StringBuilder(value.Length);
        foreach(char c in value)
            if(c is not (' ' or >= '\t' and <= '\r' or '\u00a0' or '\u1680' or >= '\u2000' and <= '\u200a'
                or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff'))key.Append(c);
        return key.ToString();
    }
    internal void Add(string source)
    {
        if(source.Length is 0 or >6000||!registered.Add(source))return;
        ordered.Add(source);changed=true;
        if(source.IndexOfAny(['\\','<','\u001b'])>=0){formatted.Add(source);return;}
        string key=ComparisonKey(source);
        if(!plain.TryGetValue(key,out var rows)){plain[key]=rows=[];keys.Add(key);}
        rows.Add(source);
    }
    internal void Clear()
    {
        revision++;scanned=delivered=0;changed=true;
        registered.Clear();ordered.Clear();formatted.Clear();keys.Clear();plain.Clear();
    }
    internal bool Contains(string source)=>registered.Contains(source);
    internal JsonObject? NextBatch(Func<string,bool> allowed)
    {
        if(!Negotiated||!changed)return null;
        int start=delivered,characters=0,limit=Math.Min(ordered.Count,scanned+2048);
        JsonArray rows=[];
        // Bound classification work even when an entire chunk belongs to another locale.
        while(scanned<limit&&characters<40000){
            var raw=ordered[scanned++];characters+=raw.Length;
            if(allowed(raw))rows.Add(raw);
        }
        delivered+=rows.Count;
        changed=scanned<ordered.Count;
        return new JsonObject{["revision"]=revision,["offset"]=start,["complete"]=!changed,["sources"]=rows};
    }
    internal IEnumerable<string> Candidates(string visible,bool includeFormatted)
    {
        var prefix=ComparisonKey(visible);
        if(prefix.Length==0)yield break;
        foreach(var key in keys.GetViewBetween(prefix,prefix+"\uffff"))
            foreach(var raw in plain[key])yield return raw;
        // A late-bound code at the beginning may stand for any first character.
        // The bridge disambiguates the complete list or waits for its indexed snapshot.
        if(includeFormatted)foreach(var raw in formatted)yield return raw;
    }
    internal void RestartDelivery(){scanned=delivered=0;changed=true;revision++;}
}
