using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

// A narrow machine-result check, not language guessing or name translation.
// Human overrides remain authoritative. The normal queue bounds retries.
internal static class AutomaticTranslationQuality
{
    private static readonly Regex Stammer=new(@"(?<![A-Za-z])(?<first>[A-Za-z])(?i:(?:[-‑–]\k<first>){1,})[-‑–](?<word>[a-z]{3,})(?![A-Za-z])",RegexOptions.Compiled);
    internal static bool Valid(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms=null,EmbeddedTextSyntax syntax=EmbeddedTextSyntax.Generic)
        =>Reason(source,text,settings,terms,syntax).Length==0;
    internal static bool Soft(string reason)=>reason is "term-mismatch" or "untranslated-content";
    internal static bool Valid(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms,EmbeddedTextSyntax syntax,IReadOnlySet<string> skipped)
        =>Reason(source,text,settings,terms,syntax,skipped).Length==0;
    internal static bool Displayable(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms,EmbeddedTextSyntax syntax,IReadOnlySet<string> skipped)
        =>Displayable(source,text,Reason(source,text,settings,terms,syntax,skipped));
    // Readable provisional text may be displayed while the queue repairs it.
    // An unchanged foreign sentence is not a translation and cannot replace a
    // previously useful result. Valid remains the stricter completion contract.
    internal static bool Displayable(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms=null,EmbeddedTextSyntax syntax=EmbeddedTextSyntax.Generic)
    {
        return Displayable(source,text,Reason(source,text,settings,terms,syntax));
    }
    internal static bool Displayable(string source,string text,string reason)
    {
        return reason.Length==0||Soft(reason)&&
            !string.Equals(TranslationLanguagePolicy.Plain(source).Trim(),TranslationLanguagePolicy.Plain(text).Trim(),StringComparison.Ordinal);
    }
    internal static string Reason(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms,EmbeddedTextSyntax syntax,IReadOnlySet<string> skipped)
    {
        if(skipped.Count>0 && source.Contains('\n'))
        {
            var lines=source.ReplaceLineEndings("\n").Split('\n');
            var target=text.ReplaceLineEndings("\n").Split('\n');
            if(lines.Length==target.Length)
            {
                var editable=Enumerable.Range(0,lines.Length).Where(i=>lines[i]!=target[i] || !skipped.Contains(lines[i])).ToArray();
                if(editable.Length!=lines.Length)
                {
                    if(!TranslationWorkspaceStore.Valid(source,text,syntax))return "placeholder-mismatch";
                    return editable.Length==0?"":Reason(string.Join("\n",editable.Select(i=>lines[i])),
                        string.Join("\n",editable.Select(i=>target[i])),settings,terms,syntax);
                }
            }
        }
        return Reason(source,text,settings,terms,syntax);
    }
    internal static string Reason(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms=null,EmbeddedTextSyntax syntax=EmbeddedTextSyntax.Generic)
    {
        if(GameBrandNames.Keep(source,settings))return source==text?"":"protected-term-mismatch";
        using var analysis=new TranslationAnalysisScope();
        if(!TranslationWorkspaceStore.Valid(source,text,syntax))
        {
            // Assess the same recoverable automatic form used by native
            // and prepared caches. Manual edits and provider responses have
            // their own strict token checks before they reach this path.
            var projected=RpgLegacyParameters.Read(source,text,syntax);
            if(projected==text)return "placeholder-mismatch";
            text=projected;
        }
        if(!GameTranslationLiterals.NumbersPreserved(source,text,settings,syntax))return "numeric-mismatch";
        if(!GameTranslationLiterals.IdentityPreserved(source,text,terms??settings.RequestTerms,syntax))return "protected-term-mismatch";
        if(!SocialDisplayLabel.Preserved(source,text))return "protected-term-mismatch";
        var glossary=terms??settings.RequestTerms;
        if(SocialDisplayLabel.Resolve(source,settings,glossary) is {} label&&TranslationGlossary.Exact(source,glossary)==null)
        {
            if(label!=text)return "term-mismatch";
            if(!IntroducesWrongScript(source,text,settings,glossary))return "";
        }
        if(SkillLabelContext.NeedsReview(source,text,settings,glossary))return "untranslated-content";
        // Requests protect each engine's control syntax before translation. Check
        // that same visible projection after restoring it: code such as Ren'Py
        // [decorate('ordinary words')] must stay exact, not become a demand to
        // translate a function argument. Its rendered output is a separate source.
        // Validate original codes above, so this never hides altered/missing tokens.
        string visibleSource=GameTranslationLiterals.Visible(source,syntax);
        string visibleText=GameTranslationLiterals.Visible(text,syntax);
        if(!TranslationLanguagePolicy.MenuNamesPreserved(visibleSource,visibleText))return "menu-name-mismatch";
        if(!TranslationLanguageSpans.Preserved(visibleSource,visibleText,settings))return "language-boundary";
        if(TranslationLanguagePolicy.Canonical(settings.TargetLanguage)=="zh"&&TranslationLanguagePolicy.ShouldTranslate(visibleSource,settings)
            &&ClockDisplayTemplate.TrySource(visibleSource.Trim(),out _)&&visibleSource.Trim()==visibleText.Trim()
            &&!((terms??settings.RequestTerms) is {} clockTerms&&TranslationGlossary.IdentityCovers(source,clockTerms)))return "untranslated-content";
        if(IntroducesWrongScript(visibleSource,visibleText,settings,terms))return "target-script-mismatch";
        // Machine explanations are not game text. Do not reject the same words
        // when they were already authored in the source or entered manually.
        string trimmed=visibleText.TrimStart();
        if(!visibleSource.TrimStart().StartsWith("```")&&trimmed.StartsWith("```"))return "nontranslation-output";
        const string introduction=@"^(?:here(?:'s| is) (?:the |your )?translation\s*[:：]|(?:translation|translated text|译文|翻译结果|以下是翻译|这是翻译)\s*[:：]|(?:sorry[,，]?\s*)?I (?:cannot|can't|am unable to) (?:translate|assist|help)\b|(?:抱歉[，,。]?\s*)?(?:我无法|我不能)(?:翻译|协助|帮助))";
        if(Regex.IsMatch(trimmed,introduction,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
            &&!Regex.IsMatch(visibleSource.TrimStart(),introduction,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return "nontranslation-output";
        if(syntax==EmbeddedTextSyntax.Generic&&EmbeddedTextContinuity.HasFormatArtifact(source,text))return "format-artifact";
        if(OnlyChangedNames(visibleSource,visibleText,settings,terms??settings.RequestTerms))return "untranslated-prose";

        if(TranslationLanguageSpans.UnchangedEligibleText(visibleSource,visibleText,settings,terms:terms))return "untranslated-content";
        if(TranslationLanguageSpans.ResidualJapanese(source,text,settings,terms??settings.RequestTerms,syntax))return "untranslated-content";
        if(!FusionConfiguration.NormalizeLanguage(settings.TargetLanguage).StartsWith("zh",StringComparison.OrdinalIgnoreCase))return "";
        if(syntax==EmbeddedTextSyntax.Rpg)
            foreach(Match effect in Regex.Matches(source,@"(?:\\|\x1b)(?i:SHAKE|WAVE|SLIDE|CIRCLE)(?:<[^>\r\n]{0,160}>)?(?<word>[a-z]{2,})(?![A-Za-z])"))
            {
                string word=effect.Groups["word"].Value;
                if(terms is not null&&terms.Any(p=>p.Key.Equals(word,StringComparison.OrdinalIgnoreCase)&&p.Value.Contains(word,StringComparison.OrdinalIgnoreCase)))continue;
                // Older code protected the letters following an effect command
                // as part of that command. Retry only affected automatic entries.
                if(text.Contains(effect.Value,StringComparison.Ordinal))return "untranslated-content";
            }
        foreach(Match match in Stammer.Matches(visibleSource))
        {
            string word=match.Groups["word"].Value;
            if(char.ToLowerInvariant(match.Groups["first"].Value[0])!=word[0])continue;
            if(terms is not null&&terms.Any(p=>p.Key.Equals(word,StringComparison.OrdinalIgnoreCase)&&p.Value.Contains(word,StringComparison.OrdinalIgnoreCase)))continue;
            if(visibleText.Contains(match.Value,StringComparison.OrdinalIgnoreCase))return "untranslated-content";
        }
        return "";
    }

    internal static bool OnlyChangedNames(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms)
    {
        if(terms==null||source==text||!FusionConfiguration.NormalizeLanguage(settings.TargetLanguage).StartsWith("zh",StringComparison.OrdinalIgnoreCase))return false;
        if(SocialDisplayLabel.Resolve(source,settings,terms)==text)return false;
        if(!Regex.IsMatch(text,@"[A-Za-z]")||!Regex.IsMatch(text,@"[\u3400-\u9fff]"))return false;
        bool replaced=false;
        foreach(var p in terms.Where(p=>p.Key!=p.Value&&p.Value.Length>0&&text.Contains(p.Value,StringComparison.Ordinal)&&Regex.IsMatch(source,@"(?<![\p{L}\p{N}_])"+Regex.Escape(p.Key)+@"(?![\p{L}\p{N}_])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).OrderByDescending(p=>p.Key.Length)){
            if(!text.Contains(p.Value,StringComparison.Ordinal))continue;
            source=Regex.Replace(source,@"(?<![\p{L}\p{N}_])"+Regex.Escape(p.Key)+@"(?![\p{L}\p{N}_])"," ",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            text=text.Replace(p.Value," ",StringComparison.Ordinal);replaced=true;
        }
        if(!replaced)return false;
        var a=Regex.Matches(source,@"\b[a-zA-Z]+(?:'[a-zA-Z]+)?\b").Select(m=>m.Value.ToLowerInvariant()).ToArray();
        var b=Regex.Matches(text,@"\b[a-zA-Z]+(?:'[a-zA-Z]+)?\b").Select(m=>m.Value.ToLowerInvariant());
        if(a.Length==0||!a.SequenceEqual(b)||Regex.IsMatch(text,@"[\u3400-\u9fff]"))return false;
        // A short greeting or instruction can be an entire line. Standalone initials,
        // identifiers and a second untranslated proper name are insufficient evidence.
        return a.Length>=4||Regex.IsMatch(source,@"\b(?:i|you|we|they|he|she|my|the|is|are|do|go|say|stay|stop|come|here|help|hello|hi|hey|bye|goodbye|thanks|thank|please|wait|yes|no|love|look|run|listen|sorry|welcome)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
            ||a.Length>=2&&Regex.IsMatch(source,@"(?<![A-Za-z])[a-z]{2,}\b");
    }
    // This is a wrong-output guard, not a new source-language detector. Unknown
    // Latin prose must remain eligible, but a Latin target must not accept a
    // entirely non-Latin CJK/Hangul/Cyrillic response to it. Existing mixed text
    // and explicit glossary spellings remain authoritative.
    internal static bool IntroducesWrongScript(string source,string text,ApiSettings settings,IReadOnlyDictionary<string,string>? terms=null)
    {
        if(TranslationLanguagePolicy.Canonical(settings.TargetLanguage) is not ("en" or "fr" or "de" or "es" or "pt"))return false;
        string original=TranslationLanguagePolicy.Plain(source),translated=TranslationLanguagePolicy.Plain(text);
        if(terms is not null)
            foreach(var term in terms)
                if(term.Key.Length>0&&term.Value.Length>0&&source.Contains(term.Key,StringComparison.OrdinalIgnoreCase))
                    translated=translated.Replace(term.Value,"",StringComparison.Ordinal);
        static int Script(char c)=>c switch
        {
            >= '\u3400' and <= '\u9fff'=>1,
            >= '\u3040' and <= '\u30ff' or >= '\uff66' and <= '\uff9d'=>2,
            >= '\uac00' and <= '\ud7af' or >= '\u1100' and <= '\u11ff'=>3,
            >= '\u0400' and <= '\u052f'=>4,
            _=>0
        };
        var originalScripts=original.Select(Script).Where(s=>s!=0).ToHashSet();
        int introduced=translated.Count(c=>char.IsLetter(c)&&Script(c) is var script&&script!=0&&!originalScripts.Contains(script));
        bool latin=translated.Any(c=>c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '\u00c0' and <= '\u024f');
        return introduced>=2&&!latin;
    }
}
