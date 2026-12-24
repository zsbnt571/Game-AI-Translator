using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal static class VisionaireGameAdapter184
{
    internal const string Boundary="Visionaire 对白翻译：对白/旁白运行时取词、中文显示和已有译文复用；图片字、热点名和自定义绘制尚未覆盖。";
    private sealed record Ledger(int Version,string Exe,string ExeHash,string Archive,string ArchiveHash,string VebHash,string FontHash,string BridgeHash,bool Vis3=false);
    internal static string InGame(string exe,string name)=>GameMakerGameAdapter.InGame(exe,name);
    internal static string Storage(string exe)
    {
        string path=Path.Combine(AppDataPaths.Root,"visionaire",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant()))));
        for(string? p=path;p is not null;p=Path.GetDirectoryName(p))if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("翻译记录路径包含链接。");
        return path;
    }
    private static string Record(string exe)=>Path.Combine(Storage(exe),"install.json");
    internal static string Prepared(string exe)=>Path.Combine(Storage(exe),"bridge.veb");
    internal static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    private static string Resource(string name){using var stream=typeof(VisionaireGameAdapter184).Assembly.GetManifestResourceStream(name)??throw new IOException("Visionaire 翻译组件缺失。");using var reader=new StreamReader(stream);return reader.ReadToEnd();}
    internal static string Bootstrap()=>Bootstrap(false);
    private static string Bootstrap(bool legacy,bool prior=false)=>(legacy||prior?"":WebGameAdapter.Resource("ScriptIsolation.lua"))+PreviousBootstrap(legacy,prior);
    private static string PreviousBootstrap(bool legacy=false,bool prior=false)=>"local json=(function()\n"+Resource("Fusion.VisionaireJson.lua")+"\nend)()\n"+(legacy?ArchivedTranslationComponents.ReferenceSource("1.2.1-beta-VisionaireTranslationBridge.lua"):prior?ArchivedTranslationComponents.ReferenceSource("1.2.8-beta-VisionaireTranslationBridge.lua"):ArchivedTranslationComponents.WithNumericFields(Resource("Fusion.VisionaireTranslationBridge.lua")));
    private static string ArchivedBootstrap(string release)=>
        "local json=(function()\n"+Resource("Fusion.VisionaireJson.lua")+"\nend)()\n"+
        ArchivedTranslationComponents.WithNumericFields(ArchivedTranslationComponents.ReferenceSource(release+"-VisionaireTranslationBridge.lua"));
    private static string BridgeHash(string exe,bool legacy=false,bool prior=false)=>BridgeHash(exe,Bootstrap(legacy,prior));
    private static string BridgeHash(string exe,string script)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("VisionaireVeb198|"+Storage(exe)+"|"+script)));
    private static bool Digest(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static Ledger ReadRecord(string exe)
    {
        string file=Record(exe);AppDataPaths.RejectReparsePoints(file);if(new FileInfo(file).Length>8192)throw new IOException("Visionaire 翻译记录过大。");
        var value=JsonSerializer.Deserialize<Ledger>(File.ReadAllText(file))??throw new IOException("Visionaire 翻译记录无效。");
        if(value.Version!=184||!string.Equals(value.Exe,Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)||string.IsNullOrEmpty(value.Archive)||value.Archive!=Path.GetFileName(value.Archive)||!value.Archive.EndsWith(".vis",StringComparison.OrdinalIgnoreCase)||
           new[]{value.ExeHash,value.ArchiveHash,value.VebHash,value.FontHash,value.BridgeHash}.Any(s=>!Digest(s)))throw new IOException("Visionaire 翻译记录不属于所选游戏。");
        return value;
    }
    private static void Stopped(string exe)
    {
        if(FusionAdapterInstaller.ProcessState(new(exe,"Visionaire","Visionaire Studio","","",SupportLevel.Candidate,null,"visionaire"))!=FusionGameProcessState.Stopped)
            throw new IOException("请先退出游戏，再准备或恢复 Visionaire 翻译。");
    }
    internal static bool Candidate(string exe)
    {
        return OfflineTranslationCapabilities.InspectVisionaire(exe).SupportsEmbeddedAsset;
    }
    internal static bool HasRecord(string exe)=>File.Exists(Record(exe));
    internal static bool OwnsLegacyImage(string exe,string hash)
    {
        var r=ReadRecord(exe);
        return r.Vis3&&r.VebHash==hash&&Hash(Prepared(exe))==hash;
    }
    internal static string InspectionStamp(string exe)
    {
        string archive;try{archive=VisionaireCatalog183.ArchivePath(exe);}catch(IOException){archive=InGame(exe,"config.ini");}
        return exe+"|"+string.Join("|",new[]{exe,archive,InGame(exe,"game.veb"),Prepared(exe),Record(exe),Path.Combine(Storage(exe),"bridge-font.otf")}.Select(p=>{var f=new FileInfo(p);return f.Exists?f.Length+":"+f.LastWriteTimeUtc.Ticks:"missing";}));
    }
    internal static bool IsInstalled(string exe)
    {
        try{var l=ReadRecord(exe);AppDataPaths.RejectReparsePoints(Prepared(exe));AppDataPaths.RejectReparsePoints(Path.Combine(Storage(exe),"bridge-font.otf"));string external=InGame(exe,"game.veb");return string.Equals(VisionaireCatalog183.ArchivePath(exe),InGame(exe,l.Archive),StringComparison.OrdinalIgnoreCase)&&(l.BridgeHash==BridgeHash(exe)||l.BridgeHash==BridgeHash(exe,PreviousBootstrap())||l.BridgeHash==BridgeHash(exe,true)||l.BridgeHash==BridgeHash(exe,false,true)||l.BridgeHash==BridgeHash(exe,ArchivedBootstrap("1.4.7"))||l.BridgeHash==BridgeHash(exe,ArchivedBootstrap("1.4.3"))||l.BridgeHash==BridgeHash(exe,ArchivedBootstrap("1.4.1")))&&l.ExeHash==Hash(exe)&&l.ArchiveHash==Hash(InGame(exe,l.Archive))&&l.VebHash==Hash(Prepared(exe))&&(!File.Exists(external)||l.VebHash==Hash(external))&&l.FontHash==Hash(Path.Combine(Storage(exe),"bridge-font.otf"));}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){return false;}
    }
    private static Ledger? Transferred(string exe)
    {
        if(HasRecord(exe))return null;
        string baked=Prepared(exe),external=InGame(exe,"game.veb"),font=Path.Combine(Storage(exe),"bridge-font.otf");
        var files=new[]{baked,external}.Where(File.Exists).ToArray();
        if(files.Length==0)return null;
        foreach(string path in files)AppDataPaths.RejectReparsePoints(path);
        AppDataPaths.RejectReparsePoints(font);
        string sourceFont=Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker","bridge-font.otf");
        if(!File.Exists(sourceFont)||File.Exists(font)&&!GameFontCoverage.MatchesBundled(Hash(font),Hash(sourceFont)))return null;
        if(OfflineTranslationCapabilities.InspectVisionaire(exe).Format=="VIS3")return null;
        string archive=VisionaireCatalog183.ArchivePath(exe);
        if(new FileInfo(archive).Length>128*1024*1024)return null;
        byte[] raw=File.ReadAllBytes(archive);var main=VisionaireCatalog183.Main(raw,CancellationToken.None);
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(main.Offset+4));
        if(main.Format=="VXX")count^=0x15274865;
        var document=VisionaireRuntimeDocument184.Build(main.Data,count,Bootstrap(),font,CancellationToken.None,packagedFont:sourceFont).Document;
        string expected=Convert.ToHexString(SHA256.HashData(document));
        bool prior=files.Any(path=>new FileInfo(path).Length!=document.Length||Hash(path)!=expected);
        if(prior)
        {
            document=VisionaireRuntimeDocument184.Build(main.Data,count,Bootstrap(false,true),font,CancellationToken.None,packagedFont:sourceFont).Document;
            expected=Convert.ToHexString(SHA256.HashData(document));
            foreach(var release in new[]{"1.4.7","1.4.3","1.4.1","1.2.10-beta","1.2.9-beta"})
            {
                if(files.All(path=>new FileInfo(path).Length==document.Length&&Hash(path)==expected))break;
                string previous=ArchivedBootstrap(release);
                document=VisionaireRuntimeDocument184.Build(main.Data,count,previous,font,CancellationToken.None,packagedFont:sourceFont).Document;
                expected=Convert.ToHexString(SHA256.HashData(document));
            }
            if(files.Any(path=>new FileInfo(path).Length!=document.Length||Hash(path)!=expected))return null;
        }
        return new(184,Path.GetFullPath(exe),Hash(exe),Path.GetFileName(archive),Convert.ToHexString(SHA256.HashData(raw)),expected,Hash(File.Exists(font)?font:sourceFont),BridgeHash(exe,false,prior));
    }
    internal static bool HasTransferred(string exe)
    {
        try{return Transferred(exe)!=null;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){return false;}
    }
    internal static void Install(string exe)
    {
        var capability=OfflineTranslationCapabilities.InspectVisionaire(exe);
        capability.RequireReadable();
        if(!capability.SupportsEmbeddedAsset)throw new IOException(capability.OfflineUse);
        Stopped(exe);
        string payload=Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker","bridge-font.otf");
        if(IsInstalled(exe)&&ReadRecord(exe) is {} active&&active.BridgeHash==BridgeHash(exe)&&active.FontHash==Hash(payload))return;
        if(File.Exists(InGame(exe,"game.veb")))MovedRecord(exe,true);
        if(Transferred(exe) is {} recovered)
        {
            string archiveDir=Path.Combine(Storage(exe),"transferred-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(archiveDir);
            foreach(string path in new[]{Prepared(exe),InGame(exe,"game.veb")}.Where(File.Exists))
            {
                string copy=Path.Combine(archiveDir,Path.GetFileName(path));File.Copy(path,copy);
                if(Hash(copy)!=recovered.VebHash)throw new IOException("组件备份失败，未安装。");
            }
            PortableDataStorage.WriteJson(Record(exe),recovered);
        }
        string external=InGame(exe,"game.veb"),store=Storage(exe),font=Path.Combine(store,"bridge-font.otf"),prepared=Prepared(exe);
        string? receipt=LibraryComponentInventory.Digest(Record(exe));
        Ledger? old=receipt!=null?ReadRecord(exe):null;
        byte[]? previous=null;
        if(File.Exists(external))
        {
            if(old is null||Hash(external)!=old.VebHash)throw new IOException(LibraryComponentInventory.Refusal("游戏已有其他 game.veb，未覆盖现有补丁。请先恢复该补丁后再接入。"));
            // Keep the owned launch document available until the replacement is verified.
        }
        AppDataPaths.RejectReparsePoints(prepared);AppDataPaths.RejectReparsePoints(font);
        if(File.Exists(prepared)){if(old is null||Hash(prepared)!=old.VebHash)throw new IOException("暂存的翻译组件已改变，未覆盖。");previous=File.ReadAllBytes(prepared);}
        string archive=VisionaireCatalog183.ArchivePath(exe);
        if(new FileInfo(archive).Length>128*1024*1024)throw new IOException("主资源超过本次接入范围。");
        string exeHash=Hash(exe);byte[] raw=File.ReadAllBytes(archive);string sourceHash=Convert.ToHexString(SHA256.HashData(raw));
        var main=VisionaireCatalog183.Main(raw,CancellationToken.None);
        var inspection=VisionaireRuntimeDocument184.Inspect(main.Data,CancellationToken.None);
        if(inspection.ExistingHookRisk)throw new IOException("此 Visionaire 项目已有自定义脚本；尚未验证文字钩子兼容性，未覆盖原渲染流程。仍可读取和准备译文。");
        uint tableEntries=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(main.Offset+4));if(main.Format=="VXX")tableEntries^=0x15274865;
        GameFontCoverage.RequireChinesePayload(payload);
        string fontHash=Hash(payload);Directory.CreateDirectory(store);
        string? beforeFont=LibraryComponentInventory.Digest(font);
        if(beforeFont!=null&&!GameFontCoverage.MatchesBundled(beforeFont,fontHash))throw new IOException("翻译字体副本已改变，未覆盖。");
        bool vis3=raw.AsSpan(0,4).SequenceEqual("VIS3"u8);
        var built=VisionaireRuntimeDocument184.Build(main.Data,tableEntries,vis3?VisionaireLegacySession.Loader:Bootstrap(),font,CancellationToken.None,packagedFont:payload);
        var image=vis3?VisionaireLegacySession.Pack(raw,main.Offset,built.Document):built.Document;
        string digest=Convert.ToHexString(SHA256.HashData(image));
        var next=new Ledger(184,Path.GetFullPath(exe),exeHash,Path.GetFileName(archive),sourceHash,digest,fontHash,BridgeHash(exe),vis3);
        var changes=new List<ComponentUpgrade.Change>{
            ComponentUpgrade.Change.Copy(font,beforeFont,payload),
            ComponentUpgrade.Change.Bytes(prepared,previous==null?null:old!.VebHash,image)
        };
        if(File.Exists(external)&&old!=null)changes.Add(ComponentUpgrade.Change.Bytes(external,old.VebHash,built.Document));
        changes.Add(ComponentUpgrade.Change.Record(Record(exe),receipt,next));
        ComponentUpgrade.Apply(changes,()=>Stopped(exe),()=>IsInstalled(exe));
    }
    // Keep the prepared snapshot outside the game. It is published only for a
    // Fusion-owned launch and removed as soon as the definition script responds.
    internal static VisionaireLegacySession? PrepareLaunch(string exe,string folder,System.Diagnostics.ProcessStartInfo start)
    {
        Stopped(exe);if(!IsInstalled(exe))throw new IOException("游戏或翻译组件已改变，请重新应用翻译。");
        string external=InGame(exe,"game.veb");var record=ReadRecord(exe);
        if(record.Vis3)
        {
            VisionaireLegacySession.Recover(exe);
            return VisionaireLegacySession.Start(folder,exe,record.VebHash,start);
        }
        if(File.Exists(external)){if(Hash(external)!=record.VebHash)throw new IOException(LibraryComponentInventory.Refusal("游戏已有其他补丁，未覆盖。"));return null;}
        string temp=InGame(exe,".fusion-visionaire-"+Guid.NewGuid().ToString("N")+".tmp");
        try{File.Copy(Prepared(exe),temp);Stopped(exe);if(!IsInstalled(exe))throw new IOException("游戏在启动准备期间已改变。");File.Move(temp,external,false);}
        finally{if(File.Exists(temp))File.Delete(temp);}
        return null;
    }
    internal static void ClearLaunch(string exe)
    {
        string external=InGame(exe,"game.veb");if(!File.Exists(external))return;
        var record=ReadRecord(exe);if(Hash(external)!=record.VebHash)throw new IOException("临时主数据已被修改，未删除。");File.Delete(external);
    }
    internal static bool MovedRecord(string exe,bool claim=false)
    {
        if(HasRecord(exe))return false;
        var external=InGame(exe,"game.veb");
        foreach(var (file,old) in GameRelocation.Receipts<Ledger>(Record(exe),r=>r.Exe))
        {
            if(old.Version!=184||string.IsNullOrEmpty(old.Archive)||old.Archive!=Path.GetFileName(old.Archive)||
               !old.Archive.EndsWith(".vis",StringComparison.OrdinalIgnoreCase)||!File.Exists(InGame(exe,old.Archive))||
               old.ExeHash!=Hash(exe)||old.ArchiveHash!=Hash(InGame(exe,old.Archive)))continue;
            string folder=Path.GetDirectoryName(file)!;
            string prepared=Path.Combine(folder,"bridge.veb"),font=Path.Combine(folder,"bridge-font.otf");
            AppDataPaths.RejectReparsePoints(prepared);AppDataPaths.RejectReparsePoints(font);
            if(!File.Exists(prepared)||Hash(prepared)!=old.VebHash||!File.Exists(font)||Hash(font)!=old.FontHash||
               File.Exists(external)&&Hash(external)!=old.VebHash)continue;
            if(claim)
            {
                Stopped(exe);
                Directory.CreateDirectory(Storage(exe));
                if(!File.Exists(Prepared(exe)))LibraryComponentChanges.VerifiedCopy(prepared,Prepared(exe),old.VebHash);
                if(Hash(Prepared(exe))!=old.VebHash)throw new IOException(LibraryComponentInventory.Conflict(Prepared(exe)));
                PortableDataStorage.WriteJson(Record(exe),old with{Exe=Path.GetFullPath(exe)});
            }
            return true;
        }
        return false;
    }
    internal static void Restore(string exe)
    {
        Stopped(exe);if(!HasRecord(exe)&&!MovedRecord(exe,true))return;var record=ReadRecord(exe);
        if(record.Vis3)VisionaireLegacySession.Recover(exe);
        string path=InGame(exe,"game.veb");
        if(File.Exists(path)){if(Hash(path)!=record.VebHash)throw new IOException("外置主数据已被其他程序修改，未删除。");File.Delete(path);}
        string prepared=Prepared(exe);if(File.Exists(prepared)){if(Hash(prepared)!=record.VebHash)throw new IOException("暂存组件已被修改，未删除。");File.Delete(prepared);}
        File.Delete(Record(exe)); // Keep the reusable font and all saved translations.
    }
}
