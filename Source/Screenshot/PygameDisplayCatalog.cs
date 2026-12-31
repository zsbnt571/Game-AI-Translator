using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// Plain UTF-8 source only. Never import a game module, unpickle objects or
// attempt to unpack an executable. Restrict labels to literal display sinks.
internal static class PygameDisplayCatalog
{
    internal const string Engine="Pygame";
    private const int Cap=1024*1024;
    private static readonly Regex Import=new(@"^[ \t]*import[ \t]+pygame[ \t]*(?:#.*)?$",RegexOptions.CultureInvariant);
    private static readonly Regex Display=new(
        """^[ \t]*(?:(?:[A-Za-z_]\w*\.)*[A-Za-z_]\w*[ \t]*=[ \t]*)?(?<sink>pygame\.display\.set_caption|(?:[A-Za-z_]\w*\.)*[A-Za-z_]\w*\.render)[ \t]*\([ \t]*(?:"(?<value>[^"\\\r\n]+)"|'(?<value>[^'\\\r\n]+)')[ \t]*(?<args>,|\))""",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static IEnumerable<string> Paths(string exe)
    {
        string folder=Path.GetDirectoryName(exe)!;
        if(!Folder(folder))yield break;
        foreach(var name in new[]{Path.GetFileNameWithoutExtension(exe)+".py","main.py","game.py"}.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path=Path.Combine(folder,name);
            if(Regular(path)&&new FileInfo(path).Length is >0 and <=Cap)yield return path;
        }
    }
    private static (byte[] Data,string Text,string Encoding) Open(string file)
    {
        using var input=File.OpenRead(file);
        var bytes=Bytes(input,input.Length,Cap);
        string body=Decode(bytes,out var encoding);
        return (bytes,body,encoding);
    }
    internal static List<Line> Fields(string text,CancellationToken token)
    {
        bool imported=false;
        List<Line> rows=[];
        int offset=0;
        foreach(var raw in text.Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            var line=raw.TrimEnd('\r');
            // Fail closed on Python multi-line strings. Apparent draw calls
            // inside a docstring must not be used as evidence of a game.
            if(line.Contains("\"\"\"")||line.Contains("'''"))return [];
            if(line.Length<=2048)
            {
                if(Import.IsMatch(line))imported=true;
                else if(imported && Display.Match(line) is {Success:true} match)
                {
                    var value=match.Groups["value"];
                    bool caption=match.Groups["sink"].Value=="pygame.display.set_caption";
                    if(value.Length<=512&&(caption||match.Groups["sink"].Value.Contains("font",StringComparison.OrdinalIgnoreCase)&&match.Groups["args"].Value==",")&&value.Value.Any(char.IsLetter))
                        rows.Add(new(offset+value.Index,value.Value,caption?"pygame-caption":"pygame-render"));
                }
            }
            offset+=raw.Length+1;
        }
        return rows;
    }
    internal static bool Detect(string exe)=>Paths(exe).Any(p=>Fields(Open(p).Text,default).Count>0);
    internal static void Read(GameInfo game,ScenarioCatalog scan,CancellationToken token)
    {
        foreach(string file in Paths(game.ExePath))
            scan.Try(file,()=>{
                var source=Open(file);
                scan.Reserve(source.Data.Length);
                var rows=Fields(source.Text,token);
                if(rows.Count!=0)scan.Add(file,"",source.Data,source.Encoding,rows);
            });
    }
}
