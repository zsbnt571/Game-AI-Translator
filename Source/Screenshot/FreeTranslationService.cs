using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed class FreeTranslationService
{
    private static readonly HttpClient Google = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 2_000_000 };
    private static readonly SemaphoreSlim GoogleSlots = new(4);
    private readonly Func<string, string, string, CancellationToken, Task<string>> google, bing;
    private readonly FreeServiceTraffic traffic;
    internal FreeTranslationService() : this(GoogleTranslate, BingTranslationPage.TranslateAsync, FreeServiceTraffic.Shared) { }
    internal FreeTranslationService(Func<string, string, string, CancellationToken, Task<string>> google,
        Func<string, string, string, CancellationToken, Task<string>> bing, FreeServiceTraffic? traffic=null)
    { this.google = google; this.bing = bing; this.traffic=traffic??new(); }

    internal async Task<PlainTranslationResult> Plain(string text, ApiSettings settings, CancellationToken token)
    {
        SafeDiagnosticOutput.RegisterCredential(settings.ApiKey);
        if (settings.RequestKind == TranslationRequestKind.PlainOrScreenshot && !TranslationLanguagePolicy.NeedsProvider(text, settings))
            return new(text, 0, 0, 0);

        if (settings.RequestKind != TranslationRequestKind.GameJson)
        {
            var single = await Rows([KeyValuePair.Create("text", text)], settings, token);
            return new(single.Translations["text"], single.RequestCount, single.WaitMs, 200);
        }
        var rows = JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? throw new InvalidDataException();
        var result = await Rows(rows, settings, token);
        return new(JsonSerializer.Serialize(result.Translations), result.RequestCount, result.WaitMs, 200);
    }

    internal async Task<TranslationBatchResult> Rows(IEnumerable<KeyValuePair<string, string>> rows, ApiSettings settings, CancellationToken token)
    {
        SafeDiagnosticOutput.RegisterCredential(settings.ApiKey);
        using var lifetime = CharacterGenderEnhancementPolicy.Link(settings, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.RequestTimeoutSeconds, 30, 180)));
        var results = new Dictionary<string,string>(StringComparer.Ordinal);
        var clock = Stopwatch.StartNew();
        int requests = 0;
        bool useBing = settings.TranslationProviderKind == TranslationProviderKind.BingTranslator;
        var source = Source(settings, useBing);
        var target = Language(settings.TargetLanguage, useBing);
        var translate = useBing ? bing : google;
        var terms = settings.RequestTerms ?? TranslationLibrary.WithPacks(new(), settings).Terms;
        bool useEnvelopes=true;
        bool Eligible(string row)=>useEnvelopes && settings.RequestKind==TranslationRequestKind.GameJson && row.Length is >0 and <=80 &&
            !row.Contains("FRX",StringComparison.OrdinalIgnoreCase) && !row.Any(c=>c is '\n' or '\r' or '⟦') &&
            TranslationLanguageSpans.Required(row,settings).Length==0 && FreeGlossaryMatches.Find(row,terms).Count==0;
        static Dictionary<int,string> ReadEnvelope(string reply,string[] originals)
        {
            int count=originals.Length;
            var tagged=Regex.Matches(reply,@"FRX([0-9]+)XRF\s*",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            var collected=new Dictionary<int,string>();
            if(tagged.Count==count && reply[..tagged[0].Index].Trim().Length==0)
                for(int n=0;n<count;n++)
                {
                    var m=tagged[n];
                    if(!int.TryParse(m.Groups[1].Value,out int slot)||slot<0||slot>=count)break;
                    var value=reply[(m.Index+m.Length)..(n+1<count?tagged[n+1].Index:reply.Length)].Trim();
                    if(value.Length==0 || value.Equals(originals[slot].Trim(),StringComparison.OrdinalIgnoreCase) ||
                        value.Contains("FRX",StringComparison.OrdinalIgnoreCase) || !collected.TryAdd(slot,value)) break;
                }
            return collected;
        }
        Task<string> Dispatch(string value)=>traffic.Send(useBing,value,ct=>translate(value,source,target,ct),timeout.Token);
        try
        {
            var pending=rows.ToArray();
            for(int index=0;index<pending.Length;index++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var (id,original)=pending[index];
                if(FreeServiceTraffic.CurrentLane==FreeServiceTraffic.Lane.Background && Eligible(original))
                {
                    int count=1, length=original.Length+12;
                    while(index+count<pending.Length && count<8 && Eligible(pending[index+count].Value) &&
                        length+pending[index+count].Value.Length+12<=700)
                        length+=pending[index+count++].Value.Length+12;
                    if(count>1)
                    {
                        string input=string.Join("\n",Enumerable.Range(0,count).Select(n=>"FRX"+n+"XRF "+pending[index+n].Value));
                        requests++;
                        string reply=await Dispatch(input);
                        var collected=ReadEnvelope(reply,pending.Skip(index).Take(count).Select(p=>p.Value).ToArray());
                        if(collected.Count==count){
                            for(int n=0;n<count;n++)results.Add(pending[index+n].Key,TranslationOutputText.WithoutIntroducedFormat(pending[index+n].Value,collected[n]));
                            index+=count-1;continue;
                        }
                        // Recover individually if a service loses IDs, without trying the same envelope for every remaining row.
                        useEnvelopes=false;
                    }
                }
                // Game batches supply their own IDs and protected control codes. Keep IDs,
                // line breaks, and literal spans on this machine.
                var spans = TranslationLanguageSpans.Required(original, settings);
                var codes = settings.RequestControlCodes?.GetValueOrDefault(id) ?? [];
                var translated = new StringBuilder();
                bool endsWithTranslation = false;
                var layout=FreeTranslationPage.Break;
                if(codes.Any(c=>c is "\n" or "\r" or "\r\n")){
                    var breaks=codes.Select((code,i)=>(code,i)).Where(x=>x.code is "\n" or "\r" or "\r\n").Select(x=>"⟦RPG"+x.i+"⟧");
                    layout=new Regex(layout+"|"+string.Join("|",breaks),RegexOptions.CultureInvariant);
                }
                bool probeAllowed=true;
                if(original.Length>750&&layout.IsMatch(original))
                {
                    // Group complete lines up to the existing chunk limit. The line break
                    // separating two groups stays local. Long individual lines keep Chunks.
                    int start=0;
                    var separators=layout.Matches(original);
                    for(int i=0;i<separators.Count;i++){
                        var br=separators[i];
                        int next=i+1<separators.Count?separators[i+1].Index:original.Length;
                        if(next-start<=750)continue;
                        await AppendPage(original[start..br.Index]);
                        translated.Append(br.Value);endsWithTranslation=false;
                        start=br.Index+br.Length;
                    }
                    await AppendPage(original[start..]);
                }
                else await AppendPage(original);

                async Task AppendPage(string value)
                {
                    bool multiline=layout.IsMatch(value);
                    var sentences=!multiline&&TranslationControlFragments.Marker.IsMatch(value)?TranslationOutputText.Sentences(value):[];
                    bool merge=multiline || sentences.Length>1 && BoundaryPause(sentences,codes)==null;
                    if(!merge||!probeAllowed||value.Length>750||!traffic.CanMergePage(useBing,multiline)){await Legacy(value);return;}
                    string?[]? page=await FreeTranslationPage.Try(multiline?layout.Replace(value,"\n"):value,codes,settings,terms,target,useBing,
                        input=>{requests++;return Dispatch(input);});
                    if(page==null){await Legacy(value);return;}
                    int rejected=page.Count(line=>line==null);
                    traffic.PageResult(useBing,multiline,rejected!=0);
                    if(rejected!=0){
                        probeAllowed=false;
                        AppLog.Write("translation",$"free-page-recovery provider={settings.TranslationProviderKind} rows={page.Length} rejected={rejected}");
                    }
                    var breaks=layout.Matches(value);
                    var lines=layout.Split(value);
                    for(int n=0;n<lines.Length;n++){
                        if(page[n] is {} ready)translated.Append(ready);else await Legacy(lines[n]);
                        if(n<breaks.Count)translated.Append(breaks[n].Value);
                        endsWithTranslation=false;
                    }
                }
                async Task Legacy(string value)
                {
                    string pattern=@"\r\n|[\r\n]";
                    if(spans.Length>0)pattern+="|"+string.Join("|",spans.Where(x=>x.Length>0).Distinct().OrderByDescending(x=>x.Length).Select(Regex.Escape));
                    int start = 0;
                    foreach (Match literal in new LiteralTermMatcher(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Matches(value))
                    {
                        await AppendPassage(value[start..literal.Index]);
                        if (endsWithTranslation) TranslationOutputText.AppendFragment(translated, literal.Value, target, terms.Values, codes);
                        else translated.Append(literal.Value);
                        endsWithTranslation = false;
                        start = literal.Index + literal.Length;
                    }
                    await AppendPassage(value[start..]);
                }
                string output = TranslationOutputText.WithoutIntroducedFormat(original, translated.ToString());
                if (settings.RequestKind == TranslationRequestKind.PlainOrScreenshot &&
                    (!TranslationLanguageSpans.Preserved(original, output, settings) ||
                     !TranslationLanguagePolicy.MenuNamesPreserved(original, output) ||
                     TranslationLanguageSpans.UnchangedEligibleText(original, output, settings) ||
                     TranslationLanguageSpans.ResidualJapanese(original, output, settings, settings.RequestTerms, EmbeddedTextSyntax.Generic)))
                    throw new InvalidDataException(UiLanguage.Text("译文未通过原文校验。"));
                results.Add(id, output);

                // Remove provider-added invisible characters before testing a boundary.
                // Otherwise a trailing zero-width space hides the preceding word from the join.
                void AppendTranslated(StringBuilder buffer, string fragment, string source) =>
                    TranslationOutputText.AppendFragment(buffer, TranslationOutputText.WithoutIntroducedFormat(source, fragment), target, terms.Values, codes);

                async Task AppendPassage(string passage)
                {
                    if (passage.Length == 0) return;
                    var controls = TranslationControlFragments.Marker.Matches(passage);
                    var hits = FreeGlossaryMatches.Find(passage, terms);
                    if (controls.Count > 0)
                    {
                        hits.RemoveAll(h => controls.Any(c => h.Start < c.Index+c.Length && c.Index < h.Start+h.Length));
                        hits.AddRange(controls.Select(c => new FreeGlossaryMatches.Hit(c.Index,c.Length,c.Value)));
                        hits.Sort((x,y)=>x.Start.CompareTo(y.Start));
                    }
                    var part = new StringBuilder();
                    foreach (string chunk in TranslationOutputText.Chunks(passage,hits))
                    {
                        if (TranslationControlFragments.Marker.IsMatch(chunk))
                        {
                            var sentences=TranslationOutputText.Sentences(chunk);
                            // A pause between two sentences belongs at their boundary. Sending
                            // both together gives the provider their shared grammatical context.
                            string? boundaryPause=BoundaryPause(sentences,codes);
                            if(boundaryPause is not null)
                            {
                                AppendTranslated(part,await TranslateControlled(chunk,boundaryPause),passage);
                                continue;
                            }
                            foreach (var sentence in sentences)
                            {
                                string answer = TranslationControlFragments.Marker.IsMatch(sentence)
                                    ? await TranslateControlled(sentence)
                                    : await TranslateChunk(sentence,FreeGlossaryMatches.Find(sentence, terms));
                                AppendTranslated(part,answer,passage);
                            }
                            continue;
                        }
                        var matches = chunk == passage ? hits : FreeGlossaryMatches.Find(chunk, terms);
                        string output = await TranslateChunk(chunk,matches);
                        AppendTranslated(part, TranslationOutputText.CleanNameSpacing(output,target,matches.Select(m => m.Target)), passage);
                    }
                    string body = TranslationOutputText.CleanPassageSpacing(passage,TranslationOutputText.WithoutIntroducedFormat(passage,part.ToString()),target);
                    endsWithTranslation = body != passage;
                    if (endsWithTranslation) TranslationOutputText.AppendFragment(translated, body, target, terms.Values, codes);
                    else translated.Append(body);
                }

                async Task<string> TranslateControlled(string sentence,string? boundaryPause=null)
                {
                    var marker = TranslationControlFragments.Marker;
                    var tokens = marker.Matches(sentence);
                    var pieces = new List<string>();
                    int pos=0;
                    foreach(Match m in tokens){pieces.Add(sentence[pos..m.Index]);pos=m.Index+m.Length;}
                    pieces.Add(sentence[pos..]);
                    if(!pieces.Any(p=>p.EnumerateRunes().Any(Rune.IsLetter)))return sentence;

                    string prefix="FQX";
                    while(sentence.Contains(prefix,StringComparison.OrdinalIgnoreCase))prefix+="X";
                    var values=new List<string>();
                    string Anchor(string value)
                    {
                        int n=values.Count; values.Add(value);
                        return prefix+n.ToString(System.Globalization.CultureInfo.InvariantCulture)+"XQF";
                    }
                    bool stylePair=useBing&&tokens.Count>1&&tokens.All(m=>int.TryParse(m.Groups[1].Value,out int index)
                        &&index<codes.Length&&Regex.IsMatch(codes[index],@"^[\\\x1b][cC]\[\d+\]$"));
                    var wire=new StringBuilder();
                    var names=new List<string>();
                    for(int i=0;i<pieces.Count;i++)
                    {
                        pos=0;
                        foreach(var h in FreeGlossaryMatches.Find(pieces[i],terms))
                        {
                            wire.Append(pieces[i],pos,h.Start-pos).Append(Anchor(h.Target));
                            names.Add(h.Target);pos=h.Start+h.Length;
                        }
                        wire.Append(pieces[i].AsSpan(pos));
                        // Word boundaries keep the service from treating a control and its adjacent
                        // Japanese text as a single transliterated word.
                        if(i<tokens.Count)
                        {
                            if(stylePair)wire.Append(' ');
                            wire.Append(Anchor(tokens[i].Value));
                            if(stylePair)wire.Append(' ');
                        }
                    }
                    requests++;
                    string input=wire.ToString();
                    string answer=await Dispatch(input.Trim()).ConfigureAwait(false);
                    var anchors=new Regex(Regex.Escape(prefix)+@"[0-9]+XQF",RegexOptions.CultureInvariant);
                    var found=anchors.Matches(answer);
                    var map=values.Select((value,i)=>(key:prefix+i.ToString(System.Globalization.CultureInfo.InvariantCulture)+"XQF",value))
                        .ToDictionary(p=>p.key,p=>p.value,StringComparer.Ordinal);
                    // State-changing controls (a colour open/reset or a wait) must keep
                    // their relative order. Otherwise a style can leak into the next line.
                    bool KeepsOrder(string value)=>marker.IsMatch(value)&&!TranslationControlFragments.CanReorder(value,codes);
                    var orderedControls=values.Where(KeepsOrder).ToArray();
                    bool intactOrder=found.Where(m=>map.ContainsKey(m.Value)).Select(m=>map[m.Value]).Where(KeepsOrder).SequenceEqual(orderedControls);
                    if(intactOrder && found.Count==values.Count && found.Select(m=>m.Value).Distinct().Count()==values.Count &&
                        found.All(m=>map.ContainsKey(m.Value)) && !anchors.Replace(answer,"").Contains(prefix,StringComparison.OrdinalIgnoreCase) &&
                        !marker.IsMatch(answer) && !answer.Trim().Equals(input.Trim(),StringComparison.OrdinalIgnoreCase))
                    {
                        string restored=anchors.Replace(answer.Trim(),m=>map[m.Value]);
                        if(boundaryPause is not null)
                        {
                            int pauseAt=restored.IndexOf(boundaryPause,StringComparison.Ordinal);
                            var left=restored[..pauseAt];
                            var right=restored[(pauseAt+boundaryPause.Length)..];
                            var clean=left.Length>0&&right.Length>0&&left[^1]==' '&&right[0]==' '
                                ?left+right.TrimStart(' '):left+right;
                            var translatedSentences=TranslationOutputText.Sentences(clean);
                            if(translatedSentences.Length==2)
                                restored=translatedSentences[0].TrimEnd()+boundaryPause+translatedSentences[0][translatedSentences[0].TrimEnd().Length..]+translatedSentences[1];
                            else return await Recover();
                        }
                        var joined = TranslationControlFragments.CleanControlSpacing(restored, sentence, codes, target, settings.SourceLanguage,settings.RequestActorNames,terms);
                        return sentence[..(sentence.Length-sentence.TrimStart().Length)] +
                            TranslationOutputText.CleanNameSpacing(joined,target,names) + sentence[sentence.TrimEnd().Length..];
                    }
                    return await Recover();

                    async Task<string> Recover()
                    {
                        AppLog.Write("translation",$"free-control-recovery provider={settings.TranslationProviderKind} slots={tokens.Count}");
                        var editable=Enumerable.Range(0,pieces.Count).Where(i=>pieces[i].EnumerateRunes().Any(Rune.IsLetter)).ToArray();
                        if(editable.Length is >=2 and <=8 && editable.All(i=>pieces[i].Length<=80 && !pieces[i].Contains("FRX",StringComparison.OrdinalIgnoreCase) && FreeGlossaryMatches.Find(pieces[i],terms).Count==0))
                        {
                            var originals=editable.Select(i=>pieces[i].Trim()).ToArray();
                            string rows=string.Join("\n",originals.Select((v,i)=>"FRX"+i+"XRF "+v));
                            requests++;
                            var translatedParts=ReadEnvelope(await Dispatch(rows),originals);
                            if(translatedParts.Count==originals.Length)
                            {
                                for(int i=0;i<editable.Length;i++)
                                {
                                    string raw=pieces[editable[i]];
                                    pieces[editable[i]]=raw[..(raw.Length-raw.TrimStart().Length)]+translatedParts[i]+raw[raw.TrimEnd().Length..];
                                }
                                return TranslationControlFragments.Join(pieces.ToArray(),tokens.Select(m=>m.Value).ToArray(),codes,target,terms.Values,original:sentence, highlights:false,sourceLanguage:settings.SourceLanguage,actorNames:settings.RequestActorNames,terms:terms);
                            }
                        }
                        for(int i=0;i<pieces.Count;i++)
                            if(pieces[i].Length!=0)
                                pieces[i]=TranslationOutputText.CleanNameSpacing(await TranslateChunk(pieces[i],FreeGlossaryMatches.Find(pieces[i],terms)),target,terms.Values);
                        return TranslationControlFragments.Join(pieces.ToArray(),tokens.Select(m=>m.Value).ToArray(),codes,target,terms.Values,original:sentence, highlights:false,sourceLanguage:settings.SourceLanguage,actorNames:settings.RequestActorNames,terms:terms);
                    }
                }

                async Task<string> TranslateChunk(string chunk,List<FreeGlossaryMatches.Hit> matches, int attempts=0)
                {
                    async Task<string> Send(string value)
                    {
                        if (!value.EnumerateRunes().Any(Rune.IsLetter)) return value;
                        if (++attempts > 4) throw new InvalidDataException(UiLanguage.Text("译文未通过原文校验。"));
                        requests++;
                        string result = await Dispatch(value.Trim()).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(result)) throw new ProviderEmptyTranslationException(UiLanguage.Text("服务返回空译文。"));
                        int left = value.Length - value.TrimStart().Length;
                        return value[..left] + result.Trim() + value[value.TrimEnd().Length..];
                    }
                    if (matches.Count == 0) return await Send(chunk);
                    if (matches.Count == 1 && chunk.Trim().Length == matches[0].Length)
                        return chunk[..matches[0].Start] + matches[0].Target + chunk[(matches[0].Start + matches[0].Length)..];

                    string Rewrite(Func<int,string> replacement)
                    {
                        var buffer = new StringBuilder();
                        int previous = 0;
                        for (int i=0;i<matches.Count;i++)
                        {
                            var h=matches[i];
                            buffer.Append(chunk,previous,h.Start-previous).Append(replacement(i));
                            previous=h.Start+h.Length;
                        }
                        return buffer.Append(chunk.AsSpan(previous)).ToString();
                    }
                    // Inflecting languages need to see the name together with its sentence.
                    if (target is "ru" or "de")
                    {
                        string direct = await Send(Rewrite(i => matches[i].Target));
                        if (matches.GroupBy(h => h.Target).All(g => TargetNameGrammar.CountInNewTranslation(direct,g.Key,target) == g.Count()))
                            return direct;
                    }
                    string prefix="FQX";
                    while (chunk.Contains(prefix,StringComparison.OrdinalIgnoreCase)) prefix+="X";
                    string Marker(int i) => prefix+i.ToString(System.Globalization.CultureInfo.InvariantCulture)+"XQF";
                    var markers=new Regex(Regex.Escape(prefix)+@"([0-9]+)XQF",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
                    string masked=Rewrite(Marker);
                    string reply=await Send(masked);
                    var found=markers.Matches(reply);
                    if (!reply.Trim().Equals(masked.Trim(),StringComparison.OrdinalIgnoreCase) && found.Count==matches.Count &&
                        !markers.Replace(reply,"").Contains(prefix,StringComparison.OrdinalIgnoreCase) &&
                        Enumerable.Range(0,matches.Count).All(i => found.Count(m => m.Value.Equals(Marker(i),StringComparison.OrdinalIgnoreCase))==1))
                        return markers.Replace(reply,m => matches[int.Parse(m.Groups[1].Value)].Target);

                    var sentences=TranslationOutputText.Sentences(chunk);
                    if(sentences.Length>1)
                    {
                        var returned=TranslationOutputText.Sentences(reply);
                        var output=new StringBuilder();
                        int offsetInPage=0;
                        for(int n=0;n<sentences.Length;n++)
                        {
                            var sentence=sentences[n];
                            var required=Enumerable.Range(0,matches.Count).Where(i=>matches[i].Start>=offsetInPage &&
                                matches[i].Start<offsetInPage+sentence.Length).ToArray();
                            string? answer=returned.Length==sentences.Length?returned[n]:null;
                            if(answer!=null && !string.IsNullOrWhiteSpace(answer) && markers.Matches(answer).Count==required.Length &&
                                required.All(i=>markers.Matches(answer).Count(m=>m.Value.Equals(Marker(i),StringComparison.OrdinalIgnoreCase))==1) &&
                                !markers.Replace(answer,"").Contains(prefix,StringComparison.OrdinalIgnoreCase) &&
                                !answer.Trim().Equals(sentence.Trim(),StringComparison.OrdinalIgnoreCase))
                                AppendTranslated(output, markers.Replace(answer,m=>matches[int.Parse(m.Groups[1].Value)].Target), chunk);
                            else
                            {
                                var local=required.Select(i=>matches[i] with {Start=matches[i].Start-offsetInPage}).ToList();
                                AppendTranslated(output, await TranslateChunk(sentence,local,attempts), chunk);
                            }
                            offsetInPage+=sentence.Length;
                        }
                        return output.ToString();
                    }
                    // Rescue only the rejected chunk. Delimiters keep multiple residual phrases
                    // within the per-sentence request budget when a row contains many names.
                    string[] gaps=new string[matches.Count+1];
                    int offset=0;
                    for(int i=0;i<matches.Count;i++)
                    {
                        gaps[i]=chunk[offset..matches[i].Start];
                        offset=matches[i].Start+matches[i].Length;
                    }
                    gaps[^1]=chunk[offset..];
                    var prose=Enumerable.Range(0,gaps.Length).Where(i=>gaps[i].EnumerateRunes().Any(Rune.IsLetter)).ToArray();
                    AppLog.Write("translation",$"free-name-recovery provider={settings.TranslationProviderKind} parts={prose.Length}");
                    if(prose.Length>4-attempts)
                    {
                        var merged=await Send(string.Join("\n",prose.Select(i=>gaps[i].Trim())));
                        var lines=merged.Replace("\r\n","\n").Split('\n');
                        if(lines.Length!=prose.Length || lines.Any(string.IsNullOrWhiteSpace))
                            throw new InvalidDataException(UiLanguage.Text("译文未通过原文校验。"));
                        for(int n=0;n<prose.Length;n++)
                        {
                            string gap=gaps[prose[n]];
                            gaps[prose[n]]=gap[..(gap.Length-gap.TrimStart().Length)]+lines[n].Trim()+gap[gap.TrimEnd().Length..];
                        }
                    }
                    else foreach(int i in prose) gaps[i]=await Send(gaps[i]);
                    var joined=new StringBuilder(TranslationOutputText.WithoutIntroducedFormat(chunk,gaps[0]));
                    for(int i=0;i<matches.Count;i++)
                    {
                        TranslationOutputText.AppendFragment(joined, matches[i].Target, target, null, codes);
                        AppendTranslated(joined, gaps[i+1], chunk);
                    }
                    return joined.ToString();
                }
            }
        }
        catch (OperationCanceledException ex) when (!lifetime.IsCancellationRequested)
        { throw new TranslationTimeoutException(UiLanguage.Text("翻译请求超时。"), ex); }
        lifetime.Token.ThrowIfCancellationRequested();
        return new(results, requests, clock.ElapsedMilliseconds, [], false, string.Join("\n\n", results.Values));
    }

    private static string? BoundaryPause(string[] sentences,string[] codes)
    {
        if(sentences.Length!=2||TranslationControlFragments.Marker.IsMatch(sentences[0]))return null;
        var markers=TranslationControlFragments.Marker.Matches(sentences[1]);
        if(markers.Count!=1||markers[0].Index!=0||!int.TryParse(markers[0].Groups[1].Value,out int id)||id>=codes.Length)return null;
        string code=codes[id];
        return code.Length==2&&code[0] is ('\\' or '\u001b')&&code[1] is ('.' or '|')?markers[0].Value:null;
    }

    private static string Source(ApiSettings s, bool bing)
    {
        string choice = s.SourceLanguage switch {
            SourceLanguageMode.English => "en", SourceLanguageMode.Japanese => "ja",
            SourceLanguageMode.SimplifiedChinese => "zh-CN", SourceLanguageMode.Korean => "ko",
            SourceLanguageMode.Auto => s.CatalogLanguageHint, _ => ""
        };
        return string.IsNullOrWhiteSpace(choice) || !TranslationLanguagePolicy.Choices.Any(c => c.Code == TranslationLanguagePolicy.Canonical(choice))
            ? (bing ? "auto-detect" : "auto") : Language(choice, bing);
    }

    private static string Language(string value, bool bing)
    {
        string code = TranslationLanguagePolicy.Canonical(value);
        if (code == "zh") return TranslationLanguagePolicy.ChineseTargetScript(value) == "Hant"
            ? (bing ? "zh-Hant" : "zh-TW") : (bing ? "zh-Hans" : "zh-CN");
        if (!Regex.IsMatch(code, @"^[a-z]{2,3}(?:-[a-z0-9]{2,8})*$")) throw new InvalidOperationException(UiLanguage.Text("此服务不支持所选语言。"));
        return code;
    }

    private static async Task<string> GoogleTranslate(string text, string source, string target, CancellationToken token)
    {
        await GoogleSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await GoogleRequest(Google, text, source, target, token).ConfigureAwait(false);
        }
        finally { GoogleSlots.Release(); }
    }

    internal static async Task<string> GoogleRequest(HttpClient client, string text, string source, string target, CancellationToken token)
    {
        var uri = new Uri("https://translate.googleapis.com/translate_a/single?client=gtx&dt=t&dj=1&sl=" + Uri.EscapeDataString(source)
            + "&tl=" + Uri.EscapeDataString(target) + "&q=" + Uri.EscapeDataString(text));
        using var response = await client.GetAsync(uri, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new TranslationHttpException((int)response.StatusCode, $"Google Translate · HTTP {(int)response.StatusCode}");
        using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var result = new StringBuilder();
        foreach (var segment in body.RootElement.GetProperty("sentences").EnumerateArray())
            if (segment.TryGetProperty("trans", out var translated)) result.Append(translated.GetString());
        return result.ToString();
    }
}
