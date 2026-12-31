using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Some KAG scripts dispatch a name as a macro argument. The same value may
// select a voice, sprite or variable. Only the final display expression can
// use a translated value. No edit to the command or the argument itself.
internal static class KiriDisplayLabels
{
    internal const string Speaker="kag-speaker", Prompt="kag-layer-caption", Answer="kag-layer-answer";
    internal sealed record Source(int At,string Value,string Category) : Line(At,Value,Category);
    internal sealed record Site(int At,string Expression,string Category) : Line(At,"",Category);
    internal sealed record Layout(Source[] Values,Site[] Uses);
    private static readonly Layout Empty=new([],[]);
    private const RegexOptions Opt=RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    private static readonly Regex Macro=new("""^macro\s+name\s*=\s*(?:"(?<id>[^"\s\[\]]+)"|'(?<id>[^'\s\[\]]+)'|(?<id>[^\s"'\[\]]+))$""",Opt|RegexOptions.IgnoreCase);
    private static readonly Regex Embed=new("""^emb\s+exp\s*=\s*(?:"(?<read>mp\.(?:name|speaker|actor|chara|character))"|'(?<read>mp\.(?:name|speaker|actor|chara|character))')$""",Opt);
    private static readonly Regex Forward=new("""^(?<id>[\p{L}_][\p{L}\p{N}_]*)\s+(?:\*\s+)?(?<arg>name|speaker|actor|chara|character)\s*=\s*(?:"(?<val>[^"\\\r\n]+)"|'(?<val>[^'\\\r\n]+)')$""",Opt);
    private static readonly Regex Assigned=new(@"\bmp\.(name|speaker|actor|chara|character)\s*(?:[+\-*/]?=|\+\+|--)",Opt);
    private static readonly Regex LayerConstant=new("""^kag\.strYN(?:Close|Cancel|Start)\s*=\s*(?:"(?<val>[^"\\\r\n]+)"|'(?<val>[^'\\\r\n]+)')\s*;$""",Opt);
    private static readonly Regex DialogClass=new(@"^class\s+YesNoDialogLayer\s+extends\s+ImageDialogLayer\s*\{?$",Opt);
    private static readonly Regex FullQuestion=new(@"^yesbutton\.dispMessage\(\s*(?<read>message)\s*\)\s*;$",Opt);
    private static readonly Regex Negative=new(@"^nobutton\.dispMessage\(\s*(?<read>kag\.strYNCancel)\s*\)\s*;$",Opt);
    internal const string Asking="kag-close-asked", Accepted="kag-close-accepted", Returned="kag-close-returned";
    private static readonly Regex OnClose=new("""^obj\.askYesNoLayer\(\s*(?:kag\.strYNClose|"[^"\\\r\n]+"|'[^'\\\r\n]+')\s*,\s*onCloseQuery_2nd\s*\)\s*;$""",Opt);
    private static readonly Regex AskFunction=new(@"^function\s+askYesNoLayer\(\s*message\s*,\s*yf\s*,\s*yp\s*,\s*nf\s*,\s*np\s*,\s*elm\s*\)\s*\{?$",Opt);
    private static readonly Regex CloseFunction=new(@"^function\s+onCloseQuery\(\s*\)\s*\{?$",Opt);
    private static readonly Regex LayerReady=new(@"^lastyesno\s*=\s*false\s*;$",Opt);
    private static readonly Regex AnswerBranch=new(@"^if\s*\(\s*yesno\s*\)\s*\{?$",Opt);
    private static readonly Regex ButtonPair=new(@"^\w+\s*=\s*new\s+YesNoDialogLayer\([^;]+,\s*message\s*,$",Opt);
    private static readonly Regex AcceptTrigger=new(@"^myYesNoFunc\s*,\s*true\s*,$",Opt);
    private static readonly Regex RejectTrigger=new(@"^myYesNoFunc\s*,\s*false\s*,\s*options\s*\)\s*;$",Opt);
    private static readonly Regex Response=new(@"^function\s+myYesNoFunc\(\s*yesno\s*\)\s*\{?$",Opt);
    private static readonly Regex AnswerStore=new(@"^lastyesno\s*=\s*yesno\s*;$",Opt);
    private static bool Valid(string value)=>value.Length<=64 && KiriDialogText.Valid(value)
        && RpgTextCatalog.IsText(value) && value.Any(char.IsLetter);
    private sealed class Definition(string name)
    {
        internal readonly string Id=name;
        internal readonly List<Site> Uses=[];
        internal readonly List<(string Command,string Arg,Source Label)> Arguments=[];
        internal bool Dynamic;
        internal readonly HashSet<string> Written=new(StringComparer.Ordinal);
    }
    private readonly record struct Statement(int Start,string Code);
    internal static Layout Scan(string body)
    {
        if(body.Length>Limit || body.Contains("fkrLabel",StringComparison.OrdinalIgnoreCase) || !(body.Contains("mp.",StringComparison.Ordinal) &&
            body.Contains("emb",StringComparison.Ordinal) || body.Contains("strYN",StringComparison.Ordinal) ||
            body.Contains("myYesNoFunc",StringComparison.Ordinal) && body.Contains("askYesNoLayer",StringComparison.Ordinal)))return Empty;
        if(body.AsSpan().Count('\n')>120000)return Empty;
        var definitions=new List<Definition>();
        var sites=new List<Site>();
        var values=new List<Source>();
        var script=new List<Statement>();
        int depth=0,pos=0;bool inScript=false,ignore=false;
        Definition? definition=null;
        foreach(string raw in body.Split('\n'))
        {
            int start=pos;pos+=raw.Length+1;
            string line=raw.Trim();
            if(line.Length==0||line[0]==';')continue;
            if(inScript)
            {
                if(line is "[endscript]" or "@endscript")
                {
                    if(depth==0 && !ignore && definition==null)Layer(script,values,sites);
                    script.Clear();inScript=false;depth=0;continue;
                }
                if(depth>=0)
                {
                    string statement=KiriDialogText.Statement(raw,ref depth);
                    if(statement.Length!=0 && script.Count>=16000)return Empty;
                    if(statement.Length!=0)
                        script.Add(new(start+raw.Length-raw.TrimStart().Length,statement));
                }
                continue;
            }
            if(line is "[ignore]" or "@ignore" || line.StartsWith("[ignore ",StringComparison.Ordinal) ||
                line.StartsWith("@ignore ",StringComparison.Ordinal)){ignore=true;continue;}
            if(ignore){if(line is "[endignore]" or "@endignore")ignore=false;continue;}
            if(line is "[iscript]" or "@iscript")
            {
                if(definition!=null)definition.Dynamic=true;
                inScript=true;continue;
            }
            if(line.Length>2048)
            {
                if(definition!=null)definition.Dynamic=true;
                if(line.StartsWith("[macro",StringComparison.OrdinalIgnoreCase)||line.StartsWith("@macro",StringComparison.OrdinalIgnoreCase))
                    return Empty;
                continue;
            }
            string tag;
            if(line[0]=='@')tag=line[1..];
            else if(line[0]=='['&&line[^1]==']'&&line.Length>2&&line[1]!='[')tag=line[1..^1];
            else continue;
            int offset=start+raw.Length-raw.TrimStart().Length+1;
            if(tag.Equals("endmacro",StringComparison.OrdinalIgnoreCase))
            {
                if(definition==null)return Empty;
                definitions.Add(definition);definition=null;
                if(definitions.Count>2048)return Empty;
                continue;
            }
            if(tag.StartsWith("macro ",StringComparison.OrdinalIgnoreCase)||tag.StartsWith("macro\t",StringComparison.OrdinalIgnoreCase))
            {
                if(definition!=null)return Empty;
                // Compound single-line helpers are closed on the same line.
                // Reserve their names to detect duplicates without using their
                // internals as a source or a rendering site.
                int boundary=tag.IndexOf(']');
                if(line[0]=='['&&boundary>0&&tag.EndsWith("[endmacro",StringComparison.OrdinalIgnoreCase))
                {
                    var header=Macro.Match(tag[..boundary]);
                    if(!header.Success || tag.Contains("[macro",StringComparison.OrdinalIgnoreCase) ||
                        tag.Contains("[endmacro]",StringComparison.OrdinalIgnoreCase) ||
                        tag.Contains("[iscript",StringComparison.OrdinalIgnoreCase))return Empty;
                    definitions.Add(new(header.Groups["id"].Value){Dynamic=true});
                    if(definitions.Count>2048)return Empty;
                    continue;
                }
                var macro=Macro.Match(tag);
                definition=new(macro.Success?macro.Groups["id"].Value:"");
                continue;
            }
            if(definition==null || definition.Id.Length==0)continue;
            if(tag.Contains("mp.",StringComparison.Ordinal))
                foreach(Match write in Assigned.Matches(tag))definition.Written.Add(write.Groups[1].Value);
            var field=Embed.Match(tag);
            if(field.Success)
            {
                var read=field.Groups["read"];
                definition.Uses.Add(new(offset+read.Index,read.Value,Speaker));
            }
            else if(tag.Contains('='))
            {
                var call=Forward.Match(tag);
                if(!call.Success)continue;
                var v=call.Groups["val"];
                if(Valid(v.Value))definition.Arguments.Add((call.Groups["id"].Value,call.Groups["arg"].Value,
                    new(offset+v.Index,v.Value,Speaker)));
            }
        }
        if(inScript||ignore||definition!=null)return Empty;
        var byName=definitions.Where(x=>x.Id.Length!=0).GroupBy(x=>x.Id,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single(),StringComparer.OrdinalIgnoreCase);
        var selected=new HashSet<Site>();
        foreach(var wrapper in byName.Values)
        {
            if(wrapper.Dynamic||wrapper.Arguments.Count!=1)continue;
            var (name,arg,label)=wrapper.Arguments[0];
            if(!byName.TryGetValue(name,out var sink)||sink==wrapper||sink.Dynamic||sink.Uses.Count!=1)continue;
            var use=sink.Uses[0];
            if(sink.Written.Contains(arg)||use.Expression!="mp."+arg)continue;
            values.Add(label);
            selected.Add(use);
        }
        sites.AddRange(selected);
        if(values.Count>2048 || sites.Count>256)return Empty;
        return new(values.OrderBy(x=>x.At).ToArray(),sites.OrderBy(x=>x.At).ToArray());
    }

    // Do not infer a dismissal from button text. A KAG window can immediately
    // answer the OS request with false and keep an independent dialog alive.
    // Observe only the original close path and an accepted, two-way callback.
    private static void FindDismissal(List<Statement> rows,List<Site> sites)
    {
        int Unique(Regex regex)
        {
            int at=rows.FindIndex(line=>regex.IsMatch(line.Code));
            return at<0||rows.FindIndex(at+1,line=>regex.IsMatch(line.Code))>=0?-1:at;
        }
        int close=Unique(OnClose),handler=Unique(CloseFunction),answer=Unique(Response),ask=Unique(AskFunction);
        if(handler<0||close<=handler||close>handler+32||close+1>=rows.Count||answer<0||ask<0)return;
        if(rows[close+1].Code!=".Window.onCloseQuery(false);" ||
            rows[close-1].Code!="}"&&!rows[close-1].Code.EndsWith(';')&&!rows[close-1].Code.EndsWith('{'))return;
        for(int i=handler+1;i<close;i++)
            if(rows[i].Code.StartsWith("function ",StringComparison.Ordinal))return;
        int field=answer+1;
        if(field<rows.Count && rows[field].Code=="{")field++;
        if(field+1>=rows.Count||!AnswerStore.IsMatch(rows[field].Code)||!AnswerBranch.IsMatch(rows[field+1].Code))return;
        int init=ask+1;
        while(init<rows.Count&&init<=ask+8&&!LayerReady.IsMatch(rows[init].Code))
        {
            if(rows[init].Code=="}"||rows[init].Code.StartsWith("function ",StringComparison.Ordinal))return;
            init++;
        }
        if(init>=rows.Count||init>ask+8 ||
           !(rows[init-1].Code=="return false;"||rows[init-1].Code.EndsWith('{')))return;
        bool bound=false;
        for(int i=init+1;i+2<rows.Count&&i<init+22;i++)
        {
            if(rows[i].Code=="}"||rows[i].Code.StartsWith("function ",StringComparison.Ordinal))break;
            if(!ButtonPair.IsMatch(rows[i].Code))continue;
            if(!AcceptTrigger.IsMatch(rows[i+1].Code)||!RejectTrigger.IsMatch(rows[i+2].Code))return;
            bound=true;
        }
        if(!bound)return;
        // The call may already have a translated literal in its argument list.
        // Insert beside the call, leaving the existing argument edits untouched.
        sites.Add(new(rows[close].Start,"",Asking));
        sites.Add(new(rows[close].Start+rows[close].Code.Length,"",Returned));
        sites.Add(new(rows[init].Start,rows[init].Code,Accepted));
        sites.Add(new(rows[field].Start,rows[field].Code,Answer));
    }

    private static void Layer(List<Statement> script,List<Source> values,List<Site> sites)
    {
        // The language table and the view class are often separate KS files.
        // Do not replace constants, return codes, enable flags or handlers.
        bool dialog=script.Count(q=>DialogClass.IsMatch(q.Code))==1;
        if(dialog)FindDismissal(script,sites);
        if(!script.Any(q=>q.Code.Contains("strYN",StringComparison.Ordinal)))return;
        foreach(var row in script)
        {
            var label=LayerConstant.Match(row.Code);
            if(!label.Success)continue;
            var text=label.Groups["val"];
            if(Valid(text.Value))values.Add(new(row.Start+text.Index,text.Value,Prompt));
        }
        if(!dialog)return;
        int type=script.FindIndex(q=>DialogClass.IsMatch(q.Code));
        int ctor=script.FindIndex(type+1,q=>q.Code.StartsWith("function YesNoDialogLayer(",StringComparison.Ordinal));
        if(ctor<0)return;
        bool positive=false,negative=false;
        for(int i=ctor+1;i+1<script.Count&&i<ctor+40;i++)
        {
            string line=script[i].Code;
            if(line.StartsWith("function ",StringComparison.Ordinal)||line=="}")break;
            if(line.StartsWith("yesbutton",StringComparison.Ordinal)&&line.Contains("new YesNoOkButtonLayer(",StringComparison.Ordinal))positive=true;
            if(line.StartsWith("nobutton",StringComparison.Ordinal)&&line.Contains("new YesNoOkButtonLayer(",StringComparison.Ordinal))negative=true;
            if(!positive||!negative||!(script[i-1].Code.EndsWith(';')||script[i-1].Code=="{"))continue;
            var yes=FullQuestion.Match(line);var no=Negative.Match(script[i+1].Code);
            if(!yes.Success||!no.Success)continue;
            sites.Add(new(script[i].Start+yes.Groups["read"].Index,yes.Groups["read"].Value,Prompt));
            sites.Add(new(script[i+1].Start+no.Groups["read"].Index,no.Groups["read"].Value,Prompt));
            break;
        }
    }
}

// Non-blocking lookup for UI calls that cannot suspend the KAG parser.
// Only known labels from this patch are eligible. The helper reads a single
// snapshot for a pair of buttons so it never mixes their languages or roles.
internal sealed class KiriDisplayBindings
{
    internal sealed record Key(string Prefix,string Text);
    private readonly HashSet<Key> values=[];
    private bool speakers,buttons,commands;
    internal bool Receipts { get;private set; }
    internal Key[] Active=>values.Where(k=>k.Prefix switch {"N"=>speakers,"B"=>commands,_=>buttons}).OrderBy(q=>q.Prefix,StringComparer.Ordinal).ToArray();

    internal void Bind(StringBuilder result,string code,Line item,ref int cursor)
    {
        if(item is KiriDisplayLabels.Source label)
        {
            string prefix=label.Category switch {KiriDisplayLabels.Speaker=>"N",KiriCommandBar.Caption=>"B",_=>"P"};
            if(values.Count<256)values.Add(new(prefix,label.Text));
            return;
        }
        if(item is not KiriDisplayLabels.Site site)return;
        int at=site.Position,end=checked(at+site.Expression.Length);
        if(at<cursor||end>code.Length||!code.AsSpan(at,site.Expression.Length).SequenceEqual(site.Expression))
            throw new InvalidDataException();
        if(site.Category==KiriCommandBar.Layer)
        {
            if(site.Expression!="}")throw new InvalidDataException();
            result.Append(code,cursor,at-cursor).Append(KiriCommandBar.Paint).Append("\r\n}");
            commands=true;
        }
        else if(site.Category==KiriCommandBar.Attach)
        {
            result.Append(code,cursor,at-cursor).Append(KiriCommandBar.Bind(site.Expression));
        }
        else if(site.Category==KiriNameWindow.Paint)
        {
            if(site.Expression!="text")throw new InvalidDataException();
            result.Append(code,cursor,at-cursor)
                .Append("(typeof global.fkrLabel == 'undefined' ? text : global.fkrLabel(text))");
            speakers=true;
        }
        else if(site.Category==KiriDisplayLabels.Speaker)
        {
            if(site.Expression is not ("mp.name" or "mp.speaker" or "mp.actor" or "mp.chara" or "mp.character")||
               at==0||end==code.Length||code[at-1] is not ('"' or '\'')||code[at-1]!=code[end])throw new InvalidDataException();
            char q=code[at-1]=='"'?'\'':'"';
            result.Append(code,cursor,at-cursor).Append("(typeof global.fkrLabel == ").Append(q).Append("undefined")
                .Append(q).Append(" ? ").Append(site.Expression).Append(" : global.fkrLabel(").Append(site.Expression).Append("))");
            speakers=true;
        }
        else if(site.Category is KiriDisplayLabels.Asking or KiriDisplayLabels.Returned)
        {
            if(site.Expression.Length!=0)throw new InvalidDataException();
            result.Append(code,cursor,at-cursor)
                .Append(" try { global.fkrLabelAsking = ")
                .Append(site.Category==KiriDisplayLabels.Asking?"true":"false").Append("; } catch(e) {} ");
        }
        else if(site.Category==KiriDisplayLabels.Accepted)
        {
            // An existing question may have rejected a second request.
            // Only arm this receipt after the engine has accepted a new one.
            result.Append(code,cursor,end-cursor)
                .Append(" try { global.fkrLabelClose = global.fkrLabelAsking === true; } catch(e) {}");
        }
        else if(site.Category==KiriDisplayLabels.Answer)
        {
            Receipts=true;
            // Preserve both the original answer and control flow. This is
            // a one-way receipt, never an answer supplied by the client.
            result.Append(code,cursor,end-cursor)
                .Append(" try { if (typeof global.fkrLabelAnswered != 'undefined') global.fkrLabelAnswered(yesno); } catch(e) {}");
        }
        else if(site.Expression=="message")
        {
            int start=code.LastIndexOf("yesbutton.dispMessage(",at,StringComparison.Ordinal);
            if(start<cursor||start<at-2048)throw new InvalidDataException();
            result.Append(code,cursor,start-cursor)
                .Append("var fkrLabelPair = typeof global.fkrLabelDialog == 'undefined' ? void : global.fkrLabelDialog(message); ")
                .Append(code,start,at-start).Append("(fkrLabelPair === void ? message : fkrLabelPair[0])");
        }
        else if(site.Expression=="kag.strYNCancel")
        {
            result.Append(code,cursor,at-cursor).Append("(fkrLabelPair === void ? kag.strYNCancel : fkrLabelPair[1])");
            buttons=true;
        }
        else throw new InvalidDataException();
        if(result.Length>Limit/2)throw new InvalidDataException();
        cursor=end;
    }

    internal static string Payload(string nonce,Key[] keys,IReadOnlyDictionary<string,string> translations,bool enabled)
    {
        if(!Guid.TryParseExact(nonce,"N",out _)||keys.Length>256)throw new InvalidDataException();
        var output=new StringBuilder(nonce);
        if(enabled)foreach(var row in keys)
        {
            if(row.Prefix is not ("P" or "N" or "B") || !KiriDialogText.Valid(row.Text) ||
               !translations.TryGetValue(row.Text,out var label) || !KiriDialogText.Valid(label) ||
               !KiriLiveConnection.SafeText(label) || label.Length>64 ||
               (row.Prefix=="N"&&label.Length>32)||(row.Prefix=="B"&&label.Length>48))continue;
            output.Append("\r\n").Append(row.Prefix).Append(row.Text).Append("\r\n").Append(label);
        }
        return output.ToString();
    }

    internal static bool TryNotice(string record,string nonce,Key[] keys,out int dismissed,out string[] captions)
    {
        dismissed=0;captions=[];
        if(record.Length>60 || nonce.Length!=32 || keys.Length>256)return false;
        var fields=record.Split(':');
        if(fields.Length!=5 || fields[0]!=nonce || !Index(fields[1],out int tick) || tick is <0 or >99999999)return false;
        var entries=new HashSet<string>(StringComparer.Ordinal);
        foreach(string field in fields.Skip(2))
        {
            if(field=="-1")continue;
            if(!Index(field,out int n)||n<0||n>=keys.Length||keys[n].Prefix!="P"||!entries.Add(keys[n].Text))return false;
        }
        dismissed=tick;
        captions=entries.ToArray();
        return true;
        static bool Index(string token,out int result)=>int.TryParse(token,System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,out result);
    }

    // The catalog may hold many language tables in one file. Publish only
    // indices found in this session's verified table. No player input, names,
    // save data or arbitrary script strings can become a request this way.
    internal static string Script(string root,string nonce)=>$$"""
        global.fkrLabelAsking = false;
        global.fkrLabelClose = false;
        global.fkrLabelDismissed = 0;
        global.fkrLabelIndices = ':-1:-1:-1';
        global.fkrLabelNotify = function() {
            var notice = new Array();
            notice.add('{{nonce}}:'+global.fkrLabelDismissed+global.fkrLabelIndices);
            notice.save('{{root}}labelnotice.txt');
        };
        global.fkrLabelLast = '';
        global.fkrLabelUpdate = function() {
            try {
                var close = kag.strYNClose;
                var cancel = kag.strYNCancel;
                if (close === void || cancel === void) return;
                var title = void;
                try { title = kag.strYNStart; } catch(e) {}
                var fingerprint = close+'|'+cancel+'|'+title;
                if (fingerprint === global.fkrLabelLast) return;
                var labels = new Array();
                labels.load('{{root}}labelkeys.txt');
                if (labels.count < 2 || labels.count > 258 || labels[0] !== '{{nonce}}') return;
                var a = -1, b = -1, c = -1;
                for (var i = 1; i < labels.count; i++) {
                    if (labels[i] === 'P'+close) a = i-1;
                    else if (labels[i] === 'P'+cancel) b = i-1;
                    else if (title !== void && labels[i] === 'P'+title) c = i-1;
                }
                global.fkrLabelIndices = ':'+a+':'+b+':'+c;
                global.fkrLabelNotify();
                global.fkrLabelLast = fingerprint;
            } catch(e) {}
        };
        global.fkrLabelAnswered = function(answer) {
            var closingQuestion = global.fkrLabelClose;
            global.fkrLabelClose = false;
            if (closingQuestion && (answer === false || answer === 0)) {
                global.fkrLabelDismissed = (global.fkrLabelDismissed % 99999999)+1;
                global.fkrLabelNotify();
            }
        };
        global.fkrLabelRead = function(prefix, original, second = void) {
            try {
                var state = new Array();
                state.load('{{root}}state.txt');
                if (!state.count || state[0] !== '{{nonce}}') return void;
                var rows = new Array();
                rows.load('{{root}}captions.txt');
                if (rows.count < 3 || rows.count > 514 || rows[0] !== '{{nonce}}') return void;
                var firstText = '', secondText = '';
                for (var i = 1; i+1 < rows.count; i+=2) {
                    if (rows[i+1].length > 64) continue;
                    if (rows[i] === prefix+original) firstText = rows[i+1];
                    if (second !== void && rows[i] === prefix+second) secondText = rows[i+1];
                }
                if (firstText === '') return void;
                if (second === void) return firstText;
                if (secondText === '' || firstText === secondText) return void;
                var pair = new Array();
                pair.add(firstText);
                pair.add(secondText);
                return pair;
            } catch(e) { return void; }
        };
        global.fkrLabel = function(original) {
            var display = global.fkrLabelRead('N', original);
            return display === void ? original : display;
        };
        global.fkrLabelDialog = function(message) {
            try {
                if (message !== kag.strYNClose && message !== kag.strYNStart) return void;
                global.fkrLabelUpdate();
                var cancel = kag.strYNCancel;
                if (typeof cancel != 'String' && typeof cancel != 'string') return void;
                return global.fkrLabelRead('P', message, cancel);
            } catch(e) { return void; }
        };
        """;
}
