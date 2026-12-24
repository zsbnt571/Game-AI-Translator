using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed partial class TranslationFieldFormats
{
    private readonly Dictionary<string,HashSet<string>> namedLabels=new(StringComparer.Ordinal);
    private int namedLabelCount;
    internal IReadOnlySet<string>? ProtectedWords {get;set;}
    internal IReadOnlyDictionary<string,string>? ManualExamples {get;set;}
    private static readonly Regex ShortLabel=new(@"^[\p{L}\p{M}]+(?:[ '\u2019-][\p{L}\p{M}]+){1,3}$",RegexOptions.Compiled|RegexOptions.CultureInvariant);

    private static IEnumerable<(string Shape,string Name)> SplitLabel(string source)
    {
        if(source.Length is <3 or >64 || !source.Contains(' ') || !ShortLabel.IsMatch(source))yield break;
        for(int at=source.IndexOf(' ');at>=0;at=source.IndexOf(' ',at+1))
        {
            yield return ("<"+source[..(at+1)],source[(at+1)..]);
            yield return (">"+source[at..],source[..at]);
        }
    }

    private void IndexLabel(string source)
    {
        foreach(var (shape,_) in SplitLabel(source))
        {
            lock(gate)
            {
                if(namedLabelCount>=48000)return;
                if(!namedLabels.TryGetValue(shape,out var peers))namedLabels[shape]=peers=new(StringComparer.Ordinal);
                if(peers.Count<=128 && peers.Add(source))namedLabelCount++;
            }
        }
    }

    internal bool TryLabelName(string source,Func<string,string?> read,IReadOnlyDictionary<string,string>? manual,out string result)
    {
        result="";
        if(manual?.ContainsKey(source)==true || read(source)!=null)return false;
        string? agreed=null;
        foreach(var (shape,name) in SplitLabel(source))
        {
            if(read(name) is not {Length:>0} translatedName || translatedName.Any(char.IsControl))continue;
            var pattern=LabelPattern(shape,read,true);
            if(pattern==null)continue;
            string value=pattern.Replace(HeadSlot,translatedName,StringComparison.Ordinal);
            if(agreed!=null && agreed!=value)return false;
            agreed=value;
        }
        result=agreed??"";return agreed!=null;
    }

    internal bool HasCorroboratedUntranslatedLabel(string source, Func<string,string?> read)
    {
        if(read(source) is not {Length:>0} label)return false;
        foreach(var (shape,slot) in SplitLabel(source))
        {
            var token=shape[1..].Trim();
            if(!UntranslatedGameWords.References(source,read,ProtectedWords,label).ContainsKey(token)
                || read(slot) is not {Length:>0} word || (label!=word+" "+token && label!=token+" "+word))continue;
            if(LabelPattern(shape,read,true)!=null)return true;
        }
        return false;
    }

    // A missing exact label can use separately translated words while its peers await repair.
    // Never export that provisional source order as a learned translated pattern.
    private string? LabelPattern(string shape,Func<string,string?> read,bool compose=false)
    {
        string[] examples;
        lock(gate)examples=namedLabels.TryGetValue(shape,out var peers)&&peers.Count is >=2 and <=128?peers.ToArray():[];
        var voters=new HashSet<string>(StringComparer.Ordinal);
        var incomplete=new HashSet<string>(StringComparer.Ordinal);
        string? pattern=null;
        foreach(string example in examples)
        {
            if(read(example) is not {Length:>0 and <=256} label)continue;
            var slot=shape[0]=='<'?example[(shape.Length-1)..]:example[..^(shape.Length-1)];
            if(read(slot) is not {Length:>0} word)continue;
            string fixedWord=shape[1..].Trim();
            var refs=ManualExamples?.ContainsKey(example)==true?null:UntranslatedGameWords.References(example,read,ProtectedWords,label);
            if(refs is {Count:>0})
            {
                if(refs.ContainsKey(fixedWord) && (label==word+" "+fixedWord || label==fixedWord+" "+word))incomplete.Add(word);
                continue;
            }
            int at=label.IndexOf(word,StringComparison.Ordinal);
            if(at<0 || label.Any(char.IsControl) || label.IndexOf(word,at+word.Length,StringComparison.Ordinal)>=0)return null;
            var before=label[..at];var after=label[(at+word.Length)..];
            if(!before.Any(char.IsLetter)&&!after.Any(char.IsLetter))return null;
            // The name must remain a whole word in a Latin-script translation.
            if(before.Length>0 && char.IsAsciiLetter(before[^1]) && char.IsAsciiLetter(word[0])
                ||after.Length>0 && char.IsAsciiLetter(after[0]) && char.IsAsciiLetter(word[^1]))return null;
            string candidate=before+HeadSlot+after;
            if(pattern!=null && pattern!=candidate)return null;
            pattern=candidate;voters.Add(word);
        }
        if(voters.Count>=2)return pattern;
        if(compose && voters.Count==0 && incomplete.Count>=2 && read(shape[1..].Trim()) is {Length:>0} fixedText)
            return shape[0]=='<'?fixedText+" "+HeadSlot:HeadSlot+" "+fixedText;
        return null;
    }

    internal Dictionary<string,string[]> ExportLabelNames(Func<string,string?> read)
    {
        string[] shapes;
        lock(gate)shapes=namedLabels.Where(p=>p.Value.Count is >=2 and <=128).Select(p=>p.Key).ToArray();
        var result=new Dictionary<string,string[]>(StringComparer.Ordinal);
        foreach(string shape in shapes)
        {
            if(LabelPattern(shape,read) is {} pattern)result[shape]=pattern.Split(HeadSlot,StringSplitOptions.None);
            if(result.Count>=512)break;
        }
        return result;
    }
}
