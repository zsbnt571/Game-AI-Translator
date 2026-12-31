namespace ScreenshotTranslationUiTester;

internal sealed record GameTranslationEdition(string Id,string Name,string ProfileId,ApiSettings Settings,string Origin)
{
    public string? DefaultTextName {get;init;}
    internal string ExportTitle=>DefaultTextName??Name;
    public override string ToString()=>Name;

    internal bool Archive=>ProfileId.Length==0;

    public string? StorageKey {get;init;}

    internal ApiSettings Bind(ApiSettings current)
    {
        var result=ApiSettingsSnapshot.Copy(current);
        result.TranslationEditionId=Id;
        result.TranslationStorageKey=StorageKey??RpgTranslationCache.Id(Settings,RpgTranslationCache.Endpoint(Settings.ApiUrl));
        return result;
    }

    internal string Label=>Name;
}

internal sealed record GameTranslationMix(string ProducerId,string? DisplayOnlyId,bool LiveFill=false);
internal sealed record GameTranslationEditions(int Schema,GameTranslationEdition[] Editions,GameTranslationMix? Mix)
{
    public Dictionary<string,string> CurrentByLanguage {get;init;}=new();
}
internal sealed record EditionPreparationScope(string EditionId,string EditionName,string[] ReuseIds,string SourceFilter,string SourceDigest)
{
    internal bool Valid => Guid.TryParseExact(EditionId,"N",out _) && EditionName is {Length:>0 and <=100} && ReuseIds is {Length:<=63} &&
        ReuseIds.All(id=>id!=EditionId&&Guid.TryParseExact(id,"N",out _)) &&
        ReuseIds.Distinct(StringComparer.Ordinal).Count()==ReuseIds.Length &&
        SourceFilter is {Length:<=240} && SourceDigest is {Length:64} && SourceDigest.All(Uri.IsHexDigit);

    internal static bool Same(EditionPreparationScope? first,EditionPreparationScope? second) =>
        first is null ? second is null : second is not null && first.EditionId==second.EditionId &&
        first.SourceDigest==second.SourceDigest && first.SourceFilter==second.SourceFilter && first.ReuseIds.SequenceEqual(second.ReuseIds);
}

internal sealed record EditionTranslationCache(Dictionary<string,string> Native,Dictionary<string,string> Display)
{
    internal HashSet<string> Sources()=>Native.Keys.Concat(Display.Keys).ToHashSet(StringComparer.Ordinal);

}

internal sealed record EditionPlayback(ApiSettings Settings,bool LiveFill,string Label,ApiSettings CurrentProfile)
{
    // New library entries get an edition automatically. Explicit local
    // UI labels do not edit that edition, or go into its glossary/cache.
    internal bool SameProfile {get;init;}
    internal static bool OwnsLabels(GameTranslationEdition edition,ApiSettings bound) =>
        !edition.Archive && edition.Id.Length>0 && edition.Id==bound.TranslationEditionId &&
        !string.IsNullOrWhiteSpace(bound.TextProfileId) && edition.ProfileId==bound.TextProfileId &&
        MixedGameTranslation.SameLanguage(edition.Settings,bound);
}

internal static partial class MixedGameTranslation
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,object> locks=new(StringComparer.OrdinalIgnoreCase);

    internal static bool Supports(GameInfo? game)=>game is not null &&
        (GameCapabilities.EmbeddedTranslation(game)||OfflineTranslationCapabilities.Inspect(game).CanPrepare);

    private static string LockKey(string exe)=>TranslationGameLocation.Storage(exe);
    private static string PathFor(string exe)=>Path.Combine(TranslationCacheReset.TextRoot(exe),"mixed-translation.json");

    internal static GameTranslationEditions Read(string exe)
    {
        string path=PathFor(exe);
        AppDataPaths.RejectReparsePoints(path);
        if(!File.Exists(path))return new(1,[],null);
        if(new FileInfo(path).Length>4*1024*1024)throw new IOException("译文文本记录超过读取上限。");
        var document=System.Text.Json.JsonSerializer.Deserialize<GameTranslationEditions>(AtomicDataRead.Text(path));
        if(document is not {Schema:1 or 2}||document.Editions is null||document.CurrentByLanguage is null||
            document.Editions.Any(v=>v is null||!Guid.TryParseExact(v.Id,"N",out _)||v.Name is not {Length:>0 and <=100}||
                v.StorageKey is {} key&&(key.Length!=64||!key.All(Uri.IsHexDigit))||v.ProfileId is null||v.Settings is null||(v.Settings.TranslationEditionId!=v.Id&&!(v.Origin=="默认译文"&&v.Settings.TranslationEditionId==""))||v.Settings.ApiKey!="")||
            document.Editions.Select(v=>v.Id).Distinct(StringComparer.Ordinal).Count()!=document.Editions.Length)
            throw new IOException("译文文本记录读取失败，原记录保留。");
        foreach(var e in document.Editions)e.Settings.TranslationStorageKey=e.StorageKey??"";
        return document;
    }

    internal static GameTranslationEdition Find(string exe,string id)=>
        Read(exe).Editions.FirstOrDefault(v=>v.Id==id)??throw new IOException("选中的译文版本已失效，请重新选择。");

    internal static void Select(string exe,GameTranslationMix? mix)
    {
        lock(locks.GetOrAdd(LockKey(exe),_=>new()))
        {
            string path=PathFor(exe);
            var state=Read(exe);
            CheckWriters(exe);
            if(mix is null){if(state.Mix!=null)PortableDataStorage.WriteJson(path,state with{Mix=null});return;}
            var text=ValidateMix(state,mix);
            var selected=new GameTranslationMix(text.Id,text.Id,true);
            string language=FusionConfiguration.NormalizeLanguage(text.Settings.TargetLanguage);
            if(state.Mix==selected&&state.CurrentByLanguage.GetValueOrDefault(language)==text.Id)return;
            state.CurrentByLanguage[language]=text.Id;
            PortableDataStorage.WriteJson(path,state with{Mix=selected});
        }
    }

    internal static string DefaultId(ApiSettings settings)=>RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl))[..32];

    internal static GameTranslationEdition Create(GameInfo game,string name,string profileId,ApiSettings basis,bool seed)
    {
        var syntax=EmbeddedGameAdapters.TextSyntax(game);
        var previous=TranslationLibrary.WithPacks(TranslationWorkspaceStore.For(game.ExePath,basis).Snapshot(),basis);
        var glossary=new TranslationWorkspaceStore.Document
        {
            Terms=new(previous.Terms,StringComparer.Ordinal),TermRules=new(previous.TermRules,StringComparer.Ordinal),
            Manual=seed?new(previous.Manual,StringComparer.Ordinal):new(StringComparer.Ordinal)
        };
        var cached=seed?Load(game.ExePath,syntax,basis,game.AdapterId=="unreal"):null;
        return Store(game.ExePath,Guid.NewGuid().ToString("N"),name,profileId,basis,
            seed?"从已有译文保存":"新建版本",glossary,cached);
    }

    internal static GameTranslationEdition Import(GameInfo game,string id,string name,ApiSettings basis,
        IReadOnlyDictionary<string,string> translations,string origin)
    {
        var syntax=EmbeddedGameAdapters.TextSyntax(game);
        var clean=translations.Where(p=>TranslationWorkspaceStore.Valid(p.Key,p.Value,syntax,game.AdapterId=="unreal")&&
            TranslationLanguagePolicy.ShouldTranslate(p.Key,basis)&&
            AutomaticTranslationQuality.Displayable(p.Key,p.Value,basis,new Dictionary<string,string>(),syntax))
            .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        if(clean.Count==0)throw new IOException("试译记录中没有可导入的有效译文。");
        return Store(game.ExePath,id,name,"",basis,origin,new(),new(clean,new(StringComparer.Ordinal)));
    }

    private static GameTranslationEdition Store(string exe,string id,string name,string profile,ApiSettings basis,
        string origin,TranslationWorkspaceStore.Document glossary,EditionTranslationCache? cached,DateTime? sourceUpdated=null)
    {
        if(!Guid.TryParseExact(id,"N",out _))throw new IOException("译文版本标识无效。");
        name=name.Trim();
        if(name.Length is 0 or >100)throw new IOException("请输入 1 到 100 个字符的版本名称。");
        lock(locks.GetOrAdd(LockKey(exe),_=>new()))
        {
            string path=PathFor(exe);
            var state=Migrate(exe,basis,profile,basis.TextProfileName.Length>0?basis.TextProfileName:name);
            if(state.Editions.FirstOrDefault(v=>v.Id==id) is {} prior)return prior;

            var settings=ApiSettingsSnapshot.Copy(basis);
            settings.TranslationEditionId=id;
            settings.TranslationStorageKey="";
            settings.ApiKey="";
            // The effective glossary was captured above. Do not reread mutable
            // shared pack selections in an edition or publish its edits to them.
            settings.GlossaryPackIds=[];
            settings.LibraryPacks=null;
            settings.RequestTerms=null;
            settings.RequestTermsGuidance="";
            PortableDataStorage.WriteJson(TranslationWorkspaceStore.For(exe,settings).FilePath,glossary);
            if(cached is not null)
            {
                var local=RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native);
                Seed(local.Path,cached.Native,glossary.Terms);
                Seed(Path.Combine(Path.GetDirectoryName(local.Path)!,
                    RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl))+".display.json"),
                    cached.Display,glossary.Terms);
            }
            string defaultName=profile.Length==0?WithLanguage(name,settings):DefaultName(settings);
            bool duplicate=state.Editions.Any(e=>e.ExportTitle==defaultName||e.ExportTitle.StartsWith(defaultName+" · ",StringComparison.Ordinal));
            string exportTitle=duplicate?DateName(defaultName,sourceUpdated??DateTime.Now):defaultName;
            string display=profile.Length==0||name==defaultName?exportTitle:name;
            var edition=new GameTranslationEdition(id,display,profile,settings,origin){DefaultTextName=exportTitle};
            PortableDataStorage.WriteJson(path,state with{Schema=2,Editions=[..state.Editions,edition]});
            return edition;
        }
    }

    private static void Seed(string path,Dictionary<string,string> values,Dictionary<string,string> terms)
    {
        if(values.Count==0)return;
        var proof=new TranslationGlossaryCache();
        foreach(var pair in values)proof.Accept(pair.Key,pair.Value,terms);
        PortableDataStorage.WriteJson(path+".glossary.json",proof.ForSources(values));
        PortableDataStorage.WriteJson(path,values);
    }

    internal static EditionTranslationCache Load(string exe,EmbeddedTextSyntax syntax,ApiSettings settings,
        bool unreal=false,bool boundary=false)=>new(
            RpgTranslationCache.Effective(exe,settings,syntax,unreal:unreal,boundaryWhitespace:boundary),
            RpgTranslationCache.Effective(exe,settings,syntax,display:true,unreal:unreal,boundaryWhitespace:boundary));

    internal static GameTranslationEdition[] Compatible(GameTranslationEditions state,GameTranslationEdition producer)
        =>state.Editions.Where(v=>SameLanguage(v.Settings,producer.Settings)).ToArray();

    internal static bool SameLanguage(ApiSettings first,ApiSettings second) =>
        FusionConfiguration.NormalizeLanguage(first.TargetLanguage)==FusionConfiguration.NormalizeLanguage(second.TargetLanguage);

    internal static GameTranslationEdition ValidateMix(GameTranslationEditions state,GameTranslationMix mix)
    {
        return state.Editions.FirstOrDefault(e=>e.Id==(mix.DisplayOnlyId??mix.ProducerId))
            ??throw new IOException("当前译文文本不存在。");
    }

    internal static GameTranslationEdition ImportText(GameInfo game,string file,ApiSettings current)
    {
        var data=TranslationWorkspaceStore.ReadTransfer(file,out var fingerprint);
        if(data.Language!=FusionConfiguration.NormalizeLanguage(current.TargetLanguage))
            throw new IOException("目标语言不同：文件为 "+data.Language+"，当前为 "+current.TargetLanguage+"。");
        var syntax=EmbeddedGameAdapters.TextSyntax(game);
        var doc=new TranslationWorkspaceStore.Document();
        foreach(var pair in data.Translations)
            if(TranslationWorkspaceStore.Valid(pair.Key,pair.Value,syntax,game.AdapterId=="unreal"))
                doc.Manual.Add(pair.Key,pair.Value);
        foreach(var pair in data.Terms)
            if(TranslationWorkspaceStore.TermValid(pair.Key,pair.Value))
            {
                doc.Terms.Add(pair.Key,pair.Value);
                doc.TermRules[pair.Key]=new(pair.Key==pair.Value?"literal":data.TermRules.GetValueOrDefault(pair.Key)?.Scope??"label","imported");
            }
        if(doc.Manual.Count+doc.Terms.Count==0)throw new IOException("文件中没有可用的译文或术语。");
        var name=string.IsNullOrWhiteSpace(data.TextName)?Path.GetFileNameWithoutExtension(file).Trim():string.Concat(data.TextName.Where(c=>!char.IsControl(c))).Trim();
        if(name.Length==0)name="导入译文";
        if(name.Length>90)name=name[..90];
        lock(locks.GetOrAdd(LockKey(game.ExePath),_=>new()))
        {
            var editions=Read(game.ExePath).Editions;
            if(editions.FirstOrDefault(e=>e.Id==fingerprint) is {} existing)return existing;
            var target=ApiSettingsSnapshot.Copy(current);target.TranslationEditionId=fingerprint;
            string id=File.Exists(TranslationWorkspaceStore.For(game.ExePath,target).FilePath)?Guid.NewGuid().ToString("N"):fingerprint;
            return Store(game.ExePath,id,name,"",current,"导入译文",doc,null,File.GetLastWriteTime(file));
        }
    }

    internal static string[] Scope(ExperimentalRpgCatalog.Result catalog,ApiSettings settings,string filter,CancellationToken token=default)
    {
        string[] sources=CatalogTranslationPreparation.Sources(catalog,settings,token);
        if(filter.Length==0)return sources;
        var matching=catalog.Entries.Where(e=>e.File.Contains(filter,StringComparison.OrdinalIgnoreCase))
            .Select(e=>e.Text).ToHashSet(StringComparer.Ordinal);
        return sources.Where(matching.Contains).ToArray();
    }

    internal static string ScopeDigest(IEnumerable<string> sources)
        =>CatalogPersistence182.Hash(string.Join("\n",sources.Select(CatalogPersistence182.Hash).Order(StringComparer.Ordinal)));
}
