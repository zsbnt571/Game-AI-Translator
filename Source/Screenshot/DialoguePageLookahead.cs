using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed class DialoguePageLookahead
{
    private static readonly Regex Wolf=new(@"^(?<scope>(?:event:\d+/page:\d+|common:\d+))/command:(?<index>\d+):(?:101|150)/text:0$",RegexOptions.CultureInvariant);
    private static readonly Regex Novel=new(@"^(?<scope>.*/(?:commands|list))/(?<index>\d+)/params/message/(?:defaultText|text)$",RegexOptions.CultureInvariant);
    private readonly Dictionary<string,string[]> after=new(StringComparer.Ordinal);
    internal DialoguePageLookahead(IEnumerable<CatalogTextOrigin> origins)
    {
        var places=new Dictionary<(string File,string Language,string Scope,int Index),HashSet<string>>();
        foreach(var o in origins)
        {
            var expression=o.Kind switch{"wolf-display-command"=>Wolf,"vnmaker-display-field"=>Novel,_=>null};
            if(expression==null || o.Location.Length>1024)continue;
            var m=expression.Match(o.Location);
            if(!m.Success||!int.TryParse(m.Groups["index"].Value,out int index)||index>1000000)continue;
            var key=(o.File,o.Language,m.Groups["scope"].Value,index);
            if(!places.TryGetValue(key,out var rows))places[key]=rows=new(StringComparer.Ordinal);
            rows.Add(o.Text);
        }
        var repeated=new HashSet<string>(StringComparer.Ordinal);
        foreach(var (key,rows) in places)
        {
            if(rows.Count!=1)continue;
            string owner=rows.First();
            if(after.ContainsKey(owner)){repeated.Add(owner);continue;}
            var next=new List<string>();
            for(int delta=1;delta<=8;delta++){
                if(!places.TryGetValue((key.File,key.Language,key.Scope,key.Index+delta),out var adjacent)||adjacent.Count!=1)break;
                next.Add(adjacent.First());
            }
            after[owner]=next.ToArray();
        }
        foreach(string duplicate in repeated)after.Remove(duplicate);
    }
    internal IEnumerable<string> Next(string current)=>after.GetValueOrDefault(current)??[];
}
