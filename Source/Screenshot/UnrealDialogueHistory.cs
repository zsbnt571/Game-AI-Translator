using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A game-local label identifies a roster entry, not a permanent native actor.
// Historical lines are available for explicit review only. They never enter
// TryResolve, the ordinary source cache, or a later frame's speaker detection.
internal sealed partial class GameCharacterProfiles
{
    private readonly Dictionary<string,GameCharacterBinding> unrealActors=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> unrealLines=new(StringComparer.Ordinal);
    private bool unrealReadOnly;
    private string UnrealFile=>path+".umg-dialogue.json";
    internal static string UnrealId(string name)=>"unreal:"+GameCharacterBinding.Hash("umg-dialogue\0"+name);
    internal static bool UnrealLabel(string name,string source)=>name.Length is >0 and <=40&&name==name.Trim()
        &&name.Any(char.IsLetter)&&!name.Any(char.IsControl)&&!name.Any(c=>"<>{}[]\r\n".Contains(c))
        &&source.Length is >0 and <=600&&source!=name&&!source.Contains('\0')&&!string.IsNullOrWhiteSpace(source);

    private void LoadUnreal()
    {
        try
        {
            if(!File.Exists(UnrealFile))return;
            AppDataPaths.RejectReparsePoints(UnrealFile);
            if(new FileInfo(UnrealFile).Length>8*1024*1024)throw new InvalidDataException();
            var data=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(UnrealFile));
            if(data is null||data.Count>10000||data.Any(p=>p.Value is null||p.Value!=""&&!UnrealLabel(p.Value,p.Key)))throw new InvalidDataException();
            foreach(var (source,name) in data)
            {
                unrealLines.Add(source,name);
                if(name.Length==0)continue;
                string id=UnrealId(name);
                unrealActors[id]=new(id,name,GameCharacterBinding.Hash(GameCharacterRuntimeLane.Contract+"\0"+id));
            }
        }
        catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {unrealReadOnly=true;AppLog.Write("translation","Unreal dialogue history preserved.",e);}
    }
    internal void RememberUnreal(IEnumerable<(string Source,GameCharacterBinding Binding)> rows)
    {
        bool changed=false;
        lock(gate)
        {
            foreach(var (source,binding) in rows)
            {
                string name=binding.DisplayName;
                if(!UnrealLabel(name,source)||binding.CharacterId!=UnrealId(name))continue;
                if(unrealLines.TryGetValue(source,out var old))
                {
                    if(old.Length==0||old==name)continue;
                    name=""; // conflicting speakers can never authorize bulk retranslation
                }
                else if(unrealLines.Count>=10000)continue;
                unrealLines[source]=name;unrealActors[binding.CharacterId]=binding;changed=true;
            }
            if(!changed)return;
            version++;
            if(!unrealReadOnly)try
            {
                AppDataPaths.RejectReparsePoints(UnrealFile);
                TranslationStorage.WriteJson(UnrealFile,unrealLines,8*1024*1024);
            }
            catch(Exception e)when(DesktopActionErrors.Recoverable(e))
            {unrealReadOnly=true;AppLog.Write("translation","Unreal dialogue history unavailable.",e);}
        }
        Notify();
    }
    internal Dictionary<string,string> UnrealLines()
    {
        lock(gate)return unrealLines.Where(p=>p.Value.Length>0).ToDictionary(p=>p.Key,p=>UnrealId(p.Value),StringComparer.Ordinal);
    }
    internal bool VerifiedUnreal(string source,string id)
    {
        lock(gate)return unrealLines.GetValueOrDefault(source) is {Length:>0} name&&UnrealId(name)==id;
    }
    internal GameDialogueContext? UnrealReview(string source,string id,ApiSettings settings)
    {
        lock(gate)
        {
            Load();
            if(!VerifiedUnreal(source,id)||!unrealActors.TryGetValue(id,out var actor))return null;
            var saved=SelectionFor(id,actor.DisplayName);
            var selection=saved?.Selection??CharacterGenderSelection.Auto;
            string gender=Effective(selection,actor.AutomaticGender);
            long revision=saved?.Revision??0;
            string identity=GameCharacterBinding.Hash(JsonSerializer.Serialize(new{actor.CharacterId,actor.Scope,selection,effective=gender,revision}));
            return GameCharacterAgreement.ForSpeaker(new(id,actor.DisplayName,actor.Scope,selection,actor.AutomaticGender,gender,revision,identity),settings);
        }
    }
}
