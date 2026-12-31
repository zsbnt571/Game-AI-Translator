using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Reflection;

namespace ScreenshotTranslationUiTester;

// Local catalogues contain provenance, not credentials or permission to translate.
internal static class CatalogPersistence182
{
    internal static readonly string ReaderBuild=typeof(CatalogPersistence182).Assembly.ManifestModule.ModuleVersionId.ToString("N");
    internal static readonly JsonSerializerOptions Json=Options();
    private static JsonSerializerOptions Options()
    {
        var resolver=new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info=>
        {
            if(info.Kind!=JsonTypeInfoKind.Object||info.Type.Namespace!=typeof(CatalogPersistence182).Namespace)return;
            foreach(var p in info.Type.GetProperties(BindingFlags.Instance|BindingFlags.NonPublic))
            {
                if(p.GetIndexParameters().Length>0||p.GetMethod is null||p.SetMethod is null||info.Properties.Any(i=>i.Name==p.Name))continue;
                var item=info.CreateJsonPropertyInfo(p.PropertyType,p.Name);item.Get=p.GetValue;item.Set=p.SetValue;info.Properties.Add(item);
            }
        });
        return new(){TypeInfoResolver=resolver};
    }
    internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    internal static void Write<T>(string path,T value,long limit=128L*1024*1024)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(value,Json);
        if(bytes.LongLength>limit)throw new IOException("本地记录超过保存上限，原文件保留。");
        TranslationStorage.WriteBytes(path,bytes);
    }
    internal static T? Read<T>(string path,long limit=128L*1024*1024)
    {
        if(!File.Exists(path))return default;
        if(new FileInfo(path).Length>limit)throw new IOException("本地任务或目录文件超过读取上限，原文件保留。");
        return AtomicDataRead.Read(path,file=>JsonSerializer.Deserialize<T>(file,Json));
    }
    internal sealed record Source(RpgTextCatalogResult Core,string[]? Trusted,string[]? Unlocalized,string[]? Priority,string[]? Skipped)
    {
        internal static Source? From(RpgTextCatalogResult? r)=>r is null?null:new(r with{TrustedSourceTexts=null,UnlocalizedSourceTexts=null,PrioritySourceTexts=null,SkippedSourceTexts=null},r.TrustedSourceTexts?.ToArray(),r.UnlocalizedSourceTexts?.ToArray(),r.PrioritySourceTexts?.ToArray(),r.SkippedSourceTexts?.ToArray());
        internal RpgTextCatalogResult Restore()=>Core with{TrustedSourceTexts=Trusted?.ToHashSet(StringComparer.Ordinal),UnlocalizedSourceTexts=Unlocalized?.ToHashSet(StringComparer.Ordinal),PrioritySourceTexts=Priority?.ToHashSet(StringComparer.Ordinal),SkippedSourceTexts=Skipped?.ToHashSet(StringComparer.Ordinal)};
    }
    internal sealed record Snapshot(ExperimentalRpgCatalog.Result Catalog,Source? Source)
    {
        internal static Snapshot From(ExperimentalRpgCatalog.Result c)=>new(c with{SourceCatalog=null},Source.From(c.SourceCatalog));
        internal ExperimentalRpgCatalog.Result Restore()=>Catalog with{SourceCatalog=Source?.Restore()};
    }
    internal sealed record Input(string Path,long Length,long Modified);
    internal static Input[] Inputs(GameInfo game,CancellationToken token)
    {
        string root=Path.GetDirectoryName(game.ExePath)!;
        IEnumerable<string> selected;
        if(game.AdapterId=="renpy")
        {
            selected=RenpyOfflineCatalog.Files(Path.Combine(root,"game"),token);
            string common=Path.Combine(root,"renpy","common");
            if(Directory.Exists(common))selected=selected.Concat(RenpyOfflineCatalog.Files(common,token));
        }
        else if(game.AdapterId is "godot3" or "godot4" && GodotGameAdapter.Detect(game.ExePath) is {} pack)selected=[pack.PackPath];
        else if(game.AdapterId=="unreal" && UnrealGameAdapter.Detect(game.ExePath) is {} unreal)
            selected=[unreal.Runtime,..UnrealGameAdapter.CatalogPackages(unreal)];
        else return Inputs(root,token);
        return selected.Order(StringComparer.OrdinalIgnoreCase).Select(path=>
        {
            token.ThrowIfCancellationRequested();var file=new FileInfo(path);
            return new Input(Path.GetRelativePath(root,path),file.Length,file.LastWriteTimeUtc.Ticks);
        }).ToArray();
    }
    internal static Input[] Inputs(string root,CancellationToken token)
    {
        var result=new List<Input>();var pending=new Stack<string>();pending.Push(root);
        while(pending.Count>0)
        {
            token.ThrowIfCancellationRequested();string directory=pending.Pop();
            foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos().OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if((entry.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("资源目录包含链接，未复用整库快照。");
                if(entry is DirectoryInfo)
                {if(entry.Name is not ".git" and not "logs" and not "Screenshots" and not "saves")pending.Push(entry.FullName);continue;}
                if(result.Count>=250000)throw new IOException("资源目录超过本次索引上限。");
                var file=(FileInfo)entry;result.Add(new(Path.GetRelativePath(root,file.FullName),file.Length,file.LastWriteTimeUtc.Ticks));
            }
        }
        return result.OrderBy(i=>i.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    // Localized game updates sometimes preserve timestamps and file length.
    // Hash small, directly consumed text resources only. Do not scan unrelated
    // documents, player saves, images or large archives for text.
    internal static string TextDigest(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length>16L*1024*1024)return "";
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    internal static string GameStamp(GameInfo game,CancellationToken token)
    {
        var inputs=Inputs(game,token);
        string basic=Stamp(inputs);
        bool unity=game.AdapterId is "unity-mono" or "unity-il2cpp";
        if(!unity&&game.Engine is not ("RPG Maker MV" or "RPG Maker MZ" or "GameMaker" or AirLanguageCatalog.Engine or ExternalLocaleCatalog.Cocos or ExternalLocaleCatalog.Love or "Ren’Py"))return basic;
        string root=Path.GetDirectoryName(game.ExePath)!;
        var extra=new StringBuilder();long bytes=0;int count=0;
        foreach(var input in inputs)
        {
            token.ThrowIfCancellationRequested();
            string p=input.Path.Replace('\\','/').ToLowerInvariant();
            bool eligible=game.Engine switch
            {
                _ when unity=>(p.StartsWith("localizedata/")&&p.EndsWith(".json"))||(p.StartsWith("language/")&&p.EndsWith(".xml"))||
                    (p.Contains("_data/streamingassets/")&&Path.GetExtension(p) is ".json" or ".csv" or ".tsv" or ".txt" or ".ink" or ".yarn" or ".xml" or ".resx" or ".nani" or ".character" or ".story"),
                "RPG Maker MV" or "RPG Maker MZ" => ((p.StartsWith("data/")||p.StartsWith("www/data/")||
                    p.StartsWith("locales/")||p.StartsWith("www/locales/"))&&p.EndsWith(".json"))||
                    p is "js/plugins.js" or "www/js/plugins.js" or "package.json" or "www/package.json",
                "GameMaker"=>p=="languages/languages.csv"||!p.Contains('/')&&Path.GetExtension(p) is ".csv" or ".tsv",
                ExternalLocaleCatalog.Cocos=>p is "resources/event/data_word.plist" or "resources/event/data_common.plist",
                AirLanguageCatalog.Engine=>p.StartsWith("localization/")&&p.EndsWith(".json"),
                ExternalLocaleCatalog.Love=>p.StartsWith("locale/")&&p.EndsWith(".azr"),
                _=>p.EndsWith(".rpy")||p.EndsWith(".rpyc")
            };
            if(!eligible||input.Length>16L*1024*1024)continue;
            if(++count>4096||(bytes+=input.Length)>128L*1024*1024)break;
            extra.Append(input.Path).Append('|').AppendLine(TextDigest(Path.Combine(root,input.Path)));
        }
        return extra.Length==0?basic:Hash(basic+"\n"+extra);
    }
    internal static string Stamp(IEnumerable<Input> inputs)=>Hash(string.Join('\n',inputs.Select(i=>$"{i.Path}|{i.Length}|{i.Modified}")));
}

internal sealed class CatalogScan182 : IDisposable
{
    internal sealed record Progress(string Resource,int Completed,int Reused,int Pending,double Seconds,string Reason="");
    private static readonly AsyncLocal<CatalogScan182?> ambient=new();
    internal static CatalogScan182? Current=>ambient.Value;
    private readonly CatalogScan182? previous;
    private readonly Action<Progress>? changed;
    private readonly System.Diagnostics.Stopwatch watch=System.Diagnostics.Stopwatch.StartNew();
    internal string Root {get;}
    internal bool Force {get;}
    internal bool ComparisonOnly {get;}
    internal int Completed,Reused,Pending;
    private long last;
    internal CatalogScan182(string exe,Action<Progress>? progress=null,bool force=false,bool comparisonOnly=false)
    {if(force)GameNativeLocalization.Invalidate(exe);Root=Path.Combine(TranslationRoute.DataRoot(exe),"catalog-scan-182");changed=progress;Force=force;ComparisonOnly=comparisonOnly;previous=ambient.Value;ambient.Value=this;}
    internal void Report(string resource,string reason="",bool immediate=false)
    {
        long now=watch.ElapsedMilliseconds;if(!immediate&&now-last<250)return;last=now;
        changed?.Invoke(new(resource,Completed,Reused,Pending,watch.Elapsed.TotalSeconds,reason));
    }
    public void Dispose(){ambient.Value=previous;}
}

internal static class CatalogRead182
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,SemaphoreSlim> gates=new(StringComparer.OrdinalIgnoreCase);
    internal sealed record Cache(int Version,string Engine,string Adapter,string Language,string Inputs,CatalogPersistence182.Snapshot Snapshot,string Reader);
    internal static ExperimentalRpgCatalog.Result Read(GameInfo game,ApiSettings profile,CancellationToken token,bool collect,
        Func<ExperimentalRpgCatalog.Result> read)
    {
        using var own=CatalogScan182.Current is null?new CatalogScan182(game.ExePath):null;
        var scan=CatalogScan182.Current!;
        string language=string.Join('|',profile.SourceLanguage,profile.CatalogLanguageHint,string.Join(',',TranslationLanguagePolicy.Selected(profile)));
        string path=Path.Combine(scan.Root,"catalog-"+CatalogPersistence182.Hash(language)+".json");
        var gate=gates.GetOrAdd(scan.Root,_=>new(1,1));gate.Wait(token);
        try
        {
            token.ThrowIfCancellationRequested();scan.Report("资源索引","检查文件大小、修改时间及读取器版本",true);
            string? stamp=null;
            try{stamp=CatalogPersistence182.GameStamp(game,token);}
            catch(IOException){scan.Report("资源索引","无法完整核对目录，本次重新读取",true);}
            catch(UnauthorizedAccessException){scan.Report("资源索引","目录无法完整访问，本次重新读取",true);}
            Cache? cached=null;
            try{cached=CatalogPersistence182.Read<Cache>(path);}catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException){/* An invalid cache is never authority. */}
            if(!collect&&!scan.Force&&stamp is not null&&cached is {Version:1}&&cached.Reader==CatalogPersistence182.ReaderBuild&&cached.Engine==game.Engine&&cached.Adapter==(game.AdapterId??"")&&cached.Language==language&&cached.Inputs==stamp&&cached.Snapshot.Catalog.Complete)
            {
                var restored=cached.Snapshot.Restore();scan.Reused=restored.SourceCatalog?.Files??restored.Files.Length;scan.Completed=scan.Reused;scan.Report("目录快照","文件索引未变化，复用已完成的读取结果",true);
                // The read snapshot is shared by source-language selection, but
                // translation history belongs to the chosen provider profile.
                if(!scan.ComparisonOnly)CatalogVersions182.Capture(game,profile,restored,"复用资源目录");
                return restored;
            }
            if(!scan.Force&&cached is not null&&stamp is not null&&cached.Inputs!=stamp)
                GameNativeLocalization.Invalidate(game.ExePath);
            var result=read();token.ThrowIfCancellationRequested();
            if(scan.ComparisonOnly)return result;
            // Guard the inventory across decoding. A game updating during a scan
            // must not publish a reusable snapshot of mixed versions.
            if(stamp is not null&&stamp==CatalogPersistence182.GameStamp(game,token))
            {
                bool comparable=cached is {Version:1}&&cached.Engine==game.Engine&&cached.Adapter==(game.AdapterId??"")&&cached.Language==language;
                result=CatalogIncrement.Compare(result,comparable?cached!.Snapshot.Restore():null,token);
                // An empty failed scan cannot replace a valid comparison baseline.
                if(result.Complete||result.Entries.Length>0)
                    CatalogPersistence182.Write(path,new Cache(1,game.Engine,game.AdapterId??"",language,stamp,CatalogPersistence182.Snapshot.From(result),CatalogPersistence182.ReaderBuild));
            }
            CatalogVersions182.Capture(game,profile,result,"读取资源");
            scan.Report("读取完成",result.Complete?"本次支持字段已读完":"部分完成；可继续读取，未支持区域不会被标为完成",true);
            return result;
        }
        finally{gate.Release();}
    }
}
