using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Store one verified edge per source. Repeated lines, choices, jumps and gaps
// are boundaries, never invitations to guess the next location in a file.
internal sealed class DialoguePageLookahead
{
    private static readonly Regex Wolf=new(@"^(?<scope>(?:event:\d+/page:\d+|common:\d+))/command:(?<index>\d+):(?:101|150)/text:0$",RegexOptions.CultureInvariant);
    private static readonly Regex Novel=new(@"^(?<scope>.*/(?:commands|list))/(?<index>\d+)/params/message/(?:defaultText|text)$",RegexOptions.CultureInvariant);
    private static readonly Regex Renpy=new(@"^line:(?<index>[1-9]\d*)/say/",RegexOptions.CultureInvariant);
    private static readonly Regex Rpg=new(@"^(?<scope>.*/list)/(?<index>\d+)/parameters/0$",RegexOptions.CultureInvariant);
    private readonly record struct Slot(string File,string Member,string Language,string Kind,string Scope,int Index);
    private readonly Dictionary<string,string> after=new(StringComparer.Ordinal);
    internal DialoguePageLookahead(IEnumerable<CatalogTextOrigin> origins,IReadOnlyDictionary<string,GameDialogueContext>? contexts=null,CancellationToken token=default)
    {
        var places=new Dictionary<Slot,(string Text,int Step)?>();
        var unique=new Dictionary<string,CatalogTextOrigin?>(StringComparer.Ordinal);
        int count=0;
        foreach(var o in origins)
        {
            if((++count&511)==0)token.ThrowIfCancellationRequested();
            if(count>200000)return;
            var expression=o.Kind switch{"wolf-display-command"=>Wolf,"vnmaker-display-field"=>Novel,
                "renpy-say"=>Renpy,"dialogue"=>Rpg,_=>null};
            if(expression==null&&o.Kind is not ("unity-resource" or "tyrano-text"))continue;
            if(expression==null&&contexts is not {Count:>0})continue;
            if(!unique.TryAdd(o.Text,o))unique[o.Text]=null;
            if(expression==null||o.Location.Length>1024)continue;
            var m=expression.Match(o.Location);
            if(!m.Success||!int.TryParse(m.Groups["index"].Value,out int index)||index>1000000)continue;
            var key=new Slot(o.File,o.Container,o.Language,o.Kind,m.Groups["scope"].Value,index);
            int step=o.Kind=="dialogue"?o.DialogueStep:1;
            if(!places.TryAdd(key,(o.Text,step)))places[key]=null;
        }
        var conflict=new HashSet<string>(StringComparer.Ordinal);
        void Link(string previous,string next)
        {
            if(contexts?.GetValueOrDefault(previous)?.ChoiceScope!=null||contexts?.GetValueOrDefault(next)?.ChoiceScope!=null)return;
            if(previous==next||unique.GetValueOrDefault(previous)==null||unique.GetValueOrDefault(next)==null||conflict.Contains(previous))return;
            if(!after.TryAdd(previous,next)&&after[previous]!=next){after.Remove(previous);conflict.Add(previous);}
        }
        foreach(var (key,row) in places)
        {
            if((++count&511)==0)token.ThrowIfCancellationRequested();
            if(row is not {} item||item.Step is not (1 or 2))continue;
            if(places.TryGetValue(key with{Index=key.Index-item.Step},out var before)&&before is {} anchor)
                Link(anchor.Text,item.Text);
        }
        if(contexts!=null)
            foreach(var (text,context) in contexts)
            {
                token.ThrowIfCancellationRequested();
                if(context.ChoiceScope!=null||context.Previous.LastOrDefault() is not {} previous||
                    unique.GetValueOrDefault(text) is not {Kind:"unity-resource" or "tyrano-text"} current||
                    unique.GetValueOrDefault(previous) is not {} prior||current.Kind!=prior.Kind||
                    current.File!=prior.File||current.Container!=prior.Container||current.Language!=prior.Language)continue;
                Link(previous,text);
            }
    }
    internal bool HasNext(string current)=>after.ContainsKey(current);
    internal IEnumerable<string> Next(string current)
    {
        if(!after.ContainsKey(current))yield break;
        var used=new HashSet<string>(StringComparer.Ordinal){current};
        for(int i=0;i<8&&after.TryGetValue(current,out var next)&&used.Add(next);i++)
        {yield return next;current=next;}
    }
}

// Some bridges send each line only once. Retain a single screen while the
// asynchronous order index catches up. A later branch or page supersedes it.
internal sealed class DialoguePageSignal
{
    private sealed record Pending(string[] Texts,int Epoch,string Locale,long Time);
    private Pending? pending;

    internal string? Anchor(DialoguePageLookahead? order,bool building,string current,string[] visible,
        bool pageReported,bool liveBranch,int epoch,string locale,long now)
    {
        if(liveBranch||!building&&order==null){pending=null;return null;}
        if(current.Length>0||visible.Length>0)
        {
            pending=null;
            if(order!=null)return current.Length>0?current:Unique(visible,order);
            if(current.Length>0||visible.Length<=16)
                pending=new(current.Length>0?[current]:visible.ToArray(),epoch,locale,now);
            return null;
        }
        if(pending==null)return null;
        if(pageReported||pending.Epoch!=epoch||pending.Locale!=locale||now-pending.Time>4000)
        {pending=null;return null;}
        if(order==null)return null;
        var held=pending.Texts;
        pending=null;
        return Unique(held,order);
    }
    private static string? Unique(string[] texts,DialoguePageLookahead order)
    {
        if(texts.Length>16)return null;
        string? source=null;
        for(int i=0;i<Math.Min(texts.Length,16);i++)
        {
            if(!order.HasNext(texts[i]))continue;
            if(source!=null&&source!=texts[i])return null;
            source=texts[i];
        }
        return source;
    }
}
