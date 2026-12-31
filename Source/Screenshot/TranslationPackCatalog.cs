namespace ScreenshotTranslationUiTester;

// One catalogue is shared by the picker, translation settings, trial and runtime.
// Matching a shipped 1.5.2 copy is read-only. Custom packs never lose their own ID.
internal sealed class TranslationPackCatalog
{
    private static readonly string[] featured = ["menu-labels-en-zh", "menu-labels-ja-zh"];
    private static readonly string[] classic = ["ui-en-zh", "common-ja-zh", "galgame-ja-zh"];
    private readonly Dictionary<string,string> aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string,TranslationTermPack> index;
    internal TranslationTermPack[] Packs { get; }
    internal TranslationPackCatalog(IEnumerable<TranslationTermPack> bundled, TranslationLibraryDocument user)
    {
        var visible = bundled.ToList();
        foreach (var item in user.Packs)
        {
            var original = visible.FirstOrDefault(p => featured.Contains(p.Id) && IsShippedCopy(p,item));
            if (original is null) visible.Add(item);
            else aliases[item.Id] = original.Id;
        }
        Packs = visible.ToArray();
        index = Packs.ToDictionary(p=>p.Id,StringComparer.Ordinal);
    }

    private static bool IsShippedCopy(TranslationTermPack pack, TranslationTermPack item)
    {
        int size = pack.SourceLanguage=="en" ? 448 : 298;
        return item.Id=="fusion-ui-selected-20261223-"+pack.SourceLanguage &&
            item.SourceLanguage==pack.SourceLanguage && item.TargetLanguage==pack.TargetLanguage &&
            item.Scope==pack.Scope && item.Source==pack.Source && item.SourceUrl==pack.SourceUrl &&
            item.Name==pack.Name+"（"+size+" 条）" &&
            item.Description=="菜单、画面、声音、按键和角色属性。简中完整标签，单游戏手动术语优先。" &&
            item.Terms.Count==size && item.Terms.All(t=>pack.Terms.GetValueOrDefault(t.Key)==t.Value);
    }

    internal string[] Normalize(IEnumerable<string> ids) =>
        ids.Select(id=>aliases.GetValueOrDefault(id,id)).Distinct(StringComparer.Ordinal).ToArray();

    internal TranslationTermPack[] Resolve(IEnumerable<string> ids) =>
        Normalize(ids).Where(index.ContainsKey).Select(id=>index[id]).ToArray();

    // Swap only the compatible game packs, preserving custom priorities, unknown
    // IDs, incompatible languages and other topics. The caller owns the draft.
    internal string[] GameSelection(IEnumerable<string> ids, ApiSettings language, bool includeClassic)
    {
        var current=Normalize(ids);
        var games=Resolve(featured.Concat(classic)).Where(p=>TranslationLibrary.Compatible(p,language))
            .Select(p=>p.Id).ToArray();
        if(!games.Any(featured.Contains))return current;
        var result=current.Where(id=>!games.Contains(id)).ToList();
        int insert=Array.FindIndex(current,games.Contains);
        result.InsertRange(insert<0 ? result.Count : insert,games.Where(id=>includeClassic || featured.Contains(id)));
        return result.ToArray();
    }

    internal bool CanUseGameSelection(ApiSettings language) =>
        Resolve(featured).Any(p=>TranslationLibrary.Compatible(p,language));
}

internal sealed record GlossaryChoice(string Key,string Value,TranslationTermPack Pack);

internal sealed record GlossaryReviewRow(GlossaryChoice First,GlossaryChoice[] Others)
{
    public string Original=>First.Key;
    public string Translation=>First.Value;
    public string From=>TranslationLibrary.DisplayName(First.Pack);
    public bool Conflict=>Others.Any(x=>x.Value!=Translation || x.Pack.Scope!=First.Pack.Scope);
    public string Alternatives=>string.Join("\n",Others.Select(x=>x.Value+" · "+TranslationLibrary.DisplayName(x.Pack)));
    internal bool Matches(string search)=>search.Length==0 ||
        Original.Contains(search,StringComparison.OrdinalIgnoreCase) ||
        Translation.Contains(search,StringComparison.OrdinalIgnoreCase) ||
        From.Contains(search,StringComparison.OrdinalIgnoreCase) ||
        Alternatives.Contains(search,StringComparison.OrdinalIgnoreCase);
}

internal sealed class GlossaryReview
{
    internal readonly GlossaryReviewRow[] Rows;
    internal readonly int Conflicts,Repeated,Inactive;
    private readonly ApiSettings preview;
    private IReadOnlyDictionary<string,string>? terms;
    private Dictionary<string,string>? menu;
    internal string? ControlLabel(string source)
    {
        if(source.Length>128||source.Contains('\n')||source.Contains('\r'))return null;
        menu??=MenuControlLabels.Select(preview,new(),new HashSet<string>());
        return menu.GetValueOrDefault(source.Trim().ToLowerInvariant());
    }
    internal GlossaryReview(TranslationTermPack[] selected,ApiSettings language)
    {
        var active=selected.Where(p=>TranslationLibrary.Compatible(p,language)).ToArray();
        Inactive=selected.Length-active.Length;
        preview=new ApiSettings{SourceLanguage=language.SourceLanguage,SourceLanguages=language.SourceLanguages,
            TargetLanguage=language.TargetLanguage,LibraryPacks=active};
        Rows=active.SelectMany(p=>p.Terms.Select(t=>new GlossaryChoice(t.Key,t.Value,p)))
            .GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase)
            .Select(g=>new GlossaryReviewRow(g.First(),g.Skip(1).ToArray())).ToArray();
        Conflicts=Rows.Count(r=>r.Conflict);
        Repeated=Rows.Count(r=>r.Others.Length!=0)-Conflicts;
    }
    // Local, whole-label lookup using the very same snapshot as a translation.
    // It never opens an API connection, a game's cache or a manual dictionary.
    internal string? Lookup(string source)
    {
        terms??=TranslationLibrary.WithPacks(new(),preview).Terms;
        return TranslationGlossary.Exact(source,terms);
    }
}

internal enum TranslationLibraryView { Presets, Packs, Compare, Review }

internal enum TermDifference { Different, LeftOnly, RightOnly, Same }

internal sealed record GlossaryDifference(string Original,string? Left,string? Right,TermDifference Kind)
{
    internal static GlossaryDifference[] Compare(TranslationTermPack left,TranslationTermPack right)
    {
        static Dictionary<string,string> Labels(TranslationTermPack pack)
        {
            var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var t in pack.Terms)map.TryAdd(t.Key,t.Value);
            return map;
        }
        var a=Labels(left);var b=Labels(right);
        return a.Keys.Union(b.Keys,StringComparer.OrdinalIgnoreCase).Select(key=>{
            string? x=a.GetValueOrDefault(key),y=b.GetValueOrDefault(key);
            var kind=x==null?TermDifference.RightOnly:y==null?TermDifference.LeftOnly:
                x==y && left.Scope==right.Scope?TermDifference.Same:TermDifference.Different;
            return new GlossaryDifference(key,x,y,kind);
        }).OrderBy(row=>row.Kind).ThenBy(row=>row.Original,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
