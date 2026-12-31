using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// User-facing, importable copies. The game adapter still owns its live caches.
internal static partial class GameTranslationFiles
{
    private sealed record SavedFile(string Name,string Digest);
    private sealed record Index(string Folder,Dictionary<string,SavedFile> Files);

    internal static string Root
    {
        get
        {
            if(FusionGameFolders.Enabled)return Path.Combine(AppDataPaths.Root,"exports");
            var app=new DirectoryInfo(AppContext.BaseDirectory);
            // Command-line data roots include isolated tests and independent libraries.
            bool isolated=Environment.GetCommandLineArgs().Any(arg=>arg.StartsWith("--data-root=",StringComparison.OrdinalIgnoreCase));
            var home=app.Parent?.Name=="程序"?app.Parent.Parent?.FullName:null;
            return Path.Combine(isolated?AppDataPaths.Root:home??app.FullName,"译文");
        }
    }

    private static string Exports(string exe) => FusionGameFolders.ExportsFor(TranslationCacheReset.TextRoot(exe))??Root;

    private static string Safe(string value)
    {
        string name=string.Concat(value.Take(80).Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c)).Trim().TrimEnd('.');
        if(name.Length==0)name="游戏";
        string stem=name.Split('.')[0].TrimEnd();
        if(System.Text.RegularExpressions.Regex.IsMatch(stem,@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            name="_"+name;
        return name;
    }

    private static string Child(string parent,string name)
    {
        if(name.Length==0||Path.GetFileName(name)!=name||name is "." or "..")throw new IOException("译文文件名无效。");
        string path=Path.Combine(parent,name);
        AppDataPaths.RejectReparsePoints(path);
        return path;
    }

    internal static List<(string Id,string Path)> LegacyFiles(string exe)
    {
        var result=new List<(string,string)>();
        string record=Child(TranslationCacheReset.TextRoot(exe),"translation-files-index.json");
        if(!File.Exists(record))return result;
        var index=JsonSerializer.Deserialize<Index>(File.ReadAllBytes(record))??throw new IOException("译文文件索引无法读取。");
        var folder=Child(Exports(exe),index.Folder);
        foreach(var pair in index.Files)
        {
            if(!Guid.TryParseExact(pair.Key,"N",out _))throw new IOException("旧译文文本索引无效。");
            var file=Child(folder,pair.Value.Name);
            if(File.Exists(file))result.Add((pair.Key,file));
        }
        return result;
    }

    internal static Dictionary<string,string> ReviewRows(string exe,string edition)
    {
        var file=LegacyFiles(exe).FirstOrDefault(p=>p.Id==edition).Path;
        return file==null?new(StringComparer.Ordinal):TranslationWorkspaceStore.ReadTransfer(file).Translations;
    }

    private sealed record ExportReview(string BeforeHash,string AfterHash,TranslationReviewHistory.Entry Entry);
    internal static TranslationReviewHistory.Entry ReviewNames(string exe,ApiSettings settings,TranslationWorkspaceStore store,
        TranslationReviewHistory.Line[] lines,string reason)
    {
        string root=Exports(exe),edition=settings.TranslationEditionId;
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\Fusion.TranslationFiles."+key);
        try{mutex.WaitOne();}catch(AbandonedMutexException){}
        try
        {
            string record=Child(TranslationCacheReset.TextRoot(exe),"translation-files-index.json");
            var index=JsonSerializer.Deserialize<Index>(File.ReadAllBytes(record))??throw new IOException("译文文件索引无法读取。");
            var saved=index.Files[edition];
            string file=Child(Child(root,index.Folder),saved.Name);
            string journal=record+"."+edition+".pending-name-review";
            string actual=Digest(file);
            var previous=File.Exists(journal)?JsonSerializer.Deserialize<ExportReview>(File.ReadAllBytes(journal)):null;
            if(previous!=null && actual!=previous.BeforeHash && actual!=previous.AfterHash ||
                previous==null && actual!=saved.Digest)throw new IOException("导出文件已经另行修改，请核对。");
            var entry=previous?.Entry??TranslationReviewHistory.New(reason,lines) with{NameCache="export"};
            if(!entry.Lines.Any()||entry.Lines.Any(l=>store.Snapshot().Manual.ContainsKey(l.Source)))throw new IOException("已有手动译文，需重新核对。");
            if(previous==null || actual!=previous.AfterHash)
            {
                var json=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
                var rows=json["Translations"]!.AsObject();
                foreach(var line in entry.Lines)
                {
                    if((string?)rows[line.Source]!=line.Before||line.Before==null||line.After==null)throw new IOException("原译文已经变化。");
                    rows[line.Source]=line.After;
                }
                var payload=JsonSerializer.SerializeToUtf8Bytes(json);
                string after=Convert.ToHexString(SHA256.HashData(payload));
                if(previous!=null&&previous.AfterHash!=after)throw new IOException("无法验证待恢复的导出文件。");
                if(previous==null)TranslationStorage.WriteJson(journal,new ExportReview(actual,after,entry));
                TranslationStorage.WriteBytes(file,payload);
                actual=after;
            }
            index.Files[edition]=saved with{Digest=actual};PortableDataStorage.WriteJson(record,index);
            TranslationReviewHistory.Write(store,entry);File.Delete(journal);return entry;
        }
        finally{mutex.ReleaseMutex();}
    }

    internal static string ExportName(string game,string text,string language)=>Safe(game)+"-"+Safe(text)+"-"+Safe(language)+".json";

    private static string FreeName(string parent,string basename,string extension)
    {
        for(int i=1;;i++)
        {
            string name=basename+(i==1?"":" ("+i+")")+extension;
            string path=Child(parent,name);
            if(!File.Exists(path)&&!Directory.Exists(path))return name;
        }
    }
    private static string Digest(string path)
    {
        using var stream=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void DeleteText(string exe,string id,Action commit)
    {
        string root=Exports(exe);
        string lockId=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\Fusion.TranslationFiles."+lockId);
        try{mutex.WaitOne();}catch(AbandonedMutexException){}
        try
        {
            string record=Child(TranslationCacheReset.TextRoot(exe),"translation-files-index.json");
            if(!File.Exists(record)){commit();return;}
            var index=JsonSerializer.Deserialize<Index>(File.ReadAllBytes(record))??throw new IOException("译文文件索引无法读取。");
            if(!index.Files.Remove(id,out var saved)){commit();return;}
            string folder=Child(root,index.Folder),file=Child(folder,saved.Name);
            string temporary=Child(folder,"."+Guid.NewGuid().ToString("N")+".tmp");
            bool owned=File.Exists(file)&&Digest(file)==saved.Digest;
            if(owned)File.Move(file,temporary);
            try
            {
                PortableDataStorage.WriteJson(record,index);
                commit();
            }
            catch
            {
                if(owned)File.Move(temporary,file);
                index.Files[id]=saved;
                PortableDataStorage.WriteJson(record,index);
                throw;
            }
            if(owned)File.Delete(temporary);
        }
        finally{mutex.ReleaseMutex();}
    }

    internal static string Save(string exe,string gameName,ApiSettings settings,string textName,bool openEmpty=false, IReadOnlyDictionary<string,string>? retained=null)
    {
        string root=Exports(exe);
        string lockId=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\Fusion.TranslationFiles."+lockId);
        try{mutex.WaitOne();}catch(AbandonedMutexException){}
        try
        {
            if(settings.TranslationEditionId.Length>0)
            {
                var edition=MixedGameTranslation.Read(exe).Editions.FirstOrDefault(e=>e.Id==settings.TranslationEditionId);
                if(edition is null)return "";
                textName=edition.ExportTitle;
            }
            var store=TranslationWorkspaceStore.For(exe,settings);
            var doc=store.Snapshot();
            var native=RpgTranslationCache.Load(exe,settings);
            var display=RpgTranslationCache.LoadDisplay(exe,settings);
            var entries=new Dictionary<string,string>(native.Entries,StringComparer.Ordinal);
            foreach(var pair in display.Entries)entries.TryAdd(pair.Key,pair.Value);
            if(CatalogTranslationPreparation.Read(exe,settings) is { } prepared)
            {
                var nativeProof=TranslationGlossaryCache.Load(native.Path,native.Receipts);
                var displayProof=TranslationGlossaryCache.Load(display.Path,display.Receipts);
                foreach(var (source,entry) in prepared.Entries)
                {
                    if(entries.TryAdd(source,entry.Translation) || entries[source]==entry.Translation)continue;
                    var prior=native.Entries.ContainsKey(source)?nativeProof:displayProof;
                    if(entry.GlossaryStamp==TranslationGlossary.Stamp(doc.Terms,source) &&
                        !prior.Matches(source,entries[source],doc.Terms))entries[source]=entry.Translation;
                }
            }
            if(retained is not null) foreach(var pair in retained)entries.TryAdd(pair.Key,pair.Value);
            bool hasText=entries.Count+doc.Manual.Count+doc.Terms.Count>0;
            if(!hasText&&!openEmpty)return "";
            AppDataPaths.RejectReparsePoints(root);
            Directory.CreateDirectory(root);
            string record=Child(TranslationCacheReset.TextRoot(exe),"translation-files-index.json");
            Index index;
            if(File.Exists(record))
                index=JsonSerializer.Deserialize<Index>(File.ReadAllBytes(record))??throw new IOException("译文文件索引无法读取。");
            else
            {
                index=new(FreeName(root,Safe(gameName),""),new());
                PortableDataStorage.WriteJson(record,index);
            }
            string folder=Child(root,index.Folder);
            Directory.CreateDirectory(folder);
            if(!hasText)return folder;
            string key=settings.TranslationEditionId.Length>0?settings.TranslationEditionId:MixedGameTranslation.DefaultId(settings);
            index.Files.TryGetValue(key,out var saved);
            string name=saved?.Name??FreeName(folder,Path.GetFileNameWithoutExtension(ExportName(gameName,textName,store.Language)),".json");
            string target=Child(folder,name);
            if(saved!=null && File.Exists(target) && Digest(target)==saved.Digest)
            {
                var previous=JsonSerializer.Deserialize<TranslationWorkspaceStore.Transfer>(File.ReadAllBytes(target));
                if(previous?.Translations is null || previous.Language!=store.Language)throw new IOException("原译文文件无法核验。");
                foreach(var pair in previous.Translations)entries.TryAdd(pair.Key,pair.Value);
            }
            string staged=Child(folder,"."+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                foreach(string source in store.UserSkippedSources())entries.Remove(source);
                store.Export(staged,entries,textName);
                string digest=Digest(staged);
                if(File.Exists(target))
                {
                    string existing=Digest(target);
                    if(existing==digest && saved?.Digest==digest)return folder;
                    if(existing!=saved?.Digest)
                    {
                        // Preserve edits made outside Fusion as well as unrelated files.
                        name=FreeName(folder,Path.GetFileNameWithoutExtension(ExportName(gameName,textName,store.Language)),".json");
                        target=Child(folder,name);
                    }
                }
                File.Move(staged,target,true);
                if(Digest(target)!=digest)throw new IOException("Export readback did not match the verified translation document.");
                index.Files[key]=new(name,digest);
                PortableDataStorage.WriteJson(record,index);
            }
            finally{if(File.Exists(staged))File.Delete(staged);}
            return folder;
        }
        finally{mutex.ReleaseMutex();}
    }

    internal static string SaveGame(string exe,string name,ApiSettings current,string label,bool openEmpty=false)
    {
        string folder="";
        foreach(var edition in MixedGameTranslation.Read(exe).Editions)
        {
            string saved=Save(exe,name,edition.Settings,edition.Name,openEmpty);
            if(saved.Length>0)folder=saved;
        }
        return folder;
    }

    internal static void AfterSave(string exe,string gameName,ApiSettings settings,string label)
    {
        try{Save(exe,gameName,settings,label);}
        catch(Exception ex){AppLog.Write("translation-files",SafeDiagnosticOutput.ExceptionSummary(ex));}
    }
}
