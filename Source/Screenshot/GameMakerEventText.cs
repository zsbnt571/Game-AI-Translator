using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Some compiled exports still ship uncompiled localization tables. A supported
// record has a numbered line, speaker, one dialogue line and a numeric pose.
// No bytecode, compiled string table, name, command or image is rewritten.
internal static class GameMakerEventText
{
    private sealed record Locale(string Directory,string Code);
    private sealed record Row(string Key,int Offset,string Text);
    private static readonly UTF8Encoding Strict=new(false,true);
    private const RegexOptions Flags=RegexOptions.CultureInvariant|RegexOptions.NonBacktracking|RegexOptions.Multiline;
    private static readonly Regex Entries=new(@"^Line[ \t]+([0-9]+)[ \t]*(?://[^\r\n]*)?\r?\n([^\r\n]+)\r?\n([^\r\n]*)\r?\n([0-9]+)[ \t]*\r?$",Flags);
    private static readonly Regex Control=new(@"[\\@#%{}<>\[\]\x00-\x1F\u2028\u2029]|\$\w|://",Flags);
    private static string Code(string name)=>name.ToLowerInvariant() switch
    {
        "eng"=>"en","chn" or "cn" or "chinese"=>"zh","jp" or "jpn"=>"ja","kor"=>"ko","rus"=>"ru",
        "spa"=>"es","ger" or "deu"=>"de","fra" or "fre"=>"fr","pol"=>"pl",
        _=>TranslationLanguagePolicy.Canonical(name)
    };
    private static IEnumerable<string> Children(string root)=>
        Directory.EnumerateDirectories(root).Take(64).Where(Folder);
    private static IEnumerable<Locale[]> Groups(string exe)
    {
        string home=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        if(!Folder(home))yield break;
        foreach(string parent in Children(home).Prepend(home))
        foreach(string key in new[]{"lang","languages","locale","translations"})
        {
            string folder=Path.Combine(parent,key);
            if(!Folder(folder))continue;
            var locales=Children(folder).Select(d=>new Locale(d,Code(Path.GetFileName(d))))
                .Where(l=>l.Code is "en" or "zh" or "ja" or "ko" or "de" or "fr" or "pl" or "es" or "ru")
                .Where(l=>Find(l.Directory,"*.txt").Any()).ToArray();
            if(locales.Length>=2)yield return locales;
        }
    }
    private static Locale? Source(Locale[] group,string preferred)
    {
        string code=Code(preferred);
        if(code.Length==0)code=group.Any(p=>p.Code=="en")?"en":group[0].Code;
        var choices=group.Where(p=>p.Code==code).ToArray();
        return choices.Length==1?choices[0]:null;
    }
    internal static bool Detect(string exe)
    {
        try
        {
            if(GameMakerGameAdapter.Detect(exe) is not {HasVmCode:false})return false;
            if(GameMakerFontTable.Detect(exe))return true;
            foreach(var group in Groups(exe).Take(4))
            {
                if(Source(group,"") is not {} selected)continue;
                foreach(var file in Find(selected.Directory,"*.txt").Take(3))
                {
                    using var stream=File.OpenRead(file);
                    if(stream.Length is <20 or >Limit)continue;
                    var data=Bytes(stream,Math.Min(8192,stream.Length));
                    if(Entries.Matches(Encoding.UTF8.GetString(data).TrimStart('\uFEFF')).Take(2).Count()==2)return true;
                }
            }
        }
        catch(Exception e)when(Recoverable(e)){}
        return false;
    }
    private static (string Body,Row[] Rows) Parse(byte[] raw)
    {
        string body=Strict.GetString(raw);
        var rows=new List<Row>();
        var occurrences=new Dictionary<string,int>(StringComparer.Ordinal);
        int bom=body.StartsWith('\uFEFF')?1:0;
        foreach(Match match in Entries.Matches(body[bom..]))
        {
            var g=match.Groups;
            if(g[1].Length>9||g[2].Length>256||g[4].Length>8||g[3].Length>8192)continue;
            // Some records reuse a displayed line number. An occurrence is
            // only aligned if its speaker, pose and original also agree.
            int occurrence=occurrences.GetValueOrDefault(g[1].Value);
            occurrences[g[1].Value]=occurrence+1;
            string value=g[3].Value;
            string text=value.Trim();
            if(text.Length==0||Control.IsMatch(text)||!RpgTextCatalog.IsText(text))continue;
            rows.Add(new(g[1].Value+"#"+occurrence+"\n"+g[2].Value+"\n"+g[4].Value,bom+g[3].Index+value.Length-value.TrimStart().Length,text));
            if(rows.Count>50000)throw new InvalidDataException();
        }
        return (body,rows.ToArray());
    }
    private static byte[] Load(string path,ScenarioCatalog scan)
    {
        using var file=File.OpenRead(path);
        scan.Reserve(file.Length);
        return Bytes(file,file.Length);
    }
    internal static void Read(GameInfo game,ScenarioCatalog scan,string preferred)
    {
        if(!Detect(game.ExePath))throw new InvalidDataException();
        if(GameMakerFontTable.Detect(game.ExePath)){GameMakerFontTable.Read(game,scan);return;}
        var originals=ScenarioFilePatch.Originals(game);
        foreach(var group in Groups(game.ExePath))
        {
            if(Source(group,preferred) is not {} selected)continue;
            foreach(string file in Find(selected.Directory,"*.txt"))
                scan.Try(file,()=>{
                    var data=Load(originals.GetValueOrDefault(file,file),scan);
                    var rows=Parse(data).Rows;
                    if(rows.Length>0)scan.Add(file,"",data,"utf-8",rows.Select(r=>new Line(r.Offset,r.Text,"gamemaker-event")),selected.Code);
                });
        }
    }
    internal static void Prepare(GameInfo game,string preferred,IReadOnlyDictionary<string,string> saved,ScenarioFilePatch patch,CancellationToken token)
    {
        if(GameMakerFontTable.Detect(game.ExePath))
        {
            GameMakerFontTable.Prepare(game,preferred,saved,patch,token);
            return;
        }
        var scan=new ScenarioCatalog(token,default,preferred);
        foreach(var group in Groups(game.ExePath))
        {
            if(Source(group,preferred) is not {} selected)continue;
            foreach(string file in Find(selected.Directory,"*.txt"))
            {
                var raw=Load(file,scan);
                var source=Parse(raw);
                var translated=new Dictionary<string,(string Original,string Replacement)>(StringComparer.Ordinal);
                foreach(var row in source.Rows)
                {
                    if(!saved.TryGetValue(row.Text,out var t)||string.IsNullOrWhiteSpace(t)||t.Length>2048||
                        t==row.Text||Control.IsMatch(t)||t.Any(char.IsControl))continue;
                    translated.Add(row.Key,(row.Text,t));
                }
                if(translated.Count==0)continue;
                // Locale names and runtime fallback order are not authoritative.
                // Only mirror an exact match of id, speaker, pose and source text.
                foreach(var loc in group)
                {
                    string path=Path.Combine(loc.Directory,Path.GetFileName(file));
                    if(!Regular(path))continue;
                    var bytes=loc==selected?raw:Load(path,scan);
                    var table=loc==selected?source:Parse(bytes);
                    int start=0;
                    var buffer=new StringBuilder();
                    foreach(var r in table.Rows)
                    {
                        if(!translated.TryGetValue(r.Key,out var pair)||r.Text!=pair.Original)continue;
                        buffer.Append(table.Body,start,r.Offset-start).Append(pair.Replacement);
                        if(buffer.Length>Limit)throw new InvalidDataException();
                        start=r.Offset+r.Text.Length;
                    }
                    if(start!=0)patch.Add(path,bytes,Strict.GetBytes(buffer.Append(table.Body,start,table.Body.Length-start).ToString()));
                }
            }
        }
    }
}
