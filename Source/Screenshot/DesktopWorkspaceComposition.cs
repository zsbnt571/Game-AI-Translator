namespace ScreenshotTranslationUiTester;

// The application composes existing business services behind feature contracts.
// This boundary contains no copied state and no alternate UI implementation.
public sealed partial class MainForm : ILibraryWorkspaceHost, IGameDetailsHost, INovelWorkspaceHost, IRenpyWorkspaceHost, ISettingsWorkspaceHost, IDesktopSettingsHost, IProfileEditorHost, ITranslationContentHost
{
    ILibraryTagWorkspaceHost ILibraryWorkspaceHost.LibraryTags => this;
    RecentGame[] IDesktopSettingsHost.NativeAppearanceGames => (_recentStoreTask is {IsCompletedSuccessfully:true} loaded?loaded.Result:_librarySubscribedStore)?.SnapshotAll()??[];
    bool ILibraryWorkspaceHost.WpfShowGameNames=>_libraryPreferences.ShowNames;
    bool ILibraryWorkspaceHost.WpfShowCardFrames=>_libraryPreferences.ShowFrames;
    void ILibraryWorkspaceHost.WpfSetShowGameNames(bool value)=>SetLibraryDisplay(0,value);
    void ILibraryWorkspaceHost.WpfSetShowCardFrames(bool value)=>SetLibraryDisplay(1,value);
    bool ILibraryWorkspaceHost.WpfShowGameTags => _libraryPreferences.ShowTags;
    void ILibraryWorkspaceHost.WpfSetShowGameTags(bool value) => SetShowGameTags(value);
    LibraryDisplayTag[] IGameDetailsHost.WpfSessionTags => CurrentGameDisplayTags;
    System.Int32 ILibraryWorkspaceHost.DeviceDpi { get => DeviceDpi; }
    System.Drawing.Font ILibraryWorkspaceHost.Font { get => Font; }
    void ILibraryWorkspaceHost.NativeLibraryPresentation() => NativeLibraryPresentation();
    void ILibraryWorkspaceHost.WpfEditRetention() => WpfEditRetention();
    System.Int32 ILibraryWorkspaceHost.WpfFilterIndex { get => WpfFilterIndex; set => WpfFilterIndex = value; }
    System.String[] ILibraryWorkspaceHost.WpfFilterItems { get => WpfFilterItems; }
    void ILibraryWorkspaceHost.WpfImport() => WpfImport();
    void ILibraryWorkspaceHost.WpfImportMenu() => WpfImportMenu();
    System.Threading.Tasks.Task ILibraryWorkspaceHost.WpfImportPaths(System.String[] files) => WpfImportPaths(files);
    System.String ILibraryWorkspaceHost.WpfLibraryCount { get => WpfLibraryCount; }
    System.String ILibraryWorkspaceHost.WpfLibraryHeading { get => WpfLibraryHeading; }
    System.Boolean ILibraryWorkspaceHost.WpfLibraryHome { get => WpfLibraryHome; }
    System.Windows.FrameworkElement ILibraryWorkspaceHost.WpfLibraryTree { get => WpfLibraryTree; }
    System.Boolean ILibraryWorkspaceHost.WpfListMode { get => WpfListMode; }
    System.Windows.FrameworkElement? ILibraryWorkspaceHost.WpfLowerHeader { get => WpfLowerHeader; set => WpfLowerHeader = value; }
    System.String ILibraryWorkspaceHost.WpfLowerSection { get => WpfLowerSection; }
    System.Windows.FrameworkElement ILibraryWorkspaceHost.WpfMainGrid { get => WpfMainGrid; }
    System.Windows.FrameworkElement ILibraryWorkspaceHost.WpfRecentGrid { get => WpfRecentGrid; }
    System.String ILibraryWorkspaceHost.WpfRetentionText { get => WpfRetentionText; }
    void ILibraryWorkspaceHost.WpfSaveSidebar(System.Int32 width) => WpfSaveSidebar(width);
    System.String ILibraryWorkspaceHost.WpfSearchText { get => WpfSearchText; set => WpfSearchText = value; }
    void ILibraryWorkspaceHost.WpfSectionMenu(System.Boolean upper) => WpfSectionMenu(upper);
    void ILibraryWorkspaceHost.WpfSetLibraryList(System.Boolean list) => WpfSetLibraryList(list);
    System.Boolean ILibraryWorkspaceHost.WpfShowShelf { get => WpfShowShelf; }
    System.Int32 ILibraryWorkspaceHost.WpfSidebarWidth { get => WpfSidebarWidth; }
    event System.Action? ILibraryWorkspaceHost.WpfStatusChanged { add => WpfStatusChanged += value; remove => WpfStatusChanged -= value; }
    System.String ILibraryWorkspaceHost.WpfStatusSource { get => WpfStatusSource; }
    System.String ILibraryWorkspaceHost.WpfStatusText { get => WpfStatusText; }
    System.Windows.FrameworkElement? ILibraryWorkspaceHost.WpfUpperHeader { get => WpfUpperHeader; set => WpfUpperHeader = value; }
    System.String ILibraryWorkspaceHost.WpfUpperSection { get => WpfUpperSection; }
    IGameDetailsHost ILibraryWorkspaceHost.GameDetails => this;
    GameNoteSelection? IGameDetailsHost.NativeGameNotes => _libraryArtworkRecord is {} record&&SameGame(record.ExePath,GamePathText)
        ?new(record.Id,_libraryMetadata?.Get(record.Id).Note??""):null;
    void IGameDetailsHost.NativeGameNotesSaved()=>ScheduleLibraryRefresh();
    ScreenshotTranslationUiTester.GameDetailPresentation IGameDetailsHost.GameDetail { get => GameDetail; }
    ModificationSpeedState IGameDetailsHost.NativeGameSpeedState => NativeGameSpeedState;
    bool IGameDetailsHost.NativeEditionAvailable => NativeEditionAvailable;
    string IGameDetailsHost.DetailReadIdentity(GameDetailAction action)
    {
        if(_selectedGame is not {} game||_fusion is null)return "";
        var settings=_fusion.GameSettings(UiSettings,game.ExePath);
        var mix=action is GameDetailAction.PrepareText or GameDetailAction.MissingText or GameDetailAction.Manage?MixedGameTranslation.Read(game.ExePath).Mix:null;
        var identity=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {settings,mix});
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity));
    }
    Task<WpfDetailTool?> IGameDetailsHost.CreateDetailTool(GameDetailAction action,Action dismiss)=>CreateDetailTool(action,dismiss);
    System.Windows.FrameworkElement? IGameDetailsHost.TakeRpgLaunchButton()=>(nativeRpg??=new(this)).TakeLaunch();
    Task IGameDetailsHost.NativeSetGameSpeed(double rate) => SetIndependentGameSpeedAsync(rate);
    bool IGameDetailsHost.NativeStorySkipVisible => _selectedGame?.AdapterId=="renpy";
    bool IGameDetailsHost.NativeStorySkipEnabled => _selectedGame is {} game&&game.AdapterId=="renpy"&&ModificationAuthorized(game)&&!_independentSpeedBusy.Contains(game.ExePath);
    Task IGameDetailsHost.NativeStorySkip(bool stop) => StorySkipAsync(stop);
    bool IGameDetailsHost.NativeGalleryVisible => _selectedGame is {} game && HasGalleryAdapter(game);
    bool IGameDetailsHost.NativeGalleryEnabled => _selectedGame is {} game && GallerySession(game) is not null;
    bool IGameDetailsHost.NativeGalleryCanStart => _selectedGame is {} game && HasGalleryAdapter(game) && GalleryCanStart(game);
    bool IGameDetailsHost.NativeGalleryRestoreVisible => _selectedGame is {} game && (RpgGallery(game) || game.AdapterId == "godot4");
    Task<string> IGameDetailsHost.NativeSetGallery(bool enabled) => ApplyGameGalleryAsync(enabled);
    DesktopActionState IGameDetailsHost.NativeCommonModificationAction => NativeCommonModificationAction;
    string IGameDetailsHost.NativeCommonModificationStatus => NativeCommonModificationStatus;
    Task IGameDetailsHost.NativeToggleCommonModification() => ToggleCommonModificationAsync();
    System.String IGameDetailsHost.GamePathText { get => GamePathText; }
    System.Boolean IGameDetailsHost.IsDisposed { get => IsDisposed; }
    void IGameDetailsHost.NativeGameAction(ScreenshotTranslationUiTester.GameDetailAction action) => NativeGameAction(action);
    void IGameDetailsHost.NativeGameMenu(System.String menu, System.Windows.FrameworkElement anchor) => NativeGameMenu(menu, anchor);
    string IGameDetailsHost.NativeTranslationTarget => NativeTranslationTarget;
    string IGameDetailsHost.ChoicePreviewIdentity=>_selectedGame is {} game&&_fusion!=null?game.ExePath+"|"+_fusion.GameProfileId(game.ExePath)+"|"+NativeTranslationTarget:"";
    Task<ChoiceRetranslation?> IGameDetailsHost.ChoicePreview(CancellationToken token)
    {
        if(_selectedGame is not {} game)return Task.FromResult<ChoiceRetranslation?>(null);
        var settings=TranslationPlayback(game).Settings;
        return Task.Run(()=>ChoiceRetranslation.Read(game,settings,token),token);
    }
    async Task<bool> IGameDetailsHost.RetranslateChoiceGroups(ChoiceRetranslation preview)
    {
        if(_selectedGame is not {} game||!SameGame(game.ExePath,preview.Exe))return false;
        var settings=TranslationPlayback(game).Settings;
        if(!settings.ChoiceContextEnabled||FusionConfiguration.EditIdentity(settings)!=preview.SettingsIdentity)return false;
        if(AppDialog.Show(this,"按上下文重翻选项",preview.Summary,AppDialogKind.Confirmation)!=DialogResult.Yes)return false;
        try
        {
            var service=new TranslationService();
            var result=await CatalogTranslationPreparation.PrepareWithChoiceRetryAsync(game.ExePath,preview.Catalog,settings,
                async(text,profile,token)=>(await service.TranslatePlainAsync(text,profile,token)).Text,token:_desktopLifetime.Token,
                selectedSourceHashes:preview.Hashes,retryChoices:true);
            _gameSessions.Get(game).Feedback=result.Status;
        }
        catch(Exception error){_gameSessions.Get(game).Feedback=SafeDiagnosticOutput.ExceptionSummary(error);}
        RefreshNativeTranslationPreference();return true;
    }
    bool IGameDetailsHost.ManagementHelp=>_fusion?.State.TranslationHelpExpanded==true;
    void IGameDetailsHost.SetManagementHelp(bool open)=>_fusion?.SetTranslationHelpExpanded(open);
    (bool?,bool) IGameDetailsHost.ManagementPreference(string id)
    {
        var settings=_fusion!.State.TranslationContent!;
        var own=_fusion.GameOverrides(GamePathText);
        return id switch
        {
            "japaneseLocale"=>(own.JapaneseLocale,_selectedGame is {} activeGame&&GameDetail.CanUseJapaneseLocale&&KiriJapaneseLaunch.Suggested(activeGame)),
            "wolfSteam"=>(own.WolfSteamLauncher is {} option&&option==GameDetail.WolfSteamOption,false),
            "gender"=>(own.Gender,settings.CharacterGenderEnhancementEnabled),
            "choices"=>(own.Choices,settings.ChoiceContextEnabled),
            _=>(GameNativeLocalization.FullOverride(GamePathText),settings.TranslateBundledByDefault)
        };
    }
    (bool Supported,int Percent) IGameDetailsHost.DetailFontSize =>
        _selectedGame is {} game && GameCapabilities.EmbeddedTranslation(game) && GameFontSize.Supports(game)?(true,GameFontSize.Read(game.ExePath)):(false,0);
    async Task IGameDetailsHost.SetDetailFontSize(int percent)
    {
        if(_selectedGame is not {} game || !GameCapabilities.EmbeddedTranslation(game) || !GameFontSize.Supports(game))return;
        var session=_gameSessions.Get(game);
        try{
            GameFontSize.Save(game.ExePath,percent);
            if(SelectedTranslationSession() is {} data && data.Connection.Connected)
                await GameFontLive.ApplyAsync(game,data.Connection);
        }catch(Exception error){session.Feedback=SafeDiagnosticOutput.ExceptionSummary(error);}
        RenderGameSessionState();
    }
    async Task IGameDetailsHost.SetManagementPreference(string id,bool? value)
    {
        if(_selectedGame is not {} game||_fusion is null||!GameCapabilities.EmbeddedTranslation(game))return;
        var path=game.ExePath;
        try
        {
            if(id=="japaneseLocale")
            {
                if(!GameDetail.CanUseJapaneseLocale||!KiriJapaneseLaunch.Offer(game,refresh:true))return;
                _fusion.SaveGameOverrides(path,_fusion.GameOverrides(path) with{JapaneseLocale=value});
                RenderGameSessionState();
            }
            else if(id=="wolfSteam")
            {
                if(SteamTranslationLaunch.WolfOption(game) is not {} option||GameDetail.WolfSteamOption!=option)return;
                _fusion.SaveGameOverrides(path,_fusion.GameOverrides(path) with{WolfSteamLauncher=value==true?option:null});
                RenderGameSessionState();
            }
            else if(id=="bundled")GameNativeLocalization.SetFullTranslation(path,value);
            else
            {
                var own=_fusion.GameOverrides(path);
                _fusion.SaveGameOverrides(path,id=="gender"?own with{Gender=value}:own with{Choices=value});
                var message=await ApplyCharacterGenderEnhancementChangeAsync(_fusion.State.TranslationContent!.CharacterGenderEnhancementEnabled);
                if(message.Length>0)if(_gameSessions.Find(path) is {} session)session.Feedback=message;
            }
        }
        catch(Exception error){if(_gameSessions.Find(path) is {} session)session.Feedback=SafeDiagnosticOutput.ExceptionSummary(error);}
        RefreshNativeTranslationPreference();
    }
    System.String IGameDetailsHost.NativeGameProfileSummary { get => NativeGameProfileSummary; }
    System.Windows.FrameworkElement IGameDetailsHost.NativeRpgView { get => NativeRpgView; }
    System.Windows.Controls.ContentControl? IGameDetailsHost.NativeRpgCommonSpeedSlot => (nativeRpg ??= new(this)).CommonSpeedSlot;
    void IGameDetailsHost.NativeSelectWorkspaceProfile(System.Boolean embedded, System.String id) => NativeSelectWorkspaceProfile(embedded, id);
    System.String IGameDetailsHost.NativeWorkspaceProfileId(System.Boolean embedded) => NativeWorkspaceProfileId(embedded);
    ScreenshotTranslationUiTester.WorkspaceProfileChoice[] IGameDetailsHost.NativeWorkspaceProfiles(System.Boolean embedded) => NativeWorkspaceProfiles(embedded);
    event System.Action? IGameDetailsHost.GameDetailChanged { add => GameDetailChanged += value; remove => GameDetailChanged -= value; }
    System.Drawing.Image? IGameDetailsHost.WpfSessionArtwork { get => WpfSessionArtwork; }
    System.Windows.Media.Imaging.BitmapSource? IGameDetailsHost.WpfSessionArtworkSource => WpfSessionArtworkSource;
    bool IGameDetailsHost.LargeDetailCover => _libraryPreferences.LargeDetailCover;
    bool IGameDetailsHost.StackDetailTranslationCards => _libraryPreferences.StackDetailTranslationCards;
    CoverFraming IGameDetailsHost.WpfSessionCoverFrame => WpfSessionCoverFrame;
    Task<bool> IGameDetailsHost.NativeSaveCoverFrame(CoverFraming frame) => NativeSaveCoverFrame(frame);
    System.String IGameDetailsHost.WpfSessionSubtitle { get => WpfSessionSubtitle; }
    System.String IGameDetailsHost.WpfSessionTitle { get => WpfSessionTitle; }
    INovelWorkspaceHost IGameDetailsHost.Novel => this;
    IRenpyWorkspaceHost IGameDetailsHost.Renpy => this;
    ScreenshotTranslationUiTester.NativeNovelWorkspaceState INovelWorkspaceHost.NativeNovel { get => NativeNovel; }
    event System.Action? INovelWorkspaceHost.NativeNovelChanged { add => NativeNovelChanged += value; remove => NativeNovelChanged -= value; }
    System.Threading.Tasks.Task INovelWorkspaceHost.NativeNovelCommand(System.String command) => NativeNovelCommand(command);
    System.Threading.Tasks.Task INovelWorkspaceHost.NativeNovelBatch(System.String operation,System.Collections.Generic.IReadOnlyList<NovelVariableRow> selected,System.String value) => NativeNovelBatch(operation,selected,value);
    System.Threading.Tasks.Task INovelWorkspaceHost.NativeNovelMapVariables(int? map,int eventId,string[] ids) => SelectNativeWolfMapVariables(map,eventId,ids);
    void INovelWorkspaceHost.NativeNovelSearch(System.String text) => NativeNovelSearch(text);
    void INovelWorkspaceHost.NativeNovelSelect(ScreenshotTranslationUiTester.NovelVariableRow? row) => NativeNovelSelect(row);
    void INovelWorkspaceHost.NativeNovelRequestNames(System.Collections.Generic.IEnumerable<NovelVariableRow> rows) => NativeNovelRequestNames(rows);
    void INovelWorkspaceHost.NativeNovelSnapshot(ScreenshotTranslationUiTester.NovelStateRecord? snapshot) => NativeNovelSnapshot(snapshot);
    System.Threading.Tasks.Task INovelWorkspaceHost.NativeNovelSnapshotCommand(System.String command) => NativeNovelSnapshotCommand(command);
    void INovelWorkspaceHost.NativeNovelValue(System.String text) => NativeNovelValue(text);
    ScreenshotTranslationUiTester.NativeRenpyWorkspaceState IRenpyWorkspaceHost.NativeRenpy { get => NativeRenpy; }
    System.Threading.Tasks.Task IRenpyWorkspaceHost.NativeRenpyAction(System.String action) => NativeRenpyAction(action);
    System.Threading.Tasks.Task IRenpyWorkspaceHost.NativeRenpyBoolean(System.Boolean value) => NativeRenpyBoolean(value);
    ScreenshotTranslationUiTester.RenpyEditSession IRenpyWorkspaceHost.NativeRenpyCaptureEdit() => NativeRenpyCaptureEdit();
    event System.Action? IRenpyWorkspaceHost.NativeRenpyChanged { add => NativeRenpyChanged += value; remove => NativeRenpyChanged -= value; }
    void IRenpyWorkspaceHost.NativeRenpyChangedOnly(System.Boolean changed) => NativeRenpyChangedOnly(changed);
    System.Threading.Tasks.Task IRenpyWorkspaceHost.NativeRenpyCommit(ScreenshotTranslationUiTester.RenpyEditSession edit, System.String input) => NativeRenpyCommit(edit, input);
    void IRenpyWorkspaceHost.NativeRenpyScope(System.Int32 scope) => NativeRenpyScope(scope);
    void IRenpyWorkspaceHost.NativeRenpySearch(System.String query) => NativeRenpySearch(query);
    void IRenpyWorkspaceHost.NativeRenpySelect(System.Collections.Generic.IEnumerable<ScreenshotTranslationUiTester.RenpyVariableRow> rows) => NativeRenpySelect(rows);
    void IRenpyWorkspaceHost.NativeRenpySort(System.Int32 column) => NativeRenpySort(column);
    AiToolsController ISettingsWorkspaceHost.CreateAiToolsController() => SharedAiController;
    void ISettingsWorkspaceHost.NativePrepareProfilePage() => NativePrepareProfilePage();
    void ISettingsWorkspaceHost.NativeSaveDesktopSettings() => NativeSaveDesktopSettings();
    bool ISettingsWorkspaceHost.NativeDesktopHasChanges => _settingsDirty;
    void ISettingsWorkspaceHost.NativeDiscardDesktopSettings() => NativeDiscardDesktopSettings();
    System.String ISettingsWorkspaceHost.NativeSettingsDescription(System.Int32 page) => NativeSettingsDescription(page);
    System.Boolean ISettingsWorkspaceHost.NativeSettingsReady { get => NativeSettingsReady; }
    System.String ISettingsWorkspaceHost.NativeSettingsStatus { get => NativeSettingsStatus; }
    event System.Action? ISettingsWorkspaceHost.NativeSettingsStatusChanged { add => NativeSettingsStatusChanged += value; remove => NativeSettingsStatusChanged -= value; }
    void ISettingsWorkspaceHost.WpfSelectSettings(System.Int32 index) => WpfSelectSettings(index);
    System.Int32 ISettingsWorkspaceHost.WpfSettingsCategory { get => WpfSettingsCategory; }
    System.String[] ISettingsWorkspaceHost.WpfSettingsNames { get => WpfSettingsNames; }
    System.Boolean ISettingsWorkspaceHost.WpfSettingsPreparing { get => WpfSettingsPreparing; }
    IDesktopSettingsHost ISettingsWorkspaceHost.DesktopSettings => this;
    IProfileEditorHost ISettingsWorkspaceHost.ProfileEditor => this;
    ITranslationContentHost ISettingsWorkspaceHost.TranslationContent => this;
    ScreenshotTranslationUiTester.DesktopSettingsDraft IDesktopSettingsHost.DesktopDraft { get => DesktopDraft; }
    void IDesktopSettingsHost.NativeBeginBinding(ScreenshotTranslationUiTester.InputActionId action, System.Func<System.Drawing.Rectangle> bounds) => NativeBeginBinding(action, bounds);
    void IDesktopSettingsHost.NativeBeginGameShortcut() => NativeBeginGameShortcut();
    System.String IDesktopSettingsHost.NativeBindingText(ScreenshotTranslationUiTester.InputActionId action) => NativeBindingText(action);
    System.String? IDesktopSettingsHost.NativeChooseStorageLocation() => NativeChooseStorageLocation();
    System.String? IDesktopSettingsHost.NativeChooseAiStorageLocation() => NativeChooseAiStorageLocation147();
    System.String? IDesktopSettingsHost.NativeChooseMigrationSource() => NativeChooseMigrationSource();
    void IDesktopSettingsHost.NativeChooseThemeColor(System.String property) => NativeChooseThemeColor(property);
    System.String IDesktopSettingsHost.NativeCredentialStatus { get => NativeCredentialStatus; }
    ScreenshotTranslationUiTester.InputBinding IDesktopSettingsHost.NativeDefaultBinding(ScreenshotTranslationUiTester.InputActionId action) => NativeDefaultBinding(action);
    System.Boolean IDesktopSettingsHost.NativeDefaultLaunch { get => NativeDefaultLaunch; set => NativeDefaultLaunch = value; }
    ScreenshotTranslationUiTester.ApiSettings IDesktopSettingsHost.NativeDraftSnapshot() => NativeDraftSnapshot();
    System.Threading.Tasks.Task IDesktopSettingsHost.NativeEditLibraryRetention() => NativeEditLibraryRetention();
    System.Threading.Tasks.Task IDesktopSettingsHost.NativeFillLibraryArtwork() => NativeFillLibraryArtwork();
    System.String IDesktopSettingsHost.NativeGameShortcutText { get => NativeGameShortcutText; }
    ScreenshotTranslationUiTester.LibraryPreferences IDesktopSettingsHost.NativeLibraryPreferences { get => NativeLibraryPreferences; }
    System.String IDesktopSettingsHost.NativeOcrLanguages { get => NativeOcrLanguages; }
    void IDesktopSettingsHost.NativeOpenFolder(System.String path) => NativeOpenFolder(path);
    void IDesktopSettingsHost.NativeOpenGameDiagnostics() => NativeOpenGameDiagnostics();
    void IDesktopSettingsHost.NativeOpenModelManager() => NativeOpenModelManager();
    void IDesktopSettingsHost.NativeResetLibraryAppearance() => NativeResetLibraryAppearance();
    int IDesktopSettingsHost.NativeReconnectSeconds=>NativeReconnectSeconds;
    void IDesktopSettingsHost.NativeSetReconnectSeconds(int seconds)=>NativeSetReconnectSeconds(seconds);
    LibraryTitleReport IDesktopSettingsHost.NativeLibraryTitleReport => _libraryTitleReport;
    System.Threading.Tasks.Task IDesktopSettingsHost.NativeRetryLibraryNames() => NativeRetryLibraryNames();
    void IDesktopSettingsHost.NativeSaveLibraryPreferences(ScreenshotTranslationUiTester.LibraryPreferences preferences) => NativeSaveLibraryPreferences(preferences);
    void IDesktopSettingsHost.NativeSetBinding(ScreenshotTranslationUiTester.InputActionId action, ScreenshotTranslationUiTester.InputBinding binding) => NativeSetBinding(action, binding);
    void IDesktopSettingsHost.NativeSetGameShortcut(System.String value) => NativeSetGameShortcut(value);
    void IDesktopSettingsHost.NativeSetTheme(ScreenshotTranslationUiTester.ApplicationThemeMode theme) => NativeSetTheme(theme);
    void IDesktopSettingsHost.NativeSetIconColorMode(ScreenshotTranslationUiTester.UiIconColorMode mode) => NativeSetIconColorMode(mode);
    void IDesktopSettingsHost.NativePreviewIcons() => NativePreviewIcons();
    System.String IDesktopSettingsHost.NativeSettingsDescription(System.Int32 page) => NativeSettingsDescription(page);
    void IDesktopSettingsHost.NativeSettingsError(System.Exception ex) => NativeSettingsError(ex);
    System.String IDesktopSettingsHost.NativeSettingsPath { get => NativeSettingsPath; }
    event System.Action? IDesktopSettingsHost.NativeShortcutsChanged { add => NativeShortcutsChanged += value; remove => NativeShortcutsChanged -= value; }
    System.String[] IDesktopSettingsHost.WpfSettingsNames { get => WpfSettingsNames; }
    System.Drawing.Font IProfileEditorHost.Font { get => Font; }
    void IProfileEditorHost.NativeApplyParameterExample(System.String json) => NativeApplyParameterExample(json);
    void IProfileEditorHost.NativeCopyProfile() => NativeCopyProfile();
    void IProfileEditorHost.NativeDeleteProfile() => NativeDeleteProfile();
    void IProfileEditorHost.NativeNewProfile() => NativeNewProfile();
    event System.Action? IProfileEditorHost.ProfileNameFocusRequested { add => ProfileNameFocusRequested += value; remove => ProfileNameFocusRequested -= value; }
    void IProfileEditorHost.NativeRenameProfile() => NativeRenameProfile();
    void IProfileEditorHost.NativeReturnFromProfile(System.Boolean save) => NativeReturnFromProfile(save);
    System.Boolean IProfileEditorHost.NativeSaveProfile() => NativeSaveProfile();
    void IProfileEditorHost.NativeSelectCommonProfile(System.String id) => NativeSelectCommonProfile(id);
    void IProfileEditorHost.NativeSelectProfile(System.String id) => NativeSelectProfile(id);
    System.Threading.Tasks.Task IProfileEditorHost.NativeTestProfileAsync() => NativeTestProfileAsync();
    ScreenshotTranslationUiTester.ApiProfileEditorState IProfileEditorHost.ProfileDraft { get => ProfileDraft; }
    ScreenshotTranslationUiTester.TranslationContentEditorState ITranslationContentHost.ContentDraft { get => ContentDraft; }
    void ITranslationContentHost.OpenGameGender(string target)=>OpenGameGender(target);
    System.Drawing.Font ITranslationContentHost.Font { get => Font; }
    System.Boolean ITranslationContentHost.NativeSaveTranslationContent() => NativeSaveTranslationContent();
}
