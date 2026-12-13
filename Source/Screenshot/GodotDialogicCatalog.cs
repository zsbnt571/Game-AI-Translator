using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed class GodotDialogicCatalog
{
    private readonly Dictionary<string,GameCharacterBinding?> characters=new(StringComparer.Ordinal);
    private readonly Dictionary<string,GameCharacterBinding?> spoken=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> roster=new(StringComparer.Ordinal);
    private static readonly Regex NameLine=new("""(?m)^\s*&?"display_name"\s*:\s*("(?:\\.|[^"\\])*")""");
    private static readonly Regex Speaker=new("""^(?:"(?<name>[^"]+)"|(?<name>[\w.{}-]+))\s*(?:\([^()\r\n]*\))?\s*:\s*(?<text>.*)$""",RegexOptions.Singleline);
    private static readonly Regex Command=new(@"^(?:(?:join|update|leave|jump|label|return|do|set|if|elif|else)(?:\s|:|$)|<<END BRANCH>>|#)");
    private static readonly Regex EventLine=new(@"^\[[a-z_]+(?:\s+[a-z_]\w*\s*=[^\]]*)?\]$");
    private static readonly Regex TranslationId=new(@"\s+#id:[^\s]+\s*$");
    private static readonly Regex ChoiceEnd=new(@"(?<!\\)\||\s+\[if(?:\s|=)");
    internal void Read(string text,string path,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken ct)
    {
        if(path.EndsWith(".dch",StringComparison.OrdinalIgnoreCase)){
            var m=NameLine.Match(text);
            if(!m.Success)return;
            string label=JsonSerializer.Deserialize<string>(m.Groups[1].Value)??"";
            string key=Path.GetFileNameWithoutExtension(path);
            string id="dialogic:"+GameCharacterBinding.Hash("res://"+path).ToLowerInvariant();
            bool literal=label.Length<=200 && !label.Contains('{') && GodotDisplayData.NamedValue("display_name",label);
            var binding=literal?new GameCharacterBinding(id,label,"",CatalogOnly:true):null;
            characters[key]=characters.ContainsKey(key)?null:binding;
            if(literal){roster[id]=label;catalog.Add(label,file,"display_name",hash,"dialogic-name");}
            return;
        }
        using var reader=new StringReader(text);int line=0;
        while(reader.ReadLine() is {} raw){
            ct.ThrowIfCancellationRequested();int at=++line;
            string s=raw.Trim();if(s.Length==0||Command.IsMatch(s)||EventLine.IsMatch(s))continue;
            bool overflow=false;
            while(s.EndsWith('\\') && !s.EndsWith(@"\\",StringComparison.Ordinal) && reader.ReadLine() is {} next){
                line++; if(s.Length+next.Length>6000){overflow=true;break;}
                s=s[..^1]+"\n"+next.Trim();
            }
            if(overflow)continue;
            s=TranslationId.Replace(s,"");
            bool choice=s.StartsWith("- ",StringComparison.Ordinal);
            GameCharacterBinding? actor=null;
            if(choice)s=ChoiceEnd.Split(s[2..],2)[0].Replace(@"\|","|").TrimEnd();
            else {
                var m=Speaker.Match(s);
                if(m.Success){characters.TryGetValue(m.Groups["name"].Value,out actor);s=m.Groups["text"].Value;}
            }
            s=s.Replace(@"\:",":").TrimStart('\\').Trim();
            if(!Visible(s))continue;
            catalog.Add(s,file,$"line:{at}",hash,choice?"dialogic-choice":"dialogic-text");
            if(!choice){
                if(spoken.TryGetValue(s,out var already)&&already?.CharacterId!=actor?.CharacterId)actor=null;
                spoken[s]=actor;
            }
        }
    }
    private static bool Visible(string s)=>s.Length<=6000 && s.Any(char.IsLetter) && !Regex.IsMatch(s,@"^<[^<>]+>$") && !GameResourcePath.IsFile(s) &&
        !GameResourcePath.IsProgram(s) && !GameResourcePath.IsColorLiteral(s) && !s.StartsWith("res://",StringComparison.Ordinal);
    internal bool ReadLegacy(byte[] data,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken ct)
    {
        using var json=JsonDocument.Parse(data.AsMemory(data.AsSpan().StartsWith(new byte[]{239,187,191})?3:0));
        var root=json.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("events",out var events)||events.ValueKind!=JsonValueKind.Array)return false;
        bool found=false;
        int at=0;
        foreach(var e in events.EnumerateArray()){
            ct.ThrowIfCancellationRequested();at++;
            if(e.ValueKind!=JsonValueKind.Object||!e.TryGetProperty("event_id",out var code)||code.ValueKind!=JsonValueKind.String)continue;
            string? id=code.GetString();
            if(id?.StartsWith("dialogic_",StringComparison.Ordinal)!=true)continue;
            found=true;
            string key=id switch{"dialogic_001"=>"text","dialogic_011"=>"choice","dialogic_010"=>"question",_=>""};
            if(key.Length>0 && e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String && v.GetString() is {} s && Visible(s))
                catalog.Add(s,file,$"events/{at-1}/{key}",hash,"dialogic1-"+key);
        }
        return found;
    }
    internal RpgTextCatalogResult WithCharacters(RpgTextCatalogResult result)=>result with{
        CharacterRoster=roster,CharacterBindings=spoken.Where(p=>p.Value!=null).ToDictionary(p=>p.Key,p=>p.Value! with{
            Scope=GameCharacterBinding.Hash(p.Value!.CharacterId+"\0"+p.Key)})};
}
