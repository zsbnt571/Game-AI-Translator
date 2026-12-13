namespace ScreenshotTranslationUiTester;

// Both draw-time readers receive one complete snapshot. Slot indices stay
// in translation order and the original spelling of every number is retained.
internal static class NumericBridgeRules
{
    internal static object[] Startup(string exe,ApiSettings? settings,IReadOnlyDictionary<string,string> entries)
    {
        if(settings is not {PreserveNumbers:true}||entries.Count==0)return [];
        var manual=TranslationWorkspaceStore.For(exe,settings).Snapshot().Manual;
        var formats=new TranslationFieldFormats{Language=settings.TargetLanguage};
        foreach(string owner in entries.Keys)
            if(owner.Length<=480 && owner.Any(c=>char.IsAsciiDigit(c)||c is '%' or '{'))formats.Add(owner);
        return Snapshot(formats.Export(s=>entries.TryGetValue(s,out string? t)?t:null,manual));
    }

    internal static object[] Snapshot(IEnumerable<TranslationFieldFormats.WireRule> rows)
    {
        var table=new List<object>();int size=2;
        foreach(var row in rows)
        {
            if(row.Parts.Length!=row.Slots.Length+1||row.Slots.Length is <1 or >6)continue;
            // A quantity that depends on inflection blocks this match. A
            // conflicting or incomplete group must fall back to normal lookup.
            object[] entry=[row.Owner,row.Parts,row.Target,row.Authored?1:0,row.Category!=null?1:0];
            size+=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(entry).Length+1;
            if(size>160*1024||table.Count>=2048)return [];
            table.Add(entry);
        }
        return table.ToArray();
    }
}
