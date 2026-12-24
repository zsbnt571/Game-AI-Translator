using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static partial class ElectronInterfaceCatalog
{
    private static readonly Regex StateCaption=new("""['"`]aria-label['"`]\s*,\s*[\w$.()]+\.\w+\s*$""");
    private static readonly Regex AbsentBranch=new(@"^\s*:\s*(?:void\s+0|undefined|null)\s*[,)]");
    private static readonly Regex Item=new("""(?:\{|,)\s*['"]?(?:id|icon|state|checked|done)['"]?\s*:\s*[^{};,]{1,64}\s*,\s*$""");

    // Only resolve complete UI properties, never evaluate JS. A number comes
    // from a numeric prop default, a name from a unique JSON property, and
    // an indexed caption from an existing numbered title in that same data.
    internal sealed class Bindings
    {
        private readonly Dictionary<string,string?> names=new(StringComparer.Ordinal);
        private readonly HashSet<string> titles=new(StringComparer.Ordinal);
        private int budget=256;
        private readonly SortedSet<string> numberedTitles=new(StringComparer.Ordinal);
        private readonly SortedSet<int> totals=new();
        // A notification may count just the current row or the running total.
        // Accept a single nonnegative counter from an ordered, titled series.
        private void Series(JsonElement array)
        {
            int sum=0,index=0;
            string? column=null;
            var rows=new List<(string Title,int Count)>();
            foreach(var row in array.EnumerateArray())
            {
                if(!row.TryGetProperty("number",out var n)||n.ValueKind!=JsonValueKind.Number||
                    !n.TryGetInt32(out var number)||number!=++index||
                    row.GetProperty("title") is not {ValueKind:JsonValueKind.String} title||
                    Label(title.GetString()) is not {Length:<=100} text)return;
                var metrics=row.EnumerateObject().Where(p=>p.Name.EndsWith("Count",StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if(metrics.Length!=1||metrics[0].Value.ValueKind!=JsonValueKind.Number||
                    !metrics[0].Value.TryGetInt32(out int count)||count is <0 or >10000)return;
                column??=metrics[0].Name;
                if(column!=metrics[0].Name)return;
                rows.Add((text,count));
            }
            foreach(var row in rows)
            {
                if(numberedTitles.Count>=256||totals.Count>=256)break;
                numberedTitles.Add(row.Title);
                if(row.Count>0){totals.Add(row.Count);totals.Add(sum+=row.Count);}
            }
        }

        // Only the text setter in a reactive callback. A template assigned to
        // a URL, attribute or arbitrary variable must never become dialogue.
        private static readonly Regex Setter=new(@"(?:=>|,)\s*[\w$]+\(\s*[\w$]+\s*,\s*$");
        private static readonly Regex Notice=new(
            @"^\$\{(?<obj>[\w$]+)\.(?<prop>[\w$]+)\s*\?\?\s*``\}(?<body> [\p{L} ,!-]{2,64})"+
            @"(?:\$\{\k<obj>\.\k<prop>\s*===\s*1\s*\?\s*`(?<one>[\p{L} ]{0,12})`\s*:\s*`(?<many>[\p{L} ]{0,12})`\}(?<tail>[\p{L} ,!.-]{0,64}))?`\s*\)");
        internal IEnumerable<string> Notices(string js,int start)
        {
            if(budget<=0||numberedTitles.Count==0)return Array.Empty<string>();
            string prefix=js[Math.Max(0,start-120)..(start-1)];
            if(!prefix.Contains("=>",StringComparison.Ordinal)||!Setter.IsMatch(prefix))return Array.Empty<string>();
            var m=Notice.Match(js[start..Math.Min(start+320,js.Length)]);
            if(!m.Success)return Array.Empty<string>();
            string body=m.Groups["body"].Value;
            IEnumerable<string> values;
            if(m.Groups["many"].Success)
                values=totals.Select(n=>n.ToString(System.Globalization.CultureInfo.InvariantCulture)+body+
                    m.Groups[n==1?"one":"many"].Value+m.Groups["tail"].Value);
            else if(m.Groups["prop"].Value=="title")values=numberedTitles.Select(s=>s+body);
            else return Array.Empty<string>();
            var result=values.Select(Label).OfType<string>().Take(budget).ToArray();
            budget-=result.Length;
            return result;
        }
        private readonly Dictionary<string,int> counts=new(StringComparer.OrdinalIgnoreCase);
        internal void Add(JsonElement node,string parent="")
        {
            if(node.ValueKind==JsonValueKind.Array)
            {
                // Prefer the packaged row count to a component's fallback total.
                if(parent.EndsWith("Summaries",StringComparison.OrdinalIgnoreCase)&&node.GetArrayLength() is >0 and <=2048 &&
                    node.EnumerateArray().All(row=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty("title",out _)))
                {
                    Series(node);
                    string property="total"+parent[..^9]+"s";
                    if(!counts.TryAdd(property,node.GetArrayLength())&&counts[property]!=node.GetArrayLength())counts[property]=0;
                }
                foreach(var child in node.EnumerateArray())Add(child,parent);
                return;
            }
            if(node.ValueKind!=JsonValueKind.Object)return;
            foreach(var f in node.EnumerateObject())
            {
                if(f.Value.ValueKind!=JsonValueKind.String){Add(f.Value,f.Name);continue;}
                if(f.NameEquals("title")&&titles.Count<2048&&Label(f.Value.GetString()) is {} caption)
                    titles.Add(caption);
                if(f.NameEquals("name")&&Containers.Contains(parent)&&Label(f.Value.GetString()) is {} name)
                {
                    if(!names.TryAdd(parent,name)&&names[parent]!=name)names[parent]=null;
                }
            }
        }
        private static readonly Regex Slot=new(@"\$\{([^{}\r\n]{1,64})\}");
        // Derived counts must refer to the same literal list. Reject mixed
        // arrays, nested expressions and computed calls we cannot prove.
        private static readonly Regex Progress=new(
            @"^\$\{[\w$]+\(([\w$]+)\)\?\?``\}([\p{L} ]{3,40})\$\{[\w$]+\(([\w$]+)\)\.length\?\?``\}([\p{L} ]{2,40})$");
        internal string? ListProgress(string js,int start)
        {
            if(budget--<=0)return null;
            int end=js.IndexOf(".length??``} ",start,Math.Min(240,js.Length-start),StringComparison.Ordinal);
            if(end<0)return null;
            end+=".length??``} ".Length;
            end=js.IndexOf('`',end,Math.Min(60,js.Length-end));
            if(end<0)return null;
            var match=Progress.Match(js[start..end]);
            if(!match.Success)return null;
            var scope=js[Math.Max(0,start-8192)..start];
            string list=match.Groups[3].Value,filtered=match.Groups[1].Value;
            if(!Regex.IsMatch(scope,@"\b"+Regex.Escape(filtered)+@"=\w+\(\(\)=>\w+\("+Regex.Escape(list)+@"\)\.filter\([^;]{1,160}\)\.length\)"))return null;
            var source=Regex.Match(scope,@"\b"+Regex.Escape(list)+@"=\w+\(\(\)=>\[");
            if(!source.Success)return null;
            var elements=WebTextCatalog.ArrayItems(scope,source.Value[..^1]);
            if(elements.Length==0||elements.Any(s=>!s.StartsWith('{')||!s.EndsWith('}')||!s.Contains("text:")))return null;
            return Label("0"+match.Groups[2].Value+elements.Length+match.Groups[4].Value);
        }
        private static readonly Regex Getter=new(@"^([a-zA-Z_$][\w$]*)\(([\w$?]*)\)$");
        private static readonly Regex NumberProp=new("""^[\w$]+\([\w$]+,\s*['"`]([\w$]+)['"`],\s*\d+,\s*(\d{1,8})\)""");
        private static readonly Regex NameProp=new(@"^[\w$]+\(\(\)=>[\w$]+\([\w$]+\)\?*\.[\w$]+\.(\w+)\.name(?:\?\?|\))");
        private static readonly Regex Counter=new("""\breturn\s+[^;{}`]{1,100}\?`([\p{L} ]{2,48})\$\{[\w$]+\+1\}`:""");
        private string? Bind(string expression,string scope)
        {
            var getter=Getter.Match(expression);
            if(!getter.Success)return null;
            var symbol=getter.Groups[1].Value;
            string arg=getter.Groups[2].Value;
            if(arg.Contains("??",StringComparison.Ordinal))
            {
                int declaration=scope.LastIndexOf("function "+symbol+"(",StringComparison.Ordinal);
                if(declaration<0)return null;
                var match=Counter.Match(scope[declaration..Math.Min(scope.Length,declaration+512)]);
                string first=match.Groups[1].Value+"1";
                return match.Success&&titles.Contains(first)?first:null;
            }
            var key=arg.Length==0?symbol:arg;
            int index=scope.LastIndexOf(key+"=",StringComparison.Ordinal);
            if(index<0||index>0&&(char.IsLetterOrDigit(scope[index-1])||scope[index-1] is '_' or '$' or '.'))return null;
            var assignment=scope[(index+key.Length+1)..Math.Min(scope.Length,index+144)];
            if(arg.Length==0)
            {
                var n=NumberProp.Match(assignment);
                if(!n.Success)return null;
                int known=counts.GetValueOrDefault(n.Groups[1].Value);
                return known>0?known.ToString(System.Globalization.CultureInfo.InvariantCulture):n.Groups[2].Value;
            }
            var name=NameProp.Match(assignment);
            return name.Success?names.GetValueOrDefault(name.Groups[1].Value):null;
        }
        internal string? Resolve(string js,int start,int end)
        {
            if(budget--<=0)return null;
            string raw=js[start..end],scope=js[Math.Max(0,start-8192)..start];
            if(raw.Contains('\\')||Slot.Matches(raw).Count is <1 or >4)return null;
            var result=Slot.Replace(raw,m=>Bind(m.Groups[1].Value,scope)??m.Value);
            return Label(result);
        }
    }
}
