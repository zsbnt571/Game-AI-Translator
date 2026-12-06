using System.IO.Compression;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static partial class MixedGameTranslation
{
    internal static GameTranslationEdition? Current(GameTranslationEditions state,ApiSettings settings)
    {
        string lang=FusionConfiguration.NormalizeLanguage(settings.TargetLanguage);
        string? id=state.CurrentByLanguage.GetValueOrDefault(lang)??state.Mix?.DisplayOnlyId??state.Mix?.ProducerId;
        var candidates=state.Editions.Where(e=>SameLanguage(e.Settings,settings));
        return candidates.FirstOrDefault(e=>e.Id==id)??candidates.FirstOrDefault();
    }

    private static string WithLanguage(string name,ApiSettings settings)
    {
        string suffix=" · "+TargetLanguageDisplay.DisplayFromCode(FusionConfiguration.NormalizeLanguage(settings.TargetLanguage));
        name=name.Trim();
        if(name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))name=name[..^suffix.Length];
        if(name.Length>100-suffix.Length)name=name[..(100-suffix.Length)];
        return name+suffix;
    }
    internal static string DefaultName(ApiSettings settings)=>WithLanguage(settings.Model,settings);
    private static string DateName(string name,DateTime updated)=>(name.Length>92?name[..92]:name)+" · "+updated.ToString("MM-dd",System.Globalization.CultureInfo.InvariantCulture);

    internal static void Rename(string exe,string id,string name)
    {
        name=name.Trim();
        if(name.Length is 0 or >100||name.Any(char.IsControl))throw new IOException("请输入 1 到 100 个字符的文本名称。");
        lock(locks.GetOrAdd(LockKey(exe),_=>new()))
        {
            var state=Read(exe);
            var text=state.Editions.Single(e=>e.Id==id);
            PortableDataStorage.WriteJson(PathFor(exe),state with{
                Editions=state.Editions.Select(e=>e.Id==id?e with{Name=name,DefaultTextName=text.ExportTitle}:e).ToArray()});
        }
    }

    internal static ApiSettings ForGame(string exe,ApiSettings settings,string profileId,string profileName,bool create=false,bool selectLanguage=false)
    {
        settings=ApiSettingsSnapshot.Copy(settings);
        settings.TranslationEditionId="";settings.TranslationStorageKey="";
        lock(locks.GetOrAdd(LockKey(exe),_=>new()))
        {
            var state=Migrate(exe,settings,profileId,profileName);
            var selected=Current(state,settings);
            string lang=FusionConfiguration.NormalizeLanguage(settings.TargetLanguage);
            bool newLanguage=selectLanguage&&state.Editions.Length>0&&!state.CurrentByLanguage.ContainsKey(lang);
            if(selected is null&&(create||newLanguage))
            {
                var glossary=TranslationCacheReset.Read(exe)?.TextGeneration is null?new TranslationWorkspaceStore.Document():
                    TranslationWorkspaceStore.GlossaryOnly(TranslationWorkspaceStore.For(exe,settings).Snapshot());
                selected=Store(exe,Guid.NewGuid().ToString("N"),DefaultName(settings),profileId,settings,"新建版本",glossary,null);
                Select(exe,new(selected.Id,selected.Id,true));
            }
            var result=selected?.Bind(settings)??ApiSettingsSnapshot.Copy(settings);
            result.TextProfileId=profileId;
            result.TextProfileName=profileName;
            return result;
        }
    }

    private static DateTime LastUpdate(string exe,GameTranslationEdition text,string? export)
    {
        string key=text.StorageKey??RpgTranslationCache.Id(text.Settings,RpgTranslationCache.Endpoint(text.Settings.ApiUrl));
        string cache=TranslationCacheReset.DirectoryFor(exe);
        string workspace=TranslationWorkspaceStore.For(exe,text.Settings).FilePath;
        string[] files=[workspace,Path.Combine(cache,key+".json"),Path.Combine(cache,key+".display.json"),Path.Combine(cache,key+".prepared.json")];
        return files.Append(export).Where(File.Exists).Select(p=>File.GetLastWriteTime(p!)).DefaultIfEmpty(File.GetLastWriteTime(PathFor(exe))).Max();
    }

    private static int TranslationCount(string exe,ApiSettings settings)
    {
        var rows=RpgTranslationCache.Load(exe,settings).Entries;
        foreach(var pair in RpgTranslationCache.LoadDisplay(exe,settings).Entries)rows.TryAdd(pair.Key,pair.Value);
        foreach(var pair in TranslationWorkspaceStore.For(exe,settings).Snapshot().Manual)rows[pair.Key]=pair.Value;
        return rows.Count(p=>!string.IsNullOrWhiteSpace(p.Key)&&!string.IsNullOrWhiteSpace(p.Value));
    }

    private static HashSet<string> LegacyCacheKeys(string directory)
    {
        var result=new HashSet<string>(StringComparer.Ordinal);
        if(!Directory.Exists(directory))return result;
        foreach(var path in Directory.EnumerateFiles(directory))
        {
            string name=Path.GetFileName(path);
            if(name.Length<69||name[64]!='.'||!name[..64].All(Uri.IsHexDigit))continue;
            string suffix=name[64..];
            if(suffix.EndsWith(".previous",StringComparison.Ordinal))suffix=suffix[..^9];
            if(suffix.EndsWith(".recovered.json",StringComparison.Ordinal))suffix=suffix[..^15];
            if(suffix is ".json" or ".prepared.json" or ".display.json")result.Add(name[..64]);
        }
        return result;
    }

    private static void RecoverDefaults(HashSet<string> keys,List<GameTranslationEdition> editions,
        ApiSettings current,string profileId,string profileName)
    {
        foreach(var text in editions)
        {
            keys.Remove(text.StorageKey??RpgTranslationCache.Id(text.Settings,RpgTranslationCache.Endpoint(text.Settings.ApiUrl)));
        }
        if(keys.Count==0)return;
        void Match(ApiSettings candidate,string id,string name)
        {
            var copy=ApiSettingsSnapshot.Copy(candidate);
            copy.ApiKey="";copy.TranslationEditionId="";copy.TranslationStorageKey="";
            void Try()
            {
                string key=RpgTranslationCache.Id(copy,RpgTranslationCache.Endpoint(copy.ApiUrl));
                if(keys.Remove(key)&&editions.All(e=>e.Id!=key[..32]))
                    editions.Add(new(key[..32],name,id,ApiSettingsSnapshot.Copy(copy),"默认译文"){StorageKey=key});
            }
            Try();
            copy.PromptPresetId="";copy.PromptPresetText="";Try();
            copy.CustomTranslationPrompt="";Try();
            copy.AdvancedApiParameters="";Try();
        }
        Match(current,profileId,profileName);
        if(keys.Count==0)return;
        var config=new FusionConfiguration();
        foreach(var pair in config.State.Profiles)
        {
            var applied=ApiSettingsSnapshot.Copy(current);
            FusionConfiguration.ApplyConnection(applied,pair.Value);
            Match(applied,pair.Key,config.Name(pair.Key));
            Match(pair.Value,pair.Key,config.Name(pair.Key));
        }
        foreach(var e in editions.Where(e=>e.ProfileId.Length>0).ToArray())
            Match(e.Settings,e.ProfileId,config.State.Profiles.ContainsKey(e.ProfileId)?config.Name(e.ProfileId):e.Name);
    }

    private static GameTranslationEditions Migrate(string exe,ApiSettings current,string profileId,string profileName)
    {
        var state=Read(exe);
        if(state.Schema==2)return state;
        string manifest=PathFor(exe),root=Path.GetDirectoryName(manifest)!;
        var cache=TranslationCacheReset.DirectoryFor(exe);
        string key=RpgTranslationCache.Id(current,RpgTranslationCache.Endpoint(current.ApiUrl));
        var keys=LegacyCacheKeys(cache);
        bool legacyCache=keys.Contains(key);
        var legacyWorkspace=TranslationWorkspaceStore.For(exe,current).FilePath;
        if(!File.Exists(manifest)&&!File.Exists(Path.Combine(root,"translation-files-index.json"))&&keys.Count==0&&!File.Exists(legacyWorkspace))
            return new(2,[],null);
        var files=GameTranslationFiles.LegacyFiles(exe);
        // All source files stay in place. Publish the new selection only after the new workspaces exist.
        string backup=Backup(exe,root,files.Select(f=>f.Path));
        List<string> created=[];
        try
        {
            var editions=state.Editions.ToList();
            if((legacyCache||File.Exists(legacyWorkspace))&&!editions.Any(e=>e.Id==key[..32])&&!files.Any(f=>f.Id==key[..32]))
                editions.Add(new(key[..32],profileName,profileId,ApiSettingsSnapshot.Copy(current),"默认译文"));
            foreach(var file in files.Where(f=>editions.All(e=>e.Id!=f.Id)))
            {
                var transfer=TranslationWorkspaceStore.ReadTransfer(file.Path,out _);
                var settings=ApiSettingsSnapshot.Copy(current);
                settings.TargetLanguage=transfer.Language;
                string label=string.IsNullOrWhiteSpace(transfer.TextName)?profileName:transfer.TextName;
                string? oldKey=Directory.Exists(cache)?Directory.EnumerateFiles(cache,file.Id+"*").Select(p=>Path.GetFileName(p).Split('.')[0])
                    .FirstOrDefault(s=>s.Length==64&&s.All(Uri.IsHexDigit)):null;
                editions.Add(new(file.Id,label,profileId,settings,"默认译文"){StorageKey=oldKey??(file.Id+file.Id)});
            }
            RecoverDefaults(keys,editions,current,profileId,profileName);
            foreach(var unmatched in keys)
            {
                foreach(var path in Directory.EnumerateFiles(cache,unmatched+"*"))
                {
                    string suffix=Path.GetFileName(path)[64..];
                    if(suffix is not (".json" or ".prepared.json" or ".display.json" or ".json.recovered.json" or ".display.json.recovered.json"))continue;
                    using var document=JsonDocument.Parse(File.ReadAllBytes(path));
                    var rows=document.RootElement;
                    if(suffix==".prepared.json")rows=rows.GetProperty("Entries");
                    if(rows.EnumerateObject().Any())
                        throw new IOException("旧缓存缺少可核对的方案和语言，已保留原文件："+Path.GetFileName(path));
                }
            }
            var dates=editions.ToDictionary(e=>e.Id,e=>LastUpdate(exe,e,files.FirstOrDefault(f=>f.Id==e.Id).Path));
            var titles=editions.ToDictionary(e=>e.Id,e=>e.Origin=="默认译文"||!e.Archive?DefaultName(e.Settings):WithLanguage(e.Name,e.Settings));
            var duplicates=titles.Values.GroupBy(v=>v,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1)
                .Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<editions.Count;i++)
            {
                var e=editions[i];
                string baseName=titles[e.Id];
                string name=duplicates.Contains(baseName)?DateName(baseName,dates[e.Id]):baseName;
                if(e.Origin!="默认译文")
                {
                    editions[i]=e with{Name=(e.Archive?name:e.Name),DefaultTextName=name};
                    continue;
                }
                string oldKey=e.StorageKey??RpgTranslationCache.Id(e.Settings,RpgTranslationCache.Endpoint(e.Settings.ApiUrl));
                var settings=ApiSettingsSnapshot.Copy(e.Settings);
                settings.ApiKey="";settings.TranslationEditionId=e.Id;settings.TranslationStorageKey=oldKey;
                var prior=ApiSettingsSnapshot.Copy(settings);prior.TranslationEditionId="";prior.TranslationStorageKey="";
                var raw=TranslationWorkspaceStore.For(exe,prior).FilePath;
                var dest=TranslationWorkspaceStore.For(exe,settings).FilePath;
                var doc=File.Exists(raw)?JsonSerializer.Deserialize<TranslationWorkspaceStore.Document>(File.ReadAllBytes(raw))
                    ??throw new IOException("旧译文工作区为空。"):new();
                var machine=RpgTranslationCache.Load(exe,settings).Entries;
                foreach(var pair in RpgTranslationCache.LoadDisplay(exe,settings).Entries)machine.TryAdd(pair.Key,pair.Value);
                if(RpgTranslationCache.Id(prior,RpgTranslationCache.Endpoint(prior.ApiUrl))==oldKey)
                {
                    var old=RpgTranslationCache.Load(exe,prior).Entries;
                    foreach(var pair in RpgTranslationCache.LoadDisplay(exe,prior).Entries)old.TryAdd(pair.Key,pair.Value);
                    foreach(var pair in old)
                        if(!machine.ContainsKey(pair.Key))doc.Manual.TryAdd(pair.Key,pair.Value);
                }
                var exported=files.FirstOrDefault(f=>f.Id==e.Id);
                if(exported.Path is not null)
                {
                    var transfer=TranslationWorkspaceStore.ReadTransfer(exported.Path,out _);
                    foreach(var pair in transfer.Translations)
                        if(machine.GetValueOrDefault(pair.Key)!=pair.Value)doc.Manual.TryAdd(pair.Key,pair.Value);
                    foreach(var pair in transfer.Terms)
                        if(doc.Terms.TryAdd(pair.Key,pair.Value)&&transfer.TermRules.TryGetValue(pair.Key,out var rule))doc.TermRules[pair.Key]=rule;
                }
                if(!File.Exists(dest))
                {
                    PortableDataStorage.WriteJson(dest,doc);created.Add(dest);
                    _=TranslationWorkspaceStore.For(exe,settings).Snapshot(true);
                }
                editions[i]=e with{Name=name,DefaultTextName=name,Settings=settings,Origin="译文文本",StorageKey=oldKey};
            }
            string? oldSelection=state.Mix?.DisplayOnlyId??state.Mix?.ProducerId;
            var currentByLanguage=editions.GroupBy(e=>FusionConfiguration.NormalizeLanguage(e.Settings.TargetLanguage))
                .ToDictionary(g=>g.Key,g=>g.OrderByDescending(e=>TranslationCount(exe,e.Settings))
                    .ThenByDescending(e=>e.Id==(state.CurrentByLanguage.GetValueOrDefault(g.Key)??oldSelection))
                    .ThenByDescending(e=>dates[e.Id]).First().Id);
            currentByLanguage.TryGetValue(FusionConfiguration.NormalizeLanguage(current.TargetLanguage),out var selection);
            var migrated=new GameTranslationEditions(2,editions.ToArray(),selection is null?null:new(selection,selection,true))
                {CurrentByLanguage=currentByLanguage};
            PortableDataStorage.WriteJson(manifest,migrated);
            return migrated;
        }
        catch(Exception ex)
        {
            foreach(var file in created)if(File.Exists(file))File.Delete(file);
            throw new IOException("译文迁移未完成，原有数据可从此处恢复："+backup,ex);
        }
    }

    private static string Backup(string exe,string root,IEnumerable<string> exports)
    {
        string folder=Path.Combine(AppDataPaths.Root,"译文迁移备份",CatalogPersistence182.Hash(Path.GetFullPath(root).ToUpperInvariant()));
        AppDataPaths.RejectReparsePoints(folder);
        Directory.CreateDirectory(folder);
        string target=Path.Combine(folder,"迁移前.zip");
        if(File.Exists(target))return target;
        string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                void Add(string path,string entry){if(TranslationStorage.IsStagingFile(path))return;AppDataPaths.RejectReparsePoints(path);zip.CreateEntryFromFile(path,entry,CompressionLevel.Fastest);}
                foreach(var sub in new[]{"translations","translation-workspace"})
                {
                    var dir=Path.Combine(root,sub);
                    if(Directory.Exists(dir))
                        foreach(var p in Directory.EnumerateFiles(dir,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint}))
                            Add(p,"游戏数据/"+Path.GetRelativePath(root,p));
                }
                foreach(var pattern in new[]{"mixed-translation.json*","translation-files-index.json*","machine-cache-reset.json*"})
                    foreach(var p in Directory.EnumerateFiles(root,pattern))Add(p,"游戏数据/"+Path.GetFileName(p));
                foreach(var p in exports.Distinct(StringComparer.OrdinalIgnoreCase))Add(p,"译文/"+Path.GetFileName(p));
            }
            using(var verify=ZipFile.OpenRead(temp))
                foreach(var entry in verify.Entries){using var stream=entry.Open();stream.CopyTo(Stream.Null);}
            File.Move(temp,target);
            return target;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,int> writers=new(StringComparer.OrdinalIgnoreCase);
    private sealed class PreparationLease(string path):IDisposable
    {
        public void Dispose(){lock(locks.GetOrAdd(path,_=>new())){if(writers[path]<=1)writers.TryRemove(path,out _);else writers[path]--;}}
    }

    internal static IDisposable Preparing(string exe,ApiSettings settings)
    {
        string path=LockKey(exe);
        lock(locks.GetOrAdd(path,_=>new()))
        {
            if(settings.TextProfileName.Length>0&&Current(Read(exe),settings)?.Id!=settings.TranslationEditionId)
                throw new IOException("当前译文文本已更改，请重新开始预译。");
            writers.AddOrUpdate(path,1,(_,n)=>n+1);
            return new PreparationLease(path);
        }
    }

    private static void CheckWriters(string exe)
    {
        if(writers.ContainsKey(LockKey(exe)))throw new IOException("请先暂停正在执行的预译，再切换或删除文本。");
    }

    internal static void Remove(string exe,string id)
    {
        lock(locks.GetOrAdd(LockKey(exe),_=>new()))
        {
            var state=Read(exe);
            CheckWriters(exe);
            var removed=state.Editions.Single(e=>e.Id==id);
            var remaining=state.Editions.Where(e=>e.Id!=id).ToArray();
            var next=remaining.FirstOrDefault(e=>SameLanguage(e.Settings,removed.Settings));
            string lang=FusionConfiguration.NormalizeLanguage(removed.Settings.TargetLanguage);
            if(next is null||state.CurrentByLanguage.GetValueOrDefault(lang)==id)
            {
                if(next is null)state.CurrentByLanguage[lang]="";
                else state.CurrentByLanguage[lang]=next.Id;
            }
            var choice=state.Mix;
            if(choice?.ProducerId==id)choice=next is null?null:new(next.Id,next.Id,true);
            GameTranslationFiles.DeleteText(exe,id,()=>PortableDataStorage.WriteJson(PathFor(exe),state with{Editions=remaining,Mix=choice}));
        }
    }
}
