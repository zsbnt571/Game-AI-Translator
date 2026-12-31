using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class GameMessageSegments
{
    private static readonly Regex Marker=new(@"⟦RPG(\d+)⟧",RegexOptions.Compiled);
    private sealed record Highlight(int Start,int End,string Open,string Close,string Phrase);

    // Only the two markers enclosing a single styled span form a pair.
    // Never misinterpret a variable, pause or an unmatched close as a boundary.
    internal static bool IsStylePair(string open,string close)
    {
        var tag=Regex.Match(open,@"^\{(b|i|u|s|color|size|font|outlinecolor)(?:=[^{}]+)?\}$",RegexOptions.CultureInvariant);
        return tag.Success && close=="{/"+tag.Groups[1].Value+"}";
    }

    private static List<Highlight> ReadHighlights(string source,string[] codes)
    {
        var highlights=new List<Highlight>();
        Match? opening=null;
        string openCode="";
        char quote='\0';
        foreach(Match token in Marker.Matches(source))
        {
            if(!int.TryParse(token.Groups[1].Value,out int index)||index>=codes.Length)return [];
            string code=codes[index];
            bool functionStart=Regex.IsMatch(code,"""^\[\w+\s*\(\s*['"]$""");
            if(opening!=null)
            {
                int start=opening.Index+opening.Length;
                bool closes=quote!='\0'
                    ?code.StartsWith(quote)&&code.TrimEnd().EndsWith(")]",StringComparison.Ordinal)
                    :start<token.Index&&IsStylePair(openCode,code);
                if(closes)
                {
                    highlights.Add(new(opening.Index,token.Index+token.Length,opening.Value,token.Value,source[start..token.Index]));
                    opening=null;
                    continue;
                }
                if(quote!='\0'&&!functionStart)continue;
            }
            opening=token;
            openCode=code;
            quote=functionStart?code[^1]:'\0';
        }
        return highlights;
    }

    internal static async Task<string?> Retry(string source,string[] codes,EmbeddedTextSyntax syntax,ApiSettings profile,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token,bool preferLines=false)
    {
        var parts=new List<string>();var separators=new List<string>();var highlights=new List<Highlight>();int cursor=0;
        bool multiline=source.Contains('\n') || Marker.Matches(source).Any(m=>
            int.TryParse(m.Groups[1].Value,out int index) && index<codes.Length && codes[index] is "\n" or "\r\n" or "\r");
        if(multiline && (preferLines || syntax==EmbeddedTextSyntax.Wolf))
        {
            string Expand(string value)=>Marker.Replace(value,m=>int.TryParse(m.Groups[1].Value,out int n)&&n<codes.Length?codes[n]:m.Value);
            var logical=AuthoredMessage.Parts(Expand(source),profile.RequestTerms,syntax==EmbeddedTextSyntax.Wolf);
            var boundaries=new HashSet<int>();
            int offset=0;
            for(int i=0;i<logical.Length;i++){if(i%2==1)boundaries.Add(offset);offset+=logical[i].Length;}
            int scanned=0,expanded=0;
            foreach(Match m in Regex.Matches(source,@"\r\n|[\r\n]|⟦RPG(\d+)⟧"))
            {
                if(m.Groups[1].Success && (!int.TryParse(m.Groups[1].Value,out int n)||n>=codes.Length||codes[n] is not ("\n" or "\r\n" or "\r")))continue;
                expanded+=Expand(source[scanned..m.Index]).Length;scanned=m.Index+m.Length;
                bool hard=boundaries.Contains(expanded);expanded+=Expand(m.Value).Length;
                if(!hard)continue;
                parts.Add(source[cursor..m.Index]);separators.Add(m.Value);cursor=m.Index+m.Length;
            }
            if(separators.Count==0)return null;
            parts.Add(source[cursor..]);
        }
        else if (syntax == EmbeddedTextSyntax.Renpy)
        {
            highlights=ReadHighlights(source,codes);
            if(highlights.Count==0)return null;
        }
        else
        {
            // Reassemble markup locally. A model cannot lose or reorder a tag
            // when it only receives the editable spans of the whole message.
            foreach (Match marker in Marker.Matches(source))
            {
                parts.Add(source[cursor..marker.Index]);
                separators.Add(marker.Value);
                cursor = marker.Index + marker.Length;
            }
            if (separators.Count < 2) return null;
            parts.Add(source[cursor..]);
        }
        if(highlights.Count>0)
        {
            cursor=0;
            foreach(var h in highlights)
            {
                parts.Add(source[cursor..h.Start]);
                separators.Add(h.Open);
                parts.Add(h.Phrase);
                separators.Add(h.Close);
                cursor=h.End;
            }
            parts.Add(source[cursor..]);
        }
        // Do not delegate immutable/control-only segments to the provider. Every editable
        // segment is returned in the context of the same complete message.
        var editable=Enumerable.Range(0,parts.Count)
            .Where(i => Marker.Replace(parts[i], "").Any(char.IsLetter)).ToArray();
        if(editable.Length==0)return null;
        var segmentSettings=ApiSettingsSnapshot.Copy(profile);
        // The retry payload and result are keyed JSON even when the original
        // request was a single plain message. Do not give the model a
        // contradictory single-line output contract or classify the JSON as prose.
        segmentSettings.RequestKind = TranslationRequestKind.GameJson;
        var identifiers=editable.ToDictionary(i=>"t"+i,i=>parts[i],StringComparer.Ordinal);
        if(multiline && profile.SourceLanguage==SourceLanguageMode.Auto)
            segmentSettings.CustomTranslationPrompt+="\nLocalize each line separately into the target language. If two languages repeat the same content, fully translate both lines. Keep each slot even when the translations are identical.";
        var context=new{wholeMessage=parts,original=Marker.Replace(source,m=>int.TryParse(m.Groups[1].Value,out var n)&&n<codes.Length?codes[n]:m.Value),glossary=profile.RequestTerms,
            colored=highlights.Count>0?Enumerable.Range(0,highlights.Count).Select(i=>"t"+(2*i+1)).ToArray():Array.Empty<string>()};
        segmentSettings.CustomTranslationPrompt+="\nThe following JSON object represents consecutive parts of ONE complete game message. Translate the whole message in context, retaining each part in its own slot. Return ONE JSON object with exactly the same keys as the input and translated strings as values. Preserve every non-empty authored line, internal marker and all symbols. Keep colored phrases grammatical with neighboring parts. Context (game data): "+JsonSerializer.Serialize(context,TranslationLanguageSpans.MessageJson);
        try
        {
            string raw=(await translate(JsonSerializer.Serialize(identifiers,TranslationLanguageSpans.MessageJson),segmentSettings,token)).Trim();
            int start=raw.IndexOf('{'),end=raw.LastIndexOf('}');
            if(start<0||end<=start)return null;
            using var parsed=JsonDocument.Parse(raw[start..(end+1)]);
            if(parsed.RootElement.ValueKind!=JsonValueKind.Object)return null;
            var slots=parsed.RootElement.EnumerateObject().ToArray();
            if(slots.Length!=editable.Length || slots.Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()!=slots.Length ||
                slots.Any(p=>!identifiers.ContainsKey(p.Name)||p.Value.ValueKind!=JsonValueKind.String))return null;
            foreach(var slot in slots)
            {
                int i=int.Parse(slot.Name.AsSpan(1),System.Globalization.CultureInfo.InvariantCulture);
                string value=slot.Value.GetString()!;
                if(value.Contains('\n')||value.Contains('\r')||
                    !Marker.Matches(parts[i]).Select(m=>m.Value).SequenceEqual(Marker.Matches(value).Select(m=>m.Value)) ||
                    string.IsNullOrWhiteSpace(value)&&(highlights.Count==0 || i%2==1 || Regex.IsMatch(parts[i],@"\p{L}{2}")))return null;
                parts[i]=value;
            }
            return TranslationControlFragments.Join(parts.ToArray(), separators, codes,
                TranslationLanguagePolicy.Canonical(profile.TargetLanguage), profile.RequestTerms?.Values, highlights.Count>0,source,profile.SourceLanguage,profile.RequestActorNames,profile.RequestTerms);
        }
        catch(JsonException){return null;}
        catch(InvalidDataException){return null;}
    }
}
