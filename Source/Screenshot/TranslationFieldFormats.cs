using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// The index stores owners, never trust in their translations. Look up the owner's
// current manual/automatic result whenever expanding a field.
internal sealed partial class TranslationFieldFormats
{
    internal sealed record Rule(string Owner,string[] Parts,string[] Slots,string[] Values,bool Authored);
    private static readonly Regex Slots=new(@"(?<!%)%(?:d|s)(?![A-Za-z0-9_])|\{[A-Za-z_]\w{0,63}\}",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    private static readonly Regex Number=new(@"(?<![\p{L}\p{N}_])[-+]?[0-9]{1,12}(?:\.[0-9]{1,6})?(?![\p{L}\p{N}_])",RegexOptions.Compiled);
    private static readonly Regex Numeric=new(@"^[-+]?[0-9]+(?:\.[0-9]+)?$",RegexOptions.Compiled);
    private static readonly Regex Tag=new(@"(\[/?(?:b|i|u|s|color|font_size)(?:=[^\[\]\r\n]+)?\]|\r?\n)",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private readonly object gate=new();
    private readonly Dictionary<string,List<Rule>> buckets=new(StringComparer.Ordinal);
    private readonly HashSet<string> owners=new(StringComparer.Ordinal);
    private const string Marker="%d";
    private long categoryHits,categoryFallbacks,decorationHits;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> decoratedExamples=new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,long> categoryCounts=new();
    internal string Statistics()=>System.Text.Json.JsonSerializer.Serialize(new{categoryHits,categoryCounts,categoryFallbacks,decorationHits,examples=decoratedExamples.Keys.Take(6)});
    private bool InvariantQuantity=>Language.Split('-','_')[0].ToLowerInvariant() is "zh" or "ja" or "ko";
    internal string Language {get;set;}="";
    // A count followed by a word can govern agreement. Components without
    // plural rules leave those rows to the host unless a complete field is known.
    private static bool MayInflect(Rule rule)=>rule.Parts.Skip(1).Any(p=>Regex.IsMatch(p,@"^\s*\p{L}{2}")&&!Regex.IsMatch(p,@"^\s*[A-Z]{2,4}(?:\s|$)"));
    internal static Rule? Analyze(string source)
    {
        if(source.Length is <2 or >480||source.Contains('\n')||!source.Any(char.IsLetter))return null;
        var matches=Slots.Matches(source);
        bool authored=matches.Count>0;
        if(!authored)
        {
            matches=Number.Matches(source);
            if(matches.Count==0||source.Contains('#')||Regex.IsMatch(source,@"[0-9][.-][0-9]+[.-][0-9]|[0-9]{1,4}/[0-9]{1,2}/[0-9]|[0-9]{1,2}:[0-9]{2}|[\\{}\[\]<>_]"))return null;
            // A labeled scalar, measured percentage, or displayed ratio has a
            // numeric boundary. Bare key names and numbered identifiers do not.
            if(!Regex.IsMatch(source,@"[:：]\s*[-+]?[0-9]|[0-9]\s*%|[0-9]\s*/\s*[0-9]|(?<![\p{L}\p{N}_])[0-9]+(?:\.[0-9]+)?\s+\p{L}{2}"))return null;
        }
        if(matches.Count>6)return null;
        var parts=new List<string>();var slots=new List<string>();var values=new List<string>();int start=0;
        foreach(Match m in matches)
        {
            string part=source[start..m.Index];
            if(parts.Count>0&&part.Length==0)return null;
            parts.Add(part);slots.Add(authored?m.Value:Marker);values.Add(m.Value);start=m.Index+m.Length;
        }
        parts.Add(source[start..]);
        return new(source,parts.ToArray(),slots.ToArray(),values.ToArray(),authored);
    }
    internal void Add(string source)
    {
        IndexLabel(source);
        var rule=Analyze(source);if(rule==null)return;
        string prefix=rule.Parts[0][..Math.Min(3,rule.Parts[0].Length)];
        lock(gate){
            if(owners.Count>=24000||!owners.Add(source))return;
            if(!buckets.TryGetValue(prefix,out var entries))buckets[prefix]=entries=[];
            entries.Add(rule);
            IndexFamily(rule);
        }
    }
    internal sealed record WireRule(string Owner,string[] Parts,string[] Slots,object[] Target,bool Authored)
    {
        public string? Category {get;init;}
        public string? Locale {get;init;}
    }
    private static bool TargetSlots(Rule rule,string target,out MatchCollection tokens,out int[] order)
    {
        tokens=(rule.Authored?Slots:Number).Matches(target);order=new int[tokens.Count];
        if(tokens.Count!=rule.Values.Length)return false;
        // Repeated positional placeholders take their arguments in source order.
        // Identical concrete numbers do not establish which target position changes.
        var used=new bool[tokens.Count];
        for(int i=0;i<tokens.Count;i++){
            string value=tokens[i].Value;
            int index=Array.FindIndex(rule.Values,s=>s==value);
            while(index>=0&&used[index])index=Array.IndexOf(rule.Values,value,index+1);
            if(index<0)return false;
            used[index]=true;order[i]=index;
        }
        return true;
    }
    internal List<WireRule> Export(Func<string,string?> read,IReadOnlyDictionary<string,string>? manual=null)
    {
        Rule[] rules;lock(gate)rules=buckets.Values.SelectMany(v=>v).OrderByDescending(r=>r.Authored).ToArray();
        var result=new List<WireRule>();var distinct=new HashSet<string>(StringComparer.Ordinal);int bytes=0;
        foreach(var rule in rules)
        {
            if(!rule.Authored&&manual?.ContainsKey(rule.Owner)==true||MayInflect(rule)&&!InvariantQuantity&&(Language.Length==0||rule.Authored))continue;
            string? target=TryFamily(rule.Owner,read,manual,out var family)?family:read(rule.Owner);
            if(target==null||target.Length>600)continue;
            if(!rule.Authored&&rule.Values.Distinct().Count()!=rule.Values.Length||!TargetSlots(rule,target,out var tokens,out var order))continue;
            var pieces=new List<object>();int start=0;
            for(int i=0;i<tokens.Count;i++){var token=tokens[i];pieces.Add(target[start..token.Index]);pieces.Add(order[i]);start=token.Index+token.Length;}
            pieces.Add(target[start..]);
            string? category=MayInflect(rule)&&!InvariantQuantity?QuantityAgreement.Key(rule.Values,Language):null;
            var row=new WireRule(rule.Owner,rule.Parts,rule.Slots,pieces.ToArray(),rule.Authored){Category=category,Locale=category==null?null:Language};
            string identity=System.Text.Json.JsonSerializer.Serialize(new{row.Parts,row.Slots,row.Target,row.Authored,row.Category});
            if(!distinct.Add(identity))continue;
            if(result.Count>=2048||bytes+identity.Length*4>768*1024)break;
            result.Add(row);bytes+=identity.Length*4;
        }
        return result;
    }
    internal static bool Expand(Rule rule,string source,string target,Func<string,string?> read,out string text)
    {
        text="";int position=rule.Parts[0].Length;
        if(!source.StartsWith(rule.Parts[0],StringComparison.Ordinal))return false;
        var values=new List<string>();
        for(int i=0;i<rule.Slots.Length;i++)
        {
            string next=rule.Parts[i+1];bool last=i==rule.Slots.Length-1;
            int end=last?source.Length-next.Length:source.IndexOf(next,position,StringComparison.Ordinal);
            if(end<=position||end-position>128||!source.AsSpan(end).StartsWith(next,StringComparison.Ordinal))return false;
            string value=source[position..end];position=end+next.Length;
            if(!Numeric.IsMatch(value)){
                if(rule.Slots[i]==Marker||value.IndexOfAny(['\n','[',']','{','}','<','>'])>=0)return false;
                string? word=read(value);if(string.IsNullOrWhiteSpace(word)||word==value)return false;
                value=word;
            }
            int first=Array.IndexOf(rule.Values,rule.Values[i]);
            if(!rule.Authored&&first<i&&values[first]!=value)return false;
            values.Add(value);
        }
        if(position!=source.Length||!TargetSlots(rule,target,out var targetSlots,out var order))return false;
        var result=new StringBuilder();int offset=0;
        for(int i=0;i<targetSlots.Count;i++){
            var token=targetSlots[i];result.Append(target.AsSpan(offset,token.Index-offset)).Append(values[order[i]]);offset=token.Index+token.Length;
        }
        result.Append(target.AsSpan(offset));text=result.ToString();return true;
    }
    internal string[] MissingArguments(string source,Func<string,string?> read)
    {
        if(source.Length is <2 or >480)return [];
        var missing=new HashSet<string>(StringComparer.Ordinal);
        for(int length=0;length<=Math.Min(3,source.Length);length++){
            Rule[] rows;lock(gate)rows=buckets.TryGetValue(source[..length],out var found)?found.ToArray():[];
            foreach(var r in rows){
                if(!r.Authored||r.Owner==source||!source.StartsWith(r.Parts[0],StringComparison.Ordinal)||MayInflect(r)||read(r.Owner) is not {} target)continue;
                var words=new HashSet<string>(StringComparer.Ordinal);
                string? Argument(string s){
                    if(read(s) is {} ready)return ready;
                    if(s.Length>80||!s.Any(char.IsLetter)||GameResourcePath.IsFile(s))return null;
                    words.Add(s);return "\uFFFC";
                }
                if(!Expand(r,source,target,Argument,out _)||words.Count==0)continue;
                if(missing.Count>0&&!missing.SetEquals(words))return [];
                missing.UnionWith(words);
            }
        }
        return missing.ToArray();
    }
    internal bool TryField(string source,Func<string,string?> read,out string result,IReadOnlyDictionary<string,string>? manual=null)
    {
        result="";
        if(source.Length is <2 or >480)return false;
        bool categoryMiss=false;string? matchedCategory=null;
        for(int pass=0;pass<2;pass++){
            string? selected=null;
            for(int length=0;length<=Math.Min(3,source.Length);length++){
                Rule[] candidates;lock(gate)candidates=buckets.TryGetValue(source[..length],out var found)?found.ToArray():[];
                foreach(var rule in candidates){
                    if(!rule.Authored&&manual?.ContainsKey(rule.Owner)==true||rule.Authored!=(pass==0)||rule.Owner==source||!source.StartsWith(rule.Parts[0],StringComparison.Ordinal))continue;
                    if(read(rule.Owner) is not {} target||!Expand(rule,source,target,read,out var value))continue;
                    if(MayInflect(rule)&&!InvariantQuantity){
                        // Authored singular/plural variants can have different text
                        // even with the same token. An exact translation remains safe.
                        var actual=Number.Matches(source).Select(m=>m.Value);
                        if(rule.Authored||Language==""||QuantityAgreement.Key(actual,Language)!=QuantityAgreement.Key(rule.Values,Language)){
                            categoryMiss=true;continue;
                        }
                        matchedCategory=QuantityAgreement.Key(rule.Values,Language);
                    }
                    if(selected!=null&&selected!=value)return false;
                    selected=value;
                }
            }
            if(selected!=null){if(matchedCategory!=null){Interlocked.Increment(ref categoryHits);categoryCounts.AddOrUpdate(matchedCategory,1,(_,n)=>n+1);}result=selected;return true;}
        }
        if(categoryMiss)Interlocked.Increment(ref categoryFallbacks);
        return false;
    }

    // A list number is decoration only with its delimiter. A sign, unit or
    // digit beside a quantity belongs to that quantity.
    internal const string ListEdge=@"^\s*(?:\(\d+\)|\d+[.)])\s+";
    internal const string SymbolEdge=@"^[\s\p{P}\p{S}]+";
    internal const string TailEdge=@"[\s\p{P}\p{S}]+$";
    private static readonly Regex ListPrefix=new(ListEdge,RegexOptions.Compiled);
    private static readonly Regex SymbolPrefix=new(SymbolEdge,RegexOptions.Compiled);
    private static readonly Regex SymbolSuffix=new(TailEdge,RegexOptions.Compiled);

    internal bool TryDecorated(string source,Func<string,string?> read,out string result,IReadOnlyDictionary<string,string>? manual=null,bool allowFields=true)
    {
        result="";
        if(source.Length<2||source.Length>6000||source.Contains('\n')||!source.Any(char.IsLetter))return false;
        int numbered=ListPrefix.Match(source).Length;
        int left=numbered>0?numbered:SymbolPrefix.Match(source).Length;
        int right=SymbolSuffix.Match(source).Length;
        if(left>0&&left<source.Length&&char.IsDigit(source[left])&&numbered==0)left=0;
        if(right>0&&right<source.Length&&char.IsDigit(source[^(right+1)]))right=0;
        // Preserve punctuation that is part of the longest known owner.
        // With conflicting equally long owners, leave the complete sentence to the translator.
        left=Math.Min(left,32);right=Math.Min(right,32);
        for(int trim=1;trim<=left+right;trim++){
            string? found=null;
            for(int l=Math.Max(0,trim-right);l<=Math.Min(trim,left);l++){
                if(l!=0&&numbered>0&&l!=numbered)continue;
                int end=source.Length-(trim-l);
                if(end<=l)continue;
                if(source.AsSpan(0,l).IndexOfAny("[]{}<>\\\\/_#%$".AsSpan())>=0||
                    source.AsSpan(end).IndexOfAny("[]{}<>\\\\/_#%$".AsSpan())>=0)continue;
                // A question or exclamation can change what a one-word
                // reply means. Try a matching punctuated owner or translate
                // the utterance as a whole instead of reusing a menu label.
                if(source.AsSpan(end).IndexOfAny("?!？！⁇⁈⁉".AsSpan())>=0||
                   source.AsSpan(0,l).IndexOfAny("¿¡".AsSpan())>=0)continue;
                var core=source[l..end];
                string? text=read(core);
                if(text==null&&(!allowFields||!TryField(core,read,out text,manual)))continue;
                string value=source[..l]+text+source[end..];
                if(found!=null&&found!=value)return false;
                found=value;
            }
            if(found!=null){result=found;Interlocked.Increment(ref decorationHits);if(decoratedExamples.Count<6)decoratedExamples.TryAdd(SafeDiagnosticOutput.Summary(source,80),0);return true;}
        }
        return false;
    }
    internal static bool Panel(string source)
    {
        if(source.Length>6000||!source.Contains('\n')||!source.Any(char.IsDigit))return false;
        var lines=source.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length is <2 or >32)return false;
        bool number=false;
        foreach(string line in lines){
            string plain=Tag.Replace(line,"");int colon=plain.IndexOfAny([':','：']);
            if(colon is <1 or >64||!plain[..colon].All(c=>char.IsLetter(c)||char.IsWhiteSpace(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.NonSpacingMark))return false;
            var tail=plain.AsSpan(colon+1).TrimStart();
            if(tail.IsEmpty)return false;
            number|=char.IsDigit(tail[0])||tail[0] is '+' or '-';
        }
        return number;
    }
    internal bool TryPanel(string source,Func<string,string?> read,out string result,IReadOnlyDictionary<string,string>? manual=null)
    {
        result="";if(!Panel(source))return false;
        var parts=Tag.Split(source);if(parts.Length>128)return false;
        var joined=new StringBuilder();bool translated=false;
        foreach(var part in parts){
            if(!part.Any(char.IsLetter)||Tag.Match(part) is {Success:true,Index:0} tag&&tag.Length==part.Length){joined.Append(part);continue;}
            var core=part.Trim();string? value=read(core);
            if(value==null&&!TryField(core,read,out value,manual))return false;
            int start=part.IndexOf(core,StringComparison.Ordinal);
            joined.Append(part[..start]).Append(value).Append(part[(start+core.Length)..]);translated=true;
        }
        if(!translated)return false;
        result=joined.ToString();return true;
    }
}