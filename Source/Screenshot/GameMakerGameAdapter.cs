using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed record GameMakerEngine(string Resource, string Version, bool Candidate, byte Bytecode, bool HasVmCode, bool CustomDrawing=false);

internal static class GameMakerGameAdapter
{
    internal const string CustomDrawing="没有检测到标准文字绘制调用，可使用屏幕翻译。";
    internal const string Patched=".fusion-gamemaker.win";
    internal const string CatalogBoundary = "收录可追踪到文字绘制的原文和游戏引用的多语言表。动态拼接、自定义绘制和图片文字可能仍需在游玩时识别。";
    private static readonly string[] Owned=[Patched,".fusion-gamemaker/bridge-font.otf",".fusion-gamemaker/catalog.json"];
    private sealed record Ledger(string Exe,string SourceHash,string ExeHash,string BridgeHash,Dictionary<string,string> Files,string? SaveName=null);
    internal static string ToolRoot=>Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker");
    private static string PayloadFingerprint(string? scriptHash=null,string? fontHash=null,string? patch=null)=>HashText(string.Concat(
        new[]{"GameMakerPatch.csx","GameMakerTranslationBridge.gml","bridge-font.otf","UndertaleModLib.dll","Underanalyzer.dll"}
        .Select(p=>p=="GameMakerPatch.csx"&&patch!=null?patch:p=="bridge-font.otf"&&fontHash!=null?fontHash:p=="GameMakerTranslationBridge.gml"&&scriptHash is not null?scriptHash:Hash(Path.Combine(ToolRoot,p)))));
    private static readonly Lazy<string> PayloadHash=new(()=>PayloadFingerprint());
    // The retained package and its source baseline shipped different text renderers.
    private const string PreviousPatch="C292784FFF0101BF0B15AB580ED98E234CB258A0ADFAED8AEDDF06A35BFD099D";
    private static readonly Lazy<HashSet<string>> CompatiblePayloads=new(()=>new HashSet<string>([
        PayloadHash.Value,PayloadFingerprint(null,GameFontCoverage.PriorFont),
        PayloadFingerprint("7F9EBABD6A6FA0798DE232AE4D49009348DCA6DCDA450F7EEE6A41FC9A3E7D95",patch:PreviousPatch),
        PayloadFingerprint("7F9EBABD6A6FA0798DE232AE4D49009348DCA6DCDA450F7EEE6A41FC9A3E7D95",GameFontCoverage.PriorFont,PreviousPatch),
        PayloadFingerprint("CCEA1DA7E8689B1F2C2C3283FD1A9DC55FA276400E7A6D4A9882E49EF4E66968",patch:PreviousPatch),
        PayloadFingerprint("7F9EBABD6A6FA0798DE232AE4D49009348DCA6DCDA450F7EEE6A41FC9A3E7D95",null,"D6F8B3701F10A1C26D389EFF7AA2023854650CE38F0EF6FB8038B58167C8AD15"),
        ..new[]{"FB5E1E7982D60CDC08AA68D20C08FB02F8F475879A402A0761796EDB4FF69163",
            "7C50274DC2B04712D53AD76FA293D628B0A8A620DD78585A153E930BE8FB15AD",
            "539286F059E69B3D43FBB26694D2072F816627D34387B05305C20C737F29182D"}
            .SelectMany(script=>new string?[]{null,GameFontCoverage.PriorFont}.Select(font=>
                PayloadFingerprint(script,font,"D78794F1689735243BCA5144238A3521DBB4C396EBA3F9C2A67771A70897D865"))),
        PayloadFingerprint("FB5E1E7982D60CDC08AA68D20C08FB02F8F475879A402A0761796EDB4FF69163",patch:PreviousPatch),
        PayloadFingerprint("7C50274DC2B04712D53AD76FA293D628B0A8A620DD78585A153E930BE8FB15AD",GameFontCoverage.PriorFont,patch:PreviousPatch),
        PayloadFingerprint("539286F059E69B3D43FBB26694D2072F816627D34387B05305C20C737F29182D",GameFontCoverage.PriorFont,patch:PreviousPatch),
        PayloadFingerprint("7C50274DC2B04712D53AD76FA293D628B0A8A620DD78585A153E930BE8FB15AD",patch:PreviousPatch),
        PayloadFingerprint("539286F059E69B3D43FBB26694D2072F816627D34387B05305C20C737F29182D",patch:PreviousPatch)],StringComparer.Ordinal));
    internal static string Storage(string exe)=>Path.Combine(AppDataPaths.Root,"gamemaker-adapters",HashText(Path.GetFullPath(exe).ToUpperInvariant()));
    private static string Record(string exe)=>Path.Combine(Storage(exe),"install.json");
    internal static string Hash(string path){using var input=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(input));}
    private static string HashText(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string InGame(string exe,string relative)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(exe))!,path=Path.GetFullPath(Path.Combine(root,relative));
        if(!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("组件路径不属于游戏目录。");
        for(string? p=path;p is not null;p=Path.GetDirectoryName(p))
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("游戏路径包含链接，未写入组件。");
        return path;
    }
    internal static GameMakerEngine? Detect(string exe)
    {
        try { return ProbeResource(InGame(exe, "data.win")); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static GameMakerEngine ProbeResource(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        const string invalid = "data.win 不是完整的 GameMaker FORM 主资源。";
        if (stream.Length < 80 || stream.Length > 2L * 1024 * 1024 * 1024 ||
            reader.ReadUInt32() != 0x4D524F46 || reader.ReadUInt32() + 8L != stream.Length)
            throw new InvalidDataException(invalid);

        (long Start,uint Length) functions=default,heap=default;
        bool general = false, strings = false, code = false, sequence = false, curves = false;
        byte bytecode = 0;
        uint major = 0, minor = 0, release = 0, build = 0;
        int chunks = 0;
        while (stream.Position < stream.Length)
        {
            if (++chunks > 128 || stream.Length - stream.Position < 8)
                throw new InvalidDataException(invalid);
            uint tag = reader.ReadUInt32(), size = reader.ReadUInt32();
            long start = stream.Position, end = start + size;
            if (end > stream.Length)
                throw new InvalidDataException(invalid);
            switch (tag)
            {
                case 0x384E4547 when size >= 64: // GEN8
                    if (general) throw new InvalidDataException(invalid);
                    general = true;
                    stream.Position = start + 1;
                    bytecode = reader.ReadByte();
                    stream.Position = start + 44;
                    major = reader.ReadUInt32();
                    minor = reader.ReadUInt32();
                    release = reader.ReadUInt32();
                    build = reader.ReadUInt32();
                    break;
                case 0x47525453 when size >= 4: strings = true; heap=(start,size); break; // STRG
                case 0x434E5546 when size >= 4: functions=(start,size); break; // FUNC
                case 0x45444F43 when size >= 4: code = reader.ReadUInt32() > 0; break; // CODE
                case 0x4E514553: sequence = true; break; // SEQN
                case 0x56524341: curves = true; break; // ACRV
            }
            stream.Position = end;
        }
        if (!general || !strings)
            throw new InvalidDataException(invalid);
        // Modern exports may retain 2.0.0.0 in GEN8. SEQN and ACRV identify
        // the newer resource layout, which the full reader checks again.
        bool modern = major == 2 && (minor >= 3 || sequence && curves) || major is >= 2022 and <= 2026;
        string version = major == 2 && minor < 3 && modern ? "2.3+（资源结构）" : $"{major}.{minor}.{release}.{build}";
        bool candidate=code&&bytecode==17&&modern;
        bool custom=candidate&&OnlyCustomDrawing(reader,functions,heap);
        return new(path,version,candidate&&!custom,bytecode,code,custom);
    }

    // FUNC stores an absolute STRG pointer followed by the use count and
    // first site. Only exclude a VM after validating the whole table. Unknown
    // shapes and unusually large tables still go through the full reader.
    private static bool OnlyCustomDrawing(BinaryReader reader,(long Start,uint Length) functions,(long Start,uint Length) heap)
    {
        if(functions.Length<16||heap.Length is <12 or >4194304)return false;
        reader.BaseStream.Position=functions.Start;
        int n=reader.ReadInt32();
        if(n is <=0 or >32768||4+12*n>functions.Length)return false;
        var data=reader.ReadBytes(n*12);
        if(data.Length!=12*n)return false;
        reader.BaseStream.Position=heap.Start;
        var names=reader.ReadBytes((int)heap.Length);
        if(names.Length!=heap.Length)return false;
        int count=BitConverter.ToInt32(names);
        if(count is <1 or >400000||count*4+4>names.Length)return false;
        bool image=false;
        for(int i=0;i<n;i++)
        {
            long at=BitConverter.ToUInt32(data,i*12)-heap.Start;
            if(at<count*4+8||at>=names.Length)return false;
            int pos=(int)at,len=BitConverter.ToInt32(names,pos-4);
            if(len is <1 or >4096||pos+len>=names.Length||names[pos+len]!=0)return false;
            int uses=BitConverter.ToInt32(data,i*12+4);
            if(uses<0)return false;
            if(uses==0)continue;
            var name=names.AsSpan(pos,len);
            if(name.StartsWith("draw_text"u8))return false;
            image|=name.StartsWith("draw_sprite"u8)||name.SequenceEqual("draw_self"u8)||name.StartsWith("draw_surface"u8);
        }
        return image;
    }
    private static void Stopped(string exe)
    {
        if(FusionAdapterInstaller.ProcessState(new(exe,"GameMaker","GameMaker","","",SupportLevel.Candidate,null,"gamemaker"))!=FusionGameProcessState.Stopped)
            throw new IOException("请先退出游戏，再准备或恢复翻译。");
    }
    internal static bool HasRecord(string exe)=>File.Exists(Record(exe));
    private static Ledger ReadLedger(string exe)
    {
        if(new FileInfo(Record(exe)).Length>16384)throw new IOException("组件记录过大。");
        var record=JsonSerializer.Deserialize<Ledger>(File.ReadAllText(Record(exe)))??throw new IOException("组件记录无效。");
        if(!record.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)||record.Files.Count!=Owned.Length||Owned.Any(p=>!record.Files.ContainsKey(p)))throw new IOException("组件记录不属于所选游戏。");
        return record;
    }
    internal static bool MovedRecord(string exe,bool claim=false)
    {
        if(HasRecord(exe)||!Owned.All(p=>File.Exists(InGame(exe,p))))return false;
        var engine=Detect(exe);
        if(engine==null)return false;
        foreach(var (_,old) in GameRelocation.Receipts<Ledger>(Record(exe),r=>r.Exe))
        {
            if(old.Files==null||old.Files.Count!=Owned.Length||old.ExeHash!=Hash(exe)||old.SourceHash!=Hash(engine.Resource)||
                !Owned.All(p=>old.Files.GetValueOrDefault(p)==Hash(InGame(exe,p))))continue;
            if(claim)
            {
                Stopped(exe);Directory.CreateDirectory(Storage(exe));
                PortableDataStorage.WriteJson(Record(exe),old with{Exe=Path.GetFullPath(exe)});
            }
            return true;
        }
        return false;
    }
    internal static string SaveName(string exe){
        string? name=ReadLedger(exe).SaveName;
        if(string.IsNullOrWhiteSpace(name)||name.Length>160||name is "." or ".."||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name.EndsWith(' '))throw new IOException("游戏存储目录信息无效，请重新应用翻译。");
        return name;
    }
    internal static bool IsInstalled(string exe)
    {
        try{var r=ReadLedger(exe);var engine=Detect(exe);return engine?.Candidate==true&&CompatiblePayloads.Value.Contains(r.BridgeHash)&&r.SourceHash==Hash(engine.Resource)&&r.ExeHash==Hash(exe)&&r.Files.All(p=>Hash(InGame(exe,p.Key))==p.Value);}
        catch{return false;}
    }
    internal static bool CurrentBridge(string exe)=>ReadLedger(exe).BridgeHash==PayloadHash.Value;
    internal static string InspectionStamp(string exe)=>exe+"|"+string.Join("|",new[]{Record(exe),InGame(exe,"data.win"),InGame(exe,Patched),InGame(exe,".fusion-gamemaker/bridge-font.otf")}.Select(p=>{var f=new FileInfo(p);return f.Exists?f.Length+":"+f.LastWriteTimeUtc.Ticks:"missing";}));
    private static ProcessStartInfo ToolStart(string resource)
    {
        string cli = Path.Combine(ToolRoot, "UndertaleModCli.exe");
        if (!File.Exists(cli)) throw new FileNotFoundException("缺少 GameMaker 资源处理组件。", cli);
        var start = new ProcessStartInfo(cli)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = ToolRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "load", resource, "-s", Path.Combine(ToolRoot, "GameMakerPatch.csx") })
            start.ArgumentList.Add(arg);
        return start;
    }

    private static bool HasBridgeStrings(string path)
    {
        // Both identifiers are emitted into the STRG section of Fusion's private derived resource.
        byte[] a="obj_fusion130_bridge"u8.ToArray(),b="gml_GlobalScript_fusion130_bridge"u8.ToArray();
        using var stream=File.OpenRead(path);
        using var reader=new BinaryReader(stream);
        if(stream.Length<16||reader.ReadUInt32()!=0x4d524f46)return false;
        stream.Position=8;
        while(stream.Position+8<=stream.Length)
        {
            uint kind=reader.ReadUInt32(),length=reader.ReadUInt32();
            long end=stream.Position+length;
            if(end>stream.Length)return false;
            if(kind==0x47525453)
            {
                int keep=Math.Max(a.Length,b.Length)-1;
                byte[] bytes=new byte[65536+keep];
                int retained=0;bool controller=false,script=false;
                while(stream.Position<end)
                {
                    int n=(int)Math.Min(65536,end-stream.Position);
                    stream.ReadExactly(bytes.AsSpan(retained,n));
                    var window=bytes.AsSpan(0,retained+n);
                    controller|=window.IndexOf(a)>=0;script|=window.IndexOf(b)>=0;
                    if(controller&&script)return true;
                    retained=Math.Min(keep,window.Length);window[^retained..].CopyTo(bytes);
                }
                return false;
            }
            stream.Position=end;
        }
        return false;
    }
    internal static bool HasTransferred(string exe)
    {
        try
        {
            if(HasRecord(exe)||Detect(exe) is not {Candidate:true})return false;
            string patched=InGame(exe,Patched);
            if(!File.Exists(patched)||!ProbeResource(patched).Candidate||!HasBridgeStrings(patched))return false;
            string font=InGame(exe,Owned[1]),catalog=InGame(exe,Owned[2]);
            if(!File.Exists(font)||!GameFontCoverage.MatchesBundled(Hash(font),Hash(Path.Combine(ToolRoot,"bridge-font.otf")))||!File.Exists(catalog))return false;
            using var input=File.OpenRead(catalog);if(input.Length>32*1024*1024)return false;
            using var doc=JsonDocument.Parse(input);return doc.RootElement.ValueKind==JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("texts",out var texts)&&texts.ValueKind==JsonValueKind.Array;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){return false;}
    }
    // The game may have been updated since installation. Read the old private
    // resource as data only. Its controller must match the archived Fusion
    // bytecode (Git 2ee6572f + 995b1b22) and reproduce its own whole catalogue.
    private static bool VerifyLegacyController(string resource,string catalogue,string stage)
    {
        string dir=Path.Combine(stage,"verify-controller");Directory.CreateDirectory(dir);
        string script=Path.Combine(dir,"verify.csx");
        File.WriteAllText(script,WebGameAdapter.Resource("GameMakerVerify.csx"),new UTF8Encoding(false));
        var info=ToolStart(resource);info.ArgumentList[^1]=script;
        info.Environment["FUSION_GM_BUILD"]=dir;
        using var p=Process.Start(info)??throw new IOException("无法启动资源处理组件。");
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(120000)){p.Kill(true);return false;}
        Task.WaitAll(stdout,stderr);
        string proof=Path.Combine(dir,"controller.json"),index=Path.Combine(dir,"catalog.json");
        return p.ExitCode==0&&File.Exists(proof)&&File.Exists(index)&&
            Hash(proof)=="3CBD59537C1863FB118A24904469784306F92194CDCB87840E4A6CE5E834A0BF"&&Hash(index)==catalogue;
    }
    internal static void Install(string exe)
    {
        Stopped(exe);var engine=Detect(exe)??throw new IOException("未识别 GameMaker 资源。");
        if(engine.CustomDrawing)throw new EmbeddedCompatibilityException(CustomDrawing);
        if(!engine.Candidate)throw new EmbeddedCompatibilityException("此 GameMaker 编译格式尚未接入；当前候选支持 2.3+ 的 VM 脚本格式。");
        string bridge=Path.Combine(ToolRoot,"GameMakerTranslationBridge.gml"),font=Path.Combine(ToolRoot,"bridge-font.otf");
        GameFontCoverage.RequireChinesePayload(font);
        MovedRecord(exe,true);
        string bridgeHash=PayloadHash.Value;
        string? receipt=LibraryComponentInventory.Digest(Record(exe));
        Ledger? old=receipt==null?null:ReadLedger(exe);
        if(old!=null&&IsInstalled(exe)&&old.BridgeHash==bridgeHash&&old.Files[Owned[1]]==Hash(font))return;
        bool transferred=old==null&&HasTransferred(exe);
        foreach(string p in Owned)if(old==null&&!transferred&&File.Exists(InGame(exe,p)))throw new IOException(LibraryComponentInventory.Conflict(p));
        string stage=Path.Combine(Storage(exe),"build-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
        string sourceHash=Hash(engine.Resource),exeHash=Hash(exe),output=Path.Combine(stage,"patched.win");
        void Generate(string directory,string script,string? patchPath=null)
        {
            var info=ToolStart(engine.Resource);
            if(patchPath!=null)info.ArgumentList[^1]=patchPath;
            info.ArgumentList.Add("-o");info.ArgumentList.Add(Path.Combine(directory,Path.GetFileName(output)));
            info.Environment["FUSION_GM_BUILD"]=directory;info.Environment["FUSION_GM_BRIDGE"]=script;
            info.Environment.Remove("FUSION_GM_CATALOG_ONLY");
            string marker=InGame(exe,GameTestCopyEnvironment.Marker);
            if(File.Exists(marker)){
                if(new FileInfo(marker).Length>128||File.ReadAllText(marker).Trim()!="FusionTranslationTestCopy/1")throw new IOException("测试副本标记无效。");
                info.Environment["FUSION_GM_TEST_NAME"]="FusionGameMakerTest_"+HashText(Path.GetFullPath(exe))[..16];
            }else info.Environment.Remove("FUSION_GM_TEST_NAME");
            using(var process=Process.Start(info)??throw new IOException("无法启动资源处理组件。")){
                var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(120000)){process.Kill(true);throw new IOException("GameMaker 资源处理超时，原资源未更改。");}
                string log=stdout.GetAwaiter().GetResult()+stderr.GetAwaiter().GetResult();File.WriteAllText(Path.Combine(directory,"build.log"),log);
                if(process.ExitCode!=0||!File.Exists(Path.Combine(directory,Path.GetFileName(output))))throw new IOException("GameMaker 资源处理失败，原资源未更改。"+SafeDiagnosticOutput.Summary(log.Length>1000?log[^1000..]:log));
            }
        }
        Generate(stage,bridge);
        if(sourceHash!=Hash(engine.Resource)||exeHash!=Hash(exe))throw new IOException("游戏在处理期间更新，已停止安装。");
        var inputs=new[]{output,font,Path.Combine(stage,"catalog.json")};
        using var patch=JsonDocument.Parse(File.ReadAllText(Path.Combine(stage,"patch.json")));
        string saveName=patch.RootElement.GetProperty("saveName").GetString()??"";
        var record=new Ledger(Path.GetFullPath(exe),sourceHash,exeHash,bridgeHash,Owned.Select((p,i)=>(p,i)).ToDictionary(x=>x.p,x=>Hash(inputs[x.i])),saveName);
        if(old!=null)
        {
            if(!string.IsNullOrEmpty(old.SaveName)&&old.SaveName!=saveName)throw new IOException("游戏存储目录信息无效，请重新应用翻译。");
            var changes=Owned.Select((p,i)=>ComponentUpgrade.Change.Copy(InGame(exe,p),old.Files[p],inputs[i]))
                .Append(ComponentUpgrade.Change.Record(Record(exe),receipt,record));
            ComponentUpgrade.Apply(changes,()=>Stopped(exe),()=>IsInstalled(exe));
            if(Hash(output)==record.Files[Patched])File.Delete(output);
            return;
        }
        if(transferred)
        {
            string previous=InGame(exe,Patched);
            var prior=Owned.ToDictionary(p=>p,p=>Hash(InGame(exe,p)));
            bool matches=Hash(inputs[0])==prior[Patched]&&Hash(inputs[2])==prior[Owned[2]];
            if(!matches)matches=VerifyLegacyController(previous,prior[Owned[2]],stage);
            foreach(string archivedName in new[]{"1.2.10-beta-GameMakerTranslationBridge.gml","1.2.9-beta-GameMakerTranslationBridge.gml","GameMakerTranslationBridge.gml"})
            {
                if(matches)break;
                string check=Path.Combine(stage,"verify-"+archivedName);Directory.CreateDirectory(check);
                string script=Path.Combine(check,"bridge.gml"),patchPath=Path.Combine(check,"GameMakerPatch.csx");
                File.WriteAllText(script,ArchivedTranslationComponents.ReferenceSource(archivedName),new UTF8Encoding(false));
                File.WriteAllText(patchPath,ArchivedTranslationComponents.ReferenceSource(archivedName.StartsWith("1.2.10-beta-",StringComparison.Ordinal)?"1.2.10-beta-GameMakerPatch.csx":"1.2.9-beta-GameMakerPatch.csx"),new UTF8Encoding(false));
                Generate(check,script,patchPath);
                matches=Hash(Path.Combine(check,Path.GetFileName(output)))==prior[Patched]&&Hash(Path.Combine(check,"catalog.json"))==prior[Owned[2]];
            }
            if(!HasTransferred(exe)||!matches)throw new IOException(LibraryComponentInventory.Conflict(Patched+" / "+Owned[2]));
            var archived=new Ledger(Path.GetFullPath(exe),sourceHash,exeHash,"transferred",prior,saveName);
            string backup=Path.Combine(Storage(exe),"transferred-"+Guid.NewGuid().ToString("N"));
            foreach(var (relative,oldHash) in archived.Files)
            {
                string copy=Path.Combine(backup,relative);Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(InGame(exe,relative),copy);
                if(Hash(copy)!=oldHash)throw new IOException("组件备份失败，未安装。");
            }
            var changes=Owned.Select((p,i)=>ComponentUpgrade.Change.Copy(InGame(exe,p),prior[p],inputs[i]))
                .Append(ComponentUpgrade.Change.Record(Record(exe),null,record));
            ComponentUpgrade.Apply(changes,()=>Stopped(exe),()=>IsInstalled(exe));
            if(Hash(output)==record.Files[Patched])File.Delete(output);
            return;
        }
        PortableDataStorage.WriteJson(Record(exe),record);
        try {for(int i=0;i<Owned.Length;i++){string dest=InGame(exe,Owned[i]);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.Copy(inputs[i],dest,false);}}
        catch{try{Restore(exe);}catch{}throw;}
        // Discard only this build's generated resource after the verified game copy is in place.
        if(Hash(output)==record.Files[Patched])File.Delete(output);
    }
    internal static void Restore(string exe)
    {
        if(!HasRecord(exe)&&!MovedRecord(exe,true))return;Stopped(exe);var r=ReadLedger(exe);
        foreach(string p in Owned){string f=InGame(exe,p);if(File.Exists(f)&&Hash(f)!=r.Files[p])throw new IOException("翻译组件被其他程序改变，已保留文件。");}
        foreach(string p in Owned){string f=InGame(exe,p);if(File.Exists(f))File.Delete(f);}
        File.Move(Record(exe),Path.Combine(Storage(exe),"restored-"+Guid.NewGuid().ToString("N")+".json"));
    }
    internal static RpgTextCatalogResult ReadCatalog(string exe, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string file = InGame(exe, ".fusion-gamemaker/catalog.json");
        string resource = InGame(exe, "data.win");
        using var doc = OpenCatalog(file);
        if (doc.RootElement.TryGetProperty("schema", out _))
            return ReadDisplayCatalog(doc.RootElement, resource, Hash(resource), token);

        var texts = doc.RootElement.GetProperty("texts").EnumerateArray()
            .Select(x => x.GetString() ?? "").Where(RpgTextCatalog.IsText)
            .Take(100000).Distinct(StringComparer.Ordinal).ToArray();
        return new(texts, 1, [])
        {
            ReadCompleted = false,
            ScriptSourceLanguage = SingleLanguageScriptCatalog.Infer(texts),
            Report = new(false, [new(CatalogIssueKind.Incomplete, "GameMaker", "已读取脚本文字常量；动态拼接和自定义绘制仍需运行时补译。")])
        };
    }

    internal static RpgTextCatalogResult ReadOfflineCatalog(string exe, CancellationToken token, ApiSettings? settings=null)
    {
        token.ThrowIfCancellationRequested();
        if(GameMakerEventText.Detect(exe))
            return ScenarioCatalog.Read(GameDetector.Detect(exe),token,default,"");
        var capability = OfflineTranslationCapabilities.InspectGameMaker(exe);
        capability.RequireReadable();
        string resource = capability.ResourcePath;
        var scan = CatalogScan182.Current;
        scan?.Report(resource, "追踪 data.win 中进入文字绘制调用的来源", true);
        // Keep the original resource readable by the helper and deny concurrent
        // writes/replacement until the data and its provenance have been read.
        using var original = File.OpenRead(resource);
        string hash = CatalogHash(original, token);
        if(capability.Format==GameMakerLocaleJson.Format)
        {
            var external=GameMakerLanguageTables.WithTables(new RpgTextCatalogResult([],1,[]){ReadCompleted=false},
                resource,hash,original,settings??new ApiSettings(),token);
            return external with{ReadCompleted=false,
                Report=new(false,[..external.Report?.Issues??[],new(CatalogIssueKind.Incomplete,"GameMaker",CatalogBoundary)])};
        }
        string stage = Path.Combine(Storage(exe), "read-" + Guid.NewGuid().ToString("N"));
        string catalog = Path.Combine(stage, "catalog.json");
        Directory.CreateDirectory(stage);
        try
        {
            var start = ToolStart(resource);
            start.Environment["FUSION_GM_BUILD"] = stage;
            start.Environment["FUSION_GM_CATALOG_ONLY"] = "1";
            using var process = Process.Start(start) ?? throw new IOException("无法启动 GameMaker 离线读取组件。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            string[] logs;
            try
            {
                process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
                logs = Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(5000);
                    }
                }
                catch (InvalidOperationException) when (process.HasExited) { }
                token.ThrowIfCancellationRequested();
                throw new IOException("GameMaker 离线读取超时。");
            }
            if (process.ExitCode != 0 || !File.Exists(catalog))
            {
                string log = string.Concat(logs).Trim();
                throw new IOException("无法解析 GameMaker 主资源：" + resource + "\n" +
                    SafeDiagnosticOutput.Summary(log.Length > 1000 ? log[^1000..] : log));
            }
            using var doc = OpenCatalog(catalog);
            var result = ReadDisplayCatalog(doc.RootElement, resource, hash, token);
            result=GameMakerLanguageTables.WithTables(result,resource,hash,original,settings??new ApiSettings(),token);
            if (scan is not null)
            {
                scan.Completed++;
                scan.Report(resource, "已读取有绘制来源的原文", true);
            }
            return result;
        }
        finally
        {
            File.Delete(catalog);
            Directory.Delete(stage);
        }
    }

    internal static void RequireCurrentCatalog(string exe, ExperimentalRpgCatalog.Result catalog, CancellationToken token)
    {
        if (catalog.Engine != "GameMaker" || catalog.SourceCatalog?.Origins is not {} origins)return;
        GameMakerLanguageTables.Validate(exe,origins,token);
        var expected=origins.FirstOrDefault(o=>o.Kind=="gamemaker-display")?.ContentHash
            ??origins.FirstOrDefault(o=>o.Kind is GameMakerLanguageTables.Kind or GameMakerLocaleJson.Kind or GameMakerDialogueBundle.Kind)?.SchemaHash;
        if(expected==null)return;
        using var resource = File.OpenRead(InGame(exe, "data.win"));
        if (!string.Equals(CatalogHash(resource, token), expected, StringComparison.Ordinal))
            throw new IOException("GameMaker 主资源已更新，请重新读取原文。");
    }

    private static string CatalogHash(Stream resource, CancellationToken token) =>
        Convert.ToHexString(SHA256.HashDataAsync(resource, token).AsTask().GetAwaiter().GetResult());

    private static JsonDocument OpenCatalog(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 32 * 1024 * 1024) throw new IOException("GameMaker 文本目录过大。");
        return JsonDocument.Parse(input);
    }

    private static RpgTextCatalogResult ReadDisplayCatalog(JsonElement root, string resource, string hash, CancellationToken token)
    {
        if (!root.TryGetProperty("schema", out var schema) || schema.GetString() != "fusion-gamemaker-display/1")
            throw new IOException("不支持的 GameMaker 显示来源目录版本。");
        var entries = root.GetProperty("entries");
        if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 100000)
            throw new IOException("GameMaker 显示来源目录超出范围。");

        var selected = new HashSet<string>(StringComparer.Ordinal);
        var origins = new CatalogOrigins();
        foreach (var entry in entries.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            string text = entry.GetProperty("text").GetString() ?? "";
            string code = entry.GetProperty("code").GetString() ?? "";
            string sink = entry.GetProperty("sink").GetString() ?? "";
            string rule = entry.GetProperty("rule").GetString() ?? "";
            if (!RpgTextCatalog.IsText(text) || text.Contains('\0') || code.Length is <1 or >512 || sink.Length is <1 or >512 ||
                rule is not ("display-flow/constant" or "display-flow/typewriter-source" or "display-flow/struct-member"))
                throw new IOException("GameMaker 显示来源记录无效。");
            selected.Add(text);
            origins.Add(new(text, resource, code, hash, "gamemaker-display", "gml-string", Context: rule + " → " + sink));
        }

        var issues = new List<CatalogReadIssue> { new(CatalogIssueKind.Incomplete, resource, CatalogBoundary) };
        if (root.TryGetProperty("engineVersion", out var version) &&
            root.TryGetProperty("unresolvedSinks", out var sinks) && root.TryGetProperty("excludedLocaleEntries", out var locale))
            issues.Add(new(CatalogIssueKind.Incomplete, resource,
                $"GameMaker {version.GetString()}；{sinks.GetInt32():N0} 个文字参数未能追到原文，跳过 {locale.GetInt32():N0} 个涉及语言选择的脚本入口。"));
        if (root.TryGetProperty("limited", out var limited) && limited.GetBoolean())
            issues.Add(new(CatalogIssueKind.Limited, resource, "显示来源分析达到本次上限，保留已确认条目。"));
        if (root.TryGetProperty("failures", out var failures) && failures.GetArrayLength() > 0)
            issues.Add(new(CatalogIssueKind.Failed, resource, $"{failures.GetArrayLength()} 个脚本未能分析，未把其中的原始字面量加入目录。"));
        return new(selected.ToArray(), 1, [])
        {
            ReadCompleted = false,
            UnlocalizedSourceTexts = selected,
            Origins = origins.Items,
            OriginsTruncated = origins.Truncated,
            Report = new(false, issues.ToArray())
        };
    }
}

internal sealed class GameMakerTranslationConnection : IResumableTranslationMailbox
{
    // The runner reads these local JSON files as UTF-8 buffers. Some older
    // json_parse implementations reject escaped Chinese even while ASCII
    // polls work. Keep Unicode literal, with JSON quotes and controls escaped.
    private static readonly JsonSerializerOptions FileJson=new()
    {
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal static string EncodeCommand(JsonObject command)=>command.ToJsonString(FileJson);
    public TranslationMailbox Mailbox { get; }
    public void Remember(GameInfo game)
    {
        if(Connected&&peer!=null)Mailbox.Arm(game,peer,folder,secret,id);
    }

    private readonly string exe,folder,io,sessionId=Guid.NewGuid().ToString("N"),secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly SemaphoreSlim gate=new(1,1);private readonly CancellationTokenSource lifetime=new();
    private Process? peer;private int id;private bool ready,disposed;
    internal GameMakerTranslationConnection(string exe):this(exe,null){}
    internal GameMakerTranslationConnection(string exe,TranslationMailbox? resume){
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            mayHaveRunner=true;
            secret=resume.ResumeRecord.Secret;
            id=resume.FirstId;
        }

        if(resume!=null)sessionId=Path.GetFileName(resume.ResumeRecord.Directory);
        this.exe=Path.GetFullPath(exe);folder=GameMakerGameAdapter.InGame(exe,".fusion-gamemaker/sessions/"+sessionId);Directory.CreateDirectory(folder);
        var env=new ProcessStartInfo(exe);GameTestCopyEnvironment.Apply(env);
        string local=env.Environment["LOCALAPPDATA"]??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        io=Path.Combine(local,GameMakerGameAdapter.SaveName(exe),"fusion-translation",sessionId);
        for(string? p=io;p is not null;p=Path.GetDirectoryName(p))
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("游戏通信目录包含链接，未启动。");
        Directory.CreateDirectory(io);
    }
    // GML serializes whole numbers as 130.0; expose the integral protocol fields
    // in the same form as the other engine transports, without rounding fractions.
    // Older runners serialize true/false as 1.0/0.0. Only coerce flags
    // from the protocol envelope. Epochs, counters and user entries stay numeric.
    internal static JsonElement NormalizeNumbers(JsonElement value)
    {
        static bool IsFlag(int scope,string key)=>scope==0?key=="ok":scope==1&&key is
            "enabled" or "stale" or "fieldFormats" or "numericFieldsOnly" or "accepted" or
            "independent" or "writebackPending" or "restorePending" or "restartRequired" or "customFont";
        static JsonNode? ConvertNode(JsonElement v,int scope=-1,bool flag=false)=>v.ValueKind switch
        {
            JsonValueKind.Object=>new JsonObject(v.EnumerateObject().Select(p=>new KeyValuePair<string,JsonNode?>(p.Name,
                ConvertNode(p.Value,scope==0&&p.Name=="result"?1:-1,IsFlag(scope,p.Name))))),
            JsonValueKind.Array=>new JsonArray(v.EnumerateArray().Select(e=>ConvertNode(e)).ToArray()),
            JsonValueKind.Number when flag&&v.TryGetDecimal(out var bit)&&bit is 0m or 1m=>JsonValue.Create(bit==1m),
            JsonValueKind.Number when v.TryGetDecimal(out var n)&&n==decimal.Truncate(n)&&n>=long.MinValue&&n<=long.MaxValue=>JsonValue.Create((long)n),
            _=>JsonNode.Parse(v.GetRawText())
        };
        return JsonSerializer.SerializeToElement(ConvertNode(value,0));
    }
    internal bool SteamLaunch {get;set;}
    private bool ownsTicket,mayHaveRunner,ownsStartupFont;
    private void RemoveStartup()
    {
        try
        {
            AppDataPaths.RejectReparsePoints(folder);
            if(ownsTicket){File.Delete(Path.Combine(folder,"steam.json"));ownsTicket=false;}
            File.Delete(Path.Combine(folder,"startup.json"));
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){}
    }
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var start=StartInfo(translationAtStartup);
        if(!translationAtStartup||!SteamLaunch)
        {
            var process=Process.Start(start)??throw new IOException("未能启动游戏。");
            mayHaveRunner=true;
            return process;
        }
        string app=NativeGameSessionFiles.SteamAppIdFor(exe)??throw new IOException("无法通过 Steam 启动游戏。请确认 Steam 已安装并登录，然后重试。");
        if(!GameMakerGameAdapter.CurrentBridge(exe))throw new IOException("翻译资源不完整或游戏已更新，请重新应用翻译。");
        try
        {
            AppDataPaths.RejectReparsePoints(folder);
            using(var ticket=new FileStream(Path.Combine(folder,"steam.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                ownsTicket=true;
                JsonSerializer.Serialize(ticket,new{session=sessionId,secret,independent=start.Environment.TryGetValue("FUSION_GAME_FONT_INDEPENDENT",out var mode)&&mode=="1"});
            }
            return await UnitySteamLaunch175.LaunchAsync(exe,app,cancellation,
                _=>{mayHaveRunner=true;SteamTranslationLaunch.LaunchGameMaker(app,exe,sessionId);}).ConfigureAwait(false);
        }
        catch{RemoveStartup();throw;}
    }
    public bool Connected=>ready&&!disposed&&peer is not null&&!peer.HasExited;
    internal ApiSettings? NumericSettings {get;set;}
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries){
        var overflow=new List<string>();
        var accepted=new Dictionary<string,string>(StringComparer.Ordinal);long bytes=1024;
        foreach(var p in entries){if(p.Key.Length is <1 or >6000||p.Value.Length is <1 or >12000||p.Key.Contains('\0')||p.Value.Contains('\0'))continue;long cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p))+64;if(bytes+cost>30L*1024*1024||accepted.Count>=100000){overflow.Add(p.Key);continue;}accepted[p.Key]=p.Value;bytes+=cost;}
        File.WriteAllText(Path.Combine(folder,"startup.json"),JsonSerializer.Serialize(new{secret,entries=accepted,numericRows=NumericBridgeRules.Startup(exe,NumericSettings,accepted)},FileJson),new UTF8Encoding(false));
        EmbeddedStartupTail.For(this).Set(accepted.Count,overflow);
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true){
        if(!GameMakerGameAdapter.IsInstalled(exe))throw new IOException("翻译资源不完整或游戏已更新，请重新应用翻译。");
        var info=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
        GameLaunchEnvironment.ClearSession(info);
        info.ArgumentList.Add("-game");info.ArgumentList.Add(GameMakerGameAdapter.InGame(exe,GameMakerGameAdapter.Patched));
        GameTestCopyEnvironment.Apply(info);
        info.Environment["FUSION_GAMEMAKER_SESSION"]=folder.Replace('\\','/');info.Environment["FUSION_GAMEMAKER_SESSION_ID"]=sessionId;info.Environment["FUSION_GAMEMAKER_SECRET"]=secret;info.Environment["FUSION_GAMEMAKER_TRANSLATION"]=translationAtStartup?"1":"0";
        GameFontSettings.ApplyGameMakerLaunch(info,exe,translationAtStartup,independent:true);
        if(info.Environment.TryGetValue(GameFontSettings.PathVariable,out var customPath)&&!string.IsNullOrEmpty(customPath))
        {
            try
            {
                var font=GameMakerFontPolicy.Stage(exe,io,new JsonObject{["mode"]="custom",["path"]=customPath,["independent"]=true});
                font["secret"]=secret;
                File.WriteAllText(Path.Combine(io,"font-startup.json"),EncodeCommand(font),new UTF8Encoding(false));
                ownsStartupFont=true;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
            {
                // A stale font choice must not block ordinary game startup.
                // The authenticated connection retries and reports the choice.
                info.Environment.Remove(GameFontSettings.PathVariable);
                info.Environment.Remove(GameFontSettings.FamilyVariable);
            }
        }
        return info;
    }
    public void Launched(int pid){mayHaveRunner=true;peer=Process.GetProcessById(pid);}
    public async Task AcceptAsync(CancellationToken cancellation=default){
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);ct.CancelAfter(60000);
        while(true){ct.Token.ThrowIfCancellationRequested();if(peer?.HasExited!=false)throw new IOException("游戏已退出。");
            if(await GodotFileTransport.ReadJsonAsync(Path.Combine(io,"hello.json"),ct.Token) is {} raw){var h=NormalizeNumbers(raw);if(h.GetProperty("secret").GetString()!=secret||h.GetProperty("protocol").GetInt32()!=130)throw new IOException("GameMaker 翻译连接验证失败。");peer.Refresh();if(!string.Equals(peer.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))throw new IOException("游戏进程路径不匹配。");RemoveStartup();ready=true;return;}
            await Task.Delay(50,ct.Token);
        }
    }
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default){
        if(request["op"]?.GetValue<string>()=="translationDisable"&&Connected)
            await TranslationFrameCommands.PublishRestoreIntentAsync(io,secret,cancellation);

        using var ct=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);if(!TranslationFrameCommands.WaitForFrame(request))ct.CancelAfter(15000);await gate.WaitAsync(ct.Token);
        bool fontRequest=request["op"]?.GetValue<string>()=="fontPreferences";
        try{if(!Connected)throw new IOException("游戏连接已关闭。");
            if(fontRequest)request=GameMakerFontPolicy.Stage(exe,io,request);
            ct.Token.ThrowIfCancellationRequested();int current=Mailbox.Advance(ref id);request["id"]=current;request["secret"]=secret;string text=EncodeCommand(request);if(Encoding.UTF8.GetByteCount(text)>262144)throw new IOException("翻译请求超过限制。");
            await GodotFileTransport.PublishAsync(Path.Combine(io,"request.json"),text,ct.Token);
            string response=Path.Combine(io,"response-"+current+".json");
            while(true){ct.Token.ThrowIfCancellationRequested();if(!Connected)throw new IOException("游戏连接已关闭。");if(await GodotFileTransport.ReadJsonAsync(response,ct.Token) is {} raw){var r=NormalizeNumbers(raw);if(r.GetProperty("id").GetInt32()==current){if(r.GetProperty("secret").GetString()!=secret)throw TranslationRequestReceipt.Transport("gamemaker",request,r,false);try{File.Delete(response);}catch(IOException){}if(!r.GetProperty("ok").GetBoolean()){var refusal=TranslationRequestReceipt.Transport("gamemaker",request,r);throw new GameDataOperationException(r.TryGetProperty("error",out var error)&&error.ValueKind==JsonValueKind.String?error.GetString()!:refusal.Message);}return r.GetProperty("result").Clone();}}await Task.Delay(20,ct.Token);}
        }finally{
            // A paused runner must not apply a timed-out choice much later.
            // The connection gate still owns the only outstanding request.
            if(fontRequest)try{File.Delete(Path.Combine(io,"request.json"));}catch(IOException){}catch(UnauthorizedAccessException){}
            gate.Release();
        }
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        RemoveStartup();
        if(!Mailbox.KeepPeer)try
        {
            AppDataPaths.RejectReparsePoints(io);
            // A preflight or a cancelled launch can create a session without
            // starting a runner. Never leave a stop token for a nonexistent
            // process. A Steam handoff may already be live without a PID.
            if(mayHaveRunner)
            {
                using var marker=new FileStream(Path.Combine(io,"stop"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                marker.Write(Encoding.UTF8.GetBytes(secret));
            }
            else
            {
                if(ownsStartupFont)File.Delete(Path.Combine(io,"font-startup.json"));
                if(Directory.Exists(io)&&!Directory.EnumerateFileSystemEntries(io).Any())Directory.Delete(io);
                AppDataPaths.RejectReparsePoints(folder);
                if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){}
        Mailbox.Dispose();lifetime.Cancel();peer?.Dispose();
    }
}
