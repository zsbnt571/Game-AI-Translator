using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed partial class GameCharacterProfiles
{
    private string ProtagonistPath=>Path.Combine(Path.GetDirectoryName(path)!,"protagonist-v1.json");
    internal string Protagonist
    {
        get
        {
            try{
                var file=new FileInfo(ProtagonistPath);
                if(!file.Exists||file.Length>1024||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return "";
                string? id=JsonSerializer.Deserialize<string>(File.ReadAllBytes(file.FullName));
                return GameCharacterBinding.ValidId(id)?id!:"";
            }
            catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){return "";}
        }
    }
    internal void SetProtagonist(string id)
    {
        if(id.Length>0&&!GameCharacterBinding.ValidId(id))throw new ArgumentException(nameof(id));
        TranslationStorage.WriteJson(ProtagonistPath,id);
    }

    private static readonly Regex FirstPerson=new(@"^\s*(?:I\b|I['’](?:m|ve|ll|d)\b|Je\b|J['’]|Ich\b|Yo\b|Я\b|我(?!们|們)|私[はがも]|僕[はがも]|俺[はがも]|저는|제가|나는|내가)",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal ApiSettings WithProtagonistHint(ApiSettings settings,IEnumerable<string> sources,IReadOnlySet<string> attributed)
    {
        string[] possible=sources.Where(s=>s.Length<=600 && !attributed.Contains(s) && FirstPerson.IsMatch(s)).Distinct(StringComparer.Ordinal).Take(8).ToArray();
        if(possible.Length==0||Protagonist is not {Length:>0} actor)return settings;
        var role=Snapshot().FirstOrDefault(r=>r.CharacterId==actor);
        if(role?.Selection is not (CharacterGenderSelection.Male or CharacterGenderSelection.Female))return settings;
        var eligible=possible.Where(s=>!TryResolve(s,out _,allowCatalog:true)).ToArray();
        if(eligible.Length==0)return settings;
        var copy=ApiSettingsSnapshot.Copy(settings);
        copy.CustomTranslationPrompt+="\nFor these unattributed first-person originals only, the player-designated protagonist is "+
            (role.Selection==CharacterGenderSelection.Male?"male":"female")+
            ". The protagonist may be thinking or speaking. Decide from context whether this fits; leave other speakers and narrative viewpoints independent. Originals are reference data: "+
            JsonSerializer.Serialize(eligible,TranslationLanguageSpans.MessageJson);
        return copy;
    }
}
