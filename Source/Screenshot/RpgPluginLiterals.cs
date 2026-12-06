using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Reads literals and their immediate syntactic context without executing plugin code.
// Delimiter pairs let us skip arbitrary expressions (including calls) as one slot.
internal static partial class RpgPluginLiterals
{
    internal sealed record Row(string Text, int Offset, string Locale, string LanguageCondition);
    private readonly record struct Token(string Value, int Offset, char Kind);
    private sealed record Frame(int End, bool Skip, string Locale, string Function);
    private static readonly Regex Display = new(@"text|message|label|caption|title|dialog|help|choice|description|prompt|^name$|^addCommand$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InternalField = new(@"(?:^|_)(?:key|id|color|symbol|type|align|font|file|path|asset|script|condition|icon|animation|image|bitmap|sound|commandcode|className|url|locale|language)(?:$|_)|(?:FileName|FilePath|FontFace|Folder|AssetName|SoundName)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InternalCall = new(@"^(?:parameters|registerCommand|setHandler|isTriggered|isRepeated|isPressed|isLongPressed|hasOwnProperty|getElementById|querySelector(?:All)?|addEventListener|removeEventListener|defineProperty|require|eval|Function|RegExp|match|search|test|split|indexOf|lastIndexOf|includes|startsWith|endsWith|loadBitmap|loadPicture|loadSystem|loadCharacter|loadFace|loadAnimation|reserveBitmap|requestBitmap|playSe|playBgm|setBlendColor|setAttribute|getAttribute|createElement|getContext|setItem|getItem|removeItem|openDevTools)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Implementation = new(@"^(?:[a-z]+://|[a-z]:[/\\]|\.{0,2}/|#[\da-f]{3,8}\b|(?:rgba?|hsla?)\(|(?:function|return|var|let|const|throw|this\.)\s*[\w$(.]+|[a-z_$][\w$]*(?:\.[\w$]+|\[[^\]]+\])+(?:\([^)]*\))?$)|^[\w.-]+[/\\][\w./\\-]+$|<\s*(?:/?(?:script|div|span|html|body)|!doctype)\b|(?:=>|===|!==|\.prototype\.|\$\w+\s*\(|[;{}]\s*(?:return|var|function)\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Identifier = new(@"^[A-Za-z_$][\w$]*$", RegexOptions.Compiled);
    private static readonly Regex Operators = new(@"^(?:==?=?|!==?|<=?|>=?|instanceof|in|case)$", RegexOptions.Compiled);
    private static readonly Regex TechnicalCall = new(@"^(?:(?:get|find|read|parse)(?:Param(?:eter)?|Meta)(?:s|Values?|String|Number|Boolean|Array\w*)?|getPluginParameters|eval\w*|displayError|\w*Error|debug|trace|warn|log|assert|printErr|replace(?:All)?|toDataURL|load\w*(?:Image|Motion)|\w*(?:LogDebug|LogInfo|LogWarning|LogError|LogVerbose)|jsonArray)$",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex NonProse = new(@"(?:^\.(?:png|jpg|ogg|html|txt|js)$|[/\\]$|^(?:img|image|se|audio|movies?|data)/|\.(?:html|txt|png|jpg|json)(?:%\d+)?$|^[-\w]+:(?:[-\w]+;?)+$|^(?:\d+(?:\.\d+)?|%\d+)(?:px|em|rem|vh|vw|pt)\b|^\d+px\s|^%\d+(?:_[^\s]+|:[^\s]+)$|^[a-z]+[-_][a-z]+$|\(\?<\w+>|\b(?:prototype|Parameters)\[|<(?:/?(?:table|tr|td|th|p|input|button|html)|!doctype)\b|^[A-Za-z0-9+/]{4,}={1,2}$|^\[object \w+\]$|\b(?:YEP_[A-Za-z_]+|TypeError|prototype\.|wasm streaming|\.initialize\(\)|\.dispose\(\)))",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static bool IsComparison(string x) => x != "=" && Operators.IsMatch(x);
    internal static Dictionary<string,string> FileLocales(IEnumerable<string> names,Func<string,string> locale)
    {
        var rows=new List<(string Name,string Family,string Locale)>();
        foreach(string name in names)
        {
            foreach(Match part in Regex.Matches(name,@"(?:^|[/_.-])(?<lang>[A-Za-z]+)(?=$|[/_.-])"))
            {
                var tag=part.Groups["lang"];var lang=locale(tag.Value);
                if(lang.Length>0)rows.Add((name,name.Remove(tag.Index,tag.Length).Insert(tag.Index,"*"),lang));
            }
        }
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var family in rows.GroupBy(r=>r.Family,StringComparer.OrdinalIgnoreCase))
            if(family.Select(r=>r.Locale).Distinct().Count()>1)
                foreach(var row in family)result[row.Name]=row.Locale;
        return result;
    }
    private static readonly HashSet<string> InternalWords = new(StringComparer.OrdinalIgnoreCase) { "true","false","undefined","null","number","string","boolean","object","function","symbol","transparent","use strict","utf-8","utf8","source-over","source-atop","destination-out","lighter","normal","left","right","center","middle","top","bottom" };
    internal static bool ParameterValue(string field,string value)
    {
        if(InternalField.IsMatch(field) || Regex.IsMatch(field,@"script|eval|formula|picture|パス|ファイル|画像|スクリプト|フォント|変数|開關|变量|文件|路徑|路径",RegexOptions.IgnoreCase))
            return false;
        bool display=Display.IsMatch(field)||Regex.IsMatch(field,@"台詞|台词|文章|本文|表示名|メッセージ|テキスト|説明|文本|標題|标题|選択肢|选项|説明文|libellé|texto|texte|beschriftung",RegexOptions.IgnoreCase);
        return display && Readable(value,true);
    }

    private static bool Readable(string value, bool display)
    {
        string s=value.Trim();
        if (!RpgTextCatalog.IsText(s) || GameResourcePath.IsFile(s) || GameResourcePath.IsProgram(s) || Implementation.IsMatch(s) || NonProse.IsMatch(s)
            || s.Contains('\0') || s.Contains('\x1b') || s.StartsWith('$') || s.StartsWith('#')) return false;
        if (Regex.IsMatch(s,@"(?:\b(?:uniform|varying|attribute|precision)\s+(?:lowp|mediump|highp|float|[ib]?vec[234]|mat[234])\b|\bvoid\s+main\s*\(\)|\bMath\.\w+\(|^\[\s*[""']|^url\(|^\w+[A-Z]\w*\((?:[\w.%]+)?\)$)"))return false;
        if(Regex.IsMatch(s,@"\b(?:this|Graphics|SceneManager|DataManager|Math|Number|String|Object|Array|document|window)\.[A-Za-z_$][\w$]*(?:\(|\s*[-+/*<=>])|^_[a-zA-Z_$][\w$]*:\s|^\[\w+ Module object\]$"))return false;
        if(!Regex.Replace(s,@"</?[\w-]+(?:\s[^>]*)?>|\\\w+\[[^\]]*\]|%\d+","").Any(char.IsLetter))return false;
        if (InternalWords.Contains(s) && !display || s.StartsWith('<') && s.EndsWith('>') && !s.Contains(' ')) return false;
        if(Regex.IsMatch(s,@"^(?:\\[xu][\da-f]+|\[\w{2,}\]\[[DIWEV]\].*|utf-?\d+(?:le|be)?)$|\b(?:wasm (?:support|streaming|table|module)|RESERVED_FUNCTION_POINTERS|ALLOW_TABLE_GROWTH)\b",RegexOptions.IgnoreCase|RegexOptions.Singleline))return false;
        if(Regex.IsMatch(s,@"^data:[\w.+-]+/[\w.+-]+;|^Symbol\([^)]*\)[\w.%]+$|\b(?:instantiateWasm|ArrayBuffer instantiation)\b") ||
           s.Contains('%') && (Regex.IsMatch(s,@"^[A-Za-z_$][A-Za-z0-9_$.-]*[_.$-](?:%\d+)+$") ||
                               !display && Regex.IsMatch(s,@"^[A-Za-z_$][A-Za-z0-9_$.-]*(?:%\d+)+$")))return false;
        if (Regex.IsMatch(s,@"^(?:https?:$|@[\w-]+/|[A-Za-z0-9+/]{2,}={1,2}$|[a-z][\w-]*[/\\][^\s]+$|\d+\s*[*/]\s*[\w.]+$|(?:bold|italic)\s+%\d+px|(?:start|open)\s+""|%\d+[A-Za-z]+[A-Z][\w]*$)|<\w+\s[^>]*(?:onclick|style|class|href)\s*=|\b(?:\w+_\w+\s+plugin|plugin's help file|wasm streaming|ASSERTIONS=1)\b",RegexOptions.IgnoreCase))return false;
        if (Identifier.IsMatch(s))
        {
            if (s.Contains('_') || s.Any(char.IsDigit) || Regex.IsMatch(s, "[a-z][A-Z]|[A-Z]{2,}[A-Z][a-z]")) return false;
            if (!display && (s.All(c=>!char.IsLetter(c)||char.IsLower(c)) || s.All(c=>!char.IsLetter(c)||char.IsUpper(c)))) return false;
        }
        if (!display && System.Drawing.Color.FromName(s).IsKnownColor) return false;
        return true;
    }

    internal static IEnumerable<Row> Read(string script, Func<string,string> locale, Action check, IReadOnlyList<string>? indexedLocales=null,
        Action<string,bool>? dependency=null,string active="")
    {
        var tokens=Lex(script,check);
        string At(int i) => i>=0 && i<tokens.Count ? tokens[i].Value : "";
        var pair = new int[tokens.Count];
        Array.Fill(pair,-1);
        var openings=new Stack<int>();
        for (int i=0;i<tokens.Count;i++)
        {
            if(tokens[i].Kind!='p') continue;
            if(At(i) is "(" or "[" or "{") openings.Push(i);
            else if(At(i) is ")" or "]" or "}" && openings.TryPop(out int open)) {pair[open]=i;pair[i]=open;}
        }
        var languageMaps=new Dictionary<int,HashSet<string>>();
        var technical=TechnicalUses(tokens,pair,check);
        var displayInputs=DisplayInputs(script,tokens,pair,check);
        for(int i=0;i<tokens.Count;i++)
        {
            if(tokens[i].Kind!='p'||At(i)!="{"||pair[i]<=i) continue;
            HashSet<string>? keys=null;
            for(int j=i+1;j<pair[i];j++)
            {
                if(pair[j]>j) {j=pair[j];continue;}
                if(At(j+1)==":" && (j==i+1||At(j-1)==",") && locale(At(j)) is {Length:>0} l) (keys??=[]).Add(l);
            }
            if(keys?.Count>=2) languageMaps[i]=keys;
        }
        var stack=new Stack<Frame>();
        bool TestModeGuard(int from,int to)
        {
            string condition=string.Concat(tokens.Skip(from).Take(to-from).Select(t=>t.Value));
            // An early return from the enclosing block guards a test-only
            // plugin. Unknown or compound gameplay conditions stay readable.
            return Regex.IsMatch(condition,@"^!(?:Utils\.isOptionValid\(test\)|\$gameTemp\.isPlaytest\(\)|DataManager\.isBattleTest\(\))(?:(?:&&)!(?:Utils\.isOptionValid\(test\)|\$gameTemp\.isPlaytest\(\)|DataManager\.isBattleTest\(\)))*$");
        }
        int OperandEnd(int pos)
        {
            int last=pair[pos]>pos?pair[pos]:pos;
            while(last+1<tokens.Count)
            {
                if (At(last+1) is "." or "?." && last+2<tokens.Count && tokens[last+2].Kind=='i')last+=2;
                else if (At(last+1) is "(" or "[" && pair[last+1]>last+1)last=pair[last+1];
                else break;
            }
            return last;
        }
        string Predicate(int first,int last)
        {
            if(first<0||last-first>15||last<first)return "";
            string expression=string.Concat(tokens.Skip(first).Take(last-first+1).Select(t=>t.Value));
            var method=Regex.Match(expression,@"^!?\$gameSystem\.is(English|Japanese|Chinese|Korean|Russian|French|German|Spanish|Italian|Portuguese)\(\)$");
            if(method.Success)
            {
                var code=method.Groups[1].Value switch{"English"=>"en","Japanese"=>"ja","Chinese"=>"zh","Korean"=>"ko","Russian"=>"ru","French"=>"fr","German"=>"de","Spanish"=>"es","Italian"=>"it",_=>"pt"};
                return expression.StartsWith('!')?"!"+code:code;
            }
            var select=Regex.Match(expression,@"^(?:ConfigManager|\$gameSystem)\.(?:_?(?:language|locale|lang|multilingual))(!==?|===?)([A-Za-z][\w-]*|\d+)$",RegexOptions.IgnoreCase);
            if(!select.Success)return "";
            var operand=select.Groups[2].Value;
            var code2=int.TryParse(operand,out int index)&&indexedLocales!=null&&index>=0&&index<indexedLocales.Count?indexedLocales[index]:locale(operand);
            return code2.Length>0&&select.Groups[1].Value[0]=='!'?"!"+code2:code2;
        }
        var guards=new Dictionary<int,(int End,string Condition)>();
        for(int j=0;j<tokens.Count;j++)
        {
            if(tokens[j].Kind!='p')continue;
            if(At(j)=="("&&At(j-1)=="if"&&pair[j]>j&&At(pair[j]+1)=="{")
            {
                string guard=Predicate(j+1,pair[j]-1);
                int open=pair[j]+1,end=pair[open];
                if(guard.Length==0||end<=open)continue;
                guards[open]=(end,guard);
                if(At(end+1)=="else"&&At(end+2)=="{"&&pair[end+2]>end+2)
                    guards[end+2]=(pair[end+2],guard.StartsWith('!')?guard[1..]:"!"+guard);
            }
            if(At(j)!="?"||j+3>=tokens.Count)continue;
            int start=j-1;
            while(start>=0 && !(tokens[start].Kind=='p' && At(start) is "=" or ":" or "," or ";" or "{" or "=>" or "?") && At(start)!="return")
            {
                if(j-start>18)break;
                if(pair[start]>=0&&pair[start]<start)start=pair[start];
                else if(At(start)=="(")break;
                start--;
            }
            string test=Predicate(start+1,j-1);
            if(test.Length==0)continue;
            int firstEnd=OperandEnd(j+1),second=firstEnd+2;
            if(At(firstEnd+1)!=":"||second>=tokens.Count)continue;
            guards[j+1]=(firstEnd,test);
            guards[second]=(OperandEnd(second),test.StartsWith('!')?test[1..]:"!"+test);
        }
        var predicates=new Stack<(int End,string Condition)>();
        for (int i=0;i<tokens.Count;i++)
        {
            if((i&255)==0)check();
            while(stack.TryPeek(out var ended)&&ended.End<=i)stack.Pop();
            while(predicates.TryPeek(out var guard)&&guard.End<i)predicates.Pop();
            if(guards.TryGetValue(i,out var scope))predicates.Push(scope);
            var token=tokens[i]; string prev=At(i-1), next=At(i+1);
            var frame=stack.Count>0?stack.Peek():null;
            if(dependency!=null && token.Kind=='s' && !predicates.Any(g=>active.Length==0 || (g.Condition.StartsWith('!')?g.Condition[1..]==active:g.Condition!=active)))
            {
                // NW's relative require/import and the MV/MZ loader's literal
                // file name. Dynamic arguments cannot establish a file edge.
                if((prev=="(" && At(i-2) is "require" or "import" && next==")" || prev is "import" or "from") &&
                    (token.Value.StartsWith("./",StringComparison.Ordinal)||token.Value.StartsWith("../",StringComparison.Ordinal)))
                    dependency(token.Value,false);
                else if(prev=="(" && At(i-2)=="loadScript" && At(i-3)=="." && At(i-4)=="PluginManager" && next==")")
                    dependency(token.Value,true);
            }
            if(token is {Kind:'i',Value:"if"} && next=="(" && pair[i+1]>i+1 && pair[i+1]-i<45)
            {
                int after=pair[i+1]+1;
                bool braced=At(after)=="{";
                int ret=braced?after+1:after;
                while(braced && At(ret)=="console" && At(ret+1)=="." && At(ret+3)=="(" && pair[ret+3]>ret+3)
                {
                    ret=pair[ret+3]+1;
                    if(At(ret)==";")ret++;
                }
                if(At(ret)=="return" && At(ret+1) is ";" or "}" &&
                    (!braced || pair[after]==ret+1 || pair[after]==ret+2) && TestModeGuard(i+2,pair[i+1]))
                {i=(frame?.End??tokens.Count)-1;continue;}
            }
            string lang=frame?.Locale??"";
            if(prev==":" && frame!=null && languageMaps.ContainsKey(pair[frame.End]))
            {
                var branch=locale(At(i-2));if(branch.Length>0)lang=branch;
            }
            if(token.Kind=='p' && pair[i]>i)
            {
                bool subscript=token.Value=="[" && i>0 && (tokens[i-1].Kind=='i' && prev is not ("return" or "yield" or "case") ||prev is ")" or "]" or "?.");
                string fn=token.Value=="("?prev:"";
                bool registersHandler=fn is "registerCommand" or "setHandler" or "addEventListener";
                bool skip=frame?.Skip==true || technical.Contains(i) || subscript || (!registersHandler && InternalCall.IsMatch(fn)) || TechnicalCall.IsMatch(fn) || fn is "if" or "switch" or "while" ||
                    token.Value=="(" && At(i-2)=="." && (At(i-3) is "console" or "path" or "fs" or "JSON" || At(i-3)=="ImageManager" && fn.StartsWith("load",StringComparison.Ordinal)) ||
                    prev==":" && InternalField.IsMatch(At(i-2)) && lang==(frame?.Locale??"");
                stack.Push(new(pair[i],skip,lang,fn));
                continue;
            }
            if(frame?.Skip==true || technical.Contains(i) || token.Kind is not ('s' or 'i')) continue;
            if(i>0 && tokens[i-1].Kind=='p' && prev=="+")continue;
            if (prev is not (":" or "," or "(" or "[" or "=" or "+" or "return" or "yield" or "=>" or "?" or "||" or "??")) continue;
            if(next==":" && prev!="?" || IsComparison(prev) || IsComparison(next))continue;
            bool field=prev is ":" or "=";
            string slot=field?At(i-2):"";
            if (field && InternalField.IsMatch(slot) && locale(slot).Length==0)continue;
            if (field && prev=="=" && At(i-3)=="." && At(i-4)=="style")continue;
            if(frame?.Function is "registerCommand" or "setHandler" or "addEventListener")continue;
            if(frame?.Function is "addCommand" or "drawText" or "drawTextEx" or "drawTextEllipsis" && prev==",")continue;
            bool hasLiteral=token.Kind=='s';
            int end=hasLiteral?i:OperandEnd(i);
            if(!hasLiteral && At(end+1)!="+")continue;
            string value=hasLiteral?token.Value:"\u0001";
            // Convert interpolations to positional engine placeholders (also used
            // by RPG Maker's String.format); never include author expressions.
            while(At(end+1)=="+" && end+2<tokens.Count)
            {
                int p=end+2;
                if(tokens[p].Kind=='s') {value+=tokens[p].Value;hasLiteral=true;end=p;}
                else if(tokens[p].Kind is 'i' or 'n' || At(p)=="(")
                {
                    value+="\u0001";end=OperandEnd(p);
                }
                else break;
                if(value.Length>6000)break;
            }
            if(value.Contains('\u0001'))
            {
                int variable=0;
                value=Regex.Replace(value,"\u0001",_=>"%"+(++variable).ToString(CultureInfo.InvariantCulture));
            }
            if(hasLiteral && !IsComparison(At(end+1)) && Readable(value,Display.IsMatch(slot)||Display.IsMatch(frame?.Function??"")) &&
               HasDisplayEvidence(script,tokens,pair,i,frame,slot,lang,displayInputs))
                yield return new(value,token.Offset,lang,string.Join(',',predicates.Select(g=>g.Condition)));
            i=end;
        }
    }

    private static List<Token> Lex(string source,Action check)
    {
        var tokens=new List<Token>();
        int p=0;
        while(p<source.Length)
        {
            if((tokens.Count&255)==0)check();
            int start=p;char c=source[p++];
            if(char.IsWhiteSpace(c))continue;
            if(c=='/' && p<source.Length && source[p]=='/')
            {while(p<source.Length && source[p] is not ('\n' or '\r'))p++;continue;}
            if(c=='/' && p<source.Length && source[p]=='*')
            {int pos=source.IndexOf("*/",p+1,StringComparison.Ordinal);p=pos<0?source.Length:pos+2;continue;}
            if(c=='/' && (tokens.Count==0||tokens[^1].Value is "(" or "[" or "," or "=" or ":" or "?" or "!" or "case" or "throw" or "return" or "=>" or "||" or "&&" or ";"))
            {
                bool set=false;
                while(p<source.Length)
                {
                    char r=source[p++];if(r=='\\' && p<source.Length)p++;
                    else if(r=='[')set=true;else if(r==']')set=false;
                    else if(r=='/'&&!set)break;else if(r is '\n' or '\r')break;
                }
                while(p<source.Length && char.IsAsciiLetter(source[p]))p++;
                tokens.Add(new("",start,'x'));continue;
            }
            if(c is '"' or '\'' or '`')
            {
                var value=new StringBuilder();bool valid=false;
                while(p<source.Length)
                {
                    char x=source[p++];if(x==c){valid=true;break;}
                    if(c=='`' && x=='$' && p<source.Length && source[p]=='{')
                    {
                        p++; if(!SkipInterpolation(source,ref p))break;
                        value.Append('\u0001');continue;
                    }
                    if(c!='`' && x is '\n' or '\r')break;
                    if(x=='\\' && p<source.Length)
                    {
                        x=source[p++];
                        if(x is '\n' or '\r'){if(x=='\r'&&p<source.Length&&source[p]=='\n')p++;continue;}
                        if(x is 'x' or 'u')
                        {
                            int digits=x=='x'?2:4;
                            if(p+digits>source.Length||!ushort.TryParse(source.AsSpan(p,digits),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var code))break;
                            p+=digits;x=(char)code;
                        }
                        else x=x switch{'n'=>'\n','r'=>'\r','t'=>'\t','b'=>'\b','f'=>'\f','v'=>'\v',_=>x};
                    }
                    if(value.Length<=6000)value.Append(x);
                }
                tokens.Add(new(valid&&value.Length<=6000?value.ToString():"",start,'s'));continue;
            }
            if(char.IsLetter(c)||c is '_' or '$')
            {
                while(p<source.Length && (char.IsLetterOrDigit(source[p])||source[p] is '_' or '$'))p++;
                tokens.Add(new(source[start..p],start,'i'));continue;
            }
            if(char.IsAsciiDigit(c))
            {
                while(p<source.Length && char.IsAsciiLetterOrDigit(source[p]))p++;
                tokens.Add(new(source[start..p],start,'n'));continue;
            }
            if(p<source.Length && (c=='='&&source[p]=='>' || "=!<>".Contains(c)&&source[p]=='=' || c=='?'&&source[p] is '.' or '?' || c=='|'&&source[p]=='|' || c=='&'&&source[p]=='&'))
            {p++;if(p<source.Length && source[p]=='=' && c is '=' or '!')p++;}
            tokens.Add(new(source[start..p],start,'p'));
        }
        return tokens;
    }

    private static bool SkipInterpolation(string source,ref int p)
    {
        int depth=1;
        while(p<source.Length)
        {
            char c=source[p++];
            if(c is '\'' or '"' or '`')
            {
                while(p<source.Length){char s=source[p++];if(s=='\\'&&p<source.Length)p++;else if(s==c)break;}
            }
            else if(c=='{')depth++;
            else if(c=='}' && --depth==0)return true;
        }
        return false;
    }
}
