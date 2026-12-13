using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class FreeGlossaryMatches
{
    internal sealed record Hit(int Start, int Length, string Target);

    internal static List<Hit> Find(string passage,IReadOnlyDictionary<string,string> terms)=>Find(passage,terms,false);

    internal static List<Hit> Find(string passage, IReadOnlyDictionary<string,string> terms, bool includeAutomatic)
    {
        var hits = new List<Hit>();
        if (terms.Count == 0 || passage.Length == 0) return hits;
        var applicable = TranslationGlossary.Applicable(terms, [passage]);
        var rules = TranslationGlossary.Rules(terms);
        foreach (var (key, target) in applicable)
        {
            var rule = rules.GetValueOrDefault(key);
            if (!includeAutomatic && rule?.Origin == "automatic") continue;
            // Preserve casing for capitalized names such as Rose versus the flower "rose".
            var options = RegexOptions.CultureInvariant;
            if (!key.Any(char.IsUpper)) options |= RegexOptions.IgnoreCase;
            foreach (Match match in new LiteralTermMatcher(TranslationGlossary.PatternFor(key), options, TimeSpan.FromSeconds(1)).Matches(passage))
            {
                if (rule?.Scope == "label" && passage.Trim().Length > key.Length &&
                    !IsLabelOccurrence(passage, match)) continue;
                if (key is "Will" or "May" or "Can" or "Would" or "Shall" or "Might" &&
                    Regex.IsMatch(passage[(match.Index + match.Length)..], @"^\s+(?:i|we|you|they|it|he|she)\b", RegexOptions.IgnoreCase)) continue;
                var before = passage[..match.Index];
                var after = passage[(match.Index + match.Length)..];
                if (Regex.IsMatch(before,@"\b(?:Mr|Mrs|Ms|Dr|Prof)\.?\s+$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(after,@"^(?:ちゃん|さん|さま|様|くん|君|先輩|先生|氏|殿)") ||
                    Regex.IsMatch(after,@"^ +\p{Lu}\p{Ll}+(?![\p{L}-])",RegexOptions.CultureInvariant) ||
                    Regex.IsMatch(before,@"\b\p{Lu}\p{Ll}+ $",RegexOptions.CultureInvariant) &&
                    (!includeAutomatic || !Regex.IsMatch(before,@"\b(?:Yesterday|Today|Tomorrow|Tonight|Earlier|Later|Meanwhile|Suddenly|Eventually|Finally|Hier|Demain|Aujourd’hui|Ayer|Hoy|Mañana|Gestern|Heute|Morgen|Вчера|Сегодня|Завтра) $",RegexOptions.CultureInvariant)) &&
                    !Regex.IsMatch(before,@"\b(?:I|Hi|Hello|When|Ask|Tell|With|Before|After|If|Only|Dear|But|And|From|Near|Outside|Inside|Beside|Behind|At|To|So|Then|Both|Unlike|Like|Without|Even|Where|Thank|Meet|Once|While) $",RegexOptions.CultureInvariant)) continue;
                hits.Add(new(match.Index, match.Length, target));
            }
        }
        var ordered = new List<Hit>();
        int end = 0;
        foreach (var hit in hits.OrderBy(h => h.Start).ThenByDescending(h => h.Length))
        {
            if (hit.Start < end) continue;
            ordered.Add(hit);
            end = hit.Start + hit.Length;
        }
        return ordered;
    }

    private static bool IsLabelOccurrence(string passage, Match match)
    {
        var left = passage[..match.Index].Trim();
        var right = passage[(match.Index + match.Length)..].Trim();
        return (!left.Any(char.IsLetterOrDigit) && !right.Any(char.IsLetterOrDigit)) ||
            (left.Length > 0 && right.Length > 0 && (left[^1], right[0]) is ('"','"') or ('“','”') or ('「','」') or ('『','』'));
    }
}
