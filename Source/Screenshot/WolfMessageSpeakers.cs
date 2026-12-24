using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed partial class GameCharacterProfiles
{
    internal static void AddWolfMessageSpeakers(RpgTextCatalogResult catalog,IReadOnlyDictionary<string,string[]> aliases,Dictionary<string,GameCharacterBinding> bindings)
    {
        if(catalog.OriginsTruncated||aliases.Count==0)return;
        var names=aliases.Where(p=>p.Key.StartsWith("wolf:",StringComparison.Ordinal)).SelectMany(p=>p.Value.Select(v=>(Name:v,Id:p.Key)))
            .GroupBy(p=>p.Name,StringComparer.Ordinal).Where(g=>g.Select(p=>p.Id).Distinct().Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First().Id,StringComparer.Ordinal);
        foreach(var row in catalog.Origins)
        {
            if(bindings.Count>=50000)break;
            if(row.Kind!="wolf-display-command"||!row.Location.EndsWith(":101/text:0",StringComparison.Ordinal)||row.Text.Length>600||
                !row.Text.StartsWith('【')||bindings.ContainsKey(row.Text))continue;
            var marker=Regex.Match(row.Text,@"^【([^【】\r\n]{1,80})】[ \t]*\r?\n(?=[^\s])");
            if(!marker.Success||!names.TryGetValue(marker.Groups[1].Value,out string? id))continue;
            // A full speaker line in a message command and a unique native roster name are both required.
            bindings[row.Text]=new(id,marker.Groups[1].Value,GameCharacterBinding.Hash(id+"\0"+row.Text));
        }
    }
}
