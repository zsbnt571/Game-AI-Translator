using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// A directly loaded KAG plug-in can build a command bar from ButtonLayer
// instances. Its native label is distinct from the KAG menu and story text.
// Use the original constructor, click handler and caption property. Bind
// only the draw pass of an identified text button, never an image or action.
internal static class KiriCommandBar
{
    internal const string Caption="kag-command-caption", Attach="kag-command-bind", Layer="kag-command-paint";
    const RegexOptions Opt=RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    static readonly Regex Guard=new("""^(?:@|\[)if\s+exp\s*=\s*"typeof\s*\(\s*global\.(?<owner>\w+)\s*\)\s*={2,3}\s*'undefined'"\]?$""",Opt);
    static readonly Regex Declaration=new(@"^class\s+(?<id>[\p{L}_]\w*)\s+extends\s+(?<base>ButtonLayer|KAGPlugin)\s*\{?$",Opt);
    static readonly Regex Register=new(@"^kag\.addPlugin\(\s*global\.(?<owner>\w+)\s*=\s*new\s+(?<id>\w+)\s*\(\s*kag\s*\)\s*\)\s*;$",Opt);
    static readonly Regex Parent=new(@"^\w+\s*\(\s*kag\.(?<side>fore|back)\.base\s*,\s*\w+\s*\)\s*;$",Opt);
    static readonly Regex Method=new(@"^function\s+(?<fn>\w+)\s*\(\s*(?<parent>\w+)\s*,\s*(?<list>\w+)\s*\)\s*\{?$",Opt);
    static readonly Regex Add=new(@"^(?<list>\w+)\.add\(\s*(?<obj>[\p{L}_]\w*)\s*=\s*new\s+(?<id>\w+)\s*\(\s*kag\s*,\s*(?<parent>\w+)\s*,\s*(?<event>\w+)\s*\)\s*\)\s*;$",Opt);
    static readonly Regex Define=new(@"^function\s+(?<name>\w+)\s*(?:\(\s*\))?\s*\{?$",Opt);
    static readonly Regex Number=new(@"^(?<obj>\w+)\.(?<key>width|height|color|font\.height|captionColor)\s*=\s*(?:[0-9]{1,5}|0x[0-9a-fA-F]{1,8})\s*;$",Opt);
    static readonly Regex Literal=new("""^(?<obj>\w+)\.caption\s*=\s*(?:"(?<value>[^"\\\r\n]{1,48})"|'(?<value>[^'\\\r\n]{1,48})')\s*;$""",Opt);

    // The plug-in inherits an implementation supplied by the game's KAG
    // distribution. Check its measurement and paint calls before relying
    // on an internal field. Ambiguous load paths have no binding.
    internal static bool Compatible(string data, HashSet<string> folders)
    {
        try
        {
            if (Regular(Path.Combine(data,"ButtonLayer.tjs"))) return false;
            var paths=folders.Where(Folder).Select(dir=>Path.Combine(dir,"ButtonLayer.tjs"))
                .Where(Regular).Take(2).ToArray();
            if(paths.Length!=1)return false;
            using var input=File.OpenRead(paths[0]);
            if(input.Length>262144)return false;
            var code=Decode(Bytes(input,input.Length),out _,true);
            return StandardPaint(code);
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }

    internal static bool StandardPaint(string code)
    {
        if(code.Length>262144)return false;
        var rows=new List<(int At,string Text)>();
        int comments=0;
        foreach(var raw in code.Split('\n'))
        {
            if(raw.Length>2048)return false;
            var line=KiriDialogText.Statement(raw,ref comments);
            if(comments<0)return false;
            if(line.Length>0)rows.Add((0,line));
        }
        if(comments!=0||!KiriNameWindow.TryScopes(rows,out var levels))return false;
        var lines=rows.Select(s=>s.Text).ToArray();
        int type=Array.IndexOf(lines,"class ButtonLayer extends KAGLayer");
        int draw=Array.IndexOf(lines,"function drawState(s)");
        if(type<0||levels[type]!=0||draw<type+2||levels[draw]!=1||
           lines[type+1]!="{"||draw+1>=lines.Length||lines[draw+1]!="{"||
           Array.IndexOf(levels,0,type+2)<draw||lines.Count(s=>s.StartsWith("function drawState",StringComparison.Ordinal))!=1)
            return false;
        int end=Array.IndexOf(levels,1,draw+2)-1;
        if(end<=draw+2||end-draw>180||lines[end]!="}")return false;
        var fields=lines[type..draw];
        var paint=lines[(draw+1)..end];
        return fields.Contains("var Butt_caption = '';") && fields.Contains("var Butt_imageLoaded = false;") &&
            paint.Contains("if(Butt_imageLoaded)") && paint.Contains("tw = font.getTextWidth(Butt_caption);") &&
            paint.Contains("th = font.getTextHeight(Butt_caption);") &&
            paint.Count(s=>s.Contains("Butt_caption",StringComparison.Ordinal))==4 &&
            paint.Select((s,i)=>i>0&&paint[i-1].StartsWith("drawText(",StringComparison.Ordinal)&&
                s.StartsWith("Butt_caption, Butt_captionColor,",StringComparison.Ordinal)).Count(x=>x)==2;
    }

    internal static Line[] Scan(string body)
    {
        if(body.Length>1048576 || !body.Contains("ButtonLayer",StringComparison.Ordinal) ||
           !body.Contains(".caption",StringComparison.Ordinal) || body.Contains("fkr",StringComparison.OrdinalIgnoreCase))
            return [];
        var code=new List<(int At,string Text)>();
        int pos=0,comments=0;
        string? guard=null;
        bool inside=false,complete=false,closed=false;
        foreach(string raw in body.Split('\n'))
        {
            var line=raw.Trim();
            int at=pos+raw.Length-raw.TrimStart().Length;
            pos+=raw.Length+1;
            if(raw.Length>2048 || code.Count>12000)return [];
            if(inside)
            {
                if(line is "@endscript" or "[endscript]")
                {
                    if(comments!=0)return [];
                    inside=false;
                    complete=true;
                    continue;
                }
                var text=KiriDialogText.Statement(raw,ref comments);
                if(comments<0)return [];
                if(text.Length!=0)code.Add((at,text));
                continue;
            }
            if(line.Length==0||line[0]==';')continue;
            if(line is "@iscript" or "[iscript]")
            {
                if(complete)return [];
                inside=true;
            }
            else if(!complete)
            {
                var token=Guard.Match(line);
                if(guard!=null||!token.Success||line.StartsWith('[')!=line.EndsWith(']'))return [];
                guard=token.Groups["owner"].Value;
            }
            else if(guard!=null&&!closed)
            {
                if(line is not ("@endif" or "[endif]"))return [];
                closed=true;
            }
        }
        if(!complete||inside||guard!=null&&!closed||!KiriNameWindow.TryScopes(code,out var depth))return [];

        // Require an unambiguous registered owner, a derived button class
        // with no existing draw override, and one factory for both pages.
        string Text(int index)=>code[index].Text;
        int[] all=Enumerable.Range(0,code.Count).ToArray();
        var types=all.Where(i=>depth[i]==0&&Text(i).StartsWith("class ",StringComparison.Ordinal)).ToArray();
        if(types.Length!=2)return [];
        int begin=types[0],plugin=types[1];
        var button=Declaration.Match(Text(begin));
        var owner=Declaration.Match(Text(plugin));
        if(button.Groups["base"].Value!="ButtonLayer"||owner.Groups["base"].Value!="KAGPlugin")return [];
        int brace=plugin-1;
        if(brace<=begin||depth[brace]!=1||Text(brace)!="}")return [];
        var buttonClass=code.GetRange(begin,plugin-begin);
        if(buttonClass.Count(s=>s.Text.StartsWith("super.ButtonLayer(",StringComparison.Ordinal))!=1||
           buttonClass.Any(s=>s.Text.Contains("drawState",StringComparison.Ordinal)||
                              s.Text.Contains("caption",StringComparison.OrdinalIgnoreCase)))return [];
        int ready=Array.IndexOf(depth,0,plugin+2);
        if(ready<=plugin+2||ready>=code.Count||Text(ready-1)!="}")return [];
        var installed=Register.Match(Text(ready));
        if(!installed.Success||installed.Groups["id"].Value!=owner.Groups["id"].Value||
            (guard!=null&&installed.Groups["owner"].Value!=guard)||
            code.Count(s=>Register.IsMatch(s.Text))!=1)return [];
        var both=all.Where(i=>i>plugin&&i<ready&&depth[i]==2&&Parent.IsMatch(Text(i))).ToArray();
        if(both.Length!=2||both[0]+1!=both[1]||Parent.Match(Text(both[0])).Groups["side"].Value==
           Parent.Match(Text(both[1])).Groups["side"].Value)return [];
        var command=Text(both[0]).Split('(')[0].TrimEnd();
        if(command!=Text(both[1]).Split('(')[0].TrimEnd())return [];
        var methods=all.Where(i=>i>both[1]&&i<ready&&depth[i]==1&&Method.Match(Text(i)).Groups["fn"].Value==command).ToArray();
        if(methods.Length!=1)return [];
        int fn=methods[0];
        var factory=Method.Match(Text(fn));
        int end=Array.IndexOf(depth,1,fn+2)-1;
        if(end<=fn+3||end>=ready||Text(end)!="}")return [];
        var handlers=all.Where(i=>i>plugin&&i<ready&&depth[i]==1).Select(i=>Define.Match(Text(i)).Groups["name"].Value)
            .Where(s=>s!="").ToHashSet(StringComparer.Ordinal);
        var result=new List<Line>();
        int bindings=0;
        for(int index=fn+1;index<end;index++)
        {
            var add=Add.Match(Text(index));
            if(!add.Success||depth[index]!=2||add.Groups["id"].Value!=button.Groups["id"].Value||
               add.Groups["parent"].Value!=factory.Groups["parent"].Value||
               add.Groups["list"].Value!=factory.Groups["list"].Value||!handlers.Contains(add.Groups["event"].Value))continue;
            var variable=add.Groups["obj"].Value;
            var sizes=new HashSet<string>(StringComparer.Ordinal);
            int stop=index+1;
            for(;stop<end&&stop-index<=6&&depth[stop]==2;stop++)
            {
                var field=Number.Match(Text(stop));
                if(!field.Success||field.Groups["obj"].Value!=variable||!sizes.Add(field.Groups["key"].Value))break;
            }
            if(stop>=end||depth[stop]!=2||!sizes.Contains("width")||!sizes.Contains("height"))continue;
            var caption=Literal.Match(Text(stop));
            var value=caption.Groups["value"];
            if(!caption.Success||caption.Groups["obj"].Value!=variable||!value.Value.Any(char.IsLetter)||
               !KiriDialogText.Valid(value.Value))continue;
            if(++bindings>32)return [];
            result.Add(new KiriDisplayLabels.Source(code[stop].At+value.Index,value.Value,Caption));
            result.Add(new KiriDisplayLabels.Site(code[stop].At,Text(stop),Attach));
        }
        if(bindings==0)return [];
        result.Add(new KiriDisplayLabels.Site(code[brace].At,"}",Layer));
        return result.OrderBy(r=>r.Position).ToArray();
    }

    internal static string Bind(string statement)
    {
        var match=Literal.Match(statement);
        if(!match.Success)throw new InvalidDataException();
        return statement+" try { global.fkrButtonWatch("+match.Groups["obj"].Value+"); } catch(e) {}";
    }

    // Keep the saved value intact. The base class measures and paints the
    // same text. All other evaluations continue to see the original value.
    internal const string Paint="""
        var fkrButtonSource = '';
        var fkrButtonDisplay = '';
        function drawState(s)
        {
            if (fkrButtonDisplay === '' || typeof Butt_caption == 'undefined' ||
                Butt_caption !== fkrButtonSource || Butt_imageLoaded) {
                super.drawState(s);
                return;
            }
            var old = Butt_caption;
            try {
                if (font.getTextWidth(fkrButtonDisplay) + 4 <= width &&
                    font.getTextHeight(fkrButtonDisplay) <= height) Butt_caption = fkrButtonDisplay;
            } catch(e) {}
            try { super.drawState(s); } catch(e) { Butt_caption = old; throw e; }
            Butt_caption = old;
        }
        """;

    internal static string Script(string root,string nonce)=>$$"""
        if (typeof global.fkrButtonRows == 'undefined') {
            global.fkrButtonRows = new Array();
            global.fkrButtonSet = function(item, value) {
                try {
                    if (item.fkrButtonDisplay !== value) {
                        item.fkrButtonDisplay = value;
                        item.update();
                    }
                } catch(e) {}
            };
            global.fkrButtonTick = function() {
                var items = global.fkrButtonRows;
                if (!items.count) return;
                var list = new Array(), active = false;
                try {
                    var state = new Array();
                    state.load('{{root}}state.txt');
                    if (state.count && state[0] === '{{nonce}}') {
                        list.load('{{root}}captions.txt');
                        active = list.count >= 3 && list.count <= 514 && list[0] === '{{nonce}}';
                    }
                } catch(e) {}
                for (var i = items.count - 1; i >= 0; --i) try {
                    var item = items[i];
                    var text = '';
                    if (active && item.fkrButtonSource === item.caption) {
                        for (var j = 1; j + 1 < list.count; j += 2) if (list[j] === 'B'+item.fkrButtonSource) {
                            if (list[j+1].length <= 48) text = list[j+1];
                            break;
                        }
                    }
                    global.fkrButtonSet(item,text);
                } catch(e) { items.erase(i); }
            };
            global.fkrButtonWatch = function(item) {
                var items = global.fkrButtonRows;
                if (items.count >= 128 || item.Butt_imageLoaded || item.caption === '') return;
                item.fkrButtonSource = item.caption;
                items.add(item);
                if (items.count == 1) {
                    global.fkrButtonClock = new Timer(global.fkrButtonTick,'');
                    global.fkrButtonClock.interval = 600;
                    global.fkrButtonClock.enabled = true;
                }
            };
        }
        """;
}
