using System.Text;
using System.Globalization;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Bridge for literal KAG3 text only. Submitted numbers can only refer to this
// scan. A caption, original or reply is never concatenated into a TJS expression.
internal sealed class KiriLiveScript
{
    internal const string Helper="fusion_kag_relay.ks";
    private readonly Dictionary<string,int> ids=new(StringComparer.Ordinal);
    private readonly List<string> sources=[];
    internal string[] Sources=>sources.ToArray();
    internal int Count=>sources.Count;

    private string Request(string text)
    {
        if(!ids.TryGetValue(text,out int number))
        {
            if(sources.Count>=100000)throw new InvalidDataException();
            number=sources.Count;
            ids[text]=number;
            sources.Add(text);
        }
        return "[eval exp=\"tf.fkrId="+number.ToString(CultureInfo.InvariantCulture)+"\"][call storage=\""+Helper+"\" target=\"*read\"]";
    }
    internal string Render(string name,string body,Line[] rows)
    {
        if(body.Contains(Helper,StringComparison.OrdinalIgnoreCase)||body.Contains("tf.fkr",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        int pos=0;
        var b=new StringBuilder();
        // The first command is at a fixed entry point, not inside an arbitrary
        // macro. Do not change names, original labels or jump targets.
        if(name.Equals("scenario/first.ks",StringComparison.OrdinalIgnoreCase))
            b.Append("[call storage=\"").Append(Helper).Append("\" target=\"*open\"]\r\n");
        foreach(var row in rows)
        {
            if(row.Text.Length>6000||row.Text.Any(char.IsControl)||!RpgTextCatalog.IsText(row.Text))continue;
            int from=row.Position,end=from+row.Text.Length;
            string translated;
            if(row.Kind=="kag-button")
            {
                // Only an isolated, unconditional control. Expressions, embedded
                // tags and shorthand commands keep their original evaluation order.
                int line=body.LastIndexOf('\n',from)+1;
                int stop=body.IndexOf('\n',end);
                if(stop<0)stop=body.Length;
                string command=body[line..stop].Trim();
                if(command.Length<4||command[0]!='['||command[^1]!=']'||command.Contains(" cond",StringComparison.OrdinalIgnoreCase))continue;
                from=body.IndexOf('[',line);
                end=from+command.Length;
                char delimiter=body[row.Position-1];
                bool quoted=delimiter is '\'' or '"';
                if(quoted&&body[row.Position+row.Text.Length]!=delimiter)continue;
                if(!quoted&&delimiter!='=')continue;
                int at=row.Position-from;
                if(at<=0||at+row.Text.Length+(quoted?1:0)>=command.Length||command.AsSpan(0,at).Contains(']'))continue;
                // Skip quotes when checking for additional commands on this line.
                char quote='\0';bool compound=false;
                for(int k=1;k<command.Length-1;k++)
                {
                    char c=command[k];
                    if(quote!='\0'){if(c==quote)quote='\0';else if(c=='\\')k++;}
                    else if(c is '"' or '\'')quote=c;
                    else if(c is '[' or ']'){compound=true;break;}
                }
                if(compound||quote!='\0')continue;
                translated=command[..(quoted?at-1:at)]+"\"&tf.fkrText\" fusioncapface=\"&tf.fkrFace\""+command[(at+row.Text.Length+(quoted?1:0))..];
            }
            else
            {
                translated="[font face=\"&tf.fkrFont\"][emb exp=\"tf.fkrText\"][font face=user]";
            }
            if(from<pos||end>body.Length)throw new InvalidDataException();
            b.Append(body,pos,from-pos).Append(Request(row.Text)).Append("[if exp=\"tf.fkrText == ''\"]")
                .Append(body,from,end-from).Append("[else]").Append(translated).Append("[endif]");
            if(b.Length>Limit/2)throw new InvalidDataException();
            pos=end;
        }
        string result=pos==0&&b.Length==0?body:b.Append(body,pos,body.Length-pos).ToString();
        if(result.Contains("mp.caption",StringComparison.OrdinalIgnoreCase))
            result=KiriScenario.CaptionFonts(result);
        return result;
    }

    internal static string Channel(string folder,string nonce)
    {
        if(!Guid.TryParseExact(nonce,"N",out _)||!Path.IsPathFullyQualified(folder))throw new ArgumentException();
        string root=Path.GetFullPath(folder).Replace('\\','/').TrimEnd('/')+"/";
        // Quote as a literal inside an iscript block. Do not permit script
        // delimiters or storage/archive operators in a data path.
        if(root.Any(c=>char.IsControl(c)||c is '[' or ']' or '>' or '#' or '\u2028' or '\u2029'))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        root=root.Replace("'","\\'");
        var b=new StringBuilder();
        b.AppendLine($$"""
            *open
            [iscript]
            try {
                var fkrSignal = new Array();
                fkrSignal.add('{{nonce}}');
                fkrSignal.save('{{root}}hello.txt');
            } catch(e) {}
            [endscript]
            [return]
            *read
            [iscript]
            tf.fkrText = '';
            tf.fkrWait = false;
            try {
                var fkrState = new Array();
                fkrState.load('{{root}}state.txt');
                if (fkrState.count && fkrState[0] == '{{nonce}}') {
                    if (tf.fkrSerial === void) tf.fkrSerial = 0;
                    tf.fkrSerial = (tf.fkrSerial+1) % 100000000;
                    tf.fkrKey = (string tf.fkrId)+':'+(string tf.fkrSerial);
                    var fkrAsk = new Array();
                    fkrAsk.add(tf.fkrKey);
                    fkrAsk.save('{{root}}request.txt');
                    tf.fkrWait = true;
                }
            } catch(e) {}
            [endscript]
            """);
        for(int step=0;step<32;step++)
        {
            int delay=step<4?32:125;
            b.AppendLine($$"""
                [wait time={{delay}} canskip=false cond="tf.fkrWait"]
                [iscript]
                if (tf.fkrWait) try {
                    var fkrAnswer = new Array();
                    fkrAnswer.load('{{root}}answer.txt');
                    if (fkrAnswer.count >= 3 && fkrAnswer[0] == tf.fkrKey) {
                        tf.fkrWait = false;
                        var fkrLine = fkrAnswer[2];
                        var fkrIndex = +fkrAnswer[1];
                        if (fkrIndex >= 0 && fkrIndex <= 3 && fkrLine.length <= 6000 &&
                            fkrLine.indexOf('[') < 0 && fkrLine.indexOf(']') < 0) {
                            tf.fkrFont = ['Segoe UI','Microsoft YaHei','Yu Gothic','Malgun Gothic'][fkrIndex];
                            tf.fkrFace = fkrIndex;
                            tf.fkrText = fkrLine;
                        }
                    }
                } catch(e) {}
                [endscript]
                """);
        }
        return b.AppendLine("[return]").ToString().ReplaceLineEndings("\r\n");
    }
}
