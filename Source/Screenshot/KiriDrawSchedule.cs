using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

// Recognise the small, statically traceable subset of standalone TJS where a
// running timer actually reissues the literal draws. This never evaluates TJS.
// Unknown control flow still permits discovery in the read-only catalog.
internal sealed class KiriDrawSchedule
{
    private const string Id=@"([A-Za-z_]\w*)";
    private static readonly Regex Function=new(@"^function\s+"+Id+@"\s*\(\s*\)\s*\{$");
    private static readonly Regex Timer=new(@"^var\s+"+Id+@"\s*=\s*new\s+Timer\s*\(\s*"+Id+@"\s*,\s*(?:""""|'')\s*\)\s*;$");
    private static readonly Regex Option=new("^"+Id+@"\s*\.\s*(enabled|interval)\s*=\s*(true|false|[1-9]\d{0,8})\s*;$");
    private static readonly Regex Call=new("^"+Id+@"\s*\(\s*\)\s*;$");
    private static readonly Regex Binding=new(@"^(?:var\s+)?"+Id+@"\s*(?:\+\+|--|[+\-*]?=|;)");
    private static readonly Regex Identifier=new(@"[A-Za-z_]\w*");
    private static readonly Regex Member=new("^"+Id+@"\s*\.");
    private static readonly Regex Control=new(@"^(?:if|else|for|do|while|with|switch|try|catch|finally|return|throw|break|continue|delete|invalidate|class|function|const|property)\b");
    private readonly Dictionary<string,List<string>> calls=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> timers=new(StringComparer.Ordinal);
    private readonly HashSet<string> active=new(StringComparer.Ordinal);
    private readonly HashSet<string> drawings=new(StringComparer.Ordinal);
    private readonly HashSet<string> assigned=new(StringComparer.Ordinal);
    private readonly HashSet<string> outsideOptions=new(StringComparer.Ordinal);
    private readonly HashSet<string> layers=new(StringComparer.Ordinal);
    private string scope="";
    private bool unknown;

    internal void RecordDrawing()=>drawings.Add(scope);

    internal void Visit(string code,bool layer)
    {
        if(unknown)return;
        if(code[^1]=='{')
        {
            var match=Function.Match(code);
            string name=match.Groups[1].Value;
            if(scope!=""||!match.Success||!calls.TryAdd(name,[])||calls.Count>256)unknown=true;
            else scope=name;
            return;
        }
        if(code[^1]=='}')
        {
            if(scope==""||code!="}")unknown=true;
            scope="";
            return;
        }
        if(Control.IsMatch(code)){unknown=true;return;}
        var timer=Timer.Match(code);
        if(timer.Success)
        {
            if(scope!=""||!timers.TryAdd(timer.Groups[1].Value,timer.Groups[2].Value))unknown=true;
            return;
        }
        var option=Option.Match(code);
        if(option.Success&&timers.ContainsKey(option.Groups[1].Value))
        {
            var name=option.Groups[1].Value;
            string value=option.Groups[3].Value;
            if(scope!="")unknown=true;
            if(option.Groups[2].Value=="interval")
            {
                if(!int.TryParse(value,out _))unknown=true;
            }
            else if(value=="true")active.Add(name);
            else if(value=="false")active.Remove(name);
            else unknown=true;
            return;
        }
        var call=Call.Match(code);
        if(call.Success)
        {
            if(scope!="")calls[scope].Add(call.Groups[1].Value);
            return;
        }
        // An alias, argument or chained assignment could stop the timer
        // without ever mentioning its original name again. Keep this path
        // conservative, but ignore identifier-like words inside string data.
        for(int pos=0;pos<code.Length;)
        {
            if(code[pos] is '"' or '\'')
            {
                int end=code.IndexOf(code[pos],pos+1);
                if(end<0){unknown=true;return;}
                pos=end+1;
                continue;
            }
            if(!char.IsAsciiLetter(code[pos])&&code[pos]!='_'){pos++;continue;}
            var id=Identifier.Match(code,pos);
            outsideOptions.Add(id.Value);
            pos+=id.Length;
        }
        var binding=Binding.Match(code);
        if(binding.Success)
        {
            string name=binding.Groups[1].Value;
            if(layer)
            {
                if(scope!=""||!layers.Add(name))unknown=true;
            }
            else assigned.Add(name);
            return;
        }
        if(!Member.IsMatch(code)&&code!=";")unknown=true;
    }

    internal bool CoversDrawings()
    {
        if(unknown||scope!=""||active.Count==0||drawings.Count==0||drawings.Contains("")||
            assigned.Overlaps(timers.Keys)||assigned.Overlaps(calls.Keys)||assigned.Overlaps(layers)||
            layers.Overlaps(timers.Keys)||layers.Overlaps(calls.Keys)||outsideOptions.Overlaps(timers.Keys)||
            timers.Keys.Any(calls.ContainsKey))return false;
        var reachable=new HashSet<string>(StringComparer.Ordinal);
        var stack=new HashSet<string>(StringComparer.Ordinal);
        bool VisitFunction(string name)
        {
            if(reachable.Contains(name))return true;
            if(!calls.TryGetValue(name,out var targets)||!stack.Add(name))return false;
            foreach(string target in targets)
                if(!VisitFunction(target))return false;
            stack.Remove(name);
            return reachable.Add(name);
        }
        foreach(string name in active)
            if(!VisitFunction(timers[name]))return false;
        return drawings.IsSubsetOf(reachable);
    }
}
