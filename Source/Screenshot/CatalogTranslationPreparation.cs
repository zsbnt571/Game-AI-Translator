using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Prepares reusable translations without pretending that a runtime is connected.
// A separate sidecar avoids overwriting a running game's native cache snapshot.
internal static class CatalogTranslationPreparation
{
    // Keep the independent 60 MiB serialized-data limit and all per-entry
    // validation. The same row ceiling must be enforced on read, replay,
    // legacy merge and commit, including after reopening a large catalog.
    internal const int MaxPreparedTexts=200_000;
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> jobs=new(StringComparer.OrdinalIgnoreCase);
    internal static bool Mentions(string source,string name)=>name.Length is >0 and <=200 &&
        source.Contains(name,StringComparison.Ordinal) && LiteralTermMatcher.Contains(
            source,name,System.Text.RegularExpressions.RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
    internal static CatalogTextOrigin[] ReviewOrigins(ExperimentalRpgCatalog.Result catalog,IReadOnlySet<string> sources,bool scoped)
    {
        var speakers=GameTerminologyClassification.SpeakerOrigins(catalog.SourceCatalog);
        if(scoped)
        {
            var bound=catalog.SourceCatalog?.CharacterBindings.Where(p=>sources.Contains(p.Key)&&p.Value.Valid())
                .Select(p=>p.Value.DisplayName.Trim()).ToHashSet(StringComparer.Ordinal)??[];
            var body=string.Join("\n",sources);
            speakers=speakers.Where(s=>bound.Contains(s.Text)||sources.Contains(s.Text)||Mentions(body,s.Text));
        }
        return catalog.Entries.Where(e=>sources.Contains(e.Text))
            .Select(e=>ExperimentalRpgCatalog.Origin(e,"experimental-display-field")).Concat(speakers).ToArray();
    }
    internal static event Action<IReadOnlySet<string>,IReadOnlyList<string>>? SelectionReviewed;
    internal static event Action<IReadOnlyList<string>>? SendingPreparedGroup;
    internal sealed record Progress(int Total,int Ready,int Added,int Failed,string Status)
    {
        // The usable cache count is known only after terminology has been reconciled.
        internal bool CountingPending { get; init; }
    }
    internal sealed record Entry(string Translation,string? ReplacesHash=null,string? GlossaryStamp=null);
    internal sealed record Document(int Version,EmbeddedTextSyntax Syntax,Dictionary<string,Entry> Entries)
    {public TranslationReviewHistory.Entry? PendingReview {get;set;}}
    private static bool Unity(string engine)=>engine is "Unity Mono" or "Unity IL2CPP";
    internal static bool Supports(string engine)=>engine=="Unreal Engine"||Unity(engine)||engine is "Construct 2 / NW.js" or ConstructAssetBundle.Engine or "Defold" or "WOLF RPG Editor" or "RPG Maker XP" or "RPG Maker VX" or "RPG Maker VX Ace" or "RPG Maker MV" or "RPG Maker MZ" or "TyranoBuilder" or "TyranoScript" or "Visual Novel Maker" or "ChoiceScript";
    // Legacy game-specific plugins own different caches. Opening this shared
    // preparation view must not imply that those plugins can consume its output.
    internal static bool Supports(GameInfo game)=>OfflineTranslationCapabilities.Inspect(game).CanRead;
    internal static bool RegisteredReader(GameInfo game)=>game.AdapterId is "renpy" or "godot3" or "godot4" or "web-rpg" or "web-construct" or "web-construct2" or "web-gdevelop" or "web-tyrano" or "web-vnmaker" or "web-choicescript" or ElectronDialogueCatalog.Id
        ||game.Engine==CocosLabelCatalog.Engine&&WebGameAdapter.Detect(game.ExePath) is {Host:"Electron",Engine:"Cocos"}
        ||Supports(game.Engine)&&(!Unity(game.Engine)||game.AdapterId is "unity-mono" or "unity-il2cpp")||BenxStoryCatalog180.Supports(game)||OfflineResourceCatalog181.Supports(game)||VisionaireCatalog183.Supports(game);
    internal static EmbeddedTextSyntax Syntax(string engine)=>engine is "Ren’Py" or "Ren'Py"?EmbeddedTextSyntax.Renpy:engine is "Java" or "Source" or "Visionaire Studio"?EmbeddedTextSyntax.Resource:engine=="WOLF RPG Editor"?EmbeddedTextSyntax.Wolf:engine.StartsWith("RPG Maker ",StringComparison.Ordinal)?EmbeddedTextSyntax.Rpg:EmbeddedTextSyntax.Generic;
    internal static ExperimentalRpgCatalog.Result ReadCatalog(GameInfo game,ApiSettings settings,CancellationToken token,bool collect=false)
    {
        token.ThrowIfCancellationRequested();
        using var unitySyntax=Unity(game.Engine)?GameTranslationLiterals.ForGame(game.ExePath):null;
        var capability=OfflineTranslationCapabilities.Inspect(game);
        capability.RequireReadable();
        if(game.Engine=="Unreal Engine")
        {
            settings=ApiSettingsSnapshot.Copy(settings);
            settings.CatalogLanguageHint=UnrealPreparationCatalog.PreferredLocale(game.ExePath,settings);
        }
        var tracker=new GameSourceLanguageTracker(game.ExePath);
        if(tracker.LastDeclared)
        {
            settings=ApiSettingsSnapshot.Copy(settings);
            if(game.Engine!="Unreal Engine")settings.SourceLanguage=SourceLanguageMode.Auto;
            settings.CatalogLanguageHint=tracker.Locale;
        }
        // The catalogue may be cached across an update or a change to signed
        // resources. Use today's capability, even for a cached set of texts.
        var boundary=game.Engine=="GameMaker"?capability.Reason:
            OfflineResourceCatalog181.Supports(game)?ScenarioFilePatch.Hint(game)??OfflineResourceCatalog181.Boundary:null;
        var result=CatalogRead182.Read(game,settings,token,collect,()=>ReadCore182(game,settings,token,collect,boundary));
        return result with{GamePath=game.ExePath,Boundary=boundary??result.Boundary};
    }
    private static ExperimentalRpgCatalog.Result ReadCore182(GameInfo game,ApiSettings settings,CancellationToken token,bool collect,string? boundary)
    {
        token.ThrowIfCancellationRequested();
        if(game.Engine=="Defold")return DefoldTextCatalog.Read(game.ExePath,token);
        if(game.Engine=="WOLF RPG Editor")return WolfGameAdapter.DisplayBranches(WolfEngineCollection.Read(game.ExePath,token,collect),game.ExePath);
        if(Unity(game.Engine)&&!Supports(game))throw new IOException("此 Unity 游戏使用专用接入，未更改其译文缓存。请使用当前接入的翻译功能。");
        RpgTextCatalogResult read=game.AdapterId=="renpy"?RenpyOfflineCatalog.Read(game,settings,token):
            game.AdapterId is "godot3" or "godot4"?GodotOfflineCatalog.Read(game,settings,token):
            game.Engine=="Visionaire Studio"?VisionaireCatalog183.Read(game,token,settings.SourceLanguage,settings.CatalogLanguageHint,offlinePreparation:true):OfflineResourceCatalog181.Supports(game)?OfflineResourceCatalog181.Read(game,token,settings.SourceLanguage,settings.CatalogLanguageHint):
            game.Engine=="GameMaker"&&GameMakerEventText.Detect(game.ExePath)?ScenarioCatalog.Read(game,token,settings.SourceLanguage,settings.CatalogLanguageHint):
            game.Engine=="GameMaker"?GameMakerGameAdapter.ReadOfflineCatalog(game.ExePath,token,settings):
            game.Engine=="raylib"?BenxStoryCatalog180.Read(game.ExePath,token):
            game.Engine=="Unreal Engine"?UnrealPreparationCatalog.Read(game.ExePath,token,settings.CatalogLanguageHint,TranslationLanguagePolicy.Selected(settings)):
            game.Engine is "RPG Maker XP" or "RPG Maker VX" or "RPG Maker VX Ace"?RgssTextCatalog.Read(game.ExePath,token):
            Unity(game.Engine)?UnityEmbeddedCatalog.Read(game.ExePath,token,settings):
            game.AdapterId=="web-rpg"?WebTextCatalog.Read(game.ExePath,token,settings.SourceLanguage,settings.CatalogLanguageHint):
            game.Engine is "RPG Maker MV" or "RPG Maker MZ"?RpgTextCatalog.Read(game.ExePath,token,settings.SourceLanguage,preferredLanguage:settings.CatalogLanguageHint):
            WebTextCatalog.Read(game.ExePath,token,settings.SourceLanguage,settings.CatalogLanguageHint);
        if(game.Engine=="Visionaire Studio"&&read.Files==0&&read.Report?.Issues.FirstOrDefault(i=>i.Kind==CatalogIssueKind.Failed) is {} failure)
            throw new IOException(failure.Reason);
        if (game.Engine.StartsWith("RPG Maker MV", StringComparison.Ordinal) || game.Engine.StartsWith("RPG Maker MZ", StringComparison.Ordinal))
            read = RpgCharacterRoster.WithMessageNames(read, game.Engine.StartsWith("RPG Maker MZ", StringComparison.Ordinal));
        var selected=read.Texts.ToHashSet(StringComparer.Ordinal);
        // Reading is an explicit action. Persist its evidence even when the
        // user chooses not to send any of the extracted text for translation.
        if(CatalogScan182.Current?.ComparisonOnly!=true)TranslationOriginIndex.TrySave(game.ExePath,settings,read);
        var origins=(read.Origins??[]).Concat(read.Sources.Select(o=>new CatalogTextOrigin(o.Text,o.File,$"method:{o.MethodToken:x8}/il:{o.Offset:x4}",o.ContentHash,o.Kind,Container:o.ModuleId)))
            .Where(o=>selected.Contains(o.Text)).Distinct().ToArray();
        var located=origins.Select(o=>o.Text).ToHashSet(StringComparer.Ordinal);
        var entries=origins.Select(o=>new ExperimentalRpgCatalog.Entry(o.File,o.Location,o.Text){ContentHash=o.ContentHash,Kind=o.Kind,Encoding=o.Encoding,SchemaFile=o.SchemaFile,SchemaHash=o.SchemaHash,Context=o.Context,Language=o.Language})
            .Concat(read.Texts.Where(t=>!located.Contains(t)).Select(t=>new ExperimentalRpgCatalog.Entry("catalog","display",t))).ToArray();
        if(game.Engine=="Unreal Engine" && read.SkippedSourceTexts is {Count:>0} excluded)
            entries=entries.OrderBy(e=>excluded.Contains(e.Text)).ToArray();
        var issues=read.Report?.Issues??[];
        bool completed=read.Report?.Completed??read.ReadCompleted;
        ExperimentalRpgCatalog.FileResult[] files=[new("资源目录（汇总）","读取完成",read.Texts.Length,$"已读取 {read.Files:N0} 个相关文件；详细来源保留在原文字段记录中。"),
            ..issues.Select(i=>new ExperimentalRpgCatalog.FileResult(i.Source,i.Kind==CatalogIssueKind.Skipped?"已跳过":i.Kind==CatalogIssueKind.Limited?"达到限制":i.Kind==CatalogIssueKind.Failed?"解析失败":i.Kind==CatalogIssueKind.Incomplete?"范围有限":"格式未支持",0,i.Reason))];
        return new(game.Engine,entries,files,completed,boundary??(game.AdapterId=="renpy"?RenpyOfflineCatalog.Boundary:game.AdapterId is "godot3" or "godot4"?GodotOfflineCatalog.Boundary:VisionaireCatalog183.Supports(game)?VisionaireCatalog183.Boundary:game.Engine=="raylib"?BenxStoryCatalog180.Boundary:game.Engine==CocosLabelCatalog.Engine?"可读取文本并准备译文。游玩时可使用屏幕翻译。":"提取结果可整批预译；已保存译文在下次翻译启动时复用。")) { SourceCatalog=read };
    }
    internal static string PathFor(string exe,ApiSettings settings)=>Path.Combine(TranslationCacheReset.DirectoryFor(exe),RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl))+".prepared.json");
    internal static void Export(GameInfo game,string path,ExperimentalRpgCatalog.Result result,ApiSettings profile,IReadOnlyDictionary<string,string> cached)
    {
        OfflineTranslationCapabilities.Inspect(game).RequireReadable();
        GameMakerGameAdapter.RequireCurrentCatalog(game.ExePath,result,CancellationToken.None);
        Export(path,result,profile,cached);
    }
    internal static void Export(string path,ExperimentalRpgCatalog.Result result,ApiSettings profile,IReadOnlyDictionary<string,string> cached)
        =>PortableDataStorage.WriteJson(path,new{Version=1,result.Engine,result.Complete,result.Boundary,TargetLanguage=profile.TargetLanguage,
            Entries=result.Entries.Select(e=>new{e.File,e.Location,e.ContentHash,e.Kind,e.Encoding,e.Context,e.Text,Translation=cached.GetValueOrDefault(e.Text,"")}),result.Files});
    internal static string RolePathFor(string exe,ApiSettings settings)=>PathFor(exe,settings)+".dialogue-roles-v2.json";
    internal static bool SupportsSelection(GameInfo game)=>(!OfflineTranslationCapabilities.TracksMainResource(game.Engine)||Supports(game))&&
        (Supports(game)||EmbeddedGameAdapters.Handles(game))&&EmbeddedGameAdapters.TextSyntax(game)==Syntax(game.Engine);
    internal static async Task<Progress> PrepareSelectionAsync(GameInfo game,ApiSettings settings,IEnumerable<string> selected,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,Action<Progress>? progress=null,CancellationToken token=default)
    {
        if(!SupportsSelection(game))throw new IOException("此接入尚不支持离线补译，请在游戏翻译运行时重试。");
        var sources=selected.Distinct(StringComparer.Ordinal).Take(200).Where(s=>s.Length is >0 and <=6000&&!s.Contains('\0')).ToArray();
        token.ThrowIfCancellationRequested();
        var store=TranslationWorkspaceStore.For(game.ExePath,settings);
        // The explicit selection is retry authority, not a claim that an entire
        // extracted language pack is active. Human corrections remain excluded.
        var excluded=store.UserSkippedSources();
        sources=sources.Where(s=>!excluded.Contains(s)).ToArray();
        if(sources.Length>0)store.RequestRetry(sources);
        var read=new RpgTextCatalogResult(sources,0,[]){UnlocalizedSourceTexts=sources.ToHashSet(StringComparer.Ordinal),ReadCompleted=true};
        var catalog=new ExperimentalRpgCatalog.Result(game.Engine,sources.Select(s=>new ExperimentalRpgCatalog.Entry("selected-history","retry",s)).ToArray(),[],true,"Explicitly selected originals; no game launch or game-file writes."){SourceCatalog=read};
        return await PrepareAsync(game.ExePath,catalog,settings,translate,progress,token,
            gameTitle:sources.Any(text=>Mentions(text,game.Name))?game.Name:null);
    }
    internal static string CharacterPathFor(string exe,ApiSettings settings)=>PathFor(exe,settings)+".characters-v1.json";
    private static IReadOnlyDictionary<string,GameDialogueContext> RoleContexts(string exe,ExperimentalRpgCatalog.Result catalog,ApiSettings settings,TranslationWorkspaceStore store)
    {
        var contexts=new GameDialogueContexts();
        var profiles=GameCharacterProfiles.For(exe);var blocked=store.Issues().Select(i=>i.Source).ToHashSet(StringComparer.Ordinal);
        if(catalog.SourceCatalog is {} source){profiles.ObserveCatalog(source);contexts.ReadCatalog(source,settings,blocked);}
        var texts=catalog.Entries.Select(e=>e.Text).ToArray();
        return GameCharacterAgreement.Combine(profiles,settings,texts,contexts.ForSources(texts),blocked,allowCatalog:true);
    }
    private static Dictionary<string,string> WithPreparedRoles(string exe,ApiSettings settings,EmbeddedTextSyntax syntax,
        Dictionary<string,string> existing,IReadOnlyDictionary<string,GameDialogueContext> contexts,IReadOnlyDictionary<string,string> terms,RpgTextCatalogResult? catalog=null)
    {
        if(!GameDialogueRoles.Applies(settings)&&!GameCharacterProfiles.For(exe).HasManualGender)return existing;
        var native=GameDialogueRoleCache.Load(RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native).Path+".dialogue-roles-v2.json");
        var prepared=GameDialogueRoleCache.Load(RolePathFor(exe,settings));
        var characters=GameCharacterProfiles.For(exe);
        var characterNative=GameCharacterTranslationCache.Load(RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native).Path+".characters-v1.json");
        var characterPrepared=GameCharacterTranslationCache.Load(CharacterPathFor(exe,settings));
        var result=new Dictionary<string,string>(existing,StringComparer.Ordinal);
        foreach(var pair in contexts)
            if(!result.ContainsKey(pair.Key))
            {
                string text;
                bool found=pair.Value.Character is not null
                    ?characterNative.TryGet(pair.Key,pair.Value,settings,terms,out text,syntax)||characterPrepared.TryGet(pair.Key,pair.Value,settings,terms,out text,syntax)
                    :native.TryGet(pair.Key,pair.Value,settings,terms,out text,syntax)||prepared.TryGet(pair.Key,pair.Value,settings,terms,out text,syntax);
                if(!found&&pair.Value.Character is not null&&catalog?.DialogueContexts.TryGetValue(pair.Key,out var legacy)==true)
                    found=native.TryGet(pair.Key,legacy,settings,terms,out text,syntax)||prepared.TryGet(pair.Key,legacy,settings,terms,out text,syntax);
                if(found)result[pair.Key]=text;
            }
        foreach(string source in catalog?.Texts??[])
            if(!result.ContainsKey(source)&&(characterNative.TryRetained(source,characters,settings,terms,out var prior,syntax,allowCatalog:true)
                ||characterPrepared.TryRetained(source,characters,settings,terms,out prior,syntax,allowCatalog:true)))result[source]=prior;
        return result;
    }
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static Document? ReadDocument(string path)
    {
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length>64L*1024*1024)return null;
            var doc=JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
            if(doc is null||doc.Version!=1||doc.Syntax is not (EmbeddedTextSyntax.Generic or EmbeddedTextSyntax.Rpg or EmbeddedTextSyntax.Renpy or EmbeddedTextSyntax.Wolf or EmbeddedTextSyntax.Resource)||doc.Entries is null||doc.Entries.Count>MaxPreparedTexts
                ||doc.Entries.Any(p=>p.Value is null||!TranslationWorkspaceStore.Basic(p.Key,p.Value.Translation)
                    ||p.Value.ReplacesHash is {} hash&&(hash.Length!=64||hash.Any(c=>!Uri.IsHexDigit(c)))
                    ||p.Value.GlossaryStamp is {} stamp&&(stamp.Length!=64||stamp.Any(c=>!Uri.IsHexDigit(c)))))return null;
            return doc;
        }
        catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}catch(JsonException){return null;}
    }
    internal static Document? Read(string exe,ApiSettings settings)
    {
        string path=PathFor(exe,settings);var prepared=ReadDocument(path)??ReadDocument(path+".previous");
        if(prepared is null)return null;
        var store=TranslationWorkspaceStore.For(exe,settings);
        var current=TranslationLibrary.WithPacks(store.Snapshot(),settings);
        if(current.RemovedNames.Count==0)return prepared;
        var removed=AutomaticGlossaryRemovals.For(store,current);
        foreach(var (source,entry) in prepared.Entries)
            if(entry.GlossaryStamp is {} stamp&&removed.Explains(source,stamp,current))
                prepared.Entries[source]=entry with {GlossaryStamp=TranslationGlossary.Stamp(current.Terms,source)};
        return prepared;
    }
    internal static async Task Restore182Async(string exe,ApiSettings settings,CatalogVersions182.Revision version,long expectedRevision,string expectedPrepared,CancellationToken token)
    {
        string path=PathFor(exe,settings);var gate=jobs.GetOrAdd(path,_=>new(1,1));await gate.WaitAsync(token);
        try
        {
            string current=File.Exists(path)?File.ReadAllText(path):"";
            if(CatalogVersions182.PreparedStamp(exe,settings)!=expectedPrepared)throw new IOException("预译缓存在比较后已变化，请刷新后重试。");
            if(version.ContextCaches.Keys.Any(k=>!CatalogVersions182.ContextSuffixes.Contains(k)))throw new IOException("历史上下文缓存无效。");
            foreach(var value in version.ContextCaches.Values){using var parsed=JsonDocument.Parse(value);}
            var contextBefore=CatalogVersions182.ContextSuffixes.ToDictionary(s=>s,s=>File.Exists(path+s)?File.ReadAllText(path+s):null);
            Document restored=version.Prepared is null?new(1,Syntax(version.Engine),new(StringComparer.Ordinal)):
                JsonSerializer.Deserialize<Document>(version.Prepared)??throw new IOException("历史预译缓存无效。");
            if(restored.Version!=1||restored.Syntax!=Syntax(version.Engine)||restored.Entries is null||restored.Entries.Count>MaxPreparedTexts||restored.Entries.Any(p=>p.Value is null||!TranslationWorkspaceStore.Valid(p.Key,p.Value.Translation,restored.Syntax)))throw new IOException("历史预译缓存无法校验。");
            var store=TranslationWorkspaceStore.For(exe,settings);var before=store.Snapshot(true);
            if(before.Revision!=expectedRevision)throw new IOException("译文已变化，请刷新后重试。");
            token.ThrowIfCancellationRequested();
            // Persist the cache first; compensate if manual conflict/disk failure
            // prevents completing the operation. Current private files stay local.
            try
            {
                CatalogPersistence182.Write(path,restored);
                foreach(string suffix in CatalogVersions182.ContextSuffixes)
                {if(version.ContextCaches.TryGetValue(suffix,out var value))CatalogPersistence182.Write(path+suffix,JsonSerializer.Deserialize<JsonElement>(value));else if(File.Exists(path+suffix))File.Delete(path+suffix);}
                store.Restore182(version,expectedRevision,restored.Syntax);
            }
            catch
            {
                if(current.Length>0)CatalogPersistence182.Write(path,JsonSerializer.Deserialize<JsonElement>(current));else if(File.Exists(path))File.Delete(path);
                foreach(var p in contextBefore){if(p.Value is not null)CatalogPersistence182.Write(path+p.Key,JsonSerializer.Deserialize<JsonElement>(p.Value));else if(File.Exists(path+p.Key))File.Delete(path+p.Key);}
                throw;
            }
        }
        finally{gate.Release();}
    }
    internal static IReadOnlySet<string>? DecorationLiterals(Document? prepared)
        =>prepared?.Entries.Keys.Where(DisplayDecorationIndex.MayHaveDecoration).ToHashSet(StringComparer.Ordinal);

    internal static RpgTranslationCache.Loaded Merge(string exe,ApiSettings settings,RpgTranslationCache.Loaded local)
        =>Merge(exe,settings,local,null);
    internal static RpgTranslationCache.Loaded Merge(string exe,ApiSettings settings,RpgTranslationCache.Loaded local,RpgStartupChecks? checks)
    {
        var prepared=Read(exe,settings);if(prepared is null||prepared.Entries.Count==0)return local;
        var policy=TranslationLibrary.WithPacks(TranslationWorkspaceStore.For(exe,settings).Snapshot(),settings);
        var terms=policy.Terms;
        var receipts=TranslationGlossaryCache.Load(local.Path,local.Receipts);
        if(checks is not null&&(prepared.Syntax!=EmbeddedTextSyntax.Rpg||!checks.SameWorkspace(policy)))checks=null;
        checks?.Mark("prepared-read");
        checks?.CheckPrepared(prepared.Entries);
        bool Valid(string source,string value)=>TranslationWorkspaceStore.Valid(source,value,prepared.Syntax)&&
            (checks is null?AutomaticTranslationQuality.Displayable(source,value,settings,terms,prepared.Syntax):
             AutomaticTranslationQuality.Displayable(source,value,checks.Reason(source,value)));
        Dictionary<string,string>? changed=null;
        var preparedSources=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in prepared.Entries)
        {
            // Old sidecars cannot prove whether a now-removed glossary was used.
            // Keep their files, but never mint new proof for an unknown request.
            // New sidecars bind additions and removals to request-time mappings.
            if(p.Value.GlossaryStamp is not {} stamp||!TranslationGlossary.PreparedStampMatches(terms,p.Key,p.Value.Translation,settings.TargetLanguage,stamp))continue;
            var value=RpgLegacyParameters.Read(p.Key,p.Value.Translation,prepared.Syntax);
            if(!Valid(p.Key,value))continue;
            bool present=local.Entries.TryGetValue(p.Key,out var current);
            if(present&&current==value){preparedSources.Add(p.Key);receipts.Accept(p.Key,current!,terms);continue;}
            // Explicit retries may replace the exact old value they observed.
            // A subsequently changed native cache keeps priority.
            if(present&&!(prepared.Syntax==EmbeddedTextSyntax.Renpy&&RenpyTranslationText.HasContextualField(p.Key))&&Valid(p.Key,current!)&&(p.Value.ReplacesHash is null||Hash(current!)!=p.Value.ReplacesHash))continue;
            if(!present&&(changed?.Count??local.Entries.Count)>=MaxPreparedTexts)continue;
            changed??=new(local.Entries,StringComparer.Ordinal);changed[p.Key]=value;preparedSources.Add(p.Key);
            receipts.Accept(p.Key,value,terms);
        }
        return local with {PreparedSources=preparedSources,Entries=changed??local.Entries,NeedsSave=local.NeedsSave||changed is not null,Receipts=receipts.Snapshot(changed??local.Entries),PreparedLiterals=DecorationLiterals(prepared)};
    }
    internal static string[] Sources(ExperimentalRpgCatalog.Result catalog,ApiSettings settings,CancellationToken token=default,string requestedResourceLanguage="")
    {
        var policy=new EmbeddedSourceLanguagePolicy(settings,catalog.GamePath);var syntax=Syntax(catalog.Engine);
        var read=catalog.SourceCatalog;
        if(read is not null){policy.StandaloneDialogue=read.StandaloneDialogue;policy.Tracker.ObserveConfiguration(read.ConfiguredSourceLocale);policy.SelectCatalog(read.Texts,read.SelectedLanguage);}
        var branches=new CatalogLanguageBranches(read?.LanguageBranches??CatalogLanguageBranches.FromEntries(catalog.Entries));
        // Only a choice made in the offline tool can authorize the reader's matching
        // language pack. A scan's default locale is not evidence of a user choice.
        string offlineLocale = "";
        if (read != null && requestedResourceLanguage.Length > 0 &&
            requestedResourceLanguage.Equals(read.SelectedLanguage, StringComparison.OrdinalIgnoreCase) &&
            read.AvailableLanguages.Contains(requestedResourceLanguage, StringComparer.OrdinalIgnoreCase))
        {
            var allowedLanguages = TranslationLanguagePolicy.Selected(settings);
            if (allowedLanguages.Length == 0 || allowedLanguages.Contains(TranslationLanguagePolicy.Canonical(requestedResourceLanguage)))
                offlineLocale = read.SelectedLanguage;
        }
        string confirmed=CatalogConfirmedLanguage.Manual(catalog.GamePath);
        string sole=CatalogConfirmedLanguage.Sole(read);
        string initialTable=read!=null && read.DefaultTableLocale.Length>0 &&
            read.SelectedLanguage==read.DefaultTableLocale && requestedResourceLanguage.Length==0 &&
            settings.SourceLanguage==SourceLanguageMode.Auto && TranslationLanguagePolicy.Selected(settings).Length==0
            ? read.DefaultTableLocale : "";
        var witnessed=new VisibleResourcePacks(catalog.GamePath);
        if(read is not null){witnessed.Add(read);witnessed.ReadPrevious();}
        var nativeMissing=GameNativeLocalization.Missing(catalog.GamePath,settings,read);
        var menuOptions=LanguageOptionNames.VerifiedOptions(read?.Origins??[]);
        var unrealChoices=TranslationLanguagePolicy.Selected(settings).Append(settings.CatalogLanguageHint)
            .Select(GameSourceLanguageTracker.CanonicalLocale).Where(s=>s.Length>0).ToHashSet(StringComparer.Ordinal);
        var unrealPackSources=catalog.Engine=="Unreal Engine"&&unrealChoices.Count>0&&read!=null
            ?read.Origins.Where(o=>o.Kind is ("unreal-native-locres" or "unreal-localized-locres")&&
                unrealChoices.Contains(GameSourceLanguageTracker.CanonicalLocale(o.Language))&&read.UnlocalizedSourceTexts?.Contains(o.Text)==true)
                .Select(o=>o.Text).ToHashSet(StringComparer.Ordinal):null;
        bool Allowed(string text)
        {
            if(menuOptions.Contains(text))return false;
            if(nativeMissing is not null)return nativeMissing.Contains(text)&&policy.AllowsSelectedText(text);
            string witnessedLocale = witnessed.LocaleFor(text);
            string knownLocale = policy.Tracker.LastDeclared || policy.Tracker.LiveLocale.Length>0 ? policy.Tracker.Locale : witnessedLocale;
            string activeLocale = offlineLocale.Length>0 ? offlineLocale : knownLocale.Length>0 ? knownLocale : confirmed.Length>0 ? confirmed : sole;
            bool initial=activeLocale.Length==0 && initialTable.Length>0 && read?.TrustedSourceTexts?.Contains(text)==true;
            if(initial)activeLocale=initialTable;
            if (!branches.Allows(text, activeLocale)) return false;
            if (read == null) return policy.AllowsCatalog(text);
            if (!policy.AllowsSelectedText(text) && !(unrealPackSources?.Contains(text)==true && policy.AllowsVisibleText(text))) return false;
            if(initial || activeLocale.Length>0 && branches.Contains(text))return true;
            bool trusted = read.TrustedSourceTexts?.Contains(text) == true;
            if (offlineLocale.Length > 0 && trusted || witnessedLocale.Length > 0 && witnessedLocale == GameSourceLanguageTracker.CanonicalLocale(activeLocale) ||
                trusted && knownLocale.Length>0 && knownLocale==GameSourceLanguageTracker.CanonicalLocale(read.SelectedLanguage))return true;
            return read.UnlocalizedSourceTexts?.Contains(text) == true ||
                trusted && policy.AllowsSelectedResource(text, read.SelectedLanguage, trusted) ||
                policy.AllowsActiveCatalog(text, trusted) || policy.AllowsScriptCatalog(text, read.ScriptSourceLanguage) ||
                policy.AllowsReadAhead(text,activeLocale,read.ScriptSourceLanguage);
        }
        // Classify each unique original once while retaining all source occurrences.
        return catalog.Entries.Select(e=>e.Text).Distinct(StringComparer.Ordinal).Where(t=>
        {token.ThrowIfCancellationRequested();return t.Length is >0 and <=6000&&!t.Contains('\0')&&!GameBrandNames.Keep(t,settings)&&!GameResourcePath.IsProgram(t)&&!GameResourcePath.IsFile(t)&&read?.SkippedSourceTexts?.Contains(t)!=true&&Allowed(t)&&RpgTranslationText.HasTranslatableText(t,syntax);}).ToArray();
    }
    internal static bool NeedsPreparation(string exe,ExperimentalRpgCatalog.Result catalog,ApiSettings settings)
        =>PendingSources(exe,catalog,settings).Any();
    internal static IEnumerable<string> PendingSources(string exe,ExperimentalRpgCatalog.Result catalog,ApiSettings settings,CancellationToken token=default)
    {
        settings=ApiSettingsSnapshot.Copy(settings);
        settings.RequestSkillHints=Syntax(catalog.Engine)==EmbeddedTextSyntax.Rpg?SkillLabelContext.Read(catalog.SourceCatalog):null;
        var syntax=Syntax(catalog.Engine);var existing=RpgTranslationCache.EffectiveForLocale(exe,settings,syntax,activeSourceLocale:catalog.SourceCatalog?.ConfiguredSourceLocale);
        var store=TranslationWorkspaceStore.For(exe,settings);var document=TranslationLibrary.WithPacks(store.Snapshot(),settings);
        existing=WithPreparedRoles(exe,settings,syntax,existing,RoleContexts(exe,catalog,settings,store),document.Terms,catalog.SourceCatalog);
        return Sources(catalog,settings,token).Where(t=>
        {
            token.ThrowIfCancellationRequested();
            return !existing.TryGetValue(t,out var value)||TranslationWorkspaceStore.Manual(document,t,syntax) is null&&
                (!AutomaticTranslationQuality.Valid(t,value,settings,document.Terms,syntax)||document.Requests.ContainsKey(t));
        });
    }
    internal static Task<Progress> PrepareAsync(string exe,ExperimentalRpgCatalog.Result catalog,ApiSettings source,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,Action<Progress>? progress=null,CancellationToken token=default,
        IReadOnlySet<string>? selectedSourceHashes=null,EditionPreparationScope? editionScope=null,string requestedResourceLanguage="",EditionPlayback? playback=null,string? gameTitle=null)=>
        PrepareWithChoiceRetryAsync(exe,catalog,source,translate,progress,token,selectedSourceHashes,editionScope,requestedResourceLanguage,playback,gameTitle);
    internal static async Task<Progress> PrepareWithChoiceRetryAsync(string exe,ExperimentalRpgCatalog.Result catalog,ApiSettings source,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,Action<Progress>? progress=null,CancellationToken token=default,
        IReadOnlySet<string>? selectedSourceHashes=null,EditionPreparationScope? editionScope=null,string requestedResourceLanguage="",EditionPlayback? playback=null,string? gameTitle=null,bool retryChoices=false,
        WeakReference<RpgTranslationSession>? runtimeSelection=null)
    {
        OfflineTranslationCapabilities.RequireResource(exe,catalog.Engine);
        // Standalone books use the same preparation pipeline but have no executable.
        bool canShowInGame=exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && File.Exists(exe)
            && GameCapabilities.EmbeddedTranslation(GameDetector.Detect(exe));
        string savedStatus=canShowInGame?"译文已保存；下次翻译启动将优先复用。":"译文已保存，可在本页查看或导出；尚未接入此游戏的内嵌显示。";
        var settings=source.TextProfileName.Length>0?MixedGameTranslation.ForGame(exe,source,source.TextProfileId,source.TextProfileName,true):ApiSettingsSnapshot.Copy(source);
        if(source.TranslationEditionId.Length>0&&settings.TranslationEditionId!=source.TranslationEditionId)
            throw new IOException("当前译文文本已更改，请重新开始预译。");
        if(GameNativeLocalization.OnlyVisible(exe,settings,catalog.SourceCatalog))
            return new(0,0,0,0,GameNativeLocalization.Notice(settings.TargetLanguage));
        var tracker=new GameSourceLanguageTracker(exe);
        tracker.ObserveConfiguration(catalog.SourceCatalog?.ConfiguredSourceLocale);
        string activeLocale=tracker.LiveLocale.Length>0||tracker.LastDeclared?tracker.Locale:"";
        if(activeLocale.Length>0)
        {
            if(settings.TranslationStorageKey.Length==0)settings.TranslationStorageKey=RpgTranslationCache.Id(settings,RpgTranslationCache.Endpoint(settings.ApiUrl));
            settings.SourceLanguage=SourceLanguageMode.Auto;
        }
        var localeTranslations=SourceLocaleTranslations.For(exe,settings);localeTranslations.Begin(activeLocale);
        TranslationVersionLinks.CatchUp(exe,settings);
        using var renpyScope=RenpyTranslationText.ForGame(exe);
        using var wolfScope=GameTranslationLiterals.ForGame(exe);
        using var bounds=FixedMessageBounds.Use(FixedMessageBounds.Discover(exe,catalog));
        using var writing=MixedGameTranslation.Preparing(exe,settings);
        string path=PathFor(exe,settings);var gate=jobs.GetOrAdd(path,_=>new(1,1));
        using var enhancementLifetime=CharacterGenderEnhancementPolicy.Link(settings,token);
        token=enhancementLifetime.Token;
        await gate.WaitAsync(token);
        try
        {
            OfflineTranslationCapabilities.RequireResource(exe,catalog.Engine);
            GameMakerGameAdapter.RequireCurrentCatalog(exe,catalog,token);
            settings.RequestSkillHints=Syntax(catalog.Engine)==EmbeddedTextSyntax.Rpg?SkillLabelContext.Read(catalog.SourceCatalog):null;
            var syntax=Syntax(catalog.Engine);string[] sources=Sources(catalog,settings,token,requestedResourceLanguage);
            if(editionScope is not null)
            {
                sources=MixedGameTranslation.Scope(catalog,settings,editionScope.SourceFilter,token);
                if(MixedGameTranslation.ScopeDigest(sources)!=editionScope.SourceDigest)
                    throw new IOException("已确认的原文范围发生变化，请重新预览并确认预译。");
                if(editionScope.EditionId!=settings.TranslationEditionId)throw new IOException("预译任务的文本已变更。");
            }
            var catalogueSources=sources;
            var decorationIndex=new DisplayDecorationIndex(catalog.SourceCatalog?.Texts??catalogueSources);
            if(!catalog.Complete)
                decorationIndex.UsePreparedLiterals(DecorationLiterals(Read(exe,settings)));
            if(selectedSourceHashes is not null)
            {
                if(catalog.Engine=="Unreal Engine")
                    sources=sources.Concat(UnrealMenuVariants.Read(exe,settings,token).Select(e=>e.Text)).Distinct(StringComparer.Ordinal).ToArray();
                sources=sources.Concat(catalog.Entries.Select(e=>e.Text).Where(t=>GameBrandNames.Whole(t)&&!GameBrandNames.Keep(t,settings)))
                    .Distinct(StringComparer.Ordinal).ToArray();
                sources=sources.Where(text=>selectedSourceHashes.Contains(CatalogPersistence182.Hash(text))).ToArray();
                if(sources.Length<selectedSourceHashes.Count&&runtimeSelection is not null&&
                    runtimeSelection.TryGetTarget(out var live)&&editionScope is null)
                {
                    var recent=live.VisibleForSelection(exe,settings);
                    var extra=RuntimeCatalogSelection.Additional(catalog,settings,recent,TranslationWorkspaceStore.For(exe,settings),token);
                    sources=sources.Concat(extra.Where(s=>selectedSourceHashes.Contains(CatalogPersistence182.Hash(s))))
                        .Distinct(StringComparer.Ordinal).ToArray();
                }
                if(sources.Length==0 || sources.Length!=selectedSourceHashes.Count)
                    throw new IOException(UiLanguage.Text("部分所选原文或方案已变化，请重新读取并选择。"));
                var eligible=catalogueSources.ToHashSet(StringComparer.Ordinal);
                var owners=sources.Select(s=>decorationIndex.Find(s)?.Source).OfType<string>().Where(eligible.Contains);
                sources=sources.Concat(owners).Distinct(StringComparer.Ordinal).ToArray();
            }
            token.ThrowIfCancellationRequested();
            TranslationOriginIndex.TrySave(exe,settings,catalog.SourceCatalog??new(catalog.Entries.Select(e=>e.Text).Distinct(StringComparer.Ordinal).ToArray(),catalog.Files.Length,[]){
                Origins=catalog.Entries.Select(e=>ExperimentalRpgCatalog.Origin(e,"experimental-display-field")).ToArray(),
                ReadCompleted=catalog.Complete,Report=new(catalog.Complete,[])});
            var excluded=TranslationWorkspaceStore.For(exe,settings).UserSkippedSources();
            if(excluded.Count>0)sources=sources.Where(s=>!excluded.Contains(s)).ToArray();
            if(sources.Length==0) return new(0,0,0,0,"当前来源与语言设置下没有可预译原文，请查看文本与诊断。");
            var store=TranslationWorkspaceStore.For(exe,settings);await store.FollowPeoplePreference(settings,syntax);var document=TranslationLibrary.WithPacks(store.Snapshot(),settings);
            var terminology=GameTerminology.For(store);
            var acceptedSources=sources.ToHashSet(StringComparer.Ordinal);
            bool scoped=selectedSourceHashes is not null||editionScope is {SourceFilter.Length:>0}||requestedResourceLanguage.Length>0;
            // Even the first preparation may be a selection. Keep the full catalogue
            // for provenance, but charge only for terms needed by these lines.
            var beforeCleanup=store.Snapshot();
            var vocabulary=ReviewOrigins(catalog,acceptedSources,scoped);
            if(string.IsNullOrWhiteSpace(gameTitle))
            {
                // Headless preparation can have no library row. Require the exact
                // metadata title as both a label and a separately visible mention.
                var candidate=GameWindowNames.Fallback(exe,null);
                if(CatalogueNameReview.Good(candidate)&&acceptedSources.Contains(candidate)&&
                    sources.Any(s=>s!=candidate&&Mentions(CatalogueNameReview.VisibleNameEvidence(s,syntax),candidate)))
                    gameTitle=candidate;
            }
            if(scoped && gameTitle is {Length:>0} && !sources.Any(s=>Mentions(s,gameTitle)))gameTitle=null;
            terminology.Observe(sources,vocabulary);
            terminology.RejectOrdinary(exe,sources,syntax,!scoped);
            var afterCleanup=store.Snapshot();
            ReconcilePrepared(exe,settings,new Dictionary<string,RevisionPair>(),beforeCleanup,afterCleanup,refreshSavedNames:true);
            document=store.Snapshot();
            var existing=RpgTranslationCache.EffectiveForLocale(exe,settings,syntax,unreal:catalog.Engine=="Unreal Engine",activeSourceLocale:activeLocale);
            if(!scoped){
                CatalogueNameReview.MergeCollectedAliases(store,exe,existing,syntax);
                document=store.Snapshot(true);
            }
            if(!scoped){
                await GameTermContextReview.ReviewSaved(exe,settings,syntax,translate,token);
                document=store.Snapshot(true);
                existing=RpgTranslationCache.EffectiveForLocale(exe,settings,syntax,activeSourceLocale:activeLocale);
            }
            var previousDocument=document;
            var previousExisting=new Dictionary<string,string>(existing,StringComparer.Ordinal);
            var verified=existing.Where(p=>(!scoped||acceptedSources.Contains(p.Key))&&!document.Manual.ContainsKey(p.Key)&&!document.Requests.ContainsKey(p.Key)
                &&AutomaticTranslationQuality.Valid(p.Key,p.Value,settings,document.Terms,syntax)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
            // Reuse exact verified names before starting their separate provider
            // work. Cached dialogue is never parsed into a name translation.
            using var terminologyOwnership=terminology.OwnSources(settings);
            var branchSources=(catalog.SourceCatalog?.LanguageBranches??CatalogLanguageBranches.FromEntries(catalog.Entries)).Select(b=>b.Source);
            terminologyOwnership.Add(scoped?branchSources.Where(acceptedSources.Contains):branchSources);
            terminologyOwnership.Add(verified.Keys);
            var reviewedPages=new PreparedNameReview.EmptyPages(path,syntax,gameTitle,activeLocale);
            if (sources.Length>0)
            {
                var reviewed=await PreparedNameReview.Run(path,sources,vocabulary,existing,document,settings,
                    translate,token,terminology.SkippedSources(),syntax,gameTitle,activeLocale,reviewedPages);
                var prior=document;
                if(reviewed.Count>0 && existing.Count>0) TranslationReviewBackup.Create(exe);
                terminology.AdoptReviewed(reviewed);
                document=store.Snapshot(true);
                var aliases=TranslationNameBody.Known(store,document);
                var names=document.Terms.Select(p=>new CatalogueNameReview.Spellings(p.Key,document.NameKinds.GetValueOrDefault(p.Key)??"自定义",p.Value,aliases[p.Key]));
                var pendingNames=new HashSet<string>();
                var corrections=CatalogueNameReview.Corrections(existing.Where(p=>(!scoped||acceptedSources.Contains(p.Key))&&!document.Manual.ContainsKey(p.Key)).ToDictionary(StringComparer.Ordinal),names,syntax,pendingNames,store,settings.TargetLanguage);
                CatalogueNameReview.RecordUncertain(store,pendingNames);
                if(!TranslationReviewHistory.WithinAutomaticLimit(store,"自动统一正文译名",corrections.Keys))corrections.Clear();
                if(corrections.Count>0)TranslationReviewBackup.Create(exe);
                ReconcilePrepared(exe,settings,corrections,prior,document,"自动复查 · 统一人名");
                foreach(var pair in corrections)verified.Remove(pair.Key);
            }
            terminology.ReuseVerifiedTranslations(settings,verified,document,syntax,token);
            progress?.Invoke(new(sources.Length,0,0,0,"正在统一人物、地点和物品等名称…"){CountingPending=true});
            // A scoped job may reuse known terms, but cannot request translations for the project's other names.
            if(!scoped)
                await terminology.PrepareAsync(exe,syntax,settings,(prompt,profile,ct)=>TranslationFlightPool.Shared.Request(translate,prompt,profile,ct),token,reviewedPages,automatic:false);
            CharacterGenderEnhancementPolicy.ThrowIfRevoked(settings);
            token.ThrowIfCancellationRequested();
            document=store.Snapshot();
            existing=RpgTranslationCache.Effective(exe,settings,syntax);
            var adopted=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var pair in previousExisting)
                if(verified.ContainsKey(pair.Key)&&terminology.CanRebaseExact(pair.Key,pair.Value,settings,previousDocument,document,syntax))adopted[pair.Key]=pair.Value;
            // The name request has already returned this exact source under the
            // same profile. Persist it once into the ordinary prepared cache so
            // the following body batches and the next process reuse its receipt.
            foreach(var pair in terminology.PreparedTranslations(settings,sources,document))
                if(!existing.ContainsKey(pair.Key)&&!previousExisting.ContainsKey(pair.Key)
                    &&AutomaticTranslationQuality.Valid(pair.Key,pair.Value,settings,document.Terms,syntax))adopted[pair.Key]=pair.Value;
            if(adopted.Count>0)
            {
                token.ThrowIfCancellationRequested();
                if(!PortableDataStorage.Same(path,PathFor(exe,settings)))throw new OperationCanceledException("机器译文已重置，停止保存此前的准备结果。");
                Save(exe,settings,syntax,adopted,adopted.Keys.ToDictionary(s=>s,s=>(string?)null,StringComparer.Ordinal),path,document.Terms);
                existing=RpgTranslationCache.Effective(exe,settings,syntax);
            }
            var roleContexts=RoleContexts(exe,catalog,settings,store);
            var choiceGroups=GameChoiceGroup.FromCatalog(catalog.SourceCatalog?.Origins??[],GameChoiceGroup.SendsPrevious(settings));
            var preparedChoices=GameDialogueContextCache.Load(path+".choice-context-v1.json");
            // Build the immutable source index once. Only the current batch's
            // choices need refreshing while a large catalogue is translated.
            var legacyCatalogContexts=new GameDialogueContexts();
            var contextBlocked=store.Issues().Select(i=>i.Source).ToHashSet(StringComparer.Ordinal);
            if(catalog.SourceCatalog is {} originalCatalog)legacyCatalogContexts.ReadCatalog(originalCatalog,settings,contextBlocked);
            var characterProfiles=GameCharacterProfiles.For(exe);
            existing=WithPreparedRoles(exe,settings,syntax,existing,roleContexts,document.Terms,catalog.SourceCatalog);
            foreach(var (option,group) in choiceGroups)
                if(group.RequestContext(settings) is {} context&&preparedChoices.TryGet(option,context,settings,document.Terms,out var choiceText,syntax))
                    existing[option]=choiceText;
            if(selectedSourceHashes is not null&&catalog.Engine=="Unreal Engine")
                foreach(var pair in RpgTranslationCache.Effective(exe,settings,syntax,display:true,unreal:true))
                    if(acceptedSources.Contains(pair.Key))existing.TryAdd(pair.Key,pair.Value);
            var preparedNames=Read(exe,settings);
            var readySources=sources.Where(t=>existing.TryGetValue(t,out var value)&&
                (TranslationWorkspaceStore.Manual(document,t,syntax) is not null||AutomaticTranslationQuality.Valid(t,value,settings,document.Terms,syntax) ||
                preparedNames?.Entries.GetValueOrDefault(t)?.Translation==value&&AutomaticTranslationQuality.Reason(t,value,settings,document.Terms,syntax)=="term-mismatch")).ToHashSet(StringComparer.Ordinal);
            if(retryChoices&&selectedSourceHashes is not null&&GameChoiceGroup.SendsPrevious(settings))
                foreach(var text in sources)
                    if(choiceGroups.GetValueOrDefault(text)?.Context(true) is {} context&&TranslationWorkspaceStore.Manual(document,text,syntax) is null
                        &&!preparedChoices.TryGet(text,context,settings,document.Terms,out _,syntax))readySources.Remove(text);
            string[] pending=sources.Where(t=>(!readySources.Contains(t)||selectedSourceHashes is null&&document.Requests.ContainsKey(t)&&TranslationWorkspaceStore.Manual(document,t,syntax) is null)).ToArray();
            // Process authored sentences before their display variants, so preparing both incurs one request.
            if(syntax==EmbeddedTextSyntax.Wolf&&catalog.SourceCatalog is {} wolf)
            {
                var pictures=WolfGameAdapter.PictureSources(wolf.Origins);
                if(pictures.Count>0)pending=pending.OrderByDescending(pictures.Contains).ToArray();
            }
            pending=pending.OrderBy(s=>decorationIndex.Find(s)==null?0:1).ToArray();
            var requestBudget=new TranslationRequestBudget();
            var issuesAtStart=store.Issues();
            requestBudget.Attach(store,settings,syntax,activeLocale,issuesAtStart,document.Terms);
            if(selectedSourceHashes is {Count:>0})foreach(string s in pending)requestBudget.RetryFailed(s);
            int held=0;
            pending=pending.Where(s=>{
                if(requestBudget.Blocked(s,false)==null)return true;
                held++;return false;
            }).ToArray();
            var refused=issuesAtStart.Where(i=>i.Code=="provider-refusal").Select(i=>i.Source).ToHashSet(StringComparer.Ordinal);
            // A selected-source job is an explicit retry. Whole-game preparation leaves
            // recorded refusals alone so restarts do not repeatedly bill the same request.
            if(selectedSourceHashes is {Count:>0})refused.ExceptWith(sources);
            int refusedHeld=pending.Count(refused.Contains);
            pending=pending.Where(s=>!refused.Contains(s)).ToArray();
            var overwrites=pending.Where(t=>previousExisting.ContainsKey(t)||preparedNames?.Entries.ContainsKey(t)==true).ToHashSet(StringComparer.Ordinal);
            bool holdOverwrites=!retryChoices&&!TranslationReviewHistory.WithinAutomaticLimit(store,"复查已有译文",overwrites);
            if(holdOverwrites)
                pending=pending.Where(t=>!overwrites.Contains(t)).ToArray();
            var remaining=pending.ToHashSet(StringComparer.Ordinal);
            var fieldFamilies=new TranslationFieldFormats{Language=settings.TargetLanguage};
            fieldFamilies.ManualExamples=document.Manual;
            fieldFamilies.ProtectedWords=UntranslatedGameWords.Exclusions(store,document,characterProfiles,catalog.SourceCatalog);
            foreach(string key in existing.Keys)fieldFamilies.Add(key);
            SelectionReviewed?.Invoke(readySources,pending);
            int ready=readySources.Count,added=0,failed=refusedHeld+held,consecutiveFailures=0;
            async Task FinishNames()
            {
                try
                {
                    if(scoped)return;
                    CatalogueNameReview.Finish(exe,settings,syntax,token);
                    await GameTermContextReview.ReviewSaved(exe,settings,syntax,translate,token);
                }
                catch(Exception e) when(e is not OperationCanceledException)
                { AppLog.Write("game-name-review",SafeDiagnosticOutput.ExceptionSummary(e)); }
            }
            var throttle=new CatalogApiDispatch(FreeTranslationProfiles.IsFree(settings.TranslationProviderKind));
            var batchPolicy=GameBatchPolicy.For(settings);
            Progress Report(string status){var p=new Progress(sources.Length,ready,added,failed,status+(throttle.Slowed && status!=UiLanguage.Text("服务限流，已放慢。")?" "+UiLanguage.Text("服务限流，已放慢。"):"")+(ApiBatchStream.Disabled(settings)?" "+UiLanguage.Text(ApiBatchStream.FallbackStatus):"")+(holdOverwrites?$" 另有 {overwrites.Count} 条已有译文待确认。":"")+(held>0?$" {held} 条暂停自动重试，可选中后重试。":"")+(refusedHeld>0?$" {refusedHeld} 条已拒答，未再发送。":""));progress?.Invoke(p);return p;}
            Report("已有译文已读取。");if(pending.Length==0)await FinishNames();
            if(pending.Length==0)return Report(savedStatus);
            if(!ApiConnectionPolicy.IsConfigured(settings))throw new IOException("请先在游戏页面选择并配置翻译方案，再准备译文。");
            var single=ApiSettingsSnapshot.Copy(settings);var batch=ApiSettingsSnapshot.Copy(settings);RpgTranslationPrompts.Configure(settings,single,batch);
            single.RequestDialogueCharacters=batch.RequestDialogueCharacters=catalog.SourceCatalog?.StandaloneDialogue;
            if(TargetNameGrammar.Language(settings.TargetLanguage)=="ko")
                single.RequestActorNames=batch.RequestActorNames=catalog.SourceCatalog?.FixedActorNames;
            single=SourceLocaleTranslations.ForRequest(single,activeLocale);batch=SourceLocaleTranslations.ForRequest(batch,activeLocale);
            var retried=new HashSet<string>(StringComparer.Ordinal);
            var running=new List<Task<Action>>();
            var checkpoints=System.Threading.Channels.Channel.CreateUnbounded<Action>(
                new System.Threading.Channels.UnboundedChannelOptions{SingleReader=true});
            Task<bool>? nextCheckpoint=null;
            string? stopReason=null;
            async Task Collect()
            {
                var completion=Task.WhenAny(running);
                if(settings.StreamBatches && !throttle.Free)
                {
                    nextCheckpoint??=checkpoints.Reader.WaitToReadAsync().AsTask();
                    await Task.WhenAny(completion,nextCheckpoint);
                    while(checkpoints.Reader.TryRead(out var save))save();
                    if(nextCheckpoint.IsCompleted)nextCheckpoint=null;
                    if(!completion.IsCompleted)return;
                }
                var done=await completion;
                running.Remove(done);
                (await done)();
            }
            try
            {
                for(int index=0;index<pending.Length || running.Count>0;)
                {
                    while(running.Count>=throttle.Width)await Collect();
                    if(stopReason!=null)break;
                    if(index>=pending.Length)
                    {
                        if(running.Count==0)break;
                        await Collect();
                        continue;
                    }
                    await throttle.Wait(token,selectedInGame:selectedSourceHashes is not null&&runtimeSelection is not null);
                    token.ThrowIfCancellationRequested();var group=new List<string>();int chars=0;
                    if(!PortableDataStorage.Same(path,PathFor(exe,settings)))throw new OperationCanceledException("机器译文已重置，停止保存此前的准备结果。");
                    // Keep choices together when possible. The requested limit
                    // applies to option texts too; each subset keeps its context.
                    while(index<pending.Length&&!remaining.Contains(pending[index]))index++;
                    if(index>=pending.Length)continue;
                    var choice=choiceGroups.GetValueOrDefault(pending[index]);
                    if(choice is not null)
                    {
                        foreach(string option in choice.Options)
                        {
                            if(!ReferenceEquals(choiceGroups.GetValueOrDefault(option),choice)||!remaining.Contains(option))continue;
                            if(!batchPolicy.Fits(group.Count,chars,option))break;
                            remaining.Remove(option);group.Add(option);chars+=GameBatchPolicy.Weight(option);
                        }
                        if(!remaining.Contains(pending[index]))index++;
                        else if(group.Count==0){group.Add(pending[index]);remaining.Remove(pending[index++]);}
                    }
                    while(choice is null&&index<pending.Length&&group.Count<batchPolicy.Limit)
                    {
                        if(!remaining.Contains(pending[index])){index++;continue;}
                        if(group.Count>0&&choiceGroups.ContainsKey(pending[index]))break;
                        if(group.Count>0&&decorationIndex.Find(pending[index]) is {} pendingAlias&&group.Contains(pendingAlias.Source))break;
                        if(!batchPolicy.Fits(group.Count,chars,pending[index]))break;
                        string text=pending[index++];remaining.Remove(text);group.Add(text);chars+=GameBatchPolicy.Weight(text);
                    }
                    if(group.Any(t=>decorationIndex.Find(t)!=null))
                        while(running.Count>0)await Collect();
                    if(stopReason!=null)break;
                    Report($"正在准备译文：{ready:N0} / {sources.Length:N0}。");
                    var snapshot=store.Snapshot();
                    foreach(string text in group.Where(t=>TranslationWorkspaceStore.Manual(snapshot,t,syntax) is not null).ToArray())
                    {group.Remove(text);if(readySources.Add(text))ready++;}
                    if(group.Count==0)continue;
                    var requestTokens=group.ToDictionary(t=>t,t=>snapshot.Requests.GetValueOrDefault(t,""),StringComparer.Ordinal);
                    var native=RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native);
                    var replaced=group.ToDictionary(t=>t,t=>native.Entries.TryGetValue(t,out var value)?Hash(value):null,StringComparer.Ordinal);
                    var prompts=TranslationWorkspaceStore.WithTerms(snapshot,group.ToArray(),single,batch,syntax);
                    var requestTerms=snapshot.Terms;
                    var groupContexts=GameCharacterAgreement.Combine(characterProfiles,settings,group,legacyCatalogContexts.ForSources(group),contextBlocked,allowCatalog:true);
                    groupContexts=GameChoiceGroup.Attach(groupContexts,group,choice,settings);
                    var derived=new Dictionary<string,string>(StringComparer.Ordinal);
                    foreach(string shown in group)
                        if(decorationIndex.Find(shown) is {} alias)
                        {
                            var whole=TranslationWorkspaceStore.Manual(snapshot,alias.Source,syntax)??existing.GetValueOrDefault(alias.Source);
                            if(!string.IsNullOrEmpty(whole))derived[shown]=alias.Render(whole);
                        }
                    string? FamilyOwner(string owner)
                    {
                        if(snapshot.Requests.ContainsKey(owner)||contextBlocked.Contains(owner))return null;
                        var manual=TranslationWorkspaceStore.Manual(snapshot,owner,syntax);
                        if(manual!=null)return manual;
                        return existing.TryGetValue(owner,out var value)&&AutomaticTranslationQuality.Valid(owner,value,settings,snapshot.Terms,syntax)?value:null;
                    }
                    foreach(string shown in group)
                            if(!derived.ContainsKey(shown)&&!overwrites.Contains(shown)&&!groupContexts.ContainsKey(shown)&&
                                !snapshot.Requests.ContainsKey(shown)&&(settings.PreserveNumbers&&fieldFamilies.TryFamily(shown,FamilyOwner,snapshot.Manual,out var assembled)
                                    || fieldFamilies.TryLabelName(shown,FamilyOwner,snapshot.Manual,out assembled)))
                                derived[shown]=assembled;
                    var send=group.Where(t=>!derived.ContainsKey(t)).ToArray();
                    var wordReferences=send.SelectMany(s=>UntranslatedGameWords.References(s,FamilyOwner,fieldFamilies.ProtectedWords))
                        .GroupBy(p=>p.Key,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First().Value,StringComparer.Ordinal);
                    var familyExamples=send.SelectMany(shown=>fieldFamilies.FamilyExamples(shown,FamilyOwner)).DistinctBy(p=>p.Key).Take(4).ToArray();
                    if(send.Length>0)SendingPreparedGroup?.Invoke(send);
                    var delivered=new HashSet<string>(StringComparer.Ordinal);
                    var streamProgress=settings.StreamBatches && !throttle.Free ? new RpgTranslationBatchProgress {
                        Checkpoint=rows=>checkpoints.Writer.TryWrite(()=>Apply(rows,true))
                    } : null;
                    running.Add(Dispatch());
                    async Task<Action> Dispatch()
                    {
                        var translated=send.Length==0?new RpgTranslationBatchResult():await RpgTranslationBatch.TranslateBudgeted(
                            send,prompts.Single,prompts.Batch,(prompt,profile,ct)=>FreeServiceTraffic.Run(FreeServiceTraffic.Lane.Background,null,
                                ()=>TranslationFlightPool.Shared.Request(translate,prompt,characterProfiles.WithProtagonistHint(UntranslatedGameWords.WithReferences(TranslationFieldFormats.WithFamilyExamples(choice?.WithContext(profile)??profile,familyExamples),wordReferences),send,groupContexts.Keys.ToHashSet(StringComparer.Ordinal)),ct)),
                            token,syntax:syntax,terms:snapshot.Terms,dialogueContexts:groupContexts,progress:streamProgress,
                            bypassTemplates:send.Where(decorationIndex.IsAuthored).ToHashSet(StringComparer.Ordinal),
                            standalone:s=>TranslationWorkspaceStore.WithTerms(snapshot,[s],single,batch,syntax),budget:requestBudget);
                        foreach(var pair in derived)translated[pair.Key]=pair.Value;
                        return ()=>Apply(translated,false);
                    }
                    void Apply(IReadOnlyDictionary<string,string> translated,bool partial)
                    {
                        CharacterGenderEnhancementPolicy.ThrowIfRevoked(settings);
                        if(!PortableDataStorage.Same(path,PathFor(exe,settings)))throw new OperationCanceledException("机器译文已重置，停止保存此前的准备结果。");
                        var current=store.Snapshot(true);
                        var latestContexts=GameCharacterAgreement.Combine(characterProfiles,settings,group,legacyCatalogContexts.ForSources(group),contextBlocked,allowCatalog:true);
                        var accepted=translated.Where(p=>!delivered.Contains(p.Key) && group.Contains(p.Key,StringComparer.Ordinal)&&TranslationWorkspaceStore.Manual(current,p.Key,syntax) is null
                            &&current.Requests.GetValueOrDefault(p.Key,"")==requestTokens[p.Key]
                            &&TranslationGlossary.Stamp(requestTerms,p.Key)==TranslationGlossary.Stamp(current.Terms,p.Key)
                            &&(!groupContexts.TryGetValue(p.Key,out var context)||context.TermsStamp(requestTerms,p.Key)==context.TermsStamp(current.Terms,p.Key))
                            &&(!groupContexts.TryGetValue(p.Key,out var attributed)||!attributed.HasAgreement||latestContexts.GetValueOrDefault(p.Key)?.Identity==attributed.Identity)
                            &&TranslationWorkspaceStore.Valid(p.Key,p.Value,syntax)&&AutomaticTranslationQuality.Displayable(p.Key,p.Value,settings,current.Terms,syntax)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
                        foreach(var text in accepted.Keys.ToArray())
                        {
                            var laidOut=TranslationLineLayout.Fit(text,accepted[text],syntax);
                            if(laidOut!=accepted[text]&&TranslationWorkspaceStore.Valid(text,laidOut,syntax)) accepted[text]=laidOut;
                        }
                        var quality=translated as RpgTranslationBatchResult;
                        if(partial && translated is RpgTranslationBatchResult early)
                            foreach(var text in early.SoftFailures.Keys)accepted.Remove(text);
                        var complete=accepted.Keys.Where(t=>quality?.SoftFailures.ContainsKey(t)!=true).ToArray();
                        var retained=new Dictionary<string,string>(StringComparer.Ordinal);
                        foreach(string text in accepted.Keys.ToArray())
                            if(quality?.SoftFailures.ContainsKey(text)==true&&existing.TryGetValue(text,out var old))
                            {retained[text]=old;accepted.Remove(text);}
                        if(accepted.Count>0)
                        {
                            var characterAccepted=accepted.Where(p=>groupContexts.GetValueOrDefault(p.Key)?.Character is not null).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
                            var choiceAccepted=accepted.Where(p=>groupContexts.GetValueOrDefault(p.Key)?.ChoiceScope is not null).ToArray();
                            var roleAccepted=accepted.Where(p=>groupContexts.TryGetValue(p.Key,out var context)&&context.Character is null&&context.ChoiceScope is null).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
                            var ordinaryAccepted=accepted.Where(p=>!groupContexts.ContainsKey(p.Key)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
                            // Context-dependent results never enter source-only prepared
                            // or shared memory. Keep the native role file owned by the
                            // running session; this separate sidecar is read next start.
                            if(ordinaryAccepted.Count>0)
                            {
                                foreach(var pair in ordinaryAccepted)localeTranslations.Remember(activeLocale,pair.Key,pair.Value);
                                localeTranslations.Save();
                                if(localeTranslations.IsDefault(activeLocale))Save(exe,settings,syntax,ordinaryAccepted,replaced,path,requestTerms);
                            }
                            if(choiceAccepted.Length>0)
                            {
                                foreach(var pair in choiceAccepted)preparedChoices.Accept(pair.Key,pair.Value,groupContexts[pair.Key],requestTerms);
                                TranslationStorage.WriteJson(path+".choice-context-v1.json",preparedChoices.Snapshot(),32*1024*1024);
                            }
                            if(roleAccepted.Count>0)SaveRoles(roleAccepted,groupContexts,path+".dialogue-roles-v2.json",requestTerms);
                            if(characterAccepted.Count>0)GameCharacterTranslationCache.Save(path+".characters-v1.json",characterAccepted,groupContexts,requestTerms);
                            foreach(string text in complete)if(readySources.Add(text))ready++;
                            TranslationFallbackReceipts.Record(store,accepted,quality?.Models);
                            if(quality?.NameChecks.Count>0)
                            {
                                var notes=new TranslationNameSightings();
                                foreach(var (source,names) in quality.NameChecks)
                                    if(accepted.TryGetValue(source,out var text))notes.Review(names,source,text);
                                notes.Flush(store);
                            }
                            foreach(var pair in accepted){existing[pair.Key]=pair.Value;fieldFamilies.Add(pair.Key);}
                            added+=accepted.Count;consecutiveFailures=0;
                            store.CompleteRequests(complete.Where(t=>requestTokens[t].Length>0).ToDictionary(t=>t,t=>requestTokens[t],StringComparer.Ordinal));
                        }
                        else if(!partial && delivered.Count==0)consecutiveFailures++;
                        string[] manualNow=group.Where(t=>!delivered.Contains(t) &&TranslationWorkspaceStore.Manual(current,t,syntax) is not null).ToArray();
                        foreach(string text in manualNow)if(readySources.Add(text))ready++;
                        if(manualNow.Length>0)consecutiveFailures=0;
                        if(!partial)failed+=group.Count-delivered.Count-complete.Length-manualNow.Length;
                        if(quality is not null)
                        {
                            // Preparing again is a new attempt at the same unresolved
                            // failure, not a reset of its displayed history. Attempts
                            // remains retry ROUNDS for runtime restoration: a batch's
                            // bounded content recovery is still the same round. Actual
                            // delegate calls stay separate in RequestAttempts metadata.
                            var previousAttempts=store.Issues().GroupBy(i=>i.Source,StringComparer.Ordinal)
                                .ToDictionary(g=>g.Key,g=>Math.Max(0,g.Last().Attempts),StringComparer.Ordinal);
                            store.RecordIssues(group.Where(t=>!manualNow.Contains(t)&&
                                TranslationGlossary.Stamp(requestTerms,t)==TranslationGlossary.Stamp(current.Terms,t)&&
                                current.Requests.GetValueOrDefault(t,"")==requestTokens[t]&&
                                (quality.Failures.ContainsKey(t)||quality.SoftFailures.ContainsKey(t)))
                                .Select(t=>requestBudget.Track(TranslationAttemptStatus.Evidence(t,quality.SoftFailures.GetValueOrDefault(t)??quality.Failures.GetValueOrDefault(t,"unknown"),(int)Math.Min(int.MaxValue,(long)previousAttempts.GetValueOrDefault(t)+(quality.RequestAttempts.GetValueOrDefault(t)>0?1:0)),
                                    quality.Replies.GetValueOrDefault(t,""),requestTerms,quality.SoftFailures.ContainsKey(t),retained.GetValueOrDefault(t)??accepted.GetValueOrDefault(t)))),complete.Concat(manualNow));
                        }
                        delivered.UnionWith(complete);
                        if(partial)return;
                        var reasons=quality?.Failures.Values;
                        if(reasons?.Contains("provider-authentication")==true ||
                           throttle.Free && reasons?.Contains("provider-rate-limited")==true)
                            stopReason="翻译服务拒绝或限制了请求；已保留完成部分，请检查翻译方案后继续。";
                        else if(!throttle.Free && reasons?.Any(TranslationProviderPause.Transient)==true)
                        {
                            throttle.Slow(quality!.RetryAt);
                            Report(UiLanguage.Text("服务限流，已放慢。"));
                            var retry=quality!.Failures.Where(p=>TranslationProviderPause.Transient(p.Value))
                                .Select(p=>p.Key).Where(t=>!readySources.Contains(t) && retried.Add(t)).ToArray();
                            if(retry.Length>0)
                            {
                                remaining.UnionWith(retry);
                                pending=pending.Concat(retry).ToArray();
                                failed-=retry.Length;
                            }
                            else if(consecutiveFailures>=3)stopReason=UiLanguage.Text("服务限流，已放慢。");
                        }
                        else
                        {
                            if(accepted.Count>0)throttle.Success();
                            if(consecutiveFailures>=3)stopReason="连续三批未能完成，已暂停；已有译文已保存，可稍后继续。";
                        }
                    }
                }
            }
            finally
            {
                Exception? error=null;
                while(running.Count>0)
                    try { await Collect(); } catch(Exception ex) { error??=ex; }
                while(checkpoints.Reader.TryRead(out var save))save();
                if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
            token.ThrowIfCancellationRequested();
            if(stopReason!=null)return Report(stopReason);
            await FinishNames();
            return Report(failed==0?(savedStatus):"部分文字未能翻译；完成部分已保存，再次准备只补缺失译文。");
        }
        finally
        {
            // A cancelled or partially completed batch can already contain
            // durable translations. Inspect that effective layer, including
            // human corrections, without turning font capability into game
            // rendering acceptance or holding the save gate after a failure.
            try
            {
                if(Unity(catalog.Engine)&&PortableDataStorage.Same(path,PathFor(exe,settings)))
                {
                    var durable=RpgTranslationCache.Effective(exe,settings,Syntax(catalog.Engine));
                    if(durable.Count>0)UnityFontPreflight.WriteReport(exe,settings,durable,FontReportPathFor(exe,settings));
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException and not StackOverflowException)
            {AppLog.Write("unity-font-preflight",SafeDiagnosticOutput.ExceptionSummary(ex));}
            finally{gate.Release();}
        }
    }
    internal static string FontReportPathFor(string exe,ApiSettings settings)=>PathFor(exe,settings)+".font-coverage.json";
    private static void SaveRoles(Dictionary<string,string> batch,IReadOnlyDictionary<string,GameDialogueContext> contexts,string path,IReadOnlyDictionary<string,string> terms)
    {
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var mutex=new Mutex(false,"Local\\FusionR1.CatalogPreparation."+id);bool held=false;
        try
        {
            try{held=mutex.WaitOne(1000);}catch(AbandonedMutexException){held=true;}
            if(!held)throw new IOException("另一窗口正在保存译文，请稍后继续。");
            var cache=GameDialogueRoleCache.Load(path);
            if(File.Exists(path))
            {
                bool valid=false;
                try
                {
                    if(new FileInfo(path).Length<=32L*1024*1024)
                    {var stored=JsonSerializer.Deserialize<Dictionary<string,GameDialogueRoleCache.Entry>>(File.ReadAllText(path));valid=stored is not null&&stored.Count==cache.Snapshot().Count;}
                }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){}
                if(!valid)throw new IOException("准备译文缓存读取失败，未覆盖；请先检查该游戏的译文数据。");
            }
            foreach(var pair in batch)cache.Accept(pair.Key,pair.Value,contexts[pair.Key],terms);
            var snapshot=cache.Snapshot();
            if(batch.Any(p=>!snapshot.TryGetValue(contexts[p.Key].Identity+":"+p.Key,out var value)||value.Text!=p.Value)
                ||JsonSerializer.SerializeToUtf8Bytes(snapshot,new JsonSerializerOptions{WriteIndented=true}).Length>30L*1024*1024)
                throw new IOException("准备译文缓存已达到容量限制；此前保存的译文保持可用。");
            TranslationStorage.WriteJson(path,snapshot,32*1024*1024);
        }
        finally{if(held)mutex.ReleaseMutex();}
    }
    internal sealed record RevisionPair(string Old,string New,string? Reason=null,string? BrandBaseline=null);
    internal static (int Updated,int Restamped) ReconcilePrepared(string exe,ApiSettings settings,
        IReadOnlyDictionary<string,RevisionPair> corrections,TranslationWorkspaceStore.Document before,
        TranslationWorkspaceStore.Document after,string reason="统一人名",bool refreshSavedNames=false,
        IReadOnlyDictionary<string,string>? native=null, EmbeddedTextSyntax syntax=default)
    {
        using var syntaxScope=GameTranslationLiterals.ForGame(exe);
        string path=PathFor(exe,settings);
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\FusionR1.CatalogPreparation."+id);bool held=false;
        try
        {
            try{held=mutex.WaitOne(5000);}catch(AbandonedMutexException){held=true;}
            if(!held)throw new IOException("预译缓存正在写入，请重试。");
            if(!File.Exists(path)&&native==null)return (0,0);
            var document=File.Exists(path)?ReadDocument(path)??throw new IOException("准备译文缓存无法读取。"):new Document(1,syntax,new(StringComparer.Ordinal));
            if(native!=null)foreach(var (source,fix) in corrections){
                if(!document.Entries.ContainsKey(source)&&native.GetValueOrDefault(source)==fix.Old)
                    document.Entries[source]=new(fix.Old,Hash(fix.Old),TranslationGlossary.Stamp(before.Terms,source));
            }
            int updated=0,restamped=0;
            var revised=new List<TranslationReviewHistory.Line>();
            var changed=TranslationGlossary.Changed(before.Terms,after.Terms);
            bool automatic=reason.Contains("统一")&&!reason.StartsWith("撤销",StringComparison.Ordinal);
            var termStore=TranslationWorkspaceStore.For(exe,settings);
            var blocked=automatic?termStore.Issues().Where(i=>i.Code==TranslationNameDecisions.ConflictCode).Select(i=>i.Source).ToHashSet(StringComparer.Ordinal):new();
            foreach(var pair in document.Entries.ToArray())
            {
                var entry=pair.Value;string source=pair.Key,value=entry.Translation;
                bool corrected=corrections.TryGetValue(source,out var fix)&&fix.Old==value&&fix.New!=value
                    && !after.Manual.ContainsKey(source) && TranslationWorkspaceStore.Valid(source,fix.New,document.Syntax);
                if(corrected && reason==GameBrandNames.RestoreReason)
                {
                    corrected=GameBrandNames.TryRestoreOnly(source,fix!.BrandBaseline??value,fix.New,settings,document.Syntax,out string restored,brand=>before.Terms.GetValueOrDefault(brand)??document.Entries.GetValueOrDefault(brand)?.Translation)
                        && restored!=value && TranslationWorkspaceStore.Valid(source,restored,document.Syntax);
                    if(corrected)fix=fix with{New=restored};
                }
                if(corrected && automatic && (blocked.Contains(source)||after.Terms.TryGetValue(source,out var label)&&label!=fix!.New)){
                    if(!blocked.Contains(source))termStore.RecordIssues([new TranslationWorkspaceStore.Issue(source,"自动译名冲突，待核对",DateTime.Now){Code=TranslationNameDecisions.ConflictCode,Detail=$"完整词条是「{after.Terms[source]}」，另一条规则建议「{fix!.New}」。"}]);
                    corrected=false;
                }
                if(!corrected && !refreshSavedNames && (changed.Length==0 || !TranslationGlossary.Affected(source,changed) ||
                    entry.GlossaryStamp!=TranslationGlossary.Stamp(before.Terms,source)))continue;
                string stamp=TranslationGlossary.Stamp(after.Terms,source);
                if(!corrected && stamp==entry.GlossaryStamp)continue;
                document.Entries[source]=entry with {Translation=corrected?fix!.New:value,GlossaryStamp=stamp};
                if(corrected){updated++;revised.Add(new(source,value,fix!.New,Reason:fix.Reason??reason));}else restamped++;
            }
            if(updated+restamped>0)
            {
                var store=TranslationWorkspaceStore.For(exe,settings);
                if(refreshSavedNames)TranslationReviewBackup.Create(exe);
                if(document.PendingReview is {} previous)TranslationReviewHistory.Write(store,previous);
                document.PendingReview=revised.Count>0?TranslationReviewHistory.New(string.Join("、",revised.Select(l=>l.Reason??reason).Distinct()),revised.ToArray()) with {Prepared=true}:null;
                TranslationStorage.WriteJson(path,document);
                if(document.PendingReview is {} saved)TranslationReviewHistory.Write(store,saved);
            }
            return (updated,restamped);
        }
        finally{if(held)mutex.ReleaseMutex();}
    }

    internal static void LeaveUntranslated(string exe,ApiSettings settings,IReadOnlyDictionary<string,string> expected)
    {
        if(expected.Count==0)return;
        var store=TranslationWorkspaceStore.For(exe,settings);
        string path=PathFor(exe,settings);
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\FusionR1.CatalogPreparation."+id);
        try{if(!mutex.WaitOne(1000))throw new IOException("译文正在保存。");}catch(AbandonedMutexException){}
        try
        {
            var document=ReadDocument(path)??throw new IOException("无法读取现有译文。");
            if(document.PendingReview is {} pending)TranslationReviewHistory.Write(store,pending);
            var manual=store.Snapshot(true).Manual;
            var prior=store.UserSkippedSources();
            if(expected.Any(p=>manual.ContainsKey(p.Key)||(document.Entries.TryGetValue(p.Key,out var v)?v.Translation!=p.Value:!prior.Contains(p.Key))))
                throw new IOException("当前译文已经变化。");
            store.RecordIssues(expected.Keys.Select(s=>new TranslationWorkspaceStore.Issue(s,"用户决定不翻",DateTime.Now){Code=TranslationWorkspaceStore.UserSkipped}));
            if(!expected.Keys.All(store.UserSkippedSources().Contains))throw new IOException("未保存用户决定。");
            var changes=expected.Where(p=>document.Entries.ContainsKey(p.Key)).Select(p=>new TranslationReviewHistory.Line(p.Key,p.Value,null)).ToArray();
            if(changes.Length==0)return;
            foreach(var line in changes)document.Entries.Remove(line.Source);
            document.PendingReview=TranslationReviewHistory.New("用户决定不翻",changes) with{Prepared=true};
            TranslationStorage.WriteJson(path,document);
            TranslationReviewHistory.Write(store,document.PendingReview);
        }
        finally{mutex.ReleaseMutex();}
    }

    internal static void AddRecovered(string exe,ApiSettings settings,EmbeddedTextSyntax syntax,Dictionary<string,string> additions,string? reason=null)
    {
        if(additions.Count==0)return;
        var store=TranslationWorkspaceStore.For(exe,settings);
        var doc=store.Snapshot(true);
        if(additions.Keys.Any(doc.Manual.ContainsKey)||additions.Any(p=>!TranslationWorkspaceStore.Valid(p.Key,p.Value,syntax)))
            throw new IOException("补译结果与现有数据不符。");
        Save(exe,settings,syntax,additions,additions.Keys.ToDictionary(k=>k,_=>(string?)null),PathFor(exe,settings),doc.Terms,onlyNew:true,reason:reason);
        store.RecordIssues([],additions.Keys);
    }
    private static void Save(string exe,ApiSettings settings,EmbeddedTextSyntax syntax,Dictionary<string,string> batch,Dictionary<string,string?> replaced,string path,IReadOnlyDictionary<string,string> terms,bool onlyNew=false,string? reason=null)
    {
        // Keep the path captured before the request: a late pre-reset result
        // must remain in its old generation, never enter the freshly reset cache.
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var mutex=new Mutex(false,"Local\\FusionR1.CatalogPreparation."+id);bool held=false;
        try
        {
            try{held=mutex.WaitOne(1000);}catch(AbandonedMutexException){held=true;}if(!held)throw new IOException("另一窗口正在保存译文，请稍后继续。");
            // A corrupt primary remains available for recovery and diagnosis.
            if(File.Exists(path)&&ReadDocument(path) is null)throw new IOException("准备译文缓存读取失败，未覆盖；请先检查该游戏的译文数据。");
            var document=ReadDocument(path)??ReadDocument(path+".previous")??new(1,syntax,new(StringComparer.Ordinal));
            if(onlyNew&&batch.Keys.Any(document.Entries.ContainsKey))throw new IOException("其他任务已经保存了这些译文。");
            if(document.Syntax!=syntax)
            {
                if(syntax!=EmbeddedTextSyntax.Wolf||document.Syntax!=EmbeddedTextSyntax.Rpg)
                    throw new IOException("原有译文的控制符格式不同，未覆盖；请检查游戏识别结果。");
                // Old WOLF preparation used RPG syntax. Revalidate retained
                // entries under WOLF rules before the new atomic generation.
                document=new(1,syntax,document.Entries.Where(p=>TranslationWorkspaceStore.Valid(p.Key,p.Value.Translation,syntax)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal));
            }
            if(document.PendingReview is {} pending){TranslationReviewHistory.Write(TranslationWorkspaceStore.For(exe,settings),pending);document.PendingReview=null;}
            var updated=batch.Where(p=>document.Entries.TryGetValue(p.Key,out var e)&&e.Translation!=p.Value)
                .Select(p=>new TranslationReviewHistory.Line(p.Key,document.Entries[p.Key].Translation,p.Value)).ToArray();
            if(onlyNew&&reason!=null)document.PendingReview=TranslationReviewHistory.New(reason,batch.Select(p=>new TranslationReviewHistory.Line(p.Key,null,p.Value)).ToArray()) with{Prepared=true};
            if(updated.Length>0)document.PendingReview=TranslationReviewHistory.New("整句重译",updated) with{Prepared=true};
            foreach(var p in batch)document.Entries[p.Key]=new(p.Value,replaced[p.Key],TranslationGlossary.Stamp(terms,p.Key));
            if(document.Entries.Count>MaxPreparedTexts||JsonSerializer.SerializeToUtf8Bytes(document,new JsonSerializerOptions{WriteIndented=true}).Length>60L*1024*1024)throw new IOException("准备译文缓存已达到容量限制；此前保存的译文保持可用。");
            TranslationStorage.WriteJson(path,document);
            if(document.PendingReview is {} journal)TranslationReviewHistory.Write(TranslationWorkspaceStore.For(exe,settings),journal);
        }
        finally{if(held)mutex.ReleaseMutex();}
        var receipts=TranslationGlossaryCache.Load(path);
        foreach(var p in batch)receipts.Accept(p.Key,p.Value,terms);
        TranslationMemory.Publish(exe,settings,TranslationCacheScope.Native,false,batch,receipts.Snapshot(batch));
        TranslationVersionLinks.Written(exe,settings,batch);
    }
}
