using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// An installed KAG NameWindow script can draw names separately from the
// message layer. Follow the literal argument through the loaded macros to
// the last ch call only. Save data, page state and voice IDs stay in the
// original language, even on restore. No script is executed by the scanner.
internal sealed class KiriNameWindow
{
    internal const string Paint="kag-name-window";
    const RegexOptions Opt=RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    const string Id=@"[\p{L}_][\p{L}\p{N}_]*";
    static readonly Regex Header=new("""^macro\s+name\s*=\s*(?:"(?<id>[\w]+)"|'(?<id>[\w]+)'|(?<id>[\w]+))$""",Opt|RegexOptions.IgnoreCase);
    static readonly Regex Forward=new(@"^(?<id>"+Id+@")\s+text\s*=\s*%(?<field>name|speaker|actor|character|chara)(?:\s+[\w.]+=[\w&.]+)*$",Opt);
    static readonly Regex Output=new("""^eval\s+exp\s*=\s*"\.(?<obj>\w+)\.draw_text\(\s*mp\.text\s*,\s*mp\.page\s*\)"$""",Opt);
    static readonly Regex Install=new(@"^kag\.addPlugin\(\s*\.(?<obj>\w+)\s*=\s*new\s+NameWindow\(\s*kag\s*\)\s*\)\s*;$",Opt);
    static readonly Regex Draw=new(@"^w\.tagHandlers\.ch\(\s*%\[\s*text\s*:\s*(?<arg>text)\s*\]\s*\)\s*;$",Opt);
    static readonly Regex Attribute=new("""
        ^(?<id>[\p{L}_][\p{L}\p{N}_]*)\s+(?<field>name|speaker|actor|character|chara)\s*=\s*(?:"(?<v>[^"\\\r\n]+)"|'(?<v>[^'\\\r\n]+)'|(?<v>[^\s\[\]"'\\]+))(?:\s+(?:storage|buf|voice|id)[0-9]*=(?:"[^"\\\r\n]*"|'[^'\\\r\n]*'|[^\s\[\]"'\\]+))*$
        """,Opt);

    internal sealed record Layer(string Name,string File,byte[] Raw,KiriDisplayLabels.Site Site,string Owner);
    readonly Dictionary<string,(string Target,string Field)> calls=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> drawers=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> macros=new(StringComparer.OrdinalIgnoreCase),duplicate=new(StringComparer.OrdinalIgnoreCase);
    Layer? candidate;
    bool multiple;
    internal Layer? Selected=>!multiple&&candidate!=null&&calls.Keys.Any(Verified)?candidate:null;
    bool Verified(string macro)=>!duplicate.Contains(macro)&&calls.TryGetValue(macro,out var call)
        &&!duplicate.Contains(call.Target)&&drawers.TryGetValue(call.Target,out var owner)&&owner==candidate?.Owner;

    // Observe only literal, directly invoked helpers resolved by Auxiliary.
    // Never assume a name argument is meant for the player based on its spelling.
    internal void Observe(string name,string file,byte[] raw,string text)
    {
        if(text.Length>1048576||text.Contains("fkrLabel",StringComparison.OrdinalIgnoreCase)||
           !text.Contains("macro",StringComparison.OrdinalIgnoreCase) && !text.Contains("NameWindow",StringComparison.Ordinal))return;
        bool inScript=false,ignore=false;
        int conditions=0;
        int depth=0,start=0;
        string? current=null;
        bool unsafeBody=false;
        var code=new List<(int At,string Text)>();
        var body=new List<string>();
        foreach(string line in text.Split('\n'))
        {
            int at=start+line.Length-line.TrimStart().Length;
            start+=line.Length+1;
            string tag=line.Trim();
            if(inScript)
            {
                if(tag is "[endscript]" or "@endscript")
                {
                    inScript=false;
                    if(depth==0&&current==null&&conditions==0)Inspect(name,file,raw,code);
                    code.Clear();
                }
                else if(depth>=0)
                {
                    var statement=KiriDialogText.Statement(line,ref depth);
                    if(statement.Length>0)code.Add((at,statement));
                }
                continue;
            }
            if(tag.Length==0||tag[0]==';')continue;
            if(ignore){if(tag is "[endignore]" or "@endignore")ignore=false;continue;}
            if(tag is "[ignore]" or "@ignore"||tag.StartsWith("[ignore ",StringComparison.Ordinal)||
               tag.StartsWith("@ignore ",StringComparison.Ordinal)){ignore=true;unsafeBody=true;continue;}
            if(tag is "[iscript]" or "@iscript"){inScript=true;depth=0;unsafeBody=true;continue;}
            if(!Command(tag,out string command))continue;
            if(current==null)
            {
                string op=command.Split([' ','\t'],2)[0].ToLowerInvariant();
                if(op=="if"){conditions++;continue;}
                if(op=="endif"){if(--conditions<0)return;continue;}
                if(conditions!=0)continue;
            }
            if(command.StartsWith("macro ",StringComparison.OrdinalIgnoreCase)||
                command.StartsWith("macro\t",StringComparison.OrdinalIgnoreCase))
            {
                if(current!=null){duplicate.Add(current);return;}
                var header=Header.Match(command);
                current=header.Success?header.Groups["id"].Value:"";
                if(!macros.Add(current))duplicate.Add(current);
                unsafeBody=false;
                body.Clear();
            }
            else if(command.Equals("endmacro",StringComparison.OrdinalIgnoreCase))
            {
                if(!unsafeBody&&current?.Length>0)Record(current,body);
                current=null;
            }
            else if(current!=null)
            {
                if(body.Count<256)body.Add(command);
                else unsafeBody=true;
            }
        }
    }
    static bool Command(string line,out string command)
    {
        command="";
        if(line.Length is <2 or >2048)return false;
        if(line[0]=='@')command=line[1..];
        else if(line[0]=='['&&line[^1]==']'&&line[1]!='[')command=line[1..^1];
        return command.Length>0;
    }
    // In a page-dispatch macro, the "both" arm calls the same macro
    // once for each page. Only its plain single-page path is a drawing
    // site we can prove. A conditional example elsewhere isn't a site.
    static readonly Regex BothPages=new("""^if\s+exp\s*=\s*"mp\.page\s*==\s*'both'"$""",Opt);
    static bool Reachable(List<string> body,string tag,bool drawer)
    {
        int nesting=0;
        bool both=false,alternate=false,allowed=false;
        foreach(var row in body)
        {
            var op=row.Split([' ','\t'],2)[0].ToLowerInvariant();
            if(op=="if")
            {
                if(nesting++==0){both=BothPages.IsMatch(row);alternate=false;}
            }
            else if(op=="endif")
            {
                if(--nesting<0)return false;
            }
            else if(op is "elsif" or "elseif" or "else")
            {
                if(nesting==0)return false;
                if(nesting==1)
                {
                    if(alternate)return false;
                    if(op!="else")both=false;
                    else alternate=true;
                }
            }
            if(row==tag)
                allowed=nesting==0||drawer&&nesting==1&&both&&alternate;
        }
        return allowed&&nesting==0;
    }
    void Record(string current,List<string> body)
    {
        var forwards=body.Select(tag=>Forward.Match(tag)).Where(m=>m.Success).Take(2).ToArray();
        if(forwards.Length==1&&Reachable(body,forwards[0].Value,false)&&!body.Any(tag=>tag.Contains("mp.",StringComparison.Ordinal)))
            calls[current]=(forwards[0].Groups["id"].Value,forwards[0].Groups["field"].Value);
        var paints=body.Select(tag=>Output.Match(tag)).Where(m=>m.Success).Take(2).ToArray();
        if(paints.Length==1&&Reachable(body,paints[0].Value,true)&&body.Count(tag=>tag.Contains("mp.text",StringComparison.Ordinal))==1)
            drawers[current]=paints[0].Groups["obj"].Value;
    }
    // Spaces inside TJS strings and the separators between identifiers
    // are significant. Match tokens only inside the registered class.
    static readonly Regex ClassHeader=new(@"^class\s+NameWindow\s+extends\s+KAGPlugin\s*\{$",Opt);
    static readonly Regex Method=new("""^function\s+draw_text\s*\(\s*text\s*=\s*''\s*,\s*page\s*=\s*'fore'\s*\)$""",Opt);
    static readonly Regex Preserve=new(@"^var\s+h_save\s*=\s*w\.historyWriteEnabled\s*;$",Opt);
    static readonly Regex Disable=new(@"^w\.historyWriteEnabled\s*=\s*false\s*;$",Opt);
    static readonly Regex Restore=new(@"^w\.historyWriteEnabled\s*=\s*h_save\s*;$",Opt);
    static readonly Regex Finish=new(@"^load_current\s*\(\s*\)\s*;$",Opt);

    // KiriDialogText.Statement has already stripped line comments and
    // discarded ambiguous quoted lines. Track nested methods and ignore
    // braces in string values rather than accepting a neighbouring class.
    internal static bool TryScopes(List<(int At,string Text)> rows,out int[] levels)
    {
        levels=new int[rows.Count+1];
        for(int i=0;i<rows.Count;i++)
        {
            int depth=levels[i];
            string line=rows[i].Text;
            char quote='\0';
            for(int j=0;j<line.Length;j++)
            {
                char c=line[j];
                if(quote!='\0')
                {
                    if(c=='\\')j++;
                    else if(c==quote)quote='\0';
                    continue;
                }
                if(c is '\'' or '"'){quote=c;continue;}
                if(c=='{')depth++;
                else if(c=='}'&&--depth<0)return false;
                if(depth>64)return false;
            }
            if(quote!='\0')return false;
            levels[i+1]=depth;
        }
        return levels[^1]==0;
    }
    // Require the registered name layer, its name-only drawing function
    // and the final history-enabled ch dispatch. A generic ch call elsewhere
    // must never be rewritten, even if it uses a variable called 'text'.
    void Inspect(string name,string file,byte[] raw,List<(int At,string Text)> rows)
    {
        if(rows.Count>16000||!rows.Any(s=>s.Text.Contains("NameWindow",StringComparison.Ordinal)))return;
        if(!TryScopes(rows,out var depth))return;
        var classes=rows.FindAll(s=>ClassHeader.IsMatch(s.Text));
        if(classes.Count==0)return;
        if(candidate!=null||classes.Count!=1){multiple=true;return;}
        int at=rows.IndexOf(classes[0]);
        if(depth[at]!=0)return;
        int close=Array.IndexOf(depth,0,at+1)-1;
        if(close<=at||rows[close].Text is not ("}" or "};"))return;
        int fn=rows.FindIndex(at+1,close-at-1,s=>Method.IsMatch(s.Text));
        if(fn<0||depth[fn]!=1||fn+2>=close||rows[fn+1].Text!="{"||
           rows.FindIndex(fn+1,close-fn-1,s=>Method.IsMatch(s.Text))!=-1)return;
        int end=Array.IndexOf(depth,1,fn+2)-1;
        if(end<fn+7||end>fn+32||end>=close||rows[end].Text!="}"||
           !Finish.IsMatch(rows[end-1].Text)||!Restore.IsMatch(rows[end-2].Text)||
           !Disable.IsMatch(rows[end-4].Text))return;
        // Only a single terminal dispatch with its matching local history guard.
        if(depth.AsSpan(fn+2,end-fn-2).ContainsAnyExcept(2))return;
        var draw=Draw.Match(rows[end-3].Text);
        if(!draw.Success||rows.Skip(fn+2).Take(end-fn-6).Count(row=>Preserve.IsMatch(row.Text))!=1||
           rows.Skip(fn+2).Take(end-fn-6).Any(row=>row.Text.Contains("tagHandlers.ch",StringComparison.Ordinal)))return;
        var installs=rows.Skip(close+1).Select(row=>Install.Match(row.Text)).Where(m=>m.Success).Take(2).ToArray();
        if(installs.Length!=1||!Install.IsMatch(rows[close+1].Text)||depth[close+1]!=0)return;
        var site=new KiriDisplayLabels.Site(rows[end-3].At+draw.Groups["arg"].Index,"text",Paint);
        candidate=new(name,file,raw,site,installs[0].Groups["obj"].Value);
    }

    internal IEnumerable<Line> Sources(string body)
    {
        if(Selected==null||body.Length>4194304||!body.Contains('='))yield break;
        int pos=0;
        string? block=null;
        foreach(string row in body.Split('\n'))
        {
            int start=pos;pos+=row.Length+1;
            var trimmed=row.Trim();
            if(block!=null)
            {
                if(trimmed.Equals("@"+block,StringComparison.OrdinalIgnoreCase)||
                   trimmed.Equals("["+block+"]",StringComparison.OrdinalIgnoreCase))block=null;
                continue;
            }
            if(!Command(trimmed,out var cmd))continue;
            string op=cmd.Split([' ','\t',']'],2)[0].ToLowerInvariant();
            if(op is "iscript" or "macro" or "ignore")
            {
                block=op=="iscript"?"endscript":"end"+op;
                continue;
            }
            if(!Verified(op))continue;
            var arg=Attribute.Match(cmd);
            if(!arg.Success||arg.Groups["field"].Value!=calls[op].Field)continue;
            var value=arg.Groups["v"];
            if(value.Length>32||!KiriDialogText.Valid(value.Value)||!value.Value.Any(char.IsLetter)||
               !RpgTextCatalog.IsText(value.Value))continue;
            yield return new KiriDisplayLabels.Source(start+row.Length-row.TrimStart().Length+1+value.Index,
                value.Value,KiriDisplayLabels.Speaker);
        }
    }
}
