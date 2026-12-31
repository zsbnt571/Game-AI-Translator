using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ScreenshotTranslationUiTester;

internal sealed class KiriLiveConnection : IEmbeddedTranslationConnection,IScriptTranslationActivity
{
    private readonly GameInfo game;
    private readonly KiriLivePatch.Plan plan;
    private readonly Dictionary<string,string> translations=new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime=new();
    private readonly object gate=new();
    private readonly Queue<string> pending=new();
    private readonly ScriptTranslationActivity signal=new();
    Task IScriptTranslationActivity.Activity { get { lock(gate)return signal.Activity; } }
    private Process? process;
    private bool enabled,allowProvider=true,answered,latePage;
    private volatile bool disposed,ready;
    private string key="",current="";
    private long since,renderRequest;
    private int playerId,declined;
    private string lastNotice="";
    private readonly HashSet<string> labelHints=new(StringComparer.Ordinal);
    // A drawn confirmation does not disable the HWND. Only a new, valid
    // foreground read from this same script instance indicates progress.
    // Prefetch, retries, current-line responses and timer ticks do not.
    internal Func<bool>? WatchPage(int pid)
    {
        if(pid<=0||pid!=Volatile.Read(ref playerId)||!ready||disposed||plan.Drawing!=null)return null;
        var weak=new WeakReference<KiriLiveConnection>(this);
        long start=Interlocked.Read(ref renderRequest);
        int cancellation=Volatile.Read(ref declined);
        return ()=>weak.TryGetTarget(out var peer)&&peer.ready&&!peer.disposed&&
            pid==Volatile.Read(ref peer.playerId)&&(start!=Interlocked.Read(ref peer.renderRequest)||
                cancellation!=Volatile.Read(ref peer.declined));
    }
    private int epoch;
    private static readonly UnicodeEncoding Wire=new(false,true,true);

    private readonly HashSet<string> boundCaptions=new(StringComparer.Ordinal);

    // Reopening a Japanese game can repaint English buttons. The live
    // request used Auto, but the saved game's source filter is still
    // Japanese. Only accept the exact caption and its current receipt.
    internal bool CanReuseCaption(string source,string text,ApiSettings configured,ApiSettings runtime,
        TranslationGlossaryCache stamps,IReadOnlyDictionary<string,string> terms,EmbeddedTextSyntax syntax)
        =>boundCaptions.Contains(source)&&configured.SourceLanguage is not (SourceLanguageMode.Auto or SourceLanguageMode.Mixed)
            &&runtime.SourceLanguage==SourceLanguageMode.Auto&&configured.TargetLanguage==runtime.TargetLanguage
            // A request may have completed without translating a short UI word.
            // A receipt alone cannot prove the result is a usable caption.
            &&!string.Equals(TranslationGlossary.FoldWidth(source.Trim()),TranslationGlossary.FoldWidth(text.Trim()),
                StringComparison.OrdinalIgnoreCase)
            &&stamps.Readable&&!stamps.IsUntracked(source)&&stamps.Matches(source,text,terms)
            &&TranslationLanguagePolicy.PreserveReason(source,configured)=="SOURCE_LANGUAGE_EXCLUDED"
            &&TranslationLanguagePolicy.Languages(source).Count==1
            &&AutomaticTranslationQuality.Valid(source,text,runtime,terms,syntax);

    internal KiriLiveConnection(GameInfo game)
    {
        this.game=game;
        // Classic TVP hands captions to ANSI menus. TVP Z is Unicode.
        menuCodePage=game.Engine=="KiriKiri 2"?KiriJapaneseLaunch.SystemCodePage:0;
        plan=KiriLivePatch.Take(game);
        if(plan.Labels is {} labels)
            foreach(var key in labels.Take(256))
                if(key.Prefix is "N" or "B" && KiriDialogText.Valid(key.Text))boundCaptions.Add(key.Text);
        if(plan.Questions is {} questions)
            foreach(var prompt in questions.Take(32))
                if(KiriDialogText.Valid(prompt))boundCaptions.Add(prompt);
    }
    bool IScriptTranslationActivity.PeerExited=>IScriptTranslationActivity.Exited(process);
    public bool Connected=>ready&&!disposed&&process is {HasExited:false};
    public void PrimeStartup(IReadOnlyDictionary<string,string> entries)
    {
        lock(gate)
        {
            foreach(var row in entries.Take(100000))
                translations[row.Key]=SafeText(row.Value)?row.Value:"";
        }
    }
    private string FileAt(string name)
    {
        string path=Path.Combine(plan.Folder,name+".txt");
        if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        return path;
    }
    private void Write(string name,string text)
    {
        string path=FileAt(name),part=path+"."+Guid.NewGuid().ToString("N");
        using(var stream=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(stream,Wire))writer.Write(text+"\r\n");
        try{File.Move(part,path,true);}finally{if(File.Exists(part))File.Delete(part);}
    }
    private string? lastQuestions,lastCaptions;
    private void PublishQuestions()
    {
        if(plan.Labels is {Length:>0} labels)
        {
            var display=KiriDisplayBindings.Payload(plan.Nonce,labels,translations,enabled);
            if(lastCaptions!=display){Write("captions",display);lastCaptions=display;}
        }
        if(plan.Questions is not {Length:>0} questions)return;
        var payload=KiriQuestionTable.Payload(plan.Nonce,questions,translations,enabled);
        if(lastQuestions==payload)return;
        Write("questions",payload);
        lastQuestions=payload;
    }
    private int menuVersion,menuCodePage;
    private void WriteMenu(JsonObject? labels)
    {
        try
        {
            var rows=KiriSystemMenu.Payload(labels,menuCodePage);
            Write("menu",plan.Nonce+"\r\n"+(++menuVersion).ToString(CultureInfo.InvariantCulture)+"\r\n"+rows);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException)
        {AppLog.Write("kag3-menu",e.GetType().Name);}
    }
    private string Read(string name)
    {
        using var file=new FileStream(FileAt(name),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(file.Length is <4 or >128)return "";
        Span<byte> b=stackalloc byte[128];
        int count=file.Read(b);
        if(count<4||count%2!=0||b[0]!=0xff||b[1]!=0xfe)return "";
        return Wire.GetString(b[2..count]).TrimEnd('\r','\n');
    }
    public ProcessStartInfo StartInfo(bool translationAtStartup=true)
    {
        if(plan.Drawing==null ? !KiriLivePatch.IsInstalled(game) : SteamLaunch||Directory.Exists(plan.Folder))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        for(var d=new DirectoryInfo(plan.Folder);d!=null;d=d.Parent)
            if(d.Exists&&d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
        Directory.CreateDirectory(plan.Folder);
        Write("hello","");Write("request","");Write("answer","");
        WriteMenu(null);
        if(plan.Labels is {Length:>0} labels)
        {
            Write("labelkeys",plan.Nonce+"\r\n"+string.Join("\r\n",labels.Select(k=>k.Prefix=="P"?"P"+k.Text:"-")));
        }
        if(plan.CloseReceipts||plan.Labels is {Length:>0})Write("labelnotice","");
        enabled=translationAtStartup;
        if(plan.NativeCount>0 && plan.Questions is {} prompts)
        {
            Write("prompts",plan.Nonce+"\r\n"+string.Join("\r\n",prompts.Take(plan.NativeCount)));
        }
        PublishQuestions();
        Write("state",enabled?plan.Nonce:"");
        var info=new ProcessStartInfo(game.ExePath){WorkingDirectory=Path.GetDirectoryName(game.ExePath)!,UseShellExecute=false};
        GameLaunchEnvironment.ClearSession(info);
        GameTestCopyEnvironment.Apply(info,kiriEngine:game.Engine);
        if(plan.Drawing is {} drawing)
        {
            PublishDrawing();
            var project=Directory.CreateDirectory(Path.Combine(plan.Folder,"project"));
            var code=drawing.Render(plan.Folder,plan.Nonce);
            using(var stream=new FileStream(Path.Combine(project.FullName,"startup.tjs"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(stream,Wire))writer.Write(code);
            // Older TVP parsers consume the next argument when a quoted
            // project path ends with a separator. Use a directory, no slash.
            info.ArgumentList.Add(Path.GetRelativePath(info.WorkingDirectory,project.FullName));
        }
        return info;
    }
    internal bool SteamLaunch {get;set;}
    internal bool? JapaneseLocale {get;set;}
    // The locale files stay with the actual game even if Fusion disconnects.
    // Only an instance created by this launch is ever observed here.
    private static async Task ReleaseLocaleAsync(GalRuntimeProfile profile,Process player)
    {
        try
        {
            using(player)await player.WaitForExitAsync().ConfigureAwait(false);
        }
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {AppLog.Write("kag3-locale",e.GetType().Name);}
        finally{await profile.DisposeAsync().ConfigureAwait(false);}
    }
    public async Task<Process> LaunchAsync(bool translationAtStartup=true,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        // Initialises the local session. Steam receives only the verified App ID.
        var start=StartInfo(translationAtStartup);
        if(!SteamLaunch&&translationAtStartup&&plan.Drawing==null&&JapaneseLocale!=false&&
            KiriJapaneseLaunch.Offer(game,refresh:true)&&(JapaneseLocale??KiriJapaneseLaunch.Suggested(game)))
        {
            var profile=new GalRuntimeProfile();
            try
            {
                string root=await Task.Run(()=>KiriJapaneseLaunch.PrepareLocale(profile,cancellation),cancellation).ConfigureAwait(false);
                var player=await KiriJapaneseLaunch.StartAsync(root,start,cancellation).ConfigureAwait(false);
                if(game.Engine=="KiriKiri 2")menuCodePage=932;
                // Open a separate wait handle so disposing the caller's Process
                // cannot trigger premature deletion while the game is running.
                try
                {
                    Process? watcher=Process.GetProcessById(player.Id);
                    try
                    {
                        if(watcher.StartTime==player.StartTime)
                        {
                            _=ReleaseLocaleAsync(profile,watcher);
                            watcher=null;
                        }
                        else await profile.DisposeAsync().ConfigureAwait(false);
                    }
                    finally{watcher?.Dispose();}
                }
                catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    AppLog.Write("kag3-locale",e.GetType().Name);
                    await profile.DisposeAsync().ConfigureAwait(false);
                }
                return player;
            }
            catch{await profile.DisposeAsync().ConfigureAwait(false);throw;}
        }
        if(!SteamLaunch)return Process.Start(start)??throw new IOException("未能准备游戏启动。");
        if(!translationAtStartup||!SteamTranslationLaunch.Available(game,refresh:true))
            throw new IOException(SteamTranslationLaunch.Unavailable);
        return await UnitySteamLaunch175.LaunchAsync(game.ExePath,SteamTranslationLaunch.RequireId(game.ExePath),cancellation)
            .ConfigureAwait(false);
    }
    public void Launched(int pid)
    {
        process=Process.GetProcessById(pid);
        Volatile.Write(ref playerId,pid);
    }
    public async Task AcceptAsync(CancellationToken cancellation=default)
    {
        using var ct=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellation);
        while(process is {HasExited:false})
        {
            ct.Token.ThrowIfCancellationRequested();
            try
            {
                if(Read("hello")==plan.Nonce)
                {
                    // A newly created Win32 process may not have a main
                    // module yet. Verify the path after KAG has loaded, before
                    // processing the first request.
                    process.Refresh();
                    if(!string.Equals(process.MainModule?.FileName,Path.GetFullPath(game.ExePath),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(UiLanguage.Text("已有补丁或资源不匹配，未写入。"));
                    ready=true;
                    if(plan.Drawing==null)_=WatchAsync(lifetime.Token);
                    return;
                }
            }
            catch(IOException){}
            await Task.Delay(40,ct.Token).ConfigureAwait(false);
        }
        throw new IOException(UiLanguage.Text("游戏已经退出。"));
    }
    // Never interpret a submitted value as a path, a line of dialogue or code.
    internal static int RequestId(string request,int count)
    {
        int p=request.IndexOf(':');
        if(p is <1 or >6||request.Length-p is <2 or >9)return -1;
        return int.TryParse(request.AsSpan(0,p),NumberStyles.None,CultureInfo.InvariantCulture,out var index)
            &&index>=0&&index<count&&int.TryParse(request.AsSpan(p+1),NumberStyles.None,CultureInfo.InvariantCulture,out _)?index:-1;
    }
    internal static bool SafeText(string? text)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=6000&&
        !text.Any(c=>c is '[' or ']' or '\u2028' or '\u2029'||char.IsControl(c))&&
        text.TrimStart()[0] is not (';' or '*' or '@' or '&' or '%');
    private void PublishDrawing()
    {
        if(plan.Drawing==null)return;
        var rows=plan.Sources.Select(s=>enabled&&translations.TryGetValue(s,out var v)&&SafeText(v)?v:"");
        Write("drawing",plan.Nonce+"\r\n"+string.Join("\r\n",rows));
    }
    private void ReleaseDrawing()
    {
        if(plan.Drawing==null)return;
        for(var d=new DirectoryInfo(plan.Folder);d!=null;d=d.Parent)
            if(!d.Exists||d.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
        PublishDrawing();
        var project=Path.Combine(plan.Folder,"project");
        var file=Path.Combine(project,"startup.tjs");
        if(ScenarioCatalog.Folder(project)&&ScenarioCatalog.Regular(file)&&new FileInfo(file).Length<1048576&&
           File.ReadAllText(file,Wire)==plan.Drawing.Render(plan.Folder,plan.Nonce))
        {
            File.Delete(file);
            if(!Directory.EnumerateFileSystemEntries(project).Any())Directory.Delete(project);
            // The session has a private, random directory. Leave unknown
            // files alone and never remove an active game's state.
            if(process is null or {HasExited:true})
            {
                foreach(var part in new[]{"hello","request","answer","menu","state","drawing"})
                    File.Delete(FileAt(part));
                if(!Directory.EnumerateFileSystemEntries(plan.Folder).Any())Directory.Delete(plan.Folder);
            }
        }
    }
    private void Respond()
    {
        if(answered||current.Length==0)return;
        bool known=translations.TryGetValue(current,out var text);
        // The script polls for 3,628 ms. Leave time for the file exchange
        // and at least one last read instead of writing after the final poll.
        if(enabled&&!known&&Environment.TickCount64-since<(allowProvider?KiriLiveScript.ResponseBudgetMs:350))return;
        string answer=enabled&&SafeText(text)&&text!=current?text!:"";
        Write("answer",KiriHeldPage.Answer(key,current,answer,plan.Nonce));
        latePage=enabled&&!known&&(key.StartsWith('!')||key.StartsWith('~'))&&KiriHeldPage.Plain(current);
        answered=true;
        if(enabled)signal.Returned(current,answer.Length!=0);
    }
    // A slow reply can still be useful while that exact key is being
    // displayed. Never send a second provider request or a second receipt.
    private void PublishLatePage()
    {
        if(!enabled||!latePage||!translations.TryGetValue(current,out string? text)||
            text==current||!KiriHeldPage.Plain(text))return;
        Write("answer",KiriHeldPage.Answer(key,current,text,plan.Nonce));
        latePage=false;
    }
    private void ReceiveLabels()
    {
        if(!plan.CloseReceipts&&plan.Labels is not {Length:>0})return;
        var labels=plan.Labels??[];
        try
        {
            var value=Read("labelnotice");
            if(value.Length==0||value==lastNotice||
                !KiriDisplayBindings.TryNotice(value,plan.Nonce,labels,out var sequence,out var active))return;
            lastNotice=value;
            if(plan.CloseReceipts&&sequence>0)Volatile.Write(ref declined,sequence);
            if(!enabled||!allowProvider)return;
            foreach(string caption in active)
                if(!translations.ContainsKey(caption))labelHints.Add(caption);
            if(labelHints.Count>0)signal.Wake();
        }
        catch(Exception e)when(e is IOException or DecoderFallbackException or UnauthorizedAccessException){}
    }
    private async Task WatchAsync(CancellationToken token)
    {
        try
        {
            DateTime last=DateTime.MinValue;
            int count=0,noticeTick=0;
            var checkNotices=plan.CloseReceipts||plan.Labels?.Any(k=>k.Prefix=="P")==true;
            while(!token.IsCancellationRequested)
            {
                lock(gate)
                {
                    if(!Connected)return;
                    // Dismissal is independent of whether translated text is visible.
                    if(checkNotices && (++noticeTick%8)==0)ReceiveLabels();
                    if(enabled)try
                    {
                        DateTime stamp=File.GetLastWriteTimeUtc(FileAt("request"));
                        if(stamp!=last||++count>=20)
                        {
                            string request=Read("request");
                            int id=KiriHeldPage.Read(request,plan.Sources.Length,out bool refresh);
                            if(id>=0&&key!=request)
                            {
                                key=request;current=plan.Sources[id];answered=false;since=Environment.TickCount64;
                                latePage=false;
                                if(!refresh)Interlocked.Increment(ref renderRequest);
                                if(pending.Count<128)pending.Enqueue(current);
                                signal.Wake();
                            }
                            last=stamp;count=0;
                        }
                        Respond();
                    }
                    catch(Exception e)when(e is IOException or DecoderFallbackException){}
                }
                await Task.Delay(22,token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception e){ready=false;AppLog.Write("kag3",e.GetType().Name);}
    }
    public Task<JsonElement> RequestAsync(JsonObject request,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        lock(gate)
        {
            if(!Connected)throw new IOException(UiLanguage.Text("游戏已经退出。"));
            object result;
            switch(request["op"]?.GetValue<string>())
            {
                case "translationPrepare":
                    if(epoch!=0||!enabled)signal.Reset();
                    latePage=false;
                    epoch++;
                    result=new{epoch,exactStartupPrime=true};
                    break;
                case "translationEnable":
                    allowProvider=request["liveFill"]?.GetValue<bool>()??true;
                    WriteMenu(request["menuLabels"] as JsonObject);
                    enabled=true;
                    PublishQuestions();
                    Write("state",plan.Nonce);
                    // Native synchronous dialogs cannot wait for a provider.
                    // Offer their few verified prompts to the normal session,
                    // where cache, language and content rules still apply.
                    if(plan.Questions is {Length:>0} prompts&&allowProvider)
                        foreach(string s in prompts.Take(32))
                            if(s.Length!=0&&!translations.ContainsKey(s)&&!pending.Contains(s))pending.Enqueue(s);
                    lastNotice="";
                    if(plan.Labels is {Length:>0} labelsToRead&&allowProvider)
                    {
                        foreach(var label in labelsToRead.Where(x=>x.Prefix=="N").Take(64)
                            .Concat(labelsToRead.Where(x=>x.Prefix=="B").Take(32)))
                            if(!translations.ContainsKey(label.Text))labelHints.Add(label.Text);
                        ReceiveLabels();
                    }
                    if(plan.Drawing!=null)
                    {
                        pending.Clear();
                        foreach(var s in plan.Sources)pending.Enqueue(s);
                        PublishDrawing();
                        signal.Wake();
                    }
                    result=new{epoch,enabled=true};
                    break;
                case "translationDisable":
                    enabled=false;latePage=false;epoch++;pending.Clear();labelHints.Clear();signal.Reset();
                    WriteMenu(null);Write("state","");Respond();translations.Clear();PublishDrawing();PublishQuestions();
                    result=new{epoch,enabled=false,restorePending=0};
                    break;
                case "translationPoll":
                    if(enabled&&request["menuLabels"] is JsonObject labels)WriteMenu(labels);
                    var texts=pending.Distinct(StringComparer.Ordinal).ToArray();
                    pending.Clear();
                    string currentMessage=enabled&&!answered?current:"";
                    if(currentMessage.Length!=0&&!texts.Contains(currentMessage))texts=[currentMessage,..texts];
                    // Bound captions come from verified display sites. They are
                    // neither visible dialogue nor a guess about the next page.
                    var captionHints=labelHints.Where(q=>!translations.ContainsKey(q)).ToArray();
                    labelHints.Clear();
                    result=new{epoch,texts,currentMessage,captionHints,scriptReplies=signal.Take()};
                    break;
                case "translationApply":
                    if(request["epoch"]?.GetValue<int>()!=epoch){result=new{epoch,stale=true};break;}
                    if(request["replaceExact"]?.GetValue<bool>()==true)translations.Clear();
                    int stored=0;
                    foreach(var row in request["entries"]!.AsArray())
                    {
                        if(row?["source"]?.GetValue<string>() is not {} source||row["text"]?.GetValue<string>() is not {} text)continue;
                        // A line unsafe for KAG cannot count as a successful
                        // receipt. Release this read without executing any tags.
                        if(!SafeText(text)){translations[source]="";continue;}
                        translations[source]=text;
                        stored++;
                    }
                    Respond();PublishLatePage();PublishDrawing();PublishQuestions();
                    result=new{epoch,stored};
                    break;
                case "translationCatalog":
                    result=new{epoch,total=0,next=0,done=true,skipped=0,texts=Array.Empty<string>()};
                    break;
                default:throw new NotSupportedException();
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(result));
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;enabled=false;signal.Reset();lifetime.Cancel();
            try{ReleaseDrawing();if(Read("state")==plan.Nonce){WriteMenu(null);Write("state","");Respond();}}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or DecoderFallbackException){AppLog.Write("kag3",e.GetType().Name);}
            process?.Dispose();lifetime.Dispose();
        }
    }
}
