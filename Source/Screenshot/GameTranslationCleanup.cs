using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal sealed partial class TranslationWorkspaceStore
{
    internal static Document GlossaryOnly(Document source)=>source with {
        Manual=new(StringComparer.Ordinal),ManualBySource=new(StringComparer.Ordinal),Requests=new(StringComparer.Ordinal),
        History=[],ManualSourceLocale="",PendingReview=null,Revision=source.Revision+1
    };
}

internal static partial class GameTranslationFiles
{
    internal static void WithExportLock(string exe,Action work)
    {
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Exports(exe).ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\Fusion.TranslationFiles."+key);
        try{mutex.WaitOne();}catch(AbandonedMutexException){}
        try{work();}finally{mutex.ReleaseMutex();}
    }

    internal static void VisitOwnedExports(string textRoot,Action<string,string> visit)
    {
        string path=Child(textRoot,"translation-files-index.json");
        if(!File.Exists(path))return;
        var index=JsonSerializer.Deserialize<Index>(File.ReadAllBytes(path))??throw new IOException("译文文件索引无法读取。");
        string folder=Child(FusionGameFolders.ExportsFor(textRoot)??Root,index.Folder);
        foreach(var (id,saved) in index.Files)
        {
            if(!Guid.TryParseExact(id,"N",out _))throw new IOException("旧译文文本索引无效。");
            string file=Child(folder,saved.Name);
            if(File.Exists(file)&&Digest(file)==saved.Digest)visit(id,file);
        }
    }
}

internal static partial class MixedGameTranslation
{
    // The marker publishes the edition list, workspace, review snapshots and caches together.
    // Pending deletions carry only generation IDs. All paths are derived from this game.
    private sealed record RetiredText(string? Text,string? Machine);
    private static readonly Regex WorkspaceFile=new(@"^[0-9a-f]{16}(?:-[0-9a-f]{32})?\.json$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal static void DeleteAllTexts(string exe,Action? removeComponent=null)
    {
        lock(locks.GetOrAdd(LockKey(exe),_=>new()))
        {
            CheckWriters(exe);
            GameTranslationFiles.WithExportLock(exe,()=>
            {
                string root=TranslationRoute.DataRoot(exe),previous=TranslationCacheReset.TextRoot(exe);
                FinishRetired(exe,previous);
                var marker=TranslationCacheReset.Read(exe);
                string generation=Guid.NewGuid().ToString("N"),next=TranslationCacheReset.TextRoot(root,generation);
                var editions=Read(exe);
                try
                {
                    SeedGlossaries(previous,next,editions);
                    PortableDataStorage.WriteJson(Path.Combine(next,"mixed-translation.json"),new GameTranslationEditions(2,[],null));
                    PortableDataStorage.WriteJson(Path.Combine(next,"retired-text.json"),new RetiredText(marker?.TextGeneration,marker?.Generation));
                    removeComponent?.Invoke();
                    TranslationCacheReset.Reset(exe,generation);
                }
                catch
                {
                    if(TranslationCacheReset.Read(exe)?.TextGeneration!=generation)DeleteDirectory(next);
                    throw;
                }
                FinishRetired(exe,next);
            });
        }
    }

    private static void SeedGlossaries(string previous,string next,GameTranslationEditions editions)
    {
        string source=Path.Combine(previous,"translation-workspace"),destination=Path.Combine(next,"translation-workspace");
        var defaults=new Dictionary<string,TranslationWorkspaceStore.Document>(StringComparer.OrdinalIgnoreCase);
        var selected=editions.CurrentByLanguage.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Merge(string language,TranslationWorkspaceStore.Document glossary)
        {
            if(!defaults.TryGetValue(language,out var first)){defaults[language]=glossary;return;}
            foreach(var (key,text) in glossary.Terms)
            {
                if(first.Terms.Count>=2000||!first.Terms.TryAdd(key,text))continue;
                if(glossary.TermRules.TryGetValue(key,out var rule))first.TermRules[key]=rule;
                if(glossary.NameKinds.TryGetValue(key,out var kind))first.NameKinds[key]=kind;
                if(glossary.LocalizedNames.TryGetValue(key,out var name))first.LocalizedNames[key]=name;
                if(glossary.NameAliases.TryGetValue(key,out var aliases))first.NameAliases[key]=aliases;
            }
        }
        AppDataPaths.RejectReparsePoints(source);
        if(Directory.Exists(source))
        {
            var files=Directory.EnumerateFiles(source,"*.json").Where(p=>WorkspaceFile.IsMatch(Path.GetFileName(p)))
                .OrderByDescending(p=>selected.Contains(Path.GetFileNameWithoutExtension(p).Split('-').Last()))
                .ThenBy(p=>Path.GetFileName(p).Length).ThenBy(p=>p,StringComparer.Ordinal);
            foreach(string file in files)
            {
                AppDataPaths.RejectReparsePoints(file);
                var doc=JsonSerializer.Deserialize<TranslationWorkspaceStore.Document>(AtomicDataRead.Text(file));
                if(doc?.Version!=1||doc.Terms is null||doc.TermRules is null)throw new IOException("译文管理文件格式不支持，原文件保留。");
                var clean=TranslationWorkspaceStore.GlossaryOnly(doc);
                string name=Path.GetFileName(file);
                // Preserve each edition's own glossary, including conflicting choices.
                if(name.Contains('-'))TranslationStorage.WriteJson(Path.Combine(destination,name),clean);
                Merge(name[..16],clean);
            }
        }
        GameTranslationFiles.VisitOwnedExports(previous,(id,path)=>
        {
            var transfer=TranslationWorkspaceStore.ReadTransfer(path);
            var language=FusionConfiguration.NormalizeLanguage(transfer.Language);
            string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(language))).ToLowerInvariant()[..16];
            Merge(key,new(){Terms=transfer.Terms,TermRules=transfer.TermRules});
        });
        foreach(var (key,doc) in defaults)TranslationStorage.WriteJson(Path.Combine(destination,key+".json"),doc);
    }

    private static void FinishRetired(string exe,string active)
    {
        string pending=Path.Combine(active,"retired-text.json");
        AppDataPaths.RejectReparsePoints(pending);
        if(!File.Exists(pending))return;
        var retired=JsonSerializer.Deserialize<RetiredText>(File.ReadAllBytes(pending));
        var now=TranslationCacheReset.Read(exe);
        if(retired is null||now?.TextGeneration is null||
            retired.Text!=null&&(!Guid.TryParseExact(retired.Text,"N",out _)||retired.Text==now.TextGeneration)||
            retired.Machine!=null&&(!Guid.TryParseExact(retired.Machine,"N",out _)||retired.Machine==now.Generation))
            throw new IOException("译文重置记录无效，未重新使用旧缓存。");
        string root=TranslationRoute.DataRoot(exe);
        string old=retired.Text==null?root:TranslationCacheReset.TextRoot(root,retired.Text);
        GameTranslationFiles.VisitOwnedExports(old,(_,file)=>File.Delete(file));
        string machine=Path.Combine(root,"translations");
        // Include generations archived by earlier machine-only resets. A retry
        // may occur after the new generation already contains fresh translations.
        DeleteFiles(machine,file=>Path.GetFileName(file).Split('.')[0] is {Length:64} key&&key.All(Uri.IsHexDigit));
        DeleteDirectory(Path.Combine(machine,"screen"));
        if(Directory.Exists(machine))
            foreach(string dir in Directory.EnumerateDirectories(machine,"fresh-*"))
            {
                string name=Path.GetFileName(dir)[6..];
                if(Guid.TryParseExact(name,"N",out _)&&name!=now.Generation)DeleteDirectory(dir);
            }
        {
            string workspace=Path.Combine(old,"translation-workspace");
            DeleteFiles(workspace,file=>
            {
                string name=Path.GetFileName(file);
                int end=name.IndexOf(".json",StringComparison.OrdinalIgnoreCase)+5;
                return end>=5&&WorkspaceFile.IsMatch(name[..end])&&name[end..] is
                    "" or ".previous" or ".removed.json" or ".removed.json.previous" or ".issues.json" or ".issues.json.previous";
            });
            foreach(string name in new[]{"review-history","review-pending"})DeleteDirectory(Path.Combine(workspace,name));
            AppDataPaths.RejectReparsePoints(workspace);
            if(Directory.Exists(workspace))
                foreach(string dir in Directory.EnumerateDirectories(workspace,"*.json.issue-history"))
                    if(WorkspaceFile.IsMatch(Path.GetFileName(dir)[..^".issue-history".Length]))DeleteDirectory(dir);
            DeleteDirectory(Path.Combine(old,"catalog-versions-182"));
            DeleteDirectory(Path.Combine(retired.Text==null?TranslationGameLocation.Storage(exe):old,"labels"));
            foreach(string name in new[]{"mixed-translation.json","translation-files-index.json"})
                foreach(string suffix in new[]{"",".previous"})DeleteFile(Path.Combine(old,name+suffix));
        }
        if(retired.Text!=null && Directory.Exists(old) && !Directory.EnumerateFileSystemEntries(old).Any())Directory.Delete(old);
        File.Delete(pending);
    }

    private static void DeleteFile(string file)
    {
        AppDataPaths.RejectReparsePoints(file);
        if(File.Exists(file))File.Delete(file);
    }
    private static void DeleteFiles(string path,Func<string,bool> owned)
    {
        AppDataPaths.RejectReparsePoints(path);
        if(Directory.Exists(path))foreach(string file in Directory.EnumerateFiles(path).Where(owned))DeleteFile(file);
    }
    private static void DeleteDirectory(string path)
    {
        AppDataPaths.RejectReparsePoints(path);
        if(!Directory.Exists(path))return;
        foreach(string child in Directory.EnumerateDirectories(path))DeleteDirectory(child);
        DeleteFiles(path,_=>true);
        Directory.Delete(path);
    }
}
