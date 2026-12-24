using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed record GodotEngine(int Major,int Minor,int Patch,string PackPath,bool Embedded)
{
    internal string Version=>$"{Major}.{Minor}.{Patch}";
    internal string AdapterId=>"godot"+Major;
}

// The PCK header selects the script dialect; no game names or filenames select support.
internal static class GodotGameAdapter
{
    internal const string Script="fusion_translation.gd";
    private const uint Magic=0x43504447;
    internal static GodotEngine? Detect(string exe)
    {
        foreach(var embedded in new[]{false,true})
        {
            string path=embedded?exe:Path.ChangeExtension(exe,".pck");
            try
            {
                if(!File.Exists(path))continue;
                using var f=File.OpenRead(path);using var r=new BinaryReader(f);
                long offset=0;
                if(embedded)
                {
                    if(f.Length<12)continue;f.Position=f.Length-12;ulong size=r.ReadUInt64();
                    if(r.ReadUInt32()!=Magic||size>(ulong)(f.Length-12))continue;
                    offset=f.Length-12-(long)size;
                }
                if(f.Length-offset<88)continue;f.Position=offset;
                if(r.ReadUInt32()!=Magic)continue;
                uint format=r.ReadUInt32();int major=r.ReadInt32(),minor=r.ReadInt32(),patch=r.ReadInt32();
                if((major==3&&(minor>=5||minor==4&&patch>=4)&&format==1||major==4&&format is 2 or 3 or 4&&f.Length-offset>=100)&&minor is >=0 and <=100&&patch is >=0 and <=100)
                    return new(major,minor,patch,Path.GetFullPath(path),embedded);
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        }
        return null;
    }
    internal static string Storage(string exe)=>Path.Combine(AppDataPaths.Root,"godot-adapters",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant()))));
    private sealed record Ledger(string Exe,string ScriptHash,string ConfigHash,string Version,
        string? OriginalConfig=null,GodotOverrideConfiguration.Entry[]? ConfigEntries=null)
    {
        public bool TransferredAutoload {get;init;}
    }
    private sealed record RestoreReceipt(string RecordHash,string? BeforeHash,string? AfterHash,string Archive);
    private static string? TextHash(string? text)=>text is null?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Record(string exe)=>Path.Combine(Storage(exe),"install.json");
    internal static bool HasRecord(string exe)=>File.Exists(Record(exe));
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static string InGame(string exe,string file)
    {
        string path=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!,file);
        for(string? part=path;part is not null;part=Path.GetDirectoryName(part))
            if((File.Exists(part)||Directory.Exists(part))&&(File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("游戏路径包含链接，未写入组件。");
        return path;
    }
    private static void Stopped(string exe)
    {
        var engine=Detect(exe);
        if(FusionAdapterInstaller.ProcessState(new(exe,"Godot","Godot","","",SupportLevel.Candidate,null,engine?.AdapterId))!=FusionGameProcessState.Stopped)
            throw new IOException("请先退出此游戏，再安装或恢复翻译。");
    }
    internal static bool IsInstalled(string exe)
    {
        try
        {
            var record=ReadLedger(exe);
            return record.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase)
                &&Hash(InGame(exe,Script))==record.ScriptHash
                &&GodotOverrideConfiguration.Owns(ReadConfig(InGame(exe,"override.cfg")),OwnedEntries(exe,record));
        }
        catch{return false;}
    }
    private static Ledger ReadLedger(string exe)
    {
        string path=Record(exe);if(new FileInfo(path).Length>2*GodotOverrideConfiguration.MaxBytes)throw new IOException("组件记录过大。");
        return JsonSerializer.Deserialize<Ledger>(File.ReadAllText(path))??throw new IOException("组件记录无效。");
    }
    private static string ReadConfig(string path)
    {
        if(new FileInfo(path).Length>GodotOverrideConfiguration.MaxBytes)throw new IOException("游戏配置过大，未修改。");
        return GodotOverrideConfiguration.Decode(File.ReadAllBytes(path));
    }
    private static GodotOverrideConfiguration.Entry[] OwnedEntries(string exe,Ledger record)
    {
        string script=InGame(exe,Script);
        bool isolated=File.Exists(InGame(exe,GameTestCopyEnvironment.Marker));
        var expected=GodotOverrideConfiguration.Entries(script,isolated);
        if(record.TransferredAutoload)return GodotOverrideConfiguration.Entries(script,false);
        if(record.ConfigEntries is null)return expected;
        foreach(bool legacy in new[]{false,true})
        {
            var entries=legacy?GodotOverrideConfiguration.Entries(script,isolated,legacyEscaping:true):expected;
            var regenerated=GodotOverrideConfiguration.Install(record.OriginalConfig??"",entries);
            if(regenerated.Entries.SequenceEqual(record.ConfigEntries)&&TextHash(regenerated.Text)==record.ConfigHash)
                return regenerated.Entries;
        }
        throw new IOException("组件配置记录不完整，已保留游戏文件。");
    }
    private static void ReplaceConfig(string path,string expected,string replacement,string backup)
    {
        string pending=path+".fusion-"+Guid.NewGuid().ToString("N")+".pending";
        try
        {
            using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(Encoding.UTF8.GetBytes(replacement));output.Flush(true);}
            if(ReadConfig(path)!=expected)throw new IOException("游戏配置正在改变，未覆盖。");
            File.Replace(pending,path,backup);
        }
        finally{if(File.Exists(pending))File.Delete(pending);}
    }
    internal static void Install(string exe)
    {
        var engine=Detect(exe)??throw new IOException("未识别到可接入的 Godot 3.4.4+ / 4.x 游戏包。");Stopped(exe);
        AdoptTransferred(exe);
        if(HasRecord(exe))Restore(exe);
        string script=InGame(exe,Script),cfg=InGame(exe,"override.cfg");
        if(File.Exists(script))throw new IOException(LibraryComponentInventory.Refusal("游戏已有同名翻译组件。退出游戏后，可在「更多」中选择「删除软件注入（保留译文）」。"));
        string resource=engine.Major==3?"Fusion.GodotTranslationBridge.gd":"Fusion.Godot4TranslationBridge.gd";
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)??throw new IOException("缺少 Godot 翻译组件。");using var reader=new StreamReader(stream);
        string payload=reader.ReadToEnd();
        string? original=File.Exists(cfg)?ReadConfig(cfg):null;
        string marker=InGame(exe,GameTestCopyEnvironment.Marker);
        if(File.Exists(marker))
        {
            if(new FileInfo(marker).Length>128||File.ReadAllText(marker).Trim()!="FusionTranslationTestCopy/1")throw new IOException("测试副本标记无效。");
        }
        var merged=GodotOverrideConfiguration.Install(original??"",GodotOverrideConfiguration.Entries(script,File.Exists(marker)));
        string config=merged.Text;
        var record=new Ledger(Path.GetFullPath(exe),Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))),Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config))),engine.Version,original,merged.Entries);
        // Write ownership before files, so an interrupted partial install can be restored.
        PortableDataStorage.WriteJson(Record(exe),record);
        try
        {
            using(var output=new FileStream(script,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(Encoding.UTF8.GetBytes(payload));output.Flush(true);}
            if(original is not null)ReplaceConfig(cfg,original,config,Path.Combine(Storage(exe),"override-"+Guid.NewGuid().ToString("N")+".before"));
            else using(var output=new FileStream(cfg,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(Encoding.UTF8.GetBytes(config));output.Flush(true);}
        }
        catch{try{Restore(exe);}catch{}throw;}
    }
    internal const string UnverifiedComponent="无法确认同名文件属于 Fusion，已保留文件和译文。";
    private static Ledger? TransferredRecord(string exe)
    {
        string script=InGame(exe,Script),config=InGame(exe,"override.cfg");
        if(!File.Exists(script)&&!File.Exists(config))return null;
        if(!File.Exists(script))
        {
            // An autoload pointing to a missing script is still a conflict.
            if(!ReadConfig(config).Contains("FusionTranslation",StringComparison.Ordinal))return null;
            throw new IOException(LibraryComponentInventory.Refusal(UnverifiedComponent));
        }
        if(!File.Exists(config)||new FileInfo(script).Length>2*1024*1024)throw new IOException(LibraryComponentInventory.Refusal(UnverifiedComponent));
        byte[] bytes=File.ReadAllBytes(script);
        string current=ReadConfig(config);
        var entries=GodotOverrideConfiguration.Entries(script,false);
        if(!GodotOverrideConfiguration.Owns(current,entries))
        {
            // Parse the old path as a value only. Never access the old filesystem.
            var matches=System.Text.RegularExpressions.Regex.Matches(current,
                @"(?m)^[ \t]*FusionTranslation[ \t]*=[ \t]*(""\*[^""\r\n]+"")");
            if(matches.Count!=1)throw new IOException(LibraryComponentInventory.Refusal(UnverifiedComponent));
            var literal=matches[0].Groups[1].Value;
            var value=JsonSerializer.Deserialize<string>(literal);
            if(value==null||!value.StartsWith('*')||!Path.IsPathFullyQualified(value[1..])||
                !string.Equals(Path.GetFileName(value[1..]),Script,StringComparison.OrdinalIgnoreCase))
                throw new IOException(LibraryComponentInventory.Refusal(UnverifiedComponent));
            entries=[entries[0] with{Value=literal}];
        }
        if((ArchivedTranslationComponents.Release(Script,Convert.ToHexString(SHA256.HashData(bytes)))==null && !PrivateComponentEvidence.Matches(Script,bytes)) ||
            !GodotOverrideConfiguration.Owns(current,entries))throw new IOException(LibraryComponentInventory.Refusal(UnverifiedComponent));
        string remainder=GodotOverrideConfiguration.Restore(current,entries);
        // A transferred installation has no local record of pre-existing settings.
        // Claim just the autoload, never the optional test-copy settings.
        return new Ledger(Path.GetFullPath(exe),Convert.ToHexString(SHA256.HashData(bytes)),
            TextHash(current)!,Detect(exe)?.Version??throw new IOException(LibraryComponentInventory.Refusal(UnverifiedComponent)),
            remainder.Trim().TrimStart('\uFEFF') is "[autoload]" or ""?null:remainder){TransferredAutoload=true};
    }
    internal static bool HasTransferred(string exe)
    {
        try{return !HasRecord(exe)&&TransferredRecord(exe) is not null;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    private static void AdoptTransferred(string exe)
    {
        if(HasRecord(exe)||TransferredRecord(exe) is not {} record)return;
        AppDataPaths.RejectReparsePoints(Record(exe));
        var retained=Path.Combine(Storage(exe),"transferred-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(retained);
        LibraryComponentChanges.VerifiedCopy(InGame(exe,Script),Path.Combine(retained,Script),record.ScriptHash);
        string config=InGame(exe,"override.cfg");
        LibraryComponentChanges.VerifiedCopy(config,Path.Combine(retained,"override.cfg"),LibraryComponentInventory.Hash(config));
        if(TransferredRecord(exe)!=record)throw new IOException(UiLanguage.Text("组件在更新时已被改变。"));
        PortableDataStorage.WriteJson(Record(exe),record);
    }
    internal static void RemoveFromMenu(string exe)
    {
        Stopped(exe);
        AdoptTransferred(exe);
        Restore(exe);
    }
    internal static void Restore(string exe)
    {
        if(!HasRecord(exe))return;Stopped(exe);
        var record=ReadLedger(exe);
        if(!record.Exe.Equals(Path.GetFullPath(exe),StringComparison.OrdinalIgnoreCase))throw new IOException("组件记录不属于所选游戏。");
        string script=InGame(exe,Script),cfg=InGame(exe,"override.cfg");
        if(File.Exists(script)&&Hash(script)!=record.ScriptHash)throw new IOException("组件被其他程序改变，未覆盖。");
        string? current=File.Exists(cfg)?ReadConfig(cfg):null,replacement=null;
        bool untouched=current==record.OriginalConfig;
        string receiptPath=Path.Combine(Storage(exe),"restore-pending.json");RestoreReceipt? receipt=null;
        if(File.Exists(receiptPath))
        {
            if(new FileInfo(receiptPath).Length>16384)throw new IOException("恢复记录无效。");
            receipt=JsonSerializer.Deserialize<RestoreReceipt>(File.ReadAllText(receiptPath))??throw new IOException("恢复记录无效。");
            if(receipt.RecordHash!=Hash(Record(exe))||!Guid.TryParseExact(receipt.Archive,"N",out _))throw new IOException("恢复记录不匹配，未修改。");
            if(TextHash(current)!=receipt.BeforeHash&&TextHash(current)!=receipt.AfterHash)throw new IOException("恢复期间游戏配置被改变，已保留。");
        }
        bool resumed=receipt is not null&&TextHash(current)==receipt.AfterHash;
        if(current is not null&&!untouched&&!resumed)
        {
            if(Hash(cfg)==record.ConfigHash)replacement=record.OriginalConfig;
            else replacement=GodotOverrideConfiguration.Restore(current,OwnedEntries(exe,record));
        }
        receipt??=new RestoreReceipt(Hash(Record(exe)),TextHash(current),TextHash(untouched?current:replacement),Guid.NewGuid().ToString("N"));
        string archive=AppDataPaths.ValidateExplicitRoot(Path.Combine(Storage(exe),"restored-"+receipt.Archive));Directory.CreateDirectory(archive);
        PortableDataStorage.WriteJson(receiptPath,receipt);
        if(current is not null&&!untouched&&!resumed)
        {
            if(replacement is null)File.Move(cfg,Path.Combine(archive,"override.cfg"));
            else ReplaceConfig(cfg,current,replacement,Path.Combine(archive,"override.cfg"));
        }
        if(File.Exists(script))File.Move(script,Path.Combine(archive,Script));
        File.Move(Record(exe),Path.Combine(archive,"install.json"));
        File.Delete(receiptPath);
    }
}

internal sealed class GodotTranslationConnection : IResumableTranslationMailbox
{
    public TranslationMailbox Mailbox { get; }
    public void Remember(GameInfo game)
    {
        if(Connected&&peer!=null)Mailbox.Arm(game,peer,folder,secret,id);
    }

    private readonly string exe,folder,secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly SemaphoreSlim gate=new(1,1);private readonly CancellationTokenSource lifetime=new();
    private Process? peer;private int id;private bool disposed;
    internal GodotTranslationConnection(string exe):this(exe,null){}
    internal GodotTranslationConnection(string exe,TranslationMailbox? resume)
    {
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            secret=resume.ResumeRecord.Secret;
            id=resume.FirstId;
        }
        this.exe=Path.GetFullPath(exe);folder=resume?.ResumeRecord.Directory??Path.Combine(GodotGameAdapter.Storage(exe),"sessions",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);}
    public bool Connected=>!disposed&&peer is not null&&!peer.HasExited;
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        // The bridge reads at most 32 MiB. Budget escaped JSON rather than UTF-16
        // lengths, including a conservative allowance for the storage writer's indentation.
        var overflow=new List<string>();
        var accepted=new Dictionary<string,string>(StringComparer.Ordinal);long bytes=1024;
        foreach(var pair in entries)
        {
            if(pair.Key.Length is <1 or >6000||pair.Value is null||pair.Value.Length>12000)continue;
            long cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(pair.Key))+Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(pair.Value))+256;
            if(accepted.Count>=100000||bytes+cost>31L*1024*1024){overflow.Add(pair.Key);continue;}
            accepted[pair.Key]=pair.Value;bytes+=cost;
        }
        PortableDataStorage.WriteJson(Path.Combine(folder,"startup.json"),new{secret,entries=accepted});
        EmbeddedStartupTail.For(this).Set(accepted.Count,overflow);
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        var info=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
        GameLaunchEnvironment.ClearSession(info);
        GameFontSettings.ApplyLaunch(info,exe,translationAtStartup,independent:true);
        info.Environment["FUSION_GODOT_SESSION"]=folder;info.Environment["FUSION_GODOT_SECRET"]=secret;
        info.Environment["FUSION_GODOT_TRANSLATION"]=translationAtStartup?"1":"0";
        GameTestCopyEnvironment.Apply(info);return info;
    }
    internal bool SteamLaunch {get;set;}
    private GodotSteamSession? steamSession;
    private int steamPid;
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var start=StartInfo(translationAtStartup);
        if(!translationAtStartup||!SteamLaunch)return Process.Start(start)??throw new IOException("未能启动游戏。");
        string app=SteamTranslationLaunch.RequireId(exe);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        steamSession=new(app,exe,start,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        try
        {
            var process=await UnitySteamLaunch175.LaunchAsync(exe,app,linked.Token).ConfigureAwait(false);
            steamPid=process.Id;
            return process;
        }
        catch{steamSession.Dispose();throw;}
    }
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        try{await AcceptCoreAsync(cancellation).ConfigureAwait(false);}
        finally{steamSession?.Dispose();}
    }
    private async Task AcceptCoreAsync(CancellationToken cancellation)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);timeout.CancelAfter(60000);
        while(true)
        {
            timeout.Token.ThrowIfCancellationRequested();var hello=await ReadAsync("hello.json",timeout.Token);
            if(hello is {} h)
            {
                if(h.GetProperty("secret").GetString()!=secret||h.GetProperty("protocol").GetInt32()!=73)throw new IOException("游戏连接验证失败或翻译组件版本不一致。");
                var process=Process.GetProcessById(h.GetProperty("pid").GetInt32());
                if(!string.Equals(process.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase)){process.Dispose();throw new IOException("连接来自另一程序。");}
                if((steamPid!=0&&process.Id!=steamPid)||(Mailbox.Armed&&process.Id!=Mailbox.ResumeRecord.Pid)){process.Dispose();throw new IOException("游戏进程不匹配。");}
                peer=process;return;
            }
            await Task.Delay(50,timeout.Token);
        }
    }
    private Task<JsonElement?> ReadAsync(string name,CancellationToken cancellation)=>GodotFileTransport.ReadJsonAsync(Path.Combine(folder,name),cancellation);
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        if(!TranslationFrameCommands.WaitForFrame(request))timeout.CancelAfter(15000);
        if(request["op"]?.GetValue<string>()=="translationDisable"&&Connected)
        {
            await TranslationFrameCommands.PublishRestoreIntentAsync(folder,secret,timeout.Token);
        }
        await gate.WaitAsync(timeout.Token);
        try
        {
            if(!Connected)throw new IOException("游戏连接已关闭。");int current=Mailbox.Advance(ref id);request["id"]=current;request["secret"]=secret;
            string text=request.ToJsonString();if(Encoding.UTF8.GetByteCount(text)>262144)throw new IOException("翻译请求超过限制。");
            await GodotFileTransport.PublishAsync(Path.Combine(folder,"request.json"),text,timeout.Token);
            while(true)
            {
                timeout.Token.ThrowIfCancellationRequested();if(!Connected)throw new IOException("游戏连接已关闭。");
                if(await ReadAsync("response.json",timeout.Token) is {} response&&response.GetProperty("id").GetInt32()==current)
                {if(!response.GetProperty("ok").GetBoolean())throw TranslationRequestReceipt.Transport("godot",request,response);return response.GetProperty("result").Clone();}
                await Task.Delay(20,timeout.Token);
            }
        }
        finally{gate.Release();}
    }
    public void Dispose(){if(disposed)return;disposed=true;steamSession?.Dispose();if(!Mailbox.KeepPeer)try{File.WriteAllText(Path.Combine(folder,"stop"),secret);}catch{}Mailbox.Dispose();lifetime.Cancel();peer?.Dispose();}
}

// Windows readers may allow writes but still deny rename/delete. File IPC must
// tolerate that short overlap without re-executing a game command or blocking UI.
internal static class GodotFileTransport
{
    private static readonly TimeSpan RetryBudget=TimeSpan.FromSeconds(2);
    internal static async Task PublishAsync(string path,string text,CancellationToken cancellation,TimeSpan? retryBudget=null)
    {
        // A unique temporary name also keeps a cancelled publication from being
        // mistaken for a later request. Only the final path is read by the game.
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        var clock=Stopwatch.StartNew();var budget=retryBudget??RetryBudget;
        try
        {
            await RetryAsync("写入请求",path,async()=>
            {
                await File.WriteAllTextAsync(temporary,text,new UTF8Encoding(false),cancellation);
                return true;
            },clock,budget,cancellation);
            await RetryAsync("发布请求",path,()=>
            {
                File.Move(temporary,path,true);
                return Task.FromResult(true);
            },clock,budget,cancellation);
        }
        finally
        {
            try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    internal static Task<JsonElement?> ReadJsonAsync(string path,CancellationToken cancellation,TimeSpan? retryBudget=null)=>
        RetryAsync<JsonElement?>("读取回包",path,async()=>
        {
            try
            {
                // Length belongs to this open snapshot. Do not query metadata
                // first: the producer may be publishing its next snapshot.
                using var input=OpenReadSnapshot(path);
                if(input.Length>8*1024*1024)throw new InvalidDataException("游戏回包超过 8 MiB 限制。");
                using var document=await JsonDocument.ParseAsync(input,cancellationToken:cancellation);
                return document.RootElement.Clone();
            }
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
        },Stopwatch.StartNew(),retryBudget??RetryBudget,cancellation);

    internal static FileStream OpenReadSnapshot(string path)=>new(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4096,FileOptions.Asynchronous|FileOptions.SequentialScan);

    private static bool Transient(Exception error)=>error is JsonException||
        error is UnauthorizedAccessException||error is IOException&&(error.HResult&0xffff) is 5 or 32 or 33;

    private static async Task<T> RetryAsync<T>(string stage,string path,Func<Task<T>> action,Stopwatch clock,TimeSpan budget,CancellationToken cancellation)
    {
        int attempt=0;
        while(true)
        {
            cancellation.ThrowIfCancellationRequested();
            try{return await action();}
            catch(OperationCanceledException){throw;}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException)
            {
                if(!Transient(error)||clock.Elapsed>=budget)
                    throw new IOException($"Godot {stage}失败（{Path.GetFileName(path)}，HResult 0x{error.HResult:X8}，{error.GetType().Name}）。",error);
                var remaining=budget-clock.Elapsed;
                int delay=(int)Math.Min(Math.Min(100,10*(1<<Math.Min(attempt++,4))),Math.Max(1,remaining.TotalMilliseconds));
                await Task.Delay(delay,cancellation);
            }
        }
    }
}
