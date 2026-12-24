using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationControlFragments
{
    internal static readonly Regex Marker = new(@"⟦RPG([0-9]+)⟧",RegexOptions.CultureInvariant);
    private static readonly Regex Word = new(@"^(?:[\\\x1b](?:[nv]\[\d+\]|g)|%(?:\d+\$)?[-+0-9.]*[sdif]|\{\d+(?::[^}]*)?\}|\[[\w.]+\])$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex Style = new(@"^(?:[\\\x1b](?:[cC]\[\d+\]|[{}.!|^><]|[fF][sS]\[\d+\])|\[/?(?:b|i|u|color|font_size)(?:=[^\]]+)?\]|</?(?:b|i|u|em|strong|color|size)(?:=[^<>]+)?>|\{/?(?:b|i|u|color|size)(?:=[^{}]+)?\})$",RegexOptions.CultureInvariant);
    internal static bool CanReorder(string token,string[] codes)
    {
        var match=Marker.Match(token);
        if(!match.Success||!int.TryParse(match.Groups[1].Value,out int index)||index>=codes.Length)return false;
        var code=codes[index];
        if(code.StartsWith('%')&&!code.Contains('$'))return false;
        return Word.IsMatch(code)&&!Style.IsMatch(code);
    }
    private static readonly Regex ActorCode=new(@"^[\\\x1b][nN]\[([1-9][0-9]*)\]$",RegexOptions.CultureInvariant);
    internal static string? KnownActor(string code,IReadOnlyDictionary<string,string>? names)
    {
        if(names is not {Count:>0})return null;
        var match=ActorCode.Match(code);
        return match.Success?names.GetValueOrDefault(match.Groups[1].Value):null;
    }
    private static readonly Regex Icon = new(@"^[\\\x1b][iI]\[\d+\]$", RegexOptions.CultureInvariant);
    private static readonly Regex CompactScript = new(@"[\u3040-\u30ff\u3400-\u9fff\uf900-\ufaff\uff66-\uff9f]", RegexOptions.CultureInvariant);

    private static readonly Regex TrailingGap = new(@"[\t\p{Zs}]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex LeadingGap = new(@"\G[\t\p{Zs}]+", RegexOptions.CultureInvariant);

    private static bool IsCompact(string target) =>
        target == "ja" || target.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    // Look only at adjacent control markers. Never infer a word across a newline
    // or an unknown game command. Closing styles and pauses stay with the left sentence.
    private static readonly Regex PrefixControls = new(@"\A(?:[ \t]*⟦RPG[0-9]+⟧)+[ \t]*", RegexOptions.CultureInvariant);
    private static readonly Regex SuffixControls = new(@"(?:[ \t]*⟦RPG[0-9]+⟧)+[ \t]*\z", RegexOptions.CultureInvariant);
    private static bool StaysOnLeft(string code) => Regex.IsMatch(code,
        @"^(?:[\\\x1b](?:[.!|^}]|[cC]\[0\])|</|\[/|\{/)", RegexOptions.CultureInvariant);

    internal static bool TryAppendBoundary(StringBuilder text, string fragment, string[] codes, string target, bool sentenceOnly = false)
    {
        int end = text.Length;
        while (end > 0 && text[end - 1] is ' ' or '\t') end--;
        string next = fragment.TrimStart(' ', '\t');
        if ((end == 0 || text[end - 1] != '⟧') && !next.StartsWith('⟦')) return false;

        string left = text.ToString();
        var trailing = end > 0 && left[end - 1] == '⟧' ? SuffixControls.Match(left) : Match.Empty;
        var leading = next.StartsWith('⟦') ? PrefixControls.Match(fragment) : Match.Empty;
        if (!trailing.Success && !leading.Success) return false;

        string before = left[..(trailing.Success ? trailing.Index : end)];
        string after = fragment[(leading.Success ? leading.Length : fragment.Length - next.Length)..];
        var styles = new List<(string Token, string Code)>();
        bool leftWord = false, rightWord = false;
        foreach (var (group, fromLeft) in new[] { (trailing, true), (leading, false) })
        {
            foreach (Match token in Marker.Matches(group.Value))
            {
                if (!int.TryParse(token.Groups[1].Value,out int index) || index >= codes.Length) return false;
                string code = codes[index];
                if (Style.IsMatch(code)) { styles.Add((token.Value, code)); continue; }
                if (!Word.IsMatch(code) && !Icon.IsMatch(code)) return false;
                if (!fromLeft)
                {
                    rightWord = true;
                    after = fragment[(group.Index + token.Index)..];
                    break;
                }
                leftWord = true;
                before = left[..(group.Index + token.Index + token.Length)];
                styles.Clear();
            }
        }

        string last = before.TrimEnd(' ', '\t').TrimEnd('”','’','»','›',')',']','}','」','』','）','】','"');
        bool sentence = !leftWord && last.Length > 0 && ".!?…。！？؟।॥".Contains(last[^1]);
        bool wordStart = rightWord || after.Length > 0 && Rune.TryGetRuneAt(after, 0, out var first) && Rune.IsLetterOrDigit(first);
        if (!sentence || !(wordStart || after.Length > 0 && "“‘«‹([{「『（【".Contains(after[0])))
        {
            // For word-to-word joins respect explicit gaps and Korean suffixes.
            if (sentenceOnly || IsCompact(target) || !wordStart || !(leftWord || TranslationOutputText.EndsInWord(new StringBuilder(before))) ||
                left.AsSpan(before.Length).IndexOfAny(' ', '\t') >= 0 || fragment.AsSpan(0, fragment.Length - after.Length).IndexOfAny(' ', '\t') >= 0 ||
                target == "ko" && !rightWord && (TargetNameGrammar.StartsWithControlParticle(after) || TargetNameGrammar.HasTerminalCopula(after,true)))
                return false;
            text.Append(' ').Append(fragment);
            return true;
        }

        // Put the separator after closing controls and before the next opening
        // style or word marker, independent of which fragment carried the style.
        int split = 0;
        while (split < styles.Count && StaysOnLeft(styles[split].Code)) split++;
        text.Length = before.Length;
        for (int i = 0; i < styles.Count; i++)
        {
            if (i == split && !IsCompact(target)) text.Append(' ');
            text.Append(styles[i].Token);
        }
        if (split == styles.Count && !IsCompact(target)) text.Append(' ');
        text.Append(after);
        return true;
    }

    private static bool CompactNeighbor(string value, bool left)
    {
        if (value.Length == 0) return false;
        int at = left ? value.Length - 1 : 0;
        if (left && at > 0 && char.IsLowSurrogate(value[at])) at--;
        return Rune.TryGetRuneAt(value, at, out var r) && r.Value is
            >= 0x3000 and <= 0x30ff or >= 0x31f0 and <= 0x31ff or >= 0x3400 and <= 0x9fff or
            >= 0xf900 and <= 0xfaff or >= 0xfe30 and <= 0xfe4f or >= 0xff01 and <= 0xffef or
            >= 0x20000 and <= 0x323af or 0x2018 or 0x2019 or 0x201c or 0x201d or 0x2026;
    }

    internal static string CleanControlSpacing(string value, string original, string[] codes,
        string target, SourceLanguageMode sourceLanguage)
    {
        return CleanControlSpacing(value,original,codes,target,sourceLanguage,null,null);
    }
    internal static string CleanControlSpacing(string value,string original,string[] codes,string target,
        SourceLanguageMode sourceLanguage,IReadOnlyDictionary<string,string>? actorNames,IReadOnlyDictionary<string,string>? terms)
    {
        var markers = Marker.Matches(value);
        if (markers.Count == 0) return value;

        var parts = new string[markers.Count + 1];
        int cursor = 0;
        for (int i = 0; i < markers.Count; i++)
        {
            var marker = markers[i];
            parts[i] = value[cursor..marker.Index];
            cursor = marker.Index + marker.Length;
        }
        parts[^1] = value[cursor..];

        if (IsCompact(target))
        {
            bool keepSourceGaps = sourceLanguage is SourceLanguageMode.Japanese or SourceLanguageMode.SimplifiedChinese ||
                (sourceLanguage is SourceLanguageMode.Auto or SourceLanguageMode.Mixed &&
                 CompactScript.IsMatch(original) && !Regex.IsMatch(original, @"[\uac00-\ud7af]"));
            var sources = keepSourceGaps ? Marker.Matches(original).ToLookup(m => m.Value) : null;
            for (int i = 0; i < markers.Count; i++)
            {
                var source = sources?[markers[i].Value].FirstOrDefault();
                var left = TrailingGap.Replace(parts[i], "");
                var right = LeadingGap.Replace(parts[i + 1], "");
                if (CompactNeighbor(left, true))
                    parts[i] = left + (source == null ? "" : TrailingGap.Match(original[..source.Index]).Value);
                bool startsWord = int.TryParse(markers[i].Groups[1].Value, out int n) && n < codes.Length &&
                    (Word.IsMatch(codes[n]) && !Style.IsMatch(codes[n]) || Icon.IsMatch(codes[n]));
                if (left.Length > 0 && "。！？.!?…".Contains(left[^1]) &&
                    (startsWord || right.Length > 0 && Rune.TryGetRuneAt(right, 0, out var firstRune) && Rune.IsLetterOrDigit(firstRune)))
                    parts[i] = left;
                if (CompactNeighbor(right, false))
                    parts[i + 1] = (source == null ? "" : LeadingGap.Match(original, source.Index + source.Length).Value) + right;
            }
        }

        bool Invisible(int index) => int.TryParse(markers[index].Groups[1].Value, out int n)
            && n < codes.Length && Style.IsMatch(codes[n]);
        // A markup token is not a line ending. Look through trailing styles
        // before deciding whether a Korean copula actually ends the sentence.
        bool TerminalAfterPart(int part)
        {
            for (int i = part; i < markers.Count; i++)
            {
                if (!Invisible(i))
                    return int.TryParse(markers[i].Groups[1].Value, out int n) && n < codes.Length &&
                        codes[n] is "\n" or "\r" or "\r\n";
                if (parts[i + 1].Length > 0)
                    return ".!?…。！？\"'“”‘’«»「」『』\r\n".Contains(parts[i + 1][0]);
            }
            return true;
        }
        for (int first = 0; first < markers.Count; first++)
        {
            if (!Invisible(first)) continue;
            int last = first;
            while (last + 1 < markers.Count && Invisible(last + 1) &&
                   LeadingGap.Replace(parts[last + 1], "").Length == 0) last++;

            var leftGap = TrailingGap.Match(parts[first]);
            var rightGap = LeadingGap.Match(parts[last + 1]);
            bool hasMiddleGap = false;
            for (int j = first + 1; j <= last; j++) hasMiddleGap |= parts[j].Length > 0;
            if (leftGap.Success || rightGap.Success || hasMiddleGap)
            {
                var left = parts[first][..(parts[first].Length - leftGap.Length)];
                var right = parts[last + 1][rightGap.Length..];
                bool edge = left.Length == 0 && first == 0 || right.Length == 0 && last == markers.Count - 1 ||
                            left.EndsWith('\n') || left.EndsWith('\r') || right.StartsWith('\n') || right.StartsWith('\r');
                bool quoteOpener=left.EndsWith('"') && (left.Length==1||char.IsWhiteSpace(left[^2])||"([{".Contains(left[^2]));
                bool tight = edge || quoteOpener || left.Length > 0 && "([{“‘«「『【（".Contains(left[^1]) ||
                    right.Length > 0 && ",.!?:;…)]}”’»、。！？：；）】」』".Contains(right[0]) ||
                    target == "ko" && (TargetNameGrammar.StartsWithControlParticle(right) ||
                        TargetNameGrammar.HasTerminalCopula(right, TerminalAfterPart(last + 1)));
                // Retain the provider's first gap when its rendered position is already correct.
                for (int j = first + 1; j <= last; j++) parts[j] = "";
                // A leading coloured word has an unambiguous outer edge.
                bool outside=first==1&&parts[0].Length==0&&int.TryParse(markers[first].Groups[1].Value,out int reset)&&
                    reset<codes.Length&&Regex.IsMatch(codes[reset],@"^[\\\x1b][cC]\[0\]$");
                bool putLeft=leftGap.Success&&!outside;
                parts[first] = left + (!tight && putLeft ? " " : "");
                parts[last + 1] = (!tight && !putLeft ? " " : "") + right;
            }
            first = last;
        }
        if(target=="ko"){
            string visible="";
            for(int i=0;i<markers.Count;i++){
                if(parts[i].Length>0)visible=parts[i];
                if(!Invisible(i)){
                    visible="";
                    if(int.TryParse(markers[i].Groups[1].Value,out int n)&&n<codes.Length&&
                        KnownActor(codes[n],actorNames) is {} name)visible=terms?.GetValueOrDefault(name)??name;
                }
                bool wordControl = int.TryParse(markers[i].Groups[1].Value, out int index) && index < codes.Length &&
                    ActorCode.IsMatch(codes[index]);
                if (visible.Length > 0 || wordControl)
                    parts[i + 1] = TargetNameGrammar.AfterControl(visible, parts[i + 1], wordControl, TerminalAfterPart(i + 1));
            }
        }
        var output = new StringBuilder(parts[0]);
        for (int i = 0; i < markers.Count; i++) output.Append(markers[i].Value).Append(parts[i + 1]);
        return output.ToString();
    }

    internal static string Join(string[] parts, IReadOnlyList<string> markers, string[] codes, string target,
        IEnumerable<string>? names, bool highlights=false,string? original=null, SourceLanguageMode sourceLanguage=SourceLanguageMode.Auto)
    {
        return Join(parts,markers,codes,target,names,highlights,original,sourceLanguage,null,null);
    }
    internal static string Join(string[] parts,IReadOnlyList<string> markers,string[] codes,string target,
        IEnumerable<string>? names,bool highlights,string? original,SourceLanguageMode sourceLanguage,
        IReadOnlyDictionary<string,string>? actorNames,IReadOnlyDictionary<string,string>? terms)
    {
        if(original is not null && !IsCompact(target))
        {
            var spacing=Marker.Matches(original).GroupBy(m=>m.Value).Select(g=>g.First()).ToDictionary(m=>m.Value,m=>(Left:m.Index>0&&char.IsWhiteSpace(original[m.Index-1]),
                Right:m.Index+m.Length<original.Length&&char.IsWhiteSpace(original[m.Index+m.Length])),StringComparer.Ordinal);
            for(int i=0;i<markers.Count;i++)
            {
                var m=Marker.Match(markers[i]);
                if(!m.Success||!int.TryParse(m.Groups[1].Value,out int n)||!spacing.TryGetValue(markers[i],out var gaps))continue;
                if(n>=codes.Length||!Icon.IsMatch(codes[n]))continue;
                parts[i]=parts[i].TrimEnd(' ','\t')+(gaps.Left?" ":"");
                parts[i+1]=(gaps.Right?" ":"")+parts[i+1].TrimStart(' ','\t');
            }
        }
        var output = new StringBuilder();
        var visible = new StringBuilder();
        for(int i=0;i<parts.Length;i++)
        {
            var part=parts[i];
            if(part.Length!=0)
            {
                int before=visible.Length;
                TranslationOutputText.AppendFragment(visible,part,target,names);
                if(highlights && i%2==1 && visible.Length-before==part.Length+1 && visible[before]==' ')
                {
                    output.Insert(output.Length-markers[i-1].Length,' ');
                    output.Append(part);
                }
                else if (!TryAppendBoundary(output,part,codes,target,sentenceOnly:true))
                    output.Append(visible.ToString(before,visible.Length-before));
            }
            if(i>=markers.Count)continue;
            string token=markers[i];
            var match=Marker.Match(token);
            string code=match.Success && int.TryParse(match.Groups[1].Value,out int n) && n<codes.Length?codes[n]:"";
            if(!highlights && !Style.IsMatch(code) && Word.IsMatch(code))
            {
                int before=visible.Length;
                TranslationOutputText.AppendFragment(visible,"W",target);
                if(visible.Length-before==2)output.Append(' ');
                visible.Clear().Append('W');
                if (target == "ko" && TargetNameGrammar.StartsWithControlParticle(parts[i + 1].TrimStart(' ', '\t')))
                {
                    parts[i + 1] = parts[i + 1].TrimStart(' ', '\t');
                    visible.Clear();
                }
            }
            else if(!highlights && !Style.IsMatch(code)) visible.Clear();
            if (!TryAppendBoundary(output,token,codes,target,sentenceOnly:true))
                output.Append(token);
        }
        return CleanControlSpacing(output.ToString(), original ?? "", codes, target, sourceLanguage,actorNames,terms);
    }
}
