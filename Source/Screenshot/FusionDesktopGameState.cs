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
            result=result with{Action=GameComponentSafety.RetryLabel,ActionHint=GameComponentSafety.BlockedHint};
        if(LibraryComponentInventory.HasCrashHint(game))
            return result with {ActionHint=LibraryComponentInventory.CrashHint};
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
            // Many adapters report the same stamp for every clean installation.
            // A cached DesktopGameState also carries the previous executable path.
            string embeddedStamp=string.Join('|',"embedded",game.ExePath,game.AdapterId,EmbeddedGameAdapters.InspectionStamp(game));
            if(!force&&desktopStamp==embeddedStamp&&desktopState is not null)return desktopState with{Game=game,Process=process};
            bool embeddedInstalled=IsInstalled(game);desktopStamp=embeddedStamp;
            bool oldComponent=EmbeddedGameAdapters.HasTransferred(game);
            return desktopState=new(game,HasRecord(game),embeddedInstalled,embeddedInstalled?LibraryDisplayText.Engine(game.Engine)+" 翻译组件":oldComponent?"旧版翻译组件":"未安装翻译组件",embeddedInstalled||oldComponent?"更新翻译组件":"安装翻译组件",null,game.Details,process,"从软件启动后可随时开关翻译；已有译文优先显示，未译文本继续后台处理。");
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
            bool transferred=!recorded&&RpgMakerDataAdapter.HasTransferred(game.ExePath);
            desktopStamp=stamp;
            return desktopState=new(game,recorded,installed,installed?"RPG 连接组件":recorded?"安装需核对":transferred?"旧版翻译组件":"未安装翻译组件",
                installed||transferred?"更新翻译组件":"安装翻译组件",null,game.Details,process,"翻译和修改可分别开启。");
        }
        if(game.AdapterId=="renpy")
        {
            bool installed=IsInstalled(game);
            bool transferred=!installed&&RenpyGameAdapter.HasTransferred(game.ExePath);
            return new(game,HasRecord(game),installed,installed?"Ren’Py 翻译组件":transferred?"旧版翻译组件":"未安装翻译组件",
                installed||transferred?"更新翻译组件":"安装翻译组件",null,game.Details,process,"普通启动保持翻译关闭；游戏连接后，可在游玩时开启翻译。");
        }
        return new(game,HasRecord(game),false,"此游戏尚无配套适配","安装翻译组件",null,game.Details,process,"未登记此构建的内嵌适配，可单独启动游戏。");
    }
}

public sealed partial class MainForm
{
    private bool _gameQueryRunning,_gameQueryPending,_gameForceQuery,_gameDetecting;
    private int _gameQueryEpoch,_gameSelectionEpoch;
    private DesktopGameState? _desktopGameState;
    private string? _gamePlanIdentity;
    private string _gameQueryError="";
    private DateTime _launchFeedbackUntil;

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
        CancelSelectedMedia(preserveArtwork:true);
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
            var artwork=(displayRecord is not null)?await LoadLibraryArtworkAsync(store,displayRecord):null;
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
            {if(displayRecord is not null)ApplyLibraryDetail(displayRecord,artwork,null);else{_libraryArtworkSource=null;_libraryArtworkRecord=null;GameChineseNameText="";GameNoteText="";}}
            if(IsDisposed||selection!=_gameSelectionEpoch||token.IsCancellationRequested)return;
            _gameSessions.Get(game);PopulateProfiles();RefreshFusionChrome();
            GameTitleText=game.Name;SetGameBadgeText(TranslationPresentation(game).Badge);
            SetGameInfoText(LibraryDisplayText.Engine(game.Engine)+" · "+game.Architecture+"\n"+game.Details);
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
            SetGameInfoText(LibraryDisplayText.Engine(state.Game.Engine)+" · "+state.Game.Architecture+"\n"+state.Game.Details);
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
        GameDetail.Badge.Text=text;
    }
    private void RenderGameState()
    {
        if(_gameDetecting){GameDetail.SelectionPending=true;NotifyNativeGameDetailChanged();return;}
        {RenderNativeGameState();return;}
    }
}

