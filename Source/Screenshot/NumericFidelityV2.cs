using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester.CorePipelineV2;

// Admission protects literal Arabic numbers in the source, not inferred
// quantities in prose. No English/Chinese number-word or idiom interpretation.
internal static class NumericFidelityV2
{
    // Keep spelling, leading zeroes, signs, decimals, percentages and compact
    // UI expressions (dates, times, ranges, fractions). Words remain translatable.
    private const string SignedNumber = @"[+\-−±]?\s*(?:[0-9]+(?:[.,][0-9]+)*|";
    private const string FractionAndUnit = @"\.[0-9]+)(?:\s*[%％])?";
    private const string WholeScalar = SignedNumber + FractionAndUnit;
    // Read the same literal grammar without a clock or backtracking. A failed
    // delimiter does not consume whitespace belonging to the next token.
    private readonly record struct Number(string Value,int Index,int Length);
    // On a complete caption like "No.004" the dot ends the abbreviation.
    // Keep this anchored so .004 in a quantity, sentence or version stays intact.
    private static readonly Regex DottedIndex = new(
        @"\A[ \t]*(?<label>No|Lv|Lvl)\.[ \t]*(?<digits>[0-9]{1,9})[ \t]*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static Match? IndexCaption(string text) =>
        text.Length is >= 4 and <= 32 && text.Contains('.') && DottedIndex.Match(text) is { Success:true } match ? match : null;

    private static IEnumerable<Number> Numbers(string text)
    {
        if (IndexCaption(text) is {} caption)
        {
            var digits = caption.Groups["digits"];
            yield return new(digits.Value,digits.Index,digits.Length);
            yield break;
        }
        int n=text.Length;
        int Spaces(int i){while(i<n&&char.IsWhiteSpace(text[i]))i++;return i;}
        bool Digit(int i)=>i<n&&char.IsAsciiDigit(text[i]);
        int Scalar(int i)
        {
            if(i<n&&text[i] is '+' or '-' or '−' or '±')i++;
            i=Spaces(i);
            if(Digit(i))
            {
                do
                {
                    while(Digit(i))i++;
                    if(i>=n||text[i] is not ('.' or ',')||!Digit(i+1))break;
                    i++;
                }while(true);
            }
            else
            {
                // A.B.2026 is an initialism followed by a year, not a decimal.
                if(i>=n||text[i]!='.'||!Digit(i+1)||
                   i>=3&&char.IsAsciiLetter(text[i-3])&&text[i-2]=='.'&&char.IsAsciiLetter(text[i-1]))return -1;
                i++;while(Digit(i))i++;
            }
            int unit=Spaces(i);
            return unit<n&&text[unit] is '%' or '％'?unit+1:i;
        }
        for(int start=0;start<n;)
        {
            int first=start;
            if(text[first] is 'x' or 'X' or '×'&&
               (first==0||!(char.IsAsciiLetterOrDigit(text[first-1])||text[first-1]=='_')))first=Spaces(first+1);
            int end=Scalar(first);
            if(end<0){start=char.IsWhiteSpace(text[start])?Spaces(start):start+1;continue;}
            while(true)
            {
                int at=Spaces(end);
                if(at>=n||text[at] is not ('/' or '：' or ':'))break;
                int next=Scalar(Spaces(at+1));if(next<0)break;
                end=next;
            }
            int connector=Spaces(end);
            if(connector<n)
            {
                int width=text[connector] is '-' or '–' or '—' or '~' or '～' or '至' or '到'?1:
                    text.AsSpan(connector).StartsWith("to",StringComparison.Ordinal)?2:
                    text.AsSpan(connector).StartsWith("through",StringComparison.Ordinal)?7:0;
                if(width!=0)
                {
                    int last=Scalar(Spaces(connector+width));
                    if(last>=0)end=last;
                }
            }
            yield return new(text[start..end],start,end-start);
            start=end;
        }
    }

    // Spaces and the spelling of a range connector may follow target grammar;
    // numeric spelling and range direction/endpoints must remain unchanged.
    private static string LiteralKey(string text) => Regex.Replace(
        Regex.Replace(text.Replace('％','%'),@"(?<=[0-9%％])\s*(?:[-–—~～]|to|through|至|到)\s*(?=[+\-−]?[0-9])","..",
            RegexOptions.CultureInvariant),@"\s+","");

    // A whole quantity marker has no natural-language body to translate. The
    // anchors are essential: Apple x1 / 20% damage must remain translatable.
    internal static bool IsPureQuantity(string text) => Regex.IsMatch(text,
        @"^\s*(?:[xX×]\s*)?\p{Sc}?" + WholeScalar +
        @"(?:\s*[/：:\-–—~～]\s*" + WholeScalar + @")*\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool Matches(string source,string translated)
    {
        var required = Numbers(source).ToArray();
        if(required.Length == 0)return true;
        var available = new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var token in Numbers(translated))
            available[LiteralKey(token.Value)] = available.GetValueOrDefault(LiteralKey(token.Value)) + 1;
        foreach(var token in required)
        {
            var key=LiteralKey(token.Value);
            if(!available.TryGetValue(key,out var count) || count == 0)return false;
            available[key] = count - 1;
        }
        // Target-only digits may translate written number words. Hard-rejecting
        // those would reintroduce the withdrawn word-quantity contract. Missing
        // or changed source literals still fail above; no semantic inference.
        return true;
    }

    internal sealed record QuantityToken(string Token,string Value,string Kind,string Relation,int Start,int Length);
    internal static IReadOnlyList<QuantityToken> Tokens(string text,string peer,bool sourceSide) =>
        Numbers(text).Select(token => new QuantityToken(token.Value,LiteralKey(token.Value),
            "ArabicLiteral","SourceText",token.Index,token.Length)).ToArray();
    internal static string Describe(string text,string peer,bool sourceSide) =>
        string.Join("|",Numbers(text).Select(token => $"ArabicLiteral:{token.Value}@{token.Index}"));
}
