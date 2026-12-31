using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class TranslationVersionLinks
{
    internal sealed record Text(string GameId,string EditionId);
    internal sealed record Link(Text A,Text B);
    internal sealed record Preview(int Total,int Shared,int Missing,int Available,int Invalid,string[] Conflicts);
    private sealed record Target(RecentGame Game,GameTranslationEdition Edition,ApiSettings Settings,EmbeddedTextSyntax Syntax,bool Unreal);
    private static string FileName=>Path.Combine(AppDataPaths.Root,"translation-version-links.json");
    private static readonly AsyncLocal<bool> syncing=new();
    private static readonly Regex Space=new(@"\s+",RegexOptions.Compiled);
    private static readonly Regex Markers=new(@"⟦RPG(\d+)⟧",RegexOptions.Compiled);
    private static Link[] Read()=>CatalogPersistence182.Read<Link[]>(FileName)??[];

    private static Target Open(Text text,RecentGameStore games,ApiSettings? basis=null)
    {
        var g = AccessibleGame(text, games.SnapshotAll()) ?? throw new IOException(UiLanguage.Text("请先重新定位游戏。"));
        var ed=MixedGameTranslation.Read(g.ExePath).Editions.FirstOrDefault(x=>x.Id==text.EditionId);
        if(ed==null&&text.EditionId==""&&basis!=null)ed=new(Guid.NewGuid().ToString("N"),MixedGameTranslation.DefaultName(basis),"",basis,"");
        if(ed==null)throw new IOException(UiLanguage.Text("请选择译文文本。"));
        var info=GameDetector.Detect(g.ExePath);
        return new(g,ed,ed.Bind(ed.Settings),EmbeddedGameAdapters.TextSyntax(info),info.AdapterId=="unreal");
    }
    private static Dictionary<string,string> Values(Target t)
    {
        var map=RpgTranslationCache.Load(t.Game.ExePath,t.Settings).Entries;
        foreach(var p in RpgTranslationCache.LoadDisplay(t.Game.ExePath,t.Settings).Entries)map.TryAdd(p.Key,p.Value);
        // Stored rows can be hidden by the source profile's presentation filters.
        // Keep the edition boundary and validate each reused row with the destination.
        if(CatalogTranslationPreparation.Read(t.Game.ExePath,t.Settings) is {} prepared)
            foreach(var p in prepared.Entries)map.TryAdd(p.Key,p.Value.Translation);
        foreach(var p in Store(t).Snapshot().Manual)map[p.Key]=p.Value;
        foreach(var key in Store(t).UserSkippedSources())map.Remove(key);
        return map;
    }
    private static TranslationWorkspaceStore Store(Target t)=>TranslationWorkspaceStore.For(t.Game.ExePath,t.Settings);

    // Only whitespace in visible prose can vary. Literal tokens are length-prefixed, so
    // two different control codes (including whitespace inside a tag) cannot collide.
    internal static string Key(string s,EmbeddedTextSyntax syntax)
    {
        var parsed=GameTranslationLiterals.Syntax(s,syntax);
        int ordinal=0;
        string visible=Markers.Replace(parsed.Text,m=>{
            int i=int.Parse(m.Groups[1].Value);
            if(i>=parsed.Codes.Length)return m.Value;
            string c=parsed.Codes[i];
            return string.IsNullOrWhiteSpace(c)?" ":"\u0001"+(ordinal++)+"\u0002";
        });
        var normalized=Space.Replace(visible," ").Trim();
        return normalized+"\0"+string.Concat(parsed.Codes.Where(c=>!string.IsNullOrWhiteSpace(c)).Select(c=>c.Length+":"+c));
    }
    private static string CorpusFile(Target t)=>Path.Combine(TranslationRoute.DataRoot(t.Game.ExePath),"linked-originals",t.Edition.Id+".json");
    private static HashSet<string> Corpus(Target t,bool refresh)
    {
        if(!refresh && CatalogPersistence182.Read<string[]>(CorpusFile(t)) is {} saved)return saved.ToHashSet(StringComparer.Ordinal);
        string exe=t.Game.ExePath;
        var game=GameDetector.Detect(exe);
        var scan=Path.Combine(TranslationRoute.DataRoot(exe),"catalog-scan-182");
        if(Directory.Exists(scan)){
            string stamp=CatalogPersistence182.GameStamp(game,CancellationToken.None);
            foreach(var file in new DirectoryInfo(scan).EnumerateFiles("catalog-*.json").OrderByDescending(f=>f.LastWriteTimeUtc)){
                var cache=CatalogPersistence182.Read<CatalogRead182.Cache>(file.FullName);
                if(cache!=null&&cache.Inputs==stamp&&cache.Engine==game.Engine&&cache.Adapter==(game.AdapterId??"")
                    && cache.Language==string.Join('|',t.Settings.SourceLanguage,t.Settings.CatalogLanguageHint,string.Join(',',TranslationLanguagePolicy.Selected(t.Settings)))
                    &&cache.Reader==CatalogPersistence182.ReaderBuild)
                    return cache.Snapshot.Catalog.Entries.Select(e=>e.Text).ToHashSet(StringComparer.Ordinal);
            }
        }
        var originals=CatalogTranslationPreparation.ReadCatalog(game,t.Settings,CancellationToken.None).Entries
            .Select(e=>e.Text).Where(s=>!string.IsNullOrWhiteSpace(s)).ToHashSet(StringComparer.Ordinal);
        return originals;
    }
    private static string Owner(RecentGame game) => game.TranslationOrigin ?? game.ExePath;

    private static IEnumerable<RecentGame> SameLibraryCopies(RecentGame game, RecentGame[] all) =>
        all.Where(g => string.Equals(Owner(g), Owner(game), StringComparison.OrdinalIgnoreCase));

    private static RecentGame? AccessibleGame(Text text, RecentGame[] all)
    {
        var entry = all.FirstOrDefault(g => g.Id == text.GameId);
        if (entry == null || File.Exists(entry.ExePath)) return entry;
        return SameLibraryCopies(entry, all).FirstOrDefault(g => File.Exists(g.ExePath)) ?? entry;
    }

    private static Text SharedText(Text text, RecentGame[] all)
    {
        var entry = all.FirstOrDefault(g => g.Id == text.GameId);
        if (entry?.TranslationOrigin == null) return text;
        var copies = SameLibraryCopies(entry, all);
        var owner = copies.FirstOrDefault(g =>
            string.Equals(g.ExePath, entry.TranslationOrigin, StringComparison.OrdinalIgnoreCase))
            ?? copies.OrderBy(g => g.Id, StringComparer.Ordinal).First();
        return text with { GameId = owner.Id };
    }

    private static Link[] SharedLinks(RecentGame[] all) =>
        Read().Select(l => new Link(SharedText(l.A, all), SharedText(l.B, all))).Distinct().ToArray();

    internal static Link[] For(Text text)
    {
        var all = new RecentGameStore().SnapshotAll();
        var owner = SharedText(text, all);
        return SharedLinks(all).Where(l => l.A == owner || l.B == owner)
            .Select(l => l.A == owner ? l with { A = text } : l with { B = text }).ToArray();
    }

    internal static bool Connected(Text a, Text b)
    {
        var all = new RecentGameStore().SnapshotAll();
        (a,b) = (SharedText(a,all),SharedText(b,all));
        return SharedLinks(all).Any(l => l == new Link(a,b) || l == new Link(b,a));
    }
    private static T Exclusive<T>(Func<T> action)
    {
        using var mutex=new Mutex(false,@"Local\FusionR1.VersionLinks."+CatalogPersistence182.Hash(FileName.ToUpperInvariant()));
        try{if(!mutex.WaitOne(TimeSpan.FromMinutes(5)))throw new IOException(UiLanguage.Text("译文正在保存。"));}
        catch(AbandonedMutexException){}
        var previous=syncing.Value;syncing.Value=true;
        try{return action();}finally{syncing.Value=previous;mutex.ReleaseMutex();}
    }
    private static Dictionary<string,string> Match(Target target,IReadOnlyDictionary<string,string> from,IEnumerable<string> originals,
        out int overlap,out int invalid,IReadOnlyDictionary<string,string>? effectiveTerms=null)
    {
        using var ren=RenpyTranslationText.ForGame(target.Game.ExePath);
        using var engine=GameTranslationLiterals.ForGame(target.Game.ExePath);
        var byKey=new Dictionary<string,string?>(StringComparer.Ordinal);
        foreach(var p in from){
            string k=Key(p.Key,target.Syntax);
            if(!byKey.TryAdd(k,p.Value)&&byKey[k]!=p.Value)byKey[k]=null;
        }
        var store=Store(target);var terms=effectiveTerms??store.Snapshot().Terms;var skipped=store.UserSkippedSources();
        var output=new Dictionary<string,string>(StringComparer.Ordinal);
        overlap=invalid=0;
        foreach(string s in originals){
            if(skipped.Contains(s))continue;
            if(!from.TryGetValue(s,out var v)&&!byKey.TryGetValue(Key(s,target.Syntax),out v))continue;
            overlap++;
            if(v!=null){
                v=TranslationLineLayout.Fit(s,v,target.Syntax);
                if(TranslationWorkspaceStore.Valid(s,v,target.Syntax,target.Unreal)&&TranslationLineLayout.PreservesAuthoredLines(s,v,terms)
                    &&FixedMessageBounds.Limit(s,v,target.Syntax)==null&&AutomaticTranslationQuality.Valid(s,v,target.Settings,terms,target.Syntax)){output[s]=v;continue;}
            }
            invalid++;
        }
        return output;
    }
    private static Preview Transfer(Target from,Target to,HashSet<string> originals,HashSet<string> sourceOriginals,bool write)
    {
        var mine=Values(to);
        var source=Store(from).Snapshot(true);
        var dest=Store(to).Snapshot(true);
        var conflicts=source.Terms.Where(p=>dest.Terms.TryGetValue(p.Key,out var old)&&old!=p.Value).Select(p=>p.Key).Order().ToArray();
        if(write)Store(to).ImportLinkedTerms(source);
        var terms=new Dictionary<string,string>(dest.Terms,StringComparer.Ordinal);
        foreach(var pair in source.Terms)
            if(!dest.RemovedNames.ContainsKey(pair.Key))terms.TryAdd(pair.Key,pair.Value);
        var rows=Match(to,Values(from),originals,out int overlap,out int invalid,terms);
        var additions=rows.Where(p=>!mine.ContainsKey(p.Key)).ToDictionary(StringComparer.Ordinal);
        if(write&&additions.Count>0){
            CatalogTranslationPreparation.AddRecovered(to.Game.ExePath,to.Settings,to.Syntax,additions,UiLanguage.Text("从关联版本沿用"));
        }
        using var sourceRen=RenpyTranslationText.ForGame(to.Game.ExePath);
        using var sourceEngine=GameTranslationLiterals.ForGame(to.Game.ExePath);
        var sourceKeys=sourceOriginals.Select(s=>Key(s,to.Syntax)).ToHashSet(StringComparer.Ordinal);
        int newLines=originals.Count(s=>!sourceKeys.Contains(Key(s,to.Syntax)));
        return new(originals.Count,overlap,newLines,additions.Count,invalid,conflicts);
    }
    internal static Preview Compare(Text from,Text to,ApiSettings? defaults=null,HashSet<string>? imported=null)
    {
        var games=new RecentGameStore();var a=Open(from,games);var b=Open(to,games,defaults);
        Check(a,b);
        return Transfer(a,b,imported??Corpus(b,true),Corpus(a,true),false);
    }
    private static void Check(Target a,Target b)
    {
        if(a.Game.Id==b.Game.Id||string.Equals(TranslationRoute.DataRoot(a.Game.ExePath),TranslationRoute.DataRoot(b.Game.ExePath),StringComparison.OrdinalIgnoreCase)
            ||!MixedGameTranslation.SameLanguage(a.Settings,b.Settings))throw new IOException(UiLanguage.Text("请选择另一款游戏中相同语言的文本。"));
    }
    internal static void Connect(Text from,Text to,ApiSettings? defaults=null,string profileId="",Func<string,HashSet<string>>? imported=null)=>Exclusive(()=>{
        var games = new RecentGameStore();
        var all = games.SnapshotAll();
        var links = SharedLinks(all);
        from = SharedText(from, all);
        to = SharedText(to, all);
        var a=Open(from,games);var b=Open(to,games,defaults);Check(a,b);
        var verified=imported?.Invoke(b.Game.ExePath);
        if(to.EditionId==""){
            var s=MixedGameTranslation.ForGame(b.Game.ExePath,defaults!,profileId,defaults!.Model,true);
            to=to with{EditionId=s.TranslationEditionId};b=Open(to,games);
        }
        var left=Corpus(a,true);var right=verified??Corpus(b,true);
        CatalogPersistence182.Write(CorpusFile(a),left);CatalogPersistence182.Write(CorpusFile(b),right);
        // Finish both initial reads before exposing the link. Filling only missing rows makes
        // a retry after an interrupted confirmation safe, including rows already copied.
        Transfer(a,b,right,left,true);
        Transfer(b,a,left,right,true);
        if(!links.Any(x=>x==new Link(from,to)||x==new Link(to,from)))
            CatalogPersistence182.Write(FileName,links.Append(new(from,to)).ToArray());
        return true;
    });
    internal static void Disconnect(Text a,Text b)=>Exclusive(()=>{
        var games = new RecentGameStore();
        var all = games.SnapshotAll();
        (a,b) = (SharedText(a,all),SharedText(b,all));
        Replay(a,games,true);Replay(b,games,true);
        CatalogPersistence182.Write(FileName,SharedLinks(all).Where(l=>l!=new Link(a,b)&&l!=new Link(b,a)).ToArray());
        return true;
    });
    // Pending changes contain only translations and the affected glossary entries.
    // An unavailable game drive must not discard an edit on another linked version.
    internal sealed record Update(Dictionary<string,string> Lines,bool Manual,Dictionary<string,string>? Removed=null,
        TranslationWorkspaceStore.Document? Terms=null,TranslationWorkspaceStore.Document? PreviousTerms=null);
    private static string Pending(Text text)
    {
        if(!Guid.TryParseExact(text.GameId,"N",out _)||!Guid.TryParseExact(text.EditionId,"N",out _))throw new InvalidDataException();
        return Path.Combine(AppDataPaths.Root,"translation-version-updates",text.GameId,text.EditionId);
    }
    private static void Replay(Text text,RecentGameStore games,bool require=false)
    {
        var folder=Pending(text);if(!Directory.Exists(folder))return;
        var files=Directory.GetFiles(folder,"*.json").Order(StringComparer.Ordinal).ToArray();
        if(files.Length==0)return;
        var game=AccessibleGame(text,games.SnapshotAll());
        if(game==null||!File.Exists(game.ExePath)){
            if(require)throw new IOException(UiLanguage.Text("请先重新定位游戏。"));return;
        }
        var target=Open(text,games);var store=Store(target);
        foreach(var file in files){
            var update=CatalogPersistence182.Read<Update>(file)??throw new InvalidDataException();
            if(update.Terms!=null)store.ImportLinkedTerms(update.Terms,update.PreviousTerms);
            if(update.Lines.Count>0)TransferChanges(target,update.Lines,update.Manual);
            if(update.Removed is {Count:>0} removed){
                var originals=OriginalIndex(target);using var ren=RenpyTranslationText.ForGame(target.Game.ExePath);using var engine=GameTranslationLiterals.ForGame(target.Game.ExePath);
                foreach(var p in removed)if(originals.TryGetValue(Key(p.Key,target.Syntax),out var aliases))
                    foreach(var source in aliases)if(store.Snapshot().Manual.GetValueOrDefault(source)==p.Value)store.SetManual(source,null,target.Syntax,target.Unreal);
            }
            File.Delete(file);
        }
    }
    internal static void CatchUp(Text endpoint)
    {
        if (endpoint.EditionId.Length == 0 || !File.Exists(FileName)) return;
        var games = new RecentGameStore();
        var all = games.SnapshotAll();
        var entry = all.FirstOrDefault(g => g.Id == endpoint.GameId);
        if (entry == null) return;
        var pending = SameLibraryCopies(entry, all).Select(g => endpoint with { GameId = g.Id })
            .Where(t => Directory.Exists(Pending(t))).ToArray();
        if (pending.Length == 0) return;
        Exclusive(() => { foreach (var text in pending) Replay(text, games, true); return true; });
    }
    internal static void CatchUp(string exe,ApiSettings profile)
    {
        if(profile.TranslationEditionId.Length==0||!File.Exists(FileName))return;
        var game=new RecentGameStore().Find(exe);
        if(game!=null)CatchUp(new(game.Id,profile.TranslationEditionId));
    }
    private static void Publish(string exe,string editionId,Update update)
    {
        if(syncing.Value||!File.Exists(FileName))return;
        Exclusive(()=>{
            var games=new RecentGameStore();var source=games.Find(exe);if(source==null)return false;
            var all = games.SnapshotAll();
            var links = SharedLinks(all);if(links.Length==0)return false;
            var first=SharedText(new Text(source.Id,editionId),all);var seen=new HashSet<Text>{first};var frontier=new Queue<Text>();frontier.Enqueue(first);
            while(frontier.TryDequeue(out var current))
                foreach(var edge in links.Where(l=>l.A==current||l.B==current)){
                    var other=edge.A==current?edge.B:edge.A;if(seen.Add(other))frontier.Enqueue(other);
                }
            seen.Remove(first);
            foreach(var target in seen){
                string file=Path.Combine(Pending(target),DateTime.UtcNow.Ticks.ToString("D19")+"-"+Guid.NewGuid().ToString("N")+".json");
                CatalogPersistence182.Write(file,update);
            }
            foreach(var target in seen){
                try{Replay(target,games);}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException){
                    AppLog.Write("translation-version-links",SafeDiagnosticOutput.ExceptionSummary(e));}
            }
            return true;
        });
    }
    internal static void Written(string exe,ApiSettings settings,IReadOnlyDictionary<string,string> entries)
    {
        if(syncing.Value||entries.Count==0||settings.TranslationEditionId.Length==0||!File.Exists(FileName))return;
        Publish(exe,settings.TranslationEditionId,new(new(entries,StringComparer.Ordinal),false));
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(DateTime Stamp,Dictionary<string,string[]> Index)> indexes=new();
    private static Dictionary<string,string[]> OriginalIndex(Target t)
    {
        string file=CorpusFile(t);var stamp=File.GetLastWriteTimeUtc(file);
        if(indexes.TryGetValue(file,out var cached)&&cached.Stamp==stamp)return cached.Index;
        using var ren=RenpyTranslationText.ForGame(t.Game.ExePath);using var engine=GameTranslationLiterals.ForGame(t.Game.ExePath);
        var index=Corpus(t,false).GroupBy(s=>Key(s,t.Syntax)).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        indexes[file]=(stamp,index);return index;
    }
    private static void TransferChanges(Target t,IReadOnlyDictionary<string,string> changes,bool manual)
    {
        var index=OriginalIndex(t);
        var originals=new HashSet<string>(StringComparer.Ordinal);
        using(var ren=RenpyTranslationText.ForGame(t.Game.ExePath))
        using(var engine=GameTranslationLiterals.ForGame(t.Game.ExePath))
            foreach(string source in changes.Keys)
                if(index.TryGetValue(Key(source,t.Syntax),out var aliases))originals.UnionWith(aliases);
        if(originals.Count==0)return;
        var local=Values(t);
        var matches=Match(t,changes,originals,out _,out _);
        var workspace=Store(t);
        var doc=workspace.Snapshot(true);
        if(manual){workspace.ImportLinkedCorrections(matches);return;}
        var missing=matches.Where(p=>!local.ContainsKey(p.Key)).ToDictionary(StringComparer.Ordinal);
        CatalogTranslationPreparation.AddRecovered(t.Game.ExePath,t.Settings,t.Syntax,missing,UiLanguage.Text("从关联版本沿用"));
        // Only fresh machine results reach Written. Startup cache hydration never publishes.
        // Preserve manual choices, with optimistic before-values to avoid racing a local edit.
        var changed=matches.Where(p=>!doc.Manual.ContainsKey(p.Key) && local.TryGetValue(p.Key,out var old) && old!=p.Value)
            .ToDictionary(p=>p.Key,p=>new CatalogTranslationPreparation.RevisionPair(local[p.Key],p.Value));
        if(changed.Count>0)
            CatalogTranslationPreparation.ReconcilePrepared(t.Game.ExePath,t.Settings,changed,doc,doc,UiLanguage.Text("从关联版本沿用"),native:local,syntax:t.Syntax);
    }
    internal static void WorkspaceSaved(string exe,string path,TranslationWorkspaceStore.Document old,TranslationWorkspaceStore.Document now)
    {
        if(syncing.Value||!File.Exists(FileName))return;
        var ed=MixedGameTranslation.Read(exe).Editions.FirstOrDefault(e=>TranslationWorkspaceStore.For(exe,e.Bind(e.Settings)).FilePath.Equals(path,StringComparison.OrdinalIgnoreCase));
        if(ed==null)return;
        var changed=now.Manual.Where(p=>old.Manual.GetValueOrDefault(p.Key)!=p.Value).ToDictionary(StringComparer.Ordinal);
        var removed=old.Manual.Keys.Except(now.Manual.Keys).ToArray();
        bool terms=old.Terms.Keys.Union(now.Terms.Keys).Any(k=>TranslationWorkspaceStore.LinkedTermChanged(old,now,k));
        if(changed.Count+removed.Length==0&&!terms)return;
        TranslationWorkspaceStore.Document Subset(TranslationWorkspaceStore.Document source){
            var keys=old.Terms.Keys.Union(now.Terms.Keys).Where(k=>TranslationWorkspaceStore.LinkedTermChanged(old,now,k)).ToHashSet(StringComparer.Ordinal);
            return new(){
                Terms=source.Terms.Where(p=>keys.Contains(p.Key)).ToDictionary(),
                TermRules=source.TermRules.Where(p=>keys.Contains(p.Key)).ToDictionary(),
                NameKinds=source.NameKinds.Where(p=>keys.Contains(p.Key)).ToDictionary(),
                LocalizedNames=source.LocalizedNames.Where(p=>keys.Contains(p.Key)).ToDictionary(),
                NameAliases=source.NameAliases.Where(p=>keys.Contains(p.Key)).ToDictionary(),
                RemovedNames=source.RemovedNames.Where(p=>keys.Contains(p.Key)).ToDictionary()};
        }
        Publish(exe,ed.Id,new(changed,true,removed.ToDictionary(s=>s,s=>old.Manual[s]),terms?Subset(now):null,terms?Subset(old):null));
    }
}
