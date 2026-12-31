using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// A KAG dialog extension can live in a separate script loaded by the entry scenario.
// Recognize only literal questions in the presentation call. Never evaluate TJS.
internal static class KiriDialogText
{
    internal const string Kind="kag-dialog";
    private const RegexOptions Options=RegexOptions.NonBacktracking|RegexOptions.CultureInvariant;
    private const string Id=@"[A-Za-z_][A-Za-z0-9_]*";
    private const string Literal="""(?:"(?<text>[^"\\\r\n]+)"|'(?<text>[^'\\\r\n]+)')""";
    private static readonly Regex Question=new(
        @"^(?:"+Id+@"\.)+askYesNoLayer\s*\(\s*(?:"+Literal+"|(?<var>"+Id+@"))\s*,\s*"+Id+
        @"(?:\s*,\s*(?:"+Id+@"|[0-9]+))*\s*\)\s*;$",Options);
    private static readonly Regex Local=new(@"^var\s+(?<var>"+Id+@")\s*=\s*"+Literal+@"\s*;$",Options);
    private static readonly Regex Function=new(
        @"^function\s+"+Id+@"\s*\(\s*(?:"+Id+@"(?:\s*=\s*(?:true|false|[0-9]+))?)?\s*\)\s*\{?$",Options);
    private static readonly Regex FolderCall=new("""^Storages\.addAutoPath\s*\(\s*(?:"([A-Za-z0-9_-]+)/"|'([A-Za-z0-9_-]+)/')\s*\)\s*;$""",Options);
    private static readonly Regex LoadCall=new("""^(?:@call\s+storage=(?:"(?<file>[\w.-]+\.ks)"|'(?<file>[\w.-]+\.ks)'|(?<file>[\w.-]+\.ks))|\[call\s+storage=(?:"(?<file>[\w.-]+\.ks)"|'(?<file>[\w.-]+\.ks)'|(?<file>[\w.-]+\.ks))\])$""",Options|RegexOptions.IgnoreCase);

    // Retain only whole statements. Strings may contain comment markers.
    // An unknown multiline string disables inspection of the remaining block.
    internal static string Statement(string raw,ref int depth)
    {
        int end=raw.Length;
        bool crossed=depth!=0;
        char quote='\0';
        for(int i=0;i<raw.Length;i++)
        {
            char c=raw[i],next=i+1<raw.Length?raw[i+1]:'\0';
            if(quote!='\0')
            {
                if(c=='\\')i++;
                else if(c==quote)quote='\0';
                continue;
            }
            if(c=='/'&&next=='*'){depth++;crossed=true;i++;continue;}
            if(depth>0)
            {
                if(c=='*'&&next=='/'){depth--;i++;}
                continue;
            }
            if(c=='/'&&next=='/'){end=i;break;}
            if(c is '"' or '\'')quote=c;
        }
        if(quote!='\0')depth=-1;
        return crossed||depth!=0||end>2048 ? "" : raw[..end].Trim();
    }

    // A question held in a local must be the final use inside a named
    // function. Reject free variables, nested scopes and captured variables.
    private static bool LocalUse(string[] rows,int first,int at,Match call)
    {
        Group use=call.Groups["var"];
        if(!use.Success || at+1>=rows.Length || rows[at+1].Trim()!="}")return false;
        string id=use.Value;
        if(call.Value.Remove(use.Index,use.Length).Contains(id,StringComparison.Ordinal))return false;
        int level=0;
        for(int i=at-2;i>=first && i>=at-65;i--)
        {
            string line=rows[i].Trim();
            if(line.Length>2048)return false;
            int note=line.IndexOf("//",StringComparison.Ordinal);
            if(note>=0)line=line[..note].TrimEnd();
            if(line.Length==0)continue;
            if(line.Contains(id,StringComparison.Ordinal) || line.Contains("/*",StringComparison.Ordinal) ||
                line.Contains("*/",StringComparison.Ordinal))return false;
            if(line.StartsWith("function",StringComparison.Ordinal))
                return Function.IsMatch(line) && level==(line.EndsWith('{')?0:-1);
            if(line.Contains("function",StringComparison.Ordinal))return false;
            foreach(char c in line)
                if(c=='}')level++;else if(c=='{')level--;
            if(level<0 && (level!=-1 || line!="{"))return false;
        }
        return false;
    }

    internal static IEnumerable<Line> Block(string[] rows,int first,int offset)
    {
        int depth=0;
        List<Line> questions=[];
        Match? pending=null;
        int declared=0;
        for(int i=first;i<rows.Length;i++)
        {
            string raw=rows[i],trim=raw.Trim();
            if(trim.Equals("@endscript",StringComparison.OrdinalIgnoreCase)||
                trim.Equals("[endscript]",StringComparison.OrdinalIgnoreCase))
            {
                if(depth==0)foreach(var question in questions)yield return question;
                yield break;
            }
            string cmd=Statement(raw,ref depth);
            if(depth<0)yield break;
            int origin=offset+raw.Length-raw.TrimStart().Length;
            offset+=raw.Length+1;
            if(cmd.Contains(".askYesNoLayer",StringComparison.Ordinal))
            {
                var call=Question.Match(cmd);
                if(call.Success)
                {
                    Group literal=call.Groups["text"];
                    if(!literal.Success && pending is {Success:true} &&
                        call.Groups["var"].Value==pending.Groups["var"].Value &&
                        LocalUse(rows,first,i,call))
                    {
                        literal=pending.Groups["text"];
                        origin=declared;
                    }
                    if(literal.Success && Valid(literal.Value) && RpgTextCatalog.IsText(literal.Value))
                    {
                        if(questions.Count>=1024)yield break;
                        questions.Add(new(origin+literal.Index,literal.Value,Kind));
                    }
                }
            }
            pending=cmd.StartsWith("var ",StringComparison.Ordinal)||cmd.StartsWith("var\t",StringComparison.Ordinal)
                ?Local.Match(cmd):null;
            declared=origin;
        }
    }

    internal static bool Valid(string value)=>value.Length is >0 and <=256 && value==value.Trim()
        && value[0] is not ('&' or '%' or '*' or '@' or ';')
        && !value.Any(c=>c is '"' or '\'' or '\\' or '[' or ']' or '\u2028' or '\u2029' || char.IsControl(c))
        && !value.EndsWith(".ks",StringComparison.OrdinalIgnoreCase)
        && !value.EndsWith(".tjs",StringComparison.OrdinalIgnoreCase)
        && !value.EndsWith(".xp3",StringComparison.OrdinalIgnoreCase)
        && !value.EndsWith(".tpm",StringComparison.OrdinalIgnoreCase)
        && !GameResourcePath.IsFile(value) && !GameResourcePath.IsProgram(value) && !value.Contains("://",StringComparison.Ordinal);

    // For a loose project, follow one literal call from first.ks through the
    // initializer's declared resource folders. Reading arbitrary KS files outside
    // scenario/ could accidentally expose unused translations or backup scripts.
    internal static void Folders(string data,byte[] initializer,HashSet<string> folders)
    {
        string text;
        try{text=Decode(initializer,out _,true);}
        catch(Exception e)when(Recoverable(e)){return;}
        int depth=0;
        foreach(string line in text.Split('\n'))
        {
            var m=FolderCall.Match(Statement(line,ref depth));
            if(depth<0)return;
            if(!m.Success)continue;
            string leaf=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value;
            if(leaf.Length>64||leaf.Equals("scenario",StringComparison.OrdinalIgnoreCase))continue;
            folders.Add(Path.Combine(data,leaf));
        }
    }

    internal static IEnumerable<(string Name,string Path,byte[] Raw)> Auxiliary(
        string data,HashSet<string> folders,byte[] entry,IEnumerable<string> members,KiriNameWindow? speaker=null,
        Dictionary<string,Line[]>? buttons=null)
    {
        if(folders.Count is 0 or >32||entry.Length>1048576)yield break;
        string text;
        try{text=Decode(entry,out _,true);}
        catch(Exception e)when(Recoverable(e)){yield break;}
        HashSet<string> calls=new(StringComparer.OrdinalIgnoreCase);
        int depth=0,conditions=0;string? block=null;
        foreach(string line in text.Split('\n'))
        {
            var raw=line.Trim();
            if(block!=null)
            {
                if(raw.Equals("@"+block,StringComparison.OrdinalIgnoreCase)||raw.Equals("["+block+"]",StringComparison.OrdinalIgnoreCase))block=null;
                continue;
            }
            if(raw.Length==0||raw[0]==';')continue;
            if(raw[0] is not ('@' or '['))continue;
            var op=raw.TrimStart('@','[').Split([' ','\t',']'],2)[0].ToLowerInvariant();
            if(op is "iscript" or "macro" or "ignore")
            {
                block=op=="iscript"?"endscript":"end"+op;
                continue;
            }
            if(op=="if"){conditions++;continue;}
            if(op=="endif"){if(--conditions<0)yield break;continue;}
            if(conditions>0)continue;
            var m=LoadCall.Match(Statement(raw,ref depth));
            if(depth<0)yield break;
            if(m.Success && m.Groups["file"].Value is {Length:>3 and <=128} f && f[0]!='.' && !f.Contains("..",StringComparison.Ordinal))
                calls.Add(f);
        }
        if(block!=null||depth!=0||conditions!=0)yield break;
        foreach(string member in members)calls.Remove(Path.GetFileName(member));
        if(calls.Count is 0 or >128)yield break;
        bool? compatible=null;
        long bytes=0;
        foreach(string file in calls)
        {
            if(bytes>=8388608)yield break;
            string path;byte[] raw;
            try
            {
                var paths=folders.Where(Folder).Select(folder=>Path.Combine(folder,file)).Where(Regular).Take(2).ToArray();
                if(paths.Length!=1 || Regular(Path.Combine(data,file)))continue;
                path=paths[0];
                using var stream=File.OpenRead(path);
                if(stream.Length>1048576 || (bytes+=stream.Length)>8388608)continue;
                raw=Bytes(stream,stream.Length);
                string body=Decode(raw,out _,true);
                speaker?.Observe(Path.GetRelativePath(data,path).Replace('\\','/'),path,raw,body);
                var bar=buttons==null?[]:KiriCommandBar.Scan(body);
                if(bar.Length>0 && (compatible??=KiriCommandBar.Compatible(data,folders)))
                    buttons!.Add(Path.GetRelativePath(data,path).Replace('\\','/'),bar);
                else if(!body.Contains(".askYesNoLayer",StringComparison.Ordinal) ||
                    !KiriScenario.Lines(body).Any(x=>x.Kind==Kind))continue;
            }
            catch(Exception e)when(Recoverable(e)){continue;}
            yield return (Path.GetRelativePath(data,path).Replace('\\','/'),path,raw);
        }
    }
}
