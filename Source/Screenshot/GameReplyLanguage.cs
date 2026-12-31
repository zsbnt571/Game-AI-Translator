using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// A different alphabet can be legitimate in a name or a key cap. Require
// affirmative evidence of editable prose or a complete, unambiguous action.
internal static class GameReplyLanguage
{
    private static readonly Regex Action=new(
        @"\A[\s""'“”]*(?:yes|no|cancel|accept|confirm|decline|continue|quit|exit|back|retry|new game|load game|save game|start game|quick save|quick load|q\.\s*(?:save|load)|はい|いいえ|キャンセル|戻る|続ける|sí|oui|non|ja|nein|да|нет|예|아니오)[\s!！?？。""'“”]*(?::[-~]?[()]|[✓✗])?\s*\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Word=new(@"\p{L}[\p{L}\p{M}’'-]*",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static bool Han(char c)=>c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
    internal static bool CopiedProse(string source,string translated,ApiSettings settings,
        IReadOnlyDictionary<string,string>? terms,EmbeddedTextSyntax syntax)
    {
        // Called only after the common quality check found untranslated
        // content. A new punctuation mark alone cannot make a result useful.
        if(TranslationLanguagePolicy.Canonical(settings.TargetLanguage)!="zh")return false;
        if(TranslationLanguageSpans.ResidualJapanese(source,translated,settings,terms,syntax))return true;
        var src=GameTranslationLiterals.Visible(source,syntax);
        var dst=GameTranslationLiterals.Visible(translated,syntax);
        return !dst.Any(Han) && Word.IsMatch(src) &&
            Word.Matches(src).Select(m=>m.Value).SequenceEqual(Word.Matches(dst).Select(m=>m.Value),StringComparer.OrdinalIgnoreCase);
    }
    // An all-lowercase action label can be mistaken for an internal field
    // when repeated next to title-case labels. Do not recase identifiers.
    static readonly Regex LowerAction=new(
        @"\A(?:save|show|hide|load|select|set|change|use|skip|play|return|enable|disable|remove|restore|reset|open|close|display|toggle|increase|decrease)(?: [a-z]{2,16}){1,3}\z",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static bool Isolate(string source,ApiSettings settings)=>
        TranslationLanguagePolicy.Canonical(settings.TargetLanguage)=="zh" &&
        (LowerAction.IsMatch(source)||Regex.IsMatch(source,@"\A[A-Z]{4,32}\z|%[1-9]|[\u3041-\u3096\u30a1-\u30fa\uff66-\uff9d]",RegexOptions.CultureInvariant));

    // After a verbatim echo, send a known menu noun with ordinary casing.
    // Keep source keys, validation, user terms, acronyms and engine codes intact.
    internal static string CaptionForRetry(string source,ApiSettings profile,IReadOnlyDictionary<string,string>? terms)
    {
        bool lower=LowerAction.IsMatch(source);
        if(!lower&&source is not ("ARMOR" or "ARMOUR" or "MAGIC" or "SKILLS" or "SKILL" or "ATTACK" or "DEFENSE" or
            "DEFENCE" or "HEALTH" or "ENERGY" or "STRENGTH" or "AGILITY" or "SPEED" or "STAMINA" or "WEAPON" or
            "WEAPONS" or "EQUIPMENT" or "EQUIP" or "ITEMS" or "INVENTORY" or "OPTIONS" or "CONTINUE" or "RESUME" or
            "SETTINGS" or "LOAD" or "SAVE" or "BACK" or "QUIT" or "CANCEL" or "START" or "EXIT"))return source;
        string display=lower?char.ToUpperInvariant(source[0])+source[1..]:source[0]+source[1..].ToLowerInvariant();
        if(TranslationLanguagePolicy.Canonical(profile.TargetLanguage)!="zh"||
            !TranslationLanguagePolicy.ShouldTranslate(source,profile)||profile.RequestNames?.Contains(source)==true||
            profile.RequestNames?.Contains(display)==true||GameBrandNames.Keep(source,profile)||
            terms is {Count:>0}&&TranslationGlossary.Applicable(terms,[source,display]).Count>0)return source;
        return display;
    }

    internal static string RecoverMessageLines(string prompt,string reply,string[] codes)
    {
        // Some engines format each line with a separate subject. Only use
        // the exact subject markers as boundaries, never a guessed width.
        if(!prompt.Contains('\n')||reply.Contains('\n')||reply.Contains('\r'))return reply;
        var lines=prompt.ReplaceLineEndings("\n").Split('\n');
        if(lines.Length is <2 or >16)return reply;
        const string marker=@"⟦RPG([0-9]+)⟧";
        var expected=Regex.Matches(prompt,marker);
        if(!expected.Select(m=>m.Value).SequenceEqual(Regex.Matches(reply,marker).Select(m=>m.Value)))return reply;
        var restored=new List<string>();
        int start=0;
        for(int i=0;i<lines.Length;i++)
        {
            string line=lines[i];
            var head=Regex.Match(line,"^"+marker);
            if(!head.Success||!int.TryParse(head.Groups[1].Value,out var index)||index>=codes.Length||
                !Regex.IsMatch(codes[index],@"\A%[1-9][0-9]*\z")||!Regex.Replace(line,marker,"").Any(char.IsLetter))return reply;
            int at=reply.IndexOf(head.Value,start,StringComparison.Ordinal);
            if(at<0)return reply;
            if(i==0){if(at!=0)return reply;continue;}
            if(at<=start)return reply;
            string before=reply[start..at].TrimEnd(' ','\t','　');
            if(before.Length==0||!"。！？.!?".Contains(before[^1]))return reply;
            restored.Add(before);start=at;
        }
        if(restored.Count!=lines.Length-1)return reply;
        restored.Add(reply[start..]);
        return string.Join(prompt.Contains("\r\n")?"\r\n":"\n",restored);
    }

    // In a batch, the model may join neighbouring fragments into one row
    // and return only the final punctuation for the other key. This check
    // is for new automatic replies, after removing engine control codes.
    internal static bool LostWords(string source,string text,ApiSettings profile,IReadOnlyDictionary<string,string>? terms)
    {
        if(!text.All(c=>char.IsWhiteSpace(c)||char.IsPunctuation(c)))return false;
        var original=source.Trim();
        if(!original.Where(char.IsLetter).Skip(1).Any()||!TranslationLanguagePolicy.ShouldTranslate(original,profile))return false;
        if(terms is {Count:>0}&&TranslationGlossary.Exact(original,terms)==text.Trim())return false;
        return true;
    }

    internal static bool WrongTarget(string source,string text,ApiSettings profile,IReadOnlyDictionary<string,string>? terms)
    {
        if(TranslationLanguagePolicy.Canonical(profile.TargetLanguage)!="zh"||text.Any(Han))return false;
        var original=TranslationLanguagePolicy.Plain(source);
        var reply=TranslationLanguagePolicy.Plain(text);
        if(!original.Any(char.IsLetter)||!reply.Any(char.IsLetter)||
            TranslationLanguagePolicy.IsLanguageChoice(original)||!TranslationLanguagePolicy.ShouldTranslate(original,profile))return false;
        if(terms is {Count:>0} && (TranslationGlossary.Exact(original,terms)==reply ||
            TranslationGlossary.IdentityCovers(original,terms)))return false;
        if(profile.RequestNames?.Contains(original)==true||GameBrandNames.Keep(original,profile))return false;
        if(Action.IsMatch(original))return true;
        if(original==reply||original.Contains("://",StringComparison.Ordinal)||GameResourcePath.IsFile(original))return false;
        // Don't flag personal names, Roman numerals, controller labels or
        // isolated abbreviations just because they have no Chinese glyphs.
        if(!Word.IsMatch(reply))return false;
        var words=Word.Matches(original).Select(m=>m.Value).Take(16).ToArray();
        bool sentence=words.Length>=3 && (TranslationLanguagePolicy.HasOrdinaryEnglishPhrase(original) ||
            words.Count(w=>w.Length>=2&&char.IsLower(w[0]))>=2 ||
            original.IndexOfAny(['?','!','？','！','¿','¡'])>=0);
        if(!sentence && !(original.Any(c=>c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af')&&
            original.Any(c=>c is '。' or '？' or '！' or '?' or '!')))return false;
        return Word.Matches(reply).Take(2).Count()==2 ||
            reply.Any(c=>c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af');
    }

    private static readonly Regex Quick=new(@"\AQ\.\s*(Save|Load)\z",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal static string? IndexTranslation(string source,ApiSettings settings,IReadOnlyDictionary<string,string>? terms)
    {
        if(CorePipelineV2.NumericFidelityV2.IndexCaption(source) is not {} match ||
            TranslationLanguagePolicy.ChineseTargetScript(settings.TargetLanguage) is not ("Hans" or "Hant") ||
            !TranslationLanguagePolicy.ShouldTranslate(source,settings) ||
            settings.RequestNames?.Contains(source.Trim())==true || settings.RequestNames?.Contains(source)==true ||
            terms is {Count:>0} && TranslationGlossary.Applicable(terms,[source,source.Trim()]).Count>0)return null;
        bool traditional=TranslationLanguagePolicy.ChineseTargetScript(settings.TargetLanguage)=="Hant";
        var label=match.Groups["label"];
        var digits=match.Groups["digits"];
        string prefix=label.Value.Equals("No",StringComparison.OrdinalIgnoreCase)
            ? (traditional?"編號 ":"编号 ") : (traditional?"等級 ":"等级 ");
        return source[..label.Index]+prefix+source[digits.Index..];
    }
    private static readonly Regex Standalone=new(@"\A(?:Page (?:Up|Down)|(?:Left|Right|Middle|Double)[ -]Click|(?:左|右|中|ダブル)クリック|Yes\.|No\.)\z",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal static void ProjectCaptions(Dictionary<string,string> view,ApiSettings profile,
        TranslationWorkspaceStore.Document document,EmbeddedTextSyntax syntax)
    {
        // Only the transient display dictionary is changed. A global cache
        // rewrite here would also affect exports, edits and other languages.
        if(TranslationLanguagePolicy.Canonical(profile.TargetLanguage)!="zh")return;
        foreach(string key in view.Keys.ToArray())
            if(!document.Manual.ContainsKey(key)&&!document.Requests.ContainsKey(key))
            {
                var text=view[key];
                if(PossibleLabel(key))text=PlaybackCaption(key,text,profile,document.Terms,syntax);
                if(ConfirmedForeign(key,text,profile,document.Terms,syntax))view.Remove(key);
                else if(text!=view[key])view[key]=text;
            }
    }
    // Do not discard an imported row just because a personal name, language
    // code or a list looks like English. Recheck explicit foreign answers in
    // the playback view and leave the on-disk entry available for editing.
    internal static bool ConfirmedForeign(string source,string value,ApiSettings settings,
        IReadOnlyDictionary<string,string> terms,EmbeddedTextSyntax syntax)
    {
        if(value.Any(Han)||TranslationLanguagePolicy.Canonical(settings.TargetLanguage)!="zh")return false;
        if(source.Length>96&&value.IndexOfAny(['¿','¡'])<0)return false;
        var original=GameTranslationLiterals.Visible(source,syntax).Trim();
        var reply=GameTranslationLiterals.Visible(value,syntax).Trim();
        if(original.Equals(reply,StringComparison.Ordinal))return false;
        return (Action.IsMatch(original)||reply.IndexOfAny(['¿','¡'])>=0)&&WrongTarget(original,reply,settings,terms);
    }
    internal static string PlaybackCaption(string source,string value,ApiSettings settings,
        IReadOnlyDictionary<string,string> terms,EmbeddedTextSyntax syntax)
    {
        if(source is "Yes" or "No"&&source==value&&TranslationLanguagePolicy.Canonical(settings.TargetLanguage)=="zh"&&
            TranslationLanguagePolicy.ShouldTranslate(source,settings)&&settings.RequestNames?.Contains(source)!=true&&
            TranslationGlossary.Applicable(terms,[source]).Count==0&&!GameBrandNames.Keep(source,settings))
            return source=="Yes"?"是":"否";
        return LocalizeQuickAction(source,value,settings,terms,syntax);
    }
    internal static bool PossibleLabel(string source)=>source.Length<=256&&
        (source is "Yes" or "No"||source.Contains("Q.",StringComparison.OrdinalIgnoreCase)||source.Contains("はい",StringComparison.Ordinal)||source.Contains("いいえ",StringComparison.Ordinal)||
         source.Contains("No.",StringComparison.OrdinalIgnoreCase)||source.Contains("Yes.",StringComparison.OrdinalIgnoreCase)||
         source.Contains("Page ",StringComparison.OrdinalIgnoreCase)||source.Contains(" Click",StringComparison.OrdinalIgnoreCase)||
         source.Contains("-Click",StringComparison.OrdinalIgnoreCase)||source.Contains("クリック",StringComparison.Ordinal));
    internal static string LocalizeQuickAction(string source,string value,ApiSettings settings,IReadOnlyDictionary<string,string>? terms,EmbeddedTextSyntax syntax=EmbeddedTextSyntax.Rpg)
    {
        if(!PossibleLabel(source)||value.Length>256||
            TranslationLanguagePolicy.Canonical(settings.TargetLanguage)!="zh"||settings.RequestNames?.Contains(source)==true)return value;
        string original=GameTranslationLiterals.Visible(source,syntax).Trim();
        bool jp=original is "はい" or "いいえ";
        var quick=Quick.Match(original);
        var number=CorePipelineV2.NumericFidelityV2.IndexCaption(original);
        bool numbered=number!=null&&number.Groups["label"].Value.Equals("No",StringComparison.OrdinalIgnoreCase);
        if(!jp&&!quick.Success&&!numbered&&!Standalone.IsMatch(original)||!TranslationLanguagePolicy.ShouldTranslate(original,settings)||
            settings.RequestNames?.Contains(original)==true||
            terms is {Count:>0}&&TranslationGlossary.Applicable(terms,[source,original]).Count>0)return value;
        string label=GameTranslationLiterals.Visible(value,syntax).Trim();
        if(label.Length==0)return value;
        int index=value.IndexOf(label,StringComparison.Ordinal);
        if(index<0||index!=value.LastIndexOf(label,StringComparison.Ordinal))return value;
        string fixedLabel=label;
        bool traditional=TranslationLanguagePolicy.ChineseTargetScript(settings.TargetLanguage)=="Hant";
        if(numbered)
        {
            // "No. 5" is a number. Do not guess a changed or missing digit.
            var digits=number!.Groups["digits"].Value;
            if(!label.EndsWith(digits,StringComparison.Ordinal)||
                !Regex.IsMatch(label[..^digits.Length],@"\A(?:否|不|不是|No)[.。．]?[ \t]*\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return value;
            fixedLabel=(traditional?"編號 ":"编号 ")+digits;
        }
        else if(jp)
        {
            if(original!=label)return value;
            fixedLabel=original=="はい"?"是":"否";
        }
        else if(!quick.Success)
        {
            if(!original.Equals(label,StringComparison.OrdinalIgnoreCase))return value;
            fixedLabel=original.Replace('-',' ').ToUpperInvariant() switch
            {
                "PAGE UP"=>traditional?"向上翻頁":"向上翻页",
                "PAGE DOWN"=>traditional?"向下翻頁":"向下翻页",
                "RIGHT CLICK" or "右クリック"=>traditional?"按右鍵":"右键单击",
                "LEFT CLICK" or "左クリック"=>traditional?"按左鍵":"左键单击",
                "MIDDLE CLICK" or "中クリック"=>traditional?"按中鍵":"中键单击",
                "DOUBLE CLICK" or "ダブルクリック"=>traditional?"按兩下":"双击",
                "YES."=>"是。","NO."=>"不。",_=>label
            };
        }
        else
        {
            bool save=quick.Groups[1].Value.Equals("Save",StringComparison.OrdinalIgnoreCase);
            var tail=Regex.Replace(label,@"\A(?:[QqＱｑ][.．。]\s*)?(?:快速|快捷)?","");
            if(save&&tail is "保存" or "存档" or "存檔" or "儲存"||
               !save&&tail is "读取" or "讀取" or "载入" or "載入" or "加载" or "加載" or "读档" or "讀檔")
                fixedLabel="快速"+tail;
            else if(quick.Groups[1].Value.Equals(label,StringComparison.OrdinalIgnoreCase)||
                Quick.IsMatch(label)&&quick.Groups[1].Value.Equals(Quick.Match(label).Groups[1].Value,StringComparison.OrdinalIgnoreCase))
            {
                fixedLabel=save?(traditional?"快速儲存":"快速保存"):(traditional?"快速讀取":"快速读取");
            }
        }
        return fixedLabel==label?value:value[..index]+fixedLabel+value[(index+label.Length)..];
    }
}
