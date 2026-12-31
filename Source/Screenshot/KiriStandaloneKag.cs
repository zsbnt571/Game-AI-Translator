using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// A loose KAG3 project and a standalone TVP application can both register
// patch.xp3 at the archive root. Require the complete standard path from the
// startup script to first.ks. Never interpret or execute the loader here.
internal static class KiriStandaloneKag
{
    private const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.Multiline|RegexOptions.NonBacktracking;
    private static readonly Regex Version=new("""^var\s+kagVersion\s*=\s*["']3\.[0-9]+[^"'\n]*["']\s*;$""",Options);
    private static readonly Regex Loader=new("""
        ^function\s+useArchiveIfExists\s*\(\s*name\s*\)\s*\{\s*var\s+arcname\s*;\s*if\s*\(\s*Storages\.isExistentStorage\s*\(\s*arcname\s*=\s*System\.exePath\s*\+\s*name\s*\)\s*\)\s*Storages\.addAutoPath\s*\(\s*arcname\s*\+\s*["']>["']\s*\)\s*;\s*\}$
        """,Options);
    private static readonly Regex Mount=new("""^useArchiveIfExists\s*\(\s*["']patch\.xp3["']\s*\)\s*;$""",Options);
    private static readonly Regex First=new("""^kag\.process\s*\(\s*["']first\.ks["']\s*\)\s*;$""",Options);
    private static readonly Regex Entry=new("""^(?:\[|@)(?:call|jump|wait|cm)(?:[ \t\]]|\r?$)""",Options);
    private static readonly Regex Boot=new("""^Scripts\.execStorage\s*\(\s*["']system/Initialize\.tjs["']\s*\)\s*;$""",Options);
    private static string Statements(string body)
    {
        StringBuilder code=new();
        int depth=0;
        foreach(string row in body.Split('\n'))
        {
            string cmd=KiriDialogText.Statement(row,ref depth);
            if(depth<0 || row.Length>8192)return "";
            if(cmd.Length!=0)code.Append(cmd).Append('\n');
        }
        return depth==0 ? code.ToString() : "";
    }
    // Merely mentioning a patch path in a function, a conditional branch
    // or an example in a comment does not prove the engine loads it.
    private static bool TopLevel(string code,int position)
    {
        int braces=0,conditional=0;
        bool single=false;
        foreach(var line in code[..position].Split('\n'))
        {
            if(line.Length==0)continue;
            if(line.StartsWith("@if",StringComparison.Ordinal))conditional++;
            if(line.StartsWith("@endif",StringComparison.Ordinal) && --conditional<0)return false;
            single=(line.StartsWith("if",StringComparison.Ordinal) || line.StartsWith("while",StringComparison.Ordinal) ||
                line.StartsWith("for",StringComparison.Ordinal)) && line.EndsWith(')') || line=="else";
            char quote='\0';
            for(int j=0;j<line.Length;j++)
            {
                char c=line[j];
                if(quote!='\0')
                {
                    if(c=='\\')j++;
                    else if(c==quote)quote='\0';
                }
                else if(c is '"' or '\'')quote=c;
                else if(c=='{')braces++;
                else if(c=='}' && --braces<0)return false;
            }
            if(quote!='\0')return false;
        }
        return braces==0 && conditional==0 && !single;
    }

    internal static bool Standard(string startup,string initializer)
    {
        string start=Statements(startup),code=Statements(initializer);
        if(Boot.Count(start)!=1 || Version.Count(code)!=1 || Loader.Count(code)!=1 ||
            Mount.Count(code)!=1 || First.Count(code)!=1)return false;
        int mount=Mount.Match(code).Index;
        int loader=Loader.Match(code).Index,first=First.Match(code).Index;
        return loader<mount && mount<first && TopLevel(start,Boot.Match(start).Index) &&
            TopLevel(code,loader) && TopLevel(code,mount) && TopLevel(code,first);
    }

    internal static bool Candidate(string root,GameInfo game)
    {
        if(KiriScenario.Signed(root) || !Regular(game.ExePath) || !Folder(root) ||
            Directory.EnumerateFileSystemEntries(root,"*.xp3").Any() ||
            File.Exists(Path.Combine(root,"startup.tjs")))return false;
        var identity=KiriScenario.CoreFile(game.ExePath);
        if(identity.Layout is not ("KiriKiri 2" or "KiriKiri Z") || identity.Layout!=game.Engine)return false;

        string? startup=null,initializer=null,entry=null;
        string data=Path.Combine(root,"data");
        long origin=KiriArchive.AttachedOffset(game.ExePath);
        if(Directory.Exists(data))
        {
            if(origin>0 || !Folder(data) || !Folder(Path.Combine(data,"system")) ||
                !Folder(Path.Combine(data,"scenario")) || File.Exists(Path.Combine(data,"initialize.tjs")) ||
                File.Exists(Path.Combine(data,"first.ks")) || File.Exists(Path.Combine(data,KiriLiveScript.Helper)) ||
                File.Exists(Path.Combine(data,"scenario",KiriLiveScript.Helper)))return false;
            startup=ReadFile(Path.Combine(data,"startup.tjs"),262144);
            initializer=ReadFile(Path.Combine(data,"system","Initialize.tjs"),1048576);
            entry=ReadFile(Path.Combine(data,"scenario","first.ks"),1048576);
        }
        else
        {
            if(origin<=0)return false;
            var scan=new ScenarioCatalog(default,default,"");
            KiriArchive.Read(game.ExePath,scan,(_,raw)=>Take(ref entry,raw),origin,
                inspectLoader:raw=>Take(ref initializer,raw),probeKag:true,
                inspectKagStartup:raw=>Take(ref startup,raw));
            if(scan.Incomplete)return false;
        }
        return entry!=null && Entry.IsMatch(entry) && startup!=null &&
            initializer!=null && Standard(startup,initializer);
    }

    private static void Take(ref string? target,byte[] raw)
    {
        if(target!=null || raw.Length>1048576)throw new InvalidDataException();
        target=Decode(raw,out _,true);
    }

    private static string? ReadFile(string path,int max)
    {
        if(!Regular(path))return null;
        using var stream=File.OpenRead(path);
        if(stream.Length==0 || stream.Length>max)return null;
        return Decode(Bytes(stream,stream.Length),out _,true);
    }
}