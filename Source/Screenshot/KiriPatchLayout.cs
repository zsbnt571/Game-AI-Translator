using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

// A KAG loader can register the archive root, individual folders, or both.
// Interpret only literal search paths. Never execute title-supplied script.
internal sealed class KiriPatchLayout
{
    private const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Multiline|RegexOptions.NonBacktracking;
    private static readonly Regex PatchFile=new(@"^patch([1-9][0-9]{0,2})?\.xp3$",Options);
    private static readonly Regex Folder=new("""^[ \t]*Storages\s*\.\s*addAutoPath\s*\(\s*System\s*\.\s*exePath\s*\+\s*["'](patch(?:[1-9][0-9]{0,2})?\.xp3)>([^"']*)["']\s*\)""",Options);
    private readonly Dictionary<string,HashSet<string>> folders=new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<int,string> patches=new();
    private int? firstNumber;
    private bool unknown;
    // Some KAG3 initializers run a language chooser before first.ks.
    // Limit the extra entry point to one literal scenario in the base folder.
    private static readonly Regex Start=new("""^[ \t]*kag[ \t]*\.[ \t]*process[ \t]*\([ \t]*(?:"([A-Za-z0-9_-]+\.ks)"|'([A-Za-z0-9_-]+\.ks)')[ \t]*\)[ \t]*;?[ \t]*\r?$""",Options);
    private string? initial;
    private bool ambiguous;
    internal bool Starts(string name)=>!ambiguous&&initial!=null&&name.Equals(initial,StringComparison.OrdinalIgnoreCase);
    internal static int Order(string path)
    {
        var match=PatchFile.Match(Path.GetFileName(path));
        return !match.Success?-1:match.Groups[1].Length==0?0:int.Parse(match.Groups[1].Value);
    }
    internal void Existing(string file)
    {
        string name=Path.GetFileName(file);
        if(!name.StartsWith("patch",StringComparison.OrdinalIgnoreCase))return;
        int number=Order(name);
        if(number<0||!patches.TryAdd(number,name))unknown=true;
    }
    internal void Inspect(string text,bool initializer)
    {
        if(initializer)
        {
            foreach(Match match in Start.Matches(text))
            {
                string file=match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value;
                if(file.Length>128||initial!=null&&!Starts("scenario/"+file)){ambiguous=true;break;}
                initial="scenario/"+file;
            }
        }
        if(!text.Contains(".xp3",StringComparison.OrdinalIgnoreCase))return;
        foreach(Match match in Folder.Matches(text))
        {
            var name=match.Groups[1].Value;
            if(!folders.TryGetValue(name,out var paths))folders.Add(name,paths=new(StringComparer.OrdinalIgnoreCase));
            if(paths.Count>=2048||match.Groups[2].Length>512)throw Conflict();
            paths.Add(match.Groups[2].Value);
        }
        if(!initializer)return;
        // A conventional contiguous numbered loop often starts at 2.
        var loop=Regex.Match(text,@"^[ \t]*for\s*\(\s*(?:var\s+)?i\s*=\s*([1-9][0-9]?)\s*;\s*;\s*i\+\+\s*\)",Options);
        if(loop.Success&&Regex.IsMatch(text,"""^[ \t]*Storages\s*\.\s*addAutoPath\s*\(\s*System\.exePath\s*\+\s*["']patch["']\s*\+\s*i\s*\+\s*["']\.xp3>["']\s*\)""",Options))
            firstNumber=int.Parse(loop.Groups[1].Value);
    }
    internal string Next()
    {
        if(unknown)throw Conflict();
        if(patches.Count==0)return "patch.xp3";
        if(!patches.ContainsKey(0))throw Conflict();
        int next=patches.Keys.Last()+1;
        if(next==1&&firstNumber==2&&!folders.ContainsKey("patch1.xp3"))next=2;
        if(next>999)throw Conflict();
        string candidate=$"patch{next}.xp3";
        if(folders.ContainsKey(candidate))return candidate;
        if(firstNumber is int start&&start<=next&&Enumerable.Range(start,next-start).All(patches.ContainsKey))return candidate;
        throw Conflict();
    }
    private static IOException Conflict()=>new(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
    internal string Entry(string patch,string name,bool unique)
    {
        int cut=name.LastIndexOf('/')+1;
        if(folders.TryGetValue(patch,out var paths)&&paths.Contains(name[..cut]))return name.ToLowerInvariant();
        bool root=patch=="patch.xp3"||paths?.Contains("")==true||
            (firstNumber is int start&&start<=Order(patch));
        if(!unique||!root)throw Conflict();
        return name[cut..].ToLowerInvariant();
    }
}
