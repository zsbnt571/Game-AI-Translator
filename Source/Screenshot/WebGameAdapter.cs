using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal sealed record WebGame(string Archive,string Host,string Engine,string Prefix,string Main,string? Preload,bool Candidate,string Detail);
internal static class WebGameAdapter
{
    internal static string Hash(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s));}
    internal static string Storage(string exe)=>Path.Combine(AppDataPaths.Root,"web-adapters",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant()))));
    internal static string InGame(string exe,string relative)=>GameMakerGameAdapter.InGame(exe,relative);
    internal static string Resource(string name){using var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion."+name)??throw new IOException("缺少网页游戏翻译组件。");using var r=new StreamReader(s);return r.ReadToEnd();}
    private static readonly string[] Scripts=["ComponentFieldFormats.js","MenuTranslationParts.js","GameCharacterRuntimeBridge.js","WebGamePreload.js","WebGameMain.js","WebGameTransport.js","WebGameTranslation.js","GameFontPolicy.js","ConstructGameSpeed.js","RpgMakerGameSpeed.js","RpgMakerGallery.js","RpgMakerDataModel.js","RpgMakerPlayerMovement.js","RpgMakerTranslationBridge.js","NovelWebTranslation.js","NovelGameData.js","NovelStateBridge.js","TranslationPairsHash.js"];
    internal static string Renderer(WebGame game)=>game.Engine=="Construct 2"?
        "window.__fusionC2Catalog="+JsonSerializer.Serialize(Construct2TextCatalog.Read(game,CancellationToken.None).Texts)+";\n"+Resource("TranslationPairsHash.js")+"\n"+Resource("Construct2Translation.js"):Resource("ComponentFieldFormats.js")+"\n"+Resource("MenuTranslationParts.js")+"\n"+Resource("GameCharacterRuntimeBridge.js")+"\n"+Resource("GameFontPolicy.js")+"\n"+Resource("TranslationPairsHash.js")+"\n"+(game.Engine=="Construct 3"?"window.__fusionWebEngine='construct3';\n"+Resource("ConstructGameSpeed.js")+"\n":"")+(game.Engine.StartsWith("RPG Maker",StringComparison.Ordinal)?Resource("RpgMakerDataModel.js")+"\n"+Resource("RpgMakerPlayerMovement.js")+"\n"+Resource("RpgMakerGallery.js")+"\n"+Resource("RpgMakerGameSpeed.js")+"\n"+Resource("RpgMakerTranslationBridge.js")+"\n":NovelWebCatalog.IsNovel(game.Engine)?"window.__fusionNovelEngine="+JsonSerializer.Serialize(NovelWebCatalog.Id(game.Engine))+";\n"+Resource("NovelWebTranslation.js")+"\n"+Resource("NovelGameData.js")+"\n"+Resource("NovelStateBridge.js")+"\n":"")+Resource("WebGameTranslation.js");
    internal static string Startup(WebGame game)=>Resource("WebGameTransport.js")+"\n(function(){var t=createFusionWebTransport();if(t){window.__fusionWebTransport=t;}})();\n"+Renderer(game);
    internal static string PayloadHash()=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(Scripts.Select(Resource)))));
    private static string PayloadHash(WebGame game)=>game.Engine=="Construct 2"?
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Resource("Construct2Translation.js")+Resource("WebGameTransport.js")+Resource("TranslationPairsHash.js")))):PayloadHash();
    private static bool IntegrityEnabled(string exe)
    {
        // Respect Electron's integrity fuse. Do not disable it or alter the executable.
        byte[] marker=Encoding.ASCII.GetBytes("dL7pKGdnNz796PbbjQWNKmHXBZaB9tsX");
        using var f=File.OpenRead(exe);byte[] b=new byte[1024*1024+256];int carry=0,n;
        while((n=f.Read(b,carry,b.Length-carry))>0){int count=carry+n;int at=b.AsSpan(0,count).IndexOf(marker);if(at>=0&&at+marker.Length+7<=count)return b[at+marker.Length]==1&&b[at+marker.Length+1]>=5&&b[at+marker.Length+6]==(byte)'1';carry=Math.Min(256,count);Buffer.BlockCopy(b,count-carry,b,0,carry);}return false;
    }
    internal static WebGame? Detect(string exe)
    {
        try
        {
            string root=Path.GetDirectoryName(exe)!,archive=InGame(exe,"resources/app.asar"),host="Electron";
            if(!File.Exists(archive)&&File.Exists(InGame(exe,"resources/app/package.json")))archive=InGame(exe,"resources/app");
            if(!File.Exists(archive)&&!Directory.Exists(archive)){
                archive=InGame(exe,"package.nw");host="NW.js";
                if(!File.Exists(InGame(exe,"nw.dll")))return ConstructAssetBundle.Detect(exe);
                if(!File.Exists(archive)&&!Directory.Exists(archive)){if(!File.Exists(InGame(exe,"package.json")))return null;archive=root;}
            }
            using var a=new WebGameArchive(archive);if(!a.Contains("package.json"))return null;
            using var json=JsonDocument.Parse(a.Read("package.json",131072));
            if(!json.RootElement.TryGetProperty("main",out var prop)||prop.ValueKind!=JsonValueKind.String)return null;
            string main=WebGameArchive.SafeName(prop.GetString()!);if(!a.Contains(main))return null;
            string entryPrefix=main[..(main.LastIndexOf('/')+1)];
            if(NovelWebCatalog.Detect(a,entryPrefix) is {} novel)
            {
                bool candidate=host=="NW.js"&&main.EndsWith(".html",StringComparison.OrdinalIgnoreCase)||host=="Electron"&&Directory.Exists(archive)&&LooseElectronGameAdapter.Candidate(exe,a,main);
                return new(archive,host,novel,entryPrefix,main,null,candidate,candidate?"剧情文字预译与内嵌显示测试接入":"已识别文字引擎；此启动结构尚未接入");
            }
            foreach(string core in a.Names.Where(n=>n.EndsWith("js/rmmz_core.js",StringComparison.Ordinal)||n.EndsWith("js/rpg_core.js",StringComparison.Ordinal)).Take(16))
            {
                string prefix=core[..core.LastIndexOf("js/",StringComparison.Ordinal)];
                if(!a.Contains(prefix+"data/System.json")||!a.Contains(prefix+"index.html"))continue;
                string engine=core.EndsWith("rmmz_core.js",StringComparison.Ordinal)?"RPG Maker MZ":"RPG Maker MV";
                string? preload=null;bool capable=false;
                if(host=="NW.js")capable=main==prefix+"index.html";
                else if(main.EndsWith(".js",StringComparison.Ordinal))
                {
                    string code=a.Text(main,1024*1024);
                    var m=Regex.Match(code,"preload\\s*:\\s*(?:\\w+\\.)?(?:join|resolve)\\(\\s*(app\\.getAppPath\\(\\)|__dirname)\\s*,\\s*[\"']([^\"']+)[\"']\\s*\\)");
                    if(m.Success){preload=WebGameArchive.SafeName((m.Groups[1].Value=="__dirname"?main[..(main.LastIndexOf('/')+1)]:"")+m.Groups[2].Value);capable=a.Contains(preload)&&a.Text(preload,1024*1024).Contains("contextBridge",StringComparison.Ordinal)&&!Regex.IsMatch(code,@"sandbox\s*:\s*true");}
                    if(capable&&IntegrityEnabled(exe))capable=false;
                }
                return new(archive,host,engine,prefix,main,preload,capable,capable?"资源包剧情预译与内嵌显示测试接入":"已识别资源包；此启动或安全配置尚未接入");
            }
            if(host=="NW.js"&&a.Contains("scripts/c3runtime.js")&&a.Contains("scripts/main.js")&&a.Contains("data.json"))
            {
                string code=a.Text("scripts/main.js",4*1024*1024);
                bool candidate=!Directory.Exists(archive)&&main=="index.html"&&Regex.IsMatch(code,@"useWorker\s*:\s*(?:!1|false)")&&a.Text("scripts/c3runtime.js",16*1024*1024).Contains("Plugins.Text.Instance",StringComparison.Ordinal);
                return new(archive,host,"Construct 3","",main,null,candidate,candidate?"界面文字与剧情资源预译测试接入":"已识别 Construct 3；此线程或渲染结构尚未接入");
            }
            if(host=="NW.js"&&a.Contains(entryPrefix+"c2runtime.js")){
                bool supported=main.EndsWith(".html",StringComparison.OrdinalIgnoreCase)&&a.Contains(entryPrefix+"data.js")&&!json.RootElement.TryGetProperty("inject_js_start",out _);
                // A manifest with our own startup script remains our compatible export.
                if(json.RootElement.TryGetProperty("inject_js_start",out var inject)&&inject.ValueKind==JsonValueKind.String&&inject.GetString()==".fusion-web-start.js"&&a.Contains(".fusion-web-start.js")&&a.Contains(entryPrefix+"data.js"))supported=true;
                return new(archive,host,"Construct 2",entryPrefix,main,null,supported,supported?"文字对象与剧情资源预译测试接入":"已识别 Construct 2；此启动结构尚未接入");
            }
            if(host=="Electron"&&CocosLabelCatalog.Detect(a) is {} webRoot)
                return new(archive,host,"Cocos",webRoot,main,null,false,"已识别网页游戏文本资源；此引擎的内嵌替换尚未接入。");
            return new(archive,host,host,"",main,null,false,"已识别网页资源包；内部文本引擎尚未接入");
        }
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException){return null;}
    }
    internal static GameInfo? Game(string exe,string architecture)
    {
        var w=Detect(exe);return w is null?null:new(exe,Path.GetFileNameWithoutExtension(exe),w.Engine+" / "+w.Host,architecture,w.Detail,w.Candidate?SupportLevel.Candidate:SupportLevel.Planned,Directory.Exists(w.Archive)?w.Archive:Path.GetDirectoryName(w.Archive),w.Candidate?(w.Engine.StartsWith("RPG Maker",StringComparison.Ordinal)?"web-rpg":w.Engine=="Construct 2"?"web-construct2":NovelWebCatalog.IsNovel(w.Engine)?"web-"+NovelWebCatalog.Id(w.Engine):"web-construct"):null);
    }
    private sealed record Ledger(string Exe,string Archive,string Before,string After,string Payload,Dictionary<string,string>? Files=null);
    private static string Record(string exe)=>Path.Combine(Storage(exe),"install.json");
    internal static bool HasRecord(string exe)=>File.Exists(Record(exe))||LooseElectronGameAdapter.HasRecord(exe);
    private static Ledger Read(string exe,string? archived=null)
    {
        string record=archived??Record(exe);AppDataPaths.RejectReparsePoints(record);
        if(new FileInfo(record).Length>16384)throw new IOException("安装记录无效。");
        var r=JsonSerializer.Deserialize<Ledger>(File.ReadAllText(record))??throw new IOException("安装记录无效。");
        if(!r.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)||(r.Archive is not ("package.nw" or "resources/app.asar" or "package.json" or "package.nw/package.json")&&
            !(r.Files==null&&ConstructAssetBundle.Detect(exe) is {Host:"WebView2"} bundle&&
                string.Equals(bundle.Archive,InGame(exe,WebGameArchive.SafeName(r.Archive)),StringComparison.OrdinalIgnoreCase))))throw new IOException("安装记录不属于此游戏。");
        if(r.Archive.EndsWith("/package.json",StringComparison.Ordinal)||r.Archive=="package.json"){
            string script=r.Archive[..^"package.json".Length]+".fusion-web-start.js";
            if(r.Files is null||r.Files.Count!=1||!r.Files.ContainsKey(script))throw new IOException("启动组件记录无效。");
        }else if(r.Files is not null)throw new IOException("资源包记录无效。");
        return r;
    }
    internal static bool IsInstalled(string exe){if(LooseElectronGameAdapter.HasRecord(exe))return LooseElectronGameAdapter.IsInstalled(exe);try{var r=Read(exe);return (r.Payload==PayloadHash()||Detect(exe) is {Engine:"Construct 2"} c2&&r.Payload==PayloadHash(c2))&&Hash(InGame(exe,r.Archive))==r.After&&(r.Files is null||r.Files.All(p=>Hash(InGame(exe,p.Key))==p.Value));}catch{return false;}}
    internal static string InspectionStamp(string exe)=>exe+"|"+LooseElectronGameAdapter.Stamp(exe)+"|"+string.Join("|",new[]{Record(exe),InGame(exe,"package.nw"),InGame(exe,"resources/app.asar"),InGame(exe,"package.json"),InGame(exe,"package.nw/package.json"),InGame(exe,".fusion-web-start.js"),InGame(exe,"package.nw/.fusion-web-start.js")}.Select(p=>{var f=new FileInfo(p);return f.Exists?f.Length+":"+f.LastWriteTimeUtc.Ticks:"missing";}));
    private static void Stopped(string exe){if(FusionAdapterInstaller.ProcessState(new(exe,"","网页游戏","","",SupportLevel.Candidate,null))!=FusionGameProcessState.Stopped)throw new IOException("请先退出游戏，再准备或恢复翻译。");}
    private static Ledger? Transferred(string exe)
    {
        string storage=Storage(exe),backup=Path.Combine(storage,"original.bin");
        if(HasRecord(exe)||!File.Exists(backup)||Detect(exe) is {Host:"WebView2"})return null;
        AppDataPaths.RejectReparsePoints(backup);
        foreach(string receipt in Directory.EnumerateFiles(storage,"restored-*.json").OrderDescending())
        {
            var owned=Read(exe,receipt);string path=InGame(exe,owned.Archive);
            if(!File.Exists(path)||owned.After!=Hash(path)||owned.Before!=Hash(backup))continue;
            if(owned.Files?.Any(p=>!File.Exists(InGame(exe,p.Key))||Hash(InGame(exe,p.Key))!=p.Value)==true)continue;
            return owned;
        }
        return null;
    }
    // Receipt-less NW packages: a script name or a comment is insufficient.
    // Check both complete payloads and the one insertion at module completion.
    private static bool LegacyNw(WebGame w,WebGameArchive a,string? clean=null)
    {
        if(w.Host!="NW.js"||w.Engine is not ("Construct 3" or "Construct 2"))return false;
        const string start=".fusion-web-start.js",script=".fusion-web-renderer.js";
        var owned=new HashSet<string>([start,script],StringComparer.Ordinal);
        if(!owned.SetEquals(a.Names.Where(n=>Path.GetFileName(n).StartsWith(".fusion-web-",StringComparison.OrdinalIgnoreCase))))return false;
        var manifest=JsonNode.Parse(a.Text("package.json",131072))!.AsObject();
        if(manifest["inject_js_start"]?.ToString()!=start)return false;
        byte[] bootstrap=a.Read(start,4194304),renderer=a.Read(script,4194304);
        bool Known(string key,byte[] file)=>ArchivedTranslationComponents.Release(key,Convert.ToHexString(SHA256.HashData(file)))!=null;
        if(!bootstrap.AsSpan().EndsWith(renderer)||
            !(Known(start,bootstrap)&&Known(script,renderer))&&
            !(bootstrap.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Startup(w)))&&renderer.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Renderer(w)))))return false;
        bool c3=w.Engine=="Construct 3";
        string runtime=c3?"scripts/c3runtime.js":w.Prefix+"c2runtime.js";
        byte[] code=a.Read(runtime,c3?16*1024*1024:32*1024*1024);
        byte[] tail=Encoding.UTF8.GetBytes(c3?"\nif(self.__fusionWebInstall)self.__fusionWebInstall();\n":"\nif(window.__fusionWebInstall)window.__fusionWebInstall();\n");
        if(!code.AsSpan().EndsWith(tail)||code.AsSpan().IndexOf(tail)!=code.Length-tail.Length)return false;
        if(clean==null)return true;
        manifest.Remove("inject_js_start");
        a.Patch(clean,new Dictionary<string,byte[]>{{"package.json",Encoding.UTF8.GetBytes(manifest.ToJsonString())},{runtime,code[..^tail.Length]}},owned);
        return true;
    }
    private static bool TransferredNw(string exe)
    {
        if(HasRecord(exe)||!File.Exists(InGame(exe,"package.nw"))||Detect(exe) is not {Host:"NW.js",Candidate:true} w)return false;
        using var a=new WebGameArchive(w.Archive);
        return a.Contains(".fusion-web-start.js")&&LegacyNw(w,a);
    }
    // NW.js packages without a ledger support transactional replacement only.
    // They have no independent files the library cleanup tool can restore.
    internal static bool CanUpgrade(string exe)
    {
        try{return HasTransferred(exe)||TransferredNw(exe);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return false;}
    }
    internal static bool HasTransferred(string exe)
    {
        try{return LooseElectronGameAdapter.HasTransferred(exe)||Transferred(exe)!=null;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return false;}
    }
    // A verified backup and ledger are installed first. A session-specific
    // script only exists for a launch requested by Fusion. No saved game,
    // translation cache or reusable credential is written to the archive.
    internal static string BundleStage(string exe,WebGame game,string? code,string? restoreSession=null)
    {
        Stopped(exe);
        string storage=Storage(exe);Directory.CreateDirectory(storage);
        AppDataPaths.RejectReparsePoints(storage);
        using var gate=new FileStream(Path.Combine(storage,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        string path=game.Archive,rel=WebGameArchive.SafeName(Path.GetRelativePath(Path.GetDirectoryName(exe)!,path).Replace('\\','/'));
        string backup=Path.Combine(storage,"original.bin"),receipt=Record(exe);
        string? previous=LibraryComponentInventory.Digest(receipt);
        string actual=Hash(path),original=actual;
        if(restoreSession!=null&&(previous==null||actual!=restoreSession))return actual;
        var changes=new List<ComponentUpgrade.Change>();
        if(previous!=null)
        {
            var prior=Read(exe);
            if(prior.Archive!=rel||prior.After!=actual||prior.Before!=LibraryComponentInventory.Digest(backup))
                throw new IOException(LibraryComponentInventory.Conflict(path));
            original=prior.Before;
        }
        else
        {
            if(code!=null)throw new IOException("网页翻译组件或资源包已变化，请重新应用翻译。");
            if(!File.Exists(backup))changes.Add(ComponentUpgrade.Change.Copy(backup,null,path));
            else if(LibraryComponentInventory.Digest(backup)!=actual)throw new IOException(LibraryComponentInventory.Conflict(backup));
            using var check=new WebGameArchive(path,true);
            if(check.Text("scripts/c3runtime.js",24*1024*1024).Contains("/* Fusion Construct local session */"))
                throw new IOException(LibraryComponentInventory.Conflict(path));
        }
        string temp=Path.Combine(storage,"stage-"+Guid.NewGuid().ToString("N")+".dat");
        try
        {
            string next=original;
            if(code!=null){ConstructAssetBundle.Append(backup,temp,code);next=Hash(temp);}
            if(actual!=next)changes.Add(ComponentUpgrade.Change.Copy(path,actual,code==null?backup:temp));
            changes.Add(ComponentUpgrade.Change.Record(receipt,previous,new Ledger(Path.GetFullPath(exe),rel,original,next,PayloadHash())));
            ComponentUpgrade.Apply(changes,()=>Stopped(exe),()=>Hash(backup)==original&&IsInstalled(exe));
            return next;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static void Install(string exe)
    {
        Stopped(exe);
        if(Detect(exe) is {Host:"WebView2",Candidate:true} bundle)
        {
            if(HasRecord(exe)){if(IsInstalled(exe))return;Restore(exe);}
            BundleStage(exe,bundle,null);
            return;
        }
        if(Transferred(exe) is {} owned)
        {
            string dir=Path.Combine(Storage(exe),"transferred-"+Guid.NewGuid().ToString("N"));
            foreach(var (file,hash) in (owned.Files??new Dictionary<string,string>()).Append(new KeyValuePair<string,string>(owned.Archive,owned.After)))
            {
                string copy=Path.Combine(dir,file);Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(InGame(exe,file),copy);if(Hash(copy)!=hash)throw new IOException("组件备份失败，未安装。");
            }
            PortableDataStorage.WriteJson(Record(exe),owned);
        }
        if(HasRecord(exe)){if(IsInstalled(exe))return;Restore(exe);}
        var w=Detect(exe);if(w?.Candidate!=true)throw new EmbeddedCompatibilityException("此资源包的启动结构尚未接入。");
        if(w.Host=="Electron"&&Directory.Exists(w.Archive)){LooseElectronGameAdapter.Install(exe,w);return;}
        string storage=Storage(exe);Directory.CreateDirectory(storage);using var gate=new FileStream(Path.Combine(storage,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(Directory.Exists(w.Archive)){InstallLoose(exe,w,storage);return;}
        string before=Hash(w.Archive),backup=Path.Combine(storage,"original.bin"),stage=w.Archive+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";
        string source=w.Archive;
        if(w.Host=="NW.js")
        {
            using var original=new WebGameArchive(w.Archive);
            if(original.Names.FirstOrDefault(n=>Path.GetFileName(n).StartsWith(".fusion-web-",StringComparison.OrdinalIgnoreCase)) is {} existing)
            {
                string previous=Path.Combine(storage,"transferred-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(previous);
                source=Path.Combine(previous,"clean.nw");
                if(!LegacyNw(w,original,source))throw new IOException(LibraryComponentInventory.Conflict("package.nw / "+existing));
                string archived=Path.Combine(previous,"package.nw");File.Copy(w.Archive,archived);
                if(Hash(archived)!=before)throw new IOException("组件备份失败，未安装。");
            }
        }
        string baseline=source==w.Archive?before:Hash(source);
        if(File.Exists(backup)&&Hash(backup)!=baseline)throw new IOException("已有不同的游戏资源备份，未覆盖。");
        var changes=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        void Add(string name,string text)=>changes.Add(name,Encoding.UTF8.GetBytes(text));
        try
        {
            using(var a=new WebGameArchive(source))
            {
                string script=w.Prefix+".fusion-web-renderer.js",pre=w.Preload is null?"":w.Preload[..(w.Preload.LastIndexOf('/')+1)]+".fusion-web-preload.js";
                if(a.Names.Any(n=>n.Split('/').Last().StartsWith(".fusion-web-",StringComparison.Ordinal)))throw new IOException(LibraryComponentInventory.Refusal("资源包已有同名组件，未覆盖。"));
                string renderer=Renderer(w);
                Add(script,renderer);
                if(w.Host=="Electron")
                {
                    Add(pre,Resource("WebGameTransport.js")+"\n"+Resource("WebGamePreload.js"));
                    Add(w.Preload!,a.Text(w.Preload!,1024*1024)+"\nrequire('./.fusion-web-preload.js');\n");
                    string bootstrap=w.Main[..(w.Main.LastIndexOf('/')+1)]+".fusion-web-main.js";Add(bootstrap,Resource("WebGameMain.js"));
                    Add(w.Main,"require('./.fusion-web-main.js');\n"+a.Text(w.Main,1024*1024));
                    string html=w.Prefix+"index.html",content=a.Text(html,1024*1024);var match=Regex.Match(content,"<head(?:\\s[^>]*)?>",RegexOptions.IgnoreCase);if(!match.Success)throw new IOException("未找到可接入的页面入口。");
                    Add(html,content.Insert(match.Index+match.Length,"\n<script src=\".fusion-web-renderer.js\"></script>\n"));
                }
                else
                {
                    var manifest=JsonNode.Parse(a.Text("package.json",131072))!.AsObject();
                    if(manifest.ContainsKey("inject_js_start"))throw new IOException("游戏已有启动注入脚本，本次保留该脚本，未覆盖。");
                    Add(".fusion-web-start.js",Startup(w));
                    manifest["inject_js_start"]=".fusion-web-start.js";Add("package.json",manifest.ToJsonString());
                    // This runs at module completion, before Construct starts its runtime.
                    if(w.Engine=="Construct 2")Add(w.Prefix+"c2runtime.js",a.Text(w.Prefix+"c2runtime.js",32*1024*1024)+"\nif(window.__fusionWebInstall)window.__fusionWebInstall();\n");
                    if(w.Engine=="Construct 3")Add("scripts/c3runtime.js",a.Text("scripts/c3runtime.js",16*1024*1024)+"\nif(self.__fusionWebInstall)self.__fusionWebInstall();\n");
                }
                if(source==w.Archive&&!File.Exists(backup)){File.Copy(w.Archive,backup);if(Hash(backup)!=before)throw new IOException("资源备份校验失败。");}
                a.Patch(stage,changes);
            }
            string after=Hash(stage);if(Hash(w.Archive)!=before)throw new IOException("游戏资源正在变化，未替换。");
            if(source!=w.Archive)
            {
                var record=new Ledger(Path.GetFullPath(exe),"package.nw",baseline,after,PayloadHash(w));
                var edits=new List<ComponentUpgrade.Change>();
                if(!File.Exists(backup))edits.Add(ComponentUpgrade.Change.Copy(backup,null,source));
                edits.Add(ComponentUpgrade.Change.Copy(w.Archive,before,stage));
                edits.Add(ComponentUpgrade.Change.Record(Record(exe),null,record));
                ComponentUpgrade.Apply(edits,()=>Stopped(exe),()=>Hash(backup)==baseline&&IsInstalled(exe));
                return;
            }
            PortableDataStorage.WriteJson(Record(exe),new Ledger(Path.GetFullPath(exe),Path.GetRelativePath(Path.GetDirectoryName(exe)!,w.Archive).Replace('\\','/'),before,after,PayloadHash(w)));
            File.Move(stage,w.Archive,true);
        }
        finally{if(File.Exists(stage))File.Delete(stage);}
    }
    internal static void Restore(string exe)
    {
        if(LooseElectronGameAdapter.HasRecord(exe)){LooseElectronGameAdapter.Restore(exe);return;}
        Stopped(exe);if(!HasRecord(exe))return;string storage=Storage(exe);using var gate=new FileStream(Path.Combine(storage,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var r=Read(exe);string target=InGame(exe,r.Archive),backup=Path.Combine(storage,"original.bin"),now=Hash(target);
        if(Hash(backup)!=r.Before||(now!=r.After&&now!=r.Before))throw new IOException("组件或原始备份已被修改，未覆盖游戏资源。");
        if(r.Files is not null&&r.Files.Any(p=>!File.Exists(InGame(exe,p.Key))||Hash(InGame(exe,p.Key))!=p.Value))throw new IOException("启动组件已被修改，未覆盖。");
        if(now==r.After&&now!=r.Before){string temp=target+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";try{File.Copy(backup,temp);if(Hash(temp)!=r.Before||Hash(target)!=now)throw new IOException("恢复前校验失败。");File.Move(temp,target,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
        if(r.Files is not null)foreach(var pair in r.Files)File.Delete(InGame(exe,pair.Key));
        File.Move(Record(exe),Path.Combine(storage,"restored-"+DateTime.UtcNow.Ticks+".json"));
    }
    private static void InstallLoose(string exe,WebGame game,string storage)
    {
        string relative=Path.GetRelativePath(Path.GetDirectoryName(exe)!,game.Archive).Replace('\\','/');if(relative==".")relative="";else relative+="/";
        string manifestName=relative+"package.json",scriptName=relative+".fusion-web-start.js";
        string manifestPath=InGame(exe,manifestName),scriptPath=InGame(exe,scriptName),backup=Path.Combine(storage,"original.bin"),before=Hash(manifestPath);
        var manifest=JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        if(manifest.ContainsKey("inject_js_start")||File.Exists(scriptPath))throw new IOException("游戏已有启动脚本，未覆盖。");
        if(File.Exists(backup)&&Hash(backup)!=before)throw new IOException("已有不同的启动配置备份，未覆盖。");
        manifest["inject_js_start"]=".fusion-web-start.js";
        string temp=manifestPath+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";bool created=false,committed=false,recorded=false;string? scriptHash=null;
        try
        {
            if(!File.Exists(backup))File.Copy(manifestPath,backup);if(Hash(backup)!=before)throw new IOException("启动配置备份不一致。");
            using(var script=new FileStream(scriptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None)){created=true;var bytes=Encoding.UTF8.GetBytes(Startup(game));script.Write(bytes);script.Flush(true);}
            File.WriteAllText(temp,manifest.ToJsonString(),new UTF8Encoding(false));
            scriptHash=Hash(scriptPath);var files=new Dictionary<string,string>{{scriptName,scriptHash}};
            if(Hash(manifestPath)!=before)throw new IOException("启动配置已变化，未替换。");Stopped(exe);
            PortableDataStorage.WriteJson(Record(exe),new Ledger(Path.GetFullPath(exe),manifestName,before,Hash(temp),PayloadHash(game),files));recorded=true;
            File.Move(temp,manifestPath,true);committed=true;
        }
        finally
        {
            if(File.Exists(temp))File.Delete(temp);
            if(!committed){if(created&&File.Exists(scriptPath)&&scriptHash is not null&&Hash(scriptPath)==scriptHash)File.Delete(scriptPath);if(recorded&&File.Exists(Record(exe)))File.Delete(Record(exe));}
        }
    }
}
