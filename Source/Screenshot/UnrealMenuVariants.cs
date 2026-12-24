using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class UnrealMenuVariants
{
    // Localized strings can be the actual source of an independent on-screen widget.
    // Offer them for explicit selection only. Do not register an FText identity, infer
    // the active locale, or put every language pack into an ordinary bulk job.
    internal static IEnumerable<ExperimentalRpgCatalog.Entry> Read(string exe,ApiSettings settings,CancellationToken token,bool inspectVariants=false)
    {
        var path=Path.Combine(UnrealGameAdapter.Storage(exe),"catalog.json");
        if(!File.Exists(path)||new FileInfo(path).Length>32*1024*1024)yield break;
        using var stream=File.OpenRead(path);using var doc=JsonDocument.Parse(stream);
        if(!doc.RootElement.TryGetProperty("entries",out var entries)||entries.ValueKind!=JsonValueKind.Array||entries.GetArrayLength()>100000)yield break;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var selected=TranslationLanguagePolicy.Selected(settings);
        foreach(var entry in entries.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if(entry.ValueKind!=JsonValueKind.Object||!entry.TryGetProperty("source",out var native)||native.ValueKind!=JsonValueKind.String||
               !entry.TryGetProperty("key",out var key)||key.ValueKind!=JsonValueKind.String||
               !entry.TryGetProperty("localized",out var locales)||locales.ValueKind!=JsonValueKind.Object||
               !entry.TryGetProperty("origins",out var origins)||origins.ValueKind!=JsonValueKind.Array||
               !origins.EnumerateArray().Any(o=>o.ValueKind==JsonValueKind.Object&&o.TryGetProperty("kind",out var k)&&k.ValueKind==JsonValueKind.String&&k.GetString()=="native-locres"))continue;
            string id=(entry.TryGetProperty("ns",out var ns)&&ns.ValueKind==JsonValueKind.String?ns.GetString():"")+" / "+key.GetString();
            foreach(var item in locales.EnumerateObject())
            {
                var language=TranslationLanguagePolicy.Canonical(item.Name);
                if(item.Value.ValueKind!=JsonValueKind.String||language.Length==0||!inspectVariants&&selected.Length>0&&!selected.Contains(language))continue;
                var source=item.Value.GetString()!;
                if(source==native.GetString()||source.Length is 0 or >6000||source.Contains('\0')||
                    !RpgTranslationText.HasTranslatableText(source,EmbeddedTextSyntax.Generic)||!inspectVariants&&!TranslationLanguagePolicy.ShouldTranslate(source,settings)||!seen.Add(inspectVariants?id+"\0"+item.Name+"\0"+source:source))continue;
                yield return new(Path.GetFileName(path),id+" · "+item.Name,source){Kind="unreal-locres-display",Language=language};
                if(seen.Count>=100000)yield break;
            }
        }
    }
}
