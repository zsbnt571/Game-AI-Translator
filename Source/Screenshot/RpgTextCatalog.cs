using System.Text.Json;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal sealed record RpgTextCatalogResult(string[] Texts,int Files,string[] Unreadable)
{
    // Explicit evidence that the bounded scan exhausted its intended inputs.
    // An empty result or a completed Task alone must never enable screen capture.
    internal bool ReadCompleted {get;init;}
    internal string[] AvailableLanguages {get;init;}=[];
    internal string SelectedLanguage {get;init;}="";
    internal string ConfiguredSourceLocale {get;init;}="";
    // Conservative opt-in for a flat script-literal catalogue. Unlike
    // SelectedLanguage, this never claims an active locale from the game.
    internal string ScriptSourceLanguage {get;init;}="";
    internal int SkippedByLanguage {get;init;}
    // Null retains older catalogue contracts; a supplied set limits the locale
    // trust to those exact sources, leaving untagged resources subject to detection.
    internal IReadOnlySet<string>? TrustedSourceTexts {get;init;}
    // Engine display fields with no alternative-locale provenance can be
    // pretranslated without a locale-reporting bridge. This does not authorize
    // an inactive language pack or prove that every row will be displayed.
    internal IReadOnlySet<string>? UnlocalizedSourceTexts {get;init;}
    // Single characters proven to be whole utterances, never inferred from UI keys.
    internal IReadOnlySet<string>? StandaloneDialogue {get;init;}
    internal IReadOnlySet<string>? PrioritySourceTexts {get;init;}
    // Explicit parallel resource branches. These are not language guesses from
    // the text, and must not authorize translating an inactive alternative.
    internal IReadOnlyList<CatalogLanguageBranch> LanguageBranches {get;init;}=[];
    internal NativeTableEntry[] NativeTableEntries {get;init;}=[];
    internal string SoleCatalogLocale {get;init;}="";
    // A documented first-run plugin column can be prepared offline. It is
    // neither a user choice nor evidence of the language visible at runtime.
    internal string DefaultTableLocale {get;init;}="";
    // Optional static extraction provenance. This never grants runtime writeback
    // or full-buffer authority on its own; older adapters may leave it empty.
    internal IReadOnlyList<EmbeddedCatalogSource> Sources {get;init;}=[];
    internal IReadOnlyList<CatalogTextOrigin> Origins {get;init;}=[];
    internal bool OriginsTruncated {get;init;}
    // Recognized resource text can be deliberately excluded from bulk work.
    // Keep Texts and Origins intact: a skipped sample is not an unread source.
    internal IReadOnlySet<string>? SkippedSourceTexts {get;init;}
    internal CatalogReadReport? Report {get;init;}
    // Verified optional speaker evidence. It never replaces the source-only
    // catalogue, and consumers must gate it by target language and cache policy.
    internal IReadOnlyDictionary<string,GameDialogueContext> DialogueContexts {get;init;}=new Dictionary<string,GameDialogueContext>();
    internal IReadOnlyDictionary<string,GameCharacterBinding> CharacterBindings {get;init;}=new Dictionary<string,GameCharacterBinding>();
    internal IReadOnlyDictionary<string,string>? FixedActorNames {get;init;}
    internal IReadOnlyDictionary<string,string> CharacterRoster {get;init;}=new Dictionary<string,string>();
}
internal static class RpgTextCatalog
{
    internal sealed record Limits(int Texts=100000,int Files=10000,int JsonBytes=32*1024*1024,int PluginBytes=8*1024*1024,int Milliseconds=30000,int Nodes=4000000);
    private sealed class ScanLimit : Exception {}
    private static readonly HashSet<string> Fields=new(StringComparer.OrdinalIgnoreCase){"name","nickname","profile","description","displayName","message1","message2","message3","message4","gameTitle","currencyUnit","terms","messages","basic","params","commands","elements","skillTypes","weaponTypes","armorTypes","equipTypes","caption","label","subtitle","dialogue","dialog","prompt","choices","helpText","bodyText"};
    internal static string? PluginDisplayArgument(string command)
    {
        if(command.Length is <6 or >6400)return null;
        if(command.StartsWith("D_TEXT ",StringComparison.OrdinalIgnoreCase))
        {
            int size=command.LastIndexOf(' ');
            if(size<=7||!int.TryParse(command.AsSpan(size+1),out int points)||points is <0 or >512)return null;
            return command[7..size];
        }
        // TMNamePop's second argument is followed by optional offset/color
        // values. Do not interpret those as visible strings.
        var words=command.Split(' ',5,StringSplitOptions.RemoveEmptyEntries);
        if(words.Length>=3 && words[0]=="namePop" && int.TryParse(words[1],out _))
            return words[2];
        if(words.Length==4&&words[0]=="スクロールバーテキスト"&&int.TryParse(words[1],out _)&&
           words[2] is "lt" or "lb" or "rt" or "rb" or "r" or "l" or "c")return words[3];
        if(command.StartsWith("ShowInfo ",StringComparison.OrdinalIgnoreCase)&&command.Contains('\\'))return command[9..];
        if(command.StartsWith("addLog ",StringComparison.OrdinalIgnoreCase)&&command.Contains('\\'))return command[7..];
        return null;
    }

    internal static bool IsText(string value)=>value.Length is >=2 and <=6000&&Regex.IsMatch(value,@"\p{L}")&&!Regex.IsMatch(value,@"^(?:[a-z]+://|[\w.-]+\.(?:png|jpg|ogg|m4a|js|json)$)",RegexOptions.IgnoreCase);
    private static string Locale(string key)
    {
        string value=key.Trim().ToLowerInvariant().Replace('-','_');
        value=value switch {"english" or "eng"=>"en","japanese" or "jp" or "jpn"=>"ja","chinese" or "simplifiedchinese" or "simplified_chinese" or "schinese"=>"zh","korean" or "kr" or "kor"=>"ko",_=>value};
        if(!Regex.IsMatch(value,@"^[a-z]{2}(?:_(?:latn|cyrl|arab|hans|hant|jpan|kore|deva|hebr|thai|grek))?(?:_(?:[a-z]{2}|[0-9]{3}))?$"))return "";
        value=value.Split('_')[0];
        return value is "en" or "ja" or "zh" or "ko" or "fr" or "de" or "es" or "pt" or "ru" or "it" or "pl" or "tr" or "uk" or "vi" or "th" or "id" or "ar" or "he" or "el" or "hi" or "nl" or "sv" or "fi" or "da" or "no" or "cs" or "hu"?value:"";
    }
    internal static RpgTextCatalogResult Read(string exe,CancellationToken token)=>Read(exe,token,SourceLanguageMode.Auto);
    internal static RpgTextCatalogResult Read(string exe,CancellationToken token,SourceLanguageMode mode,Limits? limits=null,string preferredLanguage="")
        =>ReadCore(exe,token,mode,limits,null,"",preferredLanguage);
    internal static RpgTextCatalogResult ReadPackaged(string exe,WebGame package,CancellationToken token,SourceLanguageMode mode,string preferredLanguage="")
    {using var archive=new WebGameArchive(package.Archive);return ReadCore(exe,token,mode,null,archive,package.Prefix,preferredLanguage);}
    private static RpgTextCatalogResult ReadCore(string exe,CancellationToken token,SourceLanguageMode mode,Limits? limits,WebGameArchive? archive,string prefix,string preferredLanguage="")
    {
        if(mode==SourceLanguageMode.Mixed)mode=SourceLanguageMode.Auto; // A combination does not select every language pack.
        limits??=new();var watch=System.Diagnostics.Stopwatch.StartNew();token.ThrowIfCancellationRequested();
        var texts=new HashSet<string>(StringComparer.Ordinal);var excluded=new HashSet<string>(StringComparer.Ordinal);var trusted=new HashSet<string>(StringComparer.Ordinal);var unlocalized=new HashSet<string>(StringComparer.Ordinal);var selectedLanguages=new HashSet<string>(StringComparer.Ordinal);var issues=new HashSet<CatalogReadIssue>();int files=0,nodes=0;string current="游戏目录";bool trustedSource=false,unlocalizedSource=false;
        UnityScanCheckpoint182? checkpoint=null;
        void Issue(CatalogIssueKind kind,string reason){checkpoint?.Record(new("issue",[current,reason,kind.ToString()]));if(issues.Count<256)issues.Add(new(kind,current,reason));}
        var availableLanguages=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileLanguages=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Available(string language)
        {
            availableLanguages.Add(language);
            if(fileLanguages.Add(language))checkpoint?.Record(new("rpg-available-language",[language]));
        }
        void SelectLanguage(string language){checkpoint?.Record(new("rpg-language",[language]));selectedLanguages.Add(language);}
        if(archive?.UnreadableEntries>0)Issue(CatalogIssueKind.Unsupported,"资源包中部分索引超出文件范围，已跳过这些条目");
        void Check(bool countNode=true)
        {
            token.ThrowIfCancellationRequested();
            if(countNode&&++nodes>limits.Nodes||watch.ElapsedMilliseconds>limits.Milliseconds){Issue(CatalogIssueKind.Limited,"达到本次遍历数量或时间上限，剩余来源未读取");throw new ScanLimit();}
        }
        var pluginUi=new HashSet<string>(StringComparer.Ordinal);
        void AddUi(string value)
        {
            if(!IsText(value)||GameResourcePath.IsFile(value)||GameResourcePath.IsProgram(value))return;
            Add(value);
            if(texts.Contains(value) && RpgPluginLiterals.PriorityLabel(value) &&
                !Regex.IsMatch(value,@"^(?:\\[A-Za-z]+\[\d+\]|\s)+$") &&
                pluginUi.Add(value))checkpoint?.Record(new("rpg-ui",[value]));
        }
        void Add(string? value)
        {
            if(value is null||!IsText(value))return;
            checkpoint?.Record(new("rpg-add",[value,unlocalizedSource?"1":"0"],trustedSource));
            if(trustedSource)trusted.Add(value);
            if(unlocalizedSource&&!trustedSource)unlocalized.Add(value);
            if(texts.Contains(value))return;
            if(texts.Count>=limits.Texts){Issue(CatalogIssueKind.Limited,"达到本次文本条数上限，已提取文字保留");throw new ScanLimit();}
            texts.Add(value);
        }
        var origins=new CatalogOrigins();var dialogue=new StaticDialogueContexts();bool mz=false;
        IReadOnlyDictionary<string,string> characterRoster=new Dictionary<string,string>();
        var mutableActors=new HashSet<string>(StringComparer.Ordinal);
        var fileMutations=new HashSet<(string File,string Actor)>();
        void Mutable(string actor)
        {
            mutableActors.Add(actor);
            if(fileMutations.Add((current,actor)))checkpoint?.Record(new("rpg-actor-mutable",[actor]));
        }
        var scriptText=new RpgScriptCatalog(()=>Check(false),()=>{Issue(CatalogIssueKind.Limited,"脚本文字关系达到本次读取上限，动态文字由实时接入继续补充");throw new ScanLimit();});
        RpgLocalizedText localization=new();
        var verifiedMaps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool HasErrors()=>issues.Any(i=>i.Kind!=CatalogIssueKind.Skipped);
        RpgTextCatalogResult Finish()=>localization.Apply(new(texts.ToArray(),files,issues.Where(i=>i.Kind!=CatalogIssueKind.Skipped).Select(i=>i.Source+"："+i.Reason).ToArray()){
            AvailableLanguages=[..availableLanguages.Order(StringComparer.OrdinalIgnoreCase)],
            SelectedLanguage=preferredLanguage.Length>0?preferredLanguage:selectedLanguages.Count==1?selectedLanguages.Single():"",
            TrustedSourceTexts=trusted,UnlocalizedSourceTexts=unlocalized,PrioritySourceTexts=pluginUi,SkippedByLanguage=excluded.Except(texts).Count(),
            Origins=origins.Items.Where(o=>texts.Contains(o.Text)).ToArray(),OriginsTruncated=origins.Truncated,Report=new(!HasErrors(),issues.ToArray()),
            DialogueContexts=dialogue.Finish(origins.Items,origins.Truncated||HasErrors(),texts),
            CharacterBindings=dialogue.FinishCharacters(origins.Items,origins.Truncated||HasErrors(),texts),CharacterRoster=characterRoster,
            FixedActorNames=HasErrors()||mutableActors.Contains("*")?null:characterRoster
                .Select(p=>(Id:p.Key.Split(':')[^1],p.Value)).Where(p=>!mutableActors.Contains(p.Id)).ToDictionary(p=>p.Id,p=>p.Value)},limits.Texts);
        RpgMakerInstallation? install;
        try{install=archive is null?RpgMakerDataAdapter.Detect(exe)??RpgMakerDataAdapter.ReadOnlyDatabase(exe):new("","",prefix,"packaged");}
        catch(Exception ex)when(ex is IOException or JsonException or UnauthorizedAccessException){Issue(CatalogIssueKind.Failed,"游戏入口资料未能读取");return Finish();}
        if(install is null){Issue(CatalogIssueKind.Unsupported,"未识别到可读取的 RPG Maker MV/MZ 数据结构");return Finish();}
        mz=archive is null?install.Engine=="MZ":archive.Contains(prefix+"js/rmmz_core.js");
        if(archive is null)
        {
            if(!File.Exists(Path.Combine(install.DataRoot,"data","System.json")))
                Issue(CatalogIssueKind.Incomplete,"仅预读可用的文本和插件，其他内容将在游戏中识别。");
            string dependencies=CatalogPersistence182.Stamp(new[]{"Actors.json","System.json","I18NTexts.json"}.Select(f=>Path.Combine(install.DataRoot,"data",f)).Where(File.Exists).Select(f=>{var info=new FileInfo(f);return new CatalogPersistence182.Input(f+"|"+CatalogPersistence182.TextDigest(f),info.Length,info.LastWriteTimeUtc.Ticks);}));
            checkpoint=new("rpg192.2|"+mode+"|"+preferredLanguage+"|"+mz+"|"+dependencies,()=>new(current,"","","",""),(at,e)=>
            {
                current=at.File;var a=e.Values;
                switch(e.Kind)
                {
                    case "rpg-map":verifiedMaps.Add(a[0]);break;
                    case "rpg-ui":pluginUi.Add(a[0]);break;
                    case "rpg-add":bool t=trustedSource,u=unlocalizedSource;trustedSource=e.Flag;unlocalizedSource=a[1]=="1";try{Add(a[0]);}finally{trustedSource=t;unlocalizedSource=u;}break;
                    case "rpg-language":SelectLanguage(a[0]);break;
                    case "rpg-available-language":Available(a[0]);break;
                    case "rpg-exclude":excluded.Add(a[0]);break;
                    case "rpg-origin":origins.Add(JsonSerializer.Deserialize<CatalogTextOrigin>(a[0])!);break;
                    case "rpg-actor-mutable":mutableActors.Add(a[0]);break;
                    case "rpg-roster":characterRoster=JsonSerializer.Deserialize<Dictionary<string,string>>(a[0])!;break;
                    case "rpg-variable":scriptText.Variable(int.Parse(a[0],System.Globalization.CultureInfo.InvariantCulture),a[1]);break;
                    case "rpg-display":scriptText.Display(a[0]);break;
                    case "rpg-script":scriptText.Script(a[0]);break;
                    case "dialogue-boundary":dialogue.Boundary();break;
                    case "dialogue-actor":dialogue.ActorName182(a[0],a[1]);break;
                    case "dialogue-line":dialogue.Line(a[0],a[1],a[2],a[3],e.Flag);break;
                    case "issue":Issue(Enum.Parse<CatalogIssueKind>(a[2]),a[1]);break;
                }
            });
            scriptText.Journal=checkpoint.Record;dialogue.Journal=checkpoint.Record;
            origins.ObserveAdd=o=>checkpoint.Record(new("rpg-origin",[JsonSerializer.Serialize(o)]));
        }
        void Exclude(JsonElement node,int depth=0)
        {
            Check();if(depth>32){Issue(CatalogIssueKind.Limited,"语言字段层级超过本次读取上限");return;}
            if(node.ValueKind==JsonValueKind.String){var value=node.GetString()!;if(IsText(value)){checkpoint?.Record(new("rpg-exclude",[value]));excluded.Add(value);}}
            else if(node.ValueKind==JsonValueKind.Array)foreach(var child in node.EnumerateArray())Exclude(child,depth+1);
            else if(node.ValueKind==JsonValueKind.Object)foreach(var field in node.EnumerateObject())Exclude(field.Value,depth+1);
        }
        bool LanguageValues(JsonElement node,Action<JsonElement> visit,Action<JsonElement>? sharedVisit=null)
        {
            if(node.ValueKind!=JsonValueKind.Object)return false;
            // Only an explicit multilingual object establishes locale identity.
            // Shared display fields retain their own non-pack provenance.
            var fields=node.EnumerateObject().ToArray();
            var entries=fields.Select(p=>(Language:Locale(p.Name),p.Value)).Where(p=>p.Language.Length>0&&p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Array or JsonValueKind.Object).ToArray();
            if(entries.Select(p=>p.Language).Distinct(StringComparer.Ordinal).Count()<2||!entries.Any(p=>p.Language is not ("id" or "no")))return false;
            foreach(var entry in entries)Available(entry.Language);
            string selected=preferredLanguage.Length>0?preferredLanguage:mode switch {SourceLanguageMode.Mixed=>"*",SourceLanguageMode.English=>"en",SourceLanguageMode.Japanese=>"ja",SourceLanguageMode.SimplifiedChinese=>"zh",SourceLanguageMode.Korean=>"ko",_=>entries.Any(p=>p.Language=="en")?"en":entries.Any(p=>p.Language=="ja")?"ja":entries.Select(p=>p.Language).OrderBy(p=>p,StringComparer.Ordinal).First()};
            foreach(var entry in entries)if(selected!="*"&&entry.Language!=selected)Exclude(entry.Value);
            foreach(var entry in entries.Where(p=>selected=="*"||p.Language==selected))
            {
                SelectLanguage(entry.Language);
                bool previous=trustedSource;trustedSource=true;
                try{visit(entry.Value);}finally{trustedSource=previous;}
            }
            // Metadata does not invalidate explicit locale branches. Shared
            // display fields keep their own provenance; speaker/key/context
            // metadata must not recursively reopen the excluded language rows.
            foreach(var field in fields.Where(p=>Locale(p.Name).Length==0&&(Fields.Contains(p.Name)||UnityTextResourceLanguageSelection.IsTextField(p.Name))))(sharedVisit??visit)(field.Value);
            return true; // An explicitly requested but absent locale never falls back.
        }
        void Strings(JsonElement node,int depth=0)
        {
            Check();if(depth>32){Issue(CatalogIssueKind.Limited,"文字字段层级超过本次读取上限");return;}
            if(LanguageValues(node,value=>Strings(value,depth+1)))return;
            if(node.ValueKind==JsonValueKind.String)Add(node.GetString());
            else if(node.ValueKind==JsonValueKind.Array)foreach(var child in node.EnumerateArray())Strings(child,depth+1);
            else if(node.ValueKind==JsonValueKind.Object)foreach(var field in node.EnumerateObject())Strings(field.Value,depth+1);
        }
        // D_TEXT renders a dynamic picture from its text argument. Keep formatting
        // and variable escapes in the game, never expose the command or its font size.
        void PictureCommand(string command)
        {
            if(PluginDisplayArgument(command) is not {} argument)return;
            foreach(string part in Regex.Split(argument,@"\\(?:[A-Za-z]+(?:\[[^\]\r\n]{0,120}\])?|[{}.!|><^$\\])|[\r\n]+",RegexOptions.CultureInvariant))
            {
                string label=part.Trim();
                if(label.Length is 0 or >6000||label.Contains('\\')||label.Contains('/')||label.Contains("://")||
                    GameResourcePath.IsProgram(label)||GameResourcePath.IsColorLiteral(label))continue;
                Add(label);
            }
        }
        void Walk(JsonElement node,int depth=0)
        {
            // Tile coordinates and other primitive metadata carry no candidate
            // text. Keep time/cancellation checks, but do not let millions of
            // numeric cells consume the structured text-node allowance.
            Check(node.ValueKind is JsonValueKind.Array or JsonValueKind.Object);if(depth>48){Issue(CatalogIssueKind.Limited,"事件字段层级超过本次读取上限");return;}
            if(node.ValueKind==JsonValueKind.Array)
            {
                var lines=new List<string>();var scriptLines=new List<string>();
                void Flush(){if(lines.Count>0){string message=string.Join("\n",lines);Add(message);scriptText.Display(message);lines.Clear();}}
                void FlushScript(){if(scriptLines.Count>0){scriptText.Script(string.Join("\n",scriptLines));scriptLines.Clear();}}
                foreach(var child in node.EnumerateArray())
                {
                    if(child.ValueKind==JsonValueKind.Object&&child.TryGetProperty("code",out var malformed)&&malformed.ValueKind!=JsonValueKind.Number)
                        Issue(CatalogIssueKind.Unsupported,"部分事件的指令编号不是数字，已跳过该指令");
                    if(child.ValueKind==JsonValueKind.Object&&child.TryGetProperty("code",out var code)&&code.ValueKind==JsonValueKind.Number&&code.TryGetInt32(out int id)&&child.TryGetProperty("parameters",out var args)&&args.ValueKind==JsonValueKind.Array)
                    {
                        if(id is 303 or 320)
                            Mutable(args.GetArrayLength()>0&&args[0].ValueKind==JsonValueKind.Number&&args[0].TryGetInt32(out int actor)&&actor>0?actor.ToString(System.Globalization.CultureInfo.InvariantCulture):"*");
                        // Scripts can change actors indirectly. A static database name then
                        // does not prove what a name control will display.
                        if(id is 355 or 655 or 356 or 357 or 45 || id==111&&args.GetArrayLength()>0&&args[0].ValueKind==JsonValueKind.Number&&args[0].TryGetInt32(out int condition)&&condition==12 || id==122&&args.GetArrayLength()>=4&&args[3].ValueKind==JsonValueKind.Number&&args[3].TryGetInt32(out int sourceType)&&sourceType==4)Mutable("*");
                        if(id==356&&args.GetArrayLength()==1&&args[0].ValueKind==JsonValueKind.String)
                            PictureCommand(args[0].GetString()!);
                        if(id!=655)FlushScript();
                        if(id is 355 or 655&&args.GetArrayLength()>0&&args[0].ValueKind==JsonValueKind.String)scriptLines.Add(args[0].GetString()!);
                        // Control Variables: Set, Script operand. Read its literal
                        // expression without running the event or evaluating JS.
                        if(id==122&&args.GetArrayLength()>=5&&Enumerable.Range(0,4).All(n=>args[n].ValueKind==JsonValueKind.Number)
                            &&args[0].TryGetInt32(out int first)&&args[1].TryGetInt32(out int last)
                            &&args[2].TryGetInt32(out int operation)&&operation==0&&args[3].TryGetInt32(out int operand)&&operand==4
                            &&args[4].ValueKind==JsonValueKind.String&&first>0&&last<1000000&&last>=first&&last-first<256)
                            for(int variable=first;variable<=last;variable++)scriptText.Variable(variable,args[4].GetString()!);
                        if(id is 401 or 405&&args.GetArrayLength()>0&&args[0].ValueKind==JsonValueKind.String){var line=args[0].GetString()!;lines.Add(line);Add(line);}
                        else{Flush();if(id==102&&args.GetArrayLength()>0)Strings(args[0]);else if(id is 320 or 324 or 325&&args.GetArrayLength()>1)Strings(args[1]);else if(id==101&&args.GetArrayLength()>4)Strings(args[4]);else if(id==357&&args.GetArrayLength()>3)Plugin(args[3]);}
                    }
                    Walk(child,depth+1);
                }
                Flush();FlushScript();return;
            }
            if(node.ValueKind!=JsonValueKind.Object)return;
            if(LanguageValues(node,value=>Walk(value,depth+1),value=>Strings(value,depth+1)))return;
            foreach(var field in node.EnumerateObject())
            {
                // A single cased letter used as the game's currency symbol
                // stays literal. A full name such as "Gold" remains editable.
                if(field.NameEquals("currencyUnit")&&field.Value.ValueKind==JsonValueKind.String&&
                    field.Value.GetString() is {Length:1} unit&&char.ToUpperInvariant(unit[0])!=char.ToLowerInvariant(unit[0]))continue;
                if(Fields.Contains(field.Name))Strings(field.Value);else if(field.Name!="parameters"&&field.Name!="note")Walk(field.Value,depth+1);
            }
        }
        void ExternalStrings(JsonElement node,string field,int depth)
        {
            Check();if(depth>48)return;
            if(node.ValueKind==JsonValueKind.Object)
            {
                if(LanguageValues(node,x=>ExternalStrings(x,field,depth+1),x=>ExternalStrings(x,field,depth+1)))return;
                foreach(var p in node.EnumerateObject())
                    if(!Regex.IsMatch(p.Name,@"^(?:id|note|script|formula|path|filename|image|icon|type|kind|class|color|sound|audio)$",RegexOptions.IgnoreCase))
                        ExternalStrings(p.Value,p.Name,depth+1);
            }
            else if(node.ValueKind==JsonValueKind.Array)foreach(var item in node.EnumerateArray())ExternalStrings(item,field,depth+1);
            else if(node.ValueKind==JsonValueKind.String&&node.GetString() is {} text&&IsText(text)&&
                !Regex.IsMatch(text,@"^(?:[a-zA-Z_][a-zA-Z0-9_]*_[a-zA-Z0-9_]+|[a-z]+[A-Z][a-zA-Z0-9_]*|[#@$][a-zA-Z0-9_]+)$"))
                Add(text);
        }
        var extraParameters=new Dictionary<string,bool>(StringComparer.Ordinal);
        void Plugin(JsonElement node,int depth=0,bool textContext=false,string key="")
        {
            Check();if(depth>12){Issue(CatalogIssueKind.Limited,"插件参数层级超过本次读取上限");return;}
            if(LanguageValues(node,value=>Plugin(value,depth+1,textContext,key),value=>Plugin(value,depth+1,true,key)))return;
            if(node.ValueKind==JsonValueKind.Object)foreach(var field in node.EnumerateObject())Plugin(field.Value,depth+1,Regex.IsMatch(field.Name,@"text|message|caption|description|label|dialog|choice|title|help|^name$",RegexOptions.IgnoreCase)&&!Regex.IsMatch(field.Name,@"script|code|eval|function|filename|path|font",RegexOptions.IgnoreCase),field.Name);
            else if(node.ValueKind==JsonValueKind.Array)foreach(var child in node.EnumerateArray())Plugin(child,depth+1,textContext,key);
            else if(node.ValueKind==JsonValueKind.String)
            {
                var value=node.GetString()!;var trimmed=value.TrimStart();
                if(textContext&&(localization.HasNamedReference(value)&&!trimmed.StartsWith("{\"")&&!trimmed.StartsWith("[\"")&&!trimmed.StartsWith("[{")||
                    Regex.IsMatch(trimmed,@"^\[[\p{L}][\p{L}\p{N} -]{0,60}\]\s*[:：]\s*$")))AddUi(value);
                else if(trimmed.StartsWith('{')||trimmed.StartsWith('[')||trimmed.StartsWith('"')){try{using var json=JsonDocument.Parse(value);Plugin(json.RootElement,depth+1,textContext,key);}catch(JsonException){if(textContext){if(trimmed.StartsWith('"'))Add(value);else Issue(CatalogIssueKind.Unsupported,"部分插件文字参数不是可识别的 JSON 结构");}}}
                else if(textContext)AddUi(value);
                else if(Regex.IsMatch(key,@"(?:^|[ _-])(?:command|button)(?:[ _-](?:name|label|text))?$",RegexOptions.IgnoreCase)
                    &&RpgPluginLiterals.DeclaredValue(value))AddUi(value);
                else if(extraParameters.Count<limits.Texts && RpgPluginLiterals.ParameterValue(key,value))
                    extraParameters[value]=trustedSource||extraParameters.GetValueOrDefault(value);
            }
        }
        try
        {
            var paths=new List<string>();
            var enabledScripts=new List<string>();
            var pluginParameters=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
            string dataFolder=Path.Combine(install.DataRoot,"data");
            var localFiles=archive is null&&Directory.Exists(dataFolder)?Directory.EnumerateFiles(dataFolder,"*.json",SearchOption.TopDirectoryOnly):Enumerable.Empty<string>();
            foreach(var path in archive is null?localFiles:archive.Names.Where(n=>n.StartsWith(prefix+"data/",archive.PathComparison)&&n.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&!n[(prefix.Length+5)..].Contains('/')))
            {
                Check();if(paths.Count>=limits.Files){Issue(CatalogIssueKind.Limited,"数据文件数量达到本次上限");break;}paths.Add(path);
            }
            string registry=archive is null?Path.Combine(install.DataRoot,"js","plugins.js"):prefix+"js/plugins.js";
            if((archive?.Contains(registry)??File.Exists(registry))&&(archive?.Size(registry)??new FileInfo(registry).Length)<=limits.PluginBytes)
            {
                string registryText=archive?.Text(registry,limits.PluginBytes)??File.ReadAllText(registry);
                try
                {
                    var tablePaths=paths.Where(p=>(archive?.Size(p)??new FileInfo(p).Length)<=limits.JsonBytes);
                    string preferred=preferredLanguage.Length>0?preferredLanguage:UnityTextResourceLanguageSelection.RequestedLanguage(mode)??"";
                    localization=RpgLocalizedText.Open(registryText,tablePaths,p=>archive?.Text(p,limits.JsonBytes)??File.ReadAllText(p),archive is null?install.DataRoot:null,preferred,token);
                    if(localization.IncompleteTable)Issue(CatalogIssueKind.Incomplete,"语言表未能完整读取");
                }
                catch(Exception ex)when(ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException){Issue(CatalogIssueKind.Failed,"语言表未能完整读取");}
            }
            // Only an unregistered, unreadable *copy* with an independently
            // parsed canonical map may be skipped. Still inspect valid copies,
            // custom data, and maps referenced by an enabled plugin.
            var drafts=new List<(string File,string Canonical)>();
            foreach(var file in paths.OrderBy(Path.GetFileName,StringComparer.OrdinalIgnoreCase))
            {
                current=Path.GetFileName(file);Check();
                if(localization.TableFiles.Contains(current)){files++;continue;}
                fileLanguages.Clear();
                bool registered=localization.Registered.Contains(Path.GetFileNameWithoutExtension(current));
                if(checkpoint?.Begin(file,registered?"rpg-plugin-data-v2":"rpg-json",out int reused,token)==true){files+=reused;continue;}
                try
                {
                    if((archive?.Size(file)??new FileInfo(file).Length)>limits.JsonBytes){Issue(CatalogIssueKind.Limited,"文件超过本次大小上限");continue;}
                    byte[] image=archive?.Read(file,limits.JsonBytes)??File.ReadAllBytes(file);
                    using var reader=new StreamReader(new MemoryStream(image,false),System.Text.Encoding.UTF8,true);
                    string content=reader.ReadToEnd();
                    if(!registered && current.Equals("Stamp.json",StringComparison.OrdinalIgnoreCase) &&
                       RpgAuxiliaryFiles.IsFileIndex(content,install.DataRoot,archive,prefix,limits.PluginBytes))
                    {
                        Issue(CatalogIssueKind.Skipped,"已跳过插件的文件索引。");
                        continue;
                    }
                    JsonDocument document;
                    try{document=JsonDocument.Parse(content);}
                    catch(JsonException) when(!registered && RpgAuxiliaryFiles.Draft(current) is not null)
                    {
                        drafts.Add((current,RpgAuxiliaryFiles.Draft(current)!));continue;
                    }
                    using var json=document;files++;
                    if(json.RootElement.ValueKind==JsonValueKind.Object &&
                       json.RootElement.TryGetProperty("events",out var mapEvents) && mapEvents.ValueKind==JsonValueKind.Array &&
                       Regex.IsMatch(current,@"^Map[0-9]+\.json$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    {
                        verifiedMaps.Add(current);checkpoint?.Record(new("rpg-map",[current]));
                    }
                    string? fileLocale=UnityTextResourceLanguageSelection.ResourceLocale(current);
                    if(fileLocale is not null)Available(fileLocale);
                    if(fileLocale is not null&&preferredLanguage.Length>0&&fileLocale!=preferredLanguage){Exclude(json.RootElement);continue;}
                    trustedSource=fileLocale is not null;
                    // Only the engine's standard database/event files establish
                    // base-content provenance; arbitrary plugin/locale files do not.
                    unlocalizedSource=fileLocale is null&&Regex.IsMatch(current,@"^(?:Actors|Classes|Skills|Items|Weapons|Armors|Enemies|Troops|States|System|CommonEvents|Map\d+)\.json$",RegexOptions.IgnoreCase);
                    if(fileLocale is not null)SelectLanguage(fileLocale);
                    try
                    {
                        Walk(json.RootElement);
                        if(!unlocalizedSource && registered && fileLocale is null)ExternalStrings(json.RootElement,"",0);
                        if(unlocalizedSource&&current.Equals("Actors.json",StringComparison.OrdinalIgnoreCase))
                        {characterRoster=RpgCharacterRoster.Read(json.RootElement,mz,()=>Check(false));checkpoint?.Record(new("rpg-roster",[JsonSerializer.Serialize(characterRoster)]));}
                        if(mz&&unlocalizedSource)dialogue.RpgMakerFile(json.RootElement,current,()=>Check(false));
                        origins.Json(json.RootElement,current,CatalogOrigins.Hash(image),archive is null?"":"web-package");
                        checkpoint?.Commit(file,1,token);
                    }
                    finally{trustedSource=false;unlocalizedSource=false;}
                }
                catch(Exception ex)when(ex is IOException or JsonException or UnauthorizedAccessException){Issue(CatalogIssueKind.Failed,ex is JsonException?"JSON 解析失败":"文件未能读取");}
            }
            foreach(var draft in drafts)
            {
                current=draft.File;
                if(verifiedMaps.Contains(draft.Canonical))Issue(CatalogIssueKind.Skipped,"正式地图可读取，已跳过无法解析的地图副本。");
                else Issue(CatalogIssueKind.Failed,"JSON 解析失败");
            }
            var plugins=archive is null?Path.Combine(install.DataRoot,"js","plugins.js"):prefix+"js/plugins.js";current="js/plugins.js";
            if(archive?.Contains(plugins)??File.Exists(plugins))try
            {
                Check();
                if((archive?.Size(plugins)??new FileInfo(plugins).Length)>limits.PluginBytes)Issue(CatalogIssueKind.Limited,"插件列表超过本次大小上限");
                else
                {
                    string content=archive?.Text(plugins,limits.PluginBytes)??File.ReadAllText(plugins);var assignment=Regex.Match(content,@"\$plugins\s*=\s*\[");
                    if(!assignment.Success)Issue(CatalogIssueKind.Unsupported,"插件列表不是可识别的静态数组，未执行其中的脚本");
                    else
                    {
                        int start=assignment.Index+assignment.Length-1;
                        // Plugin lists are JavaScript JSON literals and may
                        // contain disabled rows as comments or a trailing comma.
                        // Stop at the array's end; never execute following code.
                        var reader=new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(content[start..]),
                            new JsonReaderOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
                        using var json=JsonDocument.ParseValue(ref reader);files++;
                        foreach(var plugin in json.RootElement.EnumerateArray())
                        {
                            Check();if(plugin.ValueKind!=JsonValueKind.Object){Issue(CatalogIssueKind.Unsupported,"插件列表包含非对象条目，已跳过该条目");continue;}
                            if(!plugin.TryGetProperty("status",out var status)||status.ValueKind!=JsonValueKind.True)continue;
                            Mutable("*");
                            if(plugin.TryGetProperty("parameters",out var parameters))
                            {unlocalizedSource=true;try{Plugin(parameters);}finally{unlocalizedSource=false;}}
                            if(plugin.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String&&name.GetString() is {} script&&
                                script.Length is >0 and <=240 && !script.Contains('\\') && !script.Contains(':') &&
                                script.Split('/').All(part=>part is not ("" or "." or "..") && part.IndexOfAny(Path.GetInvalidFileNameChars())<0))
                                {enabledScripts.Add(script);if(parameters.ValueKind==JsonValueKind.Object)pluginParameters[script]=parameters.Clone();}
                        }
                    }
                }
            }catch(Exception ex)when(ex is IOException or JsonException or ArgumentOutOfRangeException or UnauthorizedAccessException){Issue(CatalogIssueKind.Failed,ex is JsonException or ArgumentOutOfRangeException?"插件列表解析失败":"插件列表未能读取");}
            current="事件脚本文字";scriptText.Emit(Add);
            // Reserve already supported native-table rows before optional plugin
            // literals can consume the scan budget.
            if(localization.Enabled)
                foreach(var value in localization.SelectedTableTexts())Add(value);
            foreach(var (value,localized) in extraParameters)
            {
                trustedSource=localized;unlocalizedSource=!localized;Add(value);
            }
            trustedSource=false;unlocalizedSource=false;
            string active=localization.Current;
            if(active.Length==0)active=preferredLanguage.Length>0?preferredLanguage:mode switch{
                SourceLanguageMode.English=>"en",SourceLanguageMode.Japanese=>"ja",SourceLanguageMode.SimplifiedChinese=>"zh",SourceLanguageMode.Korean=>"ko",
                _=>selectedLanguages.Count==1?selectedLanguages.Single():""};
            var fileLocales=RpgPluginLiterals.FileLocales(enabledScripts,Locale);
            var pendingScripts=new Queue<string>(enabledScripts);
            var scannedScripts=new HashSet<string>(archive is null?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
            while(pendingScripts.TryDequeue(out string? name))
            {
                if(!scannedScripts.Add(name))continue;
                current="js/plugins/"+name+".js";Check(false);
                string file=archive is null?Path.Combine(install.DataRoot,current):prefix+current;
                if(!(archive?.Contains(file)??File.Exists(file))){Issue(CatalogIssueKind.Failed,"已启用的插件文件未能读取");continue;}
                if(files>=limits.Files){Issue(CatalogIssueKind.Limited,"插件文件数量达到本次上限");break;}
                if((archive?.Size(file)??new FileInfo(file).Length)>limits.PluginBytes){Issue(CatalogIssueKind.Limited,"插件脚本超过本次大小上限");continue;}
                try
                {
                    if(archive is null)AppDataPaths.RejectReparsePoints(file);
                    var script=archive?.Text(file,limits.PluginBytes)??File.ReadAllText(file);
                    files++;
                    string hash=CatalogOrigins.TextHash(script);
                    if(pluginParameters.TryGetValue(name,out var configured)){
                        unlocalizedSource=true;
                        try{
                            foreach(string value in RpgPluginLiterals.ConfiguredDisplayText(script,configured,()=>Check(false)))AddUi(value);
                            foreach(string field in RpgPluginLiterals.DeclaredTextParameters(script).Distinct(StringComparer.Ordinal))
                            if(configured.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.String&&RpgPluginLiterals.DeclaredValue(value.GetString()!))AddUi(value.GetString()!);}
                        finally{unlocalizedSource=false;}
                    }
                    fileLocales.TryGetValue(name,out string? fileLocale);
                    void Follow(string reference,bool relativeToRoot)
                    {
                        if(fileLocale!=null && fileLocale!=active || reference.Length is 0 or >240 || reference.Contains('\\') || reference.Contains(':') || reference.StartsWith('/'))return;
                        var parts=relativeToRoot?new List<string>():name.Split('/').SkipLast(1).ToList();
                        foreach(string part in reference.Split('/'))
                        {
                            if(part==".")continue;
                            if(part==".."){if(parts.Count==0)return;parts.RemoveAt(parts.Count-1);continue;}
                            if(part.Length==0 || part.EndsWith('.')||part.EndsWith(' ')||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return;
                            parts.Add(part);
                        }
                        string dep=string.Join('/',parts);
                        if(dep.EndsWith(".js",StringComparison.OrdinalIgnoreCase))dep=dep[..^3];
                        else if(Path.HasExtension(dep))return;
                        if(dep.Length==0||scannedScripts.Contains(dep))return;
                        string depFile="js/plugins/"+dep+".js";
                        if(archive?.Contains(prefix+depFile)??File.Exists(Path.Combine(install.DataRoot,depFile)))pendingScripts.Enqueue(dep);
                    }
                    foreach(var row in RpgPluginLiterals.Read(script,Locale,()=>Check(false),localization.Languages,Follow,active))
                    {
                        if(row.LanguageCondition.Length>0 && (active.Length==0 || row.LanguageCondition.Split(',').Any(c=>c.StartsWith('!')?c[1..]==active:c!=active)))
                        {excluded.Add(row.Text);continue;}
                        if(fileLocale!=null && fileLocale!=active){Available(fileLocale);excluded.Add(row.Text);continue;}
                        string language=row.Locale.Length>0?row.Locale:fileLocale??"";
                        if(language.Length>0)
                        {
                            Available(language);
                            if(language!=active){excluded.Add(row.Text);continue;}
                        }
                        trustedSource=language.Length>0;
                        unlocalizedSource=!trustedSource;
                        AddUi(row.Text);
                        origins.Add(new(row.Text,current,row.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture),hash,"rpg-plugin-script",
                            "utf-8",archive is null?"":"web-package",language));
                    }
                }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Issue(CatalogIssueKind.Failed,"插件脚本未能读取");}
                finally{trustedSource=false;unlocalizedSource=false;}
            }
        }
        catch(ScanLimit){}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Issue(CatalogIssueKind.Failed,"数据目录未能完整读取");}
        // No catalogue-wide locale hint: ordinary fields may still be untagged.
        return Finish();
    }
}
