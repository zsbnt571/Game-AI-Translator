using System.Text;
using System.Globalization;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Bridge for literal KAG3 text only. Submitted numbers can only refer to this
// scan. A caption, original or reply is never concatenated into a TJS expression.
internal sealed class KiriLiveScript(KiriQuestionTable? questions=null)
{
    internal const int FastReads=4,TotalReads=32,FastDelayMs=32,SlowDelayMs=125;
    internal const int ScriptWaitMs=FastReads*FastDelayMs+(TotalReads-FastReads)*SlowDelayMs;
    internal const int ResponseBudgetMs=ScriptWaitMs-SlowDelayMs-100;
    internal const string Helper="fusion_kag_relay.ks";
    private readonly Dictionary<string,int> ids=new(StringComparer.Ordinal);
    private readonly List<string> sources=[];
    internal string[] Sources=>sources.ToArray();
    internal int Count=>sources.Count;
    internal bool HeldPages { get; private set; }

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
    internal string Render(string name,string body,Line[] rows,bool startup=false)
    {
        if(body.Contains(Helper,StringComparison.OrdinalIgnoreCase)||body.Contains("tf.fkr",StringComparison.OrdinalIgnoreCase)||
            questions!=null&&body.Contains("fkrQuestion",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        int pos=0;
        var b=new StringBuilder();
        // The first command is at a fixed entry point, not inside an arbitrary
        // macro. Do not change names, original labels or jump targets.
        if(startup||name.Equals("scenario/first.ks",StringComparison.OrdinalIgnoreCase))
            b.Append("[call storage=\"").Append(Helper).Append("\" target=\"*open\"]\r\n");
        var choices=rows.OfType<KiriScenario.AttributeText>().Where(x=>x.Kind=="kag-numbered").ToLookup(x=>x.TokenStart);
        foreach(var row in rows)
        {
            if(row is KiriDisplayLabels.Source or KiriDisplayLabels.Site)
            {
                questions?.Labels.Bind(b,body,row,ref pos);
                continue;
            }
            // Never introduce [call] or [wait] into a synchronous script.
            if(row.Kind==KiriDialogText.Kind)
            {
                questions?.Bind(b,body,row,ref pos);
                continue;
            }
            if(row.Text.Length>6000||row.Text.Any(char.IsControl)||!RpgTextCatalog.IsText(row.Text))continue;
            if(row is KiriScenario.AttributeText { Kind:"kag-numbered" } option)
            {
                // Emit the macro once. Keep all original arguments as the
                // fallback if one of the lookups is unavailable.
                var group=choices[option.TokenStart];
                if(group.First()!=option)continue;
                int start=option.TokenStart,stop=checked(start+option.TokenLength);
                if(start<pos||stop>body.Length)throw new InvalidDataException();
                var command=body[start..stop];
                if(command[0]=='@')command="["+command[1..]+"]";
                var changed=new StringBuilder(command);
                b.Append(body,pos,start-pos).Append("[eval exp=\"tf.fkrComplete=1\"]");
                int index=0;
                foreach(var item in group.Reverse())
                {
                    int at=item.Position-start;
                    int extra=command[at-1] is '"' or '\''?1:0;
                    var optVar="tf.fkrOption"+(index++).ToString(CultureInfo.InvariantCulture);
                    b.Append(Request(item.Text)).Append("[eval exp=\"").Append(optVar).Append("=tf.fkrText\"]")
                        .Append("[eval exp=\"tf.fkrComplete=0\" cond=\"tf.fkrText == ''\"]");
                    changed.Remove(at-extra,item.Text.Length+2*extra).Insert(at-extra,"\"&"+optVar+"\"");
                }
                b.Append("[if exp=\"tf.fkrComplete\"]").Append(changed).Append("[else]").Append(command).Append("[endif]");
                if(b.Length>Limit/2)throw new InvalidDataException();
                pos=stop;
                continue;
            }
            int from=row.Position,end=from+row.Text.Length;
            string translated;
            if(KiriScenario.AttributeKind(row.Kind))
            {
                // Preserve the rest of the line literally. A common KAG form
                // places the hint, link text and endlink on one line. Only
                // parser-confirmed display arguments may use this narrow span.
                int line,stop;
                if(row is KiriScenario.AttributeText attr && row.Kind is ("kag-hint" or "kag-title" or "kag-character" or "kag-link-text" or "kag-ptext"))
                {
                    line=attr.TokenStart;
                    stop=checked(line+attr.TokenLength);
                    if(line<0||stop>body.Length||line>=from||stop<end)throw new InvalidDataException();
                }
                else
                {
                    line=body.LastIndexOf('\n',from)+1;
                    stop=body.IndexOf('\n',end);
                    if(stop<0)stop=body.Length;
                }
                string command=body[line..stop].Trim();
                bool shorthand=command.StartsWith('@');
                if(command.Length<4||!shorthand&&(command[0]!='['||command[^1]!=']')||
                    command.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Any(s=>s.Equals("cond",StringComparison.OrdinalIgnoreCase)||s.StartsWith("cond=",StringComparison.OrdinalIgnoreCase)))continue;
                from=body.IndexOf(shorthand?'@':'[',line);
                end=from+command.Length;
                int startValue=row.Position,stopValue=startValue+row.Text.Length;
                string binding="&tf.fkrText";
                if(row is KiriScenario.AttributeText {Kind:"kag-ptext"} positioned &&
                    (positioned.Leading>0 || positioned.Trailing>0))
                {
                    startValue-=positioned.Leading;
                    stopValue+=positioned.Trailing;
                    if(startValue<=from || stopValue>=end || body[startValue-1] is not ('\'' or '"'))continue;
                    string left=body[startValue..row.Position],right=body[(row.Position+row.Text.Length)..stopValue];
                    if(left.Any(c=>c is not (' ' or '\u3000'))||right.Any(c=>c is not (' ' or '\u3000')))continue;
                    // Only literal spaces enter the binding. The reply stays in the data variable.
                    binding=$"&'{left}' + tf.fkrText + '{right}'";
                }
                char delimiter=body[startValue-1];
                bool quoted=delimiter is '\'' or '"';
                if(quoted&&body[stopValue]!=delimiter)continue;
                if(!quoted&&delimiter!='=')
                {
                    int before=startValue-1;
                    while(before>=from&&char.IsWhiteSpace(body[before]))before--;
                    if(before<from||body[before]!='=')continue;
                }
                int at=startValue-from,valueLength=stopValue-startValue;
                if(at<=0||at+valueLength+(quoted?1:0)>command.Length-(shorthand?0:1)||command.AsSpan(0,at).Contains(']'))continue;
                // Skip quotes when checking for additional commands on this line.
                char quote='\0';bool compound=false;
                for(int k=1;k<command.Length-(shorthand?0:1);k++)
                {
                    char c=command[k];
                    if(quote!='\0'){if(c==quote)quote='\0';else if(c=='\\')k++;}
                    else if(c is '"' or '\'')quote=c;
                    else if(c is '[' or ']'){compound=true;break;}
                }
                if(compound||quote!='\0')continue;
                // The fallback and the translated command must both be in
                // bracket form when embedded between conditional tags.
                if(shorthand)command="["+command[1..]+"]";
                string face=row.Kind=="kag-button"?" fusioncapface=\"&tf.fkrFace\"":"";
                translated=command[..(quoted?at-1:at)]+"\""+binding+"\""+face+command[(at+valueLength+(quoted?1:0))..];
            }
            else
            {
                translated="[font face=\"&tf.fkrFont\"][emb exp=\"tf.fkrText\"][font face=user]";
            }
            if(from<pos||end>body.Length)throw new InvalidDataException();
            int frame=KiriHeldPage.Frame(body,row);
            b.Append(body,pos,from-pos);
            if(frame!=0)
            {
                HeldPages=true;
                b.Append("[eval exp=\"tf.fkrKeep=").Append(frame.ToString(CultureInfo.InvariantCulture)).Append("\"]");
            }
            // Seal each branch before it closes. Keep [endif] adjacent to
            // the original page or macro tag just as for an untracked line.
            string finish=frame==0?"":"[eval exp=\"typeof global.fkrHeldEnd != 'undefined' && global.fkrHeldEnd()\"]";
            b.Append(Request(row.Text)).Append("[if exp=\"tf.fkrText == ''\"]")
                .Append(body[from]=='@'?"["+body[(from+1)..end]+"]":body[from..end]).Append(finish)
                .Append("[else]").Append(translated).Append(finish).Append("[endif]");
            if(b.Length>Limit/2)throw new InvalidDataException();
            pos=end;
        }
        string result=pos==0&&b.Length==0?body:b.Append(body,pos,body.Length-pos).ToString();
        if(result.Contains("mp.caption",StringComparison.OrdinalIgnoreCase))
            result=KiriScenario.CaptionFonts(result);
        return result;
    }

    internal static string Channel(string folder,string nonce,bool hasQuestions=false,bool native=false,bool nativeCaptions=false,bool display=false,bool closeReceipts=false,bool commands=false,bool held=false)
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
            {{(hasQuestions?KiriQuestionTable.Script(root,nonce):"")}}
            {{(native?KiriNativeQuestions.Script(root,nonce,nativeCaptions):"")}}
            {{(display||closeReceipts?KiriDisplayBindings.Script(root,nonce):"")}}
            {{(commands?KiriCommandBar.Script(root,nonce):"")}}
            {{(held?KiriHeldPage.Script(root,nonce):"")}}
            {{KiriSystemMenu.Script(root,nonce,display,held)}}
            [endscript]
            [return]
            *read
            [iscript]
            {{(display?"try { global.fkrLabelUpdate(); } catch(e) {}":"")}}
            tf.fkrText = '';
            {{(held?"tf.fkrKey = ''; tf.fkrSource = ''; if (tf.fkrKeep === void) tf.fkrKeep = 0;":"")}}
            tf.fkrWait = false;
            try {
                var fkrState = new Array();
                fkrState.load('{{root}}state.txt');
                if (fkrState.count && fkrState[0] == '{{nonce}}') {
                    if (tf.fkrSerial === void) tf.fkrSerial = 0;
                    tf.fkrSerial = (tf.fkrSerial+1) % 100000000;
                    tf.fkrKey = (string tf.fkrId)+':'+(string tf.fkrSerial);
                    {{(held?"if (tf.fkrKeep) tf.fkrKey = '!' + tf.fkrKey;":"")}}
                    var fkrAsk = new Array();
                    fkrAsk.add(tf.fkrKey);
                    fkrAsk.save('{{root}}request.txt');
                    tf.fkrWait = true;
                }
            } catch(e) {}
            [endscript]
            """);
        for(int step=0;step<TotalReads;step++)
        {
            int delay=step<FastReads?FastDelayMs:SlowDelayMs;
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
                            {{(held?"if (tf.fkrKeep && fkrAnswer.count >= 5 && fkrAnswer[3] == '"+nonce+"') tf.fkrSource = fkrAnswer[4];":"")}}
                        }
                    }
                } catch(e) {}
                [endscript]
                """);
        }
        if(held)b.AppendLine("""
            [iscript]
            if (tf.fkrKeep) {
                try { global.fkrHeldStart(tf.fkrKeep); } catch(e) {}
                tf.fkrKeep = 0;
            }
            [endscript]
            """);
        return b.AppendLine("[return]").ToString().ReplaceLineEndings("\r\n");
    }
}
