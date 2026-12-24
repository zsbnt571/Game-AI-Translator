using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

// A target name may have several source spellings. Only the forward mapping
// identifies a person; an unexpected target label alone never identifies one.
internal sealed class WrongPersonReview
{
    private static readonly ConditionalWeakTable<TranslationWorkspaceStore.Document,WrongPersonReview> snapshots=new();
    internal static WrongPersonReview For(TranslationWorkspaceStore.Document doc)=>snapshots.GetValue(doc,d=>new(d));
    private readonly Dictionary<string,string> names;
    private readonly Dictionary<string,string[]> owners;
    private readonly HashSet<string> unsafeLabels;
    private readonly ILookup<string,string> otherSources;
    private readonly Dictionary<string,string[]> aliases;
    private readonly LiteralTermMatcher? targetPattern;
    private static readonly Regex Heading = new(@"^[\p{L}\p{M}\p{N} /&.'’：:【】_-]{1,72}$",RegexOptions.CultureInvariant);
    private static readonly Regex OpenQuote = new(@"^\s*[""“「『]",RegexOptions.CultureInvariant);

    internal WrongPersonReview(TranslationWorkspaceStore.Document doc)
    {
        names=doc.Terms.Where(p=>GameNameConsistency.Proper(doc.NameKinds.GetValueOrDefault(p.Key)) &&
            !doc.RemovedNames.ContainsKey(p.Key) && p.Key.Length>0 && p.Value.Length>0)
            .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        TranslationGlossary.Register(names,doc.TermRules);
        TranslationGlossary.RegisterNames(names,doc);
        owners=names.GroupBy(p=>p.Value,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Select(p=>p.Key).ToArray(),StringComparer.Ordinal);
        otherSources=doc.Terms.Where(p=>!names.ContainsKey(p.Key)).Concat(doc.RemovedNames)
            .ToLookup(p=>p.Value,p=>p.Key,StringComparer.Ordinal);
        unsafeLabels=otherSources.Where(group=>owners.TryGetValue(group.Key,out var keys) &&
            group.Any(k=>!keys.Any(owner=>k.Contains(owner,StringComparison.OrdinalIgnoreCase))))
            .Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
        aliases=names.Keys.ToDictionary(k=>k,k=>(doc.NameAliases.GetValueOrDefault(k)??[]).Concat(doc.RetiredTerms.GetValueOrDefault(k)??[]).Append(k).ToArray(),StringComparer.Ordinal);
        // Longer proper names, retired names and other dictionary terms shield
        // the text they cover from replacement of a shorter label inside them.
        var labels=doc.Terms.Values.Concat(doc.RemovedNames.Values).Concat(doc.NameAliases.Values.SelectMany(x=>x))
            .Where(s=>s.Length>0).Distinct(StringComparer.Ordinal).OrderByDescending(s=>s.Length).ToArray();
        if(names.Count>0)targetPattern=new LiteralTermMatcher(string.Join("|",labels.Select(TranslationGlossary.PatternFor)),RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    }

    internal GameNameConsistency.Inspection Inspect(IReadOnlyDictionary<string,string> rows,TranslationWorkspaceStore.Document doc,EmbeddedTextSyntax syntax,IReadOnlySet<string>? limit=null)
    {
        var changes=new List<GameNameConsistency.Change>();
        var pending=new List<GameNameConsistency.Finding>();
        foreach(var (source,before) in rows){
            if(doc.Manual.ContainsKey(source))continue;
            var changed=new HashSet<string>(StringComparer.Ordinal);
            string after=Review(source,before,syntax,limit,changed,(name,why)=>pending.Add(new(source,name,why)));
            if(after!=before)changes.Add(new(source,before,after,changed.ToArray()));
        }
        return new(changes,pending);
    }

    internal string Review(string source,string before,EmbeddedTextSyntax syntax,IReadOnlySet<string>? limit=null,
        HashSet<string>? changed=null,Action<string,string>? pending=null)
    {
        if(targetPattern==null || GameResourcePath.IsFile(source))return before;
        int sep=source.IndexOf('\n'),targetSep=before.IndexOf('\n');
        if(sep>=0){
            string header=source[..sep].Trim().Trim('【','】',':','：').Trim();
            bool isHeader=names.ContainsKey(header)||CatalogueNameReview.SpeakerNames(source[..sep]).Any()||
                Heading.IsMatch(header) && header.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Length<=6 &&
                header.Length>0 && char.IsLetter(header[0]) && OpenQuote.IsMatch(source[(sep+1)..]);
            if(isHeader){
                if(targetSep<0){
                    FlagUnalignedHeader(source,before,syntax,limit,pending);return before;
                }
                var translatedHeader=TranslationNameBody.Editable(before[..targetSep],syntax).Trim();
                if(translatedHeader.Length>0 && !Heading.IsMatch(translatedHeader)){
                    FlagUnalignedHeader(source,before,syntax,limit,pending);return before;
                }
                var speaker=Part(source[..sep],before[..targetSep],syntax,limit,changed,pending);
                var body=Part(source[(sep+1)..],before[(targetSep+1)..],syntax,limit,changed,pending);
                string candidate=speaker+"\n"+body;
                return candidate==before || TranslationWorkspaceStore.Valid(source,candidate,syntax)?candidate:before;
            }
        }
        string result=Part(source,before,syntax,limit,changed,pending);
        return result==before || TranslationWorkspaceStore.Valid(source,result,syntax)?result:before;
    }

    // Some providers emit the wrong person's literal label instead of a
    // protected name token. Recover only if applying the same bilingual rule
    // proves exactly which literal was meant for that single missing token.
    internal string RecoverMissingLock(string source,string reply,string[] codes,EmbeddedTextSyntax syntax,int missing)
    {
        if(targetPattern==null)return reply;
        string Expand(string s)=>Regex.Replace(s,@"⟦RPG(\d+)⟧",m=>
            int.TryParse(m.Groups[1].Value,out var index)&&(uint)index<(uint)codes.Length?codes[index]:m.Value);
        string original=Expand(reply);
        string checkedText=Review(source,original,syntax);
        if(checkedText==original)return reply;
        string marker="⟦RPG"+missing+"⟧";
        string? result=null;
        foreach(Match m in targetPattern.Matches(reply)){
            if(!owners.ContainsKey(m.Value)||m.Value==codes[missing])continue;
            string trial=reply[..m.Index]+marker+reply[(m.Index+m.Length)..];
            if(Expand(trial)!=checkedText)continue;
            if(result!=null)return reply;
            result=trial;
        }
        return result??reply;
    }

    private void FlagUnalignedHeader(string source,string before,EmbeddedTextSyntax syntax,IReadOnlySet<string>? limit,Action<string,string>? pending)
    {
        if(pending==null)return;
        var counts=TranslationGlossary.NameOccurrences(names,TranslationNameBody.Editable(source,syntax));
        var visible=TranslationNameBody.Editable(before,syntax);
        if(!targetPattern!.Matches(visible).Any(m=>owners.TryGetValue(m.Value,out var keys)&&!keys.Any(counts.ContainsKey)))return;
        foreach(var k in counts.Keys)
            if((limit==null||limit.Contains(k))&&!visible.Contains(names[k],StringComparison.Ordinal))pending(k,"说话人行与正文无法分别对齐");
    }

    private string Part(string source,string target,EmbeddedTextSyntax syntax,IReadOnlySet<string>? limit,
        HashSet<string>? changed,Action<string,string>? pending)
    {
        string original=TranslationNameBody.Editable(source,syntax);
        var counts=TranslationGlossary.NameOccurrences(names,original);
        if(counts.Count==0)return target;
        string visible=TranslationNameBody.Editable(target,syntax);
        var matches=targetPattern!.Matches(visible);
        var seen=matches.GroupBy(m=>m.Value,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.Ordinal);
        var missing=counts.Keys.Where(k=>!seen.ContainsKey(names[k]) && !seen.Keys.Any(t=>t.Contains(names[k],StringComparison.Ordinal))).ToArray();
        if(missing.Length==0)return target;
        var extra=seen.Keys.Where(t=>owners.TryGetValue(t,out var sources) && !sources.Any(counts.ContainsKey)).ToArray();
        if(extra.Length==0){
            if(counts.Count>1 && seen.Any(p=>owners.ContainsKey(p.Key)&&p.Value>counts.Where(k=>names[k.Key]==p.Key).Sum(k=>k.Value)))
                foreach(var key in missing)pending?.Invoke(key,"同一部分原文同时出现两个名字");
            return target;
        }
        var keyName=missing[0];
        if(limit!=null&&!limit.Contains(keyName))return target;
        string Keep(string why){foreach(var k in missing)pending?.Invoke(k,why);return target;}
        if(missing.Length!=1 || extra.Length!=1)return Keep("同一部分有多个可能对应的人名或地名");
        string old=extra[0],wanted=names[keyName];
        if(owners[old].Concat(otherSources[old]).Any(k=>original.Contains(k,StringComparison.OrdinalIgnoreCase)))return Keep("原文可能同时提到旧译名的另一位使用者");
        // An unmatched opening or closing parenthesis on just one side often
        // identifies a different slice of dialogue from the same resource.
        static int Parentheses(string s)=>s.Count(c=>c is '(' or '（')-s.Count(c=>c is ')' or '）');
        if(Parentheses(original)!=Parentheses(visible))return Keep("原文和译文的括号边界不一致，可能属于不同片段");
        if(seen[old]!=counts[keyName])return Keep("同一部分原名与旧译名的出现次数不一致");
        if(owners[old].Any(owner=>RelatedSpelling(keyName,owner)))
            return Keep("原名与另一条目的拼写或长短形式接近，不能确认是不同人物");
        if(keyName.Split(' ').Any(GameTerminologyClassification.BareTitle) &&
            matches.Any(m=>m.Value==old && HasTitleAtEdge(visible,m)))
            return Keep("旧译名紧邻称呼，不能确定替换后称呼仍然正确");
        if(!WholeWords(visible,matches.Where(m=>m.Value==old)))
            return Keep("旧译名横跨另一个词的边界");
        if(old.Length<2 || unsafeLabels.Contains(old) || TranslationNameSafety.CommonWord(old) || TranslationNameSafety.CommonWord(wanted) ||
            aliases[keyName].Any(a=>a!=old && a!=wanted && seen.ContainsKey(a)))
            return Keep("旧译名可能是普通词、其他词的一部分或已有不同译法");
        string candidate=TranslationNameBody.Transform(target,syntax,body=>targetPattern.Replace(body,m=>m.Value==old?wanted:m.Value));
        // A protected token is never a writable occurrence. Prove that the
        // visible change can be reproduced using only the intended name spans.
        string replaced=targetPattern.Replace(visible,m=>m.Value==old?wanted:m.Value);
        if(!OnlyNamesChanged(target,candidate,old,wanted,counts[keyName]) ||
            TranslationNameBody.Editable(candidate,syntax)!=replaced ||
            TranslationNameSafety.NewRepetitionOutsideNames(source,target,candidate,[wanted])||
            candidate.Contains(wanted+wanted,StringComparison.Ordinal)&&!target.Contains(wanted+wanted,StringComparison.Ordinal))
            return Keep("替换会改变相邻文字或格式");
        if(candidate!=target)changed?.Add(keyName);
        return candidate;
    }

    private static bool RelatedSpelling(string a,string b)
    {
        if(a.Split(' ').Contains(b,StringComparer.OrdinalIgnoreCase)||b.Split(' ').Contains(a,StringComparer.OrdinalIgnoreCase))return true;
        // A single inserted letter frequently distinguishes two attested spellings.
        // This pass cannot establish that they are two different people.
        if(Math.Min(a.Length,b.Length)<4||Math.Abs(a.Length-b.Length)!=1)return false;
        if(a.Length>b.Length)(a,b)=(b,a);
        int i=0;
        while(i<a.Length && a[i]==b[i])i++;
        return a.AsSpan(i).SequenceEqual(b.AsSpan(i+1));
    }

    private static readonly Regex TitleEnd=new(@"(?:\b(?:mr|mrs|ms|dr|sir|lady|lord|madame|monsieur|frau|herr|señora?|señorita)\.?\s*|先生|女士|夫人|小姐|殿下|夫君|さん|様)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex TitleStart=new(@"^\s*(?:先生|女士|夫人|小姐|殿下|夫君|さん|さま|ちゃん|様|님|씨)",RegexOptions.CultureInvariant);
    private static bool HasTitleAtEdge(string text,Match m)=>TitleEnd.IsMatch(text[..m.Index])||TitleStart.IsMatch(text[(m.Index+m.Length)..]);

    // Windows ICU supplies dictionary boundaries for scripts without spaces.
    // Pin the original UTF-16 buffer for the full life of the ICU iterator.
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr ubrk_open(int kind,[MarshalAs(UnmanagedType.LPStr)] string locale,IntPtr buffer,int length,ref int error);
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern byte ubrk_isBoundary(IntPtr iterator,int offset);
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)] private static extern void ubrk_close(IntPtr iterator);
    private static bool WholeWords(string text,IEnumerable<Match> spans)
    {
        var words=spans.ToArray();
        bool isolated=words.All(m=>TranslationNameSafety.Isolated(text,m.Index,m.Length));
        if(isolated)return true;
        var pin=GCHandle.Alloc(text,GCHandleType.Pinned);
        IntPtr it=IntPtr.Zero;
        try{
            int error=0;
            it=ubrk_open(1,"",pin.AddrOfPinnedObject(),text.Length,ref error);
            return error<=0 && it!=IntPtr.Zero && words.All(m=>ubrk_isBoundary(it,m.Index)!=0 && ubrk_isBoundary(it,m.Index+m.Length)!=0);
        }
        catch(DllNotFoundException){return false;}
        catch(EntryPointNotFoundException){return false;}
        finally{if(it!=IntPtr.Zero)ubrk_close(it);pin.Free();}
    }

    private static bool OnlyNamesChanged(string oldText,string newText,string oldName,string newName,int expected)
    {
        int i=0,j=0,count=0;
        while(i<oldText.Length && j<newText.Length){
            if(oldText.AsSpan(i).StartsWith(oldName,StringComparison.Ordinal) && newText.AsSpan(j).StartsWith(newName,StringComparison.Ordinal)){
                i+=oldName.Length;j+=newName.Length;count++;continue;
            }
            if(oldText[i++]!=newText[j++])return false;
        }
        return i==oldText.Length && j==newText.Length && count==expected;
    }
}
