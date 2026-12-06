using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationOutputText
{
    // ZWNJ, ZWJ and variation selectors carry meaning in names, scripts and emoji.
    internal static string WithoutIntroducedFormat(string source, string output)
    {
        const string artifacts = "\u200B\uFEFF\u00AD\u2060";
        if (output.AsSpan().IndexOfAny(artifacts) < 0) return output;
        var clean = new StringBuilder(output.Length);
        foreach (char c in output)
            if (!artifacts.Contains(c) || source.Contains(c)) clean.Append(c);
        return clean.ToString();
    }

    // Only call at independently translated boundaries. Markup, provider tokens and
    // the interior of a single translation retain their original spelling.
    internal static void AppendFragment(StringBuilder text, string fragment, string target, IEnumerable<string>? names = null)
    {
        AppendFragment(text, fragment, target, names, []);
    }

    internal static void AppendFragment(StringBuilder text, string fragment, string target, IEnumerable<string>? names, string[] codes)
    {
        if (codes.Length != 0 && text.Length != 0 && fragment.Length != 0 &&
            TranslationControlFragments.TryAppendBoundary(text, fragment, codes, target)) return;

        if (text.Length > 0 && fragment.Length > 0 && target != "ja" &&
            !target.StartsWith("zh", StringComparison.OrdinalIgnoreCase) &&
            Rune.TryGetRuneAt(fragment, 0, out var first))
        {
            bool wordEnd = EndsInWord(text);
            if (wordEnd && target == "ko" && names != null &&
                TargetNameGrammar.TryJoinKoreanParticle(text, fragment, names, out var attached))
            {
                text.Append(attached);
                return;
            }
            int end = text.Length - 1;
            while (end > 0 && "”’»›)]}」』）】".Contains(text[end])) end--;
            bool sentenceEnd = ".!?…。！？؟।॥".Contains(text[end]);
            bool opensQuote = "“‘«‹([{「『（【".Contains(fragment[0]);
            if ((Rune.IsLetterOrDigit(first) && wordEnd) || (sentenceEnd && (Rune.IsLetterOrDigit(first) || opensQuote)))
                text.Append(' ');
        }
        text.Append(fragment);
    }

    internal static bool EndsInWord(StringBuilder text)
    {
        // Decomposed accents still belong to their base letter.
        for (int i = text.Length - 1; i >= 0; i--)
        {
            if (!Rune.TryCreate(text[i], out var rune) &&
                !(i > 0 && Rune.TryCreate(text[i - 1], text[i], out rune))) return false;
            if (Rune.IsLetterOrDigit(rune)) return true;
            if (Rune.GetUnicodeCategory(rune) is not (System.Globalization.UnicodeCategory.NonSpacingMark or
                System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.EnclosingMark)) return false;
            i -= rune.Utf16SequenceLength - 1;
        }
        return false;
    }

    internal static string[] Sentences(string text) =>
        Regex.Matches(text, """(?s).+?(?:[。！？!?]+[」』”’"')]*\s*|\.(?!\d)[」』”’"')]*(?:\s+|$)|$)""")
            .Select(m=>m.Value).ToArray();

    internal static IEnumerable<string> Chunks(string value, IReadOnlyList<FreeGlossaryMatches.Hit> hits)
    {
        const int limit = 750;
        for (int start = 0; start < value.Length;)
        {
            int end = Math.Min(value.Length, start + limit);
            // Account for the wire spelling of every name before choosing boundaries.
            int extra = 0;
            foreach (var hit in hits)
            {
                if (hit.Start < start) continue;
                if (hit.Start >= end) break;
                extra += Math.Max(0, Math.Max(10, hit.Target.Length) - hit.Length);
                end = Math.Min(end, Math.Max(hit.Start, start + limit - extra));
            }
            if (end < value.Length)
            {
                if (char.IsHighSurrogate(value[end-1])) end--;
                int boundary = Find(".!?。！？\r\n", true);
                if (boundary < 0) boundary = Find(",;，；、：:", false);
                if (boundary < 0) boundary = Find(" \t", false);
                if (boundary > start) end = boundary;
                var cross = hits.FirstOrDefault(h => h.Start < end && h.Start + h.Length > end);
                if (cross != null) end = cross.Start > start ? cross.Start : cross.Start + cross.Length;
            }
            if (end <= start) end = Math.Min(value.Length,start + limit);
            yield return value[start..end];
            start = end;

            int Find(string separators, bool sentence)
            {
                for (int i = end-1; i >= start; i--)
                {
                    if (!separators.Contains(value[i])) continue;
                    if (value[i] == '.' && i > 0 && i+1 < value.Length && char.IsDigit(value[i-1]) && char.IsDigit(value[i+1])) continue;
                    int next = i+1;
                    if (sentence)
                        while (next < end && "\"'”’」』】）》)]".Contains(value[next])) next++;
                    while (next < end && char.IsWhiteSpace(value[next])) next++;
                    return next;
                }
                return -1;
            }
        }
    }

    private static readonly Regex CjkGap = new(@"(?<=[\u2e80-\u9fff\uf900-\ufaff\uff01-\uff60、。々ー])[ \t]+(?=[\u2e80-\u9fff\uf900-\ufaff\uff01-\uff60、。々ー])", RegexOptions.CultureInvariant);

    internal static string CleanPassageSpacing(string source,string translated,string target) =>
        (target.StartsWith("zh",StringComparison.OrdinalIgnoreCase) || target == "ja") &&
        !CjkGap.IsMatch(source) ? CjkGap.Replace(translated,"") : translated;

    internal static string CleanNameSpacing(string value, string target, IEnumerable<string> spellings)
    {
        var names = spellings.Where(n => n.Length != 0).Distinct(StringComparer.Ordinal).OrderByDescending(n => n.Length).ToArray();
        if (names.Length == 0) return value;
        string namePattern = "(?:" + string.Join("|", names.Select(Regex.Escape)) + ")";
        if (target.StartsWith("zh",StringComparison.OrdinalIgnoreCase) || target == "ja")
        {
            const string adjacent = @"[\u2e80-\u9fff\uf900-\ufaff\uff01-\uff60、。々ー]";
            value = Regex.Replace(value, "(" + adjacent + @")[ \t]+(?=" + namePattern + ")", "$1");
            value = Regex.Replace(value, "(" + namePattern + @")[ \t]+(?=" + adjacent + ")", "$1");
        }
        else if (target == "ko")
            value = TargetNameGrammar.FixKoreanParticles(value,namePattern);
        else
        {
            value = Regex.Replace(value, @"[ \t]+(?=" + namePattern + ")", " ");
            value = Regex.Replace(value, "(" + namePattern + @")[ \t]+", "$1 ");
        }
        return value;
    }
}
