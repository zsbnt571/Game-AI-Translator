namespace ScreenshotTranslationUiTester;

// Compare text content across scans of the same source selection. A changed
// line has new content. A file move, a repeated line or new offsets do not.
internal static class CatalogIncrement
{
    internal static ExperimentalRpgCatalog.Result Compare(ExperimentalRpgCatalog.Result current,
        ExperimentalRpgCatalog.Result? previous,CancellationToken token)
    {
        if(previous is null||previous.Engine!=current.Engine||previous.Entries is not {Length:>0}||
            !StringComparer.OrdinalIgnoreCase.Equals(previous.SourceCatalog?.SelectedLanguage,current.SourceCatalog?.SelectedLanguage))
            return current with{NewRows=null};
        var earlier=new HashSet<string>(StringComparer.Ordinal);
        foreach(var e in previous.Entries)
        {
            token.ThrowIfCancellationRequested();
            earlier.Add(e.Text);
        }
        // A second update (e.g. restored DLC) can arrive before translation
        // of the first one finishes. Intersect prior candidates with this
        // scan, then let Pending remove every cached or manually edited line.
        var carry=Sources(previous).ToHashSet(StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var added=new List<int>();
        for(int i=0;i<current.Entries.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            string source=current.Entries[i].Text;
            if(seen.Add(source)&&(!earlier.Contains(source)||carry.Contains(source)))added.Add(i);
        }
        return current with{NewRows=added.ToArray()};
    }

    private static IEnumerable<string> Sources(ExperimentalRpgCatalog.Result current)
    {
        if(current.NewRows is not {} rows)yield break;
        foreach(int i in rows)
            if((uint)i<(uint)current.Entries.Length)yield return current.Entries[i].Text;
    }

    internal static string[] Pending(ExperimentalRpgCatalog.Result current,IReadOnlySet<string> eligible,
        IReadOnlyDictionary<string,string> cached)=>Sources(current)
            .Where(x=>eligible.Contains(x)&&!cached.ContainsKey(x)).Distinct(StringComparer.Ordinal).ToArray();
}
