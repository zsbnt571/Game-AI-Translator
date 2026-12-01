using System.Diagnostics;
using System.Text;

namespace ScreenshotTranslationUiTester;

internal sealed record DesktopGameState(GameInfo Game,bool HasRecord,bool Installed,string Plugin,string Action,
    bool? ConfigurationMatches,string Detail,FusionGameProcessState Process,string ActionHint);

// Detection describes an adapter candidate; it does not prove that this game's
// current process has accepted the translation bridge. Keep these facts distinct.
internal sealed record GameTranslationPresentation(string Badge,string Font,string Rendering,bool CanToggle,
    bool Blocked,bool PendingVerification,bool OrdinaryLaunch=false)
{
    internal const string OrdinaryLaunchHint="本次为普通启动，翻译未开启。请保存并退出游戏，再点击“翻译并启动”。";
    internal static GameTranslationPresentation Resolve(GameInfo? game,bool connected,string? blockedReason,bool ordinaryLaunch=false,bool connecting=false)
    {
        bool supported=GameCapabilities.EmbeddedTranslation(game);
        if(connected&&supported)
            return new("组件已连接",game?.AdapterId=="wolf"?"保持游戏字号，缺字自动补齐":game?.AdapterId=="renpy"?"保持游戏字号":"跟随游戏原有字体","游戏文字内替换",true,false,false);
        if(connecting&&supported)
            return new(GameTranslationActivation.ConnectingTitle,"接入后确认","接入后确认",false,false,false);
        if(!string.IsNullOrWhiteSpace(blockedReason))
            return new("翻译未接入","未接入，暂不可用","翻译未接入",false,true,false);
        if(supported&&ordinaryLaunch)
            return new("翻译未开启","翻译开启后可用","翻译未开启",false,false,false,true);
        if(game?.Support==SupportLevel.Candidate)
            return new("待接入验证","接入后确认","接入后确认",false,false,true);
        return new(game?.Support==SupportLevel.Supported?"已有适配":"暂不支持内嵌翻译",
            supported?"由游戏适配自动控制":"当前游戏尚无内嵌适配",supported?"内嵌替换":"适配后可用",false,false,false);
    }
}

internal sealed partial class FusionAdapterInstaller
{
    // Invoked only by the desktop's single-flight background query. Cache keys
    // include all carried files, the ledger and config; actions always revalidate.
    private string? desktopStamp;
    private DesktopGameState? desktopState;
    private string? detectionStamp;
    private GameInfo? detectedGame;
    private static string DetectionStamp(GameInfo game)
    {
        var root=Path.GetDirectoryName(game.ExePath)!;
        var data=game.DataDirectory??Path.Combine(root,Path.GetFileNameWithoutExtension(game.ExePath)+"_Data");
        var paths=new[]{game.ExePath,Path.Combine(root,"Data","BasicData","Game.dat"),Path.Combine(root,"Data.wolf"),Path.Combine(root,"Game.ini"),
            Path.Combine(root,"package.json"),Path.Combine(root,"www","package.json"),Path.Combine(root,"data","System.json"),Path.Combine(root,"www","data","System.json"),
            Path.Combine(root,"UnityPlayer.dll"),Path.Combine(root,"GameAssembly.dll"),
            Path.Combine(root,"MonoBleedingEdge","EmbedRuntime","mono-2.0-bdwgc.dll"),
            Path.Combine(data,"app.info"),Path.Combine(data,"globalgamemanagers"),Path.Combine(data,"data.unity3d"),
            Path.Combine(data,"Managed","Assembly-CSharp.dll"),Path.Combine(data,"Managed","Game.dll"),
            Path.Combine(data,"Managed","Unity.TextMeshPro.dll"),Path.Combine(data,"Managed","mscorlib.dll"),
            Path.Combine(data,"Mono","mono.dll"),Path.Combine(data,"Mono","EmbedRuntime","mono.dll")};
        var stamp=new StringBuilder(game.ExePath).Append('|').Append(Directory.GetLastWriteTimeUtc(root).Ticks);
        foreach(var path in paths){var f=new FileInfo(path);stamp.Append('|').Append(f.Exists?f.Length:-1).Append(':').Append(f.Exists?f.LastWriteTimeUtc.Ticks:0);}
        return stamp.ToString();
    }
    private readonly object selectionCacheGate=new();
    private readonly Dictionary<string,(GameInfo Game,string Stamp)> selectionCache=new(StringComparer.OrdinalIgnoreCase);
    internal (GameInfo Game,string Stamp) DetectDesktopSelection(string path,RecentGame? libraryRecord=null)
    {
        path=RecentGameStore.Normalize(path);
        if(!File.Exists(path)&&libraryRecord is not null&&StringComparer.OrdinalIgnoreCase.Equals(path,libraryRecord.ExePath))
            return (LibraryGameAvailability.Unavailable(path,libraryRecord.Name),"missing|"+path);
        (GameInfo Game,string Stamp) previous;
        lock(selectionCacheGate)selectionCache.TryGetValue(path,out previous);
        if(previous.Game is not null&&DetectionStamp(previous.Game)==previous.Stamp)return previous;
        var game=GameDetector.Detect(path);var current=(game,DetectionStamp(game));
        lock(selectionCacheGate){if(selectionCache.Count>=64&&!selectionCache.ContainsKey(path))selectionCache.Remove(selectionCache.Keys.First());selectionCache[path]=current;}
        return current;
    }
    internal DesktopGameState InspectDesktop(GameInfo game,ApiSettings settings,string key,bool force,string? selectionStamp=null)
    {
        var result=InspectDesktopCore(game,settings,key,force,selectionStamp);
        if(File.Exists(game.ExePath)&&GameCapabilities.EmbeddedTranslation(result.Game)&&GameComponentSafety.Inspect(result.Game).State.Evidence.Length>0)
            return result with{Action=GameComponentSafety.RetryLabel,ActionHint=GameComponentSafety.BlockedHint};
        return result;
    }
    private DesktopGameState InspectDesktopCore(GameInfo game,ApiSettings settings,string key,bool force,string? selectionStamp)
    {
        if(!File.Exists(game.ExePath))return LibraryGameAvailability.State(game);
        var detection=DetectionStamp(game);
        if(selectionStamp==detection){detectedGame=game;detectionStamp=detection;}
        if(detection!=detectionStamp||detectedGame is null)
        {detectedGame=GameDetector.Detect(game.ExePath);detectionStamp=DetectionStamp(detectedGame);force=true;}
        game=detectedGame;
        var process=ProcessState(game);
        if(EmbeddedGameAdapters.Handles(game))
        {
            string embeddedStamp="embedded|"+EmbeddedGameAdapters.InspectionStamp(game);
            if(!force&&desktopStamp==embeddedStamp&&desktopState is not null)return desktopState with{Process=process};
            bool embeddedInstalled=IsInstalled(game);desktopStamp=embeddedStamp;
            return desktopState=new(game,HasRecord(game),embeddedInstalled,embeddedInstalled?game.Engine+" 翻译组件":"未安装翻译组件",embeddedInstalled?"更新翻译组件":"安装翻译组件",null,game.Details,process,"从软件启动后可随时开关翻译；已有译文优先显示，未译文本继续后台处理。");
        }
        if(game.AdapterId is "rpg-maker-mv" or "rpg-maker-mz")
        {
            string root=Path.GetDirectoryName(game.ExePath)!;
            string record=Path.Combine(RpgMakerDataAdapter.Storage(game.ExePath),"install.json");
            string stamp=string.Join('|',detection,File.GetLastWriteTimeUtc(record).Ticks,
                File.GetLastWriteTimeUtc(Path.Combine(root,RpgMakerDataAdapter.ScriptName)).Ticks,
                File.GetLastWriteTimeUtc(Path.Combine(root,"www",RpgMakerDataAdapter.ScriptName)).Ticks);
            if(!force&&desktopStamp==stamp&&desktopState!=null)return desktopState with{Process=process};
            bool installed=false;bool recorded=File.Exists(record);
            if(recorded)
            {
                try {installed=RpgMakerDataAdapter.Installed(game.ExePath);}
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
                { /* Keep ordinary launch available if the adapter journal cannot be verified. */ }
            }
            desktopStamp=stamp;
            return desktopState=new(game,recorded,installed,installed?"RPG 连接组件":recorded?"安装需核对":"未安装翻译组件",
                installed?"更新翻译组件":"安装翻译组件",null,game.Details,process,"翻译和修改可分别开启。");
        }
        if(game.AdapterId=="renpy")
        {
            bool installed=IsInstalled(game);
            return new(game,HasRecord(game),installed,installed?"Ren’Py 翻译组件":"未安装翻译组件",
                installed?"更新翻译组件":"安装翻译组件",null,game.Details,process,"普通启动保持翻译关闭；游戏连接后，可在游玩时开启翻译。");
        }
        return new(game,HasRecord(game),false,"此游戏尚无配套适配","安装翻译组件",null,game.Details,process,"未登记此构建的内嵌适配，可单独启动游戏。");
    }
}

public sealed partial class MainForm
{
    private bool _gameQueryRunning,_gameQueryPending,_gameForceQuery,_gameDetecting;
    private int _gameQueryEpoch,_gameSelectionEpoch;
    private DesktopGameState? _desktopGameState;
    private readonly Label _gameTitle=WpfWorkspace.Enabled ? null! : new(){AutoSize=true};
    private readonly Label _gameConfiguration=WpfWorkspace.Enabled ? null! : new(){AutoSize=true};
    private readonly Label _gameActionHint=WpfWorkspace.Enabled ? null! : new(){AutoSize=true};
    private readonly Label _gameQueryDetails=WpfWorkspace.Enabled ? null! : new(){AutoSize=true};
    private readonly Label _gameSelectionHint=WpfWorkspace.Enabled ? null! : new(){AutoSize=true,Text="选择游戏主程序，也可拖入 EXE。"};
    private Button? _chooseGameButton;
    private string? _gamePlanIdentity;
    private string _gameQueryError="";
    private DateTime _launchFeedbackUntil;
    private readonly Label _gameFeedback=WpfWorkspace.Enabled ? null! : new(){AutoSize=true};

    private void InvalidateGameState()
    {
        // Keep the last coherent observation while rechecking it. Actions still
        // revalidate the process/files; a background query is not an operation.
        _gameQueryEpoch++;_gameForceQuery=true;_gameQueryError="";
        RenderGameState();RefreshGameState();
    }
    private string? _selectedDetectionStamp;
    private string? _pendingGamePath;
    private readonly SemaphoreSlim _selectionDetectionGate=new(1,1);
    private readonly SemaphoreSlim _desktopInspectionGate=new(1,1);
    private Task _selectGameTask=Task.CompletedTask;
    private async void SelectFusionGame(string path,string? relinkId=null,bool recordSelection=true) => await SelectFusionGameAsync(path,relinkId,recordSelection);
    private Task SelectFusionGameAsync(string path,string? relinkId=null,bool recordSelection=true)
    {
        if(relinkId is null&&_gameDetecting&&SameGame(path,_pendingGamePath))return _selectGameTask;
        if(relinkId is null&&!_gameDetecting&&SameGame(path,_selectedGame?.ExePath)&&File.Exists(path)!=LibraryGameAvailability.Missing(_selectedGame)){RenderGameState();return Task.CompletedTask;}
        return _selectGameTask=SelectFusionGameCoreAsync(path,relinkId,recordSelection);
    }
    private async Task SelectFusionGameCoreAsync(string path,string? relinkId,bool recordSelection)
    {
        try{path=RecentGameStore.Normalize(path);}catch(Exception ex){ShowFusionError(ex);return;}
        if(_gameDetecting&&StringComparer.OrdinalIgnoreCase.Equals(path,_pendingGamePath))return;
        _pendingGamePath=path;
        CancelSelectedMedia(preserveArtwork:WpfWorkspace.Enabled);
        var token=_mediaSelectionCancellation!.Token;
        var selection=++_gameSelectionEpoch;_gameQueryEpoch++;_gameDetecting=true;RenderGameState();
        try
        {
            var store=await RecentStore();
            var displayRecord=store.Find(path);
            await _selectionDetectionGate.WaitAsync(token);
            (GameInfo Game,string Stamp) detected;
            try{detected=await Task.Run(()=>_adapter.DetectDesktopSelection(path,displayRecord),token);}
            finally{_selectionDetectionGate.Release();}
            token.ThrowIfCancellationRequested();
            var game=detected.Game;
            game=game with{Name=displayRecord is not null&&(LibraryGameAvailability.Missing(game)||displayRecord.NameSource is "window" or "manual")?displayRecord.Name:GameWindowNames.Fallback(game.ExePath,game.DataDirectory)};
            var artwork=WpfWorkspace.Enabled&&displayRecord is not null?await LoadLibraryArtworkAsync(store,displayRecord):null;
            if(IsDisposed||Disposing||selection!=_gameSelectionEpoch||token.IsCancellationRequested)return;
            // Resolve this game's settings without changing the visible game.
            // Detection, artwork and process/plugin state publish together.
            var settings=ApiSettingsSnapshot.Copy(_fusion!.GameSettings(UiSettings,game.ExePath));
            var key=_fusion.State.EmbeddedToggleKey;
            DesktopGameState inspected;
            await _desktopInspectionGate.WaitAsync(token);
            try{inspected=await Task.Run(()=>_adapter.InspectDesktop(game,settings,key,false,detected.Stamp),token);}
            finally{_desktopInspectionGate.Release();}
            if(IsDisposed||Disposing||selection!=_gameSelectionEpoch||token.IsCancellationRequested)return;
            game=inspected.Game with{Name=game.Name};
            _fusion!.PinGameProfile(game.ExePath);
            _selectedDetectionStamp=null;_selectedGame=game;_desktopGameState=inspected with{Game=game};_gameQueryError="";
            _gameForceQuery=false;_gamePlanIdentity=FusionConfiguration.EditIdentity(settings)+"|"+key;GamePathText=game.ExePath;
            // Commit identity and decoded artwork in the same dispatcher turn.
            // Keep the previous coherent page visible while detection/decode run.
            if(WpfWorkspace.Enabled){if(displayRecord is not null)ApplyLibraryDetail(displayRecord,artwork,null);else{_libraryArtworkSource=null;_libraryArtworkRecord=null;GameChineseNameText="";GameNoteText="";}}
            else if(displayRecord is not null)await RefreshLibraryDetailAsync(store,displayRecord);
            if(IsDisposed||selection!=_gameSelectionEpoch||token.IsCancellationRequested)return;
            _gameSessions.Get(game);PopulateProfiles();RefreshFusionChrome();
            GameTitleText=game.Name;SetGameBadgeText(TranslationPresentation(game).Badge);
            SetGameInfoText(game.Engine+" · "+game.Architecture+"\n"+game.Details);
            if(_fusion!.State.LastGame!=game.ExePath)_fusion.Change(next=>next.LastGame=game.ExePath);
            _gameOperationResult=_gameSessions.Get(game).Feedback;_launchFeedbackUntil=default;
            _rememberSelectedTask=RememberSelectedGameAsync(game,selection,relinkId,recordSelection);
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            if(IsDisposed||selection!=_gameSelectionEpoch)return;
            _gameOperationResult="未更换游戏："+SafeDiagnosticOutput.ExceptionSummary(ex);ShowFusionError(ex);
            if(_selectedGame is { } previous)_rememberSelectedTask=RememberSelectedGameAsync(previous,selection,null,false);
        }
        finally
        {
            if(!IsDisposed&&selection==_gameSelectionEpoch){_pendingGamePath=null;_gameDetecting=false;RenderGameState();}
        }
    }
    private async void RefreshGameState()
    {
        if(!_desktopReady||IsDisposed||_gameActionRunning||_gameDetecting)return;
        if(_selectedGame is not { } game){RenderGameState();return;}
        if(_gameQueryRunning){_gameQueryPending=true;return;}
        _gameQueryRunning=true;_gameQueryPending=false;var epoch=_gameQueryEpoch;
        var settings=ApiSettingsSnapshot.Copy(EmbeddedSettings);var key=_fusion!.State.EmbeddedToggleKey;
        var selectionStamp=_selectedDetectionStamp;_selectedDetectionStamp=null;
        var force=_gameForceQuery;_gameForceQuery=false;
        try
        {
            DesktopGameState state;
            await _desktopInspectionGate.WaitAsync();
            try{state=await Task.Run(()=>_adapter.InspectDesktop(game,settings,key,force,selectionStamp));}
            finally{_desktopInspectionGate.Release();}
            if(IsDisposed||Disposing||epoch!=_gameQueryEpoch||_selectedGame!=game||_gameActionRunning)return;
            state=state with{Game=state.Game with{Name=game.Name}};
            _desktopGameState=state;_selectedGame=state.Game;_gameQueryError="";
            GameTitleText=state.Game.Name;SetGameBadgeText(TranslationPresentation(state.Game).Badge);
            SetGameInfoText(state.Game.Engine+" · "+state.Game.Architecture+"\n"+state.Game.Details);
            RenderGameState();
        }
        catch(Exception ex)
        {
            if(!IsDisposed&&epoch==_gameQueryEpoch){_desktopGameState=null;_gameQueryError="状态核对失败："+SafeDiagnosticOutput.ExceptionSummary(ex);RenderGameState();}
        }
        finally
        {
            _gameQueryRunning=false;
            if(!IsDisposed&&(_gameQueryPending||epoch!=_gameQueryEpoch)){_gameQueryPending=false;RefreshGameState();}
        }
    }
    private void SetGameBadgeText(string text)
    {
        if(WpfWorkspace.Enabled) GameDetail.Badge.Text=text;
        else SetLabelText(_gameBadge,text);
    }
    private void RenderGameState()
    {
        if(WpfWorkspace.Enabled&&_gameDetecting){GameDetail.SelectionPending=true;NotifyNativeGameDetailChanged();return;}
        if(WpfWorkspace.Enabled){RenderNativeGameState();return;}
        if(_installGameButton is null)return;
        var game=_selectedGame;var s=_desktopGameState;
        var supported=game?.Engine=="Unity Mono"&&game.Support is SupportLevel.Supported or SupportLevel.Candidate;
        var stopped=s?.Process==FusionGameProcessState.Stopped;
        var busy=_gameActionRunning||_gameDetecting;
        _chooseGameButton!.Enabled=true;_chooseGameButton.Text=game is null?"选择游戏":"更换游戏";
        _gameSelectionHint.Visible=game is null;
        _folderButton.Enabled=game is not null&&!busy;_coverButton.Enabled=game is not null&&!busy;_saveGameButton.Enabled=game is not null&&!busy;
        _recentButton.Enabled=!_gameActionRunning&&!_recentOpening;
        _gamePath.Visible=_gameBadge.Visible=_folderButton.Visible=_coverButton.Visible=_saveGameButton.Visible=game is not null;
        _installGameButton.Visible=game is not null;
        if(_gameSessionPage is null)_launchGameButton!.Visible=game is not null;
        _restoreGameButton!.Visible=s?.HasRecord==true;
        _gameConfiguration.Visible=game is not null;
        if(_gameSessionPage is null)_installGameButton.Enabled=supported&&stopped&&!busy;
        _installGameButton.Text=s?.Action??"安装翻译组件";
        _installGameButton.FlatAppearance.BorderSize=1;
        if(_gameSessionPage is null)_launchGameButton!.Enabled=supported&&stopped&&!busy;
        if(_gameSessionPage is null&&_plainLaunchButton is not null){_plainLaunchButton.Enabled=game is not null&&stopped&&!busy;_plainLaunchButton.Visible=true;}
        if(_gameSessionPage is null)_restoreGameButton!.Enabled=s?.HasRecord==true&&stopped&&!busy;
        var status=game is null?"尚未选择游戏":s is null?"正在核对插件与配置…":(s.Installed?"已安装":s.HasRecord?"安装需核对":"未安装")+" · "+(s.Process switch{
            FusionGameProcessState.Stopped=>"未检测到运行",FusionGameProcessState.Running=>"游戏运行中",_=>"同名进程路径无法确认，暂不能安装、启动或恢复"});
        if(_gameDetecting)status="正在识别游戏…";else if(_gameActionRunning)status="正在处理，请稍候…";
        if(_launchFeedbackUntil!=default&&(DateTime.UtcNow>=_launchFeedbackUntil||s?.Process==FusionGameProcessState.Running)){_gameOperationResult=game is null?"":_gameSessions.Get(game).Feedback;_launchFeedbackUntil=default;}
        SetGameFeedbackText(_gameOperationResult);_gameFeedback.Visible=_gameOperationResult.Length>0;
        if(_gameQueryError.Length>0)status+="\n"+_gameQueryError;
        SetGameFileStatusText(status);
        SetGameConfigurationText(s?.ConfigurationMatches switch{
            true=>"方案已写入 · 运行时加载尚未确认。",
            false=>"有更改待应用 · 写入后在游戏下次启动时生效。",
            _=>game is null?"方案保存在软件中，选择游戏后可应用。":"方案保存在软件中；游戏配置尚未确认。"});
        SetGameQueryText(s is not null?"实际插件："+s.Plugin+"\n"+s.Detail:"尚无完整核对结果。");
        var hint=s?.ActionHint??"";
        var missing=_desktopReady?FusionConfiguration.Missing(EmbeddedSettings):new List<string>();
        if(missing.Count>0)
        {
            hint+=(hint.Length>0?"\n":"")+"方案尚缺："+string.Join("、",missing)+"。请在“编辑”中补全后应用。";
            if(_gameSessionPage is null){_installGameButton.Enabled=false;_launchGameButton!.Enabled=false;}
        }
        SetGameHintText(hint);_gameActionHint.Visible=hint.Length>0;
        RenderGameSessionState();
    }
}

