using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static partial class RpgPluginLiterals
{
    private static readonly Regex ConfigKey = new(@"(?:file\s*name|animation\s*mode|sprite\s*figure|\b(?:bind|switch|offset|class|code|formula|symbol|identifier|path|font|command\s*id)\b)", RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex TechnicalVariable = new(@"(?:^|_)(?:ERROR|EXCEPTION|ASSERT|DEBUG)(?:_|$)|^_?(?:[Ss]ymbol|[Hh]itArea|[Pp]arts?Id|[Ff]ontFace|[Ff]ileName|[Aa]ssetPath|[Pp]aram(?:Id|eterId))[A-Z_]|^[Ff]ileName\d*$",RegexOptions.Compiled);

    // Track the producer when an identifier is used as a lookup key, an
    // exception or the sole output of a logging wrapper. Names alone do not
    // identify a wrapper: its implementation must end in a console write.
    private static HashSet<int> TechnicalUses(List<Token> ts,int[] pair,Action check)
    {
        string At(int i)=>i>=0 && i<ts.Count?ts[i].Value:"";
        bool Subscript(int i)=>i>0 && At(i)=="[" && (ts[i-1].Kind=='i' && At(i-1) is not ("return" or "yield") || At(i-1) is "]" or ")" or "?.");
        // A one-expression accessor can prove that a parameter is a property key.
        // Accept only an indexed this-field, with no calls, branches or string production.
        var lookupArguments=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int f=0;f<ts.Count;f++)
        {
            if((f&1023)==0)check();
            if(At(f)!="function"||At(f-1)!="="||At(f-3)!="."||At(f+1)!="("||pair[f+1]<=f+1)continue;
            int end=pair[f+1],body=end+1;
            if(At(body)!="{"||pair[body]<=body||pair[body]-body>24||At(body+1)!="return"||At(body+2)!="this"||At(body+3)!=".")continue;
            int stop=pair[body]-1;if(At(stop)==";")stop--;
            if(At(stop)!="]"||At(stop-2)!="["||ts[stop-1].Kind!='i')continue;
            if(Enumerable.Range(body+2,stop-body-1).Any(j=>ts[j].Kind!='i' && At(j) is not ("." or "[" or "]")))continue;
            for(int j=f+2;j<end;j+=2)
                if(At(j)==At(stop-1))lookupArguments[At(f-2)]=(j-f-2)/2;
        }
        var omit=new HashSet<int>();
        var wrappers=new HashSet<string>(StringComparer.Ordinal);
        var braces=new Stack<int>();
        var bindings=new Dictionary<(int Scope,string Name),int>();
        var keys=new HashSet<int>();
        var otherUses=new HashSet<int>();
        int End(int p)
        {
            int start=p;
            while(p<ts.Count&&p-start<12000)
            {
                if(ts[p].Kind=='p'&&At(p) is ";" or "," or ")" or "}" or "]")break;
                if(pair[p]>p)p=pair[p]+1;
                else p++;
            }
            return p;
        }
        void OmitValue(int p)
        {
            if(p>=ts.Count)return;
            if(At(p) is "[" or "{")
            {
                if(pair[p]>p && !Enumerable.Range(p+1,pair[p]-p-1).Any(j=>ts[j].Kind=='i' && At(j+1)=="("))omit.Add(p);
                return;
            }
            int end=End(p);
            if(ts[p].Kind!='s' && !(ts[p].Kind=='i'&&At(p+1)=="+"))return;
            for(int j=p;j<end;j++)
                if(ts[j].Kind=='s'||ts[j].Kind=='i'&&At(j+1)=="+")omit.Add(j);
        }
        for(int i=0;i<ts.Count;i++)
        {
            if((i&1023)==0)check();
            while(braces.TryPeek(out int open)&&pair[open]<=i)braces.Pop();
            string name=At(i);
            if(ts[i].Kind=='p'&&name=="{"&&pair[i]>i){braces.Push(i);continue;}
            if(ts[i].Kind!='i')continue;
            if(At(i+1)=="("&&pair[i+1]>i+1)
            {
                if(name=="alert"&&i+2<ts.Count&&ts[i+2].Kind=='s'&&Regex.IsMatch(At(i+2),
                    @"\b(?:package\.json|(?:update|check|configure)\s+(?:the\s+)?(?:plugin\s+)?parameters?\s+(?:for|of)|(?:plugin|script)\s+(?:load|initialization)\s+error)\b",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))omit.Add(i+2);
                int slot=name=="setNamespace"?1:At(i-1)=="."&&At(i-2)=="this"?lookupArguments.GetValueOrDefault(name,-1):-1;
                if(slot>=0)
                {
                    int arg=i+2;
                    for(int n=0;n<slot&&arg<pair[i+1];n++)
                    {while(arg<pair[i+1]&&At(arg)!=",")arg=pair[arg]>arg?pair[arg]+1:arg+1;arg++;}
                    if(arg<pair[i+1]&&ts[arg].Kind=='s'&&At(arg+1) is "," or ")")omit.Add(arg);
                }
            }
            if(At(i+1)=="=" && (i==0||At(i-1)!=".") && braces.TryPeek(out var block))
                bindings[(block,name)]=i+2;
            if(At(i+1)=="=" && TechnicalVariable.IsMatch(name))OmitValue(i+2);
            if(At(i+1)=="=" && Regex.IsMatch(name,@"^_?(?:eval|debug)(?:Mode|State|Tag|Key)\d*$"))OmitValue(i+2);
            // parameters[name] and parameters[sounds[i]] use the source as an
            // identifier, even when the spellings are ordinary words.
            if(At(i+1)!="=" && At(i-1)!="." && At(i+1)!=":")
            {
                foreach(int scope in braces)
                    if(bindings.TryGetValue((scope,name),out var p))
                    {
                        if(Subscript(i-1) && (At(i+1)=="]" || At(i+1)=="["&&pair[i+1]>i+1&&At(pair[i+1]+1)=="]"))keys.Add(p);
                        else if(!(At(i+1)=="."&&At(i+2)=="length"))otherUses.Add(p);
                        break;
                    }
            }
            if(name=="getNative" && At(i+1)=="(" && pair[i+1]>i+1)
            {
                int last=pair[i+1]-1;if(ts[last].Kind=='s'&&At(last-1)==",")omit.Add(last);
            }
            if(name!="console" || At(i+1)!="." || At(i+2) is not ("log" or "error" or "warn" or "debug" or "trace") || At(i+3)!="(" || pair[i+3]<0)continue;
            int close=pair[i+3];
            if(close!=i+5||ts[i+4].Kind!='i')continue;
            string logged=At(i+4);
            bool reused=false;
            int scopeEnd=braces.TryPeek(out var containing)?pair[containing]:ts.Count;
            for(int n=close+1;n<scopeEnd;n++)
            {
                if(ts[n].Kind!='i'||At(n)!=logged||At(n-1)==".")continue;
                if(At(n+1)=="=")break;
                reused=true;break;
            }
            if(reused)continue;
            int cursor=i-1;
            while(cursor>=0)
            {
                if(At(cursor)==";")cursor--;
                int last=cursor;
                while(cursor>=0)
                {
                    if(pair[cursor]>=0&&pair[cursor]<cursor){cursor=pair[cursor]-1;continue;}
                    if(ts[cursor].Kind=='p'&&At(cursor) is ";" or "{" or "}")break;
                    cursor--;
                }
                int begin=cursor+1;
                if(At(begin) is "var" or "const" or "let")begin++;
                if(At(begin)!=logged)break;
                int equals=At(begin+1)=="+"?begin+2:begin+1;
                if(At(equals)!="=")break;
                for(int k=equals+1;k<=last;k++)if(ts[k].Kind=='s')omit.Add(k);
                if(equals==begin+1)break;
            }
            if(!braces.TryPeek(out int body)||pair[body]-(close+1)>1 || body==0 || At(body-1)!=")")continue;
            int fn=pair[body-1]-1;
            if(At(fn)!="function" || Enumerable.Range(body+1,i-body-1).Any(n=>At(n) is "return" or "throw" or "drawText" or "addCommand"))continue;
            for(int j=fn-1;j>=Math.Max(0,fn-10);j--)
            {
                if(At(j) is ";" or "{" or "}")break;
                if(At(j)=="=" && j>=2 && ts[j-1].Kind=='i' && At(j-2)==".")
                {wrappers.Add(At(j-1));break;}
            }
        }
        foreach(int p in keys.Except(otherUses))OmitValue(p);
        var actionLists=new Stack<int>();
        for(int i=0;i<ts.Count;i++)
        {
            if((i&1023)==0)check();
            while(actionLists.TryPeek(out int e)&&e<=i)actionLists.Pop();
            if(ts[i].Kind=='p'&&pair[i]>i&&At(i) is "(" or "[")
            {
                string field=At(i-1)=="="?At(i-2):At(i-1)=="push"&&At(i-2)=="."?At(i-3):"";
                if(Regex.IsMatch(field,@"(?:action(?:Setup|Whole|Target|Sequence|Finish|List)|commandList)",RegexOptions.IgnoreCase))actionLists.Push(pair[i]);
            }
            if(ts[i].Kind!='s')continue;
            if(At(i-1)=="||" && At(i-2)=="]" && pair[i-2]>=0)
            {
                int first=pair[i-2]+1;
                if(Enumerable.Range(first,i-2-first).Any(n=>ts[n].Kind=='s'&&ConfigKey.IsMatch(At(n))))omit.Add(i);
            }
            if(At(i-1)=="("&&wrappers.Contains(At(i-2))&&At(i-3)==".")omit.Add(i-1);
            if(At(i-1) is "(" or "," && At(i-2) is "setNamespace" or "getNamespace")omit.Add(i);
            if(actionLists.Count>0 && At(i-1)=="[" && At(i+1) is "," or "]" && At(i-2) is "[" or "," or "(" &&
                Regex.IsMatch(ts[i].Value,@"^[A-Z]{2,}(?: [A-Z]{2,})+$") &&
                (At(i+2)=="[" || At(i+1)=="]"))omit.Add(i);
            if(Regex.IsMatch(ts[i].Value,@"^(?:[A-Z][A-Z\d_ ]{1,45} (?:ERROR|EXCEPTION))(?:[.:]|$)"))
            {
                for(int j=i-1;j>=Math.Max(0,i-50);j--)if(At(j)=="catch"&&At(j+1)=="("&&pair[j+1]>j&&At(pair[j+1]+1)=="{"&&pair[pair[j+1]+1]>i){omit.Add(i);break;}
            }
        }
        return omit;
    }
}
