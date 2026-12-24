namespace ScreenshotTranslationUiTester;

// Map original field locations to a choice group only when a literal story
// command and its immediately preceding narrative are in the same block.
internal sealed record NovelChoiceReference(string Group,int Index,string[] Previous)
{
    static bool IsInterface(string label)=>System.Text.RegularExpressions.Regex.IsMatch(label,@"^(?:title|menu|main_menu|config|settings|preferences|choicescript_stats|choicescript_restore)(?:$|[._-])",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    internal static Dictionary<string,NovelChoiceReference> Naninovel(string file,string body,Action check)
    {
        var result=new Dictionary<string,NovelChoiceReference>(StringComparer.Ordinal);
        if(!body.Contains("@choice",StringComparison.Ordinal)||IsInterface(Path.GetFileNameWithoutExtension(file)))return result;
        var history=new Queue<string>();
        var options=new List<int>();
        string[] previous=[];
        bool interfaceLabel=false;
        var lines=body.Replace("\r\n","\n").Split('\n');
        for(int i=0;i<lines.Length;i++)
        {
            check();
            string text=lines[i].Trim();
            if(text.Length==0||text.StartsWith(';'))continue;
            if(text.StartsWith('#'))interfaceLabel=IsInterface(text[1..].Trim());
            if(!interfaceLabel&&System.Text.RegularExpressions.Regex.IsMatch(text,"^@choice\\s+\"[^\"{}\\[\\]\\\\]+\"(?:\\s+goto:[\\w./#-]+)?\\s*$"))
            {
                if(options.Count==0)previous=history.ToArray();
                if(options.Count<65)options.Add(i+1);
                history.Clear();continue;
            }
            if(text=="@stop"&&options.Count is >=2 and <=64&&previous.Length>0)
                for(int k=0;k<options.Count;k++)result["line:"+options[k]]=new("line:"+options[0],k,previous);
            options.Clear();
            if(interfaceLabel||text[0] is '#' or '@'||text.IndexOfAny(['[',']','{','}'])>=0){history.Clear();continue;}
            text=System.Text.RegularExpressions.Regex.Replace(text,@"^[\p{L}\p{N}_.]+:\s*","");
            if(text.Length is 0 or >600){history.Clear();continue;}
            history.Enqueue(text);
            while(history.Count>3||history.Sum(t=>t.Length)>1200)history.Dequeue();
        }
        return result;
    }
    internal static Dictionary<string,NovelChoiceReference> Read(string content,bool tyrano,Action check,string file="")
    {
        var found=new Dictionary<string,NovelChoiceReference>(StringComparer.Ordinal);
        if(IsInterface(Path.GetFileNameWithoutExtension(file)))return found;
        string? opaqueEnd=null;
        bool interfaceLabel=false;
        var lines=content.Replace("\r\n","\n").Split('\n');
        static int Indent(string line)=>line.Length-line.TrimStart(' ').Length;
        static bool Glink(string line)=>line.StartsWith("@glink ",StringComparison.Ordinal)||
            line.StartsWith("[glink ",StringComparison.Ordinal)&&line.EndsWith(']')&&line.IndexOf(']')==line.Length-1;
        for(int i=0;i<lines.Length;i++)
        {
            check();var line=lines[i].Trim();
            if(tyrano)
            {
                var command=System.Text.RegularExpressions.Regex.Match(line,@"^[@\[]([a-zA-Z_]+)(?=[\s\]]|$)");
                string tag=command.Success?command.Groups[1].Value.ToLowerInvariant():"";
                if(opaqueEnd!=null){if(tag==opaqueEnd)opaqueEnd=null;continue;}
                opaqueEnd=tag switch{"macro"=>"endmacro","iscript"=>"endscript","html"=>"endhtml",_=>null};
                if(line.StartsWith('*'))interfaceLabel=IsInterface(line.TrimStart('*').Split('|')[0]);
            }
            else if(line.StartsWith("*label ",StringComparison.OrdinalIgnoreCase))interfaceLabel=IsInterface(line[7..].Trim());
            if(interfaceLabel||opaqueEnd!=null)continue;
            if(tyrano?!Glink(line):line is not ("*choice" or "*fake_choice"))continue;
            var previous=new List<string>();
            int indent=Indent(lines[i]);
            for(int k=i-1;k>=0&&i-k<=24&&previous.Count<3;k--)
            {
                string text=lines[k].Trim();
                if(text.Length==0)continue;
                if(Indent(lines[k])!=indent||lines[k].Contains('\t')||text[0] is '*' or '#' or ';' or '@' or '/' or '<')break;
                if(tyrano)foreach(var end in new[]{"[p]","[l]"})if(text.EndsWith(end,StringComparison.Ordinal))text=text[..^3].TrimEnd();
                if(text.Length is 0 or >600||text.IndexOfAny(['[',']','{','}','\\','$','<','>'])>=0||previous.Sum(p=>p.Length)+text.Length>1200)break;
                previous.Add(text);
            }
            if(previous.Count==0)continue;
            previous.Reverse();var history=previous.ToArray();
            var locations=new List<string>();
            int j=tyrano?i:i+1,optionIndent=-1;
            for(;j<lines.Length&&j-i<=512&&locations.Count<=64;j++)
            {
                check();var raw=lines[j];var label=raw.Trim();if(label.Length==0)continue;
                if(tyrano)
                {
                    if(!Glink(label)||Indent(raw)!=indent)break;
                    // Conditional or evaluated attributes do not prove which menu will appear.
                    if(label.Contains(" cond=",StringComparison.OrdinalIgnoreCase)||label.Contains('&')||label.Contains('%')){locations.Clear();break;}
                }
                else
                {
                    int depth=Indent(raw);
                    if(raw.Contains('\t')||depth<=indent)break;
                    if(optionIndent<0)optionIndent=depth;
                    if(depth>optionIndent)continue;
                    if(depth!=optionIndent||!label.StartsWith('#')||label.Contains('$')||label.Contains('{')){locations.Clear();break;}
                }
                locations.Add("line:"+(j+1)+(tyrano?"/tag:0/text":"/choice"));
            }
            if(tyrano&&(j>=lines.Length||lines[j].Trim() is not ("[s]" or "@s")))continue;
            if(locations.Count is <2 or >64)continue;
            for(int k=0;k<locations.Count;k++)found[locations[k]]=new("line:"+(i+1),k,history);
            if(tyrano)i=j;
        }
        return found;
    }
}
