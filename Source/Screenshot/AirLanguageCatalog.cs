using System.Text.Json;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;

namespace ScreenshotTranslationUiTester;

// Only plain external locale tables. Signed distributions remain read-only.
// SWFs, packages, descriptors and signatures are never modified.
internal static class AirLanguageCatalog
{
    internal const string Engine="Adobe AIR";
    private sealed record Input(string File,string Code,string Family,string Kind);
    private static readonly HashSet<string> InterfaceFields=new(
        ("text menut seasons timet cont cityt passportt staget tert mouset cloth hair acc color unit map map0up map1up "+
         "map2up map3up map4up map5up shop shopt ui rule tuto uistat itemtyp npcnam npcjob itnam itcom skillnam skillt "+
         "option mntalk notice").Split(' '),StringComparer.Ordinal);
    private static readonly HashSet<string> QuestFields=new(["qnam","qtext","qvtext","qtalk","qtalkend"],StringComparer.Ordinal);
    private static readonly Regex Number=new(@"\A[0-9]{1,6}\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static string Language(string stem) => stem.ToLowerInvariant() switch
    {
        "jp"=>"ja","kr"=>"ko","cn"=>"zh","tw"=>"zh-Hant",
        _=>CatalogLanguageBranches.RowLocale(stem)
    };

    private static JsonDocument Document(byte[] bytes)
    {
        int bom=bytes.AsSpan().StartsWith(new byte[]{239,187,191})?3:0;
        var doc=JsonDocument.Parse(bytes.AsMemory(bom),new(){MaxDepth=16});
        if(doc.RootElement.ValueKind==JsonValueKind.Object)return doc;
        doc.Dispose();
        throw new InvalidDataException();
    }
    private static bool Menus(JsonElement root) =>
        root.TryGetProperty("ui",out var ui)&&ui.ValueKind==JsonValueKind.Array&&
        root.TryGetProperty("menut",out var menu)&&menu.ValueKind==JsonValueKind.Array&&
        root.TryGetProperty("text",out var text)&&text.ValueKind==JsonValueKind.Array;

    private static string[] Locales(string root)
    {
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result=new List<string>();
        foreach(string file in Find(root,"*.json").Order(StringComparer.OrdinalIgnoreCase).Take(48))
        {
            string lang=Path.GetFileNameWithoutExtension(file);
            if(lang.Length is <2 or >12||Language(lang) is not
                ("en" or "ja" or "ko" or "zh" or "zh-Hant" or "ru" or "fr" or "de" or "es" or "it" or "pt" or "pl"))continue;
            if(!keys.Add(Language(lang)))return [];
            result.Add(lang);
        }
        return result.ToArray();
    }

    internal static bool Detect(string exe)
    {
        string root=Path.GetDirectoryName(exe)!;
        string localization=Path.Combine(root,"Localization");
        string swf=Path.ChangeExtension(exe,".swf");
        if(!Folder(localization)||!Folder(Path.Combine(root,"META-INF"))||
           !Folder(Path.Combine(root,"META-INF","AIR"))||!Regular(Path.Combine(root,"META-INF","AIR","application.xml"))||
           !(Magic(swf,"FWS"u8)||Magic(swf,"CWS"u8)||Magic(swf,"ZWS"u8))||
           !Magic(Path.Combine(root,"mimetype"),"application/vnd.adobe.air-application-installer-package+zip"u8))
           return false;
        var names=Locales(localization);
        if(names.Length<2)return false;
        foreach(var stem in names.Take(2))
        {
            using var stream=File.OpenRead(Path.Combine(localization,stem+".json"));
            if(stream.Length>512*1024)return false;
            using var doc=Document(Bytes(stream,stream.Length));
            if(!Menus(doc.RootElement))return false;
        }
        return true;
    }

    private static IEnumerable<Input> Inputs(string root)
    {
        string chats=Path.Combine(root,"dialogue"),quests=Path.Combine(root,"quest");
        foreach(string stem in Locales(root))
        {
            string code=Language(stem);
            yield return new(Path.Combine(root,stem+".json"),code,"ui","air-menu");
            string q=Path.Combine(quests,stem+".json");
            if(Folder(quests)&&Regular(q))yield return new(q,code,"quest","air-quest");
            if(!Folder(chats))continue;
            foreach(string f in Find(Path.Combine(chats,stem),"*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                string id=Path.GetFileNameWithoutExtension(f);
                if(Number.IsMatch(id))yield return new(f,code,"dialogue/"+id,"air-dialogue");
            }
        }
    }

    private static List<Line> Extract(Input input,JsonElement root,CancellationToken token,Action<JsonElement,int>? accept=null)
    {
        int index=0,visited=0;
        var found=new List<Line>();
        void Values(JsonElement e,int depth)
        {
            token.ThrowIfCancellationRequested();
            if(++visited>120000)throw new InvalidDataException();
            if(depth>0&&e.ValueKind==JsonValueKind.Array)
            {
                foreach(var item in e.EnumerateArray())Values(item,depth-1);
                return;
            }
            if(e.ValueKind!=JsonValueKind.String)return;
            string value=e.GetString()!.Trim();index++;
            if(value.Length is <1 or >4096||value.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t'))||
                value.StartsWith('=')||TranslationLanguagePolicy.IsLanguageChoice(value)||
                GameResourcePath.IsProgram(value)||GameResourcePath.IsColorLiteral(value))return;
            found.Add(new(index,value,input.Kind));
            accept?.Invoke(e,index);
        }
        static IEnumerable<JsonProperty> Fields(JsonElement obj)
        {
            if(obj.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var field in obj.EnumerateObject())
            {
                if(!seen.Add(field.Name))throw new InvalidDataException();
                yield return field;
            }
        }
        if(input.Kind=="air-menu")
        {
            if(!Menus(root))throw new InvalidDataException();
            foreach(var field in Fields(root))
                if(InterfaceFields.Contains(field.Name)&&field.Value.ValueKind==JsonValueKind.Array)Values(field.Value,2);
        }
        else if(input.Kind=="air-quest")
        {
            if(!root.TryGetProperty("qt",out var quests)||quests.ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
            foreach(var quest in quests.EnumerateArray())
            {
                if(quest.ValueKind!=JsonValueKind.Object||!quest.TryGetProperty("qnum",out var id)||id.ValueKind!=JsonValueKind.Number||!id.TryGetInt32(out _))continue;
                foreach(var field in Fields(quest))if(QuestFields.Contains(field.Name))Values(field.Value,2);
            }
        }
        else
        {
            if(!root.TryGetProperty("first",out var first)||first.ValueKind!=JsonValueKind.Array||
               !root.TryGetProperty("talk",out var talk)||talk.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
            foreach(var field in Fields(root))
            {
                if(field.Name is "talk" or "gift")
                {
                    foreach(var group in Fields(field.Value))
                        if(group.Value.ValueKind==JsonValueKind.Array)Values(group.Value,2);
                }
                else if(field.Name is "first" or "meet" or "byep" or "byed" or "timeover" or "hi" or "bye" or
                    "cloth" or "sleepup" or "idle" or "kiss" or "kissin" or "kissend" or "hypoin" or "hypoon" or
                    "hypoout" or "sexidle" or "sexslow" or "sexcum" or "sexend")
                    Values(field.Value,2);
            }
        }
        return found;
    }
    internal static void Read(GameInfo game,ScenarioCatalog scan)
    {
        if(!Detect(game.ExePath))throw new InvalidDataException();
        var prior=ScenarioFilePatch.Originals(game);
        var dir=Path.Combine(Path.GetDirectoryName(game.ExePath)!,"Localization");
        foreach(var input in Inputs(dir))
        {
            scan.Try(input.File,()=>
            {
                if(!Regular(input.File))throw new InvalidDataException();
                using var stream=File.OpenRead(prior.GetValueOrDefault(input.File,input.File));
                scan.Reserve(stream.Length);
                byte[] bytes=Bytes(stream,stream.Length);
                using var doc=Document(bytes);
                var entries=Extract(input,doc.RootElement,scan.Token);
                scan.Add(input.File,"",bytes,"utf-8",entries,input.Code,input.Family);
                GameNativeLocalization.Observe(game.ExePath,GameNativeLocalization.Locale(input.Code),input.File);
            });
        }
    }

    internal static bool Unsigned(string exe)
    {
        string meta=Path.Combine(Path.GetDirectoryName(exe)!,"META-INF");
        try
        {
            // Only an application descriptor is expected. Unknown metadata,
            // including signatures, makes this a read-only distribution.
            return Folder(meta)&&Folder(Path.Combine(meta,"AIR"))&&
                Directory.EnumerateFileSystemEntries(meta).Select(Path.GetFileName).SequenceEqual(["AIR"],StringComparer.OrdinalIgnoreCase)&&
                Directory.EnumerateFileSystemEntries(Path.Combine(meta,"AIR")).Select(Path.GetFileName)
                    .SequenceEqual(["application.xml"],StringComparer.OrdinalIgnoreCase);
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }

    internal static bool Matches(GameInfo game)
    {
        try{return Unsigned(game.ExePath)&&Detect(game.ExePath);}
        catch(Exception e)when(Recoverable(e)){return false;}
    }

    internal static void Prepare(GameInfo game,string source,IReadOnlyDictionary<string,string> saved,ScenarioFilePatch plan,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(source)||!Matches(game))throw new InvalidDataException();
        string dir=Path.Combine(Path.GetDirectoryName(game.ExePath)!,"Localization");
        int files=0;
        long size=0;
        foreach(var input in Inputs(dir).Where(i=>i.Code==source))
        {
            token.ThrowIfCancellationRequested();
            if(++files>4096||!Regular(input.File))throw new InvalidDataException();
            using var stream=File.OpenRead(input.File);
            if((size+=stream.Length)>64L*1024*1024)throw new InvalidDataException();
            byte[] raw=Bytes(stream,stream.Length);
            using var doc=Document(raw);
            var edits=new List<(JsonElement,string)>();
            var written=new Dictionary<int,string>();
            var entries=Extract(input,doc.RootElement,token,(node,index)=>
            {
                string original=node.GetString()!,key=original.Trim();
                if(!ExternalLocaleCatalog.Eligible(key)||!RpgTextCatalog.IsText(key)||!saved.TryGetValue(key,out var value)||
                   !ExternalLocaleCatalog.Eligible(value)||!value.Any(char.IsLetter)||value.StartsWith('=')||
                   TranslationLanguagePolicy.IsLanguageChoice(value)||value==key)return;
                int start=original.Length-original.TrimStart().Length;
                edits.Add((node,original[..start]+value+original[(start+key.Length)..]));
                written.Add(index,value);
            });
            if(edits.Count==0)continue;
            byte[] modified=SelectedJsonText.Replace(raw,doc.RootElement,edits,token);
            if(input.Kind=="air-menu"&&modified.Length>512*1024)throw new InvalidDataException();
            using var check=Document(modified);
            var after=Extract(input,check.RootElement,token);
            if(!entries.Select(r=>r with {Text=written.GetValueOrDefault(r.Position,r.Text)}).SequenceEqual(after))
                throw new InvalidDataException();
            plan.Add(input.File,raw,modified);
        }
    }
}
