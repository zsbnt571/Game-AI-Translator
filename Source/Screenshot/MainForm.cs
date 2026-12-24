using System.Runtime.InteropServices;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm : DesktopApplicationController, IWin32Window
{
    IntPtr IWin32Window.Handle => _wpfWindow is { } window && new System.Windows.Interop.WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero ? handle : Handle;
    private enum BindingCaptureState { Idle, Arming, Capturing }
    private const int HotKeyId = 0x4741;
    private InputActionId? _activeBindingAction;private BindingCaptureState _bindingCaptureState;private readonly List<string> _bindingCaptureDiagnostics=[];
    private ApiSettings _translationOptions = new();
    private readonly OcrService _ocrService = new();
    private readonly TranslationService _translationService = new();
    private readonly OcrRuntimeManager _ocrRuntimeManager;
    private readonly VisionRuntimeManager _visionRuntimeManager;
    private readonly SessionServices _session;
    private readonly ScreenCaptureCoordinator _screenCaptureCoordinator=new();
    private readonly List<PreviewForm> _previews = [];
    private readonly string _settingsPath;
    private readonly bool _allowLegacyMigration;
    private readonly CaptureFlashDiagnosticOptions _captureDiagnostics;
    private CaptureOverlay? _captureOverlay;
    private PreviewForm? _prewarmedPreview;
    private bool _hotKeyRegistered;
    private readonly GlobalHotKeyHost _hotKeyHost,_cancelHotKeyHost,_toggleHotKeyHost;
    private readonly DesktopInputRuntime _inputRuntime = new();

    private bool _captureOpen;
    private bool _settingsLoadCompleted;
    private bool _settingsLoadSucceeded;
    private bool _settingsDirty;
    private bool _applyingSettings;
    private string _currentMainPage="";
    private string _lastNavigationEvent="startup",_lastThemeEvent="startup",_lastSettingsSaveEvent="startup";
    private FormWindowState _lastObservedWindowState=FormWindowState.Normal;
    private int _historyThumbnailSide;
    private int _historyThumbnailDecodeCount;
    private readonly NotifyIcon _trayIcon=new(){Icon=AppBranding.CreateIcon(SystemInformation.SmallIconSize),Text="截图翻译器",Visible=!AppDataPaths.IsDataRootVerification};
    private bool _trueExit;

    public MainForm(string? settingsPath = null) :
        this(settingsPath, new(CaptureFlashDiagnosticMode.Full, false, false))
    {
    }

    internal MainForm(string? settingsPath, CaptureFlashDiagnosticOptions captureDiagnostics)
    {
        // Build all logical-pixel controls before the initial DPI layout runs.
        // Otherwise early Font/size changes consume scaling while the form is empty.
        SuspendLayout();
        _profileDraft.DraftChanged += ProfileEdited;
        _desktopDraft.Changed += DesktopDraftEdited;
        _contentDraft.DraftChanged += TranslationContentEdited;
        _captureDiagnostics = captureDiagnostics;
        _settingsPath = ConfigurationManager.ResolveSettingsPath(settingsPath);
        _session=new SessionServices(Path.Combine(Path.GetDirectoryName(_settingsPath)!,"history"));
        _allowLegacyMigration = !AppDataPaths.HasExplicitRoot && string.IsNullOrWhiteSpace(settingsPath)
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConfigurationManager.TestConfigEnvironmentVariable));
        _ocrRuntimeManager = new OcrRuntimeManager(AppContext.BaseDirectory, _ocrService);
        _visionRuntimeManager=new VisionRuntimeManager(AppContext.BaseDirectory);
        _hotKeyHost=new GlobalHotKeyHost(HotKeyId,()=>{if(!IsDisposed)BeginInvoke(BeginCapture);});
        _cancelHotKeyHost=new GlobalHotKeyHost(HotKeyId+1,()=>{if(!IsDisposed)BeginInvoke(DispatchCancelBindingHotKey);});
        _toggleHotKeyHost=new GlobalHotKeyHost(HotKeyId+2,()=>{if(!IsDisposed)BeginInvoke(ToggleResultsFromBinding);});


        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Text = BuildIdentity.DisplayVersion;
        AppBranding.Apply(this);
        FormBorderStyle = FormBorderStyle.None;
        Padding = new Padding(5);
        ClientSize = new Size(1440, 880);
        MinimumSize = new Size(1120, 740);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(18, 23, 34);
        ForeColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 10F);
        _fusion = new FusionConfiguration();
        ReviewBackupRetention.Enabled = _fusion.State.ReviewBackupRetentionEnabled;
        BuildFeatureCompleteUi();         BuildTrayMenu();
        // Bind saved settings exactly once, before the first visible frame.
        LoadSettings();DesktopStages.Mark("base-settings-bound");
        LoadFusionUi();
        ApplyDesktopAppearance(_translationOptions);
        Deactivate+=(_,_)=>CancelBindingCapture("WindowDeactivated");
        Resize+=(_,_)=>{var previous=_lastObservedWindowState;_lastObservedWindowState=WindowState;if(previous==FormWindowState.Minimized&&WindowState!=FormWindowState.Minimized)ValidateUiInvariants("MainWindowRestore");};
        AttachSettingsDirtyTracking();
        Shown += async (_, _) =>
        {
            // Let external smoke/automation Shown handlers arm their timers before
            // optional Windows OCR language discovery performs platform work.
            await Task.Yield();
            if(IsDisposed||Disposing)return;
            DesktopStatus="正在准备截图窗口…";
            if (_captureDiagnostics.Mode == CaptureFlashDiagnosticMode.Full)
            {
                _captureOverlay = new CaptureOverlay(reusableLifecycle: true);
                _captureOverlay.PrewarmHandle();
            }
            _desktopReady=true;DesktopStages.Mark("settings-preparation-on-demand");
            if(!string.IsNullOrWhiteSpace(_fusion!.State.LastGame))SelectFusionGame(_fusion.State.LastGame,null,false);
            DesktopStatus="正在准备截图功能…";
            await Task.Yield();
            if(IsDisposed||Disposing)return;
            if(_captureDiagnostics.Mode==CaptureFlashDiagnosticMode.Full&&_prewarmedPreview is null)
            {
                var placeholder=new Bitmap(1,1);placeholder.SetPixel(0,0,Color.Black);
                _prewarmedPreview=new PreviewForm(placeholder,PreviewMode.OcrOnly,CurrentSettings,_ocrService,_translationService,
                    _ocrRuntimeManager,_visionRuntimeManager,_session,SavePreviewPlacement,takeImageOwnership:true);
                _prewarmedPreview.SuppressAutoOcrForE2E();_=_prewarmedPreview.Handle;
            }
            ApplyHotKey(false);
            _ = MediaController;
            if(CursorCaptureStageDump.Enabled)
            {
                DesktopStatus="Cursor Stage Dump R2 已就绪：按说明依次完成 OUTSIDE、A、B。";
                Text += " · CURSOR STAGE DUMP R2";
            }
            else
            {
                await Task.Yield();
                if(IsDisposed||Disposing)return;
                await LoadOcrLanguagesAsync();
                // Fusion: OCR health is checked on demand; navigation does not run inference.
            }
            DesktopStages.Mark("necessary-initialization-completed");
            if (!IsDisposed&&_captureDiagnostics.Enabled) BeginInvoke(BeginCapture);
        };
        ResumeLayout(true);DesktopStages.Mark("main-form-layout-prepared");
        AttachDesktopStages();
    }

    private void BuildTrayMenu()
    {
        var menu=new LocalizedContextMenuStrip();
        menu.Items.Add("打开主界面",null,(_,_)=>RestoreFromTray());
        menu.Items.Add("开始截图",null,(_,_)=>BeginCapture());
        menu.Items.Add("暂停 / 启用快捷键",null,(_,_)=>{if(_inputRuntime.HasConfiguredBindings){RemoveHotKey();DesktopStatus="快捷键已暂停。";}else ApplyHotKey(true);});
        menu.Items.Add("设置",null,(_,_)=>{RestoreFromTray();ShowPage("设置");});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出",null,(_,_)=>ExitApplication());
        _trayIcon.ContextMenuStrip=menu;_trayIcon.DoubleClick+=(_,_)=>RestoreFromTray();
    }
    private void RestoreFromTray(){_hotKeyHost.Log("Tray Restore");RestoreDesktopWindow();}
    internal void RestoreDesktopWindow(bool activate = true)
    {
        if (IsDisposed || Disposing) return;
        ShowInTaskbar = activate; Show(); WindowState = FormWindowState.Normal;
        _trayIcon.Visible = !AppDataPaths.DisableGlobalInput;
        if (activate) { Activate(); BringToFront(); }
    }
    private void ExitApplication(){_trueExit=true;_trayIcon.Visible=false;Close();}

    private ApiSettings UiSettings => ReadNativeUiSettings();

    private void BuildFeatureCompleteUi() => BuildFusionShell();

    private void ShowPage(string name)
    {
        if(name=="历史")name="主页";
        if (WpfFluencyRecorder.Enabled && _currentMainPage != name)
            WpfFluencyRecorder.Navigate(FluencyLocation.From(name, true, WpfSettingsCategory), FluencyAction.PageChange);
        using var uiTiming=UiPerformanceTrace.Measure("main-navigation" );
        if(name=="设置"){using var timing=DesktopStages.MeasureOnce("settings-first-entry-prepared");EnsureSettingsCategory(_lastSettingsCategory);}
        if(_currentMainPage=="设置"&&name!="设置"&&!ConfirmSettingsLeave())return;
        if(name=="AI工具"&&_currentMainPage!=name&&!ConfirmAiExperimentalEntry())return;
        CancelBindingCapture();
        _lastNavigationEvent=$"{DateTimeOffset.Now:O} NavigationClick:{name}";
        {
            if(!IsNativePage(name))throw new ArgumentOutOfRangeException(nameof(name),name,"Unknown main page");
            _currentMainPage=name;
            if(name=="主页")RefreshHistory();if(name=="内嵌翻译")RefreshGameState();
            RefreshFusionChrome();RecordPageLocation();return;
        }
    }

    private void ToggleTheme()
    {
            _lastThemeEvent=$"{DateTimeOffset.Now:O} QuickThemeToggle";
            NativeSetTheme(AppearanceThemeProfiles.ActiveMode(CurrentSettings) == ApplicationThemeMode.Night ? ApplicationThemeMode.Day : ApplicationThemeMode.Night);     }

    private bool ValidatePageHost(string expected,string trigger="Manual")
    {
        return IsNativePage(expected) && _currentMainPage == expected;
    }

    private void ValidateUiInvariants(string trigger){if(IsDisposed||Disposing)return;if(!string.IsNullOrWhiteSpace(_currentMainPage))ValidatePageHost(_currentMainPage,trigger);}

    private void RefreshHistory()=>_=RefreshGalleryAsync();
    private int ResolveHistoryThumbnailSide()=>CurrentSettings.HistoryThumbnailSize switch{HistoryThumbnailSize.Small=>96,HistoryThumbnailSize.Large=>220,_=>150};

    private PreviewForm OpenHistoryItem(SessionHistoryItem item)
    {
        AppLog.Write("history",$"HISTORY_ENTRY_CLICK timestamp={item.Timestamp:O} HISTORY_METADATA_LOADED sourcePath={item.SourceImagePath??"BYTES"} SOURCE_IMAGE_EXISTS={(item.SourceImagePath is null||File.Exists(item.SourceImagePath))} SOURCE_IMAGE_FILE_LENGTH={item.OriginalPng.LongLength}");
        Bitmap? image=null;Bitmap? translated=null;
        try
        {
            if(item.OriginalPng.Length==0)
                throw new InvalidOperationException("这条历史记录的原图已缺失，无法重新识别或生成译图。历史译文仍保留；请重新打开原图。");
            AppLog.Write("history","IMAGE_LOAD_START");image=DecodeOwnedBitmap(item.OriginalPng,out var rawFormat);
            if(item.TranslatedImage is not null)translated=DecodeOwnedBitmap(item.TranslatedImage,out _);
            AppLog.Write("history",$"IMAGE_LOAD_COMPLETE IMAGE_WIDTH={image.Width} IMAGE_HEIGHT={image.Height} IMAGE_PIXEL_FORMAT={image.PixelFormat} IMAGE_RAW_FORMAT={rawFormat} IMAGE_OBJECT_HASH={System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(image)}");
            var preview=CreateAndShowPreview(new CaptureResult(image,PreviewMode.OcrOnly),item,translated);image=null;return preview;
        }
        catch(Exception ex){AppLog.Write("history","FIRST_EXCEPTION FIRST_INVALID_STAGE=HISTORY_IMAGE_DECODE_OR_PREVIEW_ASSIGN",ex);throw;}
        finally{image?.Dispose();translated?.Dispose();}
    }

    private static Bitmap DecodeOwnedBitmap(byte[] bytes,out Guid rawFormat)
    {
        using var stream=new MemoryStream(bytes,false);using var decoded=Image.FromStream(stream,true,true);rawFormat=decoded.RawFormat.Guid;
        return new Bitmap(decoded);
    }
    private void TraceBinding(string value){var line=$"{DateTimeOffset.Now:O} {value}";_bindingCaptureDiagnostics.Add(line);AppLog.Write("binding-capture",line);}
    private string CaptureStateDiagnostic()=> $"State={_bindingCaptureState};Active={_activeBindingAction?.ToString()??"NONE"};Committed={"NONE"};Pending=NONE;UiText={"NONE"}";
    private static bool AllMouseButtonsReleased()=>!MouseKeyDown(0x01)&&!MouseKeyDown(0x02)&&!MouseKeyDown(0x04)&&!MouseKeyDown(0x05)&&!MouseKeyDown(0x06);
    private static bool MouseKeyDown(int virtualKey)=>(GetAsyncKeyState(virtualKey)&0x8000)!=0;
    private void CancelBindingCapture(string reason="Cancel"){if(_nativeBindingBounds is not null)_inputRuntime.EndLease();TraceBinding($"CancelCalled Reason={reason} BEFORE={CaptureStateDiagnostic()}");_bindingCaptureState=BindingCaptureState.Idle;_activeBindingAction=null;CancelNativeBinding();TraceBinding($"CancelCompleted Reason={reason} AFTER={CaptureStateDiagnostic()}");}
    private InputBinding BindingForAction(InputActionId action)=>action switch{InputActionId.StartCapture=>_translationOptions.StartCaptureBinding??new(),InputActionId.CancelCapture=>_translationOptions.CancelCaptureBinding??new(),InputActionId.ToggleResults=>_translationOptions.ToggleResultsBinding??new(),InputActionId.PreviewZoomIn=>_translationOptions.PreviewZoomInBinding??new(),InputActionId.PreviewZoomOut=>_translationOptions.PreviewZoomOutBinding??new(),_=>_translationOptions.PreviewResetFitBinding??new()};
    private InputBinding? RuntimeBindingFor(InputActionId action)
    {var value=_inputRuntime.RegisteredBinding(action);return value is null||value.Kind==InputBindingKind.None?null:value;}
    private static bool IsHighRiskGlobalMouseBinding(InputActionId? action,InputBinding binding)=>(action is InputActionId.StartCapture or InputActionId.CancelCapture or InputActionId.ToggleResults)&&binding.Kind==InputBindingKind.MouseButton&&(binding.MouseButton is InputMouseButton.Left or InputMouseButton.Right);
    internal static bool IsModifierTrigger(Keys key)=>key is
        Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or
        Keys.Menu or Keys.LMenu or Keys.RMenu or
        Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or
        Keys.LWin or Keys.RWin;
    private void ShowBindingWarnings(){var entries=new[]{new InputBindingEntry(InputActionId.StartCapture,InputBindingScope.Global,_translationOptions.StartCaptureBinding??new()),new(InputActionId.CancelCapture,InputBindingScope.Global,_translationOptions.CancelCaptureBinding??new()),new(InputActionId.ToggleResults,InputBindingScope.Global,_translationOptions.ToggleResultsBinding??new()),new(InputActionId.PreviewZoomIn,InputBindingScope.PreviewLocal,_translationOptions.PreviewZoomInBinding??new()),new(InputActionId.PreviewZoomOut,InputBindingScope.PreviewLocal,_translationOptions.PreviewZoomOutBinding??new()),new(InputActionId.PreviewResetFit,InputBindingScope.PreviewLocal,_translationOptions.PreviewResetFitBinding??new())};var conflicts=InputBindingConflictDetector.Find(entries);if(conflicts.Count>0){var first=conflicts[0];var binding=entries.First(x=>x.Action==first.First).Binding;DesktopStatus=InputBindingConflictPresenter.Describe(binding,InputActionDisplayName(first.First),InputActionDisplayName(first.Second));}else DesktopStatus=entries.Where(x=>x.Scope==InputBindingScope.Global).Any(x=>InputBindingFormatter.IsRiskyGlobal(x.Binding))?"警告：此绑定可能在日常操作中频繁触发。":"就绪";}
    private static string InputActionDisplayName(InputActionId action)=>action switch{InputActionId.StartCapture=>"截图翻译",InputActionId.CancelCapture=>"取消截图",InputActionId.ToggleResults=>"切换结果",InputActionId.PreviewZoomIn=>"Preview 放大",InputActionId.PreviewZoomOut=>"Preview 缩小",_=>"Preview 适应窗口"};
    private void OpenFolder(string path) { try { Directory.CreateDirectory(path); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch (Exception ex) { DesktopStatus = ex.Message; } }


    private async Task LoadOcrLanguagesAsync()
    {
        try
        {
            var languages = await _ocrService.GetAvailableLanguagesAsync();
            if(IsDisposed||Disposing)return;
            // Guard only the synchronous binding, so edits made while discovery
            // is pending retain dirty tracking and their current selection.
            var selected = _desktopDraft.Get<string>(nameof(ApiSettings.OcrLanguage));
            var wasApplying = _applyingSettings;_applyingSettings=true;
            try
            {
                _nativeOcrInfo = $"自动/混合模式会合并已安装语言：{string.Join("、", languages)}";
                _wpfWindow?.RefreshWorkspace();
            }
            finally{_applyingSettings=wasApplying;}
        }
        catch (Exception ex) { if(!IsDisposed){_nativeOcrInfo="无法读取 Windows OCR 语言："+ex.Message;_wpfWindow?.RefreshWorkspace();} }
    }

    private void LoadSettings()
    {
        _settingsLoadCompleted = false;
        _settingsLoadSucceeded = false;
        _settingsDirty = false;
        _applyingSettings = true;
        try
        {
            if (!ConfigurationManager.TryLoad(_settingsPath, _allowLegacyMigration,
                    out var settings, out var error))
            {
                DesktopStatus = "配置未加载，关闭窗口不会保存：" + error;
                return;
            }
            ApplySettingsToControls(settings);
            LoadTranslationContentToControls();
            ApplyDesktopAppearance(settings);
            _settingsLoadSucceeded = true;
        }
        finally
        {
            _applyingSettings = false;
            _settingsLoadCompleted = true;
            _settingsDirty = false;
        }
    }

    private void ApplySettingsToControls(ApiSettings settings)
    {
            ConfigurationManager.NormalizeTimeouts(settings);
            _translationOptions = ApiSettingsSnapshot.Copy(settings); _desktopDraft.Load(settings);
            _contentDraft.Load(TranslationContentSettings.From(settings));
            _profileDraft.Load(settings, _profileDraft.Name, resetDisclosure: false);
             UpdateConfigStatus(settings); UpdateTypographyStatus(settings);
            ApplyDesktopAppearance(settings);     }

    private void ApplyAppearanceControls(ApiSettings s){ApplyNativeAppearance(s);}
    private void UpdateTypographyStatus(ApiSettings s){}

    private void AttachSettingsDirtyTracking()
    {
    }

    private void SaveSettings(bool show)
    {
        using var uiTiming=UiPerformanceTrace.Measure("settings-save" );
        RememberPosition(this);
        var selectedCategory=WpfSettingsCategory;
        _lastSettingsSaveEvent=$"{DateTimeOffset.Now:O} SaveSettings";
        try
        {
            if (!show && (!_settingsLoadCompleted || !_settingsLoadSucceeded || !_settingsDirty))
            {
                CaptureFlashDiagnosticLog.Write(
                    $"Settings save skipped loaded={_settingsLoadCompleted} succeeded={_settingsLoadSucceeded} dirty={_settingsDirty}");
                return;
            }
            SaveFusionState();
            var current = CurrentSettings;
            ConfigurationManager.Save(_settingsPath, current);
            SavePendingLibraryAppearance();
            ApplyHotKey(false);
            _translationOptions = ApiSettingsSnapshot.Copy(current);
            _desktopDraft.CompleteAppearance(current);
            _session.ApplyHistoryCleanup(current);ApplyDesktopAppearance(current);RefreshFusionChrome();
            var livePreviews=_previews.Where(x=>!x.IsDisposed&&!x.Disposing).ToList();var active=livePreviews.LastOrDefault(x=>x.ContainsFocus)??livePreviews.LastOrDefault();
            foreach (var preview in livePreviews)
            {preview.ApplyPreviewWindowSettings(current,preview==active);preview.ApplyAppearanceSettings(current);}
            _settingsLoadCompleted = true;
            _settingsLoadSucceeded = true;
            _settingsDirty = false;UpdateSettingsSaveState();
            UpdateConfigStatus(current);
            if(_currentMainPage=="主页")RefreshHistory();
            if (show) DesktopStatus = "设置已保存。截图设置用于新任务；游戏内设置需应用后在下次启动时生效。";
        }
        catch (Exception ex) { _settingsDirty=true; UpdateSettingsSaveState("保存失败，修改仍然保留");if (show) DesktopStatus = "设置保存失败：" + ex.Message; }
        finally{ValidateUiInvariants("SettingsSave");RestorePosition(this);}
    }

    private void UpdateConfigStatus(ApiSettings settings)
    {
        _nativeCredentialStatus = settings.AllowEmptyApiKey && !ApiConnectionPolicy.HasKey(settings)
            ? "API 密钥：无需密钥" : "API Key：" + ConfigurationManager.KeyStatus(settings.ApiKey);
    }

    private void PublishBindingInputLease()
    {
        if (_nativeBindingBounds is { } bounds && _activeBindingAction is { } action && _bindingCaptureState == BindingCaptureState.Capturing)
        {
            _inputRuntime.BeginLease(((IWin32Window)this).Handle, true, bounds(),
                binding => { if (_activeBindingAction == action && ReferenceEquals(_nativeBindingBounds, bounds)) NativeFinishBinding(binding); },
                () => { if (ReferenceEquals(_nativeBindingBounds, bounds)) CancelBindingCapture("NativeLeaseCancelled"); });
            return;
        }
    }
    private void ApplyHotKey(bool sound)
    {
        RemoveHotKey();
        if(_trueExit||IsDisposed||Disposing)return;
        if(AppDataPaths.DisableGlobalInput){_inputRuntime.Disable();DesktopStatus="本次启动已禁用全局快捷键与鼠标监听。";return;}
        var settings=CurrentSettings;
        var binding=settings.StartCaptureBinding??InputBindingDefaults.StartCapture;
        DesktopStatus="正在准备快捷键…";
        _inputRuntime.Configure([
            new(InputActionId.StartCapture,binding,BeginCapture),
            new(InputActionId.CancelCapture,settings.CancelCaptureBinding??InputBindingDefaults.CancelCapture,DispatchCancelBindingHotKey),
            new(InputActionId.ToggleResults,settings.ToggleResultsBinding??InputBindingDefaults.ToggleResults,ToggleResultsFromBinding)
        ],(ready,message)=>{
            if(IsDisposed||Disposing)return;
            _hotKeyRegistered=ready&&binding.Kind==InputBindingKind.Keyboard;
            DesktopStatus=ready?(binding.IsEmpty?"截图快捷键未绑定。":"快捷键已启用："+binding.DisplayName):message;
            if(ready)DesktopStages.Mark("input-listeners-ready");
            else if(sound)System.Media.SystemSounds.Exclamation.Play();
        });
    }
    private void RemoveHotKey()
    {
        _inputRuntime.Disable();
        _cancelHotKeyHost.Unregister();_toggleHotKeyHost.Unregister();
        _hotKeyHost.Unregister();
        _hotKeyRegistered = false;
    }

    internal void DispatchCancelBindingHotKeyForSmoke() => DispatchCancelBindingHotKey();
    private void DispatchCancelBindingHotKey(){if((_nativeBindingBounds is not null)&&_bindingCaptureState!=BindingCaptureState.Idle){TraceBinding($"EscapeHotKey Dispatch=CancelBindingCapture BEFORE={CaptureStateDiagnostic()}");CancelBindingCapture("EscapeGlobalHotKey");return;}TraceBinding("EscapeHotKey Dispatch=RuntimeCancelCapture");CancelCaptureFromBinding();}
    private void CancelCaptureFromBinding(){if(_captureOpen)_captureOverlay?.CancelFromBinding();}
    private void ToggleResultsFromBinding(){var live=_previews.Where(x=>!x.IsDisposed).ToArray();if(live.Length==0)return;var hide=live.Any(x=>x.Visible);foreach(var preview in live){if(hide)preview.Hide();else{preview.Show();preview.Activate();}}}

    private async void BeginCapture()
    {
        if (_captureOpen) return;
        if(CursorCaptureStageDump.Enabled&&!CursorCaptureStageDump.TryBeginRun(out var dumpError))
        {
            DesktopStatus=dumpError;
            return;
        }
        TemporaryCaptureVisibility? captureVisibility = null;
        RealExeE2ETrace.BeginHotkey();
        RealExeE2ETrace.Mark("T1 CaptureRequested");
        _captureOpen = true;
        var captureRequestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        CaptureFlashDiagnosticLog.Write("BeginCapture enter");
        var screenOverlays=_manualScreenSessions.Values.Select(s=>s.Overlay).ToArray();
        try
        {
            foreach(var screen in screenOverlays)screen.HoldForScreenshot();
            if (_captureDiagnostics.Mode == CaptureFlashDiagnosticMode.CaptureOnly)
            {
                CaptureFlashDiagnosticLog.Write("CopyFromScreen begin; MainForm remains visible");
                using var bitmap = CaptureOverlay.CaptureVirtualScreenForDiagnostic(SystemInformation.VirtualScreen);
                CaptureFlashDiagnosticLog.Write($"CopyFromScreen end size={bitmap.Width}x{bitmap.Height}");
                return;
            }
            if (_captureDiagnostics.Mode == CaptureFlashDiagnosticMode.AffinityCapture)
            {
                var applicationWindows = new List<IWin32Window> { this };
                applicationWindows.AddRange(_previews.Where(x => x.Visible && !x.IsDisposed));
                if (!TemporaryWindowCaptureExclusion.TryBegin(
                        applicationWindows, out var diagnosticExclusion, out var diagnosticError))
                {
                    DesktopStatus = $"AffinityCapture临时排除失败：{diagnosticError}";
                    return;
                }
                try
                {
                    NativeMethods.DwmFlush();
                    CaptureFlashDiagnosticLog.Write("Affinity CopyFromScreen begin; all application windows remain visible");
                    using var bitmap = CaptureOverlay.CaptureVirtualScreenForDiagnostic(SystemInformation.VirtualScreen);
                    var path = CaptureFlashDiagnosticLog.CreateArtifactPath("wda-exclude-capture.png");
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    CaptureFlashDiagnosticLog.Write($"Affinity CopyFromScreen end size={bitmap.Width}x{bitmap.Height} artifact={path}");
                }
                finally
                {
                    diagnosticExclusion!.Restore();
                }
                return;
            }
            if (_captureDiagnostics.Mode == CaptureFlashDiagnosticMode.HideCapture)
            {
                CaptureFlashDiagnosticLog.Write("MainForm.Hide begin");
                Hide();
                CaptureFlashDiagnosticLog.Write("MainForm.Hide end; DwmFlush begin");
                NativeMethods.DwmFlush();
                CaptureFlashDiagnosticLog.Write("DwmFlush end; CopyFromScreen begin");
                using var bitmap = CaptureOverlay.CaptureVirtualScreenForDiagnostic(SystemInformation.VirtualScreen);
                CaptureFlashDiagnosticLog.Write($"CopyFromScreen end size={bitmap.Width}x{bitmap.Height}");
                return;
            }

            CaptureOverlay overlay;
            if (_captureDiagnostics.Mode == CaptureFlashDiagnosticMode.OverlayOnly)
            {
                var bounds = SystemInformation.VirtualScreen;
                CaptureFlashDiagnosticLog.Write("Static bitmap preparation begin; no CopyFromScreen; MainForm remains visible");
                using var bitmap = CaptureFlashDiagnosticLog.CreateStaticDesktop(bounds);
                CaptureFlashDiagnosticLog.Write("Static bitmap preparation end; Overlay construction begin");
                overlay = new CaptureOverlay(bounds, bitmap,
                    _captureDiagnostics.NoActivate, _captureDiagnostics.NoShade);
            }
            else
            {
                overlay = _captureOverlay ??= new CaptureOverlay(reusableLifecycle: true);
                overlay.PrewarmHandle();
                var captureSettings = CurrentSettings;
                var visiblePreviews = _previews.Where(x => x.Visible && !x.IsDisposed).ToArray();
                if (!TemporaryCaptureVisibility.TryBegin(this, visiblePreviews,
                        captureSettings.HideMainWindowDuringCapture,
                        captureSettings.HidePreviewWindowsDuringCapture,
                        out captureVisibility, out var exclusionError))
                {
                    DesktopStatus = $"无法临时排除本程序窗口，本次截图已取消：{exclusionError}";
                    CaptureFlashDiagnosticLog.Write("Full capture aborted because temporary WDA exclusion failed");
                    return;
                }
                RealExeE2ETrace.Mark("T2 AppWindowsHidden");

                Exception? captureError = null;
                try
                {
                    CaptureFlashDiagnosticLog.Write("CopyFromScreen begin");
                    var cursor=SystemCursorCaptureAudit.Snapshot();
                    CaptureFlashDiagnosticLog.Write($"CAPTURE_START CURSOR_SCREEN_X={cursor.Position.X} CURSOR_SCREEN_Y={cursor.Position.Y} CURSOR_VISIBLE_STATE={cursor.Visible} CURSOR_HIDE_REQUESTED=NO CURSOR_HIDE_RESULT=NOT_APPLICABLE {cursor.Result}");
                    var captured=await _screenCaptureCoordinator.CaptureAsync(SystemInformation.VirtualScreen,captureRequestedAt);
                    CaptureFlashDiagnosticLog.Write($"RAW_CAPTURE_CREATED backend={captured.Metrics.CaptureBackend} RAW_CAPTURE_CURSOR_PRESENT=UNKNOWN(pixel gate required)");
                    if(CursorCaptureStageDump.Enabled)
                    {
                        CursorCaptureStageDump.RecordAutoCapture(captured,SystemInformation.VirtualScreen,cursor);
                        await CursorCaptureStageDump.CaptureForcedBackendsAsync(SystemInformation.VirtualScreen,captureRequestedAt);
                    }
                    try{overlay.PrepareReusableCapture(captured.Bitmap,captureRequestedAt);RealExeE2ETrace.SetCaptureMetrics(captured.Metrics);}
                    catch{captured.Bitmap.Dispose();throw;}
                    RealExeE2ETrace.Mark("T3 ScreenBitmapCaptured");
                    CaptureFlashDiagnosticLog.Write("FROZEN_BITMAP_CREATED FROZEN_CURSOR_PRESENT=UNKNOWN(pixel gate required) CopyFromScreen end; FrozenBitmap ready");
                }
                catch (Exception ex)
                {
                    captureError = ex;
                    CaptureFlashDiagnosticLog.Write($"CopyFromScreen failed type={ex.GetType().FullName} message={ex.Message}");
                }
                if (captureError is not null)
                {
                    DesktopStatus = $"屏幕冻结失败：{captureError.Message}";
                    overlay.ReleaseReusableCapture();
                    return;
                }

                CaptureFlashDiagnosticLog.Write("Capture visibility retained until CaptureOverlay lifecycle ends");
                CaptureFlashDiagnosticLog.Write("Reusable Overlay capture preparation end");
            }

            overlay.ToolbarPlacement = CurrentSettings.CaptureToolbarPlacement;
            if(CursorCaptureStageDump.Enabled&&CursorCaptureStageDump.TryGetSurfaceTarget(out var targetRect))
                overlay.SetSelectionForRealE2ETest(targetRect);

            if (_captureDiagnostics.NoActivate)
            {
                CaptureFlashDiagnosticLog.Write("Overlay.Show without activation begin");
                overlay.FormClosed += (_, _) =>
                {
                    CaptureFlashDiagnosticLog.Write("Non-activating Overlay.FormClosed; dispose");
                    overlay.Dispose();
                };
                overlay.ShowNoActivateForDiagnostic();
                CaptureFlashDiagnosticLog.Write("Overlay.Show without activation end");
                return;
            }

            var reusableOverlay = ReferenceEquals(overlay, _captureOverlay);
            EventHandler overlayVisible=(_,_)=>
            {
                RealExeE2ETrace.Mark("T_OVERLAY_VISIBLE");
                var mainWindowVisibleWhileCaptureOverlayActive=Visible;
                TranslationService.DiagnosticLog($"MainWindowVisibleWhileCaptureOverlayActive={mainWindowVisibleWhileCaptureOverlayActive}");
                System.Diagnostics.Debug.Assert(!mainWindowVisibleWhileCaptureOverlayActive,
                    "MainWindow must remain hidden while the capture overlay is active.");
            };
            EventHandler inputLeaseVisibility=(_,_)=>{
                if(overlay.Visible)_inputRuntime.BeginLease(overlay.Handle,false,Rectangle.Empty,_=>{},()=>overlay.CancelFromBinding());
                else _inputRuntime.EndLease();
            };
            overlay.VisibleChanged+=inputLeaseVisibility;
            overlay.Shown+=overlayVisible;
            try
            {
                CaptureFlashDiagnosticLog.Write("Overlay.ShowDialog begin");
            if (overlay.ShowDialog() == DialogResult.OK && overlay.Result is not null)
            {
                var result = overlay.Result;
                if(CursorCaptureStageDump.Enabled)CursorCaptureStageDump.RecordPreviewSource(result.Image);
                // The Preview takes exclusive ownership of result.Image.  Make the
                // deferred clipboard payload before that transfer so clipboard
                // encoding can never race the Preview's OCR isolation clone.
                Bitmap? clipboardImage=CloneCaptureForDeferredClipboard(result.Image);
                try
                {
                    CreateAndShowPreview(result);
                    var isolatedClipboardImage=clipboardImage;
                    clipboardImage=null;
                    BeginInvoke(new Action(()=>
                    {
                        using(isolatedClipboardImage)
                        {
                            try{ClipboardHelper.SetImage(isolatedClipboardImage);ToastNotifier.Show("已复制到剪贴板");}
                            catch(Exception ex){AppLog.Write("clipboard","Deferred screenshot copy failed",ex);}
                        }
                    }));
                }
                finally{clipboardImage?.Dispose();}
                if(!result.ImageOwnershipTransferred)result.Image.Dispose();
            }
                CaptureFlashDiagnosticLog.Write("Overlay.ShowDialog end");
            }
            finally
            {
                _inputRuntime.EndLease();overlay.VisibleChanged-=inputLeaseVisibility;
                overlay.Shown-=overlayVisible;
                overlay.ResultPrepared = null;
                if (reusableOverlay) overlay.ReleaseReusableCapture();
                else overlay.Dispose();
            }
        }
        catch (Exception ex) when (_captureDiagnostics.Enabled)
        {
            CaptureFlashDiagnosticLog.Write($"ERROR type={ex.GetType().FullName} message={ex.Message}");
            DesktopStatus = $"截图闪屏诊断失败：{ex.GetType().Name}。请查看 logs。";
        }
        finally
        {
            foreach(var screen in screenOverlays)screen.ReleaseScreenshot();
            if (captureVisibility is not null)
            {
                CaptureFlashDiagnosticLog.Write("CaptureOverlay lifecycle ended; capture visibility restore begin");
                captureVisibility.Restore();
                CaptureFlashDiagnosticLog.Write($"Capture visibility restore end success={captureVisibility.RestoreSucceeded}");
                if (!captureVisibility.RestoreSucceeded)
                    DesktopStatus = $"恢复窗口捕获状态失败：{captureVisibility.RestoreError}";
            }
            if (_captureDiagnostics.Mode == CaptureFlashDiagnosticMode.HideCapture && !Visible)
            {
                CaptureFlashDiagnosticLog.Write("MainForm.Show begin");
                Show();
                CaptureFlashDiagnosticLog.Write("MainForm.Show end");
            }
            _inputRuntime.EndLease();
            _captureOpen = false;
            CaptureFlashDiagnosticLog.Write("BeginCapture exit");
        }
    }

    private PreviewForm CreateAndShowPreview(CaptureResult result,SessionHistoryItem? historyItem=null,Bitmap? historyTranslatedImage=null)
    {
        RealExeE2ETrace.Mark("T_PREVIEW_CREATE_BEGIN");
        var ownership=System.Diagnostics.Stopwatch.StartNew();
        var preview=_prewarmedPreview;
        if(preview is not null)
        {
            _prewarmedPreview=null;preview.ApplyTranslationSettings(CurrentSettings);preview.ApplyAppearanceSettings(CurrentSettings);preview.AdoptCapturedImage(result.Image,result.Mode);
        }
        else preview = new PreviewForm(result.Image, result.Mode, CurrentSettings,
            new OcrService(), new TranslationService(), _ocrRuntimeManager, _visionRuntimeManager, _session, SavePreviewPlacement, takeImageOwnership:true);
        preview.NextBackgroundDevice=()=>CurrentSettings.BackgroundComputeDevice;
        preview.NextBackgroundTreatment=()=>CurrentSettings.BackgroundTreatment;
        preview.NextOcrLoad=()=>CurrentSettings.OcrLoad;
        result.ImageOwnershipTransferred=true;
        if(historyItem is not null)preview.RestoreHistoryState(historyItem.SourceText??historyItem.SourceSummary,
            historyItem.TranslationText??historyItem.TranslationSummary,historyTranslatedImage,historyItem.CoreSnapshot);
        ownership.Stop();PostConfirmPerformanceTrace.Write("PreviewOwnershipAssign",new{Resolution=$"{result.Image.Width}x{result.Image.Height}",ThreadId=Environment.CurrentManagedThreadId,DurationMs=ownership.Elapsed.TotalMilliseconds});
        RealExeE2ETrace.Mark("T_PREVIEW_CREATE_END");
        RealExeE2ETrace.Mark("T5 PreviewCreated");
        _previews.Add(preview);
        preview.HandleCreated += Preview_InputHandleCreated;
        preview.FormClosed += Preview_FormClosed;
        preview.ReSelectRequested += Preview_ReSelectRequested;
        preview.SelfCaptureRequested += Preview_SelfCaptureRequested;
        preview.AppearanceSettingsChanged += Preview_AppearanceSettingsChanged;
        try
        {
            _ = preview.Handle;
            PublishPreviewInputProtection();
            CaptureFlashDiagnosticLog.Write("PreviewForm.Show begin");
            var previewShowAudit=System.Diagnostics.Stopwatch.StartNew();
            WindowStateGuard.ShowPreviewWithoutRestoringMain(this, preview);
            previewShowAudit.Stop();PostConfirmPerformanceTrace.Write("PreviewShow",new{PreviewShowMs=previewShowAudit.Elapsed.TotalMilliseconds});
            RealExeE2ETrace.Mark("T6 PreviewFirstVisible");
            CaptureFlashDiagnosticLog.Write("PreviewForm.Show end");
            return preview;
        }
        catch
        {
            preview.HandleCreated -= Preview_InputHandleCreated;
            preview.FormClosed -= Preview_FormClosed;
            preview.ReSelectRequested -= Preview_ReSelectRequested;
            preview.SelfCaptureRequested -= Preview_SelfCaptureRequested;
            preview.AppearanceSettingsChanged -= Preview_AppearanceSettingsChanged;
            _previews.Remove(preview);
            PublishPreviewInputProtection();
            preview.Dispose();
            throw;
        }
    }

    internal static Bitmap CloneCaptureForDeferredClipboard(Bitmap capturedImage)=>new(capturedImage);

    private void SavePreviewPlacement(PreviewWindowPlacement placement)
    {
        if(_translationOptions.PreviewWindowSizingMode!=PreviewWindowSizingMode.FollowPrevious)return;
        _translationOptions.HasPreviewWindowPlacement = true;
        _translationOptions.PreviewWindowX = placement.X;
        _translationOptions.PreviewWindowY = placement.Y;
        _translationOptions.PreviewWindowWidth = placement.Width;
        _translationOptions.PreviewWindowHeight = placement.Height;
        _translationOptions.PreviewWindowMaximized = placement.Maximized;
        _translationOptions.LastPreviewWidth=placement.Width;_translationOptions.LastPreviewHeight=placement.Height;
        _translationOptions.HasLastUserPreviewBounds=true;
        _translationOptions.LastUserPreviewX=placement.X;_translationOptions.LastUserPreviewY=placement.Y;
        _translationOptions.LastUserPreviewWidth=placement.Width;_translationOptions.LastUserPreviewHeight=placement.Height;
        _translationOptions.LastUserPreviewMaximized=placement.Maximized;
        try { ConfigurationManager.Save(_settingsPath, CurrentSettings); }
        catch (Exception ex) { AppLog.Write("preview-window", "Unable to persist preview placement", ex); }
    }

    private void Preview_AppearanceSettingsChanged(ApiSettings settings)
    {
        _translationOptions=ApiSettingsSnapshot.Copy(settings);_applyingSettings=true;_desktopDraft.Set(nameof(ApiSettings.PreviewTextPanelVisible),settings.PreviewTextPanelVisible);_applyingSettings=false;ApplyAppearanceControls(settings);FontSettingsPolicy.ApplyUi(this,_translationOptions);
        _lastThemeEvent=$"{DateTimeOffset.Now:O} PreviewAppearanceChanged";
        try{ConfigurationManager.Save(_settingsPath,CurrentSettings);}catch(Exception ex){AppLog.Write("appearance","Unable to save appearance settings",ex);}
        var livePreviews=_previews.Where(x=>!x.IsDisposed).ToList();var active=livePreviews.LastOrDefault(x=>x.ContainsFocus)??livePreviews.LastOrDefault();foreach(var preview in livePreviews){preview.ApplyPreviewWindowSettings(_translationOptions,preview==active);preview.ApplyAppearanceSettings(_translationOptions);}ValidateUiInvariants("AppearanceRefresh");
    }
    internal void RestoreFromExternalLaunch(){if(IsDisposed)return;_hotKeyHost.Log("Single Instance Activate");RestoreDesktopWindow();}
    internal static readonly string[] MainPageNamesForSmoke=["主页","历史","设置"];
    internal bool NavigateForSmoke(string name){ShowPage(name);return ValidatePageHost(name);}
    internal string CurrentMainPageForSmoke=>_currentMainPage;
    internal void SaveSettingsForSmoke()=>SaveSettings(true);
    internal PreviewForm OpenPreviewForSmoke(Bitmap image)=>CreateAndShowPreview(new CaptureResult(image,PreviewMode.OcrOnly));
    internal PreviewForm OpenHistoryItemForSmoke(SessionHistoryItem item)=>OpenHistoryItem(item);
    internal void SeedHistoryForSmoke(int count)
    {
        for(var i=0;i<count;i++){using var image=new Bitmap(320+i,180);using var g=Graphics.FromImage(image);g.Clear(Color.FromArgb((i*31)%255,(i*53)%255,(i*79)%255));g.DrawString($"history-{i}",SystemFonts.DefaultFont,Brushes.White,8,8);_session.AddHistory(image,OcrEngineKind.Rapid,$"source-{i}",$"translation-{i}","zh",new ApiSettings{HistoryLimit=Math.Max(20,count),HistoryCleanupByCount=true});}RefreshHistory();
    }
    internal bool HotKeyLifetimeValidForSmoke=>_hotKeyRegistered&&_hotKeyHost.Registered&&_hotKeyHost.RegistrationHandle!=IntPtr.Zero;
    internal bool TrayIconPresentForSmoke=>_trayIcon.Visible;
    internal string RuntimeBindingForSmoke(InputActionId action)=>RuntimeBindingFor(action)?.DisplayName??"NONE";
    internal void TrayHideForSmoke(){_hotKeyHost.Log("Tray Hide Smoke");Hide();ShowInTaskbar=false;_trayIcon.Visible=true;}
    internal void TrayRestoreForSmoke()=>RestoreFromTray();
    internal VisionRuntimeManager SharedVisionForSmoke=>_visionRuntimeManager;

    internal Dictionary<string, object?> VerifyDataRootServicesForSmoke(bool readback)
    {
        if(!AppDataPaths.IsDataRootVerification || !AppDataPaths.DisableGlobalInput)
            throw new InvalidOperationException("Hidden data-root verification was not selected.");
        LoadSettings();
        if(!_settingsLoadSucceeded)throw new InvalidOperationException("The GUI did not load isolated settings.");
        ApplyHotKey(false);
        if(_hotKeyRegistered || _inputRuntime.KeyboardInstalled || _inputRuntime.MouseInstalled || _trayIcon.Visible)
            throw new InvalidOperationException("Hidden verification unexpectedly installed global input or a tray icon.");
        if(CurrentSettings.ApiKey.Length != 0)throw new InvalidOperationException("Verification refuses credentials.");
        if(!readback)
        {
            ConfigurationManager.Save(_settingsPath,CurrentSettings);
            using var original=new Bitmap(256,96);
            using(var g=Graphics.FromImage(original)){g.Clear(Color.FromArgb(37,51,71));g.DrawString("Data root verification",SystemFonts.DefaultFont,Brushes.White,12,30);}
            using var translated=new Bitmap(original);
            using(var g=Graphics.FromImage(translated)){g.Clear(Color.FromArgb(37,51,71));g.DrawString(UiLanguage.Text("独立数据目录验证"),SystemFonts.DefaultFont,Brushes.White,12,30);}
            _session.AddHistory(original,OcrEngineKind.Rapid,"Data root verification","独立数据目录验证","zh-CN",CurrentSettings,translated);
            using var preview=new PreviewForm(original,PreviewMode.OcrOnly,CurrentSettings,
                _ocrService,_translationService,_ocrRuntimeManager,_visionRuntimeManager,_session);
            preview.SuppressAutoOcrForE2E();
            _=preview.Handle;
            preview.RestoreHistoryState("Data root verification","独立数据目录验证",translated,null);
            preview.SaveDisplayedImageForDataRootVerification(Path.Combine(AppDataPaths.OutputRoot,"data-root-preview.png"));
        }
        var history=_session.SnapshotHistory();
        if(history.Count!=1 || history[0].SourceText!="Data root verification" || history[0].TranslationText!="独立数据目录验证")
            throw new InvalidOperationException("Isolated History round-trip mismatch.");
        if(history.Any(x=>x.SourceImagePath is null || !x.SourceImagePath.StartsWith(AppDataPaths.HistoryRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("History escaped the isolated root.");
        _session.PutOcr("data-root-contract",new OcrEngineResult{EngineRequested=OcrEngineKind.Rapid,EngineActual=OcrEngineKind.Rapid,RawText="data-root",Blocks=[new OcrEngineBlock{Id="DATA-ROOT-OCR",RawText="data-root",BoundingBox=new RectangleF(0,0,40,14)}]});
        if(!_session.TryGetOcr("data-root-contract",out var ocr) || ocr.RawText!="data-root")
            throw new InvalidOperationException("Memory OCR cache round-trip failed.");
        _session.PutTranslation("data-root-contract",new TranslationBatchResult(new(){{"DATA-ROOT","独立目录"}},0,0,[],false));
        if(!_session.TryGetTranslation("data-root-contract",out var translation) || translation.Translations["DATA-ROOT"]!="独立目录")
            throw new InvalidOperationException("Memory translation cache round-trip failed.");
        var ocrCount=_session.OcrCount;var translationCount=_session.TranslationCount;
        _session.ClearCaches();
        if(_session.OcrCount!=0 || _session.TranslationCount!=0)throw new InvalidOperationException("Memory caches failed to clear.");
        AppLog.Write("data-root","MainForm settings, history, preview output and memory cache round-trip completed.");
        TranslationService.DiagnosticLog("Data-root verification uses the production safe diagnostic sink.");
        return new()
        {
            ["SettingsPath"]=_settingsPath,["HistoryRoot"]=AppDataPaths.HistoryRoot,["HistoryCount"]=history.Count,
            ["OutputPath"]=Path.Combine(AppDataPaths.OutputRoot,"data-root-preview.png"),["HandleCreated"]=IsHandleCreated,
            ["Visible"]=Visible,["GlobalKeyboardHook"]=_inputRuntime.KeyboardInstalled,
            ["GlobalMouseHook"]=_inputRuntime.MouseInstalled,["TrayVisible"]=_trayIcon.Visible,
            ["LegacyMigrationAllowed"]=_allowLegacyMigration,["ApiConfigured"]=false,
            ["OcrMemoryCacheHits"]=_session.OcrHits,["TranslationMemoryCacheHits"]=_session.TranslationHits,
            ["OcrMemoryCacheCountBeforeClear"]=ocrCount,["TranslationMemoryCacheCountBeforeClear"]=translationCount,
            ["MemoryCachesCleared"]=_session.OcrCount==0&&_session.TranslationCount==0,
            ["ClipboardTouched"]=false,["PhysicalUiAcceptance"]="MANUAL PENDING"
        };
    }

    internal void ExitForSmoke(){_trueExit=true;Close();}

    private void Preview_InputHandleCreated(object? sender,EventArgs e)=>PublishPreviewInputProtection();
    private void PublishPreviewInputProtection()=>_inputRuntime.ProtectPreviewMouse(
        _previews.Where(x=>!x.IsDisposed&&x.IsHandleCreated).Select(x=>x.Handle).ToArray());
    private void Preview_FormClosed(object? sender, FormClosedEventArgs e)
    {
        if (sender is not PreviewForm preview) return;
        preview.HandleCreated -= Preview_InputHandleCreated;
        preview.FormClosed -= Preview_FormClosed;
        preview.ReSelectRequested -= Preview_ReSelectRequested;
        preview.SelfCaptureRequested -= Preview_SelfCaptureRequested;
        preview.AppearanceSettingsChanged -= Preview_AppearanceSettingsChanged;
        _previews.Remove(preview);
        PublishPreviewInputProtection();
        ValidateUiInvariants("PreviewClose");
    }

    private void Preview_ReSelectRequested(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing) return;
        BeginInvoke(BeginCapture);
    }

    private void Preview_SelfCaptureRequested(PreviewForm sender, Bitmap image)
    {
        try
        {
            if (image.Width <= 0 || image.Height <= 0)
                throw new InvalidDataException("Self Preview bitmap is empty.");
            var preview = CreateAndShowPreview(new CaptureResult(image, PreviewMode.OcrAndTranslate));
            preview.BringToFront();
        }
        finally { image.Dispose(); }
    }

    private bool waitingForTranslationExit,translationExitFinished;
    private async Task FinishTranslationExitAsync(KeyValuePair<string,RpgTranslationSession>[] sessions)
    {
        try { await TranslationSessionShutdown.DrainAsync(sessions); }
        finally
        {
            translationExitFinished=true;
            if(!IsDisposed && IsHandleCreated)BeginInvoke(Close);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CancelBindingCapture();
        base.OnFormClosing(e);
        if (e.Cancel) return;
        if(!_trueExit&&e.CloseReason==CloseReason.UserClosing&&CurrentSettings.CloseMainWindowBehavior==CloseMainWindowBehavior.MinimizeToTray)
        {
            e.Cancel=true;_hotKeyHost.Log("Tray Hide");Hide();ShowInTaskbar=false;_trayIcon.Visible=!AppDataPaths.DisableGlobalInput;
            if(!AppDataPaths.DisableGlobalInput)_trayIcon.ShowBalloonTip(1500,UiLanguage.Text("截图翻译器"),UiLanguage.Text("程序仍在后台运行，截图快捷键继续可用。"),ToolTipIcon.Info);
            return;
        }
        if(!e.Cancel&&!ConfirmSettingsLeave()){e.Cancel=true;_trueExit=false;_trayIcon.Visible=!AppDataPaths.DisableGlobalInput;return;}
        if(_mediaController is { } media && (media.Busy||media.Recording||_mediaClosing))
        { e.Cancel=true;_trueExit=true;_ = FinishMediaBeforeExitAsync();return; }
        if(!translationExitFinished)
        {
            if(waitingForTranslationExit){e.Cancel=true;return;}
            var sessions=_dataSessions.Concat(_embeddedTranslationSessions).Concat(_scriptTranslationSessions)
                .Where(p=>p.Value.Translation is { } t && (t.Enabled||t.TransportLost||t.UnsavedTranslationCount>0))
                .Select(p=>KeyValuePair.Create(p.Key,p.Value.Translation!)).DistinctBy(p=>p.Value).ToArray();
            if(sessions.Length>0)
            {
                e.Cancel=true;_trueExit=true;waitingForTranslationExit=true;
                _=FinishTranslationExitAsync(sessions);
                return;
            }
        }
        _profileTestCancellation?.Cancel();
        if(!e.Cancel)
        {
            _trueExit=true;_trayIcon.Visible=false;RemoveHotKey();_inputRuntime.Disable();
            foreach(var open in Application.OpenForms.Cast<Form>().Where(x=>!x.IsDisposed).ToArray())
                try{open.Close();}catch(Exception ex){AppLog.Write("shutdown","Unable to close child window",ex);}
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_settingsLoadCompleted && _settingsLoadSucceeded && _settingsDirty)
            SaveSettings(false);
        else
            CaptureFlashDiagnosticLog.Write(
                $"OnFormClosed settings save skipped loaded={_settingsLoadCompleted} succeeded={_settingsLoadSucceeded} dirty={_settingsDirty}");
        RemoveHotKey();
        _mediaController?.Dispose();
        _hotKeyHost.Dispose();_cancelHotKeyHost.Dispose();_toggleHotKeyHost.Dispose();
        _inputRuntime.Dispose();

        foreach (var preview in _previews.ToArray()) if(!preview.IsDisposed)preview.Close();
        _captureOverlay?.Dispose();
        _screenCaptureCoordinator.Dispose();
        _prewarmedPreview?.Dispose();
        _captureOverlay = null;
        var workerPid=_ocrRuntimeManager.ActiveWorkerPid;
        var visionWorkerPid=_visionRuntimeManager.ActiveWorkerPid;
        var visionCleanup=Task.Run(async()=>await _visionRuntimeManager.DisposeAsync());
        if(!visionCleanup.Wait(TimeSpan.FromSeconds(5))&&visionWorkerPid is int visionPid)
        {
            try{using var process=System.Diagnostics.Process.GetProcessById(visionPid);process.Kill(true);process.WaitForExit(1500);}
            catch(Exception ex){AppLog.Write("shutdown",$"Vision cleanup fallback pid={visionPid}",ex);}
        }
        var cleanup=Task.Run(async()=>await _ocrRuntimeManager.DisposeAsync());
        if(!cleanup.Wait(TimeSpan.FromSeconds(5))&&workerPid is int pid)
        {
            try{using var process=System.Diagnostics.Process.GetProcessById(pid);process.Kill(true);process.WaitForExit(1500);}
            catch(Exception ex){AppLog.Write("shutdown",$"OCR cleanup fallback pid={pid}",ex);}
        }
        _session.Dispose();
        var trayIcon = _trayIcon.Icon;
        _trayIcon.Dispose();
        trayIcon?.Dispose();
        base.OnFormClosed(e);
    }
}


