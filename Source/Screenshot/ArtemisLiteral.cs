using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static partial class ArtemisScenario
{
    internal static Encoding Japanese()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    private const string TextFilter="system/tag_filter.iet";
    private static bool TextBoot(Layout volumes)=>volumes.Format=="pf6"&&volumes.Has("first.iet")&&
        volumes.Has(TextFilter)&&!volumes.Has(Boot)&&!volumes.Has(Macro)&&volumes.Ast==0;

    internal static string AdaptPrintFilter(string body,string channel)
    {
        if(!channel.StartsWith("FusionArt-",StringComparison.Ordinal)||!Guid.TryParseExact(channel[10..],"N",out _))throw new InvalidDataException();
        const string registration="e:setTagFilter(tags)";
        var text=body.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n');
        // Omit only complete Lua block comments when validating the
        // handler. Keep the actual file, including its line endings, intact.
        int scan=0;
        var visible=new StringBuilder();
        while(true)
        {
            int open=text.IndexOf("--[[",scan,StringComparison.Ordinal);
            if(open<0)break;
            int close=text.IndexOf("]]",open+4,StringComparison.Ordinal);
            if(close<0||text.AsSpan(open,close-open).Contains(registration,StringComparison.Ordinal))throw new InvalidDataException();
            visible.Append(text,scan,open-scan);
            scan=close+2;
        }
        text=visible.Append(text,scan,text.Length-scan).ToString();
        int pos=text.IndexOf("\n"+registration+"\n",StringComparison.Ordinal);
        if(pos<0||text.IndexOf(registration,StringComparison.Ordinal)!=pos+1||text.LastIndexOf(registration,StringComparison.Ordinal)!=pos+1||
           text.Contains("FusionArt-",StringComparison.Ordinal))
            throw new InvalidDataException();
        int begin=text.LastIndexOf("\n[lua]\n",pos,StringComparison.Ordinal);
        int end=text.IndexOf("\n[/lua]\n",pos,StringComparison.Ordinal);
        if(begin<0||end<0||text.IndexOf("\n[/lua]\n",begin,StringComparison.Ordinal)!=end||
           !text[(end+8)..].TrimStart().StartsWith("[calllua function=\"filter\"]",StringComparison.Ordinal))throw new InvalidDataException();
        string[] lines=text[begin..pos].Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length<5||lines[1]!="function filter(e)"||lines[2]!="tags = {}"||
           !lines.Any(x=>x.StartsWith("function tags.",StringComparison.Ordinal))||
           !lines.Any(x=>x.StartsWith("e:tag{",StringComparison.Ordinal))||
           !lines.Contains("return 0")||!lines.Contains("return 1"))throw new InvalidDataException();
        if(lines.Any(x=>x.Contains("tags.print",StringComparison.Ordinal)||x.Contains("tags[",StringComparison.Ordinal)))
            throw new InvalidDataException();
        int cut=body.IndexOf(registration,StringComparison.Ordinal);
        // The registered table has no active print handler. Returning 0
        // delegates the unmodified tag to Artemis. On a reply send one
        // literal print through the engine, and consume only that command.
        return body.Insert(cut,Filter.Replace("tagFilters","tags",StringComparison.Ordinal)
            .Replace("$CHANNEL",channel,StringComparison.Ordinal)+"\r\n");
    }
    private static byte[] TextOverlay(GameInfo game,Layout layout,LivePlan? plan)
    {
        if(!TextBoot(layout)||layout.Has(Font)||layout.Volumes!=1)throw new InvalidDataException();
        foreach(var file in new[]{"first.iet",TextFilter,Font})
        {
            var path=GameMakerGameAdapter.InGame(game.ExePath,file);
            if(File.Exists(path)||Directory.Exists(path))throw new InvalidDataException();
        }
        var boot=layout.Scripts.SingleOrDefault(f=>f.Name=="first.iet")?.Read()??throw new InvalidDataException();
        var filter=layout.Scripts.SingleOrDefault(f=>f.Name==TextFilter)?.Read()??throw new InvalidDataException();
        if(boot.Length>1048576||filter.Length>1048576)throw new InvalidDataException();
        string first=Decode(boot,out _,true),script=Decode(filter,out var format,true);
        if(format=="utf-16le"||first.Split('\n').Count(x=>x.Trim()=="[call file=\"system/tag_filter.iet\" label=\"lua_set_tag_filter\"]")!=1||
           !script.Split('\n').Any(x=>x.Trim()=="*lua_set_tag_filter"))throw new InvalidDataException();
        bool valid=false;
        foreach(var f in layout.Scenarios().Where(x=>IsScenario(x.Name)))
        {
            var path=GameMakerGameAdapter.InGame(game.ExePath,LooseName(f.Name));
            if(File.Exists(path)||Directory.Exists(path))throw new InvalidDataException();
            valid|=CollectLiteral(f.Name,Decode(f.Read(),out _,true),plan);
        }
        if(!valid)throw new InvalidDataException();
        var adapted=AdaptPrintFilter(script,plan?.Channel??"FusionArt-"+Guid.Empty.ToString("N"));
        var codec=format=="cp932"?Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback):Strict;
        bool bom=filter.AsSpan().StartsWith(Encoding.UTF8.GetPreamble());
        if(!codec.GetBytes(script).AsSpan().SequenceEqual(filter.AsSpan(bom?3:0)))throw new InvalidDataException();
        return codec.GetBytes(bom?"\uFEFF"+adapted:adapted);
    }

    private static bool CollectLiteral(string file,string text,LivePlan? plan)
    {
        bool valid=false;
        foreach(var row in LiteralLines(text))
        {
            bool inline=row.Kind==Inline;
            if(!inline&&!RpgTextCatalog.IsText(row.Text))
            {
                if(row.Text.Length==1)plan?.NoteGlyphUse(file,row.Text,row.Kind=="artemis-ruby");
                continue;
            }
            valid=true;
            plan?.Texts.Add(row.Text);
            plan?.NoteGlyphUse(file,row.Text,row.Kind=="artemis-ruby",inline);
            if(plan?.Texts.Count>100000)throw new InvalidDataException();
        }
        return valid;
    }
    internal const string Inline="artemis-inline";
    // One kana between two annotated words on a single printed line is
    // part of that sentence. Do not admit buttons, isolated kana, pauses,
    // file paths or a fragment adjacent to another command.
    private static bool InlineKana(string source,Line left,Line middle,Line right)
    {
        if(left.Kind!="artemis-ruby"||right.Kind!="artemis-ruby"||middle.Kind!="artemis-print"||
            middle.Text.Length!=1||middle.Text[0] is not (>= '\u3041' and <= '\u3096' or >= '\u30a1' and <= '\u30fa')||
            !left.Text.Any(char.IsLetter)||!right.Text.Any(char.IsLetter))return false;
        var before=source.AsSpan(left.Position+left.Text.Length,middle.Position-left.Position-left.Text.Length).Trim();
        var after=source.AsSpan(middle.Position+1,right.Position-middle.Position-1).Trim();
        return before.Equals("[/ruby]",StringComparison.OrdinalIgnoreCase)&&after.Length>=6&&
            after.StartsWith("[ruby",StringComparison.OrdinalIgnoreCase)&&after[5] is ']' or ' ' or '\t'&&
            after[^1]==']'&&after[1..^1].IndexOfAny('[',']')<0;
    }

    // Early IET is line-oriented source. Unlike ASB, positions in this
    // reader are UTF-16 offsets. Never substitute inside a tag or Lua block.
    // A menu may end with a static label next to a value produced by
    // the engine. Admit the literal prefix only. The expression, the actual
    // variable and its displayed contents are never part of this match.
    private static readonly System.Text.RegularExpressions.Regex ValueSuffix=new(
        @"\A\[print[ \t]+data[ \t]*=[ \t]*""\$[a-zA-Z_][a-zA-Z_0-9]*(?:\.[a-zA-Z_][a-zA-Z_0-9]*)*""[ \t]*\][ \t]*\z",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant|System.Text.RegularExpressions.RegexOptions.NonBacktracking);
    private const string LiteralFont="[font face=\"system/fusion-text.otf\"]";
    private static bool BeforeValue(string line)
    {
        bool wrapped=line.StartsWith(LiteralFont,StringComparison.Ordinal);
        if(wrapped)line=line[LiteralFont.Length..];
        int code=line.IndexOf('[');
        if(code is <2 or >92||line.Length>512)return false;
        var label=line.AsSpan(0,code).TrimEnd();
        if(label.Length<2||label[^1] is not (':' or '：')||!char.IsLetter(label[0]))return false;
        foreach(char c in label[..^1])
            if(!char.IsLetterOrDigit(c)&&c is not (' ' or '　' or '-' or 'ー' or '・'))return false;
        var suffix=line.AsSpan(code);
        if(wrapped)
        {
            if(!suffix.StartsWith("[/font]",StringComparison.Ordinal))return false;
            suffix=suffix[7..].TrimStart();
        }
        return ValueSuffix.IsMatch(suffix);
    }
    internal static Line[] LiteralLines(string source)
    {
        if(source.Length>Limit||source.Contains('\0')||source.Count(c=>c=='\n')>500000)throw new InvalidDataException();
        var rows=new List<Line>();
        int start=0;
        string? block=null;
        bool comment=false;
        foreach(var raw in source.Split('\n'))
        {
            int origin=start;
            start+=raw.Length+1;
            var line=raw.TrimEnd('\r');
            if(line.Length>65536)throw new InvalidDataException();
            var trim=line.TrimStart('\uFEFF',' ','\t','　');
            if(comment||trim.StartsWith("/*",StringComparison.Ordinal))
            {
                comment=!line.Contains("*/",StringComparison.Ordinal);
                continue;
            }
            if(trim.Length==0||trim.StartsWith("//",StringComparison.Ordinal)||trim.StartsWith("--",StringComparison.Ordinal)||
               trim[0] is ';' or '*' or '#' or ':')continue;
            if(block!=null)
            {
                if(trim.TrimEnd().Equals(block,StringComparison.OrdinalIgnoreCase))block=null;
                continue;
            }
            int old=rows.Count;
            bool caption=BeforeValue(trim),displayed=caption,ruby=false;
            for(int i=line.Length-trim.Length;i<line.Length;)
            {
                if(line[i]=='[')
                {
                    int tag=++i;
                    char quote='\0';
                    for(;i<line.Length;++i)
                    {
                        char c=line[i];
                        if(quote!='\0'){if(c=='\\'&&i+1<line.Length)++i;else if(c==quote)quote='\0';}
                        else if(c is '"' or '\'')quote=c;
                        else if(c==']')break;
                    }
                    if(i>=line.Length){displayed=false;break;}
                    var cmd=line[tag..i++].Trim().Split([' ','\t'],2)[0].ToLowerInvariant();
                    if(cmd is "lua" or "macro" or "script" or "ignore")
                    {
                        block="[/"+cmd+"]";
                        if(line.AsSpan(i).Contains(block,StringComparison.OrdinalIgnoreCase))block=null;
                        displayed=false;break;
                    }
                    if(cmd=="ruby")ruby=true;
                    if(cmd=="/ruby")ruby=false;
                    if(cmd is "rp" or "rt" or "p")displayed=true;
                    continue;
                }
                if(line[i]=='@'){i++;continue;}
                int begin=i;
                while(i<line.Length&&line[i] is not ('[' or '@'))i++;
                var part=line[begin..i];
                if(part.TrimStart().StartsWith("//",StringComparison.Ordinal))break;
                string text=part.Trim();
                if(text.Length is 0 or >6000||text[0] is '&' or '%' or '*' or ';' or '/'||
                   text.Any(c=>char.IsControl(c)||c is ']' or '{' or '}' or '=' or '\\')||
                   text.Contains("//",StringComparison.Ordinal)||GameResourcePath.IsFile(text)||GameResourcePath.IsProgram(text))continue;
                rows.Add(new(origin+begin+part.Length-part.TrimStart().Length,text,ruby?"artemis-ruby":caption?"artemis-caption":"artemis-print"));
                if(rows.Count>100000)throw new InvalidDataException();
            }
            if(!displayed||ruby)rows.RemoveRange(old,rows.Count-old);
            else for(int n=old+1;n+1<rows.Count;n++)
                if(InlineKana(source,rows[n-1],rows[n],rows[n+1]))rows[n]=rows[n] with {Kind=Inline};
        }
        return rows.ToArray();
    }
    private static Line[] ScenarioRows(byte[] bytes,bool literal)
        =>literal&&!bytes.AsSpan().StartsWith("ASB\0\0"u8)?LiteralLines(Decode(bytes,out _,true)):Asb(bytes);

    internal static byte[] TranslateLiteral(byte[] data,IReadOnlyDictionary<string,string> translations)
    {
        var text=Decode(data,out var encoding,true);
        var rows=LiteralLines(text);
        int pos=0;
        var result=new StringBuilder();
        foreach(var row in rows)
        {
            if(!translations.TryGetValue(row.Text,out string? value)||string.IsNullOrWhiteSpace(value)||value==row.Text||
               value.Length>6000||value.Trim()!=value||value[0] is '&' or '%' or '*' or ';' or ':' or '#' or '/'||
               value.Contains("//",StringComparison.Ordinal)||value.StartsWith("--",StringComparison.Ordinal)||
               value.Any(c=>char.IsControl(c)||c is '[' or ']' or '@' or '{' or '}' or '\\' or '=' or '\u2028' or '\u2029'))continue;
            if(row.Kind=="artemis-caption"&&!BeforeValue(value+" [print data=\"$x\"]"))continue;
            if(row.Kind!=Inline&&row.Text.Length==1&&GameTerminologyPolicy.InputCharacter(row.Text))continue;
            if(encoding=="cp932")
            {
                bool ruby=row.Kind=="artemis-ruby";
                var coded=ruby?ArtemisLegacyFont.Native(value):ArtemisLegacyFont.Encode(value);
                if(coded==null)continue;
                if(!ruby)value=LiteralFont+coded+"[/font]";
            }
            if(result.Length+(long)row.Position-pos+value.Length>Limit)throw new InvalidDataException();
            result.Append(text,pos,row.Position-pos).Append(value);
            pos=row.Position+row.Text.Length;
        }
        if(pos==0)return data;
        string changed=result.Append(text,pos,text.Length-pos).ToString();
        if(Strict.GetByteCount(changed)>Limit||LiteralLines(changed).Length!=rows.Length)throw new InvalidDataException();
        if(encoding=="utf-16le")return new UnicodeEncoding(false,false,true).GetBytes("\uFEFF"+changed);
        if(encoding=="cp932")
        {
            var jp=Japanese();
            if(!jp.GetBytes(text).AsSpan().SequenceEqual(data))throw new InvalidDataException();
            return jp.GetBytes(changed);
        }
        bool bom=data.AsSpan().StartsWith(Encoding.UTF8.GetPreamble());
        return Strict.GetBytes(bom?"\uFEFF"+changed:changed);
    }
}
