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
    internal static string Isolate(string source)=>Resource("ScriptIsolation.js").Replace("/* FUSION_COMPONENT */",source,StringComparison.Ordinal);
    internal static string Renderer(WebGame game)=>Isolate(PreviousRenderer(game));
    private static string PreviousRenderer(WebGame game)=>game.Engine=="Construct 2"?
        "window.__fusionC2Catalog="+JsonSerializer.Serialize(Construct2TextCatalog.Read(game,CancellationToken.None).Texts)+";\n"+Resource("TranslationPairsHash.js")+"\n"+Resource("Construct2Translation.js"):Resource("ComponentFieldFormats.js")+"\n"+Resource("MenuTranslationParts.js")+"\n"+Resource("GameCharacterRuntimeBridge.js")+"\n"+Resource("GameFontPolicy.js")+"\n"+Resource("TranslationPairsHash.js")+"\n"+(game.Engine==GDevelopCatalog.Engine?"window.__fusionWebEngine='gdevelop';\n"+Resource("GDevelopTranslation.js")+"\n":game.Engine=="Construct 3"?"window.__fusionWebEngine='construct3';\n"+Resource("ConstructGameSpeed.js")+"\n":"")+(game.Engine.StartsWith("RPG Maker",StringComparison.Ordinal)?Resource("RpgMakerDataModel.js")+"\n"+Resource("RpgMakerPlayerMovement.js")+"\n"+Resource("RpgMakerGallery.js")+"\n"+Resource("RpgMakerGameSpeed.js")+"\n"+Resource("RpgMakerTranslationBridge.js")+"\n":NovelWebCatalog.IsNovel(game.Engine)?"window.__fusionNovelEngine="+JsonSerializer.Serialize(NovelWebCatalog.Id(game.Engine))+";\n"+Resource("NovelWebTranslation.js")+"\n"+Resource("NovelGameData.js")+"\n"+Resource("NovelStateBridge.js")+"\n":"")+Resource("WebGameTranslation.js");
    private static string Transport()=>Resource("WebGameTransport.js")+"\n(function(){var t=createFusionWebTransport();if(t){window.__fusionWebTransport=t;}})();\n";
    internal static string Startup(WebGame game)=>Isolate(Transport())+Renderer(game);
    internal static string PayloadHash()=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Isolate(string.Concat(Scripts.Select(Resource))))));
    private static string PayloadHash(WebGame game)=>game.Engine==GDevelopCatalog.Engine?
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PayloadHash()+Resource("GDevelopTranslation.js")))):game.Engine=="Construct 2"?
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Isolate(Resource("Construct2Translation.js")+Resource("WebGameTransport.js")+Resource("TranslationPairsHash.js"))))):PayloadHash();
    internal static string AdapterId(WebGame w)=>w.Engine==ElectronDialogueCatalog.Engine?ElectronDialogueCatalog.Id:w.Engine.StartsWith("RPG Maker",StringComparison.Ordinal)?"web-rpg":w.Engine==GDevelopCatalog.Engine?"web-gdevelop":w.Engine=="Construct 2"?"web-construct2":NovelWebCatalog.IsNovel(w.Engine)?"web-"+NovelWebCatalog.Id(w.Engine):"web-construct";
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
            if(GDevelopCatalog.Detect(a,host,main) is {} gdPrefix)
            {
                bool candidate=host=="NW.js"?main==gdPrefix+"index.html":
                    host=="Electron"&&File.Exists(archive)&&a.UnreadableEntries==0&&
                    LooseElectronGameAdapter.Candidate(exe,a,main,gdPrefix)&&!IntegrityEnabled(exe);
                return new(archive,host,GDevelopCatalog.Engine,gdPrefix,main,null,candidate,
                    candidate?"剧情文字预译与内嵌显示测试接入":"已识别文字引擎；此启动结构尚未接入");
            }
            if(NovelWebCatalog.Detect(a,entryPrefix) is {} novel)
            {
                bool candidate=host=="NW.js"&&main.EndsWith(".html",StringComparison.OrdinalIgnoreCase)||host=="Electron"&&entryPrefix.Length==0&&LooseElectronGameAdapter.Candidate(exe,a,main)
                    &&(Directory.Exists(archive)||a.UnreadableEntries==0&&!IntegrityEnabled(exe));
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
                    // Loose games use the renderer's existing Node access. The
                    // preload route only applies to the packed installer.
                    if(Directory.Exists(archive))
                    {
                        capable=prefix.Length==0&&LooseElectronGameAdapter.Candidate(exe,a,main);
                        preload=null;
                    }
                    else
                    {
                        if(!capable&&prefix.Length==0&&a.UnreadableEntries==0&&LooseElectronGameAdapter.Candidate(exe,a,main))
                        {capable=true;preload=null;}
                        if(capable&&IntegrityEnabled(exe))capable=false;
                    }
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
            if(host=="Electron"&&ElectronDialogueCatalog.Detect(a))
                return new(archive,host,ElectronDialogueCatalog.Engine,"",main,null,true,"本地对话文本预译；启动翻译时连接本机调试端口。");
            return new(archive,host,host,"",main,null,false,"已识别网页资源包；内部文本引擎尚未接入");
        }
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException){return null;}
    }
    internal static GameInfo? Game(string exe,string architecture)
    {
        var w=Detect(exe);return w is null?null:new(exe,Path.GetFileNameWithoutExtension(exe),w.Engine+" / "+w.Host,architecture,w.Detail,w.Candidate?SupportLevel.Candidate:SupportLevel.Planned,Directory.Exists(w.Archive)?w.Archive:Path.GetDirectoryName(w.Archive),w.Candidate?AdapterId(w):null);
    }
    private sealed record Ledger(string Exe,string Archive,string Before,string After,string Payload,Dictionary<string,string>? Files=null);
    private static string Record(string exe)=>Path.Combine(Storage(exe),"install.json");
    internal static bool HasRecord(string exe)=>File.Exists(Record(exe))||LooseElectronGameAdapter.HasRecord(exe);
    private static Ledger Read(string exe,string? archived=null,string? movedTo=null)
    {
        string record=archived??Record(exe);AppDataPaths.RejectReparsePoints(record);
        if(new FileInfo(record).Length>16384)throw new IOException("安装记录无效。");
        var r=JsonSerializer.Deserialize<Ledger>(File.ReadAllText(record))??throw new IOException("安装记录无效。");
        if(!r.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)||(r.Archive is not ("package.nw" or "resources/app.asar" or "package.json" or "package.nw/package.json")&&
            !(r.Files==null&&ConstructAssetBundle.Detect(movedTo??exe) is {Host:"WebView2"} bundle&&
                string.Equals(bundle.Archive,InGame(movedTo??exe,WebGameArchive.SafeName(r.Archive)),StringComparison.OrdinalIgnoreCase))))throw new IOException("安装记录不属于此游戏。");
        if(r.Archive.EndsWith("/package.json",StringComparison.Ordinal)||r.Archive=="package.json"){
            string script=r.Archive[..^"package.json".Length]+".fusion-web-start.js";
            if(r.Files is null||r.Files.Count!=1||!r.Files.ContainsKey(script))throw new IOException("启动组件记录无效。");
        }else if(r.Files is not null)throw new IOException("资源包记录无效。");
        return r;
    }
    internal static bool IsInstalled(string exe){if(LooseElectronGameAdapter.HasRecord(exe))return LooseElectronGameAdapter.IsInstalled(exe);try{var r=Read(exe);return (r.Payload==PayloadHash()||Detect(exe) is {Engine:"Construct 2" or GDevelopCatalog.Engine} specific&&r.Payload==PayloadHash(specific))&&Hash(InGame(exe,r.Archive))==r.After&&(r.Files is null||r.Files.All(p=>Hash(InGame(exe,p.Key))==p.Value));}catch{return false;}}
    internal static string InspectionStamp(string exe)=>exe+"|"+LooseElectronGameAdapter.Stamp(exe)+"|"+string.Join("|",new[]{Record(exe),InGame(exe,"package.nw"),InGame(exe,"resources/app.asar"),InGame(exe,"package.json"),InGame(exe,"package.nw/package.json"),InGame(exe,".fusion-web-start.js"),InGame(exe,"package.nw/.fusion-web-start.js")}.Select(p=>{var f=new FileInfo(p);return f.Exists?f.Length+":"+f.LastWriteTimeUtc.Ticks:"missing";}));
    private static void Stopped(string exe){if(FusionAdapterInstaller.ProcessState(new(exe,"","网页游戏","","",SupportLevel.Candidate,null))!=FusionGameProcessState.Stopped)throw new IOException("请先退出游戏，再准备或恢复翻译。");}
    internal static bool MovedRecord(string exe,bool claim=false)
    {
        var parent=Path.Combine(AppDataPaths.Root,"web-adapters");
        if(HasRecord(exe)||!Directory.Exists(parent))return false;
        (Ledger doc,string backup)? found=null;
        foreach(var dir in Directory.EnumerateDirectories(parent))
        {
            string file=Path.Combine(dir,"install.json"),backup=Path.Combine(dir,"original.bin");
            if(!File.Exists(file)||!File.Exists(backup)||new FileInfo(file).Length>16384)continue;
            AppDataPaths.RejectReparsePoints(file);AppDataPaths.RejectReparsePoints(backup);
            Ledger? prior;
            try{prior=JsonSerializer.Deserialize<Ledger>(File.ReadAllText(file));}catch(JsonException){continue;}
            if(prior==null||string.IsNullOrEmpty(prior.Exe)||!Path.IsPathFullyQualified(prior.Exe)||
               !dir.Equals(Storage(prior.Exe),StringComparison.OrdinalIgnoreCase))continue;
            Ledger source;
            try{source=Read(prior.Exe,file,exe);}catch(IOException){continue;}
            string target=InGame(exe,source.Archive);
            if(!File.Exists(target)||Hash(target)!=source.After||Hash(backup)!=source.Before||
                source.Files?.Any(f=>!File.Exists(InGame(exe,f.Key))||Hash(InGame(exe,f.Key))!=f.Value)==true)continue;
            if(found is {} other&&other.doc.Before!=source.Before)throw new IOException(UiLanguage.Text("有冲突"));
            found=(source,backup);
        }
        if(found is not {} pair)return false;
        if(claim)
        {
            Stopped(exe);
            Directory.CreateDirectory(Storage(exe));
            string copy=Path.Combine(Storage(exe),"original.bin");
            AppDataPaths.RejectReparsePoints(copy);
            if(!File.Exists(copy))LibraryComponentChanges.VerifiedCopy(pair.backup,copy,pair.doc.Before);
            if(Hash(copy)!=pair.doc.Before)throw new IOException(LibraryComponentInventory.Conflict(copy));
            PortableDataStorage.WriteJson(Record(exe),pair.doc with{Exe=Path.GetFullPath(exe)});
        }
        return true;
    }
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
            // The Construct 2 catalogue is game-specific. Prove both pieces:
            // an exact old transport prefix and this game's entire renderer.
            !(w.Engine=="Construct 2"&&Known("web-transport-prefix",bootstrap[..^renderer.Length])&&
                renderer.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Renderer(w))))&&
            !(bootstrap.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Transport()+PreviousRenderer(w)))&&renderer.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(PreviousRenderer(w))))&&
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
    // The archive is the rollback unit. Reuse the existing, verified insertion
    // points rather than guessing what the unmodified game might have been.
    internal static bool ExistingElectronBridge(WebGame w,WebGameArchive a)
    {
        if(!w.Candidate||w.Host!="Electron"||w.Preload==null||Directory.Exists(w.Archive)||
            !w.Engine.StartsWith("RPG Maker",StringComparison.Ordinal))return false;
        string main=w.Main[..(w.Main.LastIndexOf('/')+1)]+".fusion-web-main.js",
            pre=w.Preload[..(w.Preload.LastIndexOf('/')+1)]+".fusion-web-preload.js",render=w.Prefix+".fusion-web-renderer.js";
        string[] names=[main,pre,render];
        if(!a.Names.Where(n=>Path.GetFileName(n).StartsWith(".fusion-web-",StringComparison.OrdinalIgnoreCase))
             .ToHashSet(StringComparer.Ordinal).SetEquals(names))return false;
        const string start="require('./.fusion-web-main.js');\n",end="\nrequire('./.fusion-web-preload.js');\n",
            html="\n<script src=\".fusion-web-renderer.js\"></script>\n";
        string js=a.Text(w.Main,1024*1024),load=a.Text(w.Preload,1024*1024),page=a.Text(w.Prefix+"index.html",1024*1024);
        var head=Regex.Match(page,"<head(?:\\s[^>]*)?>",RegexOptions.IgnoreCase);
        if(!js.StartsWith(start,StringComparison.Ordinal)||!load.EndsWith(end,StringComparison.Ordinal)||!head.Success||
            !page.AsSpan(head.Index+head.Length).StartsWith(html,StringComparison.Ordinal)||
            new[]{js,load,page}.Any(s=>s.IndexOf(".fusion-web-",StringComparison.OrdinalIgnoreCase)!=s.LastIndexOf(".fusion-web-",StringComparison.OrdinalIgnoreCase)))return false;
        string Digest(string key)=>Convert.ToHexString(SHA256.HashData(a.Read(key,4*1024*1024)));
        string Current(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        var trio=(Digest(main),Digest(pre),Digest(render));
        // Exact legacy protocol 131 set. No title, executable or archive hash.
        if(trio==("366C1E99180ADF64D6C01180F448BD48EFAB2890B1B419C0BBE636D7F74182A7",
                  "34F32581CA7A5E29B528C18C441E67D766D11FC733BB7B0FA4FD7375BC741DB8",
                  "37E770B13D704AC8E5AB37F158F39C1C311C48C1B69CD11A49FE968950CC18D4"))return true;
        if(ArchivedTranslationComponents.Release(".fusion-web-main.js",trio.Item1)=="1.6.2"&&
            ArchivedTranslationComponents.Release(".fusion-web-preload.js",trio.Item2)=="1.6.2"&&
            ArchivedTranslationComponents.Release("electron-rpg-renderer",trio.Item3)=="1.6.2")return true;
        return trio.Item1==Current(Resource("WebGameMain.js"))&&
            trio.Item2==Current(Resource("WebGameTransport.js")+"\n"+Resource("WebGamePreload.js"))&&
            (trio.Item3==Current(Renderer(w))||trio.Item3==Current(PreviousRenderer(w))||trio.Item3 is
                "9CF95048F553A4DEBF73D756D3129C349DAF5D765240EE27D26AFFB1BC91995B" or
                "312695DB09B51C768F96DE1CD1B3DF09093A8DF0774FBB74058F3242FACA5C95" or
                "E6AED968AAA56EB0F830E0B8604E1115976D6F9F6530DB64FC549D09632A0AEF");
    }
    private static bool TransferredElectron(string exe)
    {
        if(HasRecord(exe)||!File.Exists(InGame(exe,"resources/app.asar"))||Detect(exe) is not {Host:"Electron",Candidate:true} w)return false;
        using var archive=new WebGameArchive(w.Archive);
        return ExistingElectronBridge(w,archive);
    }
    internal static bool CanUpgrade(string exe)
    {
        try{return HasTransferred(exe)||TransferredNw(exe);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return false;}
    }
    internal static bool HasTransferred(string exe)
    {
        try{return LooseElectronGameAdapter.HasTransferred(exe)||Transferred(exe)!=null||TransferredElectron(exe)||MovedRecord(exe);}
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
        MovedRecord(exe,true);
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
        if(w.Engine==ElectronDialogueCatalog.Engine)throw new EmbeddedCompatibilityException("此游戏未提供本地网页翻译连接，请使用屏幕翻译。");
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
                bool reuse=ExistingElectronBridge(w,a);
                if(!reuse&&a.Names.Any(n=>n.Split('/').Last().StartsWith(".fusion-web-",StringComparison.OrdinalIgnoreCase)))throw new IOException(LibraryComponentInventory.Refusal("资源包已有同名组件，未覆盖。"));
                // An existing Node-enabled page can use the same bounded
                // transport as a loose distribution. Never change Electron
                // privileges or replace an existing preload to create access.
                bool pageTransport=w.Host=="Electron"&&w.Preload is null;
                if(pageTransport&&(!LooseElectronGameAdapter.Candidate(exe,a,w.Main,w.Prefix)||IntegrityEnabled(exe)))
                    throw new IOException("当前 Electron 启动配置尚未接入。");
                Add(script,pageTransport?Startup(w):Renderer(w));
                if(w.Host=="Electron")
                {
                    if(w.Preload is {} existingPreload)
                    {
                        Add(pre,Resource("WebGameTransport.js")+"\n"+Resource("WebGamePreload.js"));
                        if(!reuse)Add(existingPreload,a.Text(existingPreload,1024*1024)+"\nrequire('./.fusion-web-preload.js');\n");
                    }
                    string bootstrap=w.Main[..(w.Main.LastIndexOf('/')+1)]+".fusion-web-main.js";Add(bootstrap,Resource("WebGameMain.js"));
                    if(!reuse)Add(w.Main,"require('./.fusion-web-main.js');\n"+a.Text(w.Main,1024*1024));
                    string html=w.Prefix+"index.html",content=a.Text(html,1024*1024);var match=Regex.Match(content,"<head(?:\\s[^>]*)?>",RegexOptions.IgnoreCase);if(!match.Success)throw new IOException("未找到可接入的页面入口。");
                    if(!reuse)Add(html,content.Insert(match.Index+match.Length,"\n<script src=\".fusion-web-renderer.js\"></script>\n"));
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
        if(LooseElectronGameAdapter.HasRecord(exe)||LooseElectronGameAdapter.HasTransferred(exe)){LooseElectronGameAdapter.Restore(exe);return;}
        Stopped(exe);if(!HasRecord(exe)&&!MovedRecord(exe,true))return;string storage=Storage(exe);using var gate=new FileStream(Path.Combine(storage,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var r=Read(exe);string target=InGame(exe,r.Archive),backup=Path.Combine(storage,"original.bin"),now=Hash(target);
        bool updated=now!=r.After&&now!=r.Before;
        if(Hash(backup)!=r.Before||updated&&!CleanReplacement(exe,target,r))throw new IOException("组件或原始备份已被修改，未覆盖游戏资源。");
        if(updated)
        {
            GameRelocation.Backup(Record(exe));
            if(now!=Hash(target))throw new IOException("游戏资源正在变化，未替换。");
        }
        if(r.Files is not null&&r.Files.Any(p=>!File.Exists(InGame(exe,p.Key))?!updated:Hash(InGame(exe,p.Key))!=p.Value))throw new IOException("启动组件已被修改，未覆盖。");
        if(now==r.After&&now!=r.Before){string temp=target+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";try{File.Copy(backup,temp);if(Hash(temp)!=r.Before||Hash(target)!=now)throw new IOException("恢复前校验失败。");File.Move(temp,target,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
        if(r.Files is not null)foreach(var pair in r.Files)File.Delete(InGame(exe,pair.Key));
        File.Move(Record(exe),Path.Combine(storage,"restored-"+DateTime.UtcNow.Ticks+".json"));
        if(updated)File.Move(backup,backup+"."+Guid.NewGuid().ToString("N"));
    }
    private static bool CleanReplacement(string exe,string target,Ledger record)
    {
        if(Detect(exe) is not {Candidate:true} game)return false;
        if(record.Files!=null)
        {
            if(new FileInfo(target).Length>1024*1024||JsonNode.Parse(File.ReadAllBytes(target)) is not JsonObject manifest)return false;
            return !manifest.ContainsKey("inject_js_start")&&!manifest.ToJsonString().Contains(".fusion-web-",StringComparison.OrdinalIgnoreCase);
        }
        if(!game.Archive.Equals(target,StringComparison.OrdinalIgnoreCase))return false;
        if(game.Host=="WebView2")
        {
            using var bundle=new WebGameArchive(target,true);
            return !bundle.Text("scripts/c3runtime.js",24*1024*1024).Contains("/* Fusion Construct local session */",StringComparison.Ordinal);
        }
        using var archive=new WebGameArchive(target);
        return !archive.Names.Any(n=>Path.GetFileName(n).StartsWith(".fusion-web-",StringComparison.OrdinalIgnoreCase))
            &&new[]{"package.json",game.Main,game.Prefix+"index.html",game.Preload}.Where(p=>!string.IsNullOrEmpty(p)&&archive.Contains(p))
            .All(p=>!archive.Text(p!,8*1024*1024).Contains(".fusion-web-",StringComparison.OrdinalIgnoreCase));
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
