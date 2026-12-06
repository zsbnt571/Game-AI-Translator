namespace ScreenshotTranslationUiTester;

// Evidence belongs to the current or last observed session of one game and edition.
internal sealed class PreloadObservations(string exe,ApiSettings settings)
{
    internal sealed record Row(string Source,bool Prepared);
    internal sealed record Sample(DateTime At,Row[] Rows,bool Limited);
    private readonly Dictionary<string,Row> rows=new(StringComparer.Ordinal);
    private readonly Lazy<CatalogTranslationPreparation.Document?> prepared=new(()=>CatalogTranslationPreparation.Read(exe,settings));
    private bool dirty,limited;
    private long lastSave;
    private static string FileFor(string exe,ApiSettings settings)=>Path.Combine(TranslationRoute.DataRoot(exe),"observations",
        RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl))+".json");
    internal void Observe(string source)
    {
        if(source.Length is 0 or >6000||rows.ContainsKey(source))return;
        if(rows.Count>=50000){limited=true;return;}
        rows[source]=new(source,prepared.Value?.Entries.TryGetValue(source,out var entry)==true&&!string.IsNullOrWhiteSpace(entry.Translation));
        dirty=true;
    }
    internal void Flush(bool force=false)
    {
        if(!dirty||!force&&lastSave!=0&&Environment.TickCount64-lastSave<10000)return;
        lastSave=Environment.TickCount64;
        try{CatalogPersistence182.Write(FileFor(exe,settings),new Sample(DateTime.UtcNow,rows.Values.ToArray(),limited));dirty=false;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
    }
    internal static Sample? Read(string exe,ApiSettings settings)=>CatalogPersistence182.Read<Sample>(FileFor(exe,settings));
    internal static string Describe(string exe,ApiSettings settings)
    {
        var sample=Read(exe,settings);
        if(sample?.Rows is not {Length:>0} seen)return UiLanguage.Text("尚无实际显示记录。");
        var locations=TranslationOriginIndex.ReadSaved(exe,settings)?.Entries.ToLookup(e=>e.Source,StringComparer.Ordinal);
        int hits=seen.Count(s=>s.Prepared);
        var lines=new List<string>{UiLanguage.FormatTemplate("实际出现的不同原句中，预译命中 {0}/{1}（{2}）。",hits,seen.Length,((double)hits/seen.Length).ToString("P1"))};
        if(sample.Limited)lines.Add(UiLanguage.Text("显示记录已达上限。"));
        foreach(var group in seen.Where(s=>!s.Prepared).SelectMany(s=>(locations?[s.Source].Select(e=>Path.IsPathRooted(e.File)?Path.GetFileName(e.File):e.File).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct()
                ??Enumerable.Empty<string>()).DefaultIfEmpty(UiLanguage.Text("来源未知")).Select(file=>(file,s.Source))).GroupBy(p=>p.file).OrderBy(g=>g.Key))
        {
            lines.Add(group.Key+" ("+group.Count()+")");
            lines.AddRange(group.Select(p=>"  "+p.Source));
        }
        return string.Join(Environment.NewLine,lines);
    }
}
