using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

internal sealed class UnrealCulturePendingException : IOException
{
    internal UnrealCulturePendingException() : base("游戏正在切换语言；待原语言恢复后自动继续翻译，已有译文保留。") {}
}


internal sealed class UnrealTranslationConnection : IResumableTranslationMailbox
{
    public TranslationMailbox Mailbox { get; }
    public void Remember(GameInfo game)
    {
        if(Connected&&peer!=null)Mailbox.Arm(game,peer,folder,secret,id);
    }

    internal string SessionFolder => folder;
    private readonly string runtime,folder,secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly UnrealEngine engine;
    private readonly string executable;
    private readonly bool deferredCatalog;
    private bool engineSpeed;
    private Task? catalogPublication;
    private void BeginCatalogPublication()
    {
        lock(stateGate)catalogPublication??=Task.Run(()=>{
            var token=lifetime.Token;
            string catalog=UnrealGameAdapter.PrepareCatalog(executable,engine,token);
            token.ThrowIfCancellationRequested();
            string dest=Path.Combine(folder,"catalog.json");
            File.Copy(catalog,dest+".tmp",true);
            token.ThrowIfCancellationRequested();
            File.Move(dest+".tmp",dest,true);
        },lifetime.Token);
    }
    private string rememberedResourceLocale="";
    private UnrealLegacyFontPack? startupFont;
    private Task? fontCleanup;
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly CancellationTokenSource lifetime=new();
    private readonly object stateGate=new();
    private Process? peer;private int id;private bool accepted,disposed,retainStartup;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder path,ref uint size);
    internal UnrealTranslationConnection(string exe,bool deferCatalog=false):this(exe,deferCatalog,null){}
    internal UnrealTranslationConnection(string exe,bool deferCatalog,TranslationMailbox? resume)
    {
        Mailbox=resume??new TranslationMailbox();
        if(resume!=null)
        {
            secret=resume.ResumeRecord.Secret;
            id=resume.FirstId;
        }

        executable=exe;deferredCatalog=deferCatalog;
        engine=UnrealGameAdapter.Detect(exe)??throw new IOException("无法确认虚幻入口。");runtime=engine.Runtime;
        folder=resume?.ResumeRecord.Directory??Path.Combine(UnrealGameAdapter.Storage(exe),"sessions",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        if(!deferCatalog&&resume==null)File.Copy(Path.Combine(UnrealGameAdapter.Storage(exe),"catalog.json"),Path.Combine(folder,"catalog.json"));
    }
    internal static bool ValidPair(string source,string text)=>!string.IsNullOrWhiteSpace(source)&&!string.IsNullOrWhiteSpace(text)&&source.Length is >=1 and <=6000&&text.Length is >=1 and <=12000
        &&!source.Contains('\0')&&!text.Contains('\0')
        &&EmbeddedTranslationText.Protect(source).Codes.Order(StringComparer.Ordinal).SequenceEqual(EmbeddedTranslationText.Protect(text).Codes.Order(StringComparer.Ordinal));
    internal static HashSet<string> BlueprintSources(string exe,ApiSettings settings)=>
        (TranslationOriginIndex.ReadSaved(exe,settings)?.Entries??[])
        .Where(e=>e.Kind=="unreal-blueprint-candidate").Select(e=>e.Source).ToHashSet(StringComparer.Ordinal);

    internal void PrimeGameStartup(string exe,ApiSettings settings,Dictionary<string,string> entries,Dictionary<string,string> display)
    {
        var previous=PreloadObservations.Read(exe,settings)?.Rows;
        if(previous is {Length:>0})
        {
            var sources=new List<string>();
            int bytes=2;
            foreach(var row in previous.Take(50000))
            {
                if(string.IsNullOrWhiteSpace(row?.Source) || row.Source.Length>6000)continue;
                int cost=JsonSerializer.SerializeToUtf8Bytes(row.Source).Length+1;
                if(bytes+cost>4000000)break;
                sources.Add(row.Source);
                bytes+=cost;
            }
            PortableDataStorage.WriteJson(Path.Combine(folder,"seen-display-v1.json"),sources);
        }
        RouteBlueprintText(exe,settings,entries,display);
        PrimeStartup(entries,display);
    }
    internal static void RouteBlueprintText(string exe,ApiSettings settings,Dictionary<string,string> entries,Dictionary<string,string> display)
    {
        var origins=TranslationOriginIndex.ReadSaved(exe,settings)?.Entries??[];
        // Ordinary locres-only games need neither the full offline document
        // nor a second workspace snapshot on the critical launch path.
        var candidates=origins.Where(e=>e.Kind=="unreal-blueprint-candidate").Select(e=>e.Source).Distinct(StringComparer.Ordinal).ToArray();
        if(candidates.Length==0)return;
        var registered=origins.Where(e=>e.Kind is "unreal-serialized-ftext" or "unreal-native-locres" or "unreal-localized-locres").Select(e=>e.Source).ToHashSet(StringComparer.Ordinal);
        var prepared=CatalogTranslationPreparation.Read(exe,settings);
        var workspace=TranslationWorkspaceStore.For(exe,settings).Snapshot();
        foreach(var source in candidates)
        {
            entries.TryGetValue(source,out var native);
            // Keep the original native cache: the bridge can already prove some
            // candidate identities with a read-only lookup on supported engines.
            // Only additional translations below take the widget-only route.
            var manual=TranslationWorkspaceStore.Manual(workspace,source,EmbeddedTextSyntax.Generic,true);
            var value=manual??native??display.GetValueOrDefault(source)??prepared?.Entries.GetValueOrDefault(source)?.Translation;
            if(value!=null && ValidPair(source,value) && !GameResourcePath.IsFile(source) &&
                (manual!=null||TranslationLanguagePolicy.ShouldTranslate(source,settings)&&
                AutomaticTranslationQuality.Displayable(source,value,settings,workspace.Terms,EmbeddedTextSyntax.Generic)))
            {
                if(native!=null && registered.Contains(source))entries[source]=value;
                else { entries.Remove(source);display[source]=value; }
            }
            else { entries.Remove(source);display.Remove(source); }
        }
    }

    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
        =>PrimeStartup(entries,null);
    internal void PrimeStartup(IReadOnlyDictionary<string,string> entries,IReadOnlyDictionary<string,string>? displayEntries)
    {
        lock(stateGate)ObjectDisposedException.ThrowIf(disposed,this);
        var overflow=new List<string>();
        var result=new Dictionary<string,string>();long bytes=1024;
        foreach(var p in entries)
        {
            if(!ValidPair(p.Key,p.Value))continue;
            long cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p.Key))+Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p.Value))+256;
            if(bytes+cost>31L*1024*1024||result.Count>=100000){overflow.Add(p.Key);continue;}
            bytes+=cost;result[p.Key]=p.Value;
        }
        var display=new Dictionary<string,string>();var deferredDisplay=new List<string>();
        if(displayEntries is not null)foreach(var p in displayEntries)
        {
            if(result.ContainsKey(p.Key)||!ValidPair(p.Key,p.Value))continue;
            long cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p.Key))+Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(p.Value))+256;
            if(bytes+cost>31L*1024*1024||display.Count>=100000){deferredDisplay.Add(p.Key);continue;}
            bytes+=cost;display[p.Key]=p.Value;
        }
        // Separate, untrusted display cache. Only a live, independently checked
        // widget or native binding result may use it; it never registers identities.
        PortableDataStorage.WriteJson(Path.Combine(folder,"startup.json"),new{secret,entries=result,displayEntries=display});
        EmbeddedStartupTail.For(this).Set(result.Count+display.Count,overflow,deferredDisplay);
        lock(stateGate){ObjectDisposedException.ThrowIf(disposed,this);retainStartup=true;}
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        var info=new ProcessStartInfo(runtime){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(runtime)};
        GameLaunchEnvironment.ClearSession(info);
        foreach(string argument in engine.LaunchArguments)info.ArgumentList.Add(argument);
        var relativeSession=Path.GetRelativePath(info.WorkingDirectory!,folder);
        info.Environment["FUSION_UNREAL_SESSION"]=!Path.IsPathRooted(relativeSession)&&relativeSession.All(char.IsAscii)?relativeSession:folder;
        info.Environment["FUSION_UNREAL_SCRIPTS"]=Path.Combine(info.WorkingDirectory!,"ue4ss","Mods","FusionTranslation","Scripts")+Path.DirectorySeparatorChar;
        info.Environment["FUSION_UNREAL_SECRET"]=secret;
        if(translationAtStartup&&deferredCatalog)BeginCatalogPublication();
        info.Environment["FUSION_UNREAL_TRANSLATION"]=translationAtStartup&&(!deferredCatalog||catalogPublication?.IsCompletedSuccessfully==true)?"1":"0";
        // Diagnostic version metadata only: Lua never chooses native offsets or
        // FText storage sizes. The pinned loader retains that responsibility.
        info.Environment["FUSION_UNREAL_ENGINE"]=engine.Version;
        GameTestCopyEnvironment.Apply(info);
        if(UnrealLegacyFontPack.Supports(engine))
        {
            lock(stateGate)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                if(startupFont is not null)throw new InvalidOperationException("已准备虚幻启动字体。");
                startupFont=UnrealLegacyFontPack.Prepare(executable,engine);
            }
        }
        return info;
    }
    internal bool SteamLaunch {get;set;}
    private UnityLaunchBroker175? steamBroker;
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var start=StartInfo(translationAtStartup);
        if(!SteamLaunch||!translationAtStartup)return Process.Start(start)??throw new IOException("未能启动游戏。");
        string id=SteamTranslationLaunch.RequireId(executable);
        if(SteamTranslationLaunch.RequireId(runtime)!=id)throw new IOException(SteamTranslationLaunch.Unavailable);
        // Steam may start a project bootstrapper in a different working directory.
        // The process that actually runs UE4SS must be the verified game runtime.
        start.Environment["FUSION_UNREAL_SESSION"]=folder;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        steamBroker=new(runtime,start,"fusion-ue-steam-"+id,["FUSION_UNREAL_SESSION","FUSION_UNREAL_SECRET","FUSION_UNREAL_ENGINE","FUSION_UNREAL_TRANSLATION"],[]);
        try{return await UnitySteamLaunch175.LaunchAsync(runtime,id,linked.Token).ConfigureAwait(false);}
        catch{steamBroker.Dispose();throw;}
    }
    public void Launched(int pid)
    {
        var launched=Process.GetProcessById(pid);
        try
        {
            var path=new StringBuilder(32768);uint size=(uint)path.Capacity;
            if(!QueryFullProcessImageName(launched.Handle,0,path,ref size)||!string.Equals(Path.GetFullPath(path.ToString()),runtime,StringComparison.OrdinalIgnoreCase))
                throw new IOException("无法验证刚启动的虚幻游戏进程。");
            lock(stateGate)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                if(peer is not null)throw new IOException("虚幻翻译连接已绑定游戏进程。");
                peer=launched;
                if(startupFont is not null)
                {
                    var monitor=Process.GetProcessById(pid);
                    var font=startupFont;startupFont=null;
                    fontCleanup=ReleaseFontOnExit(monitor,font);
                }
            }
        }
        catch{launched.Dispose();throw;}
    }
    private async Task ReleaseFontOnExit(Process game,UnrealLegacyFontPack font)
    {
        using(game)
        {
            try { await game.WaitForExitAsync().ConfigureAwait(false); }
            catch(InvalidOperationException) { }
            finally { font.Finish(engine); }
        }
    }
    private bool PeerRunning()
    {
        // Dispose detaches the Process under this lock before closing its handle.
        lock(stateGate)
        {
            if(disposed||peer is null)return false;
            try{return !peer.HasExited;}catch(InvalidOperationException){return false;}
        }
    }
    public bool Connected{get{lock(stateGate)return accepted&&PeerRunning();}}
    private static bool StringProperty(JsonElement value,string name,out string? text)
    {
        text=null;
        if(value.ValueKind!=JsonValueKind.Object||!value.TryGetProperty(name,out var property)||property.ValueKind!=JsonValueKind.String)return false;
        text=property.GetString();return true;
    }
    private static bool IntegerProperty(JsonElement value,string name,out int number)
    {
        number=0;return value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(name,out var property)
            &&property.ValueKind==JsonValueKind.Number&&property.TryGetInt32(out number);
    }
    private static bool BooleanProperty(JsonElement value,string name,out bool flag)
    {
        flag=false;
        if(value.ValueKind!=JsonValueKind.Object||!value.TryGetProperty(name,out var property)||property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))return false;
        flag=property.GetBoolean();return true;
    }
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);timeout.CancelAfter(60000);
        try
        {
            while(true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if(!PeerRunning())throw new IOException("虚幻游戏已退出，未建立翻译连接。");
                if(await GodotFileTransport.ReadJsonAsync(Path.Combine(folder,"hello.json"),timeout.Token) is {} hello)
                {
                    if(!IntegerProperty(hello,"protocol",out var protocol)||protocol!=76||!StringProperty(hello,"secret",out var receivedSecret)||receivedSecret!=secret)
                        throw new IOException("虚幻翻译连接验证失败。");
                    if(hello.TryGetProperty("error",out _))
                    {
                        if(!StringProperty(hello,"error",out var error))throw new IOException("虚幻翻译连接回包格式无效。");
                        throw new IOException(ComponentDiagnostic.Key(error)??("虚幻运行时接入检查未通过："+SafeDiagnosticOutput.Summary(error)));
                    }
                    steamBroker?.Dispose();
                    lock(stateGate){if(disposed)throw new OperationCanceledException(lifetime.Token);engineSpeed=hello.TryGetProperty("engineSpeed",out var clock)&&clock.ValueKind==JsonValueKind.True;accepted=true;}return;
                }
                await Task.Delay(50,timeout.Token);
            }
        }
        catch(OperationCanceledException)when(!cancellation.IsCancellationRequested&&!lifetime.IsCancellationRequested)
        {throw new IOException("虚幻翻译组件未能在 60 秒内连接；此构建的运行时接入未通过。可退出后选择“普通启动”。");}
    }
    public async Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        bool entered=false,publicationAttempted=false,responseConfirmed=false;
        try
        {
            await gate.WaitAsync(waiting.Token);entered=true;
            cancellation.ThrowIfCancellationRequested();
            if(!Connected)throw new IOException("虚幻翻译连接已关闭。");
            // Session credentials and filtering must never mutate the caller's object.
            var outgoing=request.DeepClone().AsObject();
            if(outgoing["op"] is not JsonValue operation||!operation.TryGetValue<string>(out var op))throw new IOException("虚幻翻译请求格式无效。");
            if(op=="speedEnable"&&!engineSpeed)
                return JsonSerializer.SerializeToElement(new {enabled=false,supported=false,fallbackSafe=true});
            if(deferredCatalog&&op.StartsWith("translation",StringComparison.Ordinal))
            {
                if(op is "translationPrepare" or "translationEnable")BeginCatalogPublication();
                if(catalogPublication is {} publication)
                {
                    outgoing["catalogPhase"]=publication.IsCompletedSuccessfully?"ready":publication.IsCompleted?"unavailable":"reading";
                    if(publication.IsFaulted)_=publication.Exception;
                }
            }
            if(op=="translationPrepare")
            {lock(stateGate)outgoing["retainStartup"]=retainStartup;}
            if(op=="translationApply")
            {
                if(outgoing["entries"] is not JsonArray rows)throw new IOException("虚幻译文列表格式无效。");
                var valid=new JsonArray();foreach(var r in rows)
                {
                    if(r is JsonObject row&&row["source"] is JsonValue sourceValue&&sourceValue.TryGetValue<string>(out var source)
                        &&row["text"] is JsonValue textValue&&textValue.TryGetValue<string>(out var text)&&ValidPair(source,text))valid.Add(row.DeepClone());
                }
                outgoing["entries"]=valid;
            }
            int current=Mailbox.Advance(ref id);outgoing["id"]=current;outgoing["secret"]=secret;string value=outgoing.ToJsonString();
            if(Encoding.UTF8.GetByteCount(value)>262144)throw new IOException("虚幻翻译请求超过限制。");
            cancellation.ThrowIfCancellationRequested();
            // Once publication starts, drain its reply before allowing the next single-file
            // request. Caller cancellation cannot safely retract an observed game command.
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);if(!TranslationFrameCommands.WaitForFrame(request))timeout.CancelAfter(20000);
            publicationAttempted=true;
            await GodotFileTransport.PublishAsync(Path.Combine(folder,"request.json"),value,timeout.Token);
            string responsePath=Path.Combine(folder,$"response-{current}.json");
            while(true)
            {
                timeout.Token.ThrowIfCancellationRequested();if(!Connected)throw new IOException("虚幻游戏已退出。");
                if(await GodotFileTransport.ReadJsonAsync(responsePath,timeout.Token) is {} response)
                {
                    if(!IntegerProperty(response,"id",out var responseId)||responseId!=current||!StringProperty(response,"secret",out var receivedSecret)||receivedSecret!=secret
                        ||!BooleanProperty(response,"ok",out var ok))throw new IOException("虚幻回包验证失败。");
                    JsonElement result=default;string? error=null;
                    if(ok)
                    {
                        if(!response.TryGetProperty("result",out result)||result.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))throw new IOException("虚幻回包结果格式无效。");
                    }
                    else if(!StringProperty(response,"error",out error))throw new IOException("虚幻回包错误格式无效。");
                    responseConfirmed=true;
                    // Cleanup is not a game operation; a brief reader lock must not turn a
                    // validated successful update into an unknown completion or retry.
                    try{File.Delete(responsePath);}catch(IOException){}catch(UnauthorizedAccessException){}
                    if(!ok)
                    {
                        bool restorationPending=StringProperty(response,"errorCode",out var errorCode)&&errorCode=="restore-culture-not-active"
                            &&BooleanProperty(response,"recoverable",out var recoverable)&&recoverable;
                        AppLog.Write("unreal-bridge",restorationPending?"request-rejected; restore-pending-inactive-culture":"request-rejected; runtime-reported-failure");
                        if(restorationPending)throw new UnrealCulturePendingException();
                        if(op=="translationApply")throw new GameDataOperationException(error??"componentRejected");
                        Dispose();
                        throw new IOException(ComponentDiagnostic.Key(error)??("虚幻文本更新失败："+SafeDiagnosticOutput.Summary(error)));
                    }
                    if(op=="translationPrepare"){lock(stateGate)retainStartup=false;}
                    cancellation.ThrowIfCancellationRequested();
                    if(op=="translationCatalog" && result.ValueKind==JsonValueKind.Object &&
                        result.TryGetProperty("cacheableResourceTexts",out var resources) && resources.ValueKind==JsonValueKind.Array && resources.GetArrayLength()>0 &&
                        StringProperty(result,"resourceCulture",out var locale) && locale!=rememberedResourceLocale)
                    {
                        UnrealPreparationCatalog.RememberLocale(executable,locale);rememberedResourceLocale=locale;
                    }
                    return result.Clone();
                }
                await Task.Delay(20,timeout.Token);
            }
        }
        catch(OperationCanceledException ex)when(publicationAttempted&&!responseConfirmed&&!lifetime.IsCancellationRequested)
        {
            AppLog.Write("unreal-bridge","request-timeout; completion-and-restoration-unconfirmed");
            Dispose();
            throw new IOException("虚幻翻译组件未响应，本次操作未确认完成；如果正在关闭翻译，也不能确认原文和字体已经恢复。请保存进度并正常退出游戏后重试。",ex);
        }
        catch
        {
            if(publicationAttempted&&!responseConfirmed)
            {
                AppLog.Write("unreal-bridge","request-failed; completion-and-restoration-unconfirmed");Dispose();
            }
            throw;
        }
        finally{if(entered)gate.Release();}
    }
    public void Dispose()
    {
        Process? closed;
        lock(stateGate){if(disposed)return;disposed=true;accepted=false;closed=peer;peer=null;}
        Interlocked.Exchange(ref startupFont,null)?.Finish(engine);
        steamBroker?.Dispose();Mailbox.Dispose();lifetime.Cancel();
        if(!Mailbox.KeepPeer)try{File.WriteAllText(Path.Combine(folder,"stop"),secret);}catch(IOException){}catch(UnauthorizedAccessException){}
        if(closed is not null)
        {
            try { if(closed.HasExited)fontCleanup?.Wait(TimeSpan.FromSeconds(3)); }
            catch(InvalidOperationException) { }
            finally { closed.Dispose(); }
        }
        // Active waiters still use these objects until their finally blocks release gate.
    }
}
