using System.Text;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// MenuItem captions in KAG3 are native controls, independent from .ks lines.
// Keep the language pack opt-in and limit the data channel to display labels.
internal static class KiriSystemMenu
{
    private const string MainMenu="システム";
    private const string MessageMenu="文字表示";
    private const string ScreenMenu="画面";
    private const string HelpMenu="ヘルプ";
    private const string SpeedMenu="表示速度";
    private const string WaitMenu="自動的に読み進むウェイト";
    private const string ReadMenu="一度読んだところは";

    private static readonly Dictionary<string,string> Defaults=new(StringComparer.Ordinal)
    {
        [MainMenu]="系统",["次の選択肢/未読まで進む"]="跳到下个选项或未读处",["メッセージを消す"]="隐藏对话框",["メッセージ履歴の表示"]="查看历史对话",
        ["自動的に読み進む"]="自动播放",[WaitMenu]="自动播放间隔",
        ["短い"]="短",["やや短い"]="较短",["普通"]="普通",["やや長い"]="较长",["長い"]="长",
        ["前に戻る"]="返回上一步",["最初に戻る"]="返回标题",["終了"]="退出",
        [MessageMenu]="文字显示",[SpeedMenu]="显示速度",["ノーウェイト"]="立即显示",
        ["高速"]="快速",["遅い"]="慢速",["ページ末まで一気に"]="立即显示整页",
        [ReadMenu]="已读内容",["変えない"]="保持不变",["アンチエイリアス"]="抗锯齿",
        ["フォント"]="字体",["栞"]="存档管理",["栞をたどる"]="读档",["栞をはさむ"]="存档",
        [ScreenMenu]="画面",["ウィンドウ表示"]="窗口模式",["フルスクリーン"]="全屏",
        [HelpMenu]="帮助",["目次"]="目录",["このソフトについて"]="关于本游戏"
    };

    private static readonly Dictionary<string,string> English=new(StringComparer.Ordinal)
    {
        ["System"]="系统",["Text"]="文字显示",["Screen"]="画面",["Help"]="帮助",
        ["Show History"]="查看历史对话",["Next Choice/Next Unread"]="跳到下个选项或未读处",
        ["Proceed Automatically"]="自动播放",["Return to Previous"]="返回上一步",
        ["Return to Title"]="返回标题",["Quit"]="退出",["Hide Message"]="隐藏对话框",
        ["Display Speed"]="显示速度",["Windowed"]="窗口模式",["Full Screen"]="全屏",
        ["Font"]="字体",["Anti-aliasing"]="抗锯齿",["Full Screen Mode"]="全屏模式"
    };

    // Both labels belong to a single native yes/no question. Either
    // publish the complete matching pair or leave both original. The
    // dialog is never populated from an arbitrary API translation.
    internal const string Positive="はい", Negative="いいえ", Accept="是", Decline="否";
    private static readonly Dictionary<string,string> Confirm=new(StringComparer.Ordinal)
    {
        [Positive]=Accept,[Negative]=Decline
    };

    private static bool Safe(string? s)=>s is {Length:>0 and <=64} && s==s.Trim() &&
        !s.Any(c=>char.IsControl(c)||c is '&' or '[' or ']' or '\u2028' or '\u2029');
    internal static Dictionary<string,string> Select(ApiSettings profile,TranslationWorkspaceStore.Document doc,IReadOnlySet<string> skipped)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        var packs=profile.LibraryPacks??TranslationLibrary.Resolve(profile);
        foreach(var table in new[]{Defaults,English})
        {
            string id=table==English?"menu-labels-en-zh":"menu-labels-ja-zh";
            if(!packs.Any(p=>p.Id==id&&p.Scope=="label"&&TranslationLibrary.Compatible(p,profile)))continue;
            Add(table);
            if(table==Defaults && Confirm.Keys.All(key=>!skipped.Contains(key)&&
                !doc.Requests.ContainsKey(key)&&!doc.Manual.ContainsKey(key)&&!doc.Terms.ContainsKey(key)))
                Add(Confirm);
        }
        return result;

        void Add(Dictionary<string,string> table)
        {
            foreach(var (key,label) in table)
            {
                if(skipped.Contains(key)||doc.Requests.ContainsKey(key))continue;
                string value=doc.Manual.GetValueOrDefault(key)??doc.Terms.GetValueOrDefault(key)??label;
                if(Safe(value)&&value!=key)result.Add(key,value);
            }
        }
    }
    // A Japanese ANSI menu cannot represent many Simplified Chinese glyphs.
    // Only substitute a verified stock caption, never transliterate user text.
    // Body text, the KAG dialog layer and the stored dictionaries stay Unicode.
    private static readonly Dictionary<string,string> JapaneseAnsi=new(StringComparer.Ordinal)
    {
        ["系统"]="系統",["跳到下个选项或未读处"]="跳至選項或未讀處",["隐藏对话框"]="隱藏對話框",
        ["查看历史对话"]="回看對話",["自动播放"]="自動播放",["自动播放间隔"]="自動播放間隔",
        ["较短"]="較短",["较长"]="較長",["长"]="長",["返回上一步"]="返回前頁",
        ["返回标题"]="返回標題",["文字显示"]="文字顯示",["显示速度"]="顯示速度",
        ["立即显示"]="立即顯示",["立即显示整页"]="立即顯示整頁",["已读内容"]="已讀内容",
        ["保持不变"]="保持不變",["抗锯齿"]="反鋸齒",["读档"]="讀取",
        ["帮助"]="操作指南",["目录"]="目録",["关于本游戏"]="關於本遊戲"
    };

    private static bool Representable(Encoding encoding,string text)
    {
        try{return encoding.GetString(encoding.GetBytes(text))==text;}
        catch(ArgumentException){return false;}
    }

    internal static string Payload(JsonObject? labels,int codePage=0)
    {
        if(labels is null)return "";
        var lines=new List<string>();
        var legacy=codePage is >0 and not 65001;
        var encoding=legacy?CodePagesEncodingProvider.Instance.GetEncoding(codePage,
            EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback):null;
        foreach(var (key,standard) in Defaults.Concat(English))
        {
            if(labels[key] is not JsonValue entry || !entry.TryGetValue<string>(out var value) ||
                !Safe(value)||value==key)continue;
            if(legacy)
            {
                if(encoding is null)continue;
                if(codePage==932 && value==standard && JapaneseAnsi.TryGetValue(standard,out var compatible))
                    value=compatible;
                if(!Representable(encoding,value))continue;
            }
            lines.Add(key);lines.Add(value);
        }
        if(Confirm.All(p=>labels[p.Key] is JsonValue v&&v.TryGetValue<string>(out var value)&&value==p.Value))
            foreach(var (key,value) in Confirm){lines.Add(key);lines.Add(value);}
        return string.Join("\r\n",lines);
    }

    // The same timer handles disable while an [s] tag is waiting for input.
    // No menu text, save name, object reference or callback leaves the game.
    // Read only fixed KAG menus and keep accelerators, command IDs and actions.
    internal static string Script(string escapedRoot,string nonce,bool display=false,bool held=false)=>$$"""
        try {
            if (typeof global.fkrMenuTimer == "undefined" && kag.menu.children.count > 0) {
                global.fkrMenuOwned = new Array();
                global.fkrMenuVersion = '';
                global.fkrMenuRoot = '';
                global.fkrMenuTick = function() {
                    {{(held?"try { global.fkrHeldTick(); } catch(e) {}":"")}}
                    {{(display?"try { global.fkrLabelUpdate(); } catch(e) {}":"")}}
                    try {
                        var lines = new Array();
                        lines.load('{{escapedRoot}}menu.txt');
                        if (lines.count < 2 || lines.count > 144 || lines[0] != '{{nonce}}' ||
                            (global.fkrMenuVersion == lines[1] && global.fkrMenuRoot == kag.menu.children[0].caption)) return;
                        var owned = global.fkrMenuOwned;
                        for (var i = owned.count - 1; i >= 0; i--) try {
                            var row = owned[i];
                            if (row[0].caption == row[2]) row[0].caption = row[1];
                        } catch(e) {}
                        owned.clear();
                        if (lines.count > 3) {
                            var queue = new Array();
                            queue.add(kag.menu);
                            for (var k = 0; k < queue.count && k < 20; k++) {
                                var parent = queue[k];
                                var list = parent.children;
                                for (var j = 0; j < list.count && j < 96; j++) {
                                    var item = list[j];
                                    var original = item.caption;
                                    var pos = original.indexOf('(&');
                                    if (pos <= 0 || original.substr(pos+3,1) != ')') continue;
                                    var suffix = original.substr(pos);
                                    if (suffix.length != 4 && suffix.substr(4) != ' ...') continue;
                                    var key = original.substr(0,pos);
                                    if (key === '{{Positive}}' || key === '{{Negative}}') continue;
                                    if (key == '{{MainMenu}}' || key == '{{MessageMenu}}' || key == '{{ScreenMenu}}' ||
                                        key == '{{HelpMenu}}' || key == '{{SpeedMenu}}' || key == '{{WaitMenu}}' ||
                                        key == '{{ReadMenu}}' || key == 'System' || key == 'Text' ||
                                        key == 'Screen' || key == 'Display Speed' || key == 'Help') queue.add(item);
                                    for (var n = 2; n+1 < lines.count; n += 2) {
                                        if (lines[n] != key || lines[n+1].length > 64 ||
                                            lines[n+1].indexOf('&') >= 0) continue;
                                        var display = lines[n+1] + suffix;
                                        item.caption = display;
                                        owned.add([item,original,display]);
                                        break;
                                    }
                                }
                            }
                        }
                        global.fkrMenuRoot = kag.menu.children[0].caption;
                        global.fkrMenuVersion = lines[1];
                    } catch(e) {}
                };
                global.fkrMenuTimer = new Timer(global.fkrMenuTick,'');
                global.fkrMenuTimer.interval = 800;
                global.fkrMenuTimer.enabled = true;
            }
        } catch(e) {}
        """;
}
