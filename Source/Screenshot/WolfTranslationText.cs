using System.Text;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

// WOLF commands are case sensitive. In particular, \E and \N are single
// character style switches, not arbitrary greedy backslash words. Bracketed
// substitutions can be nested; preserve the entire expression without eval.
internal static class WolfTranslationText
{
    private static readonly Regex EventLine = new(
        @"^[ \t]*(?://[^\r\n]*|/(?:[\p{L}\p{N}_]+)(?:(?:[,，+\-＝=：:])[^\r\n]*)?|[\p{L}][\p{L}\p{N} _・.\-]{0,46}：[ \t]*[0-9０-９]{0,5})[ \t]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    internal static bool IsEventLine(string line, bool script)
    {
        if(WolfInterpreterRules.Protects(line))return true;
        if(!EventLine.IsMatch(line))return false;
        string field=line.Trim();
        return script || field.StartsWith('/') || (char.IsAsciiLetter(field[0]) && !field.EndsWith('：'));
    }

    internal static (string Text,string[] Codes) Protect(string source,bool lineBreaks=false)
    {
        var text=new StringBuilder();var codes=new List<string>();
        bool script=Regex.IsMatch(source,@"(?:^|[\r\n])[ \t]*(?:/(?:/|[\p{L}\p{N}_])|[A-Za-z][A-Za-z ._\-]{0,46}：[ \t]*[0-9０-９]{1,5}[ \t]*(?=[\r\n]|$))");
        for(int i=0;i<source.Length;)
        {
            int end=i;
            if((i==0||source[i-1] is '\r' or '\n') && source[i] is not ('\r' or '\n'))
            {
                int next=source.IndexOfAny(['\r','\n'],i);
                if(next<0)next=source.Length;
                if(IsEventLine(source[i..next],script))end=next;
            }
            if(lineBreaks&&source[i] is '\r' or '\n')
                end=source[i]=='\r'&&i+1<source.Length&&source[i+1]=='\n'?i+2:i+1;
            if(source[i]=='\\')
            {
                // External/database descriptions use a literal backslash at
                // line endings and at end-of-string. Protect that byte alone
                // so JSON translation never has to reconstruct its escaping.
                int tail=i+1;
                if(lineBreaks)while(tail<source.Length&&source[tail] is ' ' or '\t')tail++;
                // A padded end-of-line slash is also a layout marker. Preserve
                // its padding on requests without changing legacy cache keys.
                if(tail==source.Length||source[tail] is '\r' or '\n')end=tail;
                else if(source[i+1] is 'E' or 'N' or '\\' or '!' or '.' or '|' or '<' or '>' or '^')end=i+2;
                else
                {
                    int name=i+1;while(name<source.Length&&source[name] is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '+')name++;
                    if(name>i+1&&name<source.Length&&source[name]=='[')
                    {
                        int depth=0;for(int p=name;p<source.Length&&p-i<=2048;p++)
                        {
                            if(source[p] is '\r' or '\n')break;
                            if(source[p]=='['&&++depth>100)break;
                            if(source[p]==']'&&--depth==0){end=p+1;break;}
                        }
                    }
                }
            }
            if(end>i){text.Append("⟦RPG").Append(codes.Count).Append('⟧');codes.Add(source[i..end]);i=end;}
            else text.Append(source[i++]);
        }
        return(text.ToString(),codes.ToArray());
    }
    internal static bool Variable(string code)=>Regex.IsMatch(code,@"^\\(?:v\d*|s|self|cself|sys|sysS|udb|cdb|sdb|xy\w*)\[",RegexOptions.CultureInvariant);
}
