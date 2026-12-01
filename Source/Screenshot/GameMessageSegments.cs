using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class GameMessageSegments
{
    private static readonly Regex Marker=new(@"⟦RPG(\d+)⟧",RegexOptions.Compiled);
    private sealed record Highlight(int Start,int End,string Open,string Close,string Phrase);

    private static List<Highlight> ReadHighlights(string source,string[] codes)
    {
        var highlights=new List<Highlight>();
        Match? opening=null;
        char quote='\0';
        foreach(Match token in Marker.Matches(source))
        {
            if(!int.TryParse(token.Groups[1].Value,out int index)||index>=codes.Length)continue;
            string code=codes[index];
            if(Regex.IsMatch(code,"""^\[\w+\s*\(\s*['"]$"""))
            {
                opening=token;
                quote=code[^1];
            }
            else if(opening!=null && code.StartsWith(quote) && code.TrimEnd().EndsWith(")]",StringComparison.Ordinal))
            {
                int start=opening.Index+opening.Length;
                highlights.Add(new(opening.Index,token.Index+token.Length,opening.Value,token.Value,source[start..token.Index]));
                opening=null;
            }
        }
        return highlights;
    }

    internal static async Task<string?> Retry(string source,string[] codes,EmbeddedTextSyntax syntax,ApiSettings profile,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token)
    {
        var parts=new List<string>();var separators=new List<string>();var highlights=new List<Highlight>();int cursor=0;
        if(syntax==EmbeddedTextSyntax.Wolf)
        {
            foreach(Match m in Marker.Matches(source))
            {
                if(!int.TryParse(m.Groups[1].Value,out int n)||n>=codes.Length||codes[n] is not ("\n" or "\r\n" or "\r"))continue;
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
        segmentSettings.RequestKind=TranslationRequestKind.GameText;
        var identifiers=editable.ToDictionary(i=>"t"+i,i=>parts[i],StringComparer.Ordinal);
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
            return string.Concat(parts.Select((v,i)=>v+(i<separators.Count?separators[i]:"")));
        }
        catch(JsonException){return null;}
        catch(InvalidDataException){return null;}
    }
}
