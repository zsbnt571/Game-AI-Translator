using System.Text.Json;
namespace ScreenshotTranslationUiTester;

// Only exact visible originals can vote for a resource. Identical strings from
// competing locales (for example "OK") cannot identify an active pack.
internal sealed class VisibleResourcePacks
{
    private readonly Dictionary<string,HashSet<(string File,string Locale)>> byText=new(StringComparer.Ordinal);
    private readonly Queue<string> recent=new();
    private readonly HashSet<string> visible=new(StringComparer.Ordinal);
    private HashSet<(string File,string Locale)> confirmed=[];
    private readonly Dictionary<(string File,string Locale),string[]> witnesses=new();
    private sealed record Witness(string Locale,string File,string[] Samples);
    private sealed record Saved(string Stamp,Witness[] Packs);
    private readonly string storage="",stamp="";
    private readonly bool remember;
    private string last="";
    internal VisibleResourcePacks(string? game=null,bool remember=false)
    {
        this.remember=remember;
        if(string.IsNullOrEmpty(game))return;
        var exe=new FileInfo(game);if(!exe.Exists)return;
        var pck=new FileInfo(Path.ChangeExtension(game,".pck"));
        stamp=exe.Length+"|"+exe.LastWriteTimeUtc.Ticks+(pck.Exists?"|"+pck.Length+"|"+pck.LastWriteTimeUtc.Ticks:"");
        storage=FusionGameFolders.ChildOfExe(exe.FullName,"language.packs.json")??GameRelocation.For(exe.FullName,p=>Path.Combine(AppDataPaths.Root,"source-languages",TranslationPromptBuilder.Sha256(p.ToUpperInvariant())+".packs.json"));
    }
    private static string Identity(string path)
    {
        path=path.Replace('\\','/');int offset=path.IndexOf("!/",StringComparison.Ordinal);
        return offset>=0?path[(offset+2)..]:path.StartsWith("res://",StringComparison.Ordinal)?path[6..]:path;
    }
    internal void ReadPrevious()
    {
        if(storage.Length==0||!File.Exists(storage))return;
        try
        {
            var saved=JsonSerializer.Deserialize<Saved>(File.ReadAllText(storage));
            if(saved?.Stamp!=stamp)return;
            var lookup = byText.Where(entry => entry.Value.Select(p => p.Locale).Distinct().Count() == 1)
                .ToDictionary(entry => CatalogPersistence182.Hash(entry.Key), entry => entry.Value, StringComparer.Ordinal);
            foreach (var witness in saved.Packs ?? [])
            {
                var pack = (witness.File, witness.Locale);
                if (witness.Samples is not {Length: >=3} || witness.Samples.Distinct().Count() < 3) continue;
                if (witness.Samples.All(hash => lookup.TryGetValue(hash, out var packs) && packs.Contains(pack)))
                    confirmed.Add(pack);
            }
        }
        catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException){}
    }
    private void WriteCurrent()
    {
        if(!remember||storage.Length==0)return;
        var rows = confirmed.Where(witnesses.ContainsKey).Select(p =>
            new Witness(p.Locale, p.File, witnesses[p].Select(CatalogPersistence182.Hash).ToArray())).ToArray();
        string key = string.Join("|", rows.Select(p => p.File + ":" + p.Locale + ":" + string.Join(",", p.Samples)).Order());
        if(key==last)return;
        try{PortableDataStorage.WriteJson(storage,new Saved(stamp,rows));last=key;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
    }
    internal int Revision {get;private set;}
    internal bool Allows(string text)=>byText.TryGetValue(text,out var packs)&&packs.Overlaps(confirmed);
    internal string LocaleFor(string text)=>byText.TryGetValue(text,out var packs)
        ?packs.Where(confirmed.Contains).Select(p=>p.Locale).FirstOrDefault()??"":"";
    internal void Add(IEnumerable<CatalogLanguageBranch> entries)
    {
        bool changed=false;
        foreach(var p in entries)
        {
            string locale=GameSourceLanguageTracker.CanonicalLocale(p.Language);
            if(locale.Length==0||p.Resource.Length==0||p.Source.Length==0)continue;
            if(!byText.TryGetValue(p.Source,out var packs))byText[p.Source]=packs=[];
            changed|=packs.Add((Identity(p.Resource),locale));
        }
        if(changed)Recheck();
    }
    internal void Add(RpgTextCatalogResult read)
    {
        Add(read.LanguageBranches.Concat(read.Origins.Where(o=>o.Language.Length>0)
            .Select(o=>new CatalogLanguageBranch(o.Text,o.File,o.Language))));
    }
    internal void Observe(IEnumerable<string> texts)
    {
        bool changed=false;
        foreach(string text in texts)
        {
            if(text.Length<3||text.Length>6000||!text.Any(char.IsLetter)||TranslationLanguagePolicy.IsLanguageChoice(text)||!visible.Add(text))continue;
            changed=true;recent.Enqueue(text);
            if(recent.Count>64)visible.Remove(recent.Dequeue());
        }
        if(changed)Recheck();
    }
    internal void Reset()
    {
        byText.Clear();visible.Clear();recent.Clear();witnesses.Clear();
        if(confirmed.Count>0){confirmed.Clear();Revision++;WriteCurrent();}
    }
    private void Recheck()
    {
        bool Unique(string text, (string File,string Locale) pack) =>
            byText.TryGetValue(text, out var matches) && matches.Contains(pack) && matches.All(p => p.Locale == pack.Locale);

        var votes = new Dictionary<(string File,string Locale),List<string>>();
        foreach (string text in visible)
        {
            if (!byText.TryGetValue(text, out var packs)) continue;
            foreach (var pack in packs)
            {
                if (!Unique(text, pack)) continue;
                if (!votes.TryGetValue(pack, out var samples)) votes[pack] = samples = [];
                samples.Add(text);
            }
        }
        var fresh = votes.Where(p => p.Value.Count >= 3 && p.Value.Sum(s => Math.Min(80,s.Count(char.IsLetter))) >= 18).ToArray();
        var locales = fresh.Select(p => p.Key.Locale).Distinct().ToArray();
        foreach (var pack in witnesses.Keys.ToArray())
        {
            if (locales.Length > 1 || locales.Length == 1 && pack.Locale != locales[0] ||
                !witnesses[pack].All(text => Unique(text, pack))) witnesses.Remove(pack);
        }
        if (locales.Length == 1)
            foreach (var pair in fresh)
                witnesses.TryAdd(pair.Key, pair.Value.OrderByDescending(text => text.Count(char.IsLetter)).Take(5).ToArray());
        var next = witnesses.Keys.ToHashSet();
        if (!confirmed.SetEquals(next)) { confirmed = next; Revision++; WriteCurrent(); }
    }
}
