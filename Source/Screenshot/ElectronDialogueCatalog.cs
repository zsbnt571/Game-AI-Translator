using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Restrict the fallback to data containing repeated, structured dialogue.
// A web package, a JS bundle or an arbitrary string table alone is not evidence.
internal static class ElectronDialogueCatalog
{
    internal const string Id="web-electron", Engine="JSON Dialogue";
    private static bool Content(string path)=>!path.Split('/').Any(part=>
        part.ToLowerInvariant() is "node_modules" or ".git" or "package.json" or "package-lock.json" or "locales");
    private static IEnumerable<string> Files(WebGameArchive archive)=>archive.Names.Where(path=>
        path.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&Content(path)).Order(StringComparer.Ordinal);
    private static IEnumerable<string> Pages(WebGameArchive archive)=>archive.Names.Where(path=>
        Path.GetExtension(path).ToLowerInvariant() is (".js" or ".mjs" or ".cjs" or ".html" or ".htm") && Content(path))
        .Order(StringComparer.Ordinal);
    private static string? Paragraph(JsonElement value)
    {
        if(value.ValueKind!=JsonValueKind.String || value.GetString() is not {Length:>0 and <=6000} text
            || text.Contains('\0') || string.IsNullOrWhiteSpace(text))return null;
        return text.Trim();
    }
    private static IEnumerable<string> Lines(JsonElement n,bool paragraphs=false)
    {
        if(n.ValueKind==JsonValueKind.Array)
        {
            foreach(var child in n.EnumerateArray())
            {
                if(paragraphs && Paragraph(child) is {} paragraph)yield return paragraph;
                else if(child.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    foreach(string line in Lines(child))yield return line;
            }
            yield break;
        }
        if(n.ValueKind!=JsonValueKind.Object)yield break;
        bool dialogue=n.TryGetProperty("type",out var type)&&type.ValueKind==JsonValueKind.String
            &&type.GetString() is "message" or "dialogue" or "say" or "choice" or "narration" or "line"
            ||n.TryGetProperty("speaker",out _)||n.TryGetProperty("from",out _)||n.TryGetProperty("branch",out _);
        foreach(var field in n.EnumerateObject())
        {
            bool body=field.Name is "text" or "message" or "dialogue";
            if(field.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                // A renderer shows each paragraph separately. Other lists can hold flags,
                // resource names or commands, and nested objects need their own dialogue tag.
                bool list=dialogue && (body || field.Name is "paras" or "paragraphs" or "lines" or "texts" or "messages" or "dialogues");
                foreach(string line in Lines(field.Value,list))yield return line;
            }
            else if(dialogue && body && Paragraph(field.Value) is {} text)yield return text;
        }
    }
    internal static bool Detect(WebGameArchive archive)
    {
        long budget=12*1024*1024;
        foreach(string file in Files(archive).Take(128))
        {
            long size=archive.Size(file);
            if(size<24||size>budget||size>4*1024*1024)continue;
            budget-=size;
            try
            {
                using var json=JsonDocument.Parse(archive.Text(file,4*1024*1024).TrimStart('\uFEFF'));
                if(Lines(json.RootElement).Where(RpgTextCatalog.IsText).Distinct(StringComparer.Ordinal).Take(3).Count()==3)return true;
            }
            catch(Exception e)when(e is JsonException or IOException or ArgumentException or InvalidDataException){}
        }
        return false;
    }
    internal static RpgTextCatalogResult Read(WebGame game,CancellationToken token)
    {
        using var archive=new WebGameArchive(game.Archive);
        var unique=new HashSet<string>(StringComparer.Ordinal);
        var issues=new List<string>();
        var bindings=new ElectronInterfaceCatalog.Bindings();
        int count=0,examined=0;long bytes=0;
        foreach(string file in Files(archive).Concat(Pages(archive)))
        {
            token.ThrowIfCancellationRequested();
            if(++examined>4096||(bytes+=archive.Size(file))>128*1024*1024)
            {issues.Add("Web catalog limit");break;}
            try
            {
                string raw=archive.Text(file,8*1024*1024).TrimStart('\uFEFF');
                string extension=Path.GetExtension(file).ToLowerInvariant();
                using var json=extension==".json"?JsonDocument.Parse(raw):null;
                if(json!=null)bindings.Add(json.RootElement);
                var values=json!=null?Lines(json.RootElement).Concat(ElectronInterfaceCatalog.Data(json.RootElement)):
                    extension is ".html" or ".htm"?ElectronInterfaceCatalog.Html(raw):ElectronInterfaceCatalog.Script(raw,token,bindings);
                int before=unique.Count;
                foreach(string value in values)
                {
                    token.ThrowIfCancellationRequested();
                    // Only the structured dialogue reader admits a single letter.
                    // UI labels already reject one-character keys and identifiers.
                    if(RpgTextCatalog.IsText(value)||json!=null&&value.Length==1&&char.IsLetter(value[0]))unique.Add(value);
                    if(unique.Count>100000)throw new IOException("网页游戏文本数量超过限制。");
                }
                if(json!=null||unique.Count>before)count++;
            }
            catch(Exception e)when(e is JsonException or IOException or ArgumentException or InvalidDataException)
            {issues.Add(file);if(unique.Count>100000)break;}
        }
        return new(unique.ToArray(),count,issues.ToArray())
        {
            ReadCompleted=issues.Count==0&&archive.UnreadableEntries==0,
            StandaloneDialogue=unique.Where(s=>s.Length==1).ToHashSet(StringComparer.Ordinal)
        };
    }
    // Only a Fusion preference is persisted. The game, package and profile stay untouched.
    private static string Marker(string exe)=>Path.Combine(WebGameAdapter.Storage(exe),"electron-dom.ready");
    internal static bool Registered(string exe)=>File.Exists(Marker(exe));
    internal static void Register(string exe)
    {
        if(WebGameAdapter.Detect(exe)?.Engine!=Engine)throw new IOException("网页翻译组件或资源包已变化，请重新应用翻译。");
        Directory.CreateDirectory(WebGameAdapter.Storage(exe));
        File.WriteAllText(Marker(exe),"Fusion-Electron-1");
    }
    internal static void Forget(string exe)=>File.Delete(Marker(exe));
}
