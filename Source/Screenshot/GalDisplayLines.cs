namespace ScreenshotTranslationUiTester;

// Physical line separators in a displayed page belong to the game.
// Only literal rows enter the existing translation queue. A model can
// never add a new row, remove a blank one or move a control sequence.
internal sealed class GalDisplayLines
{
    // A live callback has no reliable locale, even when the title offers
    // several languages. Require local evidence in every clause. Shared
    // kanji, punctuation alone, isolated labels and mixed scripts do not
    // establish that a line already matches a Simplified Chinese target.
    private const string AdditionalSimplified="样动带红蓝级难场隐约觉节临盘卫换连气迟进远归岁梦处战阳经过够刚爱轻电续愿习颜兴为";
    internal static bool IsSimplifiedProse(string text,string target)
    {
        if(text.Length is <6 or >1024||TranslationLanguagePolicy.ChineseTargetScript(target)!="Hans"||
           TranslationLanguagePolicy.ChineseTextScript(text) is "Hant" or "mixed")return false;
        int length=0,total=0;
        char first='\0';
        bool different=false,strong=false,particle=false;
        for(int i=0;i<=text.Length;i++)
        {
            char c=i<text.Length?text[i]:'。';
            if(c is >= '\u4e00' and <= '\u9fff')
            {
                total++;
                length++;
                if(AdditionalSimplified.Contains(c)||c is not ('没' or '条')&&TranslationLanguagePolicy.SimplifiedForms.Contains(c))
                {
                    if(first=='\0')first=c;
                    else if(first!=c)different=true;
                }
                if(c is '的' or '了' or '着' or '吗' or '呢')particle=true;
                continue;
            }
            if(!" 　「」『』，。！？…、；：,.!?;:".Contains(c))return false;
            if(length==0)continue;
            if(length<4||first=='\0'||(!different&&(length<6||!particle)))return false;
            strong|=different;
            length=0;
            first='\0';
            different=particle=false;
        }
        return strong&&total>=6;
    }

    private readonly string[] rows;
    private readonly Dictionary<string,string> values=new(StringComparer.Ordinal);
    internal string[] Sources { get; }

    private GalDisplayLines(string[] rows,string[] sources)
    {
        this.rows=rows;
        Sources=sources;
    }

    // Some engines combine the displayed name and its already quoted
    // dialogue when drawing a save slot. Resolve whole fields only. Never
    // split an unknown sentence, strip quotes, or infer a speaker.
    internal readonly record struct Caption(string Full,string SourceLine,string Dialogue,bool LocalizedSpeaker);
    internal static bool TryCaption(string source,Func<string,string?> lookup,out Caption target,
        Func<string,bool>? hasField=null)
    {
        target=default;
        if(source.Length<6||source[0]!='【'||!GalPageExchange.Literal(source))return false;
        int end=source.IndexOf('】');
        if(end is <2 or >41||end+3>=source.Length)return false;
        string name=source[1..end],line=source[(end+1)..];
        static bool Name(string s)=>s.Length is >0 and <=40&&s.Trim()==s&&s.Any(char.IsLetter)
            &&s.All(c=>char.IsLetterOrDigit(c)||" ・’'-".Contains(c));
        static bool Quoted(string s)=>s.Length>=3&&s[1..^1].IndexOfAny(['【','】','「','」','『','』'])<0&&
            ((s[0]=='「'&&s[^1]=='」')||(s[0]=='『'&&s[^1]=='』'))&&s.Any(char.IsLetter);
        if(!Name(name)||!Quoted(line))return false;
        string? quote=lookup(line);
        if(quote==null&&hasField!=null&&!hasField(line)&&SpacedQuote(line,hasField) is {} original)
        {
            line=original;
            quote=lookup(line);
        }
        if(quote==null||!Quoted(quote)||quote[0]!=line[0]||quote==line||
            lookup(name) is not {} speaker||!Name(speaker))return false;
        string combined="【"+speaker+"】"+quote;
        if(!GalPageExchange.Literal(combined))return false;
        target=new(combined,line,quote,speaker!=name);
        return true;
    }

    // TryCaption has already resolved and validated both full fields in
    // the current workspace. A derived caption has no receipt of its own.
    // Accept the exact speaker term only. A rule on the quote, across the
    // separator, or on another occurrence still needs ordinary validation.
    internal static bool UsesOnlySpeakerTerm(string source,string caption,IReadOnlyDictionary<string,string> terms)
    {
        if(terms.Count==0||!source.StartsWith('【'))return false;
        int end=source.IndexOf('】');
        if(end is <2 or >41)return false;
        string actor=source[1..end];
        if(!terms.TryGetValue(actor,out var name)||!caption.StartsWith("【"+name+"】",StringComparison.Ordinal)||
            source.AsSpan(end+1).Contains(actor,StringComparison.Ordinal))return false;
        var matched=TranslationGlossary.Applicable(terms,[source]);
        return matched.Count==1&&matched.ContainsKey(actor)&&
            TranslationGlossary.Applicable(terms,[source[(end+1)..]]).Count==0;
    }

    // A wrapped Japanese line can lose one inter-sentence ASCII space
    // when displayed in a slot. Look up complete possible source lines,
    // not fragments. Never choose between multiple owners, move a mark,
    // fold a Latin word boundary, or let a blocked exact row fall through.
    private static string? SpacedQuote(string line,Func<string,bool> exists)
    {
        if(line.Length>512)return null;
        int trials=0;
        string? match=null;
        for(int i=2;i<line.Length-1;i++)
        {
            if(line[i-1] is not ('!' or '?' or '！' or '？' or '。')||
               line[i] is not (>= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ'))continue;
            if(++trials>8)return null;
            string original=line.Insert(i," ");
            if(!exists(original))continue;
            if(match!=null)return null;
            match=original;
        }
        return match;
    }

    internal static GalDisplayLines? Parse(string? text)
    {
        if(text is not {Length:>0 and <=6000}||!text.Contains('\n'))return null;
        var rows=text.Split('\n');
        if(rows.Length>8)return null;
        var sources=new List<string>();
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];
            if(i+1<rows.Length&&row.EndsWith('\r'))row=row[..^1];
            if(row.Any(char.IsControl))return null;
            string literal=row.Trim();
            if(literal.Length==0)continue;
            if(!GalPageExchange.Literal(literal))return null;
            if(literal.EnumerateRunes().Any(System.Text.Rune.IsLetter)&&!sources.Contains(literal))
                sources.Add(literal);
        }
        return sources.Count==0?null:new(rows,sources.ToArray());
    }

    internal void Put(string source,string reply)
    {
        if(GalPageExchange.Literal(reply)&&source!=reply)values[source]=reply;
    }

    internal string Render()
    {
        if(values.Count==0)return "";
        var result=new string[rows.Length];
        for(int i=0;i<rows.Length;i++)
        {
            string row=rows[i],source=row.Trim();
            if(!values.TryGetValue(source,out var replacement)){result[i]=row;continue;}
            int pos=row.Length-row.TrimStart().Length;
            result[i]=string.Concat(row.AsSpan(0,pos),replacement.Trim(),row.AsSpan(pos+source.Length));
        }
        string page=string.Join('\n',result);
        return page.Length<=6000?page:"";
    }
}
