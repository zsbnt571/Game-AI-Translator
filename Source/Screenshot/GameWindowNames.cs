using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class GameWindowNames
{
    // WOLF adds these engine shortcuts to the native caption. They are not
    // part of the title; match the paired hints, never an arbitrary F-key name.
    internal static string WithoutEngineHints(string title) => Regex.Replace(title,
        @"\s*[-|｜—]?\s*F4\s*[:：]\s*(?:Change\s+Display|画面変更|画面变更|畫面變更|切换显示|切換顯示)\s*[/／]\s*F8\s*[:：]\s*(?:Change\s+Info|情報変更|信息变更|資訊變更|切换信息|切換資訊)\s*$",
        "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
    internal static string WithoutTranslatedEngineHints(string title,string original)
    {
        string clean=WithoutEngineHints(title);
        // An older automatic translation may have translated the shortcut
        // descriptions too. Only relax their wording when the stored source
        // positively proves that this was the engine's paired caption suffix.
        if(clean!=title.Trim()||WithoutEngineHints(original)==original.Trim())return clean;
        return Regex.Replace(clean,@"\s*[-|｜—]?\s*F4\s*[:：]\s*[^/／\r\n]{1,100}\s*[/／]\s*F8\s*[:：]\s*[^/／\r\n]{1,100}$",
            "",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Trim();
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(IntPtr window,StringBuilder text,int count);
    internal static string WindowTitle(IntPtr window){var text=new StringBuilder(512);GetWindowText(window,text,text.Capacity);return text.ToString();}
    internal static string? Clean(string? title)
    {
        if(string.IsNullOrWhiteSpace(title))return null;title=WithoutEngineHints(title);
        if(title.Length is <2 or >160||title.Any(char.IsControl)||Regex.IsMatch(title,@"(^|\b)(loading|launcher|configuration|crash|error|console|setup|fps|BepInEx|ReiPatcher|Doorstop)(\b|$)",RegexOptions.IgnoreCase)||title.Contains("正在加载"))return null;
        return title;
    }
    internal static (string? Name,string Identity) Read(string exe)
    {
        var target=GameLibraryWindowIdentity.Find(exe).Target;if(target is null||!GameLibraryWindowIdentity.Matches(target))return(null,"");
        return(Clean(WindowTitle(target.Window)),$"{target.ProcessId}:{target.StartedUtcTicks}:{target.Window}");
    }
    internal static string Fallback(string exe,string? dataDirectory)
    {
        if(PublishedTitle(exe,dataDirectory) is {} title)return title;
        var folder=Path.GetDirectoryName(exe)!;var stem=Path.GetFileNameWithoutExtension(exe);
        string? product=null;
        try{if(File.Exists(exe))product=System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductName;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException){}
        var directory=Path.GetFileName(folder);
        if(Regex.IsMatch(directory,@"(?i)^v?\d+(?:[._]\d+)+[a-z]?$"))
            directory=Path.GetFileName(Path.GetDirectoryName(folder))??directory;
        return FileTitle(stem,directory,product);
    }

    // Only authored metadata counts as evidence that an in-game phrase
    // names this game. A filename chosen by the player is not such evidence.
    internal static string? PublishedTitle(string exe,string? dataDirectory)
    {
        var folder=Path.GetDirectoryName(exe);
        if(string.IsNullOrEmpty(folder))return null;
        try
        {
            if(Clean(NativeGameSessionFiles.SteamInstallFor(exe)?.Title) is {} steamTitle)return steamTitle;
            if(dataDirectory is not null&&Path.Combine(dataDirectory,"app.info") is { } info&&File.Exists(info)&&new FileInfo(info).Length<16384)
            {var published=File.ReadAllLines(info).Skip(1).FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x));if(Clean(published)is { } name)return name;}
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
        // A damaged or unrelated metadata file must not suppress another
        // valid title or make this game disappear from a directory import.
        foreach(var file in new[]{Path.Combine(folder,"www","data","System.json"),Path.Combine(folder,"data","System.json")})
        {
            try
            {
                if(!File.Exists(file)||new FileInfo(file).Length>2_000_000)continue;
                using var json=JsonDocument.Parse(File.ReadAllText(file));
                if(json.RootElement.ValueKind==JsonValueKind.Object&&json.RootElement.TryGetProperty("gameTitle",out var title)&&
                    title.ValueKind==JsonValueKind.String&&Clean(title.GetString()) is {} name)return name;
            }
            catch(IOException){}catch(JsonException){}catch(UnauthorizedAccessException){}
        }
        return null;
    }

    // Only use metadata for a weak file name when there is independent title
    // evidence. The title is for display, never a key for saved translations.
    internal static string FileTitle(string stem,string directory,string? product)
    {
        static string Strip(string text)=>Regex.Replace(text,
            @"(?i)(?:[ _-]+(?:v(?:ersion)?[. ]?(?:\d+(?:[._]\d+)*[a-z]?|beta)|win(?:dows)?(?:[ _-]?(?:32|64))?|pc|x64|x86))+$","").Replace('_',' ').Trim();
        static string Key(string text)=>Regex.Replace(text,@"[^\p{L}\p{Nd}]","").ToUpperInvariant();
        static string Initials(string text)=>string.Concat(Regex.Matches(text,@"\b[\p{L}\d]").Select(m=>m.Value.ToUpperInvariant()));
        static bool Generic(string name)=>Regex.IsMatch(name,@"(?i)^(?:game(?:s|ces\d*)?|main|start|launcher|steamapps|common|program files.*|bin|win(?:dows)?(?:32|64)?|x64|x86|unity|godot|electron|nw(?:\.js)?|binaries|www|data|desktop|downloads|\d+)$|(?:\bengine\b|\brpg maker\b|\brpg developer\b|scripting system|scripting platform|created with|godot engine|unity player)");
        var plain=Strip(stem);
        var shortKey=Key(plain);
        var folder=Strip(directory);
        var key=Key(folder);
        bool acronym=shortKey.Length>=2&&shortKey==Initials(folder);
        // Only drop an unmarked dotted build when both independent titles
        // agree. In particular, a sequel number is part of the game name.
        if(Clean(product) is {} published&&!Generic(published)&&Key(published)==key&&
            Regex.Match(plain,@"^(.+?)[ -]+\d+(?:\.\d+){2,}[a-z]?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) is {Success:true} build&&
            Key(build.Groups[1].Value)==key)return published;
        if(Clean(product) is {} title&&!Generic(title)&&title.Length>plain.Length&&
           (shortKey==Initials(title)||Key(title)==key||key.StartsWith(Key(title),StringComparison.Ordinal)&&key.Length>0&&Key(title).Length>=6&&Key(title).StartsWith(shortKey,StringComparison.Ordinal)))
            return title;
        if(Clean(folder)!=null&&!Generic(folder)&&folder.Any(char.IsLetter)&&(key.Length>shortKey.Length||Generic(plain)||acronym))
        {
            var words=plain.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            bool prefix=words.Length>=2&&words.All(x=>x.Length>=3)&&
                words.All(x=>folder.Split(' ',StringSplitOptions.RemoveEmptyEntries).Any(w=>w.StartsWith(x,StringComparison.OrdinalIgnoreCase)));
            if(acronym||prefix||Generic(plain)&&
                (plain.Equals("Game",StringComparison.OrdinalIgnoreCase)||plain.EndsWith(" Engine",StringComparison.OrdinalIgnoreCase)&&
                 folder.StartsWith(plain[..^7]+" ",StringComparison.OrdinalIgnoreCase))||
                product?.Contains("Script Engine",StringComparison.OrdinalIgnoreCase)==true&&folder.Count(c=>c==' ')>=2)
                return folder;
        }
        if(stem.Equals("game",StringComparison.OrdinalIgnoreCase))return directory;
        return plain.Length>1&&plain.Length<stem.Replace('_',' ').Length?plain:stem;
    }
}

public sealed partial class MainForm
{
    private bool _namesPolling;
    private DateTimeOffset _namesLastPoll;
    private readonly Dictionary<string,(string Name,string Identity,int Seen)> _windowNames=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _acceptedWindowNames=new(StringComparer.Ordinal);
    private async Task RefreshLibraryWindowNamesAsync()
    {
        if(_namesPolling||AppDataPaths.DisableGlobalInput||DateTimeOffset.UtcNow-_namesLastPoll<TimeSpan.FromSeconds(4))return;
        _namesPolling=true;_namesLastPoll=DateTimeOffset.UtcNow;
        try
        {
            var store=await RecentStore();var records=store.SnapshotAll().Where(x=>x.NameSource!="manual").Take(200).ToArray();
            var found=await Task.Run(()=>{
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var process in System.Diagnostics.Process.GetProcesses())using(process){try{names.Add(process.ProcessName);}catch(InvalidOperationException){}}
                return records.Where(x=>names.Contains(Path.GetFileNameWithoutExtension(x.ExePath))||GameLibraryWindowIdentity.HasKnownIdentity(x.ExePath))
                    .Select(x=>(Record:x,Title:GameWindowNames.Read(x.ExePath))).ToArray();
            });
            if(IsDisposed)return;
            foreach(var (record,title) in found)
            {
                if(title.Name is null){_windowNames.Remove(record.ExePath);continue;}
                var key=record.Id+":"+title.Identity;if(_acceptedWindowNames.Contains(key))continue;
                var previous=_windowNames.GetValueOrDefault(record.ExePath);int seen=previous.Name==title.Name&&previous.Identity==title.Identity?previous.Seen+1:1;
                _windowNames[record.ExePath]=(title.Name,title.Identity,seen);if(seen<2)continue;
                store.SetDisplayName(record.Id,title.Name,false);_acceptedWindowNames.Add(key);
                if(_selectedGame is { } game&&SameGame(game.ExePath,record.ExePath)){_selectedGame=game with{Name=title.Name};GameTitleText=title.Name;RenderGameSessionState();}
            }
        }
        catch(Exception ex){if(!IsDisposed)AppLog.Write("game-name",SafeDiagnosticOutput.ExceptionSummary(ex));}
        finally{_namesPolling=false;}
    }
}
