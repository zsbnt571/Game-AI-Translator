using System.Globalization;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// The standard KAG page wait is still owned by the game. A request beginning
// with ! may supply an inert source/translation pair. A ~ read is a refresh
// of the SAME page. It must never be used as evidence that the story advanced.
internal static class KiriHeldPage
{
    internal const int Limit=192;
    private static readonly (char Open,char Close)[] Quotes=[('「','」'),('『','』'),('“','”'),('‘','’')];

    // Single literal and one terminal tag, optionally inside paired quotation
    // macros. The tag name is not evidence of a page wait. The runtime checks
    // the conductor and the actual foreground MessageLayer before every change.
    internal static int Frame(string script,Line row)
    {
        if(row.Kind!="kag-text"||!Plain(row.Text))return 0;
        int start=row.Position,end=start+row.Text.Length;
        if(start<0||end>script.Length||!script.AsSpan(start,row.Text.Length).SequenceEqual(row.Text))return 0;
        int frame=1;
        if(start>0&&script[start-1]!='\n')
        {
            if(start<3||script[start-3]!='['||script[start-1]!=']'||(start>3&&script[start-4]!='\n')||
                end+3>script.Length||script[end]!='['||script[end+2]!=']')return 0;
            int pair=Array.IndexOf(Quotes,(script[start-2],script[end+1]));
            if(pair<0)return 0;
            frame=pair+2;
            end+=3;
        }
        if(end>=script.Length||script[end]!='[')return 0;
        int stop=end+1;
        while(stop<script.Length&&stop-end<=32&&script[stop]!=']')
        {
            char ch=script[stop++];
            if(!char.IsLetterOrDigit(ch)&&char.GetUnicodeCategory(ch)!=UnicodeCategory.OtherSymbol&&ch!='_')return 0;
        }
        if(stop==end+1||stop>=script.Length||script[stop]!=']')return 0;
        var tag=script.AsSpan(end+1,stop-end-1);
        if(tag.Equals("l",StringComparison.OrdinalIgnoreCase)||tag.Equals("r",StringComparison.OrdinalIgnoreCase)||
            tag.Equals("s",StringComparison.OrdinalIgnoreCase)||tag.Equals("ruby",StringComparison.OrdinalIgnoreCase))return 0;
        int next=stop+1;
        if(script.AsSpan(next).StartsWith("[cm]",StringComparison.OrdinalIgnoreCase)&&tag.Equals("p",StringComparison.OrdinalIgnoreCase))next+=4;
        if(next<script.Length&&script[next]!='\r'&&script[next]!='\n')return 0;
        return frame;
    }

    internal static bool Plain(string? text)=>text is {Length:>0 and <=Limit}&&
        KiriLiveConnection.SafeText(text)&&!text.Any(c=>char.IsSurrogate(c)||c is '{' or '}' or '\\' or '\u200b' or '\u200d'||
            char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format);

    internal static int Read(string key,int count,out bool refresh)
    {
        refresh=key.StartsWith('~');
        return KiriLiveConnection.RequestId(refresh||key.StartsWith('!')?key[1..]:key,count);
    }

    internal static string Answer(string key,string source,string text,string nonce)
    {
        int face=text.Length==0?0:KiriScenario.CaptionFace(text);
        var reply=key+"\r\n"+face.ToString(CultureInfo.InvariantCulture)+"\r\n"+text;
        return (key.StartsWith('!')||key.StartsWith('~'))&&Plain(source)&&Plain(text)
            ?reply+"\r\n"+nonce+"\r\n"+source:reply;
    }

    // Called only by the game's own event loop. No scenario commands, timers
    // for advancing the story, history writes or synthetic clicks.
    internal static string Script(string root,string nonce)=>$$"""
        try {
            if (typeof global.fkrHeldStart == "undefined" && typeof global.fkrHeldTick == "undefined" &&
                typeof global.fkrHeldEnd == "undefined" && typeof global.fkrHeld == "undefined" &&
                typeof global.fkrRefreshSerial == "undefined" && kag.runHandlers instanceof "Array") {
                global.fkrHeld = void;
                global.fkrRefreshSerial = 0;
                kag.runHandlers.add(function() { global.fkrHeld = void; });
                global.fkrHeldStart = function(frame) {
                    global.fkrHeld = void;
                    try {
                        var w = kag.current;
                        if (!(w instanceof "MessageLayer") || !w.nodeVisible || w.vertical || !w.autoReturn ||
                            w.inLink != -1 || w.numLinks != 0 || w.currentRuby != "" || w.y != w.marginT ||
                            kag.currentWithBack || kag.currentPage != 0 || kag.conductor !== kag.mainConductor ||
                            w.pitch < 0 || w.fontSize < 1 || w.lineSize < 1 || w.lineSpacing < 0 ||
                            !w.glyphFixedPosition || frame < 1 || frame > 5 ||
                            typeof w.clear2 == "undefined" || typeof w.setFont == "undefined" ||
                            typeof w.processCh == "undefined" || typeof w.resetIndent == "undefined" ||
                            (frame > 1 && typeof w.setIndent == "undefined")) return;
                        var a = ["","", "「","『","“","‘"][frame], b = ["","", "」","』","”","’"][frame];
                        var indent = a == "" ? 0 : w.lineLayer.font.getTextWidth(a) + w.pitch;
                        if (w.lastDrawnCh != a || w.indentxpos != indent || w.x != w.marginL + indent) return;
                        var adv = w instanceof "MessageLayerADV";
                        if (adv && (typeof w.forEachFadeChFinish == "undefined" || typeof w.forEachFadeChFloat == "undefined")) return;
                        if (tf.fkrText != "" && tf.fkrSource == "") return;
                        var paired = tf.fkrText != "";
                        global.fkrHeld = %[
                            id:tf.fkrId, key:tf.fkrKey, layer:w, first:a, last:b, adv:adv,
                            original:tf.fkrSource, translated:tf.fkrText, sourceFace:w.fontFace,
                            shown:paired, want:tf.fkrKey != "", face:paired ? tf.fkrFont : "",
                            sealed:false, checked:false
                        ];
                    } catch(e) { global.fkrHeld = void; }
                };
                global.fkrHeldEnd = function() {
                    var p = global.fkrHeld;
                    global.fkrHeld = void;
                    if (p === void) return;
                    try {
                        var w = kag.current;
                        if (p.layer !== w || p.id != tf.fkrId || w.inLink != -1 || w.numLinks ||
                            w.currentRuby != "" || !w.nodeVisible || w.lastDrawnCh == "" || w.lineLayerPos <= 0) return;
                        p.name = kag.conductor.curStorage;
                        p.row = kag.conductor.curLine;
                        p.x = w.x; p.y = w.y; p.tail = w.lastDrawnCh; p.size = w.fontSize;
                        p.font = w.fontFace; p.wide = w.imageWidth; p.high = w.imageHeight;
                        p.sealed = true;
                        global.fkrHeld = p;
                    } catch(e) {}
                };
                global.fkrHeldTick = function() {
                    var p = global.fkrHeld;
                    if (p === void || !p.sealed) return;
                    try {
                        var w = kag.current, c = kag.conductor;
                        if (kag.historyShowing || !kag.inStable || !kag.clickWaiting || !w.nodeVisible ||
                            kag.autoMode || kag.skipMode || c !== kag.mainConductor || c.lastTagName != "p" ||
                            kag.lastClickGlyphWhich != "page" || !kag.lastClickGlyphVisible ||
                            !kag.pageBreak.visible || kag.pageBreak.parent !== w ||
                            c.waitUntil.click === void || c.waitUntil.fadeCh !== void) return;
                        if (p.adv && (w.movingCh || w.currentCh)) return;
                        if (p.layer !== w || c.curStorage != p.name || c.curLine != p.row || w.vertical ||
                            kag.currentWithBack || kag.currentPage != 0 || !w.autoReturn || w.currentRuby != "" ||
                            w.inLink != -1 || w.numLinks || w.indentxpos || w.fontSize != p.size ||
                            w.fontFace != p.font || w.imageWidth != p.wide || w.imageHeight != p.high ||
                            !w.glyphFixedPosition || !w.lineLayer || w.pitch < 0 || w.lineSpacing < 0) {
                            global.fkrHeld = void; return;
                        }
                        if (!p.checked && p.last != "") {
                            if (w.lastDrawnCh != p.last || w.y != p.y ||
                                w.x != p.x + w.pitch + w.lineLayer.font.getTextWidth(p.last)) {
                                global.fkrHeld = void; return;
                            }
                            p.tail = w.lastDrawnCh; p.x = w.x;
                        }
                        p.checked = true;
                        if (w.x != p.x || w.y != p.y || w.lastDrawnCh != p.tail) { global.fkrHeld = void; return; }
                        var state = new Array();
                        state.load('{{root}}state.txt');
                        if (state.count && state[0] != "" && state[0] != "{{nonce}}") return;
                        var on = state.count && state[0] == "{{nonce}}";
                        if (!on) p.want = false;
                        if (on && p.shown) { p.want = true; return; }
                        if (on && !p.want) {
                            global.fkrRefreshSerial = (global.fkrRefreshSerial + 1) % 100000000;
                            var request = new Array();
                            var newKey = "~" + (string p.id) + ":" + (string global.fkrRefreshSerial);
                            request.add(newKey);
                            request.save('{{root}}request.txt');
                            p.key = newKey;
                            p.want = true;
                            p.translated = "";
                            return;
                        }
                        if (on == p.shown) return;
                        if (on) {
                            var a = new Array();
                            a.load('{{root}}answer.txt');
                            if (a.count < 5 || a[0] != p.key || a[3] != "{{nonce}}" ||
                                a[4] == "" || a[2] == "" || a[4].length > {{Limit}} || a[2].length > {{Limit}} ||
                                (p.original != "" && p.original != a[4]) ||
                                a[4].indexOf("[") >= 0 || a[4].indexOf("]") >= 0 ||
                                a[2].indexOf("[") >= 0 || a[2].indexOf("]") >= 0 ||
                                (a[1]!="0" && a[1]!="1" && a[1]!="2" && a[1]!="3")) return;
                            p.original = a[4]; p.translated = a[2];
                            p.face = ["Segoe UI","Microsoft YaHei","Yu Gothic","Malgun Gothic"][+a[1]];
                        }
                        var text = on ? p.translated : p.original;
                        var before = p.shown ? p.translated : p.original;
                        var face = on ? p.face : p.sourceFace;
                        if (text == "" || before == "" || text.length > {{Limit}} || before.length > {{Limit}} ||
                            (p.last == "" && before[before.length-1] != p.tail)) return;
                        var ft = w.lineLayer.font, savedFace = ft.face;
                        var fits = false;
                        try {
                            ft.face = face;
                            var pos = w.marginL, y = w.marginT, indent = 0, last = w.relinexpos;
                            var span = p.first + text + p.last;
                            fits = last > pos && w.lineSize > 0 && w.fontSize <= w.lineSize;
                            for (var i = 0; fits && i < span.length; i++) {
                                if (pos >= last) { y += w.lineSize + w.lineSpacing; pos = w.marginL + indent; }
                                var size = ft.getTextWidth(span[i]) + w.pitch;
                                if (i==0 && p.first!="") indent = size;
                                pos += size;
                                if (size <= 0 || pos > w.imageWidth - w.marginR || y+w.lineSize > w.imageHeight-w.marginB) fits=false;
                            }
                        } catch(e) { fits=false; }
                        ft.face = savedFace;
                        if (!fits || global.fkrHeld !== p) return;
                        var paint = function(w, p, line, family) {
                            w.clear2();
                            if (p.first != "") { w.processCh(p.first); w.setIndent(); }
                            w.setFont(%[face:family]);
                            for (var j=0; j<line.length; j++) if (w.processCh(line[j])) return false;
                            w.setFont(%[face:p.font]);
                            if (p.last != "") {
                                var beyond = w.processCh(p.last);
                                w.resetIndent();
                                if (beyond) return false;
                            }
                            if (p.adv) { w.forEachFadeChFloat(); w.forEachFadeChFinish(); }
                            return w.lastDrawnCh == (p.last != "" ? p.last : line[line.length-1]);
                        };
                        var ok = false;
                        try { ok = paint(w,p,text,face); } catch(e) {}
                        if (!ok) {
                            global.fkrHeld = void;
                            w.resetIndent(); w.setFont(%[face:p.font]);
                            paint(w,p,before,p.shown ? p.face : p.sourceFace);
                            return;
                        }
                        p.shown = on; p.x = w.x; p.y = w.y; p.tail = w.lastDrawnCh;
                    } catch(e) {}
                };
            }
        } catch(e) {}
        """;
}
