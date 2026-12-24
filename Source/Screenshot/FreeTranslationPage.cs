using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class FreeTranslationPage
{
    internal static readonly Regex Break = new(@"\r\n|[\r\n]",RegexOptions.CultureInvariant);
    private sealed record Slot(int Start,int Length,string Value,bool Ordered,bool Local=false);
    private sealed record Line(string Source,string Input,List<Slot> Slots,List<string> Keys);

    // Null rows are recovered by the original per-line translator. Markers are numbered
    // across the page, so a marker moved to a different row invalidates both sides.
    internal static async Task<string?[]?> Try(string original,string[] codes,ApiSettings settings,
        IReadOnlyDictionary<string,string> terms,string target,bool bing,Func<string,Task<string>> send)
    {
        string prefix="FQX";
        while(original.Contains(prefix,StringComparison.OrdinalIgnoreCase))prefix+="X";
        var anchors=new Regex(Regex.Escape(prefix)+@"[0-9]+XQF",RegexOptions.CultureInvariant);
        var keys=new Dictionary<string,Slot>(StringComparer.Ordinal);
        var lines=new List<Line>();
        foreach(string source in Break.Split(original))
        {
            var slots=new List<Slot>();
            bool Free(int at,int length)=>!slots.Any(p=>at<p.Start+p.Length&&p.Start<at+length);
            foreach(string literal in TranslationLanguageSpans.Required(source,settings).Where(x=>x.Length>0).OrderByDescending(x=>x.Length))
                for(int start=0,at;(at=source.IndexOf(literal,start,StringComparison.Ordinal))>=0;start=at+literal.Length)
                    if(Free(at,literal.Length))slots.Add(new(at,literal.Length,literal,true,true));
            var tokens=TranslationControlFragments.Marker.Matches(source);
            foreach(Match m in tokens)
                if(Free(m.Index,m.Length))slots.Add(new(m.Index,m.Length,m.Value,!TranslationControlFragments.CanReorder(m.Value,codes)));
            foreach(var hit in FreeGlossaryMatches.Find(source,terms))
                if(Free(hit.Start,hit.Length))slots.Add(new(hit.Start,hit.Length,hit.Target,false));
            slots.Sort((a,b)=>a.Start.CompareTo(b.Start));
            bool pad=bing&&tokens.Count>1&&tokens.All(m=>int.TryParse(m.Groups[1].Value,out int n)&&n<codes.Length&&Regex.IsMatch(codes[n],@"^[\\\x1b][cC]\[\d+\]$"));
            var input=new StringBuilder();
            List<string> lineKeys=[];
            int end=0;
            foreach(var slot in slots)
            {
                input.Append(source,end,slot.Start-end);
                string key=prefix+keys.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)+"XQF";
                keys.Add(key,slot);lineKeys.Add(key);
                bool padded=pad&&TranslationControlFragments.Marker.IsMatch(slot.Value);
                if(padded)input.Append(' ');
                input.Append(key);
                if(padded)input.Append(' ');
                end=slot.Start+slot.Length;
            }
            input.Append(source.AsSpan(end));lines.Add(new(source,input.ToString(),slots,lineKeys));
        }
        string wire=string.Join("\n",lines.Select(l=>l.Input));
        if(wire.Length>750||!anchors.Replace(wire,"").EnumerateRunes().Any(Rune.IsLetter))return null;
        var reply=Break.Split(await send(wire).ConfigureAwait(false));
        var result=new string?[lines.Count];
        if(reply.Length!=lines.Count)return result;
        var occurrences=reply.SelectMany(r=>anchors.Matches(r).Select(m=>m.Value)).ToLookup(x=>x,StringComparer.Ordinal);
        for(int i=0;i<lines.Count;i++)
        {
            var line=lines[i];var answer=reply[i].Trim();
            if(line.Source.Trim().Length==0){if(answer.Length==0)result[i]=line.Source;continue;}
            var found=anchors.Matches(answer).Select(m=>m.Value).ToArray();
            if(answer.Length==0||found.Length!=line.Keys.Count||line.Keys.Any(k=>occurrences[k].Count()!=1)||
                found.Except(line.Keys,StringComparer.Ordinal).Any()||
                anchors.Replace(answer,"").Contains(prefix,StringComparison.OrdinalIgnoreCase)||TranslationControlFragments.Marker.IsMatch(answer)||
                !line.Keys.Where(k=>keys[k].Ordered).SequenceEqual(found.Where(k=>keys[k].Ordered)))continue;
            if(answer.Equals(line.Input.Trim(),StringComparison.OrdinalIgnoreCase)&&anchors.Replace(answer,"").EnumerateRunes().Any(Rune.IsLetter))continue;
            // A local-only field cannot cross a sentence boundary or turn from a
            // prefix/suffix into an interior field in the returned line.
            bool LocalFits(string k)
            {
                int a=line.Input.IndexOf(k,StringComparison.Ordinal), b=answer.IndexOf(k,StringComparison.Ordinal);
                return string.IsNullOrWhiteSpace(line.Input[..a])==string.IsNullOrWhiteSpace(answer[..b])&&
                    string.IsNullOrWhiteSpace(line.Input[(a+k.Length)..])==string.IsNullOrWhiteSpace(answer[(b+k.Length)..])&&
                    TranslationOutputText.Sentences(line.Input[..a]).Length==TranslationOutputText.Sentences(answer[..b]).Length;
            }
            if(line.Keys.Any(k=>keys[k].Local&&!LocalFits(k)))continue;
            string restored=anchors.Replace(answer,m=>keys[m.Value].Value);
            var sentences=TranslationOutputText.Sentences(line.Source);
            var pauses=new List<(int Boundary,string Marker)>();
            for(int n=1;n<sentences.Length;n++)
            {
                var m=TranslationControlFragments.Marker.Match(sentences[n]);
                if(m.Success&&m.Index==0&&int.TryParse(m.Groups[1].Value,out int index)&&index<codes.Length&&
                    codes[index].Length==2&&codes[index][0] is ('\\' or '\x1b')&&codes[index][1] is ('.' or '|'))pauses.Add((n,m.Value));
            }
            if(pauses.Count>0)
            {
                foreach(var pause in pauses){
                    int at=restored.IndexOf(pause.Marker,StringComparison.Ordinal);
                    if(at<0)break;
                    string right=restored[(at+pause.Marker.Length)..];
                    restored=restored[..at]+(at>0&&restored[at-1]==' '?right.TrimStart(' '):right);
                }
                var translated=TranslationOutputText.Sentences(restored);
                if(translated.Length!=sentences.Length)continue;
                foreach(var pause in pauses){
                    string before=translated[pause.Boundary-1], trimmed=before.TrimEnd();
                    translated[pause.Boundary-1]=trimmed+pause.Marker+before[trimmed.Length..];
                }
                restored=string.Concat(translated);
            }
            restored=TranslationControlFragments.CleanControlSpacing(restored,line.Source,codes,target,settings.SourceLanguage,settings.RequestActorNames,terms);
            restored=TranslationOutputText.CleanNameSpacing(restored,target,line.Slots.Where(s=>!s.Local&&!TranslationControlFragments.Marker.IsMatch(s.Value)).Select(s=>s.Value));
            restored=TranslationOutputText.CleanPassageSpacing(line.Source,TranslationOutputText.WithoutIntroducedFormat(line.Source,restored),target);
            result[i]=line.Source[..(line.Source.Length-line.Source.TrimStart().Length)] + restored + line.Source[line.Source.TrimEnd().Length..];
        }
        return result;
    }
}
