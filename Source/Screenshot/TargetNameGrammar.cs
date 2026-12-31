using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TargetNameGrammar
{
    internal const string PendingIssue="name-grammar-review";

    internal static string Language(string? locale) =>
        FusionConfiguration.NormalizeLanguage(locale).Split('-', '_')[0].ToLowerInvariant();

    internal static bool IsSpelling(string value, string? locale)
    {
        return Language(locale) switch
        {
            "zh" => TranslationNameSafety.Chinese(value),
            "ja" => Regex.IsMatch(value, @"[\u3041-\u3096\u30A1-\u30FA\uFF66-\uFF9D\u3400-\u9FFF]"),
            "ko" => Regex.IsMatch(value, @"[\u1100-\u11FF\u3131-\u318E\uAC00-\uD7A3\u3400-\u9FFF]"),
            "ru" => Regex.IsMatch(value, @"[\u0400-\u052F]"),
            "en" or "de" or "es" or "fr" or "pl" or "pt" => Regex.IsMatch(value, @"[A-Za-z\u00C0-\u024F\u1E00-\u1EFF]"),
            _ => false
        };
    }

    private static readonly (string Closed,string Open)[] KoreanParticles =
        [("이랑","랑"),("으로","로"),("은","는"),("이","가"),("을","를"),("과","와")];

    private static readonly (string Closed,string Open)[] ControlPairs=[("이었다","였다"),("이다","다"),("이에요","예요"),("이야","야"),..KoreanParticles];
    private static bool FinalConsonant(string spelling,out int final)
    {
        char last = spelling.Length > 0 ? spelling[^1] : default;
        final = last is >= '\uAC00' and <= '\uD7A3' ? (last-'\uAC00') % 28 : -1;
        return final >= 0;
    }

    private static readonly string ParticlePattern = "(?:" + string.Join("|", KoreanParticles
        .SelectMany(p => new[]{p.Closed,p.Open}).OrderByDescending(p => p.Length)) + @")(?![\p{L}\p{M}\p{N}_])";
    private static readonly Regex LeadingParticle = new("^" + ParticlePattern, RegexOptions.CultureInvariant);

    private static readonly string RecognizedParticles = string.Join("|",KoreanParticles.SelectMany(x=>new[]{x.Closed,x.Open}).Concat(["인가","인가요","이야","야","입니다","예요","이에요","에서","에게","의","에","도","만"]));
    private static readonly Regex ControlParticle = new("^(?:" + RecognizedParticles + @")(?![\p{L}\p{M}\p{N}_])", RegexOptions.CultureInvariant);
    // 다 also means "all". Only the terminal copula is attached to its noun.
    private static readonly Regex TerminalCopula = new(
        """^[ \t]*(이었다|였다|이다|다)(?=[.!?…。！？"'“”‘’«»「」『』\r\n]|\z)""", RegexOptions.CultureInvariant);

    internal static bool HasTerminalCopula(string right, bool terminalAfterPart) =>
        MatchTerminalCopula(right, terminalAfterPart).Success;

    private static Match MatchTerminalCopula(string right, bool terminalAfterPart)
    {
        var match = TerminalCopula.Match(right);
        return match.Success && (match.Length < right.Length || terminalAfterPart) ? match : Match.Empty;
    }

    internal static bool StartsWithControlParticle(string text) => ControlParticle.IsMatch(text);

    private static string InflectParticle(string name, string written)
    {
        if (!FinalConsonant(name, out int final)) return written;
        var pair = ControlPairs.First(p => written == p.Closed || written == p.Open);
        return final != 0 && !(pair.Closed == "으로" && final == 8) ? pair.Closed : pair.Open;
    }

    internal static string AfterControl(string name,string right, bool wordControl, bool terminalAfterPart)
    {
        var copula = MatchTerminalCopula(right, terminalAfterPart);
        if (copula.Success && (name.Length > 0 || wordControl))
        {
            string written = copula.Groups[1].Value;
            return (name.Length == 0 ? written : InflectParticle(name.TrimEnd(), written)) + right[copula.Length..];
        }
        var match=ControlParticle.Match(right);
        return name.Length>0&&match.Success&&ControlPairs.Any(p=>p.Closed==match.Value||p.Open==match.Value) ? InflectParticle(name,match.Value)+right[match.Length..] : right;
    }

    internal static bool TryJoinKoreanParticle(System.Text.StringBuilder left, string right,
        IEnumerable<string> names, out string fragment)
    {
        fragment = right;
        var particle = LeadingParticle.Match(right);
        if (!particle.Success) return false;
        string prefix = left.ToString();
        var name = names.FirstOrDefault(n => n.Length > 0 && prefix.EndsWith(n, StringComparison.Ordinal));
        if (name == null) return false;
        fragment = InflectParticle(name, particle.Value) + right[particle.Length..];
        return true;
    }

    internal static string FixKoreanParticles(string text,string namePattern)
    {
        return Regex.Replace(text, "(" + namePattern + @")[ \t]*(" + ParticlePattern + ")", m =>
        {
            string name = m.Groups[1].Value;
            return FinalConsonant(name, out _) ? name + InflectParticle(name, m.Groups[2].Value) : m.Value;
        });
    }

    // Recognition only. Changing existing, saved names still uses the conservative edit rules below.
    internal static int CountInNewTranslation(string text, string name, string locale)
    {
        if (name.Length == 0) return 0;
        string lang = Language(locale);
        var forms = Forms(name,locale).ToList();
        if (lang == "ru" && Regex.IsMatch(name,@"^[\p{IsCyrillic}-]+$"))
        {
            string stem = name[..^1];
            if ("бвгджзклмнпрстфхцчшщ".Contains(char.ToLowerInvariant(name[^1])))
                forms.AddRange(new[]{"а","у","е","ом","ем"}.Select(s => name+s));
            else if ("йь".Contains(name[^1])) forms.AddRange(new[]{"я","ю","е","ем","и","ью"}.Select(s => stem+s));
            else if (name.EndsWith("ия",StringComparison.OrdinalIgnoreCase)) forms.AddRange(new[]{"и","ю","ей","ею"}.Select(s => stem+s));
        }
        if (lang == "de") forms.Add(name + (Regex.IsMatch(name,@"(?:s|ß|x|z)$",RegexOptions.IgnoreCase) ? "’" : "s"));
        if (lang is "zh" or "ja") return Regex.Matches(text,Regex.Escape(name)).Count;
        return Regex.Matches(text,string.Join("|",forms.Distinct().OrderByDescending(f => f.Length).Select(f => Pattern(f,lang))),RegexOptions.CultureInvariant).Count;
    }

    private static string[] RussianForms(string name)
    {
        // Only productive feminine endings; other declensions need sentence context.
        if (name.Length < 2 || !Regex.IsMatch(name, @"^[\p{IsCyrillic}-]+$")) return [name];
        string stem = name[..^1];
        return name[^1] switch
        {
            'а' => [name,stem+("гкхжчшщ".Contains(stem[^1])?"и":"ы"),stem+"е",stem+"у",stem+"ой",stem+"ою"],
            'я' when !name.EndsWith("ия",StringComparison.OrdinalIgnoreCase) =>
                [name,stem+"и",stem+"е",stem+"ю",stem+"ей",stem+"ею"],
            _ => [name]
        };
    }

    internal static string[] Forms(string name,string? locale) =>
        Language(locale) switch {"ru"=>RussianForms(name),"pl"=>PolishForms(name),_=>[name]};

    private static string[] PolishForms(string name)
    {
        if(name.Length<2 || !Regex.IsMatch(name,@"^[A-Za-zĄĆĘŁŃÓŚŹŻąćęłńóśźż-]+$"))return [name];
        string stem=name[..^1];
        if(name.EndsWith("ia",StringComparison.OrdinalIgnoreCase))
            return [name,stem+"i",stem+"ę",stem+"ą",stem+"o"];
        if(name.EndsWith("a",StringComparison.OrdinalIgnoreCase))
            return [name,stem+"y",stem+"i",stem+"ie",stem+"ze",stem+"ę",stem+"ą",stem+"o"];
        string masculine=name.EndsWith("ek",StringComparison.OrdinalIgnoreCase)?name[..^2]+"k":
            name.EndsWith("o",StringComparison.OrdinalIgnoreCase)?stem:name;
        return [name,masculine+"a",masculine+"owi",masculine+"em",masculine+"iem",masculine+"ie",masculine+"u"];
    }

    private static string Pattern(string spelling,string lang)
    {
        if (lang != "ko") return TranslationGlossary.PatternFor(spelling);
        return @"(?<![\p{L}\p{M}\p{N}_])"+Regex.Escape(spelling)+
            "(?=(?:"+RecognizedParticles+@")?(?![\p{L}\p{M}\p{N}_]))";
    }

    internal static int Count(string text,string name,string? locale)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        if (Language(locale) == "zh") return Regex.Matches(text,Regex.Escape(name)).Count;
        return Forms(name,locale).Distinct(StringComparer.Ordinal)
            .Sum(f=>Regex.Matches(text,Pattern(f,Language(locale)),RegexOptions.CultureInvariant).Count);
    }

    // Called on visible, protected text only. Uncertain edits are atomic per sentence.
    internal static string Change(string source,string text,EmbeddedTextSyntax syntax,string key,string previous,
        string next,string locale,out bool pending)
    {
        pending=false;
        if (previous==next || previous.Length==0 || next.Length==0) return text;
        string lang=Language(locale);
        var original=TranslationNameBody.Editable(source,syntax);
        var sourceForms=TranslationGlossary.Inflections(key).Prepend(key).OrderByDescending(x=>x.Length);
        int expected=Regex.Matches(original,string.Join("|",sourceForms.Select(TranslationGlossary.PatternFor)),
            RegexOptions.CultureInvariant).Count;
        if(expected==0)return text;
        string visible=TranslationNameBody.Editable(text,syntax);
        if (Count(visible,next,lang)==expected && Count(visible,previous,lang)==0) return text;
        var from=Forms(previous,lang); var to=Forms(next,lang);
        bool germanPossessive=lang=="de" && Regex.IsMatch(original,TranslationGlossary.PatternFor(key)+@"['’]s\b",RegexOptions.CultureInvariant) &&
            Regex.IsMatch(previous,@"^\p{Lu}\p{Ll}{1,48}$") && Regex.IsMatch(next,@"^\p{Lu}\p{Ll}{1,48}$");
        if(germanPossessive)
        {
            string Genitive(string s)=>Regex.IsMatch(s,@"(?:s|ß|x|z|tz)$",RegexOptions.IgnoreCase)?s+"’":s+"s";
            from=[previous,Genitive(previous)];to=[next,Genitive(next)];
        }
        string pattern=string.Join("|",from.Distinct().OrderByDescending(x=>x.Length).Select(x=>Pattern(x,lang)));
        bool unsure=false; int replaced=0;
        string candidate=TranslationNameBody.Transform(text,syntax,part=>
        {
            var edits=new System.Text.StringBuilder(part);
            foreach(Match hit in Regex.Matches(part,pattern,RegexOptions.CultureInvariant).Reverse())
            {
                string before=part[..hit.Index], tail=part[(hit.Index+hit.Length)..];
                int index=Array.IndexOf(from,hit.Value);
                if (index>=to.Length || (lang=="ru" && index>0 && from.Length!=to.Length))
                { unsure=true;continue; }
                // An isolated Han spelling can also be part of an unrelated compound.
                if (lang=="ja" && Regex.IsMatch(hit.Value,@"^[\u3400-\u9FFF]+$") &&
                    ((before.Length>0 && Regex.IsMatch(before[^1].ToString(),@"[\u3400-\u9FFF]")) ||
                     (tail.Length>0 && Regex.IsMatch(tail[0].ToString(),@"[\u3400-\u9FFF]"))))
                { unsure=true;continue; }
                if (lang=="ru" && from.Length==1 && to.Length>1 &&
                    !string.Equals(original.Trim(),key,StringComparison.Ordinal) && !Regex.IsMatch(tail,@"^\s*[,!:！：]"))
                { unsure=true;continue; }
                string replacement=to[index]; int length=hit.Length;
                int begin=hit.Index;
                if (lang=="ko")
                {
                    if (Regex.IsMatch(tail, @"^(?:인가요?|이야|야|입니다|예요|이에요)(?![\p{L}\p{M}\p{N}_])"))
                    { unsure = true; continue; }
                    foreach (var (closed,open) in KoreanParticles)
                    {
                        string? was=tail.StartsWith(closed,StringComparison.Ordinal)?closed:tail.StartsWith(open,StringComparison.Ordinal)?open:null;
                        if (was==null) continue;
                        if (!FinalConsonant(next,out int final)) { unsure=true;break; }
                        replacement+=final!=0 && !(closed=="으로" && final==8)?closed:open;
                        length+=was.Length; break;
                    }
                }
                bool frenchElision=false;
                if(lang=="fr")
                {
                    var article=Regex.Match(before,@"(?<word>\bde |\bd[’'])$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
                    if(article.Success && Regex.IsMatch(next,@"^\p{Lu}\p{Ll}+$") && !Regex.IsMatch(next,@"^[HY]",RegexOptions.IgnoreCase))
                    {
                        string prefix=Regex.IsMatch(next,@"^[aàâäæeéèêëiîïoôöœuùûü]",RegexOptions.IgnoreCase)?"d’":"de ";
                        if(char.IsUpper(article.Value[0]))prefix=char.ToUpperInvariant(prefix[0])+prefix[1..];
                        begin-=article.Length;length+=article.Length;replacement=prefix+replacement;frenchElision=true;
                    }
                }
                if (lang=="de" && (Regex.IsMatch(tail,@"^['’]") || Regex.IsMatch(before,@"\b(?:des|der|dem|den|zum|zur)\s+$",RegexOptions.IgnoreCase))
                    || lang=="fr" && !frenchElision && Regex.IsMatch(before,@"(?:\b(?:de|le|la|du|des|au|aux)\s+|\b[dl]['’])$",RegexOptions.IgnoreCase)
                    || lang=="es" && Regex.IsMatch(before,@"\b(?:al|del|el|la|los|las)\s+$",RegexOptions.IgnoreCase))
                { unsure=true;continue; }
                edits.Remove(begin,length).Insert(begin,replacement);
                replaced++;
            }
            return edits.ToString();
        });
        candidate=TranslationNameSafety.TidyName(candidate,next,[previous]);
        if (unsure || replaced+Count(visible,next,lang)!=expected ||
            TranslationNameSafety.NewRepetitionOutsideNames(source,text,candidate,[next]))
        { pending=true;return text; }
        return candidate;
    }
}
