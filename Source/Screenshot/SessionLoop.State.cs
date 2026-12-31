using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

internal sealed partial class RpgTranslationSession
{
    private sealed partial class SessionLoop
    {
        // Lifetime
        private List<Job> jobs = new();
        private TranslationSourceEpoch sourceEpoch = new();
        private Task<JsonElement>? pollWork;
        private Task<WritebackPage>? applyWork;
        private Task<JsonElement>? catalogWork;
        private Task? terminologyWork;
        private GameTerminology.SourceOwnership terminologyOwnership = null!;
        private bool restoreAfterFailure;

        // Catalog
        private bool remote;
        private bool remoteFailed;
        private RpgTextCatalogResult extraction = default!;
        private string extractionSummary = "";
        private bool hasDesktopCatalog;
        private DialoguePageLookahead? pageOrder;
        private readonly TranslationOutcomeTracker outcomes=new();
        private readonly DialoguePace pace=new();
        private readonly DialoguePageSignal pageSignal=new();
        private Task<DialoguePageLookahead>? pendingOrder;
        private EmbeddedSourceLanguagePolicy language = default!;
        private VisibleResourcePacks visiblePacks = default!;
        private string extractionHint = default!;
        private Task<RpgTextCatalogResult> extractionTask = default!;
        private bool supplementStarted;
        private HashSet<string> waitingCatalog = new(StringComparer.Ordinal);
        private HashSet<string> languageExcluded = new(StringComparer.Ordinal);
        private int declaredLanguageSkipped;
        private long nextCoverage;
        private TranslationCoverage? pageCoverage;
        private bool outsideCatalog;
        private Dictionary<string, string> cachedCatalogUpdates = new(StringComparer.Ordinal);
        private PendingWritebacks pendingWritebacks = new();
        private string pendingLanguage = "";
        private HashSet<string> manualWritebackSources = new(StringComparer.Ordinal);
        private bool extractionLoaded;
        private Queue<string>? remainingDesktop;
        private bool trustedDesktop;
        private bool prefixesReviewed;
        private string confirmedResourceLanguage = default!;
        private string soleResourceLanguage = "";
        private EntryRead? consumedEntry;
        private int catalogCursor;
        private int catalogTotal;
        private int catalogSkipped;
        private int catalogFailures;
        private bool catalogDone;
        private int remoteCatalogRevision = -1;
        private int catalogRequestCursor;
        private RemoteCatalogScanState remoteScan = default!;
        private DateTime nextCatalogPoll;

        // Screen
        private string authoredPage = "";
        private long nextSightingsFlush;
        private bool reportsCurrentDialogue;
        private bool seenDialogue;
        private long lastDialogue;
        private long lastCatalogProgress;
        private (int, int, bool, int, int) previousProgress = (-1,-1,false,-1,-1);
        private ScreenTraceRow[] screenTrace = [];
        private Dictionary<string, (CatalogTextOrigin[] Rows, int Offset)?> originPositions = new(StringComparer.Ordinal);
        private Dictionary<string, string> reportedSlots = new(StringComparer.Ordinal);
        private Dictionary<string, int> churnRetries = new(StringComparer.Ordinal);
        private Dictionary<string, string> sourcePaths = new(StringComparer.Ordinal);
        private HashSet<string> catalog = new(StringComparer.Ordinal);
        private HashSet<string> blueprintWaiting = default!;
        private HashSet<string> blueprintReady = new(StringComparer.Ordinal);
        private HashSet<string> discoveredCatalog = new(StringComparer.Ordinal);
        private HashSet<string> deferredCatalog = new(StringComparer.Ordinal);
        private CatalogLanguageBranches languageBranches = default!;
        private HashSet<string> remoteActiveSources = new(StringComparer.Ordinal);
        private HashSet<string> cacheableResources = new(StringComparer.Ordinal);
        private HashSet<string> excludedResources = new(StringComparer.Ordinal);
        private HashSet<string>? nativeMissing;
        private HashSet<string> remoteSelectedResourceSources = new(StringComparer.Ordinal);
        private RemoteCatalogOrigins remoteOrigins = new();
        private ForegroundQueue backlog = new();
        private ForegroundQueue visible = new();
        private HashSet<string> active = new(StringComparer.Ordinal);
        private HashSet<string> observed = new(StringComparer.Ordinal);
        private int deliveredWolfTemplateRevision;
        private int deliveredDisplayTemplateRevision;
        private HashSet<string> suppressedWolfFragments = new(StringComparer.Ordinal);
        private HashSet<string> rawObserved = new(StringComparer.Ordinal);
        private HashSet<string> runtimeExcluded = new(StringComparer.Ordinal);
        private HashSet<string> runtimeNonText = new(StringComparer.Ordinal);
        private readonly HashSet<string> completedCatalog=new(StringComparer.Ordinal);
        private readonly HashSet<string> completedObserved=new(StringComparer.Ordinal);
        private readonly HashSet<string> completedAdditional=new(StringComparer.Ordinal);
        private int completed=>completedCatalog.Count;
        private int observedDone=>completedObserved.Count;
        private int additionalDone=>completedAdditional.Count;
        private HashSet<string> additional = new(StringComparer.Ordinal);
        private HashSet<string> readOnlySources = new(StringComparer.Ordinal);
        private HashSet<string> writableSources = new(StringComparer.Ordinal);
        private HashSet<string> aheadObserved = new(StringComparer.Ordinal);

        // Translation
        private Dictionary<string, HashSet<string>> decoratedWaiting = new(StringComparer.Ordinal);
        private IReadOnlySet<string> userSkipped = default!;
        private HashSet<string> waitingForDisplayProof = new(StringComparer.Ordinal);
        private long lastProofStamp = -1;
        private long nextProofCheck;
        private HashSet<string> forced = default!;
        private string runtimeWarning = "";
        private SourceDiagnosticSnapshot? sourceDiagnostics;
        private UnrealDiagnosticHistory? unrealHistory;
        private VisibleTextStability visibleStability = default!;
        private VisibleTextStability observedStability = default!;
        private VisibleTextStability readOnlyStability = default!;

        // Scheduling
        private readonly ForegroundQueue upcoming = new();
        private int epoch;
        private int applyEpoch;
        private int writebackPagesSinceCatalog;
        private bool hasPoll;
        private bool bridgePaused;
        private JsonArray? applyEntries;
        private DateTime nextBridgeAttempt;
        private DateTime nextPollAt;
        private DateTime saved;
        private DateTime nextWorkspaceRefresh;
        private bool fullNative;
        private DateTime fastPollUntil;
        private Dictionary<string, string> handledRequests = new(StringComparer.Ordinal);
        private string catalogIdentity = default!;
        private string catalogLocale = default!;
        private string confirmedLocale = default!;
        private GameTerminology terminology = default!;
        private bool terminologyDirty;
        private int pendingNames;
        private string preparationWarning="";
        private DateTime nextNameCount;
        private HashSet<string> terminologyObserved = new(StringComparer.Ordinal);
        private string preparedFile = default!;
        private (long Ticks, long Bytes) loadedPrepared;
        private Task<CatalogTranslationPreparation.Document?>? refreshPrepared;
        private IEnumerator<KeyValuePair<string, CatalogTranslationPreparation.Entry>>? newEntries;
        private DateTime retryNamesAt;
        private string nameSaveWarning = "";
    }
}
