using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

// Explicitly selected HTML goes to the offline reader, never the executable
// launcher, recent-exe database or normal component installation pipeline.
internal static class ChoiceBook
{
    internal const string Host="ChoiceScript HTML";
    internal static bool IsBook(GameInfo game)=>game.Engine==Host;
    internal static string Output(string file)=>Path.GetFileNameWithoutExtension(file)+".Fusion.html";
    static string Record(GameInfo game)=>Path.Combine(WebGameAdapter.Storage(game.ExePath),"book","install.json");
    internal static bool HasRecord(GameInfo game)=>File.Exists(Record(game));
    internal static string Source(string file)
    {
        using var archive=new WebGameArchive(new FileInfo(file));
        return archive.Text(Path.GetFileName(file),16*1024*1024);
    }
    internal static GameInfo? Detect(string file)
    {
        if(!file.EndsWith(".html",StringComparison.OrdinalIgnoreCase) ||
            file.EndsWith(".Fusion.html",StringComparison.OrdinalIgnoreCase) || LibraryImport.IsMacMetadata(file))return null;
        try
        {
            file=Path.GetFullPath(file);
            using var book=NovelWebCatalog.CompiledBook(Source(file));
            return book==null ? null : new(file,Path.GetFileName(file),Host,"HTML",Output(file),SupportLevel.Planned,Path.GetDirectoryName(file));
        }
        catch(Exception ex)when(ScenarioCatalog.Recoverable(ex)){return null;}
    }
    internal static RpgTextCatalogResult Read(GameInfo game,CancellationToken token,string preferred)
        => NovelWebCatalog.Read(new(game.ExePath,Host,"ChoiceScript","",Path.GetFileName(game.ExePath),null,false,""),token,preferred);

    // Change literal dialogue and choices only. Keep the original number of
    // lines, indentation, labels, branch expressions and command arguments.
    static bool Literal(string text)=>text.Length is >0 and <=6000 && text.Trim()==text &&
        text[0] is not ('*' or '#') && !text.Any(char.IsControl) &&
        text.IndexOfAny(['{','}','<','>','\\','\u2028','\u2029'])<0;
    static bool SameMarkup(string source,string target)
    {
        static string[] Tags(string text)=>Regex.Matches(text,@"\[(?:/?[bi]|n/)\]",RegexOptions.CultureInvariant)
            .Select(m=>m.Value).ToArray();
        if(!source.Contains('[') && !source.Contains(']'))return !target.Contains('[') && !target.Contains(']');
        string[] tags=Tags(source);
        static int Brackets(string s)=>s.Count(c=>c is '[' or ']');
        return tags.Length*2==Brackets(source) && Brackets(target)==Brackets(source) && tags.SequenceEqual(Tags(target));
    }
    internal static string Translate(string html,IReadOnlyDictionary<string,string> saved,CancellationToken token)
    {
        using var doc=NovelWebCatalog.CompiledBook(html)??throw new InvalidDataException();
        int start=html.IndexOf(NovelWebCatalog.SceneMarker,StringComparison.Ordinal)+NovelWebCatalog.SceneMarker.Length;
        int end=html.IndexOf("</script>",start,StringComparison.OrdinalIgnoreCase);
        var scenes=JsonNode.Parse(doc.RootElement.GetRawText(),documentOptions:new(){MaxDepth=16})!.AsObject();
        long total=0;
        int count=0;
        foreach(var scene in scenes)
        {
            if(scene.Value is not JsonObject entry || entry["lines"] is not JsonArray lines)continue;
            bool list=false;
            for(int i=0;i<lines.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                if(lines[i] is not JsonValue scalar || !scalar.TryGetValue<string>(out var raw))continue;
                string line=raw.Trim();
                if(line.Length==0 || list && char.IsWhiteSpace(raw[0]))continue;
                list=line=="*scene_list" || line=="*stat_chart" || line=="*achievement" || line.StartsWith("*achievement ",StringComparison.Ordinal);
                if(line.StartsWith('*') && (!Regex.IsMatch(line,@"^\*(?:if|elseif|else|selectable_if)\b",RegexOptions.IgnoreCase)
                    || !line.Contains('#')))continue;
                int marker=line[0] is '*' or '#' ? line.IndexOf('#')+1 : 0;
                string text=line[marker..].TrimStart();
                if(!Literal(text) || !saved.TryGetValue(text,out string? target) || string.IsNullOrEmpty(target)
                    || target==text || !Literal(target) || target.Contains('#') || !SameMarkup(text,target))continue;
                int position=raw.Length-raw.TrimStart().Length+line.Length-text.Length;
                if((total+=target.Length)>8*1024*1024)throw new InvalidDataException();
                lines[i]=raw[..position]+target+raw[(position+text.Length)..];
                count++;
            }
        }
        if(count==0)throw new IOException(UiLanguage.Text("脚本不完整、重名或没有可用译文，未写入。"));
        string json=scenes.ToJsonString();
        if(json.Length>32*1024*1024 || json.Contains("</script",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        return html[..start]+json+html[end..];
    }
    internal static void Change(GameInfo game,bool restore,IReadOnlyDictionary<string,string> saved,CancellationToken token)
    {
        if(!IsBook(game))throw new InvalidOperationException();
        string file=game.ExePath;
        if(restore){OwnedGameFiles.Restore(file,Record(game),()=>{});return;}
        var source=Source(file);
        byte[] bytes=new UTF8Encoding(false,true).GetBytes(Translate(source,saved,token));
        string name=Output(file);
        token.ThrowIfCancellationRequested();
        OwnedGameFiles.Install(file,Record(game),"choice-book-v1",new Dictionary<string,byte[]>{{name,bytes}},
            new HashSet<string>{name},()=>{token.ThrowIfCancellationRequested();if(Source(file)!=source)throw new IOException();});
    }
}
