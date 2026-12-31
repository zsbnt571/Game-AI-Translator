using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Only fixed presentation literals from the public KAG3 yes/no dialog.
// A custom implementation, protected file, alternate mount or dynamic
// question must continue to use the game's own unmodified path.
internal sealed class KiriNativeQuestions
{
    private const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    private const string Literal="""(?:"(?<text>[^"\\\r\n]+)"|'(?<text>[^'\\\r\n]+)')""";
    private static readonly Regex Direct=new(
        @"^(?:super\.onCloseQuery\(\s*askYesNo\(\s*"+Literal+@"\s*\)\s*\)|(?:var\s+)?[a-zA-Z_][a-zA-Z0-9_]*\s*=\s*askYesNo\(\s*"+Literal+@"\s*\))\s*;$",Options);
    private static readonly Regex Standard=new(
        """^function\s+askYesNo\s*\(\s*message\s*,\s*caption\s*=\s*("[^"\\\r\n]*"|'[^'\\\r\n]*')\s*\)\s*\{\s*var\s+win\s*=\s*new\s+YesNoDialogWindow\s*\(\s*message\s*,\s*caption\s*\)\s*;\s*win\.showModal\s*\(\s*\)\s*;\s*var\s+res\s*=\s*win\.result\s*;\s*invalidate\s+win\s*;\s*return\s+res\s*;\s*\}\z""",Options|RegexOptions.Multiline);
    private static readonly Regex LazyLoad=new(
        """^property\s+askYesNo\s*\{\s*getter\s*\(\s*\)\s*\{\s*KAGLoadScript\s*\(\s*["']YesNoDialog\.tjs["']\s*\)\s*;\s*return\s+global\.askYesNo\s*;\s*\}\s*\}$""",Options|RegexOptions.Multiline);
    private readonly Dictionary<string,string> scripts=new(StringComparer.OrdinalIgnoreCase);
    private bool invalid;
    private static readonly string[] Files=["system/Initialize.tjs","system/MainWindow.tjs","system/YesNoDialog.tjs"];
    internal static bool Member(string name)=>Files.Contains(name,StringComparer.OrdinalIgnoreCase);
    internal bool Accept(string name,long size,bool plain)
    {
        if(invalid||!Member(name))return false;
        if(!plain||size is <=0 or >1048576||scripts.ContainsKey(name)){invalid=true;return false;}
        return true;
    }
    internal void Inspect(string name,byte[] raw)
    {
        if(invalid||!Member(name))return;
        try
        {
            string text=Decode(raw,out _,true);
            if(text.Contains("fkrNative",StringComparison.Ordinal)||!scripts.TryAdd(name,text))invalid=true;
        }
        catch(Exception e)when(Recoverable(e)){invalid=true;}
    }
    internal static string[] Read(string root,string exe)=>ReadLive(root,exe,out _);
    internal static string[] ReadLive(string root,string exe,out bool captions)
    {
        captions=false;
        // This optional inspection never contributes system code to the
        // script catalog and never changes any TJS file or signature.
        try
        {
            if(KiriScenario.Signed(root)||Directory.Exists(Path.Combine(root,"data"))||
                Directory.EnumerateFileSystemEntries(root,"*.xp3").Any(p=>
                    !Path.GetFileName(p).Equals("data.xp3",StringComparison.OrdinalIgnoreCase)))return [];
            string file=Path.Combine(root,"data.xp3");
            long origin=0;
            if(!Regular(file))
            {
                origin=KiriArchive.AttachedOffset(exe);
                if(origin<=0)return [];
                file=exe;
            }
            var native=new KiriNativeQuestions();
            var scan=new ScenarioCatalog(CancellationToken.None,default,"");
            KiriArchive.Read(file,scan,(_,_)=>throw new InvalidDataException(),origin,presentation:native);
            if(scan.Incomplete)return [];
            var prompts=native.Prompts();
            if(prompts.Length>0)captions=StandardCaptions(native.scripts[Files[2]]);
            return prompts;
        }
        catch(Exception e)when(Recoverable(e)){return [];}
    }
    private static IEnumerable<string> Statements(string code)
    {
        int depth=0;
        foreach(string line in code.Split('\n'))
        {
            string row=KiriDialogText.Statement(line,ref depth);
            if(depth<0)yield break;
            if(row.Length!=0)yield return row;
        }
    }
    // Only the stock KAG3 pair of mutable ButtonLayers is eligible.
    // Custom button logic may compare captions while processing input.
    internal static bool StandardCaptions(string dialog)
    {
        var lines=Statements(dialog).ToArray();
        string[] required=[
            "class YesNoDialogWindow extends Window",
            "function YesNoDialogWindow(message, cap)",
            "caption = cap;",
            "add(yesButton = new ButtonLayer(this, primaryLayer));",
            "yesButton.caption = \"はい\";",
            "add(noButton = new ButtonLayer(this, primaryLayer));",
            "noButton.caption = \"いいえ\";"
        ];
        int cursor=-1;
        foreach(string row in required)
        {
            int index=Array.IndexOf(lines,row);
            if(index<=cursor||index!=Array.LastIndexOf(lines,row))return false;
            cursor=index;
        }
        var body=string.Join('\n',lines);
        return Regex.Count(body,@"\bcaption\b",Options)==5&&
            Regex.Count(body,@"\bclass\b",Options)==1&&Standard.IsMatch(body);
    }

    internal string[] Prompts()
    {
        if(invalid||scripts.Count!=Files.Length)return [];
        string initializer=string.Join('\n',Statements(scripts[Files[0]]));
        string dialog=string.Join('\n',Statements(scripts[Files[2]]));
        if(LazyLoad.Count(initializer)!=1||!Standard.IsMatch(dialog)||
            initializer.Split("askYesNo",StringSplitOptions.None).Length!=3||
            dialog.Split("askYesNo",StringSplitOptions.None).Length!=2)return [];
        List<string> result=[];
        foreach(string row in Statements(scripts[Files[1]]))
        {
            if(!row.Contains("askYesNo",StringComparison.Ordinal))continue;
            if(row.StartsWith("function askYesNo",StringComparison.Ordinal)||
               row.StartsWith("property askYesNo",StringComparison.Ordinal)||
               row.Contains("global.askYesNo",StringComparison.Ordinal))return [];
            var match=Direct.Match(row);
            if(!match.Success)continue;
            string text=match.Groups["text"].Value;
            if(KiriDialogText.Valid(text)&&RpgTextCatalog.IsText(text)&&!result.Contains(text))result.Add(text);
            if(result.Count>8)return [];
        }
        return result.ToArray();
    }

    // Install after the engine has registered its lazy getter. Invoke the
    // original once, preserving the default caption, result and all actions.
    // Keep original/translated strings in data files, never in executable code.
    // Rebind the original modal function for this call only. No global
    // replacement of Window, ButtonLayer or YesNoDialogWindow. Neither
    // the result nor any event handler is modified. The standard dialog
    // remains responsible for lifetime, keyboard focus and user choice.
    private const string LocalButtons=$$"""
                class FkrNativeLabels extends YesNoDialogWindow {
                    function FkrNativeLabels(msg, cap) {
                        super.YesNoDialogWindow(msg, cap);
                        try {
                            if (yesButton.caption === "{{KiriSystemMenu.Positive}}" && noButton.caption === "{{KiriSystemMenu.Negative}}" &&
                                yesButton.visible && noButton.visible) {
                                yesButton.caption = "{{KiriSystemMenu.Accept}}";
                                noButton.caption = "{{KiriSystemMenu.Decline}}";
                            }
                        } catch(e) {
                            try { if (yesButton.caption === "{{KiriSystemMenu.Accept}}") yesButton.caption = "{{KiriSystemMenu.Positive}}"; } catch(ignore) {}
                            try { if (noButton.caption === "{{KiriSystemMenu.Decline}}") noButton.caption = "{{KiriSystemMenu.Negative}}"; } catch(ignore) {}
                        }
                    }
                }
        """;

    private static string BindButtons(string root,string nonce)=>$$"""
                        if (caption === void && value !== message) try {
                            var labels = new Array();
                            labels.load('{{root}}menu.txt');
                            var last = labels.count;
                            if (last >= 6 && last <= 144 && labels[0] === '{{nonce}}' &&
                                labels[last-4] === '{{KiriSystemMenu.Positive}}' && labels[last-3] === '{{KiriSystemMenu.Accept}}' &&
                                labels[last-2] === '{{KiriSystemMenu.Negative}}' && labels[last-1] === '{{KiriSystemMenu.Decline}}') {
                                var scope = new Dictionary();
                                scope.YesNoDialogWindow = FkrNativeLabels;
                                ask = global.fkrNativeAsk incontextof scope;
                            }
                        } catch(e) {}
        """;

    internal static string Script(string escapedRoot,string nonce,bool buttons=false)=>$$"""
        try {
            if (typeof global.fkrNativeAsk == "undefined" && typeof global.askYesNo != "undefined") {
                global.fkrNativeAsk = global.askYesNo;
                {{(buttons?LocalButtons:"")}}
                global.askYesNo = function(message, caption) {
                    var value = message;
                    try {
                        var names = new Array();
                        names.load('{{escapedRoot}}prompts.txt');
                        if (names.count > 1 && names.count <= 10 && names[0] == '{{nonce}}') {
                            for (var i = 1; i < names.count; i++) {
                                if (names[i] === message) {
                                    value = global.fkrQuestion(i-1, message);
                                    break;
                                }
                            }
                        }
                    } catch(e) {}
                    var ask = global.fkrNativeAsk;
                    {{(buttons?BindButtons(escapedRoot,nonce):"")}}
                    if (caption === void) return ask(value);
                    return ask(value,caption);
                };
            }
        } catch(e) {}
        """;
}
