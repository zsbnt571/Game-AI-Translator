using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationCategoryLabels
{
    // Each label must recur on independent descriptions in the same edition.
    private static readonly Regex Prefix = new(@"^\s*\[(?<tag>[\p{L}][\p{L} /-]{0,25})\](?=\s*[^\s:：\]\[【】])", RegexOptions.Compiled);
    private static readonly Regex Localized = new(@"^\s*(?:【(?<label>[^】\r\n]{1,25})】|\[(?<label>[^\]\r\n]{1,25})\]|［(?<label>[^］\r\n]{1,25})］)", RegexOptions.Compiled);

    internal static bool HasPrefix(string source) => Prefix.IsMatch(source);

    internal static Dictionary<string,CatalogTranslationPreparation.RevisionPair> Review(
        IReadOnlyDictionary<string,string> rows, EmbeddedTextSyntax syntax)
    {
        var result = new Dictionary<string,CatalogTranslationPreparation.RevisionPair>(StringComparer.Ordinal);
        var tags = rows.Select(p => (p.Key, p.Value, Source: Prefix.Match(p.Key), Target: Localized.Match(p.Value)))
            .Where(p => p.Source.Success && p.Target.Success && TranslationNameSafety.Chinese(p.Target.Groups["label"].Value)
                && (syntax != EmbeddedTextSyntax.Renpy || !GameTranslationLiterals.Syntax(p.Key,syntax).Codes.Contains(p.Source.Value.Trim())))
            .GroupBy(p => p.Source.Groups["tag"].Value, StringComparer.Ordinal);
        foreach (var group in tags)
        {
            var standalone = rows.GetValueOrDefault(group.Key)?.Trim();
            var votes = group.GroupBy(p => p.Target.Groups["label"].Value)
                .OrderByDescending(v => v.Count())
                .ThenByDescending(v => v.Key == standalone)
                .ThenBy(v => v.Select(p => p.Key).Min(StringComparer.Ordinal), StringComparer.Ordinal).ToArray();
            if (votes.Length < 2) continue;
            foreach (var p in group)
            {
                var label = p.Target.Groups["label"];
                if (label.Value == votes[0].Key) continue;
                string revised = p.Value.Remove(label.Index, label.Length).Insert(label.Index, votes[0].Key);
                if (TranslationWorkspaceStore.Valid(p.Key, revised, syntax)) result[p.Key] = new(p.Value, revised);
            }
        }
        return result;
    }
}
