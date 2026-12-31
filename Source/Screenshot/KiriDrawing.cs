using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Standalone TVP projects only. Keep the original project intact, use the
// engine's project argument and refresh literals on the game's own redraw.
internal sealed class KiriDrawing
{
    private const int Budget=256*1024;
    private readonly string source;
    private readonly Line[] rows;
    internal readonly string[] Sources;
    private KiriDrawing(string source,Line[] rows)
    {
        this.source=source;
        this.rows=rows;
        Sources=rows.Select(x=>x.Text).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal bool Refreshes { get; private init; }

    private static readonly Regex Layer=new(@"^var\s+([a-zA-Z_]\w*)\s*=\s*new\s+Layer\s*\(\s*\w+\s*,\s*null\s*\)\s*;$",RegexOptions.CultureInvariant);
    private static readonly Regex Draw=new("""^([a-zA-Z_]\w*)\s*\.\s*drawText\s*\(\s*-?\d{1,6}\s*,\s*-?\d{1,6}\s*,\s*(["'])([^\\\r\n]{1,512}?)\2(?:\s*\+\s*([a-zA-Z_]\w*))?\s*,\s*(?:0x[a-fA-F0-9]{1,8}|\d{1,10})\s*\)\s*;$""",RegexOptions.CultureInvariant);

    // Scan the bounded startup script, retaining UTF-16 offsets into the original.
    // Semicolons and comment markers inside strings are literal characters.
    private static string? Statements(string body,List<int> ends)
    {
        var chars=body.ToCharArray();
        for(int i=0;i<chars.Length;i++)
        {
            char c=chars[i];
            if(c is '"' or '\'')
            {
                while(++i<chars.Length&&chars[i]!=c)
                    if(chars[i] is '\\' or '\r' or '\n')return null;
                if(i==chars.Length)return null;
            }
            else if(c=='/')
            {
                if(i+1>=chars.Length)return null;
                int start=i;
                if(chars[i+1]=='/')
                {
                    while(i+1<chars.Length&&chars[i+1] is not ('\n' or '\r'))i++;
                }
                else if(chars[i+1]=='*')
                {
                    int close=body.IndexOf("*/",i+2,StringComparison.Ordinal);
                    if(close<0)return null;
                    i=close+1;
                }
                else return null; // No regex literals or ambiguous division.
                Array.Fill(chars,' ',start,i-start+1);
            }
            else if(c is ';' or '{' or '}')
            {
                ends.Add(i);
                if(ends.Count>8192)return null;
            }
        }
        return new string(chars);
    }

    private static readonly Regex Initial=new(@"^var\s+([a-zA-Z_]\w*)\s*=\s*[0-9]{1,9}\s*;$");
    private static readonly Regex Step=new(@"^(?:(?:\+\+|--)\s*([a-zA-Z_]\w*)|([a-zA-Z_]\w*)\s*(?:\+\+|--))\s*;$");
    private static readonly Regex Token=new(@"""[^""]*""|'[^']*'|([a-zA-Z_]\w*)");

    // A label plus a changing number can use a single translation. Prove
    // its suffix from the entire script first. No guessed variables, calls,
    // shadowed bindings or mixed expressions. Statements has removed comments
    // and ruled out literal escapes, so quoted text is never a reference.
    private static HashSet<string> Counters(string clean,List<int> ends)
    {
        var initialized=new HashSet<string>(StringComparer.Ordinal);
        var changed=new HashSet<string>(StringComparer.Ordinal);
        var ambiguous=new HashSet<string>(StringComparer.Ordinal);
        if(!clean.Contains("++",StringComparison.Ordinal)&&!clean.Contains("--",StringComparison.Ordinal))return changed;
        int start=0,depth=0;
        foreach(int end in ends)
        {
            string code=clean.AsSpan(start,end-start+1).TrimStart().ToString();
            start=end+1;
            int allowed=-1;
            var initial=Initial.Match(code);
            var step=Step.Match(code);
            if(depth==0&&initial.Success)
            {
                var id=initial.Groups[1];
                if(initialized.Add(id.Value))allowed=id.Index;
            }
            else if(step.Success)
            {
                var id=step.Groups[1].Success?step.Groups[1]:step.Groups[2];
                if(initialized.Contains(id.Value)){changed.Add(id.Value);allowed=id.Index;}
            }
            else if(code.Contains("drawText",StringComparison.Ordinal))
            {
                var match=Draw.Match(code);
                var id=match.Groups[4];
                if(id.Success&&!match.Groups[3].Value.Contains(match.Groups[2].Value)&&initialized.Contains(id.Value))
                    allowed=id.Index;
            }
            foreach(Match token in Token.Matches(code))
                if(token.Groups[1].Success&&token.Index!=allowed)ambiguous.Add(token.Value);
            if(code[^1]=='{')depth++;
            if(code[^1]=='}'&&--depth<0)return [];
        }
        if(depth!=0||!clean.AsSpan(start).Trim().IsEmpty)return [];
        changed.ExceptWith(ambiguous);
        return changed;
    }

    internal static KiriDrawing? Parse(string body)
    {
        if(body.Length>Budget||body.Any(c=>c is '\0' or '\u2028' or '\u2029'))return null;
        var ends=new List<int>();
        var clean=Statements(body,ends);
        if(clean==null||clean.Contains('\\')||clean.Contains("fkrDrawing")||clean.Contains('@')||
            Regex.IsMatch(clean,@"\b(?:(?:Scripts|Storages|Plugins)\s*\.|eval\s*\()"))return null;
        var layers=new HashSet<string>(StringComparer.Ordinal);
        var result=new List<Line>();
        var redraw=new KiriDrawSchedule();
        var counters=Counters(clean,ends);
        int start=0;
        foreach(int end in ends)
        {
            var part=clean.AsSpan(start,end-start+1).TrimStart();
            var code=part.ToString();
            start=end+1;
            var layer=Layer.Match(code);
            if(layer.Success&&!layers.Add(layer.Groups[1].Value))return null;
            // A proven prefix increment/decrement cannot update a timer,
            // layer or function. Keep unrelated prefix expressions unknown.
            if(counters.Count>0&&(code[0]=='+'||code[0]=='-')&&counters.Contains(Step.Match(code).Groups[1].Value))continue;
            redraw.Visit(code,layer.Success);
            var m=Draw.Match(code);
            if(!m.Success||!layers.Contains(m.Groups[1].Value))continue;
            var literal=m.Groups[3];
            var suffix=m.Groups[4];
            if(suffix.Success&&!counters.Contains(suffix.Value))continue;
            var text=suffix.Success?literal.Value.TrimEnd(' ','\u3000'):literal.Value;
            if(text.Contains(m.Groups[2].Value)||text!=text.Trim()||
                !RpgTextCatalog.IsText(text)||!KiriLiveConnection.SafeText(text))continue;
            int at=start-part.Length+literal.Index;
            if(!body.AsSpan(at,literal.Length).SequenceEqual(literal.Value))return null;
            result.Add(new(at,text,"drawText"));
            if(result.Count>256)return null;
            redraw.RecordDrawing();
        }
        return result.Count==0?null:new(body,result.ToArray()){
            Refreshes=clean.AsSpan(start).Trim().IsEmpty&&redraw.CoversDrawings()
        };
    }

    internal static KiriDrawing? Read(string exe,ScenarioCatalog? catalog=null)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        string file=Path.Combine(root,"data.xp3"),data=Path.Combine(root,"data");
        if(!Regular(exe)||(!Directory.Exists(data)&&(!Regular(file)||new FileInfo(file).Length>Budget+4096))||
            KiriScenario.LayoutVersion(exe) is not ("KiriKiri Z" or "KiriKiri 2")||KiriScenario.Signed(root)||
            Directory.EnumerateFileSystemEntries(root,"*.xp3").Any(p=>!p.Equals(file,StringComparison.OrdinalIgnoreCase))||
            KiriArchive.AttachedOffset(exe)>0)return null;
        byte[]? raw=null;
        if(Directory.Exists(data))
        {
            if(!Folder(data)||File.Exists(file))return null;
            file=Path.Combine(data,"startup.tjs");
            if(!Regular(file)||new FileInfo(file).Length>Budget||
               Directory.EnumerateFileSystemEntries(data).Take(2).Count()!=1)return null;
            raw=File.ReadAllBytes(file);
        }
        else
        {
            if(!Regular(file)||new FileInfo(file).Length>Budget+4096)return null;
            var scan=new ScenarioCatalog(CancellationToken.None,default,"");
            KiriArchive.Read(file,scan,(_,_)=>{},inspectStartup:b=>raw=b);
            if(scan.Incomplete)return null;
        }
        if(raw==null||raw.Length>Budget)return null;
        var parsed=Parse(Decode(raw,out string encoding,true));
        if(parsed!=null&&catalog!=null)
        {
            catalog.Reserve(raw.Length);
            catalog.Add(file,"startup.tjs",raw,encoding,parsed.rows);
        }
        // Discovery must agree for loose projects and XP3. A drawing can be
        // readable even when the original script will never redraw it.
        return parsed;
    }

    internal string Render(string folder,string nonce)
    {
        if(!Guid.TryParseExact(nonce,"N",out _)||!Path.IsPathFullyQualified(folder))throw new InvalidDataException();
        var root=Path.GetFullPath(folder).Replace('\\','/').TrimEnd('/')+"/";
        if(root.Any(c=>char.IsControl(c)||c is '\'' or '>' or '#' or '\u2028' or '\u2029'))throw new InvalidDataException();
        var b=new StringBuilder();
        b.AppendLine($$"""
            function fkrDrawing(index, original) {
                try {
                    var table = new Array();
                    table.load('{{root}}drawing.txt');
                    if (table.count > index && table[0] == '{{nonce}}' && table[index] != '') return table[index];
                } catch(e) {}
                return original;
            }
            try {
                var fkrDrawingReady = new Array();
                fkrDrawingReady.add('{{nonce}}');
                fkrDrawingReady.save('{{root}}hello.txt');
            } catch(e) {}
            """);
        int at=0;
        foreach(var row in rows)
        {
            b.Append(source,at,row.Position-1-at);
            b.Append("fkrDrawing(").Append(Array.IndexOf(Sources,row.Text)+1).Append(',');
            // Preserve spacing separately. It belongs to the original
            // number expression and may be collapsed by a translation API.
            char quote=source[row.Position-1];
            b.Append(source,row.Position-1,row.Text.Length+1).Append(quote).Append(')');
            at=row.Position+row.Text.Length;
            int gap=at;
            while(at<source.Length&&source[at] is ' ' or '\u3000')at++;
            if(at==source.Length||source[at]!=quote)throw new InvalidDataException();
            if(at>gap)b.Append('+').Append(quote).Append(source,gap,at-gap).Append(quote);
            at++;
        }
        return b.Append(source,at,source.Length-at).ToString();
    }
}
