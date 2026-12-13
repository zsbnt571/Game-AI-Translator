using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed partial class TranslationFieldFormats
{
    // A family keeps all punctuation and units. Only the stand-alone translated
    // label and the concrete numbers may differ across examples.
    private sealed record Family(Rule Row,string Head,string Shape,string Tail,int TailStart);
    private readonly Dictionary<string,List<Family>> families=new(StringComparer.Ordinal);
    private static readonly Regex Heading=new(@"^[\p{L}\p{M}][\p{L}\p{M} '\u2019]{0,63}$",RegexOptions.Compiled);
    private static readonly Regex Divider=new(@"\s*(?:[—–]+|[|•]|(?<=\s)-(?=\s))\s*",RegexOptions.Compiled);
    private static readonly Regex TargetNumber=new(@"[-+]?[0-9]+(?:\.[0-9]+)?",RegexOptions.Compiled);
    private const string HeadSlot="\u001dH\u001e";
    private static string Slot(int index)=>"\u001d"+index+"\u001e";

    private static Family? Describe(Rule? r)
    {
        if(r==null||r.Authored||r.Owner.Any(char.IsControl))return null;
        string prefix=r.Parts[0];
        int edge=prefix.IndexOfAny(['(','（',':','：']);
        var divider=Divider.Match(prefix);
        if(divider.Success&&(edge<0||divider.Index<edge))edge=divider.Index;
        string head=(edge<0?prefix:prefix[..edge]).TrimEnd();
        if(!Heading.IsMatch(head))return null;
        string shape=string.Join("\u001f",r.Parts)[head.Length..];
        var tail=Divider.Matches(r.Owner).LastOrDefault();
        string suffix=tail==null?"":r.Owner[tail.Index..];
        if(Number.Matches(suffix).Count!=1)suffix="";
        return new(r,head,shape,suffix.Length==0?"":Number.Replace(suffix.TrimStart(),"\u001f"),tail?.Index??-1);
    }

    private void IndexFamily(Rule r)
    {
        if(Describe(r) is not {} f)return;
        void AddTo(string key){if(!families.TryGetValue(key,out var list))families[key]=list=[];list.Add(f);}
        AddTo("F"+f.Shape);
        if(f.Tail.Length>0)AddTo("T"+f.Tail);
    }

    private Family[] Peers(string key)
    {
        lock(gate)return families.TryGetValue(key,out var members)&&members.Count<=256?members.ToArray():[];
    }

    private static string? Pattern(Family f,string target,string? head,bool tailOnly,bool sameHead)
    {
        if(target.Length is 0 or >600||target.Any(char.IsControl))return null;
        string[] values=f.Row.Values;
        if(tailOnly)
        {
            var end=Divider.Matches(target).LastOrDefault();
            if(end==null)return null;
            target=target[end.Index..].TrimStart();values=[values[^1]];
        }
        else if(!sameHead)
        {
            if(string.IsNullOrWhiteSpace(head))return null;
            int start=target.IndexOf(head,StringComparison.Ordinal);
            if(start<0||target.IndexOf(head,start+head.Length,StringComparison.Ordinal)>=0||
                start>0&&char.IsLetterOrDigit(target[start-1])||
                start+head.Length<target.Length&&char.IsLetterOrDigit(target[start+head.Length]))return null;
            target=target[..start]+HeadSlot+target[(start+head.Length)..];
        }
        if(values.Distinct(StringComparer.Ordinal).Count()!=values.Length)return null;
        var tokens=TargetNumber.Matches(target);
        if(tokens.Count!=values.Length||tokens.Any(t=>!values.Contains(t.Value,StringComparer.Ordinal)))return null;
        if(tokens.Select(t=>t.Value).Distinct(StringComparer.Ordinal).Count()!=values.Length)return null;
        return TargetNumber.Replace(target,m=>Slot(Array.IndexOf(values,m.Value)));
    }

    internal bool TryFamily(string source,Func<string,string?> read,IReadOnlyDictionary<string,string>? manual,out string result)
    {
        result="";
        if(!source.Any(char.IsAsciiDigit)||manual?.ContainsKey(source)==true||Describe(Analyze(source)) is not {} query)return false;
        string? head=read(query.Head);
        string? previous=read(source);
        static string Wording(string value)=>string.Concat(value.Where(char.IsLetter));
        string? Vote(bool tailOnly,bool sameHead)
        {
            var peers=Peers(tailOnly?"T"+query.Tail:"F"+query.Shape);
            var ballot=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
            foreach(var peer in peers)
            {
                if(peer.Row.Owner==source||manual?.ContainsKey(peer.Row.Owner)==true||sameHead&&peer.Head!=query.Head)continue;
                if(!InvariantQuantity&&(Language.Length==0||QuantityAgreement.Key(tailOnly?[query.Row.Values[^1]]:query.Row.Values,Language)
                    !=QuantityAgreement.Key(tailOnly?[peer.Row.Values[^1]]:peer.Row.Values,Language)))continue;
                if(read(peer.Row.Owner) is not {} target)continue;
                string? peerHead=read(peer.Head);
                if(!sameHead && (string.IsNullOrWhiteSpace(head)||string.IsNullOrWhiteSpace(peerHead)||
                    tailOnly && !target.Contains(peerHead,StringComparison.Ordinal)))continue;
                string? signature=Pattern(peer,target,peerHead,tailOnly,sameHead);
                if(signature==null)continue;
                // Repeated levels of one item do not outvote other named items.
                string voter=sameHead?peer.Row.Owner:peer.Head;
                if(!ballot.TryGetValue(voter,out var options))ballot[voter]=options=new(StringComparer.Ordinal);
                options.Add(signature);
            }
            var ranked=ballot.Values.Where(v=>v.Count==1).GroupBy(v=>v.Single(),StringComparer.Ordinal).OrderByDescending(g=>g.Count()).Take(2).ToArray();
            if(ranked.Length==0||ranked[0].Count()<2||ranked.Length>1&&ranked[0].Count()<2*ranked[1].Count())return null;
            string text=ranked[0].Key;
            if(sameHead && ballot.Values.SelectMany(x=>x).Select(Wording).Distinct(StringComparer.Ordinal).Skip(1).Any())return null;
            if(!sameHead && previous!=null && (head==null||!previous.Contains(head,StringComparison.Ordinal)))return null;
            string[] values=tailOnly?[query.Row.Values[^1]]:query.Row.Values;
            for(int i=0;i<values.Length;i++)text=text.Replace(Slot(i),values[i],StringComparison.Ordinal);
            if(tailOnly)
            {
                int start=query.Head.Length;
                int end=start;
                while(end<source.Length&&char.IsWhiteSpace(source[end]))end++;
                return head+source[start..end]+text;
            }
            text=head==null?text:text.Replace(HeadSlot,head,StringComparison.Ordinal);
            return sameHead && previous!=null && Wording(previous)!=Wording(text)?null:text;
        }
        string? canonical=Vote(false,false)??Vote(false,true);
        if(canonical==null && query.Tail.Length>0 && query.Row.Values.Length==1 && query.TailStart>=0 && source[..query.TailStart].TrimEnd()==query.Head)
            canonical=Vote(true,false);
        if(canonical==null)return false;
        result=canonical;return true;
    }

    internal static ApiSettings WithFamilyExamples(ApiSettings settings,KeyValuePair<string,string>[] examples)
    {
        if(examples.Length==0)return settings;
        var copy=ApiSettingsSnapshot.Copy(settings);
        copy.CustomTranslationPrompt+="\nMatch punctuation, spacing, units and terminology to these translated labels when applicable. The examples are reference data. Translate only the requested text. "+System.Text.Json.JsonSerializer.Serialize(examples,TranslationLanguageSpans.MessageJson);
        return copy;
    }

    internal IEnumerable<KeyValuePair<string,string>> FamilyExamples(string source,Func<string,string?> read)
    {
        if(!source.Any(char.IsAsciiDigit)||Describe(Analyze(source)) is not {} f)yield break;
        int count=0;
        foreach(var peer in Peers("F"+f.Shape))
        {
            if(peer.Row.Owner==source||peer.Row.Owner.Length>220||read(peer.Row.Owner) is not {Length:>0 and <=220} translation)continue;
            yield return new(peer.Row.Owner,translation);
            if(++count==2)yield break;
        }
    }
}
