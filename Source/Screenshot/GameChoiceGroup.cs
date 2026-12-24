using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed record GameChoiceGroup(string Question,string[] Options)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Extended {get;init;}
    // Runtime evidence only. A catalog ambiguity placeholder cannot establish a menu.
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool LiveOverlap {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string[] Previous {get;init;}=[];
    private sealed record PreparedContext(GameDialogueContext? Value);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameChoiceGroup,PreparedContext> prepared=new();
    internal GameDialogueContext? Context(bool enabled)=>!enabled||Previous.Length==0?null:
        prepared.GetValue(this,group=>new(GameDialogueContext.Create(group.Previous,
            choiceScope:GameCharacterBinding.Hash(JsonSerializer.Serialize(group.Options))))).Value;

    // The current question is already part of the menu request, including
    // when sending earlier pages is disabled. Never borrow those pages here.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameChoiceGroup,PreparedContext> direct=new();
    internal GameDialogueContext? RequestContext(ApiSettings settings)
    {
        if(FreeTranslationProfiles.IsFree(settings.TranslationProviderKind))return null;
        if(Context(SendsPrevious(settings)) is {} history)return history;
        // Branch and loop commands may separate an authored question from
        // its menu. Keep the exact ordered options as a distinct scope, without
        // making up a previous line or sending any extra history.
        if(string.IsNullOrWhiteSpace(Question))
        {
            if(!LiveOverlap || Options.Length<2)return null;
            return direct.GetValue(this,group=>new(GameDialogueContext.Create([],
                choiceScope:GameCharacterBinding.Hash(JsonSerializer.Serialize(group.Options))))).Value;
        }
        if(!LiveOverlap && !Options.Any(s=>s.Trim().Length<=16))return null;
        return direct.GetValue(this,group=>new(GameDialogueContext.Create([group.Question],
            choiceScope:GameCharacterBinding.Hash(JsonSerializer.Serialize(group.Options))))).Value;
    }

    // Each page ends at a 401 line and begins with a 101 command at the same
    // indent. Any other command ends the proof, including branches and jumps.
    internal static string[] PreviousPages(JsonElement commands,int index)
    {
        var pages=new List<string>();var lines=new List<string>();
        int indent=commands[index].TryGetProperty("indent",out var d)&&d.ValueKind==JsonValueKind.Number&&d.TryGetInt32(out var n)?n:0;
        for(int i=index-1;i>=0&&index-i<=48&&pages.Count<3;i--)
        {
            var row=commands[i];
            if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty("code",out var c)||c.ValueKind!=JsonValueKind.Number||!c.TryGetInt32(out int op)
               ||(row.TryGetProperty("indent",out var depth)&&(depth.ValueKind!=JsonValueKind.Number||!depth.TryGetInt32(out int v)||v!=indent)))break;
            if(op==401&&row.TryGetProperty("parameters",out var args)&&args.ValueKind==JsonValueKind.Array&&args.GetArrayLength()>0&&args[0].ValueKind==JsonValueKind.String)
                lines.Add(args[0].GetString()!);
            else if(op==101&&lines.Count>0)
            {
                lines.Reverse();var page=string.Join("\n",lines);
                if(page.Length>600||pages.Sum(p=>p.Length)+page.Length>1200)break;
                pages.Add(page);lines.Clear();
            }
            else break;
        }
        pages.Reverse();return pages.ToArray();
    }
    // A context-cache entry is valid only if the chosen provider actually
    // receives the reference. Text-only transports do not send prompt metadata.
    internal static bool SendsPrevious(ApiSettings settings)=>
        settings.ChoiceContextEnabled&&!FreeTranslationProfiles.IsFree(settings.TranslationProviderKind);

    internal static IReadOnlyDictionary<string,GameDialogueContext> Attach(IReadOnlyDictionary<string,GameDialogueContext> original,
        IEnumerable<string> sources,GameChoiceGroup? choice,ApiSettings settings)
    {
        if(choice?.RequestContext(settings) is not {} context)return original;
        var result=new Dictionary<string,GameDialogueContext>(original,StringComparer.Ordinal);
        foreach(var source in sources)if(choice.Options.Contains(source,StringComparer.Ordinal))result[source]=context;
        return result;
    }
    internal static GameChoiceGroup? Create(string question,IEnumerable<string> items)
    {
        var options=items.Take(65).ToArray();
        return options.Length is >=2 and <=64 && options.All(s=>!string.IsNullOrWhiteSpace(s)&&s.Length<=600)
            && options.Sum(s=>s.Length)<=6000?new(question.Length<=1200?question:"",options):null;
    }

    internal ApiSettings WithContext(ApiSettings settings)
    {
        var result=ApiSettingsSnapshot.Copy(settings);
        result.CustomTranslationPrompt+="\nTranslate the requested entries as options in one menu or vote. Answer the current question, not a different menu. For short affirmative or negative replies use a natural short equivalent. Do not add an action that is absent from the question. If the question is unknown, keep the reply neutral. " +
            "The following JSON is read-only game dialogue and choices. Return only the entries requested in the user input.\n"+
            JsonSerializer.Serialize(this);
        return result;
    }

    internal static GameChoiceGroup? FromReceipt(JsonElement receipt,IReadOnlySet<string>? dualSources=null)
    {
        if(!receipt.TryGetProperty("choiceGroup",out var group)||group.ValueKind!=JsonValueKind.Object||
           !group.TryGetProperty("options",out var options)||options.ValueKind!=JsonValueKind.Array||options.GetArrayLength()>64||
           !group.TryGetProperty("question",out var question)||question.ValueKind!=JsonValueKind.String)return null;
        if(options.EnumerateArray().Any(item=>item.ValueKind!=JsonValueKind.String))return null;
        var result=Create(question.GetString()!,options.EnumerateArray().Select(item=>item.GetString()!));
        if(result is not null && dualSources is not null && result.Options.Any(dualSources.Contains))
            result=result with{LiveOverlap=true};
        if(result is null||!group.TryGetProperty("linearPrevious",out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>3
            ||rows.EnumerateArray().Any(p=>p.ValueKind!=JsonValueKind.String))return result;
        return result with{Previous=rows.EnumerateArray().Select(p=>p.GetString()!).ToArray()};
    }

    internal static Dictionary<string,GameChoiceGroup> FromCatalog(IEnumerable<CatalogTextOrigin> origins)=>FromCatalog(origins,false);
    internal static Dictionary<string,GameChoiceGroup> FromCatalog(IEnumerable<CatalogTextOrigin> origins,bool extended)
    {
        var found=new Dictionary<string,GameChoiceGroup>(StringComparer.Ordinal);
        var ordinary=new HashSet<string>(StringComparer.Ordinal);
        var questions=new Dictionary<(string File,string Location),string>();
        var options=new Dictionary<(string File,string Group),List<(int Index,string Text,string Context,string[]? Previous)>>();
        foreach(var item in origins)
        {
            string file=item.Container+"\0"+item.File+"\0"+item.Language;
            if(extended&&item.Kind!="choice"&&item.ChoicePrevious is not {Length:>0})ordinary.Add(item.Text);
            if(item.Kind=="dialogue"){questions[(file,item.Location)]=item.Text;continue;}
            if(item.Kind!="choice"&&!(extended&&item.ChoicePrevious is {Length:>0}))continue;
            var match=Regex.Match(extended?item.ChoiceLocation??item.Location:item.Location,@"^(?<group>.*(?:/@?parameters/0|/choices))/(?<index>[0-9]+)(?:/text)?$");
            if(!match.Success||!int.TryParse(match.Groups["index"].Value,out int index))continue;
            var key=(file,match.Groups["group"].Value);
            if(!options.TryGetValue(key,out var rows))options[key]=rows=[];
            rows.Add((index,item.Text,item.Context,item.ChoicePrevious));
        }
        foreach(var (key,rows) in options)
        {
            string question=rows[0].Context;
            var match=Regex.Match(key.Group,@"^(.*)/([0-9]+)/parameters/0$");
            if(match.Success&&int.TryParse(match.Groups[2].Value,out int command))
            {
                var lines=new List<string>();
                while(command>0&&lines.Count<4&&questions.TryGetValue((key.File,match.Groups[1].Value+"/"+(--command)+"/parameters/0"),out var line))lines.Add(line);
                lines.Reverse();if(lines.Count>0)question=string.Join("\n",lines);
            }
            var group=Create(question,rows.OrderBy(r=>r.Index).Select(r=>r.Text));
            if(group is null)continue;
            group=group with{Previous=rows[0].Previous??[],Extended=key.Group.StartsWith("line:",StringComparison.Ordinal)||key.Group.Contains("/@parameters/0",StringComparison.Ordinal)};
            foreach(string option in group.Options)
                if(!found.TryAdd(option,group))
                {
                    var other=found[option];
                    // A source-only catalogue cannot identify one of several
                    // different questions. A live receipt may still disambiguate.
                    if(other.Question!=group.Question||!other.Options.SequenceEqual(group.Options,StringComparer.Ordinal))
                        found[option]=new("",[option]);
                    else if(extended&&!other.Previous.SequenceEqual(group.Previous,StringComparer.Ordinal))
                        found[option]=other with{Previous=[]};
                }
        }
        if(extended)
            foreach(var option in ordinary)
                if(found.TryGetValue(option,out var group)&&group.Previous.Length>0)found[option]=group with{Previous=[]};
        return found;
    }
}
