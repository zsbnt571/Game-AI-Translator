using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Some games put plain story pages in StreamingAssets/Texts or named TextAssets.
// A leading [style] alone is not evidence of a JSON array or of a story script.
// Emit only complete display units. Never infer a source from the control word.
internal static class UnityPageText
{
    internal const string Incomplete="部分对白页包含无法确认的指令或未闭合标记，已保留其余完整页面";
    private static readonly Regex Folder=new(@"(?:^|/)(?:texts?|dialog(?:ue)?s?|stories|scenario|story|chapters?)/[^/]+\.txt\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Scene=new(@"^(?:scene|chapter|dialog(?:ue)?|story|scenario)(?:[0-9]+|[ _.-])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Tag=new(@"\[([/-]?)([a-zA-Z]{1,32})\]",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Speaker=new(@"^(?:[\p{L}_][\p{L}\p{N}_ .\-]{0,55}|\?{1,6})$",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Unsafe=new(@"(?:^|\n)\s*(?:[/@#;]|(?:label|jump|call|return|function|var|set|if|else|goto)\b)|(?:=>|://|[{}=\x00\\|]|</?\w+[^>]*>)",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static bool Read(string name,string body,Action<string,string> add,CancellationToken cancellation,Action<string> incomplete)
    {
        if(body.Length is 0 or >2097152||body.IndexOf('\0')>=0)return false;
        string path=name.Replace('\\','/');bool external=Folder.IsMatch(path);
        if(!external&&(!Scene.IsMatch(Path.GetFileName(path))||Path.GetExtension(path) is not ("" or ".txt")))return false;
        string input=body.TrimStart('\ufeff',' ','\n','\r','\t');
        if(input.Length==0||input.StartsWith('{')||input.StartsWith("[\"")||input.StartsWith("[]"))return false;
        bool hasPair=input.Contains("[/",StringComparison.Ordinal)||input.Contains("[-",StringComparison.Ordinal);
        bool pages=external&&input.Contains("[end]",StringComparison.Ordinal);
        if(!pages&&!hasPair&&external)return false;
        bool transcript=false;
        if(!external)
        {
            // Require multiple independent speaker / speech blocks. A name
            // decorated with a route or expression key is never prose.
            int blocks=0,paired=0;string first="";int count=0;
            void Inspect()
            {
                if(count==0)return;
                if(first!="//")blocks++;
                if(count==2&&Speaker.IsMatch(first))paired++;
                first="";count=0;
            }
            using var probe=new StringReader(input);
            while(probe.ReadLine() is {} line)
            {
                cancellation.ThrowIfCancellationRequested();
                if(string.IsNullOrWhiteSpace(line)){Inspect();continue;}
                if(count++==0)first=line.Trim();
            }
            Inspect();
            if(paired<2||paired*2<blocks)return false;
            transcript=true;
        }
        var rows=new List<(string Text,int Line)>();
        bool partial=false;int pairs=0,breaks=0,number=0,start=1;
        var page=new StringBuilder();
        void Emit()
        {
            string block=page.ToString().Trim();page.Clear();if(block.Length==0)return;
            if(block=="//"||block.StartsWith("//",StringComparison.Ordinal))return;
            int at=start;
            if(transcript)
            {
                int split=block.IndexOf('\n');
                if(split>=0)
                {
                    if(!Speaker.IsMatch(block[..split].Trim())||block.IndexOf('\n',split+1)>=0){partial=true;return;}
                    block=block[(split+1)..].Trim();at++;
                }
                else if(Speaker.IsMatch(block)||!block.Any(c=>char.IsPunctuation(c)&&c!='_'))return;
            }
            var tags=new Stack<string>();var visible=new StringBuilder();int previous=0;
            int matched=0;
            foreach(Match match in Tag.Matches(block))
            {
                cancellation.ThrowIfCancellationRequested();
                visible.Append(block,previous,match.Index-previous);previous=match.Index+match.Length;
                string key=match.Groups[2].Value;
                if(match.Groups[1].Length==0)
                {
                    if(tags.Count>=32){partial=true;return;}
                    tags.Push(key);
                }
                else if(!tags.TryPop(out string? opening)||opening!=key){partial=true;return;}
                else matched++;
            }
            visible.Append(block,previous,block.Length-previous);
            string text=visible.ToString().Trim();
            if(tags.Count>0||text.IndexOfAny(['[',']'])>=0||Unsafe.IsMatch(text)||GameResourcePath.IsFile(text)||GameResourcePath.IsProgram(text))
            {partial=true;return;}
            if(block.Length>6000){partial=true;return;}
            if(!UnityEmbeddedCatalog.IsDisplayText(text))return;
            // Serialized components can already contain the same line with
            // its tags. Keep that authored key for transcripts, not a second
            // request for the stripped spelling of each tagged line.
            pairs+=matched;rows.Add((transcript?block:text,at));
        }
        using var lines=new StringReader(input);
        while(lines.ReadLine() is {} line)
        {
            cancellation.ThrowIfCancellationRequested();number++;
            if(pages&&line.Trim()=="[end]"){breaks++;Emit();start=number+1;continue;}
            if(!pages&&string.IsNullOrWhiteSpace(line)){Emit();start=number+1;continue;}
            if(page.Length==0&&string.IsNullOrWhiteSpace(line)){start=number+1;continue;}
            if(page.Length>0)page.Append('\n');
            page.Append(line.TrimEnd());
            if(rows.Count>20000)return false;
        }
        Emit();
        if(rows.Count==0||!transcript&&pairs==0&&(breaks==0||rows.Count<2)||pages&&breaks==0)return false;
        foreach(var row in rows)add(row.Text,"page:"+row.Line.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if(partial)incomplete(Incomplete);
        return true;
    }
}
