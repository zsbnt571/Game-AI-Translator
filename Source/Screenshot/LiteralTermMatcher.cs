using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Only for escaped non-empty glossary alternatives, fixed word boundaries and
// internal numbered markers. Never accept arbitrary regular expressions here.
internal sealed class LiteralTermMatcher(string pattern, RegexOptions options, TimeSpan timeout)
{
    private readonly Regex fast = new(pattern, options, timeout);
    private readonly Lazy<Regex> anchored = new(() =>
        new Regex(@"\G(?:" + pattern + ")", options, Regex.InfiniteMatchTimeout));

    // Each recovery step tests just one offset in the original input. A literal
    // or a marker has finite work there, independent of wall-clock preemption.
    // Slicing would lose the lookbehind and change the original match indices.
    internal Match FindAtOrAfter(string text, int start)
    {
        var at = anchored.Value;
        for (int i = start; i < text.Length; i++)
        {
            var hit = at.Match(text, i);
            if (hit.Success) return hit;
        }
        return Match.Empty;
    }

    internal Match Find(string text, int start = 0)
    {
        try { return fast.Match(text, start); }
        catch (RegexMatchTimeoutException) { return FindAtOrAfter(text, start); }
    }

    internal bool IsMatch(string text) => Find(text).Success;

    internal IEnumerable<Match> Matches(string text)
    {
        for (int start = 0; start < text.Length;)
        {
            var hit = Find(text, start);
            if (!hit.Success) yield break;
            yield return hit;
            start = hit.Index + Math.Max(hit.Length, 1);
        }
    }

    // A callback can reserve a placeholder. Resume at the next unread offset
    // instead of repeating callbacks after a timeout halfway through the input.
    internal string Replace(string text, MatchEvaluator replace)
    {
        StringBuilder? result = null;
        int start = 0;
        foreach (var m in Matches(text))
        {
            result ??= new StringBuilder(text.Length);
            result.Append(text, start, m.Index - start).Append(replace(m));
            start = m.Index + m.Length;
        }
        return result == null ? text : result.Append(text, start, text.Length - start).ToString();
    }

    internal static bool Contains(string source, string word, RegexOptions options, TimeSpan timeout)
    {
        string expression = TranslationGlossary.PatternFor(word);
        try { return Regex.IsMatch(source, expression, options, timeout); }
        catch (RegexMatchTimeoutException)
        {
            return new LiteralTermMatcher(expression, options, timeout).FindAtOrAfter(source, 0).Success;
        }
    }
}
