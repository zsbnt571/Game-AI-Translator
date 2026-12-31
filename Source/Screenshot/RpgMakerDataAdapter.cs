using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed record RpgMakerInstallation(string Root,string Manifest,string DataRoot,string Engine);
internal static class RpgMakerDataAdapter
{
    internal const string ScriptName=".fusion-rpg-data.js";
    // Some NW.js exports load their database through a game-provided
    // loader. Only use the ordinary engine API after the game has loaded it.
    // Multiple core files and the actual HTML entry are required to avoid
    // treating a loose plugin or an unrelated NW.js tool as a game.
    private static bool HasRuntime(string root,string folder,string engine)
    {
        string index=Path.Combine(folder,"index.html");
        if(!File.Exists(Path.Combine(root,"nw.dll"))||!File.Exists(index)||new FileInfo(index).Length>1024*1024)return false;
        string prefix=engine=="MZ"?"rmmz_":"rpg_";
        foreach(var module in new[]{"managers","objects","scenes","sprites","windows"})
            if(!File.Exists(Path.Combine(folder,"js",prefix+module+".js")))return false;
        if(!File.Exists(Path.Combine(folder,"js","main.js"))||!File.Exists(Path.Combine(folder,"js","plugins.js")))return false;
        return File.ReadAllText(index).Contains("js/main.js",StringComparison.OrdinalIgnoreCase);
    }
    // A partially exported or localized folder may still contain whole
    // databases. Never hand this fallback to the launcher or component writer.
    internal static RpgMakerInstallation? ReadOnlyDatabase(string exe)
    {
        try
        {
            string root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
            if(!File.Exists(Path.Combine(root,"nw.dll")))return null;
            foreach(string dir in new[]{root,Path.Combine(root,"www")})
            {
                bool Normal(string relative)
                {
                    string f=Path.Combine(dir,relative);
                    return File.Exists(f)&&(File.GetAttributes(f)&FileAttributes.ReparsePoint)==0;
                }
                if(!Normal("package.json")||!Normal("js/main.js")||!Normal("js/plugins.js")||
                   !Normal("data/Actors.json")||!Normal("data/MapInfos.json")||!Normal("data/Items.json")||
                   !Normal("data/CommonEvents.json"))continue;
                string[] engines=["rpg","rmmz"];
                var matches=engines.Where(name=>new[]{"core","managers","scenes","sprites","objects","windows"}
                    .All(kind=>Normal($"js/{name}_{kind}.js"))).ToArray();
                if(matches.Length!=1)continue;
                string manifest=Path.Combine(dir,"package.json");
                if(new FileInfo(manifest).Length>131072||JsonNode.Parse(File.ReadAllText(manifest))?["main"] is not JsonValue main||
                    !main.TryGetValue<string>(out var path)||path is not ("index.html" or "./index.html"))continue;
                return new(root,manifest,dir,matches[0]=="rpg"?"MV":"MZ");
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException){}
        return null;
    }
    internal static RpgMakerInstallation? Detect(string exe)
    {
        var root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        foreach(var folder in new[]{root,Path.Combine(root,"www")})
        {
            string? engine=File.Exists(Path.Combine(folder,"js","rmmz_core.js"))?"MZ":File.Exists(Path.Combine(folder,"js","rpg_core.js"))?"MV":null;
            if(engine is null||(!File.Exists(Path.Combine(folder,"data","System.json"))&&!HasRuntime(root,folder,engine)))continue;
            foreach(var manifest in new[]{Path.Combine(root,"package.json"),Path.Combine(folder,"package.json")}.Distinct())
            {
                if(!File.Exists(manifest)||new FileInfo(manifest).Length>131072)continue;
                var doc=JsonNode.Parse(File.ReadAllText(manifest)) as JsonObject;
                if(doc?["main"] is not JsonValue main||!main.TryGetValue<string>(out var value))continue;
                if(Uri.TryCreate(value,UriKind.Absolute,out _)||Path.IsPathRooted(value))continue;
                var entry=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(manifest)!,value));
                if(!entry.Equals(Path.Combine(folder,"index.html"),StringComparison.OrdinalIgnoreCase)||!File.Exists(entry))continue;
                return new(root,manifest,folder,engine);
            }
        }
        return null;
    }
    internal static string Storage(string exe)=>Path.Combine(AppDataPaths.Root,"game-data-adapters",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant()))).ToLowerInvariant());
    internal static Bitmap? ReadIconAtlas(string exe)
    {
        var install=Detect(exe);if(install is null)return null;
        string file=Path.Combine(install.DataRoot,"img","system","IconSet.png");
        if(!File.Exists(file))file=Path.Combine(install.DataRoot,"img","system",install.Engine=="MV"?"IconSet.rpgmvp":"IconSet.png_");
        if(!File.Exists(file)||new FileInfo(file).Length>8*1024*1024)return null;
        var bytes=File.ReadAllBytes(file);
        if(!file.EndsWith(".png",StringComparison.OrdinalIgnoreCase))
        {
            byte[] header=Convert.FromHexString("5250474D560000000003010000000000");
            if(bytes.Length<32||!bytes.AsSpan(0,16).SequenceEqual(header))return null;
            string systemFile=Path.Combine(install.DataRoot,"data","System.json");
            if(!File.Exists(systemFile))return null;
            using var system=JsonDocument.Parse(File.ReadAllText(systemFile));
            if(!system.RootElement.TryGetProperty("encryptionKey",out var value)||value.GetString() is not {Length:32} key)return null;
            byte[] encryption=Convert.FromHexString(key);bytes=bytes[16..];for(int i=0;i<16;i++)bytes[i]^=encryption[i];
        }
        using var stream=new MemoryStream(bytes);using var image=Image.FromStream(stream);if(image.Width>4096||image.Height>16384)return null;return new Bitmap(image);
    }
    internal static string Payload()=>WebGameAdapter.Isolate(PreviousPayload());
    private static string PreviousPayload()
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RpgMakerDataBridge.js")??throw new InvalidOperationException("缺少 RPG 修改组件。");
        using var translation=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RpgMakerTranslationBridge.js")??throw new InvalidOperationException("缺少 RPG 翻译组件。");
        using var character=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.GameCharacterRuntimeBridge.js")??throw new InvalidOperationException("缺少 RPG 翻译组件。");
        using var characterReader=new StreamReader(character);
        using var gameFont=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.GameFontPolicy.js")??throw new InvalidOperationException("缺少游戏字体组件。");
        using var model=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RpgMakerDataModel.js")??throw new InvalidOperationException("缺少 RPG 数据组件。");
        using var modelReader=new StreamReader(model);
        using var movement=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RpgMakerPlayerMovement.js")??throw new InvalidOperationException("缺少 RPG 移速组件。");
        using var movementReader=new StreamReader(movement);
        using var gallery=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RpgMakerGallery.js")??throw new InvalidOperationException("缺少 RPG 画廊组件。");
        using var galleryReader=new StreamReader(gallery);
        using var advanced=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RpgMakerAdvancedBridge.js")??throw new InvalidOperationException("缺少 RPG 地图组件。");
        using var speed=Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.RpgMakerGameSpeed.js")??throw new InvalidOperationException("缺少 RPG 逻辑变速组件。");
        using var gameFontReader=new StreamReader(gameFont);using var speedReader=new StreamReader(speed);using var advancedReader=new StreamReader(advanced);using var translationReader=new StreamReader(translation);using var reader=new StreamReader(stream);using var menuReader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.MenuTranslationParts.js")!);using var fieldReader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Fusion.ComponentFieldFormats.js")!);return fieldReader.ReadToEnd()+"\n"+menuReader.ReadToEnd()+"\n"+characterReader.ReadToEnd()+"\n"+gameFontReader.ReadToEnd()+"\n"+speedReader.ReadToEnd()+"\n"+galleryReader.ReadToEnd()+"\n"+movementReader.ReadToEnd()+"\n"+modelReader.ReadToEnd()+"\n"+advancedReader.ReadToEnd()+"\n"+translationReader.ReadToEnd()+"\n"+reader.ReadToEnd();
    }
    internal static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    private sealed record Journal(string Exe,string Manifest,string Before,string After,string ScriptHash);
    private static string CheckedPath(string root,string path)
    {
        root=Path.GetFullPath(root);path=Path.GetFullPath(path);
        if(!path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("组件路径不属于所选游戏。");
        for(var p=path;p is not null&&p.Length>=root.Length;p=Path.GetDirectoryName(p))
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("游戏组件路径包含链接，未改动文件。");
        return path;
    }
    internal static bool Installed(string exe)
    {
        var journal=Path.Combine(Storage(exe),"install.json");
        if(!File.Exists(journal))return false;
        var j=JsonSerializer.Deserialize<Journal>(File.ReadAllText(journal))??throw new InvalidDataException("组件安装记录无效。");
        var root=Path.GetDirectoryName(exe)!;CheckedPath(root,j.Manifest);var script=CheckedPath(root,Path.Combine(Path.GetDirectoryName(j.Manifest)!,ScriptName));
        return j.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)&&File.Exists(j.Manifest)&&File.Exists(script)&&Hash(File.ReadAllBytes(j.Manifest))==j.After&&Hash(File.ReadAllBytes(script))==j.ScriptHash;
    }
    internal static void Install(string exe)
    {
        RequireStopped(exe);
        if(!Installed(exe)&&File.Exists(Path.Combine(Storage(exe),"install.json")))
            Restore(exe);
        // Upgrade only a verified installation, through the existing reversible restore path.
        if(Installed(exe))
        {
            var previous=JsonSerializer.Deserialize<Journal>(File.ReadAllText(Path.Combine(Storage(exe),"install.json")))!;
            if(previous.ScriptHash==Hash(Encoding.UTF8.GetBytes(Payload())))return;
            Restore(exe);
        }
        var install=Detect(exe)??throw new InvalidOperationException("此游戏暂不支持 RPG Maker MV/MZ 数据连接。");
        var manifest=CheckedPath(install.Root,install.Manifest);var script=CheckedPath(install.Root,Path.Combine(Path.GetDirectoryName(manifest)!,ScriptName));
        var storage=Storage(exe);Directory.CreateDirectory(storage);
        using var gate=new FileStream(Path.Combine(storage,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var journalPath=Path.Combine(storage,"install.json");
        if(File.Exists(journalPath)){if(Installed(exe))return;throw new InvalidOperationException("安装后的文件发生变化，请先检查或恢复组件，未覆盖。");}
        if(File.Exists(script))
        {
            // A game copied from another computer carries our script and launch
            // entries, but not that computer's local installation journal.
            AdoptTransferred(exe,manifest,script,storage);
            if(Hash(File.ReadAllBytes(script))!=Hash(Encoding.UTF8.GetBytes(Payload())))
            {
                // A verified older local journal can follow a moved game. Release
                // the adoption lock before the normal restore-and-upgrade path.
                gate.Dispose();Install(exe);
            }
            return;
        }
        var original=File.ReadAllBytes(manifest);var doc=JsonNode.Parse(original) as JsonObject??throw new InvalidDataException("游戏启动配置无效。");
        if(doc.ContainsKey("inject_js_end")||doc.ContainsKey("inject-js-end"))throw new InvalidOperationException("游戏已有启动脚本，当前适配不覆盖它。");
        // NW 0.12 uses hyphens; 0.13+ uses underscores. Each ignores the other's
        // key. The script also guards duplicate initialization for hybrid builds.
        doc["inject_js_end"]=ScriptName;doc["inject-js-end"]=ScriptName;
        var next=Encoding.UTF8.GetBytes(doc.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));var payload=Encoding.UTF8.GetBytes(Payload());
        var backup=Path.Combine(storage,"package.original.json");
        if(File.Exists(backup)&&!File.ReadAllBytes(backup).SequenceEqual(original))
        {
            var digest=Hash(File.ReadAllBytes(backup));
            if(!Directory.EnumerateFiles(storage,"install.restored-*.json").Any(p=>
                JsonSerializer.Deserialize<Journal>(File.ReadAllText(p)) is {} old&&old.Before==digest&&
                old.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)))
                throw new IOException("已有不同的原始备份，未覆盖。");
            GameRelocation.Backup(backup);
            File.Move(backup,backup+"."+Guid.NewGuid().ToString("N"));
        }
        File.WriteAllBytes(backup,original);
        PortableDataStorage.WriteJson(journalPath,new Journal(Path.GetFullPath(exe),manifest,Hash(original),Hash(next),Hash(payload)));
        // Record recovery before touching the game; restore also accepts the
        // unchanged original manifest if interruption occurred before replace.
        using(var output=new FileStream(script,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(payload);output.Flush(true);}
        if(Hash(File.ReadAllBytes(manifest))!=Hash(original))throw new IOException("游戏配置在安装过程中改变，已停止。");
        var temporary=manifest+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllBytes(temporary,next);File.Move(temporary,manifest,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    internal static void Restore(string exe)
    {
        RequireStopped(exe);
        var storage=Storage(exe);var path=Path.Combine(storage,"install.json");
        if(!File.Exists(path))
        {
            var install=Detect(exe);if(install is null)return;
            var manifest=CheckedPath(install.Root,install.Manifest);
            var transferred=CheckedPath(install.Root,Path.Combine(Path.GetDirectoryName(manifest)!,ScriptName));
            if(!File.Exists(transferred))
            {
                var document=JsonNode.Parse(File.ReadAllBytes(manifest)) as JsonObject;
                if(new[]{"inject_js_end","inject-js-end"}.Any(key=>document?[key] is JsonValue value&&value.TryGetValue<string>(out var text)&&text==ScriptName))
                    throw new IOException("游戏仍有 Fusion 启动记录，但组件和本机备份缺失，尚未恢复；请核对游戏来源。");
                return;
            }
            Directory.CreateDirectory(storage);
            using var adoptionGate=new FileStream(Path.Combine(storage,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            if(!File.Exists(path))AdoptTransferred(exe,manifest,transferred,storage);
        }
        using var gate=new FileStream(Path.Combine(storage,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var j=JsonSerializer.Deserialize<Journal>(File.ReadAllText(path))??throw new InvalidDataException("组件安装记录无效。");
        if(!j.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("安装记录不属于此游戏。");
        var root=Path.GetDirectoryName(exe)!;CheckedPath(root,j.Manifest);var script=CheckedPath(root,Path.Combine(Path.GetDirectoryName(j.Manifest)!,ScriptName));
        var original=File.ReadAllBytes(Path.Combine(storage,"package.original.json"));var now=Hash(File.ReadAllBytes(j.Manifest));
        bool updated=now!=j.After&&now!=j.Before;
        if(Hash(original)!=j.Before||File.Exists(script)&&Hash(File.ReadAllBytes(script))!=j.ScriptHash)throw new IOException("组件或原始备份已改变，未覆盖游戏文件。");
        if(updated)
        {
            var detected=Detect(exe);
            if(detected==null||!string.Equals(detected.Manifest,j.Manifest,StringComparison.OrdinalIgnoreCase)||
                JsonNode.Parse(File.ReadAllBytes(j.Manifest)) is not JsonObject current||
                current.ContainsKey("inject_js_end")||current.ContainsKey("inject-js-end")||
                current.ToJsonString().Contains(ScriptName,StringComparison.OrdinalIgnoreCase))
                throw new IOException("组件或原始备份已改变，未覆盖游戏文件。");
            GameRelocation.Backup(path);
            GameRelocation.Backup(Path.Combine(storage,"package.original.json"));
            if(File.Exists(script))GameRelocation.Backup(script);
            if(now!=Hash(File.ReadAllBytes(j.Manifest)))throw new IOException("游戏资源正在变化，未替换。");
        }
        if(now==j.After){var temp=j.Manifest+".fusion-"+Guid.NewGuid().ToString("N")+".tmp";try{File.WriteAllBytes(temp,original);File.Move(temp,j.Manifest,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
        if(File.Exists(script))File.Delete(script);
        File.Move(path,Path.Combine(storage,"install.restored-"+DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")+".json"));
    }
    private static bool IsTransferredPayload(byte[] payload)
    {
        string digest=Hash(payload);
        return digest==Hash(Encoding.UTF8.GetBytes(PreviousPayload()))||ArchivedTranslationComponents.RpgMaker.Contains(digest) ||
            ArchivedTranslationComponents.Release(ScriptName,digest)!=null || PrivateComponentEvidence.Matches(ScriptName,payload);
    }
    internal static bool HasTransferred(string exe)
    {
        try
        {
            if(Detect(exe) is not {} install||File.Exists(Path.Combine(Storage(exe),"install.json")))return false;
            var manifest=CheckedPath(install.Root,install.Manifest);
            var script=CheckedPath(install.Root,Path.Combine(Path.GetDirectoryName(manifest)!,ScriptName));
            if(!File.Exists(script))return false;
            AdoptTransferred(exe,manifest,script,Storage(exe),inspectOnly:true);return true;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException){return false;}
    }
    private static void AdoptTransferred(string exe,string manifest,string script,string storage,bool inspectOnly=false)
    {
        byte[] expected=Encoding.UTF8.GetBytes(Payload());
        if(new FileInfo(script).Length>2*1024*1024)throw new InvalidOperationException(LibraryComponentInventory.Refusal("游戏中已有同名组件，但内容无法确认，未覆盖或删除。"));
        byte[] payload=File.ReadAllBytes(script);
        byte[] current=File.ReadAllBytes(manifest);
        byte[]? verifiedOriginal=FindMovedInstallationBackup(payload,current,storage);
        if(!payload.AsSpan().SequenceEqual(expected))
        {
            if(verifiedOriginal is null&&!IsTransferredPayload(payload))throw new InvalidOperationException(LibraryComponentInventory.Refusal("游戏中已有同名组件，但内容无法确认为此版本的 Fusion 组件，也没有匹配的本机安装备份，未覆盖或删除。"));
        }
        var document=JsonNode.Parse(current) as JsonObject??throw new InvalidDataException("游戏启动配置无效。");
        var keys=new[]{"inject_js_end","inject-js-end"};int matched=0;
        foreach(string key in keys)
        {
            if(!document.ContainsKey(key))continue;
            if(document[key] is not JsonValue value||!value.TryGetValue<string>(out var text)||!string.Equals(text,ScriptName,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(LibraryComponentInventory.Refusal("游戏启动脚本已改变，无法安全接管已有组件，未改动游戏。"));
            document.Remove(key);matched++;
        }
        if(matched==0)throw new InvalidOperationException(LibraryComponentInventory.Refusal("发现 Fusion 组件文件，但启动记录不匹配，未改动游戏。"));
        // This is a reconstruction of launch settings, not a claimed byte-for-byte
        // original. Preserve the transferred files separately before journalling it.
        byte[] restored=verifiedOriginal??Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
        if(verifiedOriginal is not null&&!JsonNode.DeepEquals(JsonNode.Parse(verifiedOriginal),document))
            throw new IOException("旧安装备份与游戏当前启动配置不一致，未接管组件。");
        string backup=Path.Combine(storage,"package.original.json");
        if(File.Exists(backup))
        {
            byte[] previous=File.ReadAllBytes(backup);
            if(!JsonNode.DeepEquals(JsonNode.Parse(previous),document))throw new IOException("本机已有不同的启动备份，未覆盖；请先核对备份。");
            restored=previous;
        }
        if(inspectOnly)return;
        string retained=Path.Combine(storage,"transferred-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(retained);
        LibraryComponentChanges.VerifiedCopy(manifest,Path.Combine(retained,"package.json"),Hash(current));
        LibraryComponentChanges.VerifiedCopy(script,Path.Combine(retained,ScriptName),Hash(payload));
        if(!File.ReadAllBytes(manifest).AsSpan().SequenceEqual(current)||!File.ReadAllBytes(script).AsSpan().SequenceEqual(payload))
            throw new IOException("游戏文件在接管过程中改变，已停止。");
        File.WriteAllBytes(backup,restored);
        PortableDataStorage.WriteJson(Path.Combine(storage,"install.json"),new Journal(Path.GetFullPath(exe),manifest,Hash(restored),Hash(current),Hash(payload)));
    }
    private static byte[]? FindMovedInstallationBackup(byte[] payload,byte[] manifest,string destination)
    {
        string root=Path.Combine(AppDataPaths.Root,"game-data-adapters");if(!Directory.Exists(root))return null;
        string scriptHash=Hash(payload),manifestHash=Hash(manifest);byte[]? found=null;int examined=0;
        foreach(string folder in Directory.EnumerateDirectories(root).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
        {
            if(++examined>4096)break;
            if(folder.Equals(destination,StringComparison.OrdinalIgnoreCase)||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)continue;
            string name=Path.GetFileName(folder);if(name.Length!=64||!name.All(Uri.IsHexDigit))continue;
            string recordPath=Path.Combine(folder,"install.json"),backupPath=Path.Combine(folder,"package.original.json");
            if(!File.Exists(recordPath)||!File.Exists(backupPath)||new FileInfo(recordPath).Length>16384||new FileInfo(backupPath).Length>131072)continue;
            if((File.GetAttributes(recordPath)&FileAttributes.ReparsePoint)!=0||(File.GetAttributes(backupPath)&FileAttributes.ReparsePoint)!=0)continue;
            try
            {
                var record=JsonSerializer.Deserialize<Journal>(File.ReadAllText(recordPath));
                if(record is null||!Path.IsPathFullyQualified(record.Exe)||!Storage(record.Exe).Equals(folder,StringComparison.OrdinalIgnoreCase)||record.ScriptHash!=scriptHash||record.After!=manifestHash)continue;
                byte[] backup=File.ReadAllBytes(backupPath);if(Hash(backup)!=record.Before)continue;
                var original=JsonNode.Parse(backup) as JsonObject;if(original is null||original.ContainsKey("inject_js_end")||original.ContainsKey("inject-js-end"))continue;
                if(found is not null&&!JsonNode.DeepEquals(JsonNode.Parse(found),original))throw new IOException("找到不一致的旧安装备份，未自动接管。");
                found??=backup;
            }
            catch(Exception ex)when(ex is JsonException or ArgumentException or UnauthorizedAccessException){continue;}
        }
        return found;
    }
    private static void RequireStopped(string exe)
    {
        var game=new GameInfo(exe,"","RPG Maker","","",SupportLevel.Candidate,null);
        if(FusionAdapterInstaller.ProcessState(game)!=FusionGameProcessState.Stopped)throw new InvalidOperationException("请先退出此游戏，再安装或恢复修改组件。");
    }
}

internal interface IGameDataConnection : IDisposable
{
    bool Connected {get;}
    Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default);
}
internal interface IRpgStartupSnapshot
{
    string ShellSignature {get;set;}
    string SnapshotId {get;}
    Dictionary<string,string> ConfirmedExact {get;}
}
internal sealed class RpgGameDataConnection : IResumableTranslationMailbox,IRpgStartupSnapshot
{
    private readonly NamedPipeServerStream pipe;
    private readonly string exe,secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    private readonly SemaphoreSlim requests=new(1,1);
    private readonly CancellationTokenSource lifetime=new();
    private GamePipeReplyReader? reader;private StreamWriter? writer;private int id;private bool disposed;
    private volatile bool authenticated;
    private volatile EmbeddedConnectionStage connectionStage;
    public EmbeddedConnectionStage ConnectionStage=>connectionStage;
    private readonly string? environmentPrefix;
    private string? startupFile;
    private string? startupDirectory;
    private bool launchPrepared,nativeAttached;
    private int? reconnectPid;
    private bool reconnectRpg,translationLaunch;
    private int peerResumeProtocol;
    internal void SetTranslationResume(bool enabled)
    {
        if(peerResumeProtocol is not (156 or 261)||!authenticated)return;
        try
        {
            bool rpg=peerResumeProtocol==261;
            if(enabled&&GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint pid))
            {
                using var peer=Process.GetProcessById(checked((int)pid));RenpyReconnect.Publish(exe,PipeName,secret,peer,rpg);
            }
            else RenpyReconnect.Forget(exe,secret,rpg);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {AppLog.Write("translation-reconnect",SafeDiagnosticOutput.ExceptionSummary(e));}
    }
    internal void PrepareRenpyReconnect(bool rpg=false)
    {
        reconnectRpg=rpg;translationLaunch=true;
        reconnectPid=RenpyReconnect.Peer(exe,rpg)??throw new IOException("未找到可重连的游戏组件；请保存后重新从新版启动一次游戏。");
        using var peer=Process.GetProcessById(reconnectPid.Value);RenpyReconnect.Publish(exe,PipeName,secret,peer,rpg);
    }
    private UnityMonoLaunchPath? monoLaunchPath;
    private UnityLaunchBroker175? launchBroker;
    internal bool SteamLaunch {get;set;}
    internal bool AllowsLaunchHandoff=>launchBroker is not null;
    internal bool HasLiveLaunchPeer(int originalPid)=>launchBroker is not null&&UnitySteamLaunch175.HasRuntime(exe,launchBroker.CreatedUtc,originalPid);
    private UnityLoaderStartupFailure? loaderFailure;
    internal bool WatchesUnityLoader=>loaderFailure!=null;
    internal UnityLoaderStartupException? StartupFailure()=>loaderFailure?.ReadIssue();
    public void Launched(int pid)
    {
        if(environmentPrefix!="UNITY")return;
        if(!launchPrepared||nativeAttached)throw new InvalidOperationException("本次启动连接状态无效。");
        nativeAttached=true;monoLaunchPath?.Track(pid);UnityNativeRuntime.Attach(exe,pid);
    }
    private readonly TimeSpan unityPauseBudget=TimeSpan.FromSeconds(30);
    public TranslationMailbox Mailbox {get;}
    private bool unityResumeSupported;
    public void Remember(GameInfo game)
    {
        if(!unityResumeSupported||!Connected||!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint pid))return;
        using var peer=Process.GetProcessById(checked((int)pid));
        Mailbox.Arm(game,peer,AppDataPaths.Root,secret,0,PipeName);
    }
    internal string PipeName {get;}="fusion-rpg-"+Guid.NewGuid().ToString("N");
    public bool Connected=>!disposed&&authenticated&&reader is not null&&pipe.IsConnected;
    internal RpgGameDataConnection(string executable,string? environmentPrefix=null):this(executable,environmentPrefix,null){}
    internal RpgGameDataConnection(string executable,string? environmentPrefix,TranslationMailbox? resume)
    {
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            var r=resume.ResumeRecord;
            if(environmentPrefix!="UNITY"||r.Pipe is not {Length:43}||
                !r.Pipe.StartsWith("fusion-rpg-",StringComparison.Ordinal)||!Guid.TryParseExact(r.Pipe[11..],"N",out _))
                throw new InvalidDataException("无法核对游戏连接。");
            PipeName=r.Pipe;secret=r.Secret;reconnectPid=r.Pid;
        }
        if(environmentPrefix is not (null or "UNITY"))throw new ArgumentException("未知连接类型。",nameof(environmentPrefix));
        this.environmentPrefix=environmentPrefix;
        exe=Path.GetFullPath(executable);
        pipe=new NamedPipeServerStream(PipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
    }
    private Dictionary<string,string>? speakerRoles;
    internal void ConfigureSpeakerLabels(ApiSettings settings)
    {
        var store=TranslationWorkspaceStore.For(exe,settings);
        speakerRoles=GameSpeakerLabels.Roles(store);
        var doc=store.Snapshot();
        foreach(string name in speakerRoles.Keys.ToArray())
            if(doc.NameKinds.GetValueOrDefault(name)=="人物"||doc.Manual.ContainsKey(name))speakerRoles.Remove(name);
    }
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        if(environmentPrefix!="UNITY"&&RenpyGameAdapter.Detect(exe) is null)return;
        WriteStartup(entries,[],false);
    }
    public string ShellSignature {get;set;}="";
    public string SnapshotId {get;}=Guid.NewGuid().ToString("N");
    public Dictionary<string,string> ConfirmedExact {get;}=new(StringComparer.Ordinal);
    internal void WriteRpgStartup(IReadOnlyDictionary<string,string> entries,IEnumerable<JsonObject> shells)=>WriteStartup(entries,shells,true);
    private void WriteStartup(IReadOnlyDictionary<string,string> entries,IEnumerable<JsonObject> shells,bool rpg)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(startupFile is not null)throw new InvalidOperationException("启动译文缓存已经准备。");
        int maxRows=rpg?100000:150000;
        int limit=32*1024*1024;
        var options=new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
        startupDirectory=Path.Combine(AppDataPaths.Root,"embedded-sessions",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(startupDirectory);
        startupFile=Path.Combine(startupDirectory,"startup.json");
        using var file=new FileStream(startupFile,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new Utf8JsonWriter(file,new(){Encoder=options.Encoder});
        writer.WriteStartObject();writer.WriteString("secret",secret);writer.WriteBoolean("enabled",true);writer.WriteBoolean("exactOnly",true);
        writer.WriteBoolean("allowDisplayTemplates",environmentPrefix=="UNITY");
        writer.WritePropertyName("speakerRoles");
        var roles=JsonSerializer.SerializeToUtf8Bytes(speakerRoles,options);
        if(roles.Length<limit/2)writer.WriteRawValue(roles);else writer.WriteNullValue();
        long used=writer.BytesCommitted+writer.BytesPending+256;
        if(rpg){
            var included=new List<JsonObject>();
            writer.WriteString("snapshotId",SnapshotId);writer.WriteStartArray("shells");
            foreach(var row in shells){
                var bytes=JsonSerializer.SerializeToUtf8Bytes(row,options);
                if(bytes.Length>58000||used+bytes.Length+1>limit)continue;
                writer.WriteRawValue(bytes,true);used+=bytes.Length+1;included.Add(row);
            }
            writer.WriteEndArray();ShellSignature=RpgLocalizedMigration.Signature(included);
        }
        writer.WriteStartArray("entries");int count=0;var overflow=new List<string>();
        foreach(var pair in entries){
            if(count>=maxRows){overflow.Add(pair.Key);continue;}
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new{source=pair.Key,text=pair.Value},options);
            if(rpg&&bytes.Length>=60000)continue;
            if(used+bytes.Length+1>limit){overflow.Add(pair.Key);continue;}
            writer.WriteRawValue(bytes,true);used+=bytes.Length+1;count++;
            if(rpg)ConfirmedExact.Add(pair.Key,pair.Value);
        }
        writer.WriteEndArray();writer.WriteEndObject();writer.Flush();
        EmbeddedStartupTail.For(this).Set(count,overflow);
        AppLog.Write(rpg?"rpg-session":environmentPrefix=="UNITY"?"unity-session":"renpy-session",
            $"startup preloaded={count} pending={entries.Count-count} bytes={file.Length}");
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        translationLaunch=translationAtStartup;
        var info=new ProcessStartInfo(exe){WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false};
        GameLaunchEnvironment.ClearSession(info);
        GameFontSettings.ApplyLaunch(info,exe,translationAtStartup,independent:true);
        if(environmentPrefix=="UNITY")
        {
            if(launchPrepared)throw new InvalidOperationException("此连接已经准备过启动。");
            // Recheck after a game update when a previous Fusion-owned
            // installation can be reused without running InstallPayload.
            if(UnityEmbeddedAdapter.Detect(exe) is {Backend:"Mono"} mono &&
                UnityEmbeddedAdapter.ReadLedger(mono)?.Files.Any(f=>f.Owned&&f.Path.Equals("doorstop_config.ini",StringComparison.OrdinalIgnoreCase))==true)
                UnityEmbeddedAdapter.CheckBundledMonoProfile(mono);
            launchPrepared=true;
            info.Environment["FUSION_UNITY_PIPE"]=PipeName;info.Environment["FUSION_UNITY_SECRET"]=secret;
            info.Environment["FUSION_UNITY_RESUME"]="261";
            info.Environment["FUSION_UNITY_TRANSLATION_START"]=translationAtStartup?"1":"0";
            if(startupFile is not null)info.Environment["FUSION_UNITY_STARTUP_FILE"]=startupFile;
            GameTestCopyEnvironment.Apply(info);
            monoLaunchPath=UnityMonoLaunchPath.Prepare(exe);
            if(monoLaunchPath is not null){info.FileName=monoLaunchPath.ExecutablePath;info.WorkingDirectory=monoLaunchPath.DirectoryPath;}
            loaderFailure=new(exe);
            if((translationAtStartup&&SteamLaunch)||UnityEmbeddedAdapter.Detect(exe)?.Backend=="Mono")launchBroker=new(exe,info);
            return info;
        }
        if(RenpyGameAdapter.Detect(exe) is not null)
        {info.Environment["FUSION_RENPY_RECONNECT"]=RenpyReconnect.PathFor(exe);info.Environment["FUSION_RENPY_CURSOR_LOG"]=Path.Combine(RenpyGameAdapter.Storage(exe),"cursor-state.json");info.Environment["FUSION_RENPY_PIPE"]=PipeName;info.Environment["FUSION_RENPY_SECRET"]=secret;info.Environment["FUSION_RENPY_TRANSLATION_START"]=translationAtStartup?"1":"0";if(startupFile is not null)info.Environment["FUSION_RENPY_STARTUP_FILE"]=startupFile;info.Environment["FUSION_RENPY_DATA_LOG"]=Path.Combine(RenpyGameAdapter.Storage(exe),"modifications");GameTestCopyEnvironment.Apply(info,true);return info;}
        info.Environment["FUSION_RPG_DATA_ROOT"]=(RpgMakerDataAdapter.Detect(exe)??throw new IOException("未识别 RPG 游戏数据目录。")).DataRoot;
        info.Environment["FUSION_RPG_RECONNECT"]=RenpyReconnect.PathFor(exe,true);
        info.Environment["FUSION_RPG_PIPE"]=PipeName;info.Environment["FUSION_RPG_SECRET"]=secret;
        info.Environment["FUSION_RPG_TRANSLATION_START"]=translationAtStartup?"1":"0";
        if(translationAtStartup&&startupFile is not null)info.Environment["FUSION_RPG_STARTUP_FILE"]=startupFile;
        GameTestCopyEnvironment.Apply(info,browser:true);
        Directory.CreateDirectory(RpgMakerDataAdapter.Storage(exe));info.Environment["FUSION_RPG_LOG"]=Path.Combine(RpgMakerDataAdapter.Storage(exe),"bridge.log");return info;
    }
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var info=StartInfo(translationAtStartup);
        if(translationAtStartup&&SteamLaunch)
        {
            string appId=SteamTranslationLaunch.RequireId(exe);
            if(launchBroker is not null&&monoLaunchPath is null)return await UnitySteamLaunch175.LaunchAsync(exe,appId,cancellation).ConfigureAwait(false);
            if(environmentPrefix=="UNITY")throw new IOException(SteamTranslationLaunch.Unavailable);
            bool renpy=info.Environment.ContainsKey("FUSION_RENPY_PIPE");
            var runtimes=renpy?RenpyGameAdapter.Detect(exe)?.RuntimeExecutables??[]:[];
            launchBroker=new(exe,info,"fusion-steam-"+appId,SteamTranslationLaunch.ScriptKeys(renpy),runtimes);
            return await UnitySteamLaunch175.LaunchAsync(exe,appId,cancellation,runtimes:runtimes).ConfigureAwait(false);
        }
        return Process.Start(info)??throw new IOException("未能启动游戏。");
    }
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(environmentPrefix=="UNITY"?180:45));
        try
        {
          for(int attempt=0;;attempt++)
          {
            bool peerVerified=false;
            try
            {
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            connectionStage=EmbeddedConnectionStage.Authenticating;
            if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid))throw new IOException("无法核对游戏连接。");
            using var process=Process.GetProcessById(checked((int)pid));
            if(reconnectPid is {} expected&&pid!=expected)throw new IOException("重新连接的游戏进程已改变。");
            string peerFile=process.MainModule?.FileName??"";
            if(!string.Equals(GameLaunchPathIdentity.Canonical(peerFile),exe,StringComparison.OrdinalIgnoreCase)&&RenpyGameAdapter.Detect(exe)?.RuntimeExecutables.Contains(peerFile,StringComparer.OrdinalIgnoreCase)!=true)
            {
                if(environmentPrefix is null&&peerFile.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)&&RpgMakerDataAdapter.Detect(exe)!=null)
                    throw new EmbeddedCompatibilityException("游戏通过临时程序运行，无法核对内嵌连接。请使用屏幕翻译。");
                throw new IOException("连接来自另一程序，已拒绝。");
            }
            if(launchBroker is not null&&process.StartTime.ToUniversalTime()<launchBroker.CreatedUtc)throw new IOException("连接来自另一程序，已拒绝。");
            peerVerified=true;
            reader=new GamePipeReplyReader(pipe);writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
            connectionStage=EmbeddedConnectionStage.WaitingForHello;
            if(Mailbox.Armed&&environmentPrefix=="UNITY")
            {
                using var intro=JsonDocument.Parse(await ReadLineAsync(timeout.Token).ConfigureAwait(false));
                if(!intro.RootElement.TryGetProperty("resumeNonce",out var nonce)||nonce.ValueKind!=JsonValueKind.String||
                   nonce.GetString() is not {Length:64} challenge||!challenge.All(Uri.IsHexDigit))throw new IOException("无法核对游戏连接。");
                var proof=System.Security.Cryptography.HMACSHA256.HashData(Encoding.ASCII.GetBytes(secret),Encoding.ASCII.GetBytes("fusion-translation-resume:"+challenge));
                await writer.WriteLineAsync(JsonSerializer.Serialize(new{resumeProof=Convert.ToHexString(proof)})).ConfigureAwait(false);
            }
            using var hello=JsonDocument.Parse(await ReadLineAsync(timeout.Token).ConfigureAwait(false));
            if(hello.RootElement.GetProperty("hello").GetInt32()!=1||hello.RootElement.GetProperty("secret").GetString()!=secret||hello.RootElement.GetProperty("pid").GetUInt32()!=pid)throw new IOException("游戏连接验证失败。");
            unityResumeSupported=environmentPrefix=="UNITY"&&hello.RootElement.TryGetProperty("translationResume",out var support)&&
                support.TryGetInt32(out var version)&&version==261;
            if(hello.RootElement.TryGetProperty("reconnect",out var reconnect)&&reconnect.TryGetInt32(out var protocol)&&
                (protocol==156&&RenpyGameAdapter.Detect(exe) is not null||
                 protocol==261&&(reconnectRpg||RpgMakerDataAdapter.Detect(exe) is not null)))
            {
                peerResumeProtocol=protocol;
                if(translationLaunch)RenpyReconnect.Publish(exe,PipeName,secret,process,protocol==261);
            }
            authenticated=true;connectionStage=EmbeddedConnectionStage.Ready;launchBroker?.Dispose();return;
            }
            catch(IOException)when(launchBroker is not null&&peerVerified&&!authenticated&&attempt<3&&!timeout.IsCancellationRequested)
            {
                // A verified launch stub can close before hello when Steam
                // replaces it. Keep the same scoped server for the new player.
                try{writer?.Dispose();}catch(IOException){}
                reader=null;writer=null;
                if(pipe.IsConnected)pipe.Disconnect();
                connectionStage=EmbeddedConnectionStage.WaitingForBridge;
            }
          }
        }
        catch{Dispose();throw;}
    }
    private Task<string> ReadLineAsync(CancellationToken cancellation)=>reader!.ReadLineAsync(cancellation);
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        using var retry=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        if(environmentPrefix!="UNITY")return await RequestOnceAsync(request,retry.Token).ConfigureAwait(false);
        return await UnityRequestRecovery.ExecuteAsync(token=>RequestOnceAsync(request,token),
            request["op"]?.GetValue<string>()=="translationDisable",request["deferIfPaused"]?.GetValue<bool>()==true,
            retry.Token,unityPauseBudget,waitForResume:TranslationFrameCommands.WaitForFrame(request)).ConfigureAwait(false);
    }
    private async Task<JsonElement> RequestOnceAsync(JsonObject request,CancellationToken cancellation)
    {
        var frameCommand=TranslationFrameCommands.WaitForFrame(request);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        if(!frameCommand)timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await requests.WaitAsync(timeout.Token).ConfigureAwait(false);
        bool requestSent=false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            // Once sent, drain this response even when its caller cancels. The next
            // request (including Disable) must not consume a previous response.
            using var transport=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            if(!frameCommand)transport.CancelAfter(TimeSpan.FromSeconds(8));
            if(!Connected)throw new IOException("此游戏尚未连接。");
            request=request.DeepClone().AsObject();request.Remove("deferIfPaused");request["id"]=++id;
            requestSent=true;
            await writer!.WriteLineAsync(request.ToJsonString().AsMemory(),transport.Token).ConfigureAwait(false);
            using var response=JsonDocument.Parse(await ReadLineAsync(transport.Token).ConfigureAwait(false));var obj=response.RootElement;
            if(obj.GetProperty("id").GetInt32()!=id)throw new IOException("游戏响应顺序不一致，已断开连接。");
            if(!obj.GetProperty("ok").GetBoolean())
            {
                if(environmentPrefix=="UNITY"&&obj.TryGetProperty("errorCode",out var code)
                    &&code.ValueKind==JsonValueKind.String&&code.GetString()=="unity-main-thread-paused"
                    &&obj.TryGetProperty("recoverable",out var recoverable)&&recoverable.ValueKind==JsonValueKind.True)
                    throw new UnityMainThreadPausedException();
                string message=obj.GetProperty("error").GetString()??"游戏没有接受此操作。";
                if(request["op"]?.GetValue<string>()=="translationEnable")message=GameFontRuntimeMessages.Canonical(message)??message;
                throw new GameDataOperationException(message);
            }
            return obj.GetProperty("result").Clone();
        }
        catch(UnityMainThreadPausedException){throw;}
        catch(GameDataOperationException){throw;}
        catch(OperationCanceledException)when(!requestSent&&cancellation.IsCancellationRequested&&!lifetime.IsCancellationRequested){throw;}
        catch{Dispose();throw;}
        finally{requests.Release();}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;lifetime.Cancel();pipe.Dispose();Mailbox.Dispose();launchBroker?.Dispose();
        try{writer?.Dispose();}catch(Exception ex)when(ex is IOException or ObjectDisposedException||AsyncStreamDisposalBusy(ex)){}
        finally{CleanupStartup();monoLaunchPath?.Dispose();}
    }
    private static bool AsyncStreamDisposalBusy(Exception error)
        =>error is InvalidOperationException&&error.TargetSite?.Name=="ThrowAsyncIOInProgress"
            &&(error.TargetSite.DeclaringType==typeof(StreamReader)||error.TargetSite.DeclaringType==typeof(StreamWriter));
    private void CleanupStartup()
    {
        try
        {
            if(startupFile is null||startupDirectory is null)return;
            string sessions=Path.GetFullPath(Path.Combine(AppDataPaths.Root,"embedded-sessions"));
            string folder=Path.GetFullPath(startupDirectory),file=Path.GetFullPath(startupFile);
            if(!string.Equals(Path.GetDirectoryName(folder),sessions,StringComparison.OrdinalIgnoreCase)
                ||!Guid.TryParseExact(Path.GetFileName(folder),"N",out _)
                ||!string.Equals(file,Path.Combine(folder,"startup.json"),StringComparison.OrdinalIgnoreCase))return;
            for(string? current=folder;current is not null;current=Path.GetDirectoryName(current))
                if(Directory.Exists(current)&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return;
            if(File.Exists(file))
            {
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)return;
                File.Delete(file);
            }
            // Never recursively remove a directory; another file makes it stay.
            if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {System.Diagnostics.Trace.WriteLine("Fusion startup cache cleanup was deferred: "+ex.GetType().Name);}
    }
}
internal sealed class GameDataOperationException(string message):Exception(message);

