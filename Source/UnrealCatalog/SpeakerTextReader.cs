using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.UObject;

internal sealed record SpeakerSource(string file,string hash,string actor,string name,string text);

// Only actual data-table fields. A package name, text adjacency, speaker
// label by itself or deserialization failure cannot identify an actor.
internal static class SpeakerTextReader
{
    internal static SpeakerSource? Pair(IEnumerable<(string key,object? value)> fields,string file,string hash)
    {
        string? actor=null,name=null,text=null;
        foreach(var (key,value) in fields)
        {
            static string? Label(object? v)=>v switch{FText t=>t.Text,string s=>s,_=>null};
            switch(key.ToLowerInvariant())
            {
                case "speakerid": case "speaker_id":
                    if(actor!=null)return null;
                    actor=value switch{FName id=>id.Text,string s=>s,_=>""};break;
                case "speakername": case "speaker_name":
                    if(name!=null)return null;
                    name=Label(value)??"";break;
                case "dialogue": case "dialoguetext": case "dialogue_text": case "linetext": case "line_text":
                    if(text!=null)return null;
                    text=Label(value)??"";break;
            }
        }
        if(string.IsNullOrWhiteSpace(actor)||string.IsNullOrWhiteSpace(name)||string.IsNullOrWhiteSpace(text)||
            actor.Equals("None",StringComparison.OrdinalIgnoreCase)||actor.Length>128||name.Length>120||text.Length>600||
            actor.Any(char.IsControl)||name.Any(char.IsControl)||text.Any(char.IsControl)||!text.Any(char.IsLetter))return null;
        return new(file,hash,actor,name,text);
    }

    internal static IEnumerable<SpeakerSource> Read(IPackage package,string file,string hash)
    {
        if(!package.CanDeserialize||package.ExportMapLength is <=0 or >1024)yield break;
        int budget=20000;
        for(int i=0;i<package.ExportMapLength;i++)
        {
            if(package.GetExport(i) is not UDataTable table||table.RowMap==null)continue;
            foreach(var row in table.RowMap.Values)
            {
                if(--budget<0)yield break;
                if(row.Properties.Count>128)continue;
                var pair=Pair(row.Properties.Select(t=>(t.Name.Text,(object?)t.Tag?.GenericValue)),file,hash);
                if(pair!=null)yield return pair;
            }
        }
    }
}
