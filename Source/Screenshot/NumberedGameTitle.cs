using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// A sequel number belongs to the preceding name, not to a version, day or
// quantity elsewhere in the sentence. Only bind an exact, published title.
// This never infers a title from a pathname, player name or arbitrary number.
internal sealed class NumberedGameTitle
{
    private readonly string exe,title,stem,number;
    private readonly Regex mention;
    private readonly object gate=new();
    private readonly Dictionary<string,string> learned=new(StringComparer.OrdinalIgnoreCase);

    private NumberedGameTitle(string exe,string title,string stem,string number)
    {
        this.exe=exe;this.title=title;this.stem=stem;this.number=number;
        mention=new(@"(?<![\p{L}\p{N}_])"+Regex.Escape(title.Replace('’','\'')).Replace("'","['’]")+
            @"(?![\p{L}\p{N}_]|\.[0-9])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    }

    internal static NumberedGameTitle? Read(string exe)
    {
        try
        {
            string? dir=Path.GetDirectoryName(exe);
            if(string.IsNullOrEmpty(dir))return null;
            var value=GameWindowNames.PublishedTitle(exe,Path.Combine(dir,Path.GetFileNameWithoutExtension(exe)+"_Data"));
            if(value is not {Length:>=6 and <=92})return null;
            var match=Regex.Match(value,@"\A(?<name>\p{L}[\p{L}\p{M}’'&: -]{2,84}\p{L}) +(?<seq>[1-9][0-9]{0,2})\z",
                RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
            string titleStem=match.Groups["name"].Value;
            if(!match.Success||titleStem.Count(char.IsLetter)<4||!titleStem.Contains(' ')||
                Regex.IsMatch(titleStem,@"(?i)\b(?:version|update|demo|build|volume|level|chapter|part|episode|day|slot|test|edition|scene|stage|save)\z"))return null;
            return new(exe,value,titleStem,match.Groups["seq"].Value);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }

    internal static Binding? Bind(string[] sources,ApiSettings settings,IReadOnlyDictionary<string,string>? terms)
    {
        if(!settings.PreserveNumbers||TranslationLanguagePolicy.Canonical(settings.TargetLanguage)!="zh"||
            FreeTranslationProfiles.IsFree(settings.TranslationProviderKind)||
            !sources.Any(s=>s.Length>=6&&s.Any(char.IsAsciiDigit)&&s.Contains(' '))||
            GameTranslationLiterals.Title is not {} item ||
            !sources.Any(s=>item.mention.IsMatch(s))||GameBrandNames.Keep(item.title,settings))return null;
        if(terms is {Count:>0})
        {
            if(TranslationGlossary.Exact(item.title,terms) is {Length:>0} full)
                return item.ValidFull(full)?new(item,"",full):null;
            if(TranslationGlossary.Exact(item.stem,terms) is {Length:>0} part)
                return item.ValidStem(part,true)?new(item,"",item.Join(part)):null;
            // Don't mask a more granular glossary match or a character lock.
            if(TranslationGlossary.Applicable(terms,[item.title]).Count>0)return null;
        }
        if(!TranslationLanguagePolicy.ShouldTranslate(item.stem,settings))return null;
        string path=CatalogTranslationPreparation.PathFor(item.exe,settings)+".title-v1";
        lock(item.gate)
        {
            var saved=item.learned.GetValueOrDefault(path)??item.Load(path);
            if(saved!=null)item.learned[path]=saved;
            return new(item,path,saved);
        }
    }
    private static readonly Regex Allowed=new(@"\A[\p{L}\p{M}· &：:'’‐–—-]+\z",RegexOptions.NonBacktracking);
    private bool ValidStem(string text,bool user=false)=>text.Length is >=1 and <=90&&
        text.Length<=Math.Max(14,stem.Length*2)&&Allowed.IsMatch(text)&&
        (user||text.Any(c=>c is >= '\u3400' and <= '\u9fff')||text.Equals(stem,StringComparison.OrdinalIgnoreCase))&&
        !TranslationAttemptStatus.Refusal(text);
    private string Join(string value)=>value+(value.Any(c=>c is >= '\u3400' and <= '\u9fff')?"":" ")+number;
    private bool ValidFull(string value)=>value.EndsWith(number,StringComparison.Ordinal)&&ValidStem(value[..^number.Length].TrimEnd(),true);
    private string? Load(string path)
    {
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length>2048)return null;
            var rows=JsonSerializer.Deserialize<string[]>(AtomicDataRead.Text(path));
            if(rows is [string source,string translated]&&source==title&&ValidStem(translated))return Join(translated);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException){}
        return null;
    }

    // The spelling is requested as one additional item on the first batch
    // containing a mention, not as an extra network roundtrip. Streaming may
    // publish unrelated items while the title is still pending.
    internal sealed class Binding(NumberedGameTitle owner,string path,string? known)
    {
        private string? translation=known;
        private readonly Dictionary<string,List<(int Index,bool Wrap)>> slots=new(StringComparer.Ordinal);
        internal string Stem=>owner.stem;
        internal bool NeedsSpelling=>translation==null&&slots.Count>0;
        internal bool Contains(string source)=>slots.ContainsKey(source);

        internal (string Text,string[] Codes) Protect(string source,(string Text,string[] Codes) item)
        {
            if(!owner.mention.IsMatch(item.Text))return item;
            var codes=new List<string>(item.Codes);
            List<(int Index,bool Wrap)> held=[];
            string locked=owner.mention.Replace(item.Text,m=>
            {
                if(m.Index>0&&item.Text[m.Index-1] is '/' or '\\')return m.Value;
                if(m.Index+m.Length<item.Text.Length&&item.Text[m.Index+m.Length] is '/' or '\\')return m.Value;
                bool quote=m.Index>0&&"《「『“\"".Contains(item.Text[m.Index-1]);
                held.Add((codes.Count,!quote&&item.Text.Trim()!=m.Value));
                string key="⟦RPG"+codes.Count+"⟧";codes.Add(m.Value);return key;
            });
            if(held.Count==0)return item;
            slots[source]=held;return(locked,codes.ToArray());
        }

        internal void Learn(string proposal,ApiSettings settings,CancellationToken token)
        {
            if(translation!=null||!NeedsSpelling)return;
            token.ThrowIfCancellationRequested();
            var text=proposal.Trim().Trim('《','》','“','”','"','「','」').Trim();
            if(text.EndsWith(owner.number,StringComparison.Ordinal))text=text[..^owner.number.Length].TrimEnd();
            if(!owner.ValidStem(text))return;
            lock(owner.gate)
            {
                if(owner.learned.TryGetValue(path,out translation))return;
                translation=owner.Load(path);
                if(translation==null)
                {
                    token.ThrowIfCancellationRequested();
                    translation=owner.Join(text);
                    try
                    {
                        if(PortableDataStorage.Same(path,CatalogTranslationPreparation.PathFor(owner.exe,settings)+".title-v1"))
                            TranslationStorage.WriteBytes(path,JsonSerializer.SerializeToUtf8Bytes(new[]{owner.title,text}),cancellation:token);
                    }
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException)
                    {AppLog.Write("translation","title cache unavailable "+e.GetType().Name);}
                }
                owner.learned[path]=translation;
            }
        }
        internal string[]? Resolve(string source,string[] codes,string reply)
        {
            if(!slots.TryGetValue(source,out var held))return codes;
            if(translation==null)return null;
            var revised=(string[])codes.Clone();
            foreach(var (index,wrap) in held)
            {
                string key="⟦RPG"+index+"⟧";
                int start=reply.IndexOf(key,StringComparison.Ordinal);
                bool quoted=start>0&&"《「『“\"".Contains(reply[start-1]);
                revised[index]=wrap&&!quoted?"《"+translation+"》":translation;
            }
            return revised;
        }
    }
}
