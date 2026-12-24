using System.Globalization;

namespace ScreenshotTranslationUiTester;

internal sealed class DisplayDecorationIndex
{
    private readonly SortedSet<string> sources;
    // Empty owner marks two distinct authored spellings. Never guess between them.
    private readonly Dictionary<string,string> boundaries=new(StringComparer.Ordinal);
    private void Register(string source)
    {
        string key=DisplayBoundaryAliases.Key(source);
        if(key.Length==0||key==source)return;
        if(!boundaries.TryAdd(key,source)&&boundaries[key]!=source)boundaries[key]="";
    }
    internal DisplayDecorationIndex(IEnumerable<string> originals)
    {
        sources=new SortedSet<string>(originals.Where(s=>s.Length>0),StringComparer.Ordinal);
        foreach(string source in sources)Register(source);
    }
    internal sealed record Match(string Source,string Prefix,string Suffix,string Ellipsis,int Visible)
    {
        internal bool Boundary {get;init;}
        internal string Render(string translation)
        {
            if(Boundary)return Prefix+translation.Trim(' ','\r','\n','\t')+Suffix;
            if(Ellipsis.Length==0)return Prefix+translation+Suffix;
            var points=StringInfo.ParseCombiningCharacters(translation);
            if(points.Length<=1)return Prefix+translation+Ellipsis+Suffix;
            int take=Math.Clamp((int)Math.Round(points.Length*Visible/(double)Source.Length),1,points.Length-1);
            int stop=points[take];
            // A Latin/Cyrillic/etc. word may span several graphemes. Prefer its start;
            // if it is the first word, keep it whole. CJK characters can break individually.
            // Work in grapheme indices so a combining mark, emoji sequence or surrogate pair stays intact.
            bool Word(int i)
            {
                if(i<0||i>=points.Length)return false;
                var rune=System.Text.Rune.GetRuneAt(translation,points[i]);
                int code=rune.Value;
                return System.Text.Rune.IsLetterOrDigit(rune) && !(code is >=0x2e80 and <=0x9fff or >=0xf900 and <=0xfaff
                    or >=0x20000 and <=0x323af);
            }
            bool InsideWord(int i)=>Word(i)||(i>0&&i<points.Length-1
                &&translation[points[i]] is ('\'' or '’' or '-' or '‑')&&Word(i-1)&&Word(i+1));
            if(InsideWord(take-1)&&InsideWord(take))
            {
                int left=take;
                while(left>0&&InsideWord(left-1))left--;
                if(left>0)stop=points[left];
                else
                {
                    while(take<points.Length&&InsideWord(take))take++;
                    stop=take==points.Length?translation.Length:points[take];
                }
            }
            string preview=translation[..stop].TrimEnd().TrimEnd('…','.');
            return Prefix+preview+Ellipsis+Suffix;
        }
    }
    internal void AddCatalog(IEnumerable<string> texts)
    {
        lock(sources)foreach(string text in texts)if(sources.Add(text))Register(text);
    }
    // A partial resource scan cannot disprove an existing, independently prepared literal.
    // Keep these literals separate: they may protect their own translation but cannot create projections.
    private IReadOnlySet<string>? preparedLiterals;
    internal void UsePreparedLiterals(IReadOnlySet<string>? literals)
    {
        lock(sources)preparedLiterals=literals;
    }
    internal bool IsAuthored(string text)
    {
        lock(sources)return sources.Contains(text)||preparedLiterals?.Contains(text)==true;
    }
    internal static bool MayHaveDecoration(string shown)=>shown.Length>=2&&!shown.Contains('\n')&&!shown.Contains('\r')&&
        (char.IsWhiteSpace(shown[0])||char.IsWhiteSpace(shown[^1])||"—–-•●▪‣“‘«「『\"".Contains(shown[0])
          ||"—–-•●▪‣*".Contains(shown[^1])||shown.EndsWith('…')||shown.EndsWith("...",StringComparison.Ordinal));
    // Authored short labels take precedence over a longer line with the same beginning.
    internal bool IsReveal(string shown,bool grew)
    {
        string prefix=DisplayBoundaryAliases.Key(shown);
        if(prefix.Length<2)return false;
        lock(sources)
        {
            if(sources.Contains(shown)||sources.Contains(prefix)||preparedLiterals?.Contains(shown)==true)return false;
            foreach(string line in sources.GetViewBetween(prefix,prefix+char.MaxValue))
                if(line.Length>prefix.Length&&(grew||CutWord(prefix,line)))return true;
            return false;
        }
    }
    internal static bool CutWord(string prefix,string line)=>prefix.Contains('\n')&&prefix.Length>=8&&
        line.Length>prefix.Length&&line.StartsWith(prefix,StringComparison.Ordinal)&&
        char.IsLetter(prefix[^1])&&char.IsLetter(line[prefix.Length]);
    internal Match? Find(string shown)
    {
        if(shown.Length==0)return null;
        lock(sources)
        {
            if(sources.Contains(shown)||preparedLiterals?.Contains(shown)==true)return null;
            string key=DisplayBoundaryAliases.Key(shown);
            string? owner=boundaries.GetValueOrDefault(key);
            if(sources.Contains(key))owner=owner==null?key:null;
            if(!string.IsNullOrEmpty(owner))
            {
                int first=shown.Length-shown.TrimStart(' ','\t','\n','\r').Length;
                int last=shown.TrimEnd(' ','\t','\n','\r').Length;
                return new(owner,shown[..first],shown[last..],"",0){Boundary=true};
            }
        }
        if(!MayHaveDecoration(shown))return null;
        lock(sources)return FindMatch(shown);
    }
    private Match? FindMatch(string shown)
    {
        // A literal authored by the game has its own translation, including its exact spacing.
        if(sources.Contains(shown)||preparedLiterals?.Contains(shown)==true)return null;
        int start=0,end=shown.Length;
        while(start<end&&char.IsWhiteSpace(shown[start]))start++;
        while(end>start&&char.IsWhiteSpace(shown[end-1]))end--;
        if(end<=start)return null;
        if(start+1<end&&"—–-•●▪‣".Contains(shown[start])&&char.IsWhiteSpace(shown[start+1]))
        {start++;while(start<end&&char.IsWhiteSpace(shown[start]))start++;}
        if(end-start>1&&"—–-•●▪‣".Contains(shown[end-1])&&char.IsWhiteSpace(shown[end-2]))
        {end--;while(end>start&&char.IsWhiteSpace(shown[end-1]))end--;}
        if(end-start>2&&(shown[start],shown[end-1]) is (('“','”') or ('‘','’') or ('«','»') or ('「','」') or ('『','』') or ('"','"')))
        {start++;end--;}
        if(end>start+1&&end-start<=84&&shown[end-1]=='*')
        {
            int marker=end-1;
            while(marker>start&&char.IsWhiteSpace(shown[marker-1]))marker--;
            if(marker>start&&shown[marker-1]=='+')marker--;
            while(marker>start&&char.IsWhiteSpace(shown[marker-1]))marker--;
            string label=shown[start..marker];
            if(label.Length>0&&sources.Contains(label))return new(label,shown[..start],shown[marker..],"",label.Length);
        }
        string body=shown[start..end];
        if((start!=0||end!=shown.Length)&&sources.Contains(body))return new(body,shown[..start],shown[end..],"",body.Length);
        string ellipsis=body.EndsWith('…')?"…":body.EndsWith("...",StringComparison.Ordinal)?"...":"";
        if(ellipsis.Length==0)return null;
        string prefix=body[..^ellipsis.Length].TrimEnd();
        if(prefix.Length==0||prefix.IndexOfAny(['<','>','[',']','{','}','\\'])>=0)return null;
        string? candidate=null;
        foreach(string s in sources.GetViewBetween(prefix,prefix+char.MaxValue))
        {
            if(s.Length==prefix.Length)return null;
            if(candidate!=null||s.Contains('\n')||s.IndexOfAny(['<','>','[',']','{','}','\\'])>=0)return null;
            candidate=s;
        }
        return candidate==null?null:new(candidate,shown[..start],shown[end..],ellipsis,prefix.Length);
    }
}
