using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal enum CatalogJobKind182 { Read, Prepare }
internal enum CatalogJobState182 { Queued, Running, Pausing, Paused, Completed, Partial, Failed }
internal sealed record CatalogJob182(string Id,GameInfo Game,CatalogJobKind182 Kind,string ProfileId,string ProfileStamp,string Model,string TargetLanguage)
{
    public CatalogJobState182 State {get;init;}=CatalogJobState182.Queued;
    public DateTime Created {get;init;}=DateTime.UtcNow;
    public DateTime Updated {get;init;}=DateTime.UtcNow;
    public string Resource {get;init;}="";
    public string Detail {get;init;}="等待执行";
    public int Total {get;init;}
    public int Ready {get;init;}
    // A name pass has no new sentence count. Keep the last checkpoint on disk.
    internal bool CountingPending {get;init;}
    internal bool ReviewingNames => State==CatalogJobState182.Running && CountingPending;
    public int Failed {get;init;}
    public int Reused {get;init;}
    public int Resources {get;init;}
    public int? Eligible {get;init;}
    public double Seconds {get;init;}
    public bool HasEstimateRequest {get;init;}
    public bool EstimatePending {get;init;}
    public decimal? EstimatedUsd {get;init;}
    public decimal UsageUsd {get;init;}
    public int UsageReceipts {get;init;}
    public int UnpricedReceipts {get;init;}
    public int Attempts {get;init;}
    public bool ManuallyRequested {get;init;}
    public string[]? SelectedSourceHashes {get;init;}
    public EditionPreparationScope? EditionScope {get;init;}
    public OfflineTranslationCapability? Capability {get;init;}
}

// One local worker keeps resource parsing and API work off the desktop thread.
// Credentials live only in the application's existing settings and this memory.
// Restored records are always paused, including a previously queued paid job.
internal sealed class CatalogJobs182 : IDisposable
{
    internal sealed record Document(int Version,CatalogJob182[] Jobs);
    private readonly object gate=new();
    private readonly string path;
    private readonly List<CatalogJob182> jobs=[];
    private readonly Dictionary<string,ApiSettings> profiles=[];
    private readonly Dictionary<string,WeakReference<RpgTranslationSession>> runtimeSelections=[];
    private readonly Func<GameInfo,ApiSettings,CancellationToken,ExperimentalRpgCatalog.Result> read;
    private readonly Func<string,ApiSettings,CancellationToken,Task<string>> translate;
    private Task? worker;
    private CancellationTokenSource? active;
    private string activeId="";
    private bool disposed;
    private readonly Dictionary<string,CatalogEstimate> estimates=new();
    internal event Action? Changed;
    internal string Notice {get;private set;}="";
    internal CatalogJobs182(string path,Func<string,ApiSettings,CancellationToken,Task<string>> translate,
        Func<GameInfo,ApiSettings,CancellationToken,ExperimentalRpgCatalog.Result>? reader=null)
    {
        this.path=path;this.translate=translate;read=reader??((game,settings,token)=>CatalogTranslationPreparation.ReadCatalog(game,settings,token));
        if(!File.Exists(path)){TranslationQuota.Paused+=PauseForQuota;return;}
        var doc=CatalogPersistence182.Read<Document>(path,8*1024*1024);
        if(doc is not {Version:1}||doc.Jobs is null||doc.Jobs.Length>2000||doc.Jobs.Any(j=>j is null||j.Game is null||!Guid.TryParseExact(j.Id,"N",out _)||!Enum.IsDefined(j.Kind)||!Enum.IsDefined(j.State)||!ValidSelection(j))||doc.Jobs.Select(j=>j.Id).Distinct().Count()!=doc.Jobs.Length)
            throw new IOException("任务记录无法校验，原文件保留；未自动启动任务。");
        var restored=CatalogMoveHistory.Restore(path,doc.Jobs);
        jobs.AddRange(restored.Select(j=>j.EstimatePending?j with{EstimatePending=false}:j).Select(j=>j.State is CatalogJobState182.Running or CatalogJobState182.Queued or CatalogJobState182.Pausing?
            j with{State=CatalogJobState182.Paused,Detail="上次未完成；已恢复记录，请明确继续。",Updated=DateTime.UtcNow}:j));
        if(jobs.Any(j=>j.State==CatalogJobState182.Paused&&!File.Exists(j.Game.ExePath)) &&
           File.Exists(Path.Combine(AppDataPaths.Root,"recent-games-v1","games.json")))
        {
            var known=new RecentGameStore().SnapshotAll();
            for(int i=0;i<jobs.Count;i++)
            {
                var j=jobs[i];
                if(j.State!=CatalogJobState182.Paused||File.Exists(j.Game.ExePath))continue;
                var candidates=known.Where(g=>File.Exists(g.ExePath)&&GameRelocation.Former(g.ExePath).Any(p=>SamePath(p,j.Game.ExePath))).Take(2).ToArray();
                if(candidates.Length!=1)continue;
                GameInfo game;
                try{game=GameDetector.Detect(candidates[0].ExePath);}catch{continue;}
                GameRelocation.Backup(path);
                jobs[i]=j with{Game=game,Resource="",Capability=null};
            }
        }
        Save();
        TranslationQuota.Paused+=PauseForQuota;
    }
    private static bool SamePath(string a,string b)=>string.Equals(RecentGameStore.Normalize(a),RecentGameStore.Normalize(b),StringComparison.OrdinalIgnoreCase);
    internal RecentGame Move(RecentGame from,GameInfo to,Func<RecentGame> commit)
    {
        RecentGame moved;
        lock(gate)
        {
            var before=jobs.ToArray();
            bool changed=false;
            for(int i=0;i<before.Length;i++)
            {
                var j=before[i];
                if(!SamePath(j.Game.ExePath,from.ExePath))continue;
                if(j.State is CatalogJobState182.Running or CatalogJobState182.Pausing or CatalogJobState182.Queued)
                    throw new IOException(UiLanguage.Text("请先暂停任务。"));
                if(j.State!=CatalogJobState182.Completed)changed=true;
            }
            if(!changed)return commit();
            GameRelocation.Backup(path);
            try
            {
                for(int i=0;i<before.Length;i++)
                    if(before[i].State!=CatalogJobState182.Completed&&SamePath(before[i].Game.ExePath,from.ExePath))
                        jobs[i]=before[i] with{Game=to,Resource="",Capability=null};
                Save();
                moved=commit();
            }
            catch
            {
                jobs.Clear();jobs.AddRange(before);Save();throw;
            }
        }
        Notify();
        return moved;
    }
    private void PauseForQuota()
    {
        lock(gate)
        {
            if(disposed)return;
            bool changed=false;
            for(int i=0;i<jobs.Count;i++)
            {
                var job=jobs[i];
                if(job.Kind!=CatalogJobKind182.Prepare || job.State is not (CatalogJobState182.Queued or CatalogJobState182.Running))continue;
                bool running=job.Id==activeId;
                jobs[i]=job with {State=running?CatalogJobState182.Pausing:CatalogJobState182.Paused,Detail=TranslationQuota.Message,Updated=DateTime.UtcNow};
                if(running)active?.Cancel();
                changed=true;
            }
            if(!changed)return;
            Save();
        }
        Notify();
    }
    internal static string ProfileStamp(ApiSettings settings)
    {
        if(settings.TranslationEditionId.Length>0)return CatalogPersistence182.Hash(settings.TranslationEditionId+"|"+FusionConfiguration.NormalizeLanguage(settings.TargetLanguage));
        var copy=ApiSettingsSnapshot.Copy(settings);copy.ApiKey="";
        return CatalogPersistence182.Hash(JsonSerializer.Serialize(copy));
    }
    internal CatalogJob182[] Snapshot(){lock(gate)return jobs.ToArray();}
    private void Save()=>CatalogPersistence182.Write(path,new Document(1,jobs.ToArray()));
    private void Notify(){try{Changed?.Invoke();}catch(Exception e){AppLog.Write("catalog-jobs",SafeDiagnosticOutput.ExceptionSummary(e));}}
    internal const int MaxSelected = 200;
    private static bool ValidSelection(CatalogJob182 job) => job.EditionScope is {} edition
        ? job.SelectedSourceHashes is null && job.Kind==CatalogJobKind182.Prepare && edition.Valid
        : job.SelectedSourceHashes is not {} hashes ||
        (job.Kind == CatalogJobKind182.Prepare && hashes.Length is > 0 and <= MaxSelected &&
         hashes.All(h => h is {Length:64} && h.All(Uri.IsHexDigit)) &&
         hashes.Distinct(StringComparer.OrdinalIgnoreCase).Count() == hashes.Length);

    internal string Enqueue(GameInfo game,ApiSettings settings,string profileId,CatalogJobKind182 kind,
        IReadOnlyCollection<string>? selectedSources=null,EditionPreparationScope? editionScope=null,bool manuallyRequested=false,decimal? estimatedUsd=null,CatalogEstimate? estimate=null,
        RpgTranslationSession? runtimeSession=null)
    {
        if(kind==CatalogJobKind182.Prepare&&GameNativeLocalization.OnlyVisible(game.ExePath,settings))
            throw new InvalidOperationException(GameNativeLocalization.Notice(settings.TargetLanguage));
        if(kind==CatalogJobKind182.Prepare&&settings.TextProfileName.Length>0)
        {
            var current=MixedGameTranslation.ForGame(game.ExePath,settings,profileId,settings.TextProfileName,true);
            if(settings.TranslationEditionId.Length>0&&settings.TranslationEditionId!=current.TranslationEditionId)
                throw new IOException("当前译文文本已更改，请重新确认预译。");
            settings=current;
        }
        var capability=OfflineTranslationCapabilities.Inspect(game);capability.RequireReadable();
        if(editionScope is not null && (kind!=CatalogJobKind182.Prepare || selectedSources is not null ||
            !editionScope.Valid || editionScope.EditionId!=settings.TranslationEditionId))
            throw new IOException("译文版本或预译范围已失效，请重新读取。");
        string[]? scope=null;
        if(selectedSources is not null)
        {
            if(kind!=CatalogJobKind182.Prepare || selectedSources.Count is 0 or > MaxSelected ||
                selectedSources.Any(s=>string.IsNullOrWhiteSpace(s)||s.Length>6000||s.Contains('\0')))
                throw new IOException(UiLanguage.Text("请选择有效的待补原文。"));
            scope=selectedSources.Select(CatalogPersistence182.Hash).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        }
        string stamp=ProfileStamp(settings);
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var same=jobs.FirstOrDefault(j=>j.Game.ExePath.Equals(game.ExePath,StringComparison.OrdinalIgnoreCase)&&j.Kind==kind&&j.ProfileStamp==stamp&&
                (scope is null?j.SelectedSourceHashes is null:j.SelectedSourceHashes?.SequenceEqual(scope)==true)&&
                EditionPreparationScope.Same(j.EditionScope,editionScope)&&j.State is CatalogJobState182.Queued or CatalogJobState182.Running or CatalogJobState182.Pausing);
            if(same is not null)return same.Id;
            if(jobs.Count>=2000)throw new IOException("任务记录已达 2000 条，请先移除已结束记录。");
            string id=Guid.NewGuid().ToString("N");profiles[id]=ApiSettingsSnapshot.Copy(settings);
            jobs.Add(new(id,game,kind,profileId,stamp,settings.Model,settings.TargetLanguage){EstimatedUsd=estimatedUsd,HasEstimateRequest=estimate!=null,EstimatePending=estimate!=null,ManuallyRequested=manuallyRequested||selectedSources!=null||editionScope!=null,Capability=capability,SelectedSourceHashes=scope,EditionScope=editionScope});
            try { Save(); } catch { jobs.RemoveAt(jobs.Count-1); profiles.Remove(id); throw; }
            if(runtimeSession is not null&&scope is not null)runtimeSelections[id]=new(runtimeSession);
            if(estimate!=null){estimates[id]=estimate;_ = RecordEstimate(id,estimate);}
            if(kind==CatalogJobKind182.Prepare && TranslationQuota.IsPaused)PauseForQuota();
            Start();Notify();return id;
        }
    }
    internal void Pause(string id)
    {
        lock(gate)
        {
            int i=jobs.FindIndex(j=>j.Id==id);if(i<0)return;var job=jobs[i];
            if(job.State is not (CatalogJobState182.Queued or CatalogJobState182.Running))return;
            bool running=activeId==id;jobs[i]=job with{State=running?CatalogJobState182.Pausing:CatalogJobState182.Paused,Detail=running?"正在保存进度并暂停…":"已暂停",Updated=DateTime.UtcNow};
            if(running)active?.Cancel();Save();Notify();
        }
    }
    internal void Resume(string id,ApiSettings settings,string profileId,bool acceptProfileChange=false)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            int i=jobs.FindIndex(j=>j.Id==id);if(i<0)return;var job=jobs[i];
            if(job.State is CatalogJobState182.Running or CatalogJobState182.Queued or CatalogJobState182.Pausing)return;
            var capability=OfflineTranslationCapabilities.Inspect(job.Game);
            if(!capability.CanRead)
            {
                jobs[i]=job with{Capability=capability,State=CatalogJobState182.Failed,Detail=capability.Reason,Resource=capability.ResourcePath,Updated=DateTime.UtcNow};
                Save();Notify();capability.RequireReadable();
            }
            string stamp=ProfileStamp(settings);
            if(job.EditionScope is {} scope&&settings.TranslationEditionId!=scope.EditionId)
                throw new IOException("继续任务时必须使用原译文版本。");
            if(job.Kind==CatalogJobKind182.Prepare&&!acceptProfileChange&&stamp!=job.ProfileStamp)
                throw new IOException("翻译方案已变化；请核对模型和目标语言后重新确认。不会自动使用新方案计费。");
            if(job.Kind==CatalogJobKind182.Prepare)TranslationQuota.Resume();
            profiles[id]=ApiSettingsSnapshot.Copy(settings);
            jobs[i]=job with{ManuallyRequested=true,Capability=capability,State=CatalogJobState182.Queued,Detail="等待继续；复用已有资源进度和合格译文",ProfileStamp=stamp,ProfileId=profileId,Model=settings.Model,TargetLanguage=settings.TargetLanguage,Updated=DateTime.UtcNow};
            Save();Start();Notify();
        }
    }
    internal void Remove(string id)
    {
        lock(gate)
        {
            int index=jobs.FindIndex(job=>job.Id==id);
            if(index<0)return;
            var removed=jobs[index];
            jobs.RemoveAt(index);
            try { Save(); }
            catch { jobs.Insert(index,removed); throw; }
            profiles.Remove(id);estimates.Remove(id);runtimeSelections.Remove(id);
            if(activeId==id)active?.Cancel();
        }
        Notify();
    }
    private async Task RecordEstimate(string id,CatalogEstimate estimate)
    {
        decimal? amount;
        try{amount=await estimate.Amount.ConfigureAwait(false);}
        catch(OperationCanceledException){amount=null;}
        try
        {
            lock(gate)
            {
                if(disposed)return;
                Update(id,j=>j with{EstimatedUsd=amount,EstimatePending=false});
            }
        }
        catch(Exception error){Notice=SafeDiagnosticOutput.ExceptionSummary(error);Notify();}
    }
    private void Start(){if(worker is null||worker.IsCompleted)worker=Task.Run(Run);}
    internal Task Idle {get {lock(gate)return worker??Task.CompletedTask;}}
    private void Update(string id,Func<CatalogJob182,CatalogJob182> edit,bool save=true)
    {
        lock(gate){int i=jobs.FindIndex(j=>j.Id==id);if(i<0)return;jobs[i]=edit(jobs[i]) with{Updated=DateTime.UtcNow};if(save)Save();}Notify();
    }
    private async Task Run()
    {
        while(true)
        {
            CatalogJob182 job;ApiSettings settings;CancellationToken token;CatalogEstimate? estimate;
            WeakReference<RpgTranslationSession>? runtime;
            lock(gate)
            {
                var next=jobs.FirstOrDefault(j=>j.State==CatalogJobState182.Queued);
                if(disposed||next is null){worker=null;return;}
                job=next;estimates.Remove(job.Id,out estimate);settings=profiles[job.Id];active=new();activeId=job.Id;token=active.Token;
                runtimeSelections.TryGetValue(job.Id,out runtime);
                jobs[jobs.IndexOf(next)]=next with{State=CatalogJobState182.Running,Attempts=next.Attempts+1,Detail="正在核对资源",CountingPending=false,Failed=0,Updated=DateTime.UtcNow};
            }
            TranslationService.CatalogUsageJob.Value=job.Id;
            TranslationCostEstimate.Receipt.Value=cost=>Update(job.Id,j=>j with {
                UsageUsd=j.UsageUsd+(cost??0),UsageReceipts=j.UsageReceipts+1,UnpricedReceipts=j.UnpricedReceipts+(cost.HasValue?0:1)});
            var elapsed=System.Diagnostics.Stopwatch.StartNew();long savedAt=0;
            try
            {
                token.ThrowIfCancellationRequested();
                if(job.Kind==CatalogJobKind182.Prepare && GameNativeLocalization.OnlyVisible(job.Game.ExePath,settings))
                {
                    Update(job.Id,j=>j with{State=CatalogJobState182.Paused,Detail=GameNativeLocalization.Notice(settings.TargetLanguage)});
                    continue;
                }
                var capability=OfflineTranslationCapabilities.Inspect(job.Game);
                Update(job.Id,j=>j with{Capability=capability,Resource=capability.ResourcePath});
                capability.RequireReadable();
                using var scan=new CatalogScan182(job.Game.ExePath,p=>
                {
                    bool persist=elapsed.ElapsedMilliseconds-savedAt>1000;if(persist)savedAt=elapsed.ElapsedMilliseconds;
                    Update(job.Id,j=>j with{Resource=p.Resource,Resources=p.Completed,Reused=p.Reused,Seconds=job.Seconds+elapsed.Elapsed.TotalSeconds,Detail=p.Reason.Length>0?p.Reason:"正在读取资源"},persist);
                });
                var catalog=estimate is null?null:await estimate.Reuse(job.Game,settings,token).ConfigureAwait(false);
                catalog??=read(job.Game,settings,token);token.ThrowIfCancellationRequested();
                if(job.Kind==CatalogJobKind182.Prepare && GameNativeLocalization.OnlyVisible(job.Game.ExePath,settings,catalog.SourceCatalog))
                {
                    Update(job.Id,j=>j with{State=CatalogJobState182.Paused,Detail=GameNativeLocalization.Notice(settings.TargetLanguage)});
                    continue;
                }
                if(job.Kind==CatalogJobKind182.Read)
                {
                    int total=catalog.Entries.Select(e=>e.Text).Distinct(StringComparer.Ordinal).Count();
                    int eligible = CatalogTranslationPreparation.Sources(catalog, settings, token).Length;
                    string scope = catalog.Complete ? "已读取" : "部分读取";
                    Update(job.Id,j=>j with{Total=total,Ready=total,Eligible=eligible,
                        State=catalog.Complete?CatalogJobState182.Completed:CatalogJobState182.Partial,
                        Detail=$"{scope} {total:N0} 条不同原文，当前方案可预译 {eligible:N0} 条。",
                        Seconds=job.Seconds+elapsed.Elapsed.TotalSeconds});
                }
                else
                {
                    CatalogVersions182.Capture(job.Game,settings,catalog,"预译前");
                    long notified=-1000;
                    bool countingPending=false;
                    var result=await CatalogTranslationPreparation.PrepareWithChoiceRetryAsync(job.Game.ExePath,catalog,settings,translate,p=>
                    {
                        if(countingPending==p.CountingPending && elapsed.ElapsedMilliseconds-notified<250)return;
                        countingPending=p.CountingPending;
                        notified=elapsed.ElapsedMilliseconds;
                        bool persist=elapsed.ElapsedMilliseconds-savedAt>1000;if(persist)savedAt=elapsed.ElapsedMilliseconds;
                        Update(job.Id,j=>j with{
                            CountingPending=p.CountingPending,
                            Total=p.CountingPending?j.Total:p.Total,
                            Ready=p.CountingPending?j.Ready:p.Ready,
                            Failed=p.CountingPending?j.Failed:p.Failed,
                            Seconds=job.Seconds+elapsed.Elapsed.TotalSeconds,Detail=p.Status},persist);
                    },token,job.SelectedSourceHashes?.ToHashSet(StringComparer.OrdinalIgnoreCase),job.EditionScope,gameTitle:job.Game.Name,
                        runtimeSelection:runtime is not null&&CatalogTranslationPreparation.SupportsSelection(job.Game)?runtime:null).ConfigureAwait(false);
                    CatalogVersions182.Capture(job.Game,settings,catalog,"预译后");
                    string textName=job.EditionScope?.EditionName??MixedGameTranslation.Read(job.Game.ExePath).Editions.FirstOrDefault(e=>e.Id==settings.TranslationEditionId)?.Name??settings.Model;
                    GameTranslationFiles.AfterSave(job.Game.ExePath,job.Game.Name,settings,textName);
                    bool scopeComplete=catalog.Complete || job.SelectedSourceHashes is not null;
                    Update(job.Id,j=>j with{Total=result.Total,Ready=result.Ready,Failed=result.Failed,Eligible=result.Total,State=result.Total>0&&result.Failed==0&&result.Ready==result.Total&&scopeComplete?CatalogJobState182.Completed:CatalogJobState182.Partial,Detail=(result.Total==0?"当前来源与语言设置下没有可预译原文，请查看文本与诊断。":result.Status)+"\n"+(j.HasEstimateRequest?"":TranslationCostEstimate.Display(j.EstimatedUsd)+" · ")+(j.UnpricedReceipts==0?UiLanguage.FormatTemplate("按服务商用量计费 {0} 美元",j.UsageUsd.ToString("0.000000")):UiLanguage.Text("部分请求缺少费用数据。"))+(scopeComplete?"":"；来源扫描仍有未完成区域"),Seconds=job.Seconds+elapsed.Elapsed.TotalSeconds});
                }
            }
            catch(OperationCanceledException){Update(job.Id,j=>j with{State=CatalogJobState182.Paused,Detail=j.Detail==TranslationQuota.Message?j.Detail:"已暂停；已完成资源和译文已保留",Seconds=job.Seconds+elapsed.Elapsed.TotalSeconds});}
            catch(Exception error)
            {
                try{Update(job.Id,j=>j with{State=CatalogJobState182.Failed,Detail=SafeDiagnosticOutput.ExceptionSummary(error),Seconds=job.Seconds+elapsed.Elapsed.TotalSeconds});}
                catch(Exception storage){Notice="任务记录写入失败，队列已暂停："+SafeDiagnosticOutput.ExceptionSummary(storage);lock(gate){disposed=true;}}
            }
            finally{TranslationCostEstimate.Receipt.Value=null;TranslationService.CatalogUsageJob.Value=null;lock(gate){active?.Dispose();active=null;activeId="";if(!jobs.Any(next=>next.Id==job.Id && next.State==CatalogJobState182.Queued))profiles.Remove(job.Id);}}
        }
    }
    public void Dispose()
    {
        TranslationQuota.Paused-=PauseForQuota;
        lock(gate)
        {
            disposed=true;active?.Cancel();estimates.Clear();runtimeSelections.Clear();
            for(int i=0;i<jobs.Count;i++)
            {
                if(jobs[i].EstimatePending)jobs[i]=jobs[i] with{EstimatePending=false};
                if(jobs[i].State==CatalogJobState182.Queued)jobs[i]=jobs[i] with{State=CatalogJobState182.Paused,Detail="应用退出，等待继续"};
            }
            Save();
        }
    }
}
