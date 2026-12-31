using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class RenpyTranslationText
{
    // Older installed bridges may still observe the engine's exception page.
    // It contains source paths and code. Keep it out of both translation lanes.
    internal static bool IsDiagnostic(string text)=>
        text.Contains("{a=edit:",StringComparison.Ordinal)||
        (text.Contains("File \"",StringComparison.Ordinal)&&text.Contains("\", line ",StringComparison.Ordinal)&&
         (text.Contains(".rpy",StringComparison.Ordinal)||text.Contains(".py\"",StringComparison.Ordinal)||
          text.Contains("traceback:",StringComparison.Ordinal)||text.Contains("Traceback (most recent call last):",StringComparison.Ordinal)));

    private sealed record Proof(string Inputs,string[] Names);
    private static readonly AsyncLocal<IReadOnlySet<string>?> current=new();
    private static readonly Regex Argument=new("""^\[(?<fn>[A-Za-z_]\w*)[ \t]*\([ \t]*(?<q>['"])(?<text>(?:(?!\k<q>)[^\[\]{}\\%\r\n])+)\k<q>""",RegexOptions.CultureInvariant);
    private static Match? DisplayArgument(string code)
    {
        var head=Argument.Match(code);
        if(!head.Success)return null;
        int i=head.Length;
        while(i<code.Length && code[i] is ' ' or '\t')i++;
        if(i==code.Length || code[i] is not (',' or ')'))return null;
        var closers=new Stack<char>();closers.Push(')');
        char quote='\0';
        for(;i<code.Length;i++)
        {
            char c=code[i];
            if(c is '\r' or '\n')return null;
            if(quote!='\0'){if(c=='\\')i++;else if(c==quote)quote='\0';continue;}
            if(c is '\'' or '"'){quote=c;continue;}
            if(c is '(' or '[' or '{'){if(closers.Count>=64)return null;closers.Push(c=='('?')':c=='['?']':'}');continue;}
            if(c is ')' or ']' or '}')
            {
                if(closers.Pop()!=c)return null;
                if(closers.Count==0)return i==code.Length-2 && code[^1]==']'?head:null;
            }
            if(c=='#')return null;
        }
        return null;
    }
    private static string ProofPath(string exe)=>Path.Combine(RenpyGameAdapter.Storage(exe),"display-functions.json");
    private static string Fingerprint(string exe)
    {
        var game=Path.Combine(Path.GetDirectoryName(exe)!,"game");
        var files=RenpyOfflineCatalog.Files(game).Where(f=>!(f.EndsWith(".rpyc",StringComparison.OrdinalIgnoreCase)||f.EndsWith(".rpymc",StringComparison.OrdinalIgnoreCase))||!File.Exists(f[..^1])).Order(StringComparer.OrdinalIgnoreCase).Select(f=>{
            var info=new FileInfo(f);return Path.GetRelativePath(game,f)+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks;});
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",files))));
    }
    internal static void SaveVerified(string exe,string[] names)
    {
        string path=ProofPath(exe);
        TranslationStorage.WriteJson(path,new Proof(Fingerprint(exe),names));
    }
    internal static IReadOnlySet<string>? EnsurePlaybackProof(string exe, ApiSettings settings, CancellationToken token)
    {
        try
        {
            if(ReadPlaybackProof(exe) is {} existing)return existing;
            RenpyOfflineCatalog.Read(GameDetector.Detect(exe),settings,token);
            return ReadPlaybackProof(exe);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException)
        {
            // Runtime can still show original text if the offline reader is unavailable.
            System.Diagnostics.Trace.TraceWarning("Ren'Py: "+error.Message);
            return null;
        }
    }
    private static readonly Regex ArgumentSpans=new(@"⟦RPG(?<open>\d+)⟧(?<value>[^⟦⟧\r\n]+)(?=⟦RPG(?<close>\d+)⟧)",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    internal static IEnumerable<KeyValuePair<string,string>> NameFields(string source,string target)
    {
        if(current.Value is not {Count:>0}||!source.Contains('[')||!target.Contains('['))yield break;
        var a=Protect(source);var b=Protect(target);
        if(!a.Codes.SequenceEqual(b.Codes,StringComparer.Ordinal))yield break;
        var spans=ArgumentSpans;
        var targets=spans.Matches(b.Text).ToDictionary(m=>m.Groups["open"].Value);
        foreach(Match m in spans.Matches(a.Text)){
            var i=int.Parse(m.Groups["open"].Value);
            if(i>=a.Codes.Length||!a.Codes[i].StartsWith('[')||!(a.Codes[i].EndsWith('"')||a.Codes[i].EndsWith('\'')))continue;
            if(targets.TryGetValue(m.Groups["open"].Value,out var other)&&m.Groups["close"].Value==other.Groups["close"].Value)
                yield return new(m.Groups["value"].Value,other.Groups["value"].Value);
        }
    }
    internal static string SetNameFields(string source,string target,string original,string previous,string chosen)
    {
        var authorized=new Dictionary<(string,string),string>();
        foreach(var span in NameFields(source,target))
        {
            if(span.Key==original && span.Value==previous){authorized[(span.Key,span.Value)]=chosen;continue;}
            string head=Regex.Escape(original[..1]);
            var stutter=Regex.Match(span.Key,@"^(?:"+head+@"[-‐‑–…])+"+Regex.Escape(original)+"$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(!stutter.Success)continue;
            string prefix=span.Key[..^original.Length];
            string translatedPrefix=Regex.Replace(prefix,head,_=>previous[..1],RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(span.Value==prefix+previous || span.Value==translatedPrefix+previous)
                authorized[(span.Key,span.Value)]=chosen==original?span.Key:translatedPrefix+chosen;
        }
        if(authorized.Count==0)return target;
        var a=Protect(source);var b=Protect(target);
        var positions=ArgumentSpans.Matches(a.Text).Where(span=>a.Codes[int.Parse(span.Groups["open"].Value)].StartsWith('['))
            .ToDictionary(span=>(span.Groups["open"].Value,span.Groups["close"].Value),span=>span.Groups["value"].Value);
        string updated=ArgumentSpans.Replace(b.Text,span=>
            positions.TryGetValue((span.Groups["open"].Value,span.Groups["close"].Value),out var key) &&
            authorized.TryGetValue((key,span.Groups["value"].Value),out var value)?
                span.Value[..(span.Groups["value"].Index-span.Index)]+value:span.Value);
        return RpgTranslationText.Restore(updated,b.Codes);
    }
    // These Chinese senses apply only when the syntax of the complete English
    // sentence identifies the role of the author's displayed word unambiguously.
    internal static IEnumerable<(string Open,string Close,string Source,string Target)> ContextualStyleTerms(string source)
    {
        if(current.Value is not {Count:>0} || !source.Contains('['))yield break;
        var a=Protect(source);
        foreach(Match span in ArgumentSpans.Matches(a.Text))
        {
            string word=span.Groups["value"].Value;
            if(!word.Equals("cum",StringComparison.OrdinalIgnoreCase))continue;
            string open=span.Groups["open"].Value,close=span.Groups["close"].Value;
            if(!int.TryParse(open,out var n)||n<0||n>=a.Codes.Length||!a.Codes[n].StartsWith('[')||
                !(a.Codes[n].EndsWith('"')||a.Codes[n].EndsWith('\'')))continue;
            string prefix=Regex.Replace(a.Text[..span.Index],@"⟦RPG\d+⟧","").TrimEnd();
            string? sense=Regex.IsMatch(prefix,@"\b(?:about to|going to|want to|need to|gonna)$",RegexOptions.IgnoreCase)?"射":
                Regex.IsMatch(prefix,@"\b(?:covered in|covered with|full of)$",RegexOptions.IgnoreCase)?"精液":null;
            if(sense!=null)yield return(open,close,word,sense);
        }
    }
    internal static bool StyleTermsMatch(string source,string translated)
    {
        var required=ContextualStyleTerms(source).ToArray();
        if(required.Length==0)return true;
        var target=Protect(translated);
        return required.All(term=>ArgumentSpans.Matches(target.Text).Any(span=>
            span.Groups["open"].Value==term.Open && span.Groups["close"].Value==term.Close &&
            span.Groups["value"].Value.Contains(term.Target,StringComparison.Ordinal)));
    }

    internal static bool HasContextualField(string source) =>
        current.Value is {Count:>0} && source.Contains('[') &&
        Protect(source,true).Codes.Any(c=>c.Contains('\u0001'));
    private sealed class Scope(IReadOnlySet<string>? prior):IDisposable
    {public void Dispose()=>current.Value=prior;}
    private static readonly Regex PossibleDisplayCall=new("""\[[A-Za-z_]\w*[ \t]*\([ \t]*['"]""",RegexOptions.CultureInvariant);
    internal static bool PossibleDisplayArgument(string source)=>source.Contains('[')&&PossibleDisplayCall.IsMatch(source);
    internal static bool HasPlaybackProof=>current.Value is not null;
    internal static IDisposable ForGame(string exe)
    {
        var old=current.Value;
        current.Value=ReadPlaybackProof(exe);
        return new Scope(old);
    }
    internal static void UsePlaybackProof(IReadOnlySet<string>? names)=>current.Value=names;
    internal static long PlaybackProofStamp(string exe)=>File.GetLastWriteTimeUtc(ProofPath(exe)).Ticks;
    internal static IReadOnlySet<string>? ReadPlaybackProof(string exe)
    {
        try
        {
            string file=ProofPath(exe);
            if(File.Exists(file)&&new FileInfo(file).Length<65536&&JsonSerializer.Deserialize<Proof>(File.ReadAllBytes(file)) is {} proof&&proof.Inputs==Fingerprint(exe))
                return proof.Names.ToHashSet(StringComparer.Ordinal);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){ }
        return null;
    }

    // Old-style Ren'Py say text uses Python mapping interpolation. A percent
    // sign in prose has no special meaning here unless it forms a complete token.
    private static readonly Regex PercentToken=new(@"\G(?:%%|%[A-Za-z_][A-Za-z_0-9]*%|%[sdif](?![A-Za-z_])|%\([A-Za-z_][A-Za-z_0-9]*\)[#0 +\-]*[0-9]*(?:\.[0-9]*)?[hlL]?[diouxXeEfFgGcrsa])",RegexOptions.CultureInvariant);
    internal static bool Variable(string code)=>
        code.StartsWith('[')&&!code.StartsWith("[[",StringComparison.Ordinal)||code.StartsWith("%(",StringComparison.Ordinal);

    // Protect the literal template before any game variables are evaluated. Nested
    // indexing and quoted brackets are legal inside Ren'Py interpolation expressions.
    internal static (string Text,string[] Codes) Protect(string value,bool groupArguments=false)
    {
        var text=new StringBuilder();var codes=new List<string>();
        for(int i=0;i<value.Length;i++)
        {
            char opening=value[i];
            if(opening=='%')
            {
                var token=PercentToken.Match(value,i);
                if(token.Success)
                {
                    text.Append("⟦RPG").Append(codes.Count).Append('⟧');
                    codes.Add(token.Value);
                    i+=token.Length-1;
                    continue;
                }
            }
            if(opening is not ('[' or '{')){text.Append(opening);continue;}
            int end=i+1;
            if(end<value.Length&&value[end]==opening)end++;
            else
            {
                char closing=opening=='['?']':'}',quote='\0';int depth=1;
                for(;end<value.Length;end++)
                {
                    char c=value[end];
                    if(quote!='\0'){if(c=='\\'){end++;continue;}if(c==quote)quote='\0';continue;}
                    if(opening=='['&&c is ('\'' or '"')){quote=c;continue;}
                    if(c==opening)depth++;
                    if(c==closing&&--depth==0)break;
                }
                if(end>=value.Length){text.Append(opening);continue;}
                end++;
            }
            string code=value[i..end];
            if(opening=='[' && Regex.IsMatch(code,@"^\[[\p{L}\p{N} ,’'…:;!?.。！？-]+\]$") &&
                (Regex.IsMatch(code,@"\p{L}\s+\p{L}")||Regex.IsMatch(code,@"[.!?。！？…]\]$")) &&
                !Regex.IsMatch(code,@"^\[[a-zA-Z_]\w*\s+(?:(?:not\s+in|is\s+not|in|is|or|and)\s+[a-zA-Z_]\w*|if\s+\w+\s+else\s+\w+)\]$",RegexOptions.CultureInvariant))
            {
                text.Append(code);i=end-1;continue;
            }
            var argument=opening=='[' && current.Value is {Count:>0} ? DisplayArgument(code):null;
            if(argument is {Success:true} && current.Value!.Contains(argument.Groups["fn"].Value))
            {
                var literal=argument.Groups["text"];
                if(groupArguments)
                {
                    text.Append("⟦RPG").Append(codes.Count).Append('⟧');
                    codes.Add(code[..literal.Index]+"\u0001"+code[(literal.Index+literal.Length)..]);
                    i=end-1;continue;
                }
                text.Append("⟦RPG").Append(codes.Count).Append('⟧');codes.Add(code[..literal.Index]);
                text.Append(literal.Value);
                text.Append("⟦RPG").Append(codes.Count).Append('⟧');codes.Add(code[(literal.Index+literal.Length)..]);
            }
            else {text.Append("⟦RPG").Append(codes.Count).Append('⟧');codes.Add(code);}
            i=end-1;
        }
        return(text.ToString(),codes.ToArray());
    }
}
