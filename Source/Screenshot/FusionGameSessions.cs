namespace ScreenshotTranslationUiTester;

internal sealed record GameContentOverrides(bool? Gender=null,bool? Choices=null,bool? SteamLaunch=null,string? WolfSteamLauncher=null,bool? JapaneseLocale=null);

internal enum GameLaunchMode { Unknown, Ordinary, Translation, Modification }

// UI-thread owned. Viewing a different game never ends or resets a session.
internal sealed class GameWorkspaceSession
{
    internal GameInfo Game { get; set; }
    internal int Section { get; set; } = 1;
    internal bool TranslationRequested { get; set; }
    internal bool Busy { get; set; }
    // Only another explicit exit action for this same, still-running
    // process may offer to force quit while the game handles its prompt.
    internal GameWindowClose.CloseReceipt? PendingClose { get; set; }
    private string feedback = "";
    private RpgTranslationSession? retryTranslation;
    internal string Feedback
    {
        get => retryTranslation is { } translation
            ? TranslationRetryFeedback.Describe(translation.Snapshot,translation.Enabled,translation.RestorePending,translation.FailedCount)
            : feedback;
        set { feedback=value;retryTranslation=null;PendingClose=null; }
    }
    internal void TrackTranslationRetry(RpgTranslationSession translation)
    { feedback="";retryTranslation=translation;PendingClose=null; }
    private string blockedReason="";
    internal string TranslationBlockedReason
    {
        get=>blockedReason;
        set{blockedReason=value;LoaderLog=null;}
    }
    internal string? LoaderLog {get;private set;}
    internal void ConnectionFailed(Exception error,string cancelled)
    {
        TranslationBlockedReason=error switch {
            OperationCanceledException=>cancelled,
            UnityLoaderStartupException loader=>loader.Message,
            EmbeddedCompatibilityException incompatible=>UiOperationText.Error(incompatible),
            _=>SafeDiagnosticOutput.ExceptionSummary(error)};
        if(error is UnityLoaderStartupException problem)
        {
            LoaderLog=problem.LogName;
            AppLog.Write("unity-session",SafeDiagnosticOutput.ExceptionSummary(error));
        }
        Feedback=TranslationBlockedReason;
    }
    internal string ModificationEndedReason { get; set; } = "";
    internal bool LaunchedWithoutBridge { get; set; }
    internal bool TranslationRuntimePending { get; set; }
    internal GameLaunchTiming? Timing { get; private set; }
    private GameLaunchTiming? bareTiming,translatedTiming;
    internal string LaunchTimingText=>Timing?.Describe(Timing.Bare?translatedTiming:Timing.Translated?bareTiming:null)??"";
    internal string? OrdinarySteamId { get; private set; }
    internal bool LaunchedViaSteam { get; private set; }
    internal GameLaunchMode LaunchMode { get; private set; }
    internal FusionGameProcessState Process { get; private set; } = FusionGameProcessState.Unknown;
    internal DateTime LaunchPendingUntil { get; private set; }
    internal bool LaunchPending => DateTime.UtcNow < LaunchPendingUntil;
    internal int Revision { get; private set; }
    internal string? AppliedProfileId { get; private set; }
    internal string? AppliedProfileName { get; private set; }
    internal string? AppliedSettingsIdentity { get; private set; }
    internal GameWorkspaceSession(GameInfo game) => Game = game;

    internal void Launched(GameLaunchMode mode, string? profileId,string? profileName=null,string? settingsIdentity=null,long? startedAt=null,bool bare=false,bool viaSteam=false,string? ordinarySteamId=null)
    {
        Timing=startedAt.HasValue?new GameLaunchTiming(startedAt.Value,mode,bare):null;
        if(bare)bareTiming=Timing;
        else if(mode==GameLaunchMode.Translation)translatedTiming=Timing;
        Revision++;
        LaunchMode = mode;
        OrdinarySteamId=mode==GameLaunchMode.Ordinary?ordinarySteamId:null;
        LaunchedViaSteam=mode==GameLaunchMode.Translation&&viaSteam||OrdinarySteamId!=null;
        AppliedProfileId = profileId;
        AppliedProfileName=profileName;AppliedSettingsIdentity=settingsIdentity;
        TranslationRequested = false;
        TranslationBlockedReason = "";
        LaunchedWithoutBridge = false;
        LaunchPendingUntil = DateTime.UtcNow.AddSeconds(15);
        Process = FusionGameProcessState.Unknown;
        Feedback = "已发起启动，正在等待运行检测。";
    }

    internal void Observe(FusionGameProcessState process)
    {
        var previous=Process;
        Process = process;
        if(process==FusionGameProcessState.Stopped)PendingClose=null;
        if(previous==FusionGameProcessState.Running&&process==FusionGameProcessState.Stopped&&!Busy)Feedback="";
        if (process == FusionGameProcessState.Running) LaunchPendingUntil = default;
        if (process == FusionGameProcessState.Stopped && !LaunchPending)
        {
            LaunchMode = GameLaunchMode.Unknown;
            LaunchedViaSteam=false;
            OrdinarySteamId=null;
            AppliedProfileId = null;
            AppliedProfileName=null;AppliedSettingsIdentity=null;
            if (Feedback == "已发起启动，正在等待运行检测。") Feedback = "未检测到游戏运行，可以重试启动。";
        }
        else if (process == FusionGameProcessState.Running && Feedback == "已发起启动，正在等待运行检测。") Feedback = "";
    }
    internal void LaunchExited(){TranslationRuntimePending=false;LaunchPendingUntil=default;Observe(FusionGameProcessState.Stopped);}
}

internal sealed class GameWorkspaceSessions
{
    private readonly Dictionary<string, GameWorkspaceSession> sessions = new(StringComparer.OrdinalIgnoreCase);
    internal GameWorkspaceSession Get(GameInfo game)
    {
        var path = RecentGameStore.Normalize(game.ExePath);
        if (!sessions.TryGetValue(path, out var session)) sessions[path] = session = new(game);
        session.Game = game;
        return session;
    }
    internal GameWorkspaceSession? Find(string path) => sessions.GetValueOrDefault(RecentGameStore.Normalize(path));
    internal GameWorkspaceSession[] Snapshot() => sessions.Values.ToArray();
}

internal sealed partial class FusionConfiguration
{
    internal static string GameProfileKey(string path) => RecentGameStore.Normalize(path).ToUpperInvariant()+(TranslationRoute.GenericTest(path)?"|GENERIC-TEST":"");
    private bool HasGameProfileSetup()=>State.Profiles.Any(pair=>!FreeTranslationProfiles.IsBuiltIn(pair.Key)&&HasSavedConnection(pair.Key));
    private bool HasSavedConnection(string id)=>State.Profiles.TryGetValue(id,out var profile)&&
        (ApiConnectionPolicy.IsConfigured(profile)||State.ProfileInfo.GetValueOrDefault(id) is {Draft:false} &&
         !string.IsNullOrWhiteSpace(profile.Model)&&Uri.TryCreate(profile.ApiUrl,UriKind.Absolute,out _));
    internal string GameProfileId(string path)
    {
        var selected=State.GameProfiles.GetValueOrDefault(GameProfileKey(path)) ?? GameRelocation.Former(path).Select(p=>State.GameProfiles.GetValueOrDefault(GameProfileKey(p))).FirstOrDefault(x=>x!=null) ?? State.GameProfiles.GetValueOrDefault(GameProfileKey(TranslationGameLocation.Origin(path))) ?? SelectedId(true);
        if(FreeTranslationProfiles.IsBuiltIn(selected)||HasSavedConnection(selected))return selected;
        // A materialized built-in must not turn the empty initial draft into a usable custom profile.
        if(!HasGameProfileSetup())
            return FreeTranslationProfiles.IsBuiltIn(SelectedId(true))?SelectedId(true):FreeTranslationProfiles.GoogleId;
        return selected;
    }
    internal void PinGameProfile(string path)
    {
        var key = GameProfileKey(path);
        if (!State.GameProfiles.ContainsKey(key))
        {
            string id=GameProfileId(path);
            Change(next=>{FreeTranslationProfiles.Materialize(next,id);next.GameProfiles[key]=id;});
        }
    }
    internal void SelectGameProfile(string path, string id)
    {
        if (!FreeTranslationProfiles.IsBuiltIn(id) && !State.Profiles.ContainsKey(id)) throw new InvalidOperationException("方案已不存在，请重新选择。");
        Change(next => { FreeTranslationProfiles.Materialize(next, id); next.GameProfiles[GameProfileKey(path)] = id; });
    }
    internal ApiSettings GameSettings(ApiSettings basis, string path)
    {
        var id=GameProfileId(path);
        var profile=FreeTranslationProfiles.IsBuiltIn(id)?FreeTranslationProfiles.Create(id):State.Profiles.GetValueOrDefault(id);
        if (profile is null) throw new InvalidOperationException("此游戏的翻译方案已不存在，请重新选择。");
        var result = ApiSettingsSnapshot.Copy(basis);
        ApplyConnection(result, profile);
        State.TranslationContent!.ApplyTo(result);
        var content=GameOverrides(path);
        result.CharacterGenderEnhancementEnabled=content.Gender??result.CharacterGenderEnhancementEnabled;
        result.ChoiceContextEnabled=content.Choices??result.ChoiceContextEnabled;
        result.CharacterGenderEnhancementEpoch=CharacterGenderEnhancementPolicy.ForGame(path,result.CharacterGenderEnhancementEnabled);
        return result;
    }
    internal GameContentOverrides GameOverrides(string path)=>State.GameContent.GetValueOrDefault(GameProfileKey(path))??
        GameRelocation.Former(path).Select(p=>State.GameContent.GetValueOrDefault(GameProfileKey(p))).FirstOrDefault(x=>x!=null)??new();
    internal void SaveGameOverrides(string path,GameContentOverrides overrides)
    {
        var key=GameProfileKey(path);
        Change(next=>{if(overrides==new GameContentOverrides()&&GameRelocation.Former(path).Length==0)next.GameContent.Remove(key);else next.GameContent[key]=overrides;});
    }
    internal void SetTranslationHelpExpanded(bool value)=>Change(next=>next.TranslationHelpExpanded=value);
    internal void RequireGameReady(string path)
    {
        var profile = GameSettings(new ApiSettings(),path);
        var missing = Missing(profile);
        if (missing.Count > 0) throw new InvalidOperationException("翻译方案尚缺：" + string.Join("、", missing) + "。请先编辑方案。");
    }
}
