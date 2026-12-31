using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Classification uses source metadata, never capitalization or a translated word.
internal static class GameTerminologyClassification
{
    internal static readonly string[] Categories =
        ["全部", "人物", "地点", "技能", "物品", "组织", "其他"];

    private static readonly HashSet<string> Titles = new(
        "mr mrs ms miss mister dr drs doctor sir madam madame monsieur ma'am señora señor señorita lady lord mademoiselle herr frau fräulein mlle mme professor prof さん ちゃん くん 様 さま 先生".Split(' '),
        StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Role = new(
        @"^(?:(?:unknown|young|old|male|female|first|second|third|other|best|angry|polite|divine|little|strange|mysterious|masked|random|nameless|tall|short|blond|blonde|the|a|an)\s+)*(?:customer|classmate|teacher|man|woman|boy|girl|student|worker|guard|officer|soldier|beggar|landlord|roommate|cashier|player|protagonist|narrator|mother|father|mom|dad|uncle|aunt|brother|sister|friend|maid|merchant|villager|stranger|voice|unknown|whore|nurse|manager|assistant|clerk|waitress|waiter|boss|shopkeeper|客人|顾客|同学|老师|店員|生徒|教師|客|学生|主人公)s?(?:[\s_-]*(?:#?\d+|[A-C]))?$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
    internal static bool BareTitle(string source) => Titles.Contains(source.Trim().TrimEnd('.','．'));
    internal static bool SpeakerName(string source) => !BareTitle(source) && !GameSpeakerLabels.Group(source) && source.Any(char.IsLetter)
        && !source.Any(ch=>char.IsControl(ch) || "[]{}<>\\".Contains(ch)) && !Role.IsMatch(source.Trim());
    internal static IEnumerable<CatalogTextOrigin> SpeakerOrigins(RpgTextCatalogResult? catalog)
    {
        if(catalog==null)return [];
        var verified=CharacterCatalogRoster.Read(catalog).Values.SelectMany(labels=>labels)
            .Concat(catalog.CharacterBindings.Values.Where(binding=>binding.Valid()).Select(binding=>binding.DisplayName));
        var known=verified.Select(s=>s.Trim()).Where(SpeakerName).ToHashSet(StringComparer.Ordinal);
        return verified.SelectMany(s=>GameSpeakerLabels.Group(s)?GameSpeakerLabels.Members(s,known):new[]{s.Trim()}).Distinct(StringComparer.Ordinal).Where(SpeakerName)
            .Select(label=>new CatalogTextOrigin(label,"","character-roster","","speaker"));
    }

    private static readonly Regex AddressedName = new(
        @"(?<![一-龯々ァ-ヺーA-Za-z])(?<name>[一-龯々]{1,5}|[ァ-ヺ][ァ-ヺー・]{1,17}|[A-Z][a-z]{1,24})(?:さん|ちゃん|くん|君|様|さま)(?![一-龯々])",
        RegexOptions.Compiled|RegexOptions.CultureInvariant);
    private static readonly HashSet<string> GenericAddresses = new(StringComparer.Ordinal)
        {"皆","皆々","客","客様","父","母","姉","兄","爺","婆","奥","嬢","旦那","医者","勇者","神","王","先生","お客","店員","兵士","店長","女王","王子","姫","赤","子供","奥方","坊","御主人","主人","誰","通行人","お前"};
    // Explicit self-introductions of a relation and direct forms of address.
    // Keep the source clause as evidence. Never infer sex, global family
    // links, or identity across saves from this context.
    private static readonly Regex PersonalAddress=new(
        @"(?:^|[.!?]\s+)(?:(?:My|This is my|Meet my) (?:older |younger |little |big )?(?:brother|sister|father|mother|cousin|uncle|aunt|friend|partner|mentor|teacher)(?: is named | is called |, )|(?:Dr\.|Professor|Captain|Mr\.|Ms\.|Mrs\.) )(?<name>[A-Z][a-z]{2,22})(?=[,!.?](?:\s|$))",
        RegexOptions.Compiled|RegexOptions.CultureInvariant);
    internal static IEnumerable<string> RelatedNames(string text)
    {
        if(text.Length>2048||text.IndexOf(' ')<0||text.IndexOfAny(['\n','[','{','<','\\'])>=0)yield break;
        foreach(Match m in PersonalAddress.Matches(text))
        {
            string name=m.Groups["name"].Value;
            if(SpeakerName(name)&&!GenericAddresses.Contains(name))yield return name;
        }
    }
    internal static IEnumerable<string> AddressedNames(string text)
    {
        foreach(string name in RelatedNames(text))yield return name;
        foreach(Match match in AddressedName.Matches(text)){
            var name=match.Groups["name"].Value;
            if(!GenericAddresses.Contains(name))yield return name;
        }
    }

    internal static string Category(string? kind) => kind switch
    {
        "道具" or "武器" or "防具" => "物品",
        "国家" => "地点",
        "人物" or "地点" or "技能" or "物品" or "组织" => kind,
        _ => "其他"
    };

    internal static bool AutomaticKind(string kind) => kind is "物品" or "其他" or "作品" or "人物" or "地点" or "国家" or "组织" or "技能" or "道具" or "武器" or "防具";

    private static string Field(string context, string key) =>
        Regex.Match(context, @"(?:^|;)\s*" + key + @"=([^;]*)", RegexOptions.IgnoreCase).Groups[1].Value.Trim();

    internal static string Kind(CatalogTextOrigin origin)
    {
        if(BareTitle(origin.Text)||GameResourcePath.IsFile(origin.Text))return "";
        string kind=FieldKind(origin);
        if(kind=="人物"&&!SpeakerName(origin.Text))return "";
        return AutomaticKind(kind) && AcceptsContent(origin.Text,kind)?kind:"";
    }

    // A field can mention a name as the subject of a reaction without storing
    // that name. Neither "character lines" nor "point out location name" is an
    // entity-name schema.
    private static string FieldKind(CatalogTextOrigin origin)
    {
        if (origin.Kind is "speaker" or "display-name" or "benx-name") return "人物";
        string at = origin.Location.Replace('\\', '/');
        if (origin.Kind == "display-field" &&
            Regex.IsMatch(at, @"/(?:name|nickname|displayName)$", RegexOptions.IgnoreCase))
            return Path.GetFileNameWithoutExtension(origin.File).ToLowerInvariant() switch
            {
                "actors" or "enemies" => "人物", "classes" => "职业", "items" => "道具",
                "weapons" => "武器", "armors" => "防具", "skills" => "技能",
                "states" => "状态", "mapinfos" => "地点", _ => ""
            };
        if(origin.Kind is "display-field" or "json-string" or "godot-json" or "json-field" &&
           Regex.Match(at,@"(?:^|[/\.])(?<set>items|skills|weapons|armors|locations|spells)(?:\[\d+\]|[/\.]\d+)[/\.](?:name|display_?name)$",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) is {Success:true} label)
            return label.Groups["set"].Value.ToLowerInvariant() switch
                {"skills" or "spells"=>"技能","locations"=>"地点",_=>"物品"};
        if (origin.Kind != "wolf-database-string") return "";
        string field = Field(origin.Context, "field"), type = Field(origin.Context, "type");
        string typeWords=Regex.Replace(type,@"[_-]"," ");
        // Event-condition tables can reference a named spell using its display
        // label, even though the column is not the spell database's name field.
        if(Regex.IsMatch(field,@"^(?:\[(?:条件|condition)\]\s*)?(?:必要(?:魔法|スキル|技能)|required[ _-]+(?:spell|skill)(?:[ _-]+name)?)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
            && origin.Text.Trim().Length is >0 and <=65 && !origin.Text.Any(char.IsControl))return "技能";
        if (!IsNameField(field)) return "";
        if (Regex.IsMatch(field, @"(?:クエスト|ミッション|quest|mission).*(?:名|name|title)", RegexOptions.IgnoreCase)) return "任务";
        // A character-appearance event's display label is not a person's name.
        if (Regex.IsMatch(field, @"イベント.*(?:名|name)|event.*name", RegexOptions.IgnoreCase)) return "事件";
        if (Regex.IsMatch(typeWords, @"台詞|セリフ|せりふ|対話|对白|对话|会話|\b(?:lines?|dialogue|dialog|speech|responses?|replies|messages?|quotes?)\b", RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(LocaleStem(field), @"^(?:話者名|発言者名|会話者名|(?:speaker|actor|character)[ _-]*(?:name|displayname))$", RegexOptions.IgnoreCase)) return "";
        foreach (var pair in new (string Kind, string Pattern)[]
        {
            ("任务", @"クエスト|ミッション|依頼|任務|任务|\b(?:quests?|missions?)\b"),
            ("事件", @"イベント|\bevents?\b"),
            ("武器", @"武器|\bweapons?\b"), ("防具", @"防具|\b(?:armors?|armours?)\b"),
            ("地点", @"地名|場所|地域|マップ|ステージ|ダンジョン|地点|关卡|\b(?:maps?|locations?|stages?|dungeons?|areas?)\b"),
            ("国家", @"国家|国名|\b(?:countr(?:y|ies)|nations?)\b"),
            ("组织", @"組織|组织|陣営|阵营|ギルド|\b(?:organi[sz]ations?|factions?|guilds?)\b"),
            ("种族", @"種族|种族|\b(?:races?|species)\b"),
            ("人物", @"人物|キャラ|主人公|アクター|指名手配|\b(?:actors?|characters?|enemy|enemies|wanted)\b"),
            ("道具", @"アイテム|道具|物品|書類|証明書|证件|\b(?:items?|documents?)\b"),
            ("技能", @"技能|スキル|魔法|\b(?:skills?|spells?)\b"),
            ("职业", @"職業|职业|クラス|\b(?:class|classes|jobs?)\b"),
            ("状态", @"状態|状态|ステート|\b(?:status|statuses|states?)\b")
        })
            if (Regex.IsMatch(typeWords, pair.Pattern, RegexOptions.IgnoreCase)) return pair.Kind;
        return "";
    }

    internal static bool IsNameField(string field)
    {
        // Strip explicit locale suffixes; "name description" and image paths do
        // not become name fields just because they contain a name-related token.
        string stem = LocaleStem(field);
        return Regex.IsMatch(stem, @"(?:名前|名称|表示名|呼び名|名|name|nickname|title)$", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(stem, @"ファイル|画像|音声|台詞|セリフ|指摘|反応|応答|説明|对白|对话|提示|反应|filename|path|script|description|dialogue|\b(?:line|response|reply|message|prompt|reaction|pointing|comment|hint)\b", RegexOptions.IgnoreCase);
    }

    internal static bool AcceptsContent(string text,string kind)
    {
        if(kind.Length==0)return false;
        if(kind is "任务" or "事件" or "自定义")return true;
        // Rendering controls and multiple lines do not identify an entity.
        // Punctuation alone is not enough to reject a skill or item: "Fire!"
        // can be a real skill name in an explicit skill-name field.
        if(Regex.IsMatch(text,@"[\r\n]|^\s*[$@#]|(?:^|\s)[@#]\d",RegexOptions.CultureInvariant))return false;
        // Personal names need stronger content checks because a dialogue table
        // may use a seemingly valid speaker/name column for a whole reaction.
        // Apostrophes, initials, hyphens and multiword names remain valid.
        return kind!="人物"||!Regex.IsMatch(text,@"[!?！？…]|\.\.{1,}|^[A-Za-z]{2,}\.$",RegexOptions.CultureInvariant);
    }

    private static string LocaleStem(string field) =>
        Regex.Replace(field.Trim(), @"(?:[\s_（(\[]*(?:jp|ja|en|eng|english|japanese|日本語|英語|中文|zh|cn)[）)\]]*)$", "", RegexOptions.IgnoreCase).TrimEnd(' ', '_');

    internal static string Identity(CatalogTextOrigin origin)
    {
        if (origin.Kind != "wolf-database-string" || Kind(origin) is "" or "任务" or "事件") return "";
        string field = Field(origin.Context, "field"), stem = LocaleStem(field);
        // Only explicitly multilingual sibling columns prove aliases. Never
        // merge two people merely because their translated names look alike.
        if (field == stem) return "";
        string row = Regex.Match(origin.Location, @"^database/type:\d+/row:\d+").Value;
        return row.Length == 0 ? "" : origin.File.Replace('\\', '/') + "/" + row + "/" + stem.ToLowerInvariant();
    }

    internal static string Scope(string kind) => kind is "任务" or "事件" or "自定义" ? "label" : "entity";
}
