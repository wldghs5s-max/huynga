enum PilotPhase
{
    TownWalkEntrance,
    SelectEmptyDungeon,
    HuntFloor,
    HuntPinkBalloon,
    SustainMpHp,
    LootPickup,
    Paused
}

sealed record HyunggaPilotOptions
{
    public double MpThreshold { get; init; } = 0.30;
    public GameKey PickupKey { get; init; } = GameKey.Comma;
    public bool EngageMonsterClusters { get; init; } = false;
    public bool UseRecordedSweep { get; init; }
}

readonly record struct HyunggaObservation(
    long ElapsedMs,
    bool HasCoord,
    int CoordX,
    int CoordY,
    double HpRatio,
    double MpRatio,
    MapLocation Location,
    bool ParchmentModalOpen,
    ClickTarget? EmptyModalRowClick,
    string ModalSummary,
    IReadOnlyList<DetectedLoot> LootDrops,
    int NearbyMonsters,
    bool UnknownOverlay,
    int TotalFloorMonsters = -1,
    TilePos? NearestClusterTile = null,
    int NearestClusterSize = 0,
    int AdjacentMonsters = 0,
    DetectedPinkBalloon? PinkBalloon = null,
    IReadOnlyList<TilePos>? VisibleMonsters = null,
    IReadOnlyList<TilePos>? DeathSkulls = null,
    IReadOnlyCollection<TilePos>? IgnoredMonsterTiles = null,
    bool DungeonTilesLoading = false,
    OverlayAlertKind OverlayKind = OverlayAlertKind.None,
    bool ChatInputOpen = false)
{
    public OpenCvSharp.Point? ObservedFoot { get; init; }
    public IReadOnlyCollection<TilePos>? PreviousSpeakerTiles { get; init; }
}

readonly record struct HyunggaCommand(
    GameKey? Hold,
    GameKey? Tap,
    ClickTarget? Click,
    bool PauseAndAlert,
    string? AlertReason,
    string StatusNote,
    int TapDurationMs = 30,
    bool PickupWithStep = false,
    bool TrackStepAttempt = false);

sealed record LootDiagnostic(
    TilePos? TargetTile,
    string? TargetKind,
    string? ApproachEdge,
    string? SendResult,
    string? LandingObservation,
    string? TargetDecision,
    int CumulativeAttempts,
    int EdgeFailures,
    string? DeferralReason);

sealed class HyunggaPilot
{
    private readonly HyunggaPilotOptions options;
    private readonly Dictionary<(int Floor, TilePos Tile), long> lootBlacklistUntilMs = new();
    private readonly Dictionary<(int Floor, TilePos Tile), long> lootEffortMs = new();
    private readonly Dictionary<TilePos, long> clusterBlacklistUntilMs = new();

    private long? coordLostSinceMs;
    private long? mapSyncLostSinceMs;
    // Chat input box: Esc cancels typing without sending (Enter would send the line).
    private const long ChatEscapeIntervalMs = 500;
    private const int ChatEscapeAttemptsBeforeAlert = 4;
    private const long ChatOpenAlertMs = 5000;
    private long? chatOpenSinceMs;
    private long? chatLastEscapeMs;
    private int chatEscapes;
    private int currentFloor;
    private int waypointIndex;
    private TilePos? prevCoord;

    // Floor transition debounce (prevents stale-coord teleport jumps / 1-frame title flicker)
    private int pendingFloor;
    private int pendingFloorStreak;
    private long pendingFloorSinceMs;

    // Movement / directional-edge BFS detour state
    private readonly Dictionary<(TilePos From, GameKey Dir), long> blockedEdgesUntilMs = new();
    private readonly Dictionary<(TilePos From, GameKey Dir), int> blockedEdgeStrikes = new();
    private readonly Dictionary<(TilePos From, GameKey Dir), long> mixedInputBlockedUntilMs = new();
    private TilePos? lastSteerFrom;
    private GameKey? lastSteerDir;
    private int consecutiveHoldSamples;
    private (int Floor, TilePos From, GameKey Direction, long Ms)? lastRecordedMove;
    private (int Floor, TilePos From, GameKey Dir, int FailedTicks, long FirstFailMs)? combatEdgeStall;
    private long lastStallRecordedMoveMs = -1;
    private bool waitedForWallSample;
    private (int Floor, TilePos Tile, long Since, int Moves, int MissingTargetSamples, int Kills)? stationaryRecovery;
    private long? stationaryHudMissingSince;
    private bool attemptedF8Crossing;
    private long f8CrossingWaitUntil;
    private long? f8LaunchApproachSince;
    private IReadOnlyList<TilePos> visibleOccupants = [];
    private long lastSteerProgressMs;
    private long sameTileSinceMs;
    private long waypointStartedMs;
    private TilePos? checkpointTapFrom;
    private long checkpointTapAtMs;

    // MP/HP sustain state
    private long lastDigit1Ms = -10000;
    private int healBurstRemaining;
    private long nextHealTapMs;

    // Loot state
    private const int MaxEdgeApproachFailures = 2;
    private const int MaxTotalApproachFailures = 4;
    private const int MaxBurstStepsPerDrop = 2;
    private const long PendingLandingWaitMs = 280;
    private const long DropDeferralMs = 20_000;
    // 2026-12-08 sub-PC inventory counts: a comma 300-499 ms after the one-tile step key was taken
    // 84-88% of the time, 500-599 ms 92%, and 600 ms or later 100% (51/51).
    private const long LandingCommaSettleMs = 600;
    private const long MapSyncAlertMs = 8_000;

    private sealed class PendingPickupStepState
    {
        public required int Floor { get; init; }
        public required TilePos FromTile { get; init; }
        public required TilePos TargetTile { get; init; }
        public required LootKind Kind { get; init; }
        public required GameKey Direction { get; init; }
        public required long CommandMs { get; init; }
        public bool IsPlainStepRetry { get; init; }
        public bool KeySequenceSent { get; set; }
        public long? SentAtMs { get; set; }
        public int OriginObservationsAfterSend { get; set; }
    }

    private sealed class LootTargetProgress
    {
        public required int Floor { get; init; }
        public TilePos AnchorTile { get; set; }
        public required LootKind Kind { get; init; }
        public long FirstSeenMs { get; init; }
        public long LastSeenMs { get; set; }
        public long LastAttemptMs { get; set; }
        public int TotalApproachAttempts { get; set; }
        public int TotalFailedLandings { get; set; }
        public int BurstStepsSent { get; set; }
        public int OnTileCommasSent { get; set; }
        public Dictionary<(TilePos From, GameKey Dir), int> EdgeFailures { get; } = new();
        public HashSet<(TilePos From, GameKey Dir)> DeferredEdges { get; } = [];
        public HashSet<TilePos> KnownDistinctNeighbors { get; } = [];
        public long? UnoccludedAbsentSinceMs { get; set; }
        public long? DeferredUntilMs { get; set; }
        public string? DeferralReason { get; set; }
        // Releases because no path reached the drop. A repeat means the map or a learned block keeps
        // it out of reach, so the next release lasts much longer and stale dynamic blocks are not ignored.
        public int UnreachableReleases { get; set; }
        // Shortest walking distance seen during the chase. A detour around a wall can raise the
        // straight-line distance while the walk still gets shorter.
        public int BestPathDist { get; set; } = int.MaxValue;
        public bool AdjacentRetryUsed { get; set; }
        // Player tiles from which the drop was seen on AnchorTile. Seen from two or more places, it is a real
        // drop there, not a one-frame projection slip.
        public HashSet<TilePos> SeenFrom { get; } = [];
    }

    private const long RepeatedUnreachableDeferralMs = 180_000;

    private long ReleaseUnreachable(LootTargetProgress progress, long baseDeferMs)
    {
        progress.UnreachableReleases++;
        return progress.UnreachableReleases >= 2 ? RepeatedUnreachableDeferralMs : baseDeferMs;
    }

    private TilePos? activeLootTarget;
    private LootKind activeLootKind = LootKind.Hobak;
    private int activeLootBestDist = int.MaxValue;
    private long lootLastTickMs;
    private long lootLastSeenMs;
    private long lootChaseWallStartMs;
    private int lootPickupAttempts;
    private bool lootTappedOnTile;
    private long lootPickupReviewAtMs;
    private long? lootAbsentSinceMs;
    private bool lootSeenAtArrival;
    private TilePos? lootShiftCandidate;
    private int lootShiftStreak;
    private PendingPickupStepState? pendingPickupStep;
    private readonly List<LootTargetProgress> lootProgressEntries = [];

    // Town modal state
    private long modalEnteredMs;
    private long nextModalActionMs;
    private int modalScrollClicks;
    private long modalWaitUntilMs;
    private int emptyWaitRetries;
    private long lastEntrancePushMs;
    private bool awaitingEntry;

    // Engage / cluster / pink balloon / exit portal micro-timings
    private GameKey? lastFacingDir;
    private long pinkChaseStartedMs;
    private long pinkCooldownUntilMs;
    private long nextPinkAttackMs;
    private TilePos? lastPinkTile;
    private long lastPinkSeenMs;
    private long clusterCooldownUntilMs;
    private long nextPortalNudgeMs;
    private bool committedExitDoorway;
    private long floorEnteredMs;
    private long? lowMonstersSinceMs;
    private long lastDashMs = -10000;
    private int f9PortalRecoveryCount;
    private long f9PortalSettleUntilMs;
    private TilePos? f9PortalArrivalTile;
    private TilePos? f9LastPortalTapTile;
    private long f9LastPortalTapMs;
    private bool f9BackwarpRecoveryActive;
    private int f9BackwarpRecoveryCycles;
    private long f9RecoveryStartedMs;
    private TilePos? f9StallTile;
    private GameKey? f9StallDir;
    private int f9StallAttemptsOnTile;
    private bool f10NeedsSouthClearance;
    private bool f10SouthArrivedAtEntry;
    private long f10SouthSettleUntilMs;
    private bool wasOnF10AvoidPortal;
    private bool f10OvershootRecoveryCountedForVisit;
    private long f10OvershootSettleUntilMs;
    private long? f10SideExitTapAtMs;
    private GameKey? lastCmdHold;
    private int consecutiveSameHoldTicks;
    private long lastMoveCmdMs = -10000;
    private TilePos? lootSingleStepFromTile;
    private long lootSingleStepMs;
    private long? lootSingleStepSentMs;
    private TilePos? discreteAttemptTile;
    private GameKey? discreteAttemptDir;
    private long discreteAttemptSinceMs;
    private int discreteAttemptCount;
    private long discreteAttemptLastTapMs;
    private bool discreteAttemptLastHeld;
    private bool discreteAttemptMixedInput;
    private TilePos? lootArrivedTile;
    private long lootArrivedAtMs;
    private sealed class SlideReview(TilePos tile, LootKind kind, long since, HashSet<TilePos> other, bool seenAtArrival)
    {
        public TilePos Tile { get; } = tile;
        public LootKind Kind { get; } = kind;
        public long Since { get; } = since;
        public HashSet<TilePos> Other { get; } = other;
        public bool SeenAtArrival { get; } = seenAtArrival;
        public long? AbsentSinceMs { get; set; }
        public long LastObservedMs { get; set; } = since;
        public TilePos? ShiftedTile { get; set; }
        public bool Reappeared { get; set; }
        public bool CompletedBurst { get; init; }
    }
    private readonly List<SlideReview> slideReviews = [];
    private readonly HashSet<(TilePos Tile, LootKind Kind)> retriedBurstDrops = [];
    private TilePos? completedBurstTarget;
    private (int Floor, long Ms, IReadOnlyList<DetectedLoot> Drops)? lastLootFrame;
    private readonly Dictionary<(int Floor, TilePos Tile), long> distantApproachRetries = new();
    private long postLootMoveSuppressUntilMs;
    private long lootSessionStartedMs;
    private int lootSessionConsecutiveFails;
    private long lootCooldownUntilMs;
    private TilePos? activeHuntMobTile;
    private long activeHuntLastSeenMs;
    private long activeHuntApproachStartedMs;
    private long? activeHuntMissingSinceMs;
    private bool activeHuntCardinalEngaged;
    private bool lootArrivalCorrected;
    private bool residualClearRequired;
    private long? unreachableResidualOnlySinceMs;
    private readonly HashSet<TilePos> prevFrameDeathSkulls = [];
    private readonly Dictionary<TilePos, long> recentSkullHandledUntilMs = new();
    private readonly HashSet<TilePos> prevFrameVisibleMobs = [];
    private readonly List<ResidualPackTarget> residualPackTargets = [];
    private readonly HashSet<TilePos> prePickupDistinctAdjacentDrops = [];
    private readonly List<(LootKind Kind, TilePos Tile)> prevFrameIgnoredLoot = [];
    private (int Floor, TilePos Here, long Ms, IReadOnlyList<DetectedLoot> Drops)? priorDropFrame;
    // HUD tile of the previous dungeon frame, and where each drop was seen while the HUD tile stood still.
    // On the frame the HUD tile changes, the camera may not have scrolled yet and a drop reads one tile ahead
    // in the step direction (12-09 logs: 35% of moving-frame readings).
    private const long SettledDropMemoryMs = 3000;
    private (int Floor, TilePos Here, long Ms)? lastDropHud;
    private readonly Dictionary<(int Floor, LootKind Kind, TilePos Tile), long> settledDropSightings = new();
    private (DetectedLoot Drop, long SeenMs)? trackedLootSight;
    private long waypointPauseBudgetMs;
    private long lastFloorStepMs = -1;
    private string? lastSkullConfirmedNote;

    private sealed class ResidualPackTarget(TilePos tile, long nowMs)
    {
        public TilePos Tile { get; set; } = tile;
        public long LastSeenMs { get; set; } = nowMs;
        public long? CloseCheckSinceMs { get; set; }
    }

    public HyunggaPilot(HyunggaPilotOptions? options = null)
    {
        this.options = options ?? new HyunggaPilotOptions();
    }

    public PilotPhase Phase { get; private set; } = PilotPhase.TownWalkEntrance;
    public int CompletedLoops { get; private set; }
    public int PickupsAttempted { get; private set; }
    public int SustainsTriggered { get; private set; }
    public int EmptyDungeonsEntered { get; private set; }
    public int EarlyExitsTriggered { get; private set; }
    public int StuckDetoursTriggered { get; private set; }
    public int LootBlacklistsTriggered { get; private set; }
    public int DashesTriggered { get; private set; }
    public int PinkBalloonHitsAttempted { get; private set; }
    public int PortalRecoveriesTriggered { get; private set; }
    public int DeathSkullConfirmations { get; private set; }
    public int F9FixedCoordWallEmits { get; private set; }
    public bool F9BackwarpRecoveryActive => f9BackwarpRecoveryActive;
    public bool ResidualClearRequired => residualClearRequired;
    public int CurrentFloor => currentFloor;
    public LootDiagnostic? LastLootDiagnostic { get; private set; }
    public bool WaitingForTownRender(long now, int x, int y) =>
        currentFloor == 10 && x == 13 && y == 19 && f10SideExitTapAtMs is long tap &&
        now - tap is >= 0 and <= 1200;
    public int CurrentWaypointIndex => waypointIndex;

    public void Reset()
    {
        priorDropFrame = null;
        lastDropHud = null;
        settledDropSightings.Clear();
        coordLostSinceMs = null;
        mapSyncLostSinceMs = null;
        currentFloor = 0;
        waypointIndex = 0;
        prevCoord = null;
        stationaryRecovery = null;
        stationaryHudMissingSince = null;
        pendingFloor = 0;
        pendingFloorStreak = 0;
        pendingFloorSinceMs = 0;
        blockedEdgesUntilMs.Clear();
        mixedInputBlockedUntilMs.Clear();
        blockedEdgeStrikes.Clear();
        lastSteerFrom = null;
        lastSteerDir = null;
        lastSteerProgressMs = 0;
        sameTileSinceMs = 0;
        waypointStartedMs = 0;
        lastDigit1Ms = -10000;
        healBurstRemaining = 0;
        nextHealTapMs = 0;
        activeLootTarget = null;
        activeLootKind = LootKind.Hobak;
        activeLootBestDist = int.MaxValue;
        lootLastTickMs = 0;
        lootLastSeenMs = 0;
        lootAbsentSinceMs = null;
        lootChaseWallStartMs = 0;
        lootPickupAttempts = 0;
        lootTappedOnTile = false;
        lootPickupReviewAtMs = 0;
        lootShiftCandidate = null;
        lootShiftStreak = 0;
        pendingPickupStep = null;
        lootProgressEntries.Clear();
        LastLootDiagnostic = null;
        modalEnteredMs = 0;
        nextModalActionMs = 0;
        modalScrollClicks = 0;
        modalWaitUntilMs = 0;
        emptyWaitRetries = 0;
        lastEntrancePushMs = -350;
        awaitingEntry = false;
        lastFacingDir = null;
        pinkChaseStartedMs = 0;
        pinkCooldownUntilMs = 0;
        nextPinkAttackMs = 0;
        lastPinkTile = null;
        lastPinkSeenMs = 0;
        clusterCooldownUntilMs = 0;
        clusterBlacklistUntilMs.Clear();
        prePickupDistinctAdjacentDrops.Clear();
        prevFrameIgnoredLoot.Clear();
        trackedLootSight = null;
        nextPortalNudgeMs = 0;
        committedExitDoorway = false;
        floorEnteredMs = 0;
        lowMonstersSinceMs = null;
        lastDashMs = -10000;
        f9PortalRecoveryCount = 0;
        f9PortalSettleUntilMs = 0;
        f9PortalArrivalTile = null;
        f9LastPortalTapTile = null;
        f9LastPortalTapMs = 0;
        f9BackwarpRecoveryActive = false;
        f9BackwarpRecoveryCycles = 0;
        f9RecoveryStartedMs = 0;
        f9StallTile = null;
        f9StallDir = null;
        f9StallAttemptsOnTile = 0;
        f10NeedsSouthClearance = false;
        f10SouthArrivedAtEntry = false;
        f10SouthSettleUntilMs = 0;
        wasOnF10AvoidPortal = false;
        f10OvershootRecoveryCountedForVisit = false;
        f10OvershootSettleUntilMs = 0;
        f10SideExitTapAtMs = null;
        lastCmdHold = null;
        consecutiveSameHoldTicks = 0;
        lastMoveCmdMs = -10000;
        lootSingleStepFromTile = null;
        lootSingleStepMs = 0;
        lootSingleStepSentMs = null;
        discreteAttemptTile = null;
        discreteAttemptDir = null;
        discreteAttemptSinceMs = 0;
        discreteAttemptCount = 0;
        discreteAttemptLastTapMs = 0;
        lootArrivedTile = null;
        lootArrivedAtMs = 0;
        slideReviews.Clear();
        retriedBurstDrops.Clear();
        completedBurstTarget = null;
        lastLootFrame = null;
        distantApproachRetries.Clear();
        postLootMoveSuppressUntilMs = 0;
        lootSessionStartedMs = 0;
        lootSessionConsecutiveFails = 0;
        lootCooldownUntilMs = 0;
        activeHuntMobTile = null;
        activeHuntLastSeenMs = 0;
        activeHuntApproachStartedMs = 0;
        activeHuntMissingSinceMs = null;
        activeHuntCardinalEngaged = false;
        lootArrivalCorrected = false;
        combatEdgeStall = null;
        lastStallRecordedMoveMs = -1;
        residualClearRequired = false;
        unreachableResidualOnlySinceMs = null;
        prevFrameDeathSkulls.Clear();
        recentSkullHandledUntilMs.Clear();
        prevFrameVisibleMobs.Clear();
        residualPackTargets.Clear();
        prePickupDistinctAdjacentDrops.Clear();
        prevFrameIgnoredLoot.Clear();
        trackedLootSight = null;
        waypointPauseBudgetMs = 0;
        lastFloorStepMs = -1;
        lastSkullConfirmedNote = null;
        lootBlacklistUntilMs.Clear();
        lootEffortMs.Clear();
        CompletedLoops = 0;
        EmptyDungeonsEntered = 0;
        PickupsAttempted = 0;
        SustainsTriggered = 0;
        EarlyExitsTriggered = 0;
        StuckDetoursTriggered = 0;
        LootBlacklistsTriggered = 0;
        DashesTriggered = 0;
        PinkBalloonHitsAttempted = 0;
        PortalRecoveriesTriggered = 0;
        DeathSkullConfirmations = 0;
        F9FixedCoordWallEmits = 0;
        Phase = PilotPhase.TownWalkEntrance;
    }

    internal HyunggaObservation StabilizeGroupScroll(in HyunggaObservation frame)
    {
        var prior = priorDropFrame;
        priorDropFrame = null;
        var hud = lastDropHud;
        lastDropHud = null;
        if (!frame.HasCoord || frame.UnknownOverlay || frame.DungeonTilesLoading || frame.ParchmentModalOpen
            || frame.Location.Kind != MapKind.DungeonFloor)
            return frame;
        var here = new TilePos(frame.CoordX, frame.CoordY);
        int floor = frame.Location.Floor;
        long now = frame.ElapsedMs;
        lastDropHud = (floor, here, now);
        if (hud is not { } h || h.Floor != floor)
            settledDropSightings.Clear();
        bool hudSettled = hud is { } hs && hs.Floor == floor && hs.Here == here && frame.ElapsedMs - hs.Ms is > 0 and <= 600;
        bool hudStepped = hud is { } hm && hm.Floor == floor && hm.Here.ManhattanTo(here) == 1 && frame.ElapsedMs - hm.Ms is > 0 and <= 600;
        var stabilized = StabilizeScrolledDrops(frame, prior, here);
        IReadOnlyList<DetectedLoot> drops = stabilized.LootDrops;
        if (hudStepped && drops.Count > 0)
        {
            // Map a reading one tile ahead of a drop seen there while standing still back onto that tile,
            // unless something was also seen still on the tile it reads. Never onto the tile just stepped on:
            // a drop underfoot is hidden by the character, and a drop seen one tile ahead right after the step
            // is more likely really ahead (hunt_20261204_230506 F9 (15,9)->(15,10): the HUD trailed the camera).
            var step = new TilePos(here.X - hud!.Value.Here.X, here.Y - hud.Value.Here.Y);
            bool SeenStill(LootKind kind, TilePos tile) =>
                settledDropSightings.TryGetValue((floor, kind, tile), out long ms) && now - ms <= SettledDropMemoryMs;
            drops = drops.Select(d =>
            {
                var back = new TilePos(d.Tile.X - step.X, d.Tile.Y - step.Y);
                if (back == here || !SeenStill(d.Kind, back) || SeenStill(d.Kind, d.Tile)
                    || drops.Any(o => o.Kind == d.Kind && o.Tile == back))
                    return d;
                return d with { Tile = back, DistanceTiles = here.ManhattanTo(back) };
            }).ToArray();
        }
        if (hudSettled)
        {
            foreach (var d in drops)
                settledDropSightings[(floor, d.Kind, d.Tile)] = frame.ElapsedMs;
        }
        if (settledDropSightings.Count > 64)
        {
            foreach (var key in settledDropSightings.Where(kv => now - kv.Value > SettledDropMemoryMs).Select(kv => kv.Key).ToList())
                settledDropSightings.Remove(key);
        }
        return ReferenceEquals(drops, stabilized.LootDrops) ? stabilized : stabilized with { LootDrops = drops };
    }

    private HyunggaObservation StabilizeScrolledDrops(in HyunggaObservation frame,
        (int Floor, TilePos Here, long Ms, IReadOnlyList<DetectedLoot> Drops)? prior, TilePos here)
    {
        if (frame.LootDrops.Count < 2)
            return frame;
        var drops = frame.LootDrops;
        if (prior is { } p && p.Floor == frame.Location.Floor && frame.ElapsedMs - p.Ms is > 0 and <= 500
            && here.ManhattanTo(p.Here) == 1 && p.Drops.Count == drops.Count)
        {
            int dx = here.X - p.Here.X, dy = here.Y - p.Here.Y;
            // During a partial camera scroll, every sprite can project one tile in the HUD's
            // movement direction even though the stationary drops moved less than half a tile on screen.
            bool sameGroup = drops.All(d => p.Drops.Any(old => old.Kind == d.Kind && old.PixelX > 0
                && old.Tile.X + dx == d.Tile.X && old.Tile.Y + dy == d.Tile.Y
                && Math.Abs(old.PixelX - d.PixelX) <= (dx == 0 ? 6 : 27)
                && Math.Abs(old.PixelY - d.PixelY) <= (dy == 0 ? 6 : 27)));
            if (sameGroup)
                drops = drops.Select(d =>
                {
                    var tile = new TilePos(d.Tile.X - dx, d.Tile.Y - dy);
                    return d with { Tile = tile, DistanceTiles = here.ManhattanTo(tile) };
                }).ToArray();
        }
        priorDropFrame = (frame.Location.Floor, here, frame.ElapsedMs, drops);
        return frame with { LootDrops = drops };
    }

    public void RecordCompletedPickupStep(long elapsedMs) =>
        RecordPickupStepSendResult(elapsedMs, sent: true);

    public void RecordPickupStepSendResult(long elapsedMs, bool sent)
    {
        if (pendingPickupStep is { } pending)
        {
            pending.KeySequenceSent = sent;
            pending.SentAtMs = elapsedMs;
            if (sent)
                lootSingleStepSentMs = elapsedMs;
            LootTargetProgress? progress = FindLootProgress(pending.Floor, pending.TargetTile, pending.Kind);
            RecordLootDiagnostic(
                pending.TargetTile,
                pending.Kind,
                $"{pending.FromTile}-{pending.Direction}->{pending.TargetTile}",
                sent ? "sent" : "send_failed",
                "awaiting_next_frame",
                LastLootDiagnostic?.TargetDecision ?? "approach_step",
                progress?.TotalApproachAttempts ?? 1,
                progress?.EdgeFailures.GetValueOrDefault((pending.FromTile, pending.Direction)) ?? 0,
                progress?.DeferralReason);
        }
    }

    public HyunggaCommand Step(in HyunggaObservation observed)
    {
        LastLootDiagnostic = null;
        var obs = StabilizeGroupScroll(observed);
        if (options.UseRecordedSweep)
        {
            if (obs.IgnoredMonsterTiles is { Count: > 0 } speakers)
                visibleOccupants = (obs.VisibleMonsters ?? []).Union(speakers).ToArray();
            else
                visibleOccupants = obs.VisibleMonsters ?? [];
        }
        else
        {
            visibleOccupants = [];
        }
        if (options.UseRecordedSweep && obs.HasCoord && !obs.DungeonTilesLoading && !obs.ParchmentModalOpen
            && obs.Location.Kind == MapKind.DungeonFloor && obs.Location.Floor == currentFloor && currentFloor > 0
            && lastRecordedMove is { } recordedMove && recordedMove.Floor == currentFloor)
        {
            var curHere = new TilePos(obs.CoordX, obs.CoordY);
            if (curHere != recordedMove.From)
                combatEdgeStall = null;
            else if (recordedMove.Ms != lastStallRecordedMoveMs && obs.ElapsedMs - recordedMove.Ms <= 700)
            {
                lastStallRecordedMoveMs = recordedMove.Ms;
                if (combatEdgeStall is { } prevStall && prevStall.Floor == currentFloor
                    && prevStall.From == curHere && prevStall.Dir == recordedMove.Direction)
                    combatEdgeStall = prevStall with { FailedTicks = prevStall.FailedTicks + 1 };
                else
                    combatEdgeStall = (currentFloor, curHere, recordedMove.Direction, 1, recordedMove.Ms);
            }
        }
        else if (!options.UseRecordedSweep || obs.Location.Kind != MapKind.DungeonFloor || obs.Location.Floor != currentFloor)
        {
            combatEdgeStall = null;
        }
        var priorSteerFrom = lastSteerFrom;
        var priorSteerDir = lastSteerDir;
        HyunggaCommand command = Decide(obs);
        lastLootFrame = obs.HasCoord && obs.Location.Kind == MapKind.DungeonFloor && !obs.DungeonTilesLoading
            ? (obs.Location.Floor, obs.ElapsedMs, obs.LootDrops) : null;
        // Never allow continuous Hold=Up inside F10 north doorway danger zone (16..17, <=9); force bounded 1-tile tap + confirm wait.
        if (currentFloor == 10 && obs.HasCoord && obs.Location.Kind == MapKind.DungeonFloor && obs.Location.Floor == 10
            && obs.CoordX is 16 or 17 && obs.CoordY <= 9 && command.Hold == GameKey.Up)
        {
            var hereF10 = new TilePos(obs.CoordX, obs.CoordY);
            if (discreteAttemptTile == hereF10 && discreteAttemptDir == GameKey.Up && obs.ElapsedMs - discreteAttemptLastTapMs < 280)
                command = new(null, null, null, false, null, $"10굴 북쪽 출구 인접 단발 확인 {hereF10}");
            else
                command = command with { Hold = null, Tap = GameKey.Up, TapDurationMs = 65, TrackStepAttempt = true };
        }
        if (options.UseRecordedSweep && obs.HasCoord && obs.Location.Kind == MapKind.DungeonFloor
            && obs.Location.Floor == currentFloor && currentFloor > 0)
        {
            var from = new TilePos(obs.CoordX, obs.CoordY);
            GameKey? movement = command.Hold ?? command.Tap;
            if (movement is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right)
            {
                FloorSpec floor = GetFloorSpec(currentFloor);
                bool ordinary = !command.PickupWithStep
                    && !(Phase == PilotPhase.LootPickup && command.TrackStepAttempt)
                    && command.Click is null
                    && (command.Tap is null || command.Tap == movement)
                    && waypointIndex < floor.ExitApproachIndex && !f10NeedsSouthClearance;
                bool sameObservedTile = lastRecordedMove is { } last
                    && last.Floor == currentFloor && last.From == from;
                if (!sameObservedTile)
                    waitedForWallSample = false;
                // A stale HUD sample can put us one tile behind the actual position.
                // Before a turn into a wall from that next tile, release and wait one sample.
                if (ordinary && sameObservedTile && !waitedForWallSample && lastRecordedMove is { } prior
                    && obs.ElapsedMs - prior.Ms is >= 0 and < 550
                    && !floor.CanStep(StepTile(from, prior.Direction), movement.Value))
                {
                    waitedForWallSample = true;
                    command = command with { Hold = null, Tap = null, TrackStepAttempt = false, StatusNote = command.StatusNote + " · 벽 앞 좌표 확인" };
                }
                else
                    lastRecordedMove = (currentFloor, from, movement.Value, obs.ElapsedMs);
            }
        }
        command = CheckStationaryProgress(obs, command);
        if (command.TrackStepAttempt && (command.Hold ?? command.Tap) is GameKey sentDirection)
            RecordDiscreteStepAttempt(new(obs.CoordX, obs.CoordY), sentDirection, obs.ElapsedMs, held: command.Hold.HasValue);
        // Only time actually spent holding the requested direction is evidence of an obstruction.
        if (command.Hold != lastSteerDir || command.Hold is null)
            lastSteerFrom = null;
        consecutiveHoldSamples = lastSteerFrom is null ? 0 :
            lastSteerFrom == priorSteerFrom && command.Hold == priorSteerDir && command.Hold == lastCmdHold
                ? consecutiveHoldSamples + 1 : 1;
        consecutiveSameHoldTicks = command.Hold is null ? 0 : (command.Hold == lastCmdHold ? consecutiveSameHoldTicks + 1 : 1);
        lastCmdHold = command.Hold;
        if (command.Hold is not null
            || command.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right)
            lastMoveCmdMs = obs.ElapsedMs;
        return command;
    }

    private HyunggaCommand CheckStationaryProgress(in HyunggaObservation obs, HyunggaCommand command)
    {
        if (!options.UseRecordedSweep || command.PauseAndAlert || obs.DungeonTilesLoading || obs.ParchmentModalOpen
            || obs.ChatInputOpen
            || obs.Location.Kind != MapKind.DungeonFloor || obs.Location.Floor != currentFloor)
        {
            stationaryRecovery = null;
            stationaryHudMissingSince = null;
            return command;
        }
        if (!obs.HasCoord)
        {
            stationaryHudMissingSince ??= obs.ElapsedMs;
            return command;
        }

        var tile = new TilePos(obs.CoordX, obs.CoordY);
        if (stationaryRecovery is not { } recovery || recovery.Floor != currentFloor
            || recovery.Tile != tile || recovery.Kills != DeathSkullConfirmations)
            recovery = (currentFloor, tile, obs.ElapsedMs, 0, 0, DeathSkullConfirmations);
        else if (stationaryHudMissingSince is long missingSince)
            recovery.Since += obs.ElapsedMs - missingSince;
        stationaryHudMissingSince = null;
        if ((command.Hold ?? command.Tap) is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right)
            recovery.Moves++;
        bool waitingForKill = activeHuntCardinalEngaged && command.Hold is null && command.Tap is null;
        if (waitingForKill && activeHuntMobTile is TilePos hunted && obs.VisibleMonsters is { } visible && !visible.Contains(hunted))
            recovery.MissingTargetSamples++;
        stationaryRecovery = recovery;
        long stationaryMs = obs.ElapsedMs - recovery.Since;
        bool frozenMovement = !waitingForKill && recovery.Moves >= 12 && stationaryMs >= 20_000;
        // Alert on prolonged loss of the target with no confirmed kill or coordinate change.
        // A continuously observed live pack is allowed to fight in place.
        bool lostFight = recovery.MissingTargetSamples >= 12 && stationaryMs >= 90_000;
        if (frozenMovement || lostFight)
        {
            Phase = PilotPhase.Paused;
            return new(null, null, null, true,
                $"{currentFloor}굴 ({tile.X},{tile.Y}) {stationaryMs / 1000}초 진행 없음 (이동 {recovery.Moves}회, 교전 표적 미검출 {recovery.MissingTargetSamples}회)",
                "긴급정지: 같은 칸 진행 정체");
        }
        return command;
    }

    private FloorSpec GetFloorSpec(int floor) =>
        options.UseRecordedSweep ? RecordedSweep.GetFloor(floor) : HyunggaMaps.GetFloor(floor);

    private HyunggaCommand Decide(in HyunggaObservation obs)
    {
        if (Phase == PilotPhase.Paused)
            return new HyunggaCommand(null, null, null, true, "긴급정지 상태 유지 (사용자 재개 대기)", "긴급정지: 재개 대기");

        // 1. Hard safety boundary: unknown popup / overlay -> immediate stop + alert.
        if (obs.UnknownOverlay || obs.OverlayKind != OverlayAlertKind.None)
        {
            Phase = PilotPhase.Paused;
            string reason = obs.OverlayKind != OverlayAlertKind.None
                ? HyunggaVision.DescribeOverlayAlert(obs.OverlayKind)
                : "알 수 없는 팝업/오버레이 감지";
            return new HyunggaCommand(null, null, null, true, reason, $"긴급정지: {reason}");
        }

        // 1b. Chat input box open: arrow keys type into it instead of moving (hunt_20261209_004834).
        // Esc cancels the line without sending it. Send nothing else until the box is closed.
        if (obs.ChatInputOpen)
        {
            chatOpenSinceMs ??= obs.ElapsedMs;
            if (chatEscapes >= ChatEscapeAttemptsBeforeAlert && obs.ElapsedMs - chatOpenSinceMs.Value >= ChatOpenAlertMs)
            {
                Phase = PilotPhase.Paused;
                return new HyunggaCommand(null, null, null, true,
                    $"채팅 입력창이 Esc {chatEscapes}회 후에도 닫히지 않음", "긴급정지: 채팅 입력창 열림");
            }
            if (chatLastEscapeMs is not long lastEscape || obs.ElapsedMs - lastEscape >= ChatEscapeIntervalMs)
            {
                chatLastEscapeMs = obs.ElapsedMs;
                chatEscapes++;
                return new HyunggaCommand(null, GameKey.Escape, null, false, null, $"채팅 입력창 닫기(Esc {chatEscapes}회)");
            }
            return new HyunggaCommand(null, null, null, false, null, "채팅 입력창 닫힘 확인 대기");
        }
        chatOpenSinceMs = null;
        chatLastEscapeMs = null;
        chatEscapes = 0;

        if (obs.DungeonTilesLoading)
            return new(null, null, null, false, null, $"{obs.Location.Floor}굴 지형 로딩 대기");

        // 2. Hard safety boundary: HUD / coordinates lost for >= 5.0 seconds.
        if (!obs.HasCoord)
        {
            coordLostSinceMs ??= obs.ElapsedMs;
            if (obs.ElapsedMs - coordLostSinceMs.Value >= 5000)
            {
                Phase = PilotPhase.Paused;
                return new HyunggaCommand(null, null, null, true, "좌표 HUD 5초 이상 미인식(연결 끊김/가림)", "긴급정지: HUD소실");
            }
            return new HyunggaCommand(null, null, null, false, null, "HUD 재확인 중");
        }
        coordLostSinceMs = null;

        var here = new TilePos(obs.CoordX, obs.CoordY);
        int coordJump = prevCoord is TilePos pc ? pc.ManhattanTo(here) : 0;

        // Title and coordinates can update on different frames.
        bool townCoordinates = here.X >= 50 || here.Y >= 50;
        if (obs.Location.Kind == MapKind.Unknown || (obs.Location.Kind == MapKind.Town) != townCoordinates)
        {
            // 2026-12-08 011329/005912: a Windows logoff notice took focus, the inactive game dimmed its
            // title, and the hunt waited here silently for 10 minutes. Normal play never waits here.
            mapSyncLostSinceMs ??= obs.ElapsedMs;
            if (obs.ElapsedMs - mapSyncLostSinceMs.Value >= MapSyncAlertMs)
            {
                Phase = PilotPhase.Paused;
                return new HyunggaCommand(null, null, null, true,
                    $"맵 제목 {MapSyncAlertMs / 1000}초 이상 미인식(게임 창 비활성·가림)", "긴급정지: 맵 제목 미인식");
            }
            return new(null, null, null, false, null, "맵 제목·좌표 동기화 대기");
        }
        mapSyncLostSinceMs = null;

        bool inTown = obs.Location.Kind == MapKind.Town;
        if (inTown)
        {
            if (currentFloor > 0)
            {
                if (currentFloor == HyunggaMaps.MaxFloor) CompletedLoops++;
                blockedEdgesUntilMs.Clear();
                mixedInputBlockedUntilMs.Clear();
                lastSteerFrom = null;
                lastSteerDir = null;
            }
            currentFloor = 0;
            pendingFloor = 0;
            pendingFloorStreak = 0;
            activeLootTarget = null;
            pendingPickupStep = null;
            lootProgressEntries.Clear();
            f9PortalRecoveryCount = 0;
            f9BackwarpRecoveryActive = false;
            f9BackwarpRecoveryCycles = 0;
            f9StallTile = null;
            f9StallDir = null;
            f9StallAttemptsOnTile = 0;
            f10NeedsSouthClearance = false;
            activeHuntMobTile = null;
            activeHuntCardinalEngaged = false;
            activeHuntMissingSinceMs = null;
            lootArrivalCorrected = false;
            combatEdgeStall = null;
            lastStallRecordedMoveMs = -1;
            residualClearRequired = false;
            unreachableResidualOnlySinceMs = null;
            prevFrameDeathSkulls.Clear();
            recentSkullHandledUntilMs.Clear();
            prevFrameVisibleMobs.Clear();
            residualPackTargets.Clear();
            prePickupDistinctAdjacentDrops.Clear();
            prevFrameIgnoredLoot.Clear();
            trackedLootSight = null;
            waypointPauseBudgetMs = 0;
            lastFloorStepMs = -1;
            lastSkullConfirmedNote = null;
            prevCoord = here;
            return TrySustain(obs, here) ?? StepTown(obs, here);
        }

        int detectedFloor = obs.Location.Floor;
        if (detectedFloor is < 1 or > HyunggaMaps.MaxFloor)
            return new(null, null, null, false, null, "굴 번호 확인 중");

        if (detectedFloor != currentFloor)
        {
            FloorSpec next = GetFloorSpec(detectedFloor);
            int previousFloor = currentFloor;
            if (currentFloor > 0)
            {
                if (pendingFloor != detectedFloor)
                {
                    pendingFloor = detectedFloor;
                    pendingFloorStreak = 0;
                    pendingFloorSinceMs = obs.ElapsedMs;
                }
                pendingFloorStreak++;
                FloorSpec old = GetFloorSpec(currentFloor);
                bool backwarp10To9 = currentFloor == 10 && detectedFloor == 9;
                TilePos? source = detectedFloor > currentFloor ? old.ExitPortal : old.AvoidPortal;
                bool staleBackwarpHud = backwarp10To9 && ((here.X is 16 or 17 && here.Y <= 8) || here == old.AvoidPortal);
                bool stale = source is TilePos portal && here.ManhattanTo(portal) <= 1;
                if ((staleBackwarpHud && obs.ElapsedMs - pendingFloorSinceMs < 1100 && coordJump < 4)
                    || (!backwarp10To9 && stale && obs.ElapsedMs - pendingFloorSinceMs < 600)
                    || (pendingFloorStreak < 2 && coordJump < 6))
                    return new(null, null, null, false, null, $"{currentFloor}굴→{detectedFloor}굴 좌표 갱신 대기");
            }
            if (currentFloor == 0 && detectedFloor == 1 && awaitingEntry)
                EmptyDungeonsEntered++;
            awaitingEntry = false;
            OnEnteredFloor(detectedFloor, obs.ElapsedMs, here, here.ManhattanTo(next.Spawn) <= 4);
            if (detectedFloor == 9 && (previousFloor == 10 || (previousFloor == 0 && here == new TilePos(21, 1))))
            {
                f9BackwarpRecoveryActive = true;
                f9BackwarpRecoveryCycles++;
                PortalRecoveriesTriggered++;
                f9RecoveryStartedMs = obs.ElapsedMs;
                f9PortalSettleUntilMs = Math.Max(f9PortalSettleUntilMs, obs.ElapsedMs + 240);
                if (f9BackwarpRecoveryCycles > 5)
                {
                    Phase = PilotPhase.Paused;
                    return new(null, null, null, true, "10굴→9굴 역워프 복구 5회 초과(포탈 무한루프 차단)", "긴급정지: 10→9 역워프 루프");
                }
            }
        }
        pendingFloor = 0;
        pendingFloorStreak = 0;

        // Wait on Town state too: reset active hunt & residual pack cleanly
        FloorSpec spec = GetFloorSpec(currentFloor);
        long now = obs.ElapsedMs;
        if (options.UseRecordedSweep)
            AdvanceReachedWaypoints(here, spec, now);

        // 9→10 overshoot onto F10 (16,6) or (17,6) return portal: hold=null + bounded single discrete Down tap to F9.
        if (currentFloor == 10 && (here == spec.AvoidPortal || here == new TilePos(17, 6)))
        {
            wasOnF10AvoidPortal = true;
            Phase = PilotPhase.HuntFloor;
            activeLootTarget = null;
            prevCoord = here;
            if (!f10OvershootRecoveryCountedForVisit)
            {
                f10OvershootRecoveryCountedForVisit = true;
                f9PortalRecoveryCount++;
                PortalRecoveriesTriggered++;
            }
            if (f9PortalRecoveryCount > 5)
            {
                Phase = PilotPhase.Paused;
                return new(null, null, null, true, "9굴→10굴 포탈 과진입 복구 5회 초과(포탈 무한루프 차단)", "긴급정지: 9→10 포탈루프");
            }
            if (now < f10OvershootSettleUntilMs || now < nextPortalNudgeMs)
                return new(null, null, null, false, null, $"10굴({here.X},{here.Y}) 오진입 복구 안정화 대기({f9PortalRecoveryCount}/5)");
            nextPortalNudgeMs = now + 650;
            return new(null, GameKey.Down, null, false, null, $"10굴({here.X},{here.Y})→9굴 단발 복귀(↓) ({f9PortalRecoveryCount}/5)", TapDurationMs: 65);
        }
        if (wasOnF10AvoidPortal)
        {
            wasOnF10AvoidPortal = false;
            nextPortalNudgeMs = 0;
        }

        if (currentFloor == 9 && (f9BackwarpRecoveryActive || here == new TilePos(21, 1)))
        {
            prevCoord = here;
            activeLootTarget = null;
            return StepF9BackwarpRecovery(here, spec, obs.AdjacentMonsters, now);
        }

        IReadOnlyCollection<TilePos>? ignoredMonsters = obs.IgnoredMonsterTiles;
        int reachableVisibleMobs = UpdateCombatAndPackState(obs, here, spec, now);
        bool hasCardinalLiveMob = !options.UseRecordedSweep && options.EngageMonsterClusters && (obs.VisibleMonsters is { } cardinalVis
            ? cardinalVis.Any(m => m != spec.ExitPortal && m != spec.AvoidPortal
                && ignoredMonsters?.Contains(m) != true
                && here.ManhattanTo(m) == 1 && spec.HasClearSight(here, m))
            : obs.AdjacentMonsters >= 1);
        bool holdExitForPack = residualClearRequired
            && (reachableVisibleMobs > 0 || activeHuntMobTile is not null || residualPackTargets.Count > 0);
        bool exitRouteReady = waypointIndex >= (options.UseRecordedSweep ? spec.SweepWaypoints.Length - 1 : spec.ExitApproachIndex);
        bool blockExitForCombat = options.EngageMonsterClusters && !committedExitDoorway
            && (activeHuntCardinalEngaged || hasCardinalLiveMob || (options.UseRecordedSweep && exitRouteReady
                && (activeHuntMobTile is not null || HasRecordedCombatAtExit(obs, here, spec))));

        // In the latest run a single Right from (13,19) returned directly to town.
        // If that attempt produces no transition, the existing (13,20) exit still applies.
        if (currentFloor == 10 && !holdExitForPack && !blockExitForCombat && exitRouteReady)
        {
            if (f10SideExitTapAtMs is long attemptedAt && now - attemptedAt < 850)
                return new(null, null, null, false, null, "10굴 동쪽 출구 전환 확인 중");
            if (f10SideExitTapAtMs is null && here == new TilePos(13, 19))
            {
                f10SideExitTapAtMs = now;
                Phase = PilotPhase.HuntFloor;
                prevCoord = here;
                return new(null, GameKey.Right, null, false, null, "10굴 동쪽 출구 단발 이동(→)", TapDurationMs: 100);
            }
        }

        // Generalized doorway/tunnel exit commitment: engage ONLY after actually reaching ExitPortal,
        // then stay committed going north without ever reversing South if stepping into (ExitPortal.X, Y-1..3).
        if (here == spec.ExitPortal && exitRouteReady && !holdExitForPack && !blockExitForCombat)
            committedExitDoorway = true;
        else if (here.X != spec.ExitPortal.X || here.Y > spec.ExitPortal.Y || waypointIndex < spec.ExitApproachIndex)
            committedExitDoorway = false;

        if (!holdExitForPack && !blockExitForCombat && currentFloor == 9 && here.X == spec.ExitPortal.X && here.Y <= 1 && exitRouteReady)
        {
            Phase = PilotPhase.HuntFloor;
            waypointIndex = spec.SweepWaypoints.Length - 1;
            prevCoord = here;
            activeLootTarget = null;
            if (here.Y < spec.ExitPortal.Y)
                return new(null, null, null, false, null, "9굴→10굴 포탈 전환 대기");
            return StepF9DiscreteExit(here, spec, obs.AdjacentMonsters, now);
        }

        if (committedExitDoorway && here.X == spec.ExitPortal.X && here.Y <= spec.ExitPortal.Y && here.Y >= spec.ExitPortal.Y - 3)
        {
            if (currentFloor == 5 || (here.Y < spec.ExitPortal.Y && spec.ExitStepKey == GameKey.Up))
            {
                Phase = PilotPhase.HuntFloor;
                waypointIndex = spec.SweepWaypoints.Length - 1;
                prevCoord = here;
                activeLootTarget = null;
                GameKey? dash = null;
                if (currentFloor == 5 && now >= nextPortalNudgeMs)
                {
                    dash = GameKey.Digit2;
                    nextPortalNudgeMs = now + 750;
                }
                return new(GameKey.Up, dash, null, false, null,
                    currentFloor == 5 ? "5굴 북쪽 출구 접근 (↑ 유지·풍신보)" : $"{currentFloor}굴 출구 문턱 계속 직진(↑)");
            }
        }
        if ((!options.UseRecordedSweep || exitRouteReady) && !holdExitForPack && !blockExitForCombat && here == spec.ExitPortal && currentFloor != 5 && currentFloor != 9)
        {
            Phase = PilotPhase.HuntFloor;
            waypointIndex = spec.SweepWaypoints.Length - 1;
            prevCoord = here;
            activeLootTarget = null;
            GameKey? tap = null;
            if (options.UseRecordedSweep && currentFloor is 2 or 6 && lastCmdHold == GameKey.Up)
                nextPortalNudgeMs = Math.Max(nextPortalNudgeMs, now + 700);
            if (now >= nextPortalNudgeMs)
            {
                tap = spec.ExitStepKey;
                nextPortalNudgeMs = now + (options.UseRecordedSweep && currentFloor is 2 or 6 ? 700 : 300);
            }
            return new(null, tap, null, false, null, $"{currentFloor}굴 출구 통과 대기");
        }

        // Complete this one landing input before routine recovery. Keep the low-HP path immediate.
        bool pendingLandingComma = pendingPickupStep is { KeySequenceSent: true } pendingLanding
            && pendingLanding.Floor == currentFloor && pendingLanding.TargetTile == here
            && obs.LootDrops.Any(d => d.Tile == here && d.Kind == pendingLanding.Kind);
        bool landingPickupDue = (pendingLandingComma || (activeLootTarget == here && !lootTappedOnTile && lootPickupAttempts == 0
            && lootSingleStepFromTile is TilePos from && from.ManhattanTo(here) == 1
            && now - lootSingleStepMs is >= 0 and <= LandingCommaSettleMs + 300)) && obs.HpRatio >= .55;
        if (!landingPickupDue && TrySustain(obs, here) is HyunggaCommand sustain)
        {
            if (sustain.Hold is null)
            {
                combatEdgeStall = null;
                ResetDiscreteStepAttempt();
                lastSteerProgressMs = now;
            }
            return sustain;
        }

        // After clean F10 entry on (16,7) or (17,7), step South to Y>=8 away from (16,6) return portal before hunting.
        if (currentFloor == 10 && f10NeedsSouthClearance)
        {
            if (here.Y >= 8)
            {
                f10NeedsSouthClearance = false;
                f10SouthArrivedAtEntry = false;
                f9PortalRecoveryCount = 0;
            }
            else
            {
                Phase = PilotPhase.HuntFloor;
                prevCoord = here;
                if (!f10SouthArrivedAtEntry)
                {
                    f10SouthArrivedAtEntry = true;
                    f10SouthSettleUntilMs = now + 160;
                }
                if (now < f10SouthSettleUntilMs || now < nextPortalNudgeMs)
                    return new(null, null, null, false, null, $"10굴 입구 안전 이탈 대기 {here}");
                if ((here == spec.Spawn || here == new TilePos(17, 7)) && now < f10SouthSettleUntilMs + 4000)
                {
                    nextPortalNudgeMs = now + 400;
                    return new(null, GameKey.Down, null, false, null, $"10굴 입구 남쪽 이탈 {here}→남쪽", TapDurationMs: 65, TrackStepAttempt: true);
                }
                // Persistent obstruction: head for the safe side without stepping back onto the arrival warp.
                // At (16,7) the west shoulder is the only escape if south stays
                // occupied. Take exactly one step across, then go south immediately.
                if (here == spec.Spawn && spec.AvoidHuntingArea is not null)
                {
                    nextPortalNudgeMs = now + 400;
                    bool triedLeft = lastRecordedMove is { Floor: 10, Direction: GameKey.Left } last && last.From == here;
                    return new(null, triedLeft ? GameKey.Down : GameKey.Left, null, false, null, "10굴 입구 막힘·안전 이탈", TapDurationMs: 65, TrackStepAttempt: true);
                }
                var southGoal = new TilePos(here.X, 8);
                GameKey southDir = SteerTowards(here, southGoal, spec, obs.AdjacentMonsters, now) ?? GameKey.Down;
                if (ShouldDetourBlockedDiscreteStep(here, southDir, obs.AdjacentMonsters, now))
                {
                    southDir = SteerTowards(here, spec.SweepWaypoints[0], spec, obs.AdjacentMonsters, now) ?? GameKey.Down;
                }
                nextPortalNudgeMs = now + 260;
                return new(null, southDir, null, false, null, $"10굴 입구 안전 이탈 {here}→남쪽", TapDurationMs: 65, TrackStepAttempt: true);
            }
        }
        UpdateLootProgressObservations(obs, here, now);
        if (ResolvePendingPickupStep(obs, here, spec, now) is HyunggaCommand pendingWaitCmd)
        {
            prevCoord = here;
            return pendingWaitCmd;
        }
        bool dropAtHere = obs.LootDrops.Any(d => d.Tile == here && d.Kind == activeLootKind);
        if (activeLootTarget == here && lootArrivedTile == here && dropAtHere)
            lootSeenAtArrival = true;
        if (activeLootTarget == here && lootTappedOnTile && !dropAtHere
            && obs.LootDrops.FirstOrDefault(d => d.Tile == here && d.Kind != activeLootKind) is var revealed
            && revealed != default)
        {
            activeLootKind = revealed.Kind;
            lootPickupAttempts = 0;
            lootTappedOnTile = false;
            lootSeenAtArrival = true;
            lootAbsentSinceMs = null;
            completedBurstTarget = null;
            prePickupDistinctAdjacentDrops.Clear();
        }
        bool checkingPickup = activeLootTarget == here && lootTappedOnTile && !dropAtHere;
        if (checkingPickup)
        {
            DetectedLoot? shiftedAdjacent = null;
            foreach (DetectedLoot d in obs.LootDrops)
            {
                if (d.Kind == activeLootKind
                    && d.Tile.ManhattanTo(here) == 1
                    && !prePickupDistinctAdjacentDrops.Contains(d.Tile))
                {
                    shiftedAdjacent = d;
                    break;
                }
            }

            if (shiftedAdjacent is DetectedLoot actual)
            {
                lootAbsentSinceMs = null;
                LootTargetProgress? adjProg = FindLootProgress(currentFloor, actual.Tile, actual.Kind);
                bool reachable = !IsBlacklisted(currentFloor, actual.Tile, now)
                    && !IsLootDeferred(currentFloor, actual.Tile, actual.Kind, here, now, null, obs.LootDrops)
                    && !IsExhaustedDrop(actual.Tile, actual.Kind)
                    && !IsF10DoorwayTile(currentFloor, actual.Tile)
                    && !spec.IsStaticBlocked(actual.Tile)
                    && actual.Tile != spec.AvoidPortal
                    && actual.Tile != spec.ExitPortal
                    && FindPathLengthBfs(here, actual.Tile, spec, now, maxDist: 12,
                        ignoreDynamicBlocks: adjProg is null || adjProg.DeferredEdges.Count == 0,
                        excludedEdges: adjProg?.DeferredEdges) >= 0;

                if (reachable && (lootPickupAttempts < 2 || !lootSeenAtArrival))
                {
                    BlacklistLoot(currentFloor, here, now + 5_000, countFailure: false);
                    if (!lootSeenAtArrival)
                        lootPickupAttempts = 0;
                    activeLootTarget = actual.Tile;
                    activeLootKind = actual.Kind;
                    activeLootBestDist = here.ManhattanTo(actual.Tile);
                    lootLastSeenMs = now;
                    lootChaseWallStartMs = now;
                    lootTappedOnTile = false;
                    lootArrivedTile = null;
                    postLootMoveSuppressUntilMs = 0;
                    prePickupDistinctAdjacentDrops.Clear();
                }
                else
                {
                    int deferMs = reachable ? 12_000 : 20_000;
                    BlacklistLoot(currentFloor, here, now + deferMs, countFailure: true);
                    BlacklistLoot(currentFloor, actual.Tile, now + deferMs, countFailure: false);
                    OnLootAttemptAbandoned(now);
                    activeLootTarget = null;
                    lootTappedOnTile = false;
                    lootArrivedTile = null;
                    postLootMoveSuppressUntilMs = 0;
                    prePickupDistinctAdjacentDrops.Clear();
                }
                checkingPickup = false;
            }
            else
            {
                if (lootSeenAtArrival)
                    lootAbsentSinceMs ??= now;
            }
        }
        else
        {
            lootAbsentSinceMs = null;
        }
        bool pickupConfirmed = checkingPickup && lootAbsentSinceMs is long absentSince && now - absentSince >= 420;
        // Review disappearance while following the next target. A sprite hidden for the
        // entire landing is unconfirmed and must never be added to the confirmed count.
        bool slideFinished = checkingPickup && completedBurstTarget == here && now >= lootPickupReviewAtMs;
        if (lootTappedOnTile && activeLootTarget is TilePos tapped && here != tapped && lootArrivedTile == tapped)
        {
            slideReviews.Add(new SlideReview(tapped, activeLootKind, now, new(prePickupDistinctAdjacentDrops), lootSeenAtArrival)
                { CompletedBurst = true });
            BlacklistLoot(currentFloor, tapped, now + 1800, countFailure: false);
            activeLootTarget = null;
            completedBurstTarget = null;
            lootTappedOnTile = false;
            lootArrivedTile = null;
        }
        bool reviewedSlide = false;
        for (int i = slideReviews.Count - 1; i >= 0; i--)
        {
            var review = slideReviews[i];
            var reappeared = obs.LootDrops.FirstOrDefault(d => d.Kind == review.Kind &&
                (d.Tile == review.Tile || d.Tile == review.ShiftedTile));
            if (reappeared == default && !review.Reappeared && now - review.Since <= 2200
                && prevCoord is TilePos previous)
            {
                // Camera settling can trail a HUD step, including a short time after landing.
                TilePos? scrollFrom = here.ManhattanTo(previous) == 1 ? previous
                    : here == review.Tile && now - review.Since <= 800 && now - lootSingleStepMs <= 1600
                      && lootSingleStepFromTile is TilePos approach && here.ManhattanTo(approach) == 1 ? approach : null;
                if (scrollFrom is TilePos source)
                {
                    var shifted = new TilePos(review.Tile.X + here.X - source.X, review.Tile.Y + here.Y - source.Y);
                    if (!review.Other.Contains(shifted))
                        reappeared = obs.LootDrops.FirstOrDefault(d => d.Kind == review.Kind && d.Tile == shifted);
                }
            }
            if (reappeared != default)
            {
                if (review.CompletedBurst && !review.SeenAtArrival && reappeared.Tile == review.Tile
                    && here.ManhattanTo(review.Tile) == 1
                    && lastLootFrame is { } previousFrame && previousFrame.Floor == currentFloor
                    && now - previousFrame.Ms is > 0 and <= 550
                    && previousFrame.Drops.Any(d => d.Kind == review.Kind && d.Tile == review.Tile)
                    && !spec.IsStaticBlocked(review.Tile) && !IsF10DoorwayTile(currentFloor, review.Tile)
                    && review.Tile != spec.ExitPortal && review.Tile != spec.AvoidPortal
                    && FindPathLengthBfs(here, review.Tile, spec, now, 1) >= 0
                    && retriedBurstDrops.Add((review.Tile, review.Kind)))
                {
                    slideReviews.RemoveAt(i);
                    lootBlacklistUntilMs.Remove((currentFloor, review.Tile));
                    continue;
                }
                if (!review.Reappeared)
                    BlacklistLoot(currentFloor, review.Tile, now + 1800, countFailure: true);
                review.Reappeared = true;
                if (reappeared.Tile != review.Tile) review.ShiftedTile = reappeared.Tile;
                review.AbsentSinceMs = null;
            }
            else
            {
                bool ClearView(TilePos pos) => here != pos && here.ManhattanTo(pos) <= 4
                    && !(here.X == pos.X && here.Y == pos.Y + 1);
                bool observable = ClearView(review.Tile) && (review.ShiftedTile is not TilePos alias || ClearView(alias))
                    && obs.VisibleMonsters?.Contains(review.Tile) != true
                    && (review.ShiftedTile is not TilePos alt || obs.VisibleMonsters?.Contains(alt) != true);
                if (!observable || now - review.LastObservedMs > 1000)
                    review.AbsentSinceMs = null;
                if (observable)
                {
                    review.AbsentSinceMs ??= now;
                    if (now - review.AbsentSinceMs >= 420)
                    {
                        reviewedSlide |= review.SeenAtArrival && !review.Reappeared;
                        lootBlacklistUntilMs.Remove((currentFloor, review.Tile));
                        slideReviews.RemoveAt(i);
                    }
                }
            }
            review.LastObservedMs = now;
        }
        if (slideFinished && !pickupConfirmed)
        {
            slideReviews.Add(new SlideReview(here, activeLootKind, now, new(prePickupDistinctAdjacentDrops), lootSeenAtArrival) { CompletedBurst = completedBurstTarget == here });
            BlacklistLoot(currentFloor, here, now + 1_800, countFailure: false);
        }
        if (pickupConfirmed || slideFinished)
        {
            completedBurstTarget = null;
            activeLootTarget = null;
            lootTappedOnTile = false;
            lootAbsentSinceMs = null;
            lootArrivedTile = null;
            postLootMoveSuppressUntilMs = 0;
            lootSessionConsecutiveFails = 0;
            lootSessionStartedMs = 0;
            prePickupDistinctAdjacentDrops.Clear();
            lootEffortMs.Remove((currentFloor, here));
        }
        long floorTickDtMs = lastFloorStepMs >= 0 ? Math.Clamp(now - lastFloorStepMs, 0, 250) : 0;
        lastFloorStepMs = now;
        HyunggaCommand command = StepDungeonFloor(obs, here, reachableVisibleMobs, hasCardinalLiveMob, floorTickDtMs);
        prevCoord = here;
        string finalNote = command.StatusNote;
        if (lastSkullConfirmedNote is string skullNote)
        {
            lastSkullConfirmedNote = null;
            finalNote = $"{skullNote} · {finalNote}";
        }
        if (slideFinished && !pickupConfirmed)
            finalNote = $"줍기 종료·수거 미확인 · {finalNote}";
        if (pickupConfirmed || reviewedSlide)
            finalNote = $"줍기 입력 후 드랍 소실 확인 · {finalNote}";
        return finalNote == command.StatusNote ? command : command with { StatusNote = finalNote };
    }

    private HyunggaCommand? TrySustain(in HyunggaObservation obs, TilePos here)
    {
        // Emergency or queued HP heal (`7`) regardless of phase (except while modal open).
        if (!obs.ParchmentModalOpen)
        {
            if (healBurstRemaining > 0 && obs.ElapsedMs >= nextHealTapMs)
            {
                if (obs.HpRatio >= 0.90)
                {
                    healBurstRemaining = 0;
                }
                else
                {
                    healBurstRemaining--;
                    nextHealTapMs = obs.ElapsedMs + 160;
                    return SustainCommand(obs, here, GameKey.Digit7, $"체력 회복(7) HP:{obs.HpRatio:P0}");
                }
            }

            if (obs.HpRatio > 0 && obs.HpRatio < 0.70 && obs.ElapsedMs >= nextHealTapMs)
            {
                nextHealTapMs = obs.ElapsedMs + 180;
                return SustainCommand(obs, here, GameKey.Digit7, $"긴급 체력 회복(7) HP:{obs.HpRatio:P0}");
            }

            // MP below threshold -> cast `1` (공력증강) then queue 5x `7`.
            if (obs.MpRatio > 0 && obs.MpRatio < options.MpThreshold
                && obs.HpRatio >= 0.55
                && obs.ElapsedMs - lastDigit1Ms >= 2500)
            {
                lastDigit1Ms = obs.ElapsedMs;
                healBurstRemaining = 5;
                nextHealTapMs = obs.ElapsedMs + 220;
                SustainsTriggered++;
                return SustainCommand(obs, here, GameKey.Digit1, $"마력 회복(1+7x5) MP:{obs.MpRatio:P0}");
            }
        }

        return null;
    }

    private HyunggaCommand SustainCommand(in HyunggaObservation obs, TilePos here, GameKey key, string note)
    {
        GameKey? travel = null;
        if (options.UseRecordedSweep && currentFloor > 0 && waypointIndex < GetFloorSpec(currentFloor).ExitApproachIndex
            && lastCmdHold is GameKey direction && activeHuntMobTile is null && activeLootTarget is null
            && obs.LootDrops.Count == 0 && obs.PinkBalloon is null && obs.NearbyMonsters == 0 && obs.AdjacentMonsters == 0
            && obs.HpRatio >= 0.55 && !f10NeedsSouthClearance)
        {
            FloorSpec spec = GetFloorSpec(currentFloor);
            TilePos checkpoint = spec.SweepWaypoints[waypointIndex];
            int distance = here.ManhattanTo(checkpoint);
            if (distance >= 3 && StepTileOffset(here, direction, distance) == checkpoint
                && IsDashLaneClear(here, direction, 2, spec, obs.ElapsedMs))
                travel = direction;
        }

        Phase = PilotPhase.SustainMpHp;
        if (travel is null)
            lastSteerProgressMs = obs.ElapsedMs;
        prevCoord = here;
        return new(travel, key, null, false, null, note);
    }

    private void OnEnteredFloor(int floor, long nowMs, TilePos here, bool freshEntry)
    {
        currentFloor = floor;
        FloorSpec spec = GetFloorSpec(floor);
        waypointIndex = freshEntry ? 0 : ChooseBestStartWaypointIndex(spec, here);
        lastRecordedMove = null;
        attemptedF8Crossing = false;
        f8CrossingWaitUntil = 0;
        f8LaunchApproachSince = null;
        if (options.UseRecordedSweep && freshEntry)
            prevCoord = here;
        checkpointTapFrom = null;
        waypointStartedMs = nowMs;
        activeLootTarget = null;
        activeLootKind = LootKind.Hobak;
        activeLootBestDist = int.MaxValue;
        lootLastTickMs = 0;
        lootLastSeenMs = 0;
        lootAbsentSinceMs = null;
        lootChaseWallStartMs = 0;
        lootPickupAttempts = 0;
        lootTappedOnTile = false;
        lootPickupReviewAtMs = 0;
        lootShiftCandidate = null;
        lootShiftStreak = 0;
        pendingPickupStep = null;
        lootProgressEntries.Clear();
        lootEffortMs.Clear();
        blockedEdgesUntilMs.Clear();
        mixedInputBlockedUntilMs.Clear();
        blockedEdgeStrikes.Clear();
        lastSteerFrom = null;
        lastSteerDir = null;
        lastSteerProgressMs = nowMs;
        sameTileSinceMs = nowMs;
        lastFacingDir = null;
        pinkChaseStartedMs = 0;
        pinkCooldownUntilMs = 0;
        nextPinkAttackMs = 0;
        lastPinkTile = null;
        lastPinkSeenMs = 0;
        clusterCooldownUntilMs = 0;
        clusterBlacklistUntilMs.Clear();
        prePickupDistinctAdjacentDrops.Clear();
        prevFrameIgnoredLoot.Clear();
        trackedLootSight = null;
        nextPortalNudgeMs = 0;
        committedExitDoorway = false;
        floorEnteredMs = nowMs;
        lowMonstersSinceMs = null;
        lastDashMs = nowMs - 2500;
        consecutiveSameHoldTicks = 0;
        lootSingleStepFromTile = null;
        lootSingleStepMs = 0;
        lootSingleStepSentMs = null;
        discreteAttemptTile = null;
        discreteAttemptDir = null;
        discreteAttemptSinceMs = 0;
        discreteAttemptCount = 0;
        discreteAttemptLastTapMs = 0;
        lootArrivedTile = null;
        lootArrivedAtMs = 0;
        slideReviews.Clear();
        retriedBurstDrops.Clear();
        completedBurstTarget = null;
        distantApproachRetries.Clear();
        postLootMoveSuppressUntilMs = 0;
        lootSessionStartedMs = 0;
        lootSessionConsecutiveFails = 0;
        lootCooldownUntilMs = 0;
        activeHuntMobTile = null;
        activeHuntLastSeenMs = 0;
        activeHuntApproachStartedMs = 0;
        activeHuntMissingSinceMs = null;
        activeHuntCardinalEngaged = false;
        lootArrivalCorrected = false;
        combatEdgeStall = null;
        lastStallRecordedMoveMs = -1;
        residualClearRequired = false;
        unreachableResidualOnlySinceMs = null;
        prevFrameDeathSkulls.Clear();
        recentSkullHandledUntilMs.Clear();
        prevFrameVisibleMobs.Clear();
        residualPackTargets.Clear();
        prePickupDistinctAdjacentDrops.Clear();
        prevFrameIgnoredLoot.Clear();
        trackedLootSight = null;
        waypointPauseBudgetMs = 0;
        lastFloorStepMs = -1;
        lastSkullConfirmedNote = null;
        wasOnF10AvoidPortal = floor == 10 && (here == spec.AvoidPortal || here == new TilePos(17, 6));
        f9PortalArrivalTile = null;
        f9LastPortalTapTile = null;
        f9LastPortalTapMs = 0;
        f9BackwarpRecoveryActive = false;
        f9StallTile = null;
        f9StallDir = null;
        f9StallAttemptsOnTile = 0;
        f10OvershootRecoveryCountedForVisit = false;
        f10OvershootSettleUntilMs = 0;
        f10SideExitTapAtMs = null;
        if (floor == 9)
        {
            f9PortalSettleUntilMs = !freshEntry && here.X == spec.ExitPortal.X && here.Y <= 3 ? nowMs + 280 : 0;
            f10NeedsSouthClearance = false;
            f10SouthArrivedAtEntry = false;
        }
        else if (floor == 10)
        {
            f9PortalSettleUntilMs = 0;
            f10NeedsSouthClearance = here.Y <= 7;
            f10SouthArrivedAtEntry = here == spec.Spawn || here == new TilePos(17, 7);
            f10SouthSettleUntilMs = f10SouthArrivedAtEntry ? nowMs + 160 : 0;
            if (here == spec.AvoidPortal || here == new TilePos(17, 6))
                f10OvershootSettleUntilMs = nowMs + 200;
            else if (here.Y >= 8)
            {
                f9PortalRecoveryCount = 0;
            }
        }
        else
        {
            f9PortalRecoveryCount = 0;
            f9BackwarpRecoveryCycles = 0;
            f9PortalSettleUntilMs = 0;
            f10NeedsSouthClearance = false;
            f10SouthArrivedAtEntry = false;
        }
    }

    private void RecordDiscreteStepAttempt(TilePos here, GameKey dir, long nowMs, bool held)
    {
        if (discreteAttemptTile != here || discreteAttemptDir != dir)
        {
            discreteAttemptTile = here;
            discreteAttemptDir = dir;
            discreteAttemptSinceMs = nowMs;
            discreteAttemptCount = 1;
            discreteAttemptMixedInput = false;
        }
        else
        {
            discreteAttemptCount++;
            discreteAttemptMixedInput |= held != discreteAttemptLastHeld;
        }
        discreteAttemptLastTapMs = nowMs;
        discreteAttemptLastHeld = held;
    }

    private void ResetDiscreteStepAttempt()
    {
        discreteAttemptTile = null;
        discreteAttemptDir = null;
        discreteAttemptSinceMs = 0;
        discreteAttemptCount = 0;
        discreteAttemptLastTapMs = 0;
        discreteAttemptLastHeld = false;
        discreteAttemptMixedInput = false;
    }

    private bool ShouldDetourBlockedDiscreteStep(TilePos here, GameKey dir, int closeMonsters, long nowMs)
    {
        if (discreteAttemptTile != here || discreteAttemptDir != dir || discreteAttemptCount == 0)
            return false;

        int minAttempts = closeMonsters >= 1 ? 3 : 2;
        long settleWaitMs = closeMonsters >= 1 ? 240 : 220;
        long totalWindowMs = closeMonsters >= 1 ? 720 : 480;
        if (discreteAttemptCount < minAttempts
            || (!discreteAttemptLastHeld && nowMs - discreteAttemptLastTapMs < settleWaitMs)
            || nowMs - discreteAttemptSinceMs < totalWindowMs)
            return false;

        int strikes = blockedEdgeStrikes.GetValueOrDefault((here, dir)) + 1;
        blockedEdgeStrikes[(here, dir)] = strikes;
        long ttl = BlockedEdgeTtl(closeMonsters, strikes);
        blockedEdgesUntilMs[(here, dir)] = nowMs + ttl;
        if (discreteAttemptMixedInput)
            mixedInputBlockedUntilMs[(here, dir)] = nowMs + ttl;
        StuckDetoursTriggered++;
        ResetDiscreteStepAttempt();
        return true;
    }

    private HyunggaCommand StepF9BackwarpRecovery(TilePos here, FloorSpec spec, int closeMonsters, long nowMs)
    {
        Phase = PilotPhase.HuntFloor;
        waypointIndex = spec.SweepWaypoints.Length - 1;
        lastSteerProgressMs = nowMs;

        if (f9StallTile != here)
        {
            f9StallTile = here;
            f9StallDir = null;
            f9StallAttemptsOnTile = 0;
            f9PortalSettleUntilMs = Math.Max(f9PortalSettleUntilMs, nowMs + 180);
        }

        if (nowMs < f9PortalSettleUntilMs || nowMs < nextPortalNudgeMs)
            return new(null, null, null, false, null, $"9굴 역워프 복귀 키 해제·안정화 대기 {here}");

        if (f9StallAttemptsOnTile >= 8 || (f9RecoveryStartedMs > 0 && nowMs - f9RecoveryStartedMs >= 16_000))
        {
            Phase = PilotPhase.Paused;
            return new(null, null, null, true,
                $"9굴 역워프 복귀 실패 상한 초과 ({here} 좌표 정체 {f9StallAttemptsOnTile}회)",
                "긴급정지: 9굴 복귀 실패");
        }

        // Exit recovery state once back on verified discrete portal approach column (20,2) or (20,3).
        if (here == new TilePos(20, 2) || here == new TilePos(20, 3))
        {
            f9BackwarpRecoveryActive = false;
            return StepF9DiscreteExit(here, spec, closeMonsters, nowMs);
        }

        GameKey? chosen = null;
        if (here == new TilePos(21, 1) && !IsEdgeBlocked(here, GameKey.Down, nowMs) && spec.CanStep(here, GameKey.Down))
            chosen = GameKey.Down;
        else if (here == new TilePos(21, 2))
        {
            if (!IsEdgeBlocked(here, GameKey.Down, nowMs) && spec.CanStep(here, GameKey.Down))
                chosen = GameKey.Down;
            else if (!IsEdgeBlocked(here, GameKey.Left, nowMs) && spec.CanStep(here, GameKey.Left))
                chosen = GameKey.Left;
        }
        else if (here == new TilePos(21, 3) && !IsEdgeBlocked(here, GameKey.Left, nowMs) && spec.CanStep(here, GameKey.Left))
            chosen = GameKey.Left;
        else if (here == new TilePos(19, 1))
        {
            if (!IsEdgeBlocked(here, GameKey.Right, nowMs) && spec.CanStep(here, GameKey.Right))
                chosen = GameKey.Right;
            else if (!IsEdgeBlocked(here, GameKey.Down, nowMs) && spec.CanStep(here, GameKey.Down))
                chosen = GameKey.Down;
        }

        TilePos recoveryGoal = new(20, 2);
        chosen ??= SteerTowards(here, recoveryGoal, spec, closeMonsters, nowMs);
        if (chosen is GameKey candidate && ShouldDetourBlockedDiscreteStep(here, candidate, closeMonsters, nowMs))
            chosen = SteerTowards(here, recoveryGoal, spec, closeMonsters, nowMs) ?? candidate;

        if (chosen is not GameKey dir)
        {
            Phase = PilotPhase.Paused;
            return new(null, null, null, true, $"9굴 역워프 복귀 경로 없음 ({here})", "긴급정지: 9굴 복귀 실패");
        }

        if (f9StallDir == dir)
            F9FixedCoordWallEmits++;
        f9StallDir = dir;
        f9StallAttemptsOnTile++;
        nextPortalNudgeMs = nowMs + 240;
        return new(null, dir, null, false, null, $"9굴 역워프 복귀({dir}) {here}->{recoveryGoal}", TapDurationMs: 65, TrackStepAttempt: true);
    }

    private HyunggaCommand StepF9DiscreteExit(TilePos here, FloorSpec spec, int closeMonsters, long nowMs)
    {
        Phase = PilotPhase.HuntFloor;
        waypointIndex = spec.SweepWaypoints.Length - 1;
        lastSteerProgressMs = nowMs;
        if (f9PortalArrivalTile != here)
        {
            f9PortalArrivalTile = here;
            int settleMs = here == spec.ExitPortal ? 200 : 180;
            f9PortalSettleUntilMs = Math.Max(f9PortalSettleUntilMs, nowMs + settleMs);
        }

        if (nowMs < f9PortalSettleUntilMs || nowMs < nextPortalNudgeMs)
            return new(null, null, null, false, null, $"9굴 출구 단발 제동 대기 {here}->{spec.ExitPortal}");

        TilePos launchSouth = new(spec.ExitPortal.X, spec.ExitPortal.Y + 1);
        if (here == spec.ExitPortal || here == launchSouth)
        {
            if (f9LastPortalTapTile is { } tapFrom && (tapFrom == spec.ExitPortal || tapFrom == launchSouth)
                && nowMs - f9LastPortalTapMs < 1350)
                return new(null, null, null, false, null, $"9굴 출구 단발 이동 반영 대기 {here}");
            f9LastPortalTapTile = here;
            f9LastPortalTapMs = nowMs;
            nextPortalNudgeMs = nowMs + 240;
            return new(null, GameKey.Up, null, false, null, "9굴→10굴 출구 단발 진입(↑)", TapDurationMs: 77, TrackStepAttempt: true);
        }

        GameKey moveDir = SteerTowards(here, spec.ExitPortal, spec, closeMonsters, nowMs) ?? GameKey.Up;
        if (ShouldDetourBlockedDiscreteStep(here, moveDir, closeMonsters, nowMs))
            moveDir = SteerTowards(here, spec.ExitPortal, spec, closeMonsters, nowMs) ?? moveDir;

        if (f9LastPortalTapTile == here && nowMs - f9LastPortalTapMs < 240)
            return new(null, null, null, false, null, $"9굴 출구 단발 이동 반영 대기 {here}");

        f9LastPortalTapTile = here;
        f9LastPortalTapMs = nowMs;
        nextPortalNudgeMs = nowMs + 240;
        return new(null, moveDir, null, false, null, $"9굴 출구 1칸 단발 접근({moveDir}) {here}->{spec.ExitPortal}", TapDurationMs: 65, TrackStepAttempt: true);
    }

    private static int ChooseBestStartWaypointIndex(FloorSpec spec, TilePos here)
    {
        // Usually starts at index 0; if already halfway across the floor on resume, pick the nearest ahead waypoint.
        if (here.ManhattanTo(spec.Spawn) <= 4)
            return 0;

        int bestIdx = 0;
        int bestDist = int.MaxValue;
        for (int i = 0; i < spec.SweepWaypoints.Length; i++)
        {
            int d = here.ManhattanTo(spec.SweepWaypoints[i]);
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private HyunggaCommand StepTown(in HyunggaObservation obs, TilePos here)
    {
        if (obs.ParchmentModalOpen)
        {
            Phase = PilotPhase.SelectEmptyDungeon;
            if (modalEnteredMs == 0)
            {
                modalEnteredMs = Math.Max(1, obs.ElapsedMs);
                nextModalActionMs = Math.Max(nextModalActionMs, obs.ElapsedMs + 180);
                modalScrollClicks = 0;
            }

            if (obs.ElapsedMs < nextModalActionMs)
                return new HyunggaCommand(null, null, null, false, null, "던전 목록 확인 중");

            if (obs.EmptyModalRowClick is ClickTarget emptyClick)
            {
                emptyWaitRetries = 0;
                modalScrollClicks = 0;
                modalEnteredMs = 0;
                awaitingEntry = true;
                nextModalActionMs = obs.ElapsedMs + 600;
                return new HyunggaCommand(null, GameKey.Enter, emptyClick, false, null, $"비었음 선택 입장: {obs.ModalSummary}");
            }

            // NEVER enter an occupied row: scroll down to check more entries, else close & wait.
            if (modalScrollClicks < 4)
            {
                modalScrollClicks++;
                nextModalActionMs = obs.ElapsedMs + 320;
                return new HyunggaCommand(null, null, HyunggaHud.ScrollDownClick, false, null, $"비었음 없음 -> 목록 스크롤({modalScrollClicks}/4): {obs.ModalSummary}");
            }

            emptyWaitRetries++;
            modalEnteredMs = 0;
            modalScrollClicks = 0;
            if (emptyWaitRetries >= 4)
            {
                Phase = PilotPhase.Paused;
                return new HyunggaCommand(null, GameKey.Escape, null, true, "빈 흉가 던전이 없어 겹사 방지를 위해 대기/일시정지", "빈방없음 일시정지");
            }

            modalWaitUntilMs = obs.ElapsedMs + 15000;
            return new HyunggaCommand(null, GameKey.Escape, null, false, null, $"전체 점유중 -> 15초 대기({emptyWaitRetries}/4)");
        }

        modalEnteredMs = 0;
        Phase = PilotPhase.TownWalkEntrance;
        if (obs.ElapsedMs < modalWaitUntilMs)
            return new HyunggaCommand(null, null, null, false, null, "빈 방 재시도 대기 중");

        if (awaitingEntry && obs.ElapsedMs < nextModalActionMs)
            return new(null, null, null, false, null, "빈방 입장 확인 중");

        if (here == HyunggaMaps.TownEntrance || here == HyunggaMaps.TownEntranceAlt)
        {
            if (obs.ElapsedMs - lastEntrancePushMs >= 350)
            {
                lastEntrancePushMs = obs.ElapsedMs;
                return new HyunggaCommand(null, GameKey.Up, null, false, null, "흉가 입구 진입 시도(Up)");
            }
            return new HyunggaCommand(null, null, null, false, null, "흉가 입구 대기");
        }

        TilePos entrance = here.ManhattanTo(HyunggaMaps.TownEntranceAlt) < here.ManhattanTo(HyunggaMaps.TownEntrance)
            ? HyunggaMaps.TownEntranceAlt : HyunggaMaps.TownEntrance;
        GameKey? move = SteerTowards(here, entrance, spec: null, obs.AdjacentMonsters, obs.ElapsedMs);
        return new HyunggaCommand(move, null, null, false, null, $"흉가 입구 이동 {here} -> {entrance}");
    }

    private void PauseWaypointTimer(long nowMs, long dtMs, long capMs = 12_000)
    {
        if (dtMs <= 0 || waypointPauseBudgetMs >= capMs)
            return;
        long grant = Math.Min(dtMs, capMs - waypointPauseBudgetMs);
        waypointStartedMs += grant;
        waypointPauseBudgetMs += grant;
    }

    private void AdvanceReachedWaypoints(TilePos here, FloorSpec spec, long nowMs)
    {
        while (waypointIndex < spec.SweepWaypoints.Length - 1)
        {
            TilePos curWp = spec.SweepWaypoints[waypointIndex];
            bool intermediateReached = options.UseRecordedSweep
                ? CrossedCheckpoint(here, curWp, spec)
                : waypointIndex < spec.ExitApproachIndex
                    && here.ManhattanTo(curWp) <= 1 && spec.HasClearSight(here, curWp);
            if (here == curWp || intermediateReached)
            {
                waypointIndex++;
                waypointStartedMs = nowMs;
                waypointPauseBudgetMs = 0;
                continue;
            }
            break;
        }
    }

    private bool CrossedCheckpoint(TilePos here, TilePos checkpoint, FloorSpec spec)
    {
        if (prevCoord is not TilePos from || lastCmdHold is not GameKey dir
            || from.ManhattanTo(here) is 0 or > 5)
            return false;
        bool passed = false;
        for (int step = 0; step < 5 && spec.CanStep(from, dir); step++)
        {
            from = StepTile(from, dir);
            passed |= from == checkpoint;
            if (from == here)
                return passed;
        }
        return false;
    }

    private HyunggaCommand StepDungeonFloor(
        in HyunggaObservation obs,
        TilePos here,
        int reachableVisibleMobs,
        bool hasCardinalLiveMob,
        long floorTickDtMs)
    {
        FloorSpec spec = GetFloorSpec(currentFloor);
        PruneClusterBlacklist(obs.ElapsedMs);

        // Step off a back-portal immediately if spawned on top or nudged near AvoidPortal.
        if (spec.AvoidPortal is TilePos avoid && here == avoid)
        {
            GameKey? stepOff = SteerTowards(here, spec.Spawn, spec, obs.AdjacentMonsters, obs.ElapsedMs);
            lastFacingDir = stepOff;
            return new(stepOff, null, null, false, null, $"{currentFloor}굴 역주행 포탈 이탈");
        }

        long nowMs = obs.ElapsedMs;
        if (!options.UseRecordedSweep)
            AdvanceReachedWaypoints(here, spec, nowMs);
        if (spec.AvoidHuntingArea?.Contains(here) == true)
        {
            TilePos escape = here.X == 15 ? new(15, 10) : spec.SweepWaypoints[waypointIndex];
            var exitCorner = SteerTowards(here, escape, spec, obs.AdjacentMonsters, nowMs);
            return new(exitCorner, null, null, false, null, "10굴 입구 왼쪽 좁은 통로 이탈");
        }
        bool holdExitForPack = residualClearRequired
            && (reachableVisibleMobs > 0 || activeHuntMobTile is not null || residualPackTargets.Count > 0);
        bool blockExitForCombat = !options.UseRecordedSweep && options.EngageMonsterClusters && (activeHuntCardinalEngaged || hasCardinalLiveMob);

        // Finish the last steps toward the portal unless an unblacklisted drop is right nearby, we hold for a pack/combat, or we aren't stalled.
        bool hasNearbyUnblacklistedDrop = activeLootTarget is not null
            || obs.LootDrops.Any(d => !IsBlacklisted(currentFloor, d.Tile, nowMs)
                && d.Tile != spec.AvoidPortal
                && d.Tile != spec.ExitPortal
                && !spec.IsStaticBlocked(d.Tile)
                && d.Tile.ManhattanTo(here) <= 4);
        bool exitingTooSlow = waypointIndex == spec.SweepWaypoints.Length - 1 && nowMs - waypointStartedMs > 5000;
        if (!options.UseRecordedSweep && !holdExitForPack && !blockExitForCombat && waypointIndex >= spec.ExitApproachIndex && here.ManhattanTo(spec.ExitPortal) <= 2
            && (!hasNearbyUnblacklistedDrop || exitingTooSlow))
        {
            waypointIndex = spec.SweepWaypoints.Length - 1;
            if (currentFloor == 9 && here.X == spec.ExitPortal.X && here.Y <= 3)
                return StepF9DiscreteExit(here, spec, obs.AdjacentMonsters, nowMs);
            GameKey? move = SteerTowards(here, spec.ExitPortal, spec, obs.AdjacentMonsters, nowMs);
            return new(move, null, null, false, null, $"{currentFloor}굴 출구 접근");
        }

        // Priority 1a: If a drop is already under our feet, grab it before chasing anything else.
        bool lootUnderFoot = !IsBlacklisted(currentFloor, here, nowMs)
            && (obs.LootDrops.Any(d => d.Tile == here)
                || (activeLootTarget is TilePos curUnder && curUnder == here && (lootTappedOnTile || nowMs - lootLastSeenMs <= 500)));

        bool recordedCombat = options.UseRecordedSweep && options.EngageMonsterClusters && !committedExitDoorway;
        bool recordedCombatFirst = false;
        bool finishingPickup = options.UseRecordedSweep && activeLootTarget is TilePos trackedLoot
            && nowMs - lootLastSeenMs <= 1200 && here.ManhattanTo(trackedLoot) <= 3
            && !IsBlacklisted(currentFloor, trackedLoot, nowMs);
        if (recordedCombat && !lootUnderFoot)
        {
            // Before contact, allow a pickup one step away. Once a mob enters spell range
            // keep the fight, including the existing occlusion grace for an engaged mob.
            bool closePickup = finishingPickup;
            bool approaching = activeHuntMobTile is not null;
            bool stillInContact = activeHuntCardinalEngaged && activeHuntMobTile is TilePos engagedTile
                && here.ManhattanTo(engagedTile) == 1 && spec.HasClearSight(here, engagedTile);
            bool committedFight = approaching && (stillInContact ||
                RecordedCombatCandidates(obs, here, spec).Any(m => here.ManhattanTo(m) == 1 && spec.HasClearSight(here, m)));
            if (!closePickup && !committedFight)
            {
                bool targetOccluded = activeHuntMobTile is TilePos pursuit
                    && obs.VisibleMonsters?.Contains(pursuit) != true;
                int pickupRadius = targetOccluded ? 1 : 2;
                TilePos? ahead = approaching && lastRecordedMove is { } last && last.Floor == currentFloor
                    && nowMs - last.Ms <= 550 && StepTile(last.From, last.Direction) == here
                    ? StepTileOffset(here, last.Direction, 2) : null;
                closePickup = obs.LootDrops.Any(d => (here.ManhattanTo(d.Tile) <= pickupRadius || d.Tile == ahead)
                    && !IsBlacklisted(currentFloor, d.Tile, nowMs)
                    && !IsExhaustedDrop(d.Tile, d.Kind)
                    && !IsF10DoorwayTile(currentFloor, d.Tile)
                    && d.Tile != spec.AvoidPortal && d.Tile != spec.ExitPortal
                    && FindPathLengthBfs(here, d.Tile, spec, nowMs, maxDist: d.Tile == ahead ? 2 : pickupRadius) >= 0);
            }
            recordedCombatFirst = committedFight || !closePickup;
            if (recordedCombatFirst && TryStepRecordedCombat(obs, here, spec, out HyunggaCommand engaged))
            {
                Phase = PilotPhase.HuntFloor;
                return engaged;
            }
        }

        // Priority 2a: Engaged live cardinal combat MUST NEVER chase distant drops or flee to exit.
        if (!options.UseRecordedSweep && !lootUnderFoot && blockExitForCombat
            && TryStepUniformCombat(obs, here, spec, nowMs, floorTickDtMs, out HyunggaCommand activeCombatCmd))
            return activeCombatCmd;

        // In the recorded sweep, only handle a currently visible, adjacent pink balloon.
        bool canHandlePinkBalloon = !options.UseRecordedSweep
            || (options.EngageMonsterClusters && waypointIndex < spec.ExitApproachIndex
                && obs.PinkBalloon is DetectedPinkBalloon balloon && here.ManhattanTo(balloon.Tile) <= 1);
        if (canHandlePinkBalloon && !lootUnderFoot && !finishingPickup && !blockExitForCombat
            && TryStepPinkBalloon(obs, here, spec, floorTickDtMs, out HyunggaCommand pinkCmd))
            return pinkCmd;

        // Priority 1c: Pick up dropped 호박 / 진호박 nearby (committed even when occluded behind 2-tile tall sprite/fireball).
        bool allowRecordedPickup = options.UseRecordedSweep && !activeHuntCardinalEngaged && !committedExitDoorway;
        if ((!blockExitForCombat || lootUnderFoot || allowRecordedPickup) && TryUpdateLootTarget(obs, here, spec, out DetectedLoot? lootObj))
        {
            Phase = PilotPhase.LootPickup;
            TilePos targetTile = activeLootTarget!.Value;
            foreach (var drop in obs.LootDrops)
            {
                if (drop.Tile == targetTile && drop.Kind == activeLootKind)
                {
                    trackedLootSight = (drop, nowMs);
                    break;
                }
            }

            if (here.ManhattanTo(targetTile) == 0)
            {
                PauseWaypointTimer(nowMs, floorTickDtMs);
                lastSteerProgressMs = nowMs;
                if (lootArrivedTile != here)
                {
                    lootArrivedTile = here;
                    lootSeenAtArrival = false;
                    if (lootSingleStepFromTile is null || nowMs - lootSingleStepMs > 1200)
                        prePickupDistinctAdjacentDrops.Clear();
                    if (lastLootFrame is { } before && before.Floor == currentFloor && nowMs - before.Ms <= 550
                        && before.Drops.Any(d => d.Kind == activeLootKind && d.Tile == here))
                    {
                        foreach (var d in before.Drops)
                            if (d.Kind == activeLootKind && d.Tile.ManhattanTo(here) == 1)
                                prePickupDistinctAdjacentDrops.Add(d.Tile);
                    }
                    lootArrivedAtMs = nowMs;
                }
                if (obs.LootDrops.Any(d => d.Tile == here && d.Kind == activeLootKind))
                    lootSeenAtArrival = true;
                if (!lootTappedOnTile && obs.LootDrops.Any(d => d.Kind == activeLootKind && d.Tile == here))
                {
                    foreach (DetectedLoot other in obs.LootDrops)
                    {
                        if (other.Kind == activeLootKind && other.Tile.ManhattanTo(here) == 1)
                            prePickupDistinctAdjacentDrops.Add(other.Tile);
                    }
                }
                if (lootAbsentSinceMs.HasValue)
                    return new(null, null, null, false, null, "줍기 후 같은 칸 재확인");
                if (lootTappedOnTile || lootPickupAttempts >= 2)
                {
                    if (lootTappedOnTile && nowMs < lootPickupReviewAtMs)
                        return new(null, null, null, false, null, $"{currentFloor}굴 줍기 결과 확인 {here}");
                    bool stillVisible = obs.LootDrops.Any(d => d.Tile == targetTile);
                    BlacklistLoot(currentFloor, targetTile, nowMs + (stillVisible ? 18_000 : 1_800), countFailure: stillVisible);
                    if (stillVisible)
                    {
                        var onTileProg = GetOrCreateLootProgress(currentFloor, targetTile, activeLootKind, nowMs, obs.LootDrops);
                        DeferLootProgress(onTileProg, currentFloor, targetTile, nowMs, 18_000, "still_visible_on_tile", blacklist: false);
                        RecordLootDiagnostic(targetTile, activeLootKind, null, null, "on_tile", "release_deferred",
                            onTileProg.TotalApproachAttempts, 0, "still_visible_on_tile");
                        slideReviews.Add(new SlideReview(targetTile, activeLootKind, nowMs,
                            new(prePickupDistinctAdjacentDrops), lootSeenAtArrival)
                            { Reappeared = true, CompletedBurst = completedBurstTarget == targetTile });
                        OnLootAttemptAbandoned(nowMs);
                    }
                    activeLootTarget = null;
                    completedBurstTarget = null;
                    lootArrivedTile = null;
                    lootArrivalCorrected = false;
                    prePickupDistinctAdjacentDrops.Clear();
                    return new(null, null, null, false, null, stillVisible ? "줍기 후 드랍 잔존·해당 칸 유예" : "줍기 종료·수거 미확인");
                }
                // Never fire Comma while consecutive directional Hold ticks are active; brake for 1 tick so the sprite stops on the tile.
                if (lastCmdHold is not null && consecutiveSameHoldTicks >= 2)
                    return new(null, null, null, false, null, $"{currentFloor}굴 줍기 정지 확인 {here}");
                // The coordinate HUD can arrive before the character finishes the last tile.
                // Wait for the walk animation to settle across all axes (and check visible foot progress when available).
                if (nowMs - lootSingleStepMs is >= 0 and < LandingCommaSettleMs + 300
                    && lootSingleStepFromTile is TilePos source && source.ManhattanTo(here) == 1)
                {
                    if (lootSingleStepSentMs.HasValue && nowMs - lootSingleStepMs < LandingCommaSettleMs)
                        return new(null, null, null, false, null, $"{currentFloor}굴 줍기 발 위치 확인 {here}");
                    if (obs.ObservedFoot is { } foot)
                    {
                        int sx = here.X - source.X, sy = here.Y - source.Y;
                        bool fixedAxis = sx != 0
                            ? spec.MaxX <= 24 || here.X <= 12 || here.X >= spec.MaxX - 12
                            : spec.MaxY <= 14 || here.Y <= 7 || here.Y >= spec.MaxY - 7;
                        if (fixedAxis && !obs.LootDrops.Any(d => d.Kind == activeLootKind && d.Tile == here))
                        {
                            var center = HyunggaVision.ComputeExactPlayerFoot(currentFloor, here.X, here.Y);
                            int remaining = (center.X - foot.X) * sx + (center.Y - foot.Y) * sy;
                            if (remaining is >= 14 and <= 78)
                                return new(null, null, null, false, null, $"{currentFloor}굴 줍기 발 위치 확인 {here}");
                        }
                        foreach (var drop in obs.LootDrops)
                        {
                            if (drop.Tile != here || drop.Kind != activeLootKind) continue;
                            int dx = drop.PixelX - foot.X, dy = drop.PixelY - foot.Y;
                            if (dx * sx + dy * sy is >= 16 and <= 77 && Math.Abs(dx * sy - dy * sx) <= 23)
                                return new(null, null, null, false, null, $"{currentFloor}굴 줍기 발 위치 확인 {here}");
                        }
                    }
                }
                completedBurstTarget = lootSingleStepFromTile is TilePos origin && origin.ManhattanTo(here) == 1 && nowMs - lootSingleStepMs <= 1200 ? here : null;
                lootTappedOnTile = true;
                lootPickupAttempts++;
                var tapProg = GetOrCreateLootProgress(currentFloor, targetTile, activeLootKind, nowMs, obs.LootDrops);
                tapProg.OnTileCommasSent++;
                tapProg.LastAttemptMs = nowMs;
                RecordLootDiagnostic(targetTile, activeLootKind, "on_tile", "comma_tap", "on_tile", "pickup_on_tile",
                    tapProg.TotalApproachAttempts + tapProg.OnTileCommasSent, 0, tapProg.DeferralReason);
                lootPickupReviewAtMs = nowMs + 250;
                postLootMoveSuppressUntilMs = lootPickupAttempts == 2 ? 0 : nowMs + 160;
                lootAbsentSinceMs = null;
                PickupsAttempted++;
                return new HyunggaCommand(null, options.PickupKey, null, false, null, $"{currentFloor}굴 줍기({lootObj?.Kind}) {here}", TapDurationMs: 45);
            }
            else
            {
                lootArrivedTile = null;
                if (nowMs < postLootMoveSuppressUntilMs)
                    return new(null, null, null, false, null, "줍기 입력 직후 이동 억제 대기");
                int curDist = here.ManhattanTo(targetTile);
                LootTargetProgress progress = GetOrCreateLootProgress(currentFloor, targetTile, activeLootKind, nowMs, obs.LootDrops);
                long rawDelta = lootLastTickMs > 0 ? Math.Clamp(nowMs - lootLastTickMs, 0, 250) : 80;
                lootLastTickMs = nowMs;
                var effortKey = (currentFloor, targetTile);
                long totalEffort;
                // Going around a wall first moves away from the drop. Shorter remaining walk is progress too.
                int pathNow = curDist <= 1 ? curDist
                    : FindPathLengthBfs(here, targetTile, spec, nowMs, 32, excludedEdges: progress.DeferredEdges);
                bool walkShortened = pathNow > 0 && pathNow < progress.BestPathDist;
                if (pathNow > 0 && progress.BestPathDist == int.MaxValue)
                    walkShortened = false;
                if (pathNow > 0)
                    progress.BestPathDist = Math.Min(progress.BestPathDist, pathNow);
                if (curDist < activeLootBestDist || walkShortened)
                {
                    // Reset stagnant chase timer whenever we actively close the distance toward the drop.
                    activeLootBestDist = Math.Min(activeLootBestDist, curDist);
                    lootChaseWallStartMs = nowMs;
                    totalEffort = 0;
                    lootEffortMs[effortKey] = 0;
                }
                else
                {
                    long weightedDelta = obs.NearbyMonsters >= 2 ? Math.Max(20, (rawDelta * 4) / 10) : rawDelta;
                    totalEffort = lootEffortMs.GetValueOrDefault(effortKey) + weightedDelta;
                    lootEffortMs[effortKey] = totalEffort;
                }

                if (totalEffort >= 5000 || (lootChaseWallStartMs > 0 && nowMs - lootChaseWallStartMs >= 8500)
                    || (progress.TotalFailedLandings > 0 && nowMs - progress.FirstSeenMs >= 18_000))
                {
                    long deferMs = lootPickupAttempts == 0 && curDist >= 3 ? 180_000 : DropDeferralMs;
                    DeferLootProgress(progress, currentFloor, targetTile, nowMs, deferMs, "chase_effort_exhausted");
                    RecordLootDiagnostic(targetTile, activeLootKind, null, null, null, "release_deferred",
                        progress.TotalApproachAttempts, 0, "chase_effort_exhausted");
                    if (progress.TotalApproachAttempts == 0 && lootPickupAttempts == 0 && curDist >= 3)
                        distantApproachRetries[effortKey] = nowMs;
                    OnLootAttemptAbandoned(nowMs);
                    activeLootTarget = null;
                    lootArrivalCorrected = false;
                }
                else
                {
                    GameKey? lootMove = SteerTowards(here, targetTile, spec, obs.AdjacentMonsters, nowMs,
                        retryObstructions: false, excludedEdges: progress.DeferredEdges);
                    lastFacingDir = lootMove;
                    if (curDist == 1 && lootMove is GameKey lm && StepTile(here, lm) == targetTile)
                    {
                        if (lootSingleStepFromTile == here && nowMs - lootSingleStepMs < 300)
                            return new(null, null, null, false, null, $"{currentFloor}굴 {lootObj?.Kind ?? LootKind.Hobak} 단발 1칸 대기 {here}->{targetTile}");
                        if (ShouldDetourBlockedDiscreteStep(here, lm, obs.AdjacentMonsters, nowMs))
                        {
                            progress.DeferredEdges.Add((here, lm));
                            lootMove = SteerTowards(here, targetTile, spec, obs.AdjacentMonsters, nowMs,
                                retryObstructions: false, excludedEdges: progress.DeferredEdges);
                            lastFacingDir = lootMove;
                            if (lootMove is not null)
                                return new HyunggaCommand(lootMove, null, null, false, null, $"{currentFloor}굴 {lootObj?.Kind ?? LootKind.Hobak} 우회 이동 {here}->{targetTile}");
                            DeferLootProgress(progress, currentFloor, targetTile, nowMs, ReleaseUnreachable(progress, DropDeferralMs), "all_edges_unreachable");
                            RecordLootDiagnostic(targetTile, activeLootKind, $"{here}-{lm}->{targetTile}", null, null, "release_deferred",
                                progress.TotalApproachAttempts, progress.EdgeFailures.GetValueOrDefault((here, lm)), "all_edges_unreachable");
                            OnLootAttemptAbandoned(nowMs);
                            activeLootTarget = null;
                            lootArrivalCorrected = false;
                            goto ResumeFloorSweep;
                        }
                        // The HUD can still show the source tile after the preceding input moved us.
                        // Delay a risky turn/repeat without spending the approach pickup input.
                        if (lastRecordedMove is { } prior && prior.Floor == currentFloor && prior.From == here
                            && nowMs - prior.Ms is >= 0 and < 550
                            && !spec.CanStep(StepTile(here, prior.Direction), lm))
                            return new(null, null, null, false, null, $"{currentFloor}굴 줍기 접근 좌표 확인 {here}");
                        lootSingleStepFromTile = here;
                        lootSingleStepMs = nowMs;
                        lootSingleStepSentMs = null;
                        int curEdgeFailures = progress.EdgeFailures.GetValueOrDefault((here, lm));
                        progress.TotalApproachAttempts++;
                        progress.LastAttemptMs = nowMs;
                        prePickupDistinctAdjacentDrops.Clear();
                        if (obs.LootDrops.Any(d => d.Kind == activeLootKind && d.Tile == targetTile))
                            foreach (var other in obs.LootDrops)
                                if (other.Kind == activeLootKind && other.Tile.ManhattanTo(targetTile) == 1)
                                    prePickupDistinctAdjacentDrops.Add(other.Tile);
                        pendingPickupStep = new PendingPickupStepState
                        {
                            Floor = currentFloor,
                            FromTile = here,
                            TargetTile = targetTile,
                            Kind = activeLootKind,
                            Direction = lm,
                            CommandMs = nowMs,
                            IsPlainStepRetry = true
                        };
                        RecordLootDiagnostic(
                            targetTile,
                            activeLootKind,
                            $"{here}-{lm}->{targetTile}",
                            "pending",
                            null,
                            "approach_step",
                            progress.TotalApproachAttempts,
                            curEdgeFailures,
                            progress.DeferralReason);
                        return new HyunggaCommand(null, lm, null, false, null, $"{currentFloor}굴 {lootObj?.Kind ?? LootKind.Hobak} 1칸 접근({lm}) {here}->{targetTile}",
                            TapDurationMs: 85, TrackStepAttempt: true);
                    }
                    ResetDiscreteStepAttempt();
                    if (lootMove is not null || (!options.UseRecordedSweep && progress.DeferredEdges.Count == 0))
                        return new HyunggaCommand(lootMove, null, null, false, null, $"{currentFloor}굴 {lootObj?.Kind ?? LootKind.Hobak} 이동 {here}->{targetTile}");
                    long unreachableDeferMs = ReleaseUnreachable(progress, progress.DeferredEdges.Count > 0 ? DropDeferralMs : 3500);
                    bool countFail = progress.DeferredEdges.Count > 0 || progress.UnreachableReleases >= 2;
                    DeferLootProgress(progress, currentFloor, targetTile, nowMs, unreachableDeferMs, "all_edges_unreachable", countFailure: countFail);
                    RecordLootDiagnostic(targetTile, activeLootKind, null, null, null, "release_deferred",
                        progress.TotalApproachAttempts, 0, "all_edges_unreachable");
                    OnLootAttemptAbandoned(nowMs);
                    activeLootTarget = null;
                    lootArrivalCorrected = false;
                }
            }
        }

        ResumeFloorSweep:
        lootArrivedTile = null;
        if (nowMs < postLootMoveSuppressUntilMs)
            return new(null, null, null, false, null, "줍기 직후 이동 억제 대기");

        lootSessionStartedMs = 0;
        lootSessionConsecutiveFails = 0;
        Phase = PilotPhase.HuntFloor;

        if (options.UseRecordedSweep)
        {
            TilePos checkpoint = spec.SweepWaypoints[waypointIndex];
            if (recordedCombat && !recordedCombatFirst && TryStepRecordedCombat(obs, here, spec, out HyunggaCommand combat))
                return combat;
            return StepRecordedSweep(obs, here, checkpoint, spec, nowMs);
        }

        // Priority 2: Uniform cross-range (|dx|+|dy|==1) combat from >=1 mob & vanished 3+ pack re-check.
        bool continueSweep = waypointIndex < spec.ExitApproachIndex && nowMs < clusterCooldownUntilMs && !blockExitForCombat;
        if (!continueSweep && options.EngageMonsterClusters
            && TryStepUniformCombat(obs, here, spec, nowMs, floorTickDtMs, out HyunggaCommand combatCmd))
            return combatCmd;

        // Early exit to next floor if caller provides TotalFloorMonsters <= 2 with no nearby mobs/drops/balloon and no 3+ pack hold.
        if (!holdExitForPack
            && obs.TotalFloorMonsters is >= 0 and <= 2
            && obs.NearbyMonsters == 0
            && obs.LootDrops.Count == 0
            && obs.PinkBalloon is null)
        {
            lowMonstersSinceMs ??= nowMs;
            int minSweepIdx = Math.Min(3, spec.SweepWaypoints.Length - 1);
            if (waypointIndex < spec.ExitApproachIndex
                && (waypointIndex >= minSweepIdx || nowMs - floorEnteredMs >= 10_000)
                && nowMs - lowMonstersSinceMs.Value >= 1500)
            {
                waypointIndex = Math.Max(waypointIndex, spec.ExitApproachIndex);
                waypointStartedMs = nowMs;
                waypointPauseBudgetMs = 0;
                EarlyExitsTriggered++;
            }
        }
        else
        {
            lowMonstersSinceMs = null;
        }

        // Priority 3: Advance floor sweep waypoints -> exit portal.
        while (waypointIndex < spec.SweepWaypoints.Length - 1)
        {
            TilePos curWp = spec.SweepWaypoints[waypointIndex];
            bool intermediateReached = waypointIndex < spec.ExitApproachIndex
                && here.ManhattanTo(curWp) <= 1 && spec.HasClearSight(here, curWp);
            if (here == curWp || intermediateReached
                || (waypointIndex < spec.ExitApproachIndex && nowMs - waypointStartedMs > 12000))
            {
                waypointIndex++;
                waypointStartedMs = nowMs;
                waypointPauseBudgetMs = 0;
                continue;
            }
            break;
        }

        TilePos wp = spec.SweepWaypoints[waypointIndex];
        if ((holdExitForPack || blockExitForCombat) && wp == spec.ExitPortal)
            return new(null, null, null, false, null, $"{currentFloor}굴 잔존 몹 마무리 대기 (출구 보류)");
        if (currentFloor == 9 && wp == spec.ExitPortal && here.X == spec.ExitPortal.X && here.Y <= 3)
            return StepF9DiscreteExit(here, spec, obs.AdjacentMonsters, nowMs);
        GameKey? prevFacing = lastSteerDir;
        GameKey? sweepMove = SteerTowards(here, wp, spec, obs.AdjacentMonsters, nowMs);
        lastFacingDir = sweepMove;

        // Occasional non-spam 풍신보(2): only on straight open corridors >= 5 tiles with no mobs or drops nearby.
        GameKey? dashTap = null;
        bool nearF9Portal = currentFloor == 9 && waypointIndex >= spec.ExitApproachIndex && here.X >= 18 && here.Y <= 7;
        if (!nearF9Portal
            && !holdExitForPack
            && obs.NearbyMonsters == 0 && obs.VisibleMonsters is not { Count: > 0 }
            && obs.LootDrops.Count == 0
            && obs.PinkBalloon is null
            && obs.MpRatio >= 0.45
            && nowMs - lastDashMs >= 2500
            && sweepMove is GameKey dashDir && prevFacing == sweepMove
            && (here.X == wp.X || here.Y == wp.Y)
            && here.ManhattanTo(wp) >= 5
            && IsDashLaneClear(here, dashDir, 5, spec, nowMs))
        {
            lastDashMs = nowMs;
            DashesTriggered++;
            dashTap = GameKey.Digit2;
        }

        if (sweepMove is null && here != wp)
            return new(null, null, null, false, null, $"{currentFloor}굴 순회 경로 없음 {here}->{wp}");
        return new HyunggaCommand(sweepMove, dashTap, null, false, null, $"{currentFloor}굴 순회[{waypointIndex + 1}/{spec.SweepWaypoints.Length}] {here}->{wp}");
    }

    private HyunggaCommand StepRecordedSweep(in HyunggaObservation obs, TilePos here, TilePos checkpoint, FloorSpec spec, long nowMs)
    {
        int adjacent = obs.AdjacentMonsters;
        bool exit = waypointIndex == spec.SweepWaypoints.Length - 1;
        if (exit && currentFloor == 9 && here.X == spec.ExitPortal.X && here.Y <= 3)
            return StepF9DiscreteExit(here, spec, adjacent, nowMs);
        if (exit && currentFloor is 2 or 6 && here.X == spec.ExitPortal.X
            && here.Y - spec.ExitPortal.Y is 1 or 2)
        {
            if (nowMs < nextPortalNudgeMs)
                return new(null, null, null, false, null, $"{currentFloor}굴 출구 좌표 확인");
            GameKey step = FindNextStep(here, checkpoint, spec, nowMs) ?? GameKey.Up;
            if (ShouldDetourBlockedDiscreteStep(here, step, adjacent, nowMs))
                step = FindNextStep(here, checkpoint, spec, nowMs) ?? step;
            nextPortalNudgeMs = nowMs + 700;
            return new(null, step, null, false, null, $"{currentFloor}굴 출구 한 칸 진입", TapDurationMs: 75, TrackStepAttempt: true);
        }

        // F8 frames 2730–2732 in the manual run: Digit2 at (26,24) lands across the partition.
        // The intervening cells remain impassable to every walking route.
        if (currentFloor == 8 && checkpoint == new TilePos(25, 14) && here.Y >= 23)
        {
            var launch = new TilePos(26, 24);
            var approach = new TilePos(26, 25);
            var landing = new TilePos(26, 19);
            if (attemptedF8Crossing && nowMs < f8CrossingWaitUntil)
                return new(null, null, null, false, null, "8굴 풍신보 착지 좌표 확인");
            if (!attemptedF8Crossing && here.ManhattanTo(launch) <= 3 && obs.MpRatio >= .45
                && nowMs - lastDashMs >= 2500 && adjacent == 0
                && (f8LaunchApproachSince is null || nowMs - f8LaunchApproachSince <= 2200)
                && !visibleOccupants.Contains(landing) && !visibleOccupants.Contains(launch))
            {
                // Frame 2729 and the manual key log show northward movement before the cast.
                // A lateral hold can still be active when the HUD first shows the launch tile.
                bool steppedNorth = lastRecordedMove is { Floor: 8, Direction: GameKey.Up } step
                    && step.From == approach && nowMs - step.Ms <= 850 && lastCmdHold is null;
                f8LaunchApproachSince ??= nowMs;
                if (here == launch && steppedNorth)
                {
                    if (nowMs - lastMoveCmdMs < 250)
                        return new(null, null, null, false, null, "8굴 풍신보 북향 정착 확인");
                    attemptedF8Crossing = true;
                    f8CrossingWaitUntil = nowMs + 650;
                    lastDashMs = nowMs;
                    DashesTriggered++;
                    return new(null, GameKey.Digit2, null, false, null, "8굴 시연 통로 풍신보 (26,24)→(26,19)", TapDurationMs: 100);
                }
                if (here == approach && !visibleOccupants.Contains(approach))
                {
                    if (steppedNorth && nowMs - lastMoveCmdMs < 450)
                        return new(null, null, null, false, null, "8굴 풍신보 발판 좌표 확인");
                    return new(null, GameKey.Up, null, false, null, "8굴 풍신보 북향 한 칸", TapDurationMs: 65);
                }
                if (!visibleOccupants.Contains(approach) && FindPathLengthBfs(here, approach, spec, nowMs, maxDist: 4) >= 0
                    && SteerTowards(here, approach, spec, adjacent, nowMs) is GameKey launchDir)
                {
                    return new(launchDir, null, null, false, null, "8굴 시연 통로 진입 (26,25)");
                }
            }
        }
        GameKey? prevFacing = lastSteerDir;
        GameKey? move = SteerTowards(here, checkpoint, spec, adjacent, nowMs, preferForward: true);
        lastFacingDir = move;
        string status = $"{currentFloor}굴 순회[{waypointIndex + 1}/{spec.SweepWaypoints.Length}] {here}->{checkpoint}";
        if (move is not GameKey dir)
        {
            ResetDiscreteStepAttempt();
            return new(null, null, null, false, null, $"{status} 경로 재탐색");
        }

        bool nearF9Portal = currentFloor == 9 && waypointIndex >= spec.ExitApproachIndex && here.X >= 18 && here.Y <= 7;
        bool nearF10Entrance = currentFloor == 10 && (here.Y <= 8 || (here.X is 16 or 17 && here.Y <= 13 && dir == GameKey.Up));
        if (!exit && StepTile(here, dir) == checkpoint)
        {
            if (lastCmdHold is not null && !ApproachingInDirection(here, dir))
                return new(null, null, null, false, null, $"{status} 단발 접근 준비");
            if (checkpointTapFrom == here && nowMs - checkpointTapAtMs < 280)
                return new(null, null, null, false, null, $"{status} 좌표 확인");
            if (ShouldDetourBlockedDiscreteStep(here, dir, adjacent, nowMs))
            {
                move = SteerTowards(here, checkpoint, spec, adjacent, nowMs, preferForward: true);
                return new(move, null, null, false, null, $"{status} 막힌 방향 우회");
            }
            checkpointTapFrom = here;
            checkpointTapAtMs = nowMs;
            return new(null, dir, null, false, null, status, TapDurationMs: 85, TrackStepAttempt: true);
        }
        checkpointTapFrom = null;
        ResetDiscreteStepAttempt();

        GameKey? dashTap = null;
        if (!exit
            && !nearF9Portal
            && !nearF10Entrance
            && pendingPickupStep is null
            && obs.MpRatio >= 0.45
            && nowMs - lastDashMs >= 2500
            && adjacent == 0
            && lastCmdHold == dir && prevFacing == dir
            && CanDashRecordedSegment(obs, here, dir, checkpoint, spec, nowMs))
        {
            TilePos landing = StepTileOffset(here, dir, 5);
            if (obs.VisibleMonsters is not { } vis || !vis.Contains(landing))
            {
                lastDashMs = nowMs;
                DashesTriggered++;
                dashTap = GameKey.Digit2;
            }
        }

        return new(move, dashTap, null, false, null, status);
    }

    private bool CanDashRecordedSegment(in HyunggaObservation obs, TilePos here, GameKey dir,
        TilePos checkpoint, FloorSpec spec, long nowMs)
    {
        TilePos landing = StepTileOffset(here, dir, 5);
        if (here.ManhattanTo(checkpoint) - landing.ManhattanTo(checkpoint) != 5
            || !IsDashLaneClear(here, dir, 5, spec, nowMs))
            return false;

        // A distant sprite behind another partition need not slow an empty corridor.
        // Preserve pickup and aggro opportunities along the entire five-tile move.
        for (int i = 0; i <= 5; i++)
        {
            TilePos tile = StepTileOffset(here, dir, i);
            if (visibleOccupants.Any(m => m.ManhattanTo(tile) <= 2)
                || obs.LootDrops.Any(d => d.Tile.ManhattanTo(tile) <= 2)
                || (obs.PinkBalloon is { } balloon && balloon.Tile.ManhattanTo(tile) <= 2))
                return false;
            if (i is > 0 and < 5 && here.X != checkpoint.X && here.Y != checkpoint.Y
                && FindNextStep(tile, checkpoint, spec, nowMs) != dir)
                return false;
        }
        return true;
    }

    private IEnumerable<TilePos> RecordedCombatCandidates(HyunggaObservation obs, TilePos here, FloorSpec spec) =>
        (obs.VisibleMonsters ?? []).Where(m => m != spec.ExitPortal && m != spec.AvoidPortal && spec.AvoidHuntingArea?.Contains(m) != true
            && here.ManhattanTo(m) is >= 1 and <= 7 && !spec.IsStaticBlocked(m)
            && obs.IgnoredMonsterTiles?.Contains(m) != true && !IsClusterBlacklisted(m, obs.ElapsedMs)).Distinct();

    private bool HasRecordedCombatAtExit(in HyunggaObservation obs, TilePos here, FloorSpec spec)
    {
        TilePos[] visible = RecordedCombatCandidates(obs, here, spec).ToArray();
        int reachable = 0;
        foreach (TilePos mob in visible)
        {
            if (here.ManhattanTo(mob) == 1 && spec.HasClearSight(here, mob))
                return true;
            if (obs.ElapsedMs >= clusterCooldownUntilMs
                && FindCardinalAttackTile(here, mob, spec, obs.ElapsedMs, 5, visible, out _) is not null)
            {
                reachable++;
                if (reachable >= 2 || IsRecentRecordedPackMob(mob, obs.ElapsedMs))
                    return true;
            }
        }
        return false;
    }

    private bool TryStepRecordedCombat(in HyunggaObservation obs, TilePos here, FloorSpec spec, out HyunggaCommand command)
    {
        command = default;
        long now = obs.ElapsedMs;
        TilePos[] visible = RecordedCombatCandidates(obs, here, spec).ToArray();
        foreach (var member in residualPackTargets)
        {
            if (visible.Contains(member.Tile))
                member.LastSeenMs = now;
        }
        if (activeHuntMobTile is TilePos target)
        {
            bool inRange = here.ManhattanTo(target) == 1 && spec.HasClearSight(here, target);
            // Keep a viable first step. Once the approach is under way, use
            // the enemy already in spell range before walking to a farther one.
            bool stalledApproach = stationaryRecovery is { } travel && travel.Tile == here
                && travel.Moves >= 3 && now - travel.Since >= 1000;
            if (!inRange
                && (activeHuntCardinalEngaged || !visible.Contains(target) || stalledApproach || now - activeHuntApproachStartedMs >= 600)
                && TryEngageAdjacentRecordedMob(here, visible, spec, now, out command))
                return true;
            if (!inRange)
                activeHuntCardinalEngaged = false;
            if (inRange)
            {
                if (!visible.Contains(target) && !activeHuntCardinalEngaged)
                {
                    command = new(null, null, null, false, null, $"{currentFloor}굴 교전 표적 위치 확인 {here}->{target}");
                    return true;
                }
                activeHuntCardinalEngaged = true;
                command = WaitForRecordedKill(here, target, now);
                return true;
            }
            else if (now - activeHuntApproachStartedMs < 3_500
                && FindCardinalAttackTile(here, target, spec, now, 6, visible, out _) is TilePos attackTile
                && ApproachRecordedCombat(here, attackTile, spec, obs.AdjacentMonsters, now,
                    $"{currentFloor}굴 교전 표적 접근 유지 {here}->{attackTile}") is HyunggaCommand approach)
            {
                command = approach;
                return true;
            }
            clusterBlacklistUntilMs[target] = now + 4500;
            StopRecordedCombat(now);
        }

        if (TryEngageAdjacentRecordedMob(here, visible, spec, now, out command))
            return true;
        if (now < clusterCooldownUntilMs || visible.Length == 0)
            return false;

        var reachable = new List<(TilePos Mob, TilePos AttackTile, int Cost)>();
        foreach (TilePos mob in visible)
        {
            if (FindCardinalAttackTile(here, mob, spec, now, 5, visible, out int cost) is TilePos attackTile)
                reachable.Add((mob, attackTile, cost));
        }
        if (reachable.Count >= 2)
        {
            residualPackTargets.Clear();
            foreach (var member in reachable)
                residualPackTargets.Add(new ResidualPackTarget(member.Mob, now));
        }
        foreach (var candidate in reachable.OrderBy(m => m.Cost))
        {
            if (reachable.Count < 2 && !IsRecentRecordedPackMob(candidate.Mob, now))
                continue;
            if (ApproachRecordedCombat(here, candidate.AttackTile, spec, obs.AdjacentMonsters, now,
                $"{currentFloor}굴 몬스터 {reachable.Count}마리 접근 {here}->{candidate.AttackTile}") is not HyunggaCommand approach)
                continue;
            BeginRecordedCombat(candidate.Mob, now, engaged: false);
            command = approach;
            return true;
        }
        return false;
    }

    private bool TryEngageAdjacentRecordedMob(TilePos here, TilePos[] visible, FloorSpec spec, long nowMs,
        out HyunggaCommand command)
    {
        foreach (TilePos mob in visible)
        {
            if (IsClusterBlacklisted(mob, nowMs) || here.ManhattanTo(mob) != 1 || !spec.HasClearSight(here, mob))
                continue;
            BeginRecordedCombat(mob, nowMs, engaged: true);
            command = WaitForRecordedKill(here, mob, nowMs);
            return true;
        }
        command = default;
        return false;
    }

    private HyunggaCommand? ApproachRecordedCombat(TilePos here, TilePos attackTile, FloorSpec spec, int adjacent, long nowMs, string note)
    {
        if (FindNextStep(here, attackTile, spec, nowMs) is GameKey dir)
        {
            if (combatEdgeStall is { } edgeStall && edgeStall.Floor == currentFloor
                && edgeStall.From == here && edgeStall.Dir == dir
                && edgeStall.FailedTicks >= 3 && nowMs - edgeStall.FirstFailMs >= 850
                && !IsEdgeBlocked(here, dir, nowMs))
            {
                bool mobOnDest = visibleOccupants.Contains(StepTile(here, dir));
                int strikes = blockedEdgeStrikes.GetValueOrDefault((here, dir)) + 1;
                blockedEdgeStrikes[(here, dir)] = strikes;
                blockedEdgesUntilMs[(here, dir)] = nowMs + (mobOnDest ? 2500 : 8000);
                StuckDetoursTriggered++;
                combatEdgeStall = null;
                ResetDiscreteStepAttempt();
            }
            else
            {
                bool finalStep = StepTile(here, dir) == attackTile;
                if (finalStep && !discreteAttemptLastHeld && discreteAttemptTile == here && discreteAttemptDir == dir
                    && nowMs - discreteAttemptLastTapMs < 280)
                    return new(null, null, null, false, null, $"{note} 좌표 확인");
                // Changing the distance to the attack tile can alternate taps and holds
                // along the same edge. Keep their combined evidence of failed movement.
                bool detour = (discreteAttemptMixedInput ? nowMs - discreteAttemptSinceMs >= 1_150 : finalStep)
                    && ShouldDetourBlockedDiscreteStep(here, dir, adjacent, nowMs);
                if (finalStep && !detour)
                {
                    return new(null, dir, null, false, null, note, TapDurationMs: 85, TrackStepAttempt: true);
                }
            }
        }
        // A combat target is optional. If the only route repeats a confirmed obstruction,
        // let another reachable target or the recorded patrol take over.
        GameKey? move = SteerTowards(here, attackTile, spec, adjacent, nowMs, retryObstructions: false);
        return move is not null ? new(move, null, null, false, null, note, TrackStepAttempt: true) : null;
    }

    private bool IsRecentRecordedPackMob(TilePos mob, long nowMs) => residualPackTargets.Any(t =>
        nowMs - t.LastSeenMs <= 6000 && t.Tile.ManhattanTo(mob) <= 1);

    private bool ApproachingInDirection(TilePos here, GameKey dir) =>
        lastCmdHold == dir && prevCoord is TilePos previous && StepTile(previous, dir) == here;

    private void BeginRecordedCombat(TilePos mob, long nowMs, bool engaged)
    {
        activeHuntMobTile = mob;
        activeHuntApproachStartedMs = nowMs;
        activeHuntLastSeenMs = nowMs;
        activeHuntMissingSinceMs = null;
        activeHuntCardinalEngaged = engaged;
    }

    private HyunggaCommand WaitForRecordedKill(TilePos here, TilePos mob, long nowMs)
    {
        lastSteerProgressMs = nowMs;
        return new(null, null, null, false, null, $"{currentFloor}굴 인접 몬스터 처치 확인 {here}->{mob}");
    }

    private void StopRecordedCombat(long nowMs)
    {
        activeHuntMobTile = null;
        activeHuntCardinalEngaged = false;
        activeHuntMissingSinceMs = null;
        clusterCooldownUntilMs = nowMs + 650;
    }

    private static bool IsSpeakingGhostMatch(TilePos tracked, IReadOnlyCollection<TilePos> ignored, IReadOnlyList<TilePos>? vis, IReadOnlyCollection<TilePos>? previous) =>
        (vis?.Contains(tracked) != true) && (ignored.Contains(tracked) || previous?.Contains(tracked) == true);

    private int UpdateCombatAndPackState(in HyunggaObservation obs, TilePos here, FloorSpec spec, long nowMs)
    {
        if (obs.IgnoredMonsterTiles is { Count: > 0 } ignored)
        {
            IReadOnlyList<TilePos>? visMobs = obs.VisibleMonsters;
            var previous = obs.PreviousSpeakerTiles;
            if (activeHuntMobTile is TilePos target && IsSpeakingGhostMatch(target, ignored, visMobs, previous))
            {
                activeHuntMobTile = null;
                activeHuntCardinalEngaged = false;
                activeHuntMissingSinceMs = null;
            }
            residualPackTargets.RemoveAll(target => IsSpeakingGhostMatch(target.Tile, ignored, visMobs, previous));
        }

        if (recentSkullHandledUntilMs.Count > 0)
        {
            var expiredSkulls = new List<TilePos>();
            foreach (var kv in recentSkullHandledUntilMs)
            {
                if (nowMs >= kv.Value)
                    expiredSkulls.Add(kv.Key);
            }
            foreach (TilePos k in expiredSkulls)
                recentSkullHandledUntilMs.Remove(k);
        }

        IReadOnlyList<TilePos> skulls = obs.DeathSkulls ?? [];
        var newSkulls = new List<TilePos>();
        foreach (TilePos s in skulls)
        {
            if (!recentSkullHandledUntilMs.ContainsKey(s))
                newSkulls.Add(s);
            recentSkullHandledUntilMs[s] = nowMs + 1400;
        }
        prevFrameDeathSkulls.Clear();
        foreach (TilePos s in skulls)
            prevFrameDeathSkulls.Add(s);

        // Reconcile newly killed skulls against residual pack memory.
        if (newSkulls.Count > 0 && residualPackTargets.Count > 0)
        {
            foreach (TilePos s in newSkulls)
            {
                int bestIdx = -1;
                int bestDist = int.MaxValue;
                for (int i = 0; i < residualPackTargets.Count; i++)
                {
                    int d = residualPackTargets[i].Tile.ManhattanTo(s);
                    if (d <= 1 && d < bestDist)
                    {
                        bestDist = d;
                        bestIdx = i;
                    }
                }
                if (bestIdx >= 0)
                    residualPackTargets.RemoveAt(bestIdx);
            }
        }

        if (activeHuntMobTile is TilePos hunted)
        {
            bool huntedStillVisiblyAlive = obs.VisibleMonsters is { } visCheck && visCheck.Contains(hunted);
            TilePos? killerSkull = null;
            if (!huntedStillVisiblyAlive && newSkulls.Contains(hunted))
            {
                killerSkull = hunted;
            }
            else if (!huntedStillVisiblyAlive)
            {
                foreach (TilePos s in newSkulls)
                {
                    if (s.ManhattanTo(hunted) <= 1 && here.ManhattanTo(s) <= 2 && spec.HasClearSight(here, s))
                    {
                        // Never misattribute a neighbor live mob's death skull to an occluded hunted mob.
                        bool otherMobDiedAtS = s != hunted && prevFrameVisibleMobs.Contains(s);
                        if (!otherMobDiedAtS)
                        {
                            killerSkull = s;
                            break;
                        }
                    }
                }
            }

            if (killerSkull is TilePos confirmed)
            {
                DeathSkullConfirmations++;
                lastSkullConfirmedNote = $"해골({confirmed}) 처치 확인";
                activeHuntMobTile = null;
                activeHuntCardinalEngaged = false;
                activeHuntMissingSinceMs = null;
            }
            else if (obs.VisibleMonsters is { } vis)
            {
                if (vis.Contains(hunted))
                {
                    activeHuntLastSeenMs = nowMs;
                    activeHuntMissingSinceMs = null;
                }
                else
                {
                    TilePos? moved = null;
                    int bestMoveScore = int.MaxValue;
                    foreach (TilePos m in vis)
                    {
                        int stepDist = hunted.ManhattanTo(m);
                        if (stepDist > 2 || m == spec.ExitPortal || m == spec.AvoidPortal || prevFrameVisibleMobs.Contains(m))
                            continue;
                        if (options.UseRecordedSweep && (spec.IsStaticBlocked(m)
                            || obs.IgnoredMonsterTiles?.Contains(m) == true || IsClusterBlacklisted(m, nowMs)))
                            continue;
                        if (here.ManhattanTo(m) != 1 && FindCardinalAttackTile(here, m, spec, nowMs,
                            options.UseRecordedSweep ? 6 : residualClearRequired ? 28 : 16) is null)
                            continue;
                        int sc = stepDist * 10 + here.ManhattanTo(m);
                        if (sc < bestMoveScore)
                        {
                            bestMoveScore = sc;
                            moved = m;
                        }
                    }

                    if (moved is TilePos trackMoved)
                    {
                        activeHuntMobTile = trackMoved;
                        activeHuntLastSeenMs = nowMs;
                        activeHuntMissingSinceMs = null;
                    }
                    else
                    {
                        activeHuntMissingSinceMs ??= nowMs;
                        // Cardinal engaged mobs wait for skull confirmation; unattached distant mobs re-check briefly (~550ms) and return to sweep.
                        bool lostApproach = !activeHuntCardinalEngaged
                            && (nowMs - activeHuntMissingSinceMs.Value >= 550 || here.ManhattanTo(hunted) <= 1);
                        bool lostEngaged = activeHuntCardinalEngaged
                            && nowMs - activeHuntMissingSinceMs.Value >= 6500
                            && !obs.LootDrops.Any(d => d.Tile.ManhattanTo(hunted) <= 1);
                        if (options.UseRecordedSweep)
                        {
                            if (nowMs - activeHuntMissingSinceMs.Value >= 650)
                                StopRecordedCombat(nowMs);
                        }
                        else if (lostApproach || lostEngaged)
                        {
                            activeHuntMobTile = null;
                            activeHuntCardinalEngaged = false;
                            activeHuntMissingSinceMs = null;
                            if (lostApproach)
                                clusterCooldownUntilMs = nowMs + 1200;
                        }
                    }
                }
            }
            else
            {
                if (obs.AdjacentMonsters == 0)
                {
                    activeHuntMobTile = null;
                    activeHuntCardinalEngaged = false;
                    activeHuntMissingSinceMs = null;
                }
            }
        }

        if (options.UseRecordedSweep)
        {
            prevFrameVisibleMobs.Clear();
            if (obs.VisibleMonsters is { } visible)
                prevFrameVisibleMobs.UnionWith(visible);
            return 0;
        }

        if (!options.EngageMonsterClusters || obs.VisibleMonsters is not { } allVisible)
        {
            residualClearRequired = false;
            residualPackTargets.Clear();
            prevFrameVisibleMobs.Clear();
            return obs.AdjacentMonsters;
        }

        var reachableMobs = new List<TilePos>();
        foreach (TilePos m in allVisible)
        {
            if (m == spec.ExitPortal || m == spec.AvoidPortal || here.ManhattanTo(m) > 9
                || obs.IgnoredMonsterTiles?.Contains(m) == true)
                continue;
            if ((here.ManhattanTo(m) == 1 && spec.HasClearSight(here, m))
                || FindCardinalAttackTile(here, m, spec, nowMs, maxDist: 8) is not null)
                reachableMobs.Add(m);
        }

        if (!committedExitDoorway && reachableMobs.Count >= 3)
        {
            residualClearRequired = true;
            unreachableResidualOnlySinceMs = null;
        }

        if (residualClearRequired)
        {
            if (reachableMobs.Count > 0)
            {
                var claimedIndices = new HashSet<int>();
                foreach (TilePos m in reachableMobs)
                {
                    int matchIdx = -1;
                    int matchDist = int.MaxValue;
                    for (int i = 0; i < residualPackTargets.Count; i++)
                    {
                        if (claimedIndices.Contains(i))
                            continue;
                        int d = residualPackTargets[i].Tile.ManhattanTo(m);
                        if (d <= 2 && d < matchDist)
                        {
                            matchDist = d;
                            matchIdx = i;
                        }
                    }
                    if (matchIdx >= 0)
                    {
                        claimedIndices.Add(matchIdx);
                        residualPackTargets[matchIdx].Tile = m;
                        residualPackTargets[matchIdx].LastSeenMs = nowMs;
                        residualPackTargets[matchIdx].CloseCheckSinceMs = null;
                    }
                    else
                    {
                        claimedIndices.Add(residualPackTargets.Count);
                        residualPackTargets.Add(new ResidualPackTarget(m, nowMs));
                    }
                }
            }

            for (int i = residualPackTargets.Count - 1; i >= 0; i--)
            {
                ResidualPackTarget t = residualPackTargets[i];
                if (t.LastSeenMs == nowMs)
                    continue;
                bool inspectedUpClose = here.ManhattanTo(t.Tile) <= 1 && spec.HasClearSight(here, t.Tile);
                if (inspectedUpClose)
                {
                    t.CloseCheckSinceMs ??= nowMs;
                    if (nowMs - t.CloseCheckSinceMs.Value >= 1450)
                        residualPackTargets.RemoveAt(i);
                }
                else
                {
                    t.CloseCheckSinceMs = null;
                    bool unreachable = FindCardinalAttackTile(here, t.Tile, spec, nowMs, maxDist: 28) is null
                        && here.ManhattanTo(t.Tile) > 1;
                    if ((unreachable && nowMs - t.LastSeenMs >= 2200) || nowMs - t.LastSeenMs >= 8500)
                        residualPackTargets.RemoveAt(i);
                }
            }

            if (reachableMobs.Count == 0 && residualPackTargets.Count == 0 && activeHuntMobTile is null)
            {
                if (allVisible.Count == 0)
                {
                    residualClearRequired = false;
                    unreachableResidualOnlySinceMs = null;
                }
                else
                {
                    unreachableResidualOnlySinceMs ??= nowMs;
                    if (nowMs - unreachableResidualOnlySinceMs.Value >= 1200)
                    {
                        residualClearRequired = false;
                        unreachableResidualOnlySinceMs = null;
                    }
                }
            }
            else
            {
                unreachableResidualOnlySinceMs = null;
            }
        }
        else
        {
            residualPackTargets.Clear();
        }

        prevFrameVisibleMobs.Clear();
        foreach (TilePos m in allVisible)
            prevFrameVisibleMobs.Add(m);

        return reachableMobs.Count;
    }

    private bool TryStepUniformCombat(
        in HyunggaObservation obs,
        TilePos here,
        FloorSpec spec,
        long nowMs,
        long floorTickDtMs,
        out HyunggaCommand cmd)
    {
        cmd = default;

        if (activeHuntMobTile is null)
        {
            if (obs.VisibleMonsters is { Count: > 0 } visible)
            {
                TilePos? chosen = null;
                int bestScore = int.MinValue;
                foreach (TilePos m in visible)
                {
                    if (m == spec.ExitPortal || m == spec.AvoidPortal || obs.IgnoredMonsterTiles?.Contains(m) == true)
                        continue;

                    int dist = here.ManhattanTo(m);
                    bool cardinalHere = dist == 1 && spec.HasClearSight(here, m);
                    if (!cardinalHere)
                    {
                        if (IsClusterBlacklisted(m, nowMs)
                            || (!residualClearRequired && waypointIndex >= spec.ExitApproachIndex))
                            continue;
                        if (!residualClearRequired && (!spec.HasClearSight(here, m) || dist > 11))
                            continue;
                        if (FindCardinalAttackTile(here, m, spec, nowMs, residualClearRequired ? 28 : 14) is null)
                            continue;
                    }

                    int packSize = visible.Count(other => other.ManhattanTo(m) <= 2 && spec.HasClearSight(m, other));
                    int score = (cardinalHere ? 1000 : 0) + (packSize * 4) - dist;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        chosen = m;
                    }
                }

                if (chosen is TilePos picked)
                {
                    activeHuntMobTile = picked;
                    activeHuntLastSeenMs = nowMs;
                    activeHuntApproachStartedMs = nowMs;
                    activeHuntMissingSinceMs = null;
                    activeHuntCardinalEngaged = here.ManhattanTo(picked) == 1 && spec.HasClearSight(here, picked);
                }
            }
            else if (obs.VisibleMonsters is null)
            {
                if (obs.AdjacentMonsters >= 1)
                {
                    PauseWaypointTimer(nowMs, floorTickDtMs);
                    lastSteerProgressMs = nowMs;
                    sameTileSinceMs = nowMs;
                    cmd = new(null, null, null, false, null, $"{currentFloor}굴 몬스터 근접 사냥 대기 {here} (해골 확인 대기)");
                    return true;
                }
                if (waypointIndex < spec.ExitApproachIndex
                    && nowMs >= clusterCooldownUntilMs
                    && obs.NearestClusterTile is TilePos ct
                    && obs.NearestClusterSize >= 3
                    && !IsClusterBlacklisted(ct, nowMs)
                    && FindPathLengthBfs(here, ct, spec, nowMs, maxDist: 12) is >= 2 and <= 9)
                {
                    activeHuntMobTile = ct;
                    activeHuntLastSeenMs = nowMs;
                    activeHuntApproachStartedMs = nowMs;
                }
            }
        }

        if (activeHuntMobTile is not TilePos mob)
        {
            if (residualClearRequired && residualPackTargets.Count > 0)
            {
                ResidualPackTarget nearestTarget = residualPackTargets
                    .OrderBy(t => here.ManhattanTo(t.Tile))
                    .First();
                if (here.ManhattanTo(nearestTarget.Tile) <= 1)
                {
                    lastSteerProgressMs = nowMs;
                    sameTileSinceMs = nowMs;
                    cmd = new(null, null, null, false, null, $"{currentFloor}굴 잔존 무리 마지막 위치 확인 중 {here}↔{nearestTarget.Tile}");
                    return true;
                }
                TilePos? checkSpot = FindCardinalAttackTile(here, nearestTarget.Tile, spec, nowMs, 28) ?? nearestTarget.Tile;
                GameKey? recheckMove = SteerTowards(here, checkSpot.Value, spec, obs.AdjacentMonsters, nowMs);
                if (recheckMove is not null)
                {
                    lastFacingDir = recheckMove;
                    cmd = new(recheckMove, null, null, false, null, $"{currentFloor}굴 잔존 무리 마지막 위치 재확인 {here}->{nearestTarget.Tile}");
                    return true;
                }
            }
            return false;
        }

        // Cross-range (|dx|+|dy|==1) cardinal check ONLY when seen or already engaged cardinally.
        if (here.ManhattanTo(mob) == 1 && spec.HasClearSight(here, mob) && (!activeHuntMissingSinceMs.HasValue || activeHuntCardinalEngaged))
        {
            activeHuntCardinalEngaged = true;
            PauseWaypointTimer(nowMs, floorTickDtMs);
            lastSteerProgressMs = nowMs;
            sameTileSinceMs = nowMs;
            cmd = new(null, null, null, false, null, $"{currentFloor}굴 몬스터 근접 사냥 대기 {here}↔{mob} (해골 확인 대기)");
            return true;
        }

        if (activeHuntMissingSinceMs.HasValue && activeHuntCardinalEngaged)
        {
            // Cardinally engaged mob momentarily occluded: hold position and wait for skull rather than resuming sweep.
            PauseWaypointTimer(nowMs, floorTickDtMs);
            lastSteerProgressMs = nowMs;
            sameTileSinceMs = nowMs;
            cmd = new(null, null, null, false, null, $"{currentFloor}굴 가려진 몬스터 대기 {here}↔{mob}");
            return true;
        }

        if (!activeHuntCardinalEngaged && activeHuntMissingSinceMs.HasValue && here.ManhattanTo(mob) <= 1)
        {
            activeHuntMobTile = null;
            activeHuntMissingSinceMs = null;
            return false;
        }

        if (!activeHuntCardinalEngaged
            && (waypointIndex < spec.ExitApproachIndex ? nowMs - activeHuntApproachStartedMs >= 3500 : !residualClearRequired))
        {
            activeHuntMobTile = null;
            activeHuntMissingSinceMs = null;
            clusterCooldownUntilMs = nowMs + 1800;
            return false;
        }

        TilePos? attackTile = FindCardinalAttackTile(here, mob, spec, nowMs, maxDist: residualClearRequired ? 28 : 16);
        if (attackTile is null)
        {
            BlacklistCluster(mob, nowMs + 6_000);
            clusterCooldownUntilMs = nowMs + 900;
            activeHuntMobTile = null;
            activeHuntCardinalEngaged = false;
            activeHuntMissingSinceMs = null;
            lootArrivalCorrected = false;
            combatEdgeStall = null;
            lastStallRecordedMoveMs = -1;
            return false;
        }

        GameKey? move = SteerTowards(here, attackTile.Value, spec, obs.AdjacentMonsters, nowMs);
        if (move is null)
        {
            BlacklistCluster(mob, nowMs + 6_000);
            clusterCooldownUntilMs = nowMs + 900;
            activeHuntMobTile = null;
            activeHuntCardinalEngaged = false;
            activeHuntMissingSinceMs = null;
            lootArrivalCorrected = false;
            combatEdgeStall = null;
            lastStallRecordedMoveMs = -1;
            return false;
        }

        lastFacingDir = move;
        string moveNote = activeHuntMissingSinceMs.HasValue
            ? $"{currentFloor}굴 원거리 몹 마지막 위치 재확인 {here}->{mob}"
            : $"{currentFloor}굴 몹 무리 접근 {here}->{mob} (조준:{attackTile.Value})";
        cmd = new(move, null, null, false, null, moveNote);
        return true;
    }

    private TilePos? FindCardinalAttackTile(TilePos from, TilePos mob, FloorSpec spec, long nowMs, int maxDist) =>
        FindCardinalAttackTile(from, mob, spec, nowMs, maxDist, null, out _);

    private TilePos? FindCardinalAttackTile(TilePos from, TilePos mob, FloorSpec spec, long nowMs, int maxDist,
        TilePos[]? visiblePack, out int bestCost)
    {
        TilePos? best = null;
        bestCost = int.MaxValue;
        foreach (GameKey dir in BfsHorizFirst)
        {
            TilePos cand = StepTile(mob, dir);
            if (cand.X < 0 || cand.X > spec.MaxX || cand.Y < 0 || cand.Y > spec.MaxY)
                continue;
            if (cand == spec.ExitPortal || cand == spec.AvoidPortal || spec.IsStaticBlocked(cand) || !spec.HasClearSight(cand, mob))
                continue;
            if (spec.Floor == 10 && cand.X is 16 or 17 && cand.Y is 6 or 7)
                continue;
            if (cand == from)
            {
                bestCost = 0;
                return cand;
            }
            if (visiblePack?.Contains(cand) == true || visibleOccupants.Contains(cand))
                continue;
            int d = FindPathLengthBfs(from, cand, spec, nowMs, maxDist);
            if (d < 0)
                continue;
            int cost = d;
            if (visiblePack is not null)
            {
                int targets = visiblePack.Count(m => cand.ManhattanTo(m) == 1 && spec.HasClearSight(cand, m));
                // Rank travel and one attack wait per enemy in cardinal range.
                cost = (d + 2) * 12 / Math.Max(targets, 1);
            }
            if (cost < bestCost)
            {
                bestCost = cost;
                best = cand;
            }
        }
        return best;
    }

    private bool TryStepPinkBalloon(in HyunggaObservation obs, TilePos here, FloorSpec spec, long floorTickDtMs, out HyunggaCommand cmd)
    {
        cmd = default;
        if (obs.ElapsedMs < pinkCooldownUntilMs)
        {
            lastPinkTile = null;
            pinkChaseStartedMs = 0;
            return false;
        }

        if (obs.PinkBalloon is DetectedPinkBalloon pb)
        {
            int pbDist = FindPathLengthBfs(here, pb.Tile, spec, obs.ElapsedMs);
            if (pbDist is >= 0 and <= 14 && spec.HasClearSight(here, pb.Tile))
            {
                lastPinkTile = pb.Tile;
                lastPinkSeenMs = obs.ElapsedMs;
            }
        }

        if (lastPinkTile is not TilePos targetBalloon || obs.ElapsedMs - lastPinkSeenMs > 500)
        {
            pinkChaseStartedMs = 0;
            return false;
        }

        if (pinkChaseStartedMs == 0)
            pinkChaseStartedMs = obs.ElapsedMs;

        int pathDist = FindPathLengthBfs(here, targetBalloon, spec, obs.ElapsedMs);
        long pinkBudgetMs = options.UseRecordedSweep ? 850 : 10_000;
        if (pathDist < 0 || pathDist > Math.Min(14, here.ManhattanTo(targetBalloon) + 1)
            || !spec.HasClearSight(here, targetBalloon) || obs.ElapsedMs - pinkChaseStartedMs >= pinkBudgetMs)
        {
            pinkCooldownUntilMs = obs.ElapsedMs + 12_000;
            pinkChaseStartedMs = 0;
            lastPinkTile = null;
            return false;
        }

        Phase = PilotPhase.HuntPinkBalloon;
        PauseWaypointTimer(obs.ElapsedMs, floorTickDtMs, 6_000);

        int dist = here.ManhattanTo(targetBalloon);
        if (dist <= 1)
        {
            lastSteerProgressMs = obs.ElapsedMs;
            if (dist == 1)
            {
                GameKey dirToBalloon = targetBalloon.X > here.X ? GameKey.Right
                    : targetBalloon.X < here.X ? GameKey.Left
                    : targetBalloon.Y > here.Y ? GameKey.Down
                    : GameKey.Up;
                if (lastFacingDir != dirToBalloon)
                {
                    lastFacingDir = dirToBalloon;
                    cmd = new HyunggaCommand(null, dirToBalloon, null, false, null, $"{currentFloor}굴 분홍풍선 조준({dirToBalloon}) {here}->{targetBalloon}");
                    return true;
                }
            }

            if (obs.ElapsedMs >= nextPinkAttackMs)
            {
                nextPinkAttackMs = obs.ElapsedMs + 160;
                PinkBalloonHitsAttempted++;
                cmd = new HyunggaCommand(null, GameKey.Space, null, false, null, $"{currentFloor}굴 분홍풍선 타격(Space) {here}->{targetBalloon}");
                return true;
            }

            cmd = new HyunggaCommand(null, null, null, false, null, $"{currentFloor}굴 분홍풍선 공격 대기");
            return true;
        }

        GameKey? chaseMove = SteerTowards(here, targetBalloon, spec, obs.AdjacentMonsters, obs.ElapsedMs);
        lastFacingDir = chaseMove;
        cmd = new HyunggaCommand(chaseMove, null, null, false, null, $"{currentFloor}굴 분홍풍선 추격 {here}->{targetBalloon}");
        return true;
    }

    private void OnLootAttemptAbandoned(long nowMs)
    {
        lootSessionConsecutiveFails++;
        if (lootSessionConsecutiveFails >= 3 || (lootSessionStartedMs > 0 && nowMs - lootSessionStartedMs >= 14_000))
        {
            lootCooldownUntilMs = nowMs + 4000;
            lootSessionStartedMs = 0;
            lootSessionConsecutiveFails = 0;
        }
    }

    private static bool IsF10DoorwayTile(int floor, TilePos tile) =>
        floor == 10 && tile.X is 16 or 17 && tile.Y is 6 or 7;

    private bool IsExhaustedDrop(TilePos tile, LootKind kind, TilePos? here = null, TilePos? stepDelta = null, IReadOnlyList<DetectedLoot>? visible = null)
    {
        foreach (var ex in slideReviews)
        {
            if (ex.Kind != kind || ex.Other.Contains(tile))
                continue;
            if (ex.Tile == tile)
                return true;
            // Never suppress a real visible drop underfoot on an adjacent tile when the prior arrival saw nothing.
            if (!ex.SeenAtArrival && here == tile)
                continue;
            if (ex.ShiftedTile == tile)
                return true;
            if (stepDelta is TilePos delta && ex.Tile.ManhattanTo(tile) == 1
                && visible?.Any(d => d.Tile == ex.Tile && d.Kind == kind) != true)
            {
                int gx = tile.X - ex.Tile.X;
                int gy = tile.Y - ex.Tile.Y;
                int sdx = Math.Sign(delta.X);
                int sdy = Math.Sign(delta.Y);
                if ((gx == delta.X && gy == delta.Y) || (gx != 0 && gx == sdx && gy == 0) || (gy != 0 && gy == sdy && gx == 0))
                    return true;
            }
        }
        return false;
    }

    private bool TryUpdateLootTarget(in HyunggaObservation obs, TilePos here, FloorSpec spec, out DetectedLoot? matched)
    {
        matched = null;
        long nowMs = obs.ElapsedMs;
        PruneBlacklist(nowMs);
        // A failed long chase does not imply failure from the next tile. Permit one
        // fresh approach if patrol has since brought us into direct pickup range.
        foreach (var drop in obs.LootDrops)
        {
            var key = (currentFloor, drop.Tile);
            if (here.ManhattanTo(drop.Tile) <= 1 && distantApproachRetries.TryGetValue(key, out long failedAt)
                && nowMs - failedAt >= 1800 && (drop.Tile == here || FindPathLengthBfs(here, drop.Tile, spec, nowMs, 1) == 1))
            {
                var progress = FindLootProgress(currentFloor, drop.Tile, drop.Kind, allowAdjacentShift: false);
                if (progress is not null)
                {
                    if (progress.DeferralReason != "chase_effort_exhausted"
                        || progress.TotalApproachAttempts != 0 || progress.DeferredEdges.Count > 0)
                        continue;

                    progress.DeferredUntilMs = null;
                    progress.DeferralReason = null;
                }
                distantApproachRetries.Remove(key);
                lootBlacklistUntilMs.Remove(key);
            }
            else if (here.ManhattanTo(drop.Tile) <= 1
                && FindLootProgress(currentFloor, drop.Tile, drop.Kind, allowAdjacentShift: false) is { } released
                && released.DeferralReason == "all_edges_unreachable" && released.UnreachableReleases >= 2
                && !released.AdjacentRetryUsed && released.DeferredUntilMs is long until && nowMs < until
                && nowMs - (until - RepeatedUnreachableDeferralMs) >= 1800
                && (drop.Tile == here || FindPathLengthBfs(here, drop.Tile, spec, nowMs, 1) == 1))
            {
                // A long unreachable deferral must not hide the drop once a single step reaches it.
                released.AdjacentRetryUsed = true;
                released.DeferredUntilMs = null;
                released.DeferralReason = null;
                lootBlacklistUntilMs.Remove(key);
            }
        }

        // Scrolling/projection may leave the real drop on an adjacent tile (perpendicular or forward)
        // upon arrival while the targeted tile itself is empty. Correct once before spending Comma in empty air.
        if (activeLootTarget == here && !lootArrivalCorrected && lootPickupAttempts == 0 && !lootTappedOnTile && !lootSeenAtArrival
            && lootSingleStepFromTile is TilePos source && source.ManhattanTo(here) == 1
            && nowMs - lootSingleStepMs is >= 0 and <= 700 && obs.ObservedFoot is { } foot
            && lastLootFrame is { } previous && previous.Floor == currentFloor && nowMs - previous.Ms is > 0 and <= 550
            && !obs.LootDrops.Any(d => d.Tile == here && d.Kind == activeLootKind))
        {
            int sx = here.X - source.X, sy = here.Y - source.Y;
            DetectedLoot? correction = null;
            foreach (var drop in obs.LootDrops)
            {
                if (drop.Tile == source || drop.Kind != activeLootKind)
                    continue;
                int dx = drop.Tile.X - here.X, dy = drop.Tile.Y - here.Y;
                if (Math.Abs(dx) + Math.Abs(dy) != 1)
                    continue;
                bool isPerpendicular = dx * sx + dy * sy == 0;
                bool isForward = dx == sx && dy == sy;
                if (!isPerpendicular && !isForward)
                    continue;
                bool seenInPrev = previous.Drops.Any(d => d.Kind == drop.Kind
                    && (d.Tile == drop.Tile || (isForward && d.Tile == here)));
                int along = (drop.PixelX - foot.X) * dx + (drop.PixelY - foot.Y) * dy;
                int perp = Math.Abs((drop.PixelX - foot.X) * dy - (drop.PixelY - foot.Y) * dx);
                bool bothSeen = previous.Drops.Any(d => d.Kind == activeLootKind && d.Tile == here)
                    && previous.Drops.Any(d => d.Kind == activeLootKind && d.Tile == drop.Tile);
                if (!seenInPrev || bothSeen || prePickupDistinctAdjacentDrops.Contains(drop.Tile)
                    || along is < 28 or > 84 || perp > 28
                    || IsBlacklisted(currentFloor, drop.Tile, nowMs) || IsExhaustedDrop(drop.Tile, drop.Kind, here)
                    || FindPathLengthBfs(here, drop.Tile, spec, nowMs, 1) != 1)
                    continue;
                if (correction.HasValue) { correction = null; break; }
                correction = drop;
            }
            if (correction is DetectedLoot corrected)
            {
                prePickupDistinctAdjacentDrops.Clear();
                lootArrivalCorrected = true;
                activeLootTarget = corrected.Tile;
                activeLootBestDist = 1;
                lootArrivedTile = null;
                lootLastSeenMs = nowMs;
                matched = corrected;
                return true;
            }
        }

        if (activeLootTarget is TilePos tracked && !lootTappedOnTile
            && here.ManhattanTo(tracked) <= 2
            && !obs.LootDrops.Any(d => d.Tile == tracked && d.Kind == activeLootKind))
        {
            // A scrolling item can land on a walkable tile in the projection for one frame.
            // Drop the stale target when the same kind reappears one tile away on a wall.
            bool IsExcludedNeighbor(LootKind kind, TilePos tile) => kind == activeLootKind
                && tile.ManhattanTo(tracked) == 1
                && spec.IsStaticBlocked(tile)
                && !prePickupDistinctAdjacentDrops.Contains(tile);
            bool staleArrival = tracked == here && trackedLootSight is { } lastSight
                && lastSight.Drop.Tile == tracked && nowMs - lastSight.SeenMs > 1200
                && obs.LootDrops.Any(d => d.Kind == activeLootKind && d.Tile.ManhattanTo(tracked) == 1
                    && !spec.IsStaticBlocked(d.Tile) && d.Tile != spec.AvoidPortal && d.Tile != spec.ExitPortal
                    && !IsBlacklisted(currentFloor, d.Tile, nowMs));
            // Standing on the drop can project it one tile further onto a wall (hunt_20261209_010245 F8:
            // J(19,19) seen from (19,18) and (22,14) read as J(19,20) from (19,19), so no comma was sent
            // in 8 tries). A drop already seen on this tile from two other tiles is real; pick it up.
            bool confirmedUnderFoot = tracked == here
                && FindLootProgress(currentFloor, tracked, activeLootKind, allowAdjacentShift: false) is { } trackedProgress
                && trackedProgress.SeenFrom.Count(t => t != tracked) >= 2;
            if ((!confirmedUnderFoot && (obs.LootDrops.Any(d => IsExcludedNeighbor(d.Kind, d.Tile))
                    || prevFrameIgnoredLoot.Any(d => IsExcludedNeighbor(d.Kind, d.Tile))))
                || staleArrival)
            {
                activeLootTarget = null;
                lootArrivedTile = null;
                lootChaseWallStartMs = 0;
                prePickupDistinctAdjacentDrops.Clear();
            }
        }

        if (activeLootTarget == here && !IsBlacklisted(currentFloor, here, obs.ElapsedMs))
        {
            DetectedLoot? underNow = null;
            foreach (DetectedLoot d in obs.LootDrops)
            {
                if (d.Tile == here)
                {
                    underNow = d;
                    break;
                }
            }
            if (underNow is DetectedLoot seenUnder)
            {
                lootLastSeenMs = obs.ElapsedMs;
                activeLootKind = seenUnder.Kind;
                matched = seenUnder;
                return true;
            }
            if (lootTappedOnTile
                || (lootArrivedTile == here && obs.ElapsedMs - lootArrivedAtMs < 1800)
                || obs.ElapsedMs - lootLastSeenMs <= 1800)
            {
                matched = new DetectedLoot(activeLootKind, here, 0, 0, 0, 0);
                return true;
            }
        }

        bool exitingSlow = waypointIndex == spec.SweepWaypoints.Length - 1 && obs.ElapsedMs - waypointStartedMs > 5000;
        bool inLootCooldown = obs.ElapsedMs < lootCooldownUntilMs;
        int curStepDx = prevCoord is TilePos pPrev1 ? here.X - pPrev1.X : 0;
        int curStepDy = prevCoord is TilePos pPrev2 ? here.Y - pPrev2.Y : 0;
        bool movedThisTick = curStepDx != 0 || curStepDy != 0;

        DetectedLoot? best = null;
        int bestScore = int.MaxValue;
        var nextIgnored = new List<(LootKind Kind, TilePos Tile)>();
        TilePos stepVec = new(curStepDx, curStepDy);
        foreach (DetectedLoot drop in obs.LootDrops)
        {
            if (IsBlacklisted(currentFloor, drop.Tile, obs.ElapsedMs)
                || IsLootDeferred(currentFloor, drop.Tile, drop.Kind, here, obs.ElapsedMs, movedThisTick ? stepVec : null, obs.LootDrops)
                || IsExhaustedDrop(drop.Tile, drop.Kind, here, movedThisTick ? stepVec : null, obs.LootDrops)
                || IsF10DoorwayTile(currentFloor, drop.Tile)
                || drop.Tile == spec.AvoidPortal || drop.Tile == spec.ExitPortal
                || spec.IsStaticBlocked(drop.Tile))
            {
                nextIgnored.Add((drop.Kind, drop.Tile));
                continue;
            }
            if (inLootCooldown && drop.Tile.ManhattanTo(here) > 3)
                continue;
            if (movedThisTick && activeLootTarget != drop.Tile)
            {
                int sdx = Math.Sign(curStepDx);
                int sdy = Math.Sign(curStepDy);
                bool shiftedFromIgnored = false;
                foreach (var ign in prevFrameIgnoredLoot)
                {
                    if (ign.Kind != drop.Kind || obs.LootDrops.Any(d => d.Kind == ign.Kind && d.Tile == ign.Tile))
                        continue;
                    int gx = drop.Tile.X - ign.Tile.X;
                    int gy = drop.Tile.Y - ign.Tile.Y;
                    bool exactShift = gx == curStepDx && gy == curStepDy;
                    bool partialScrollInMoveDir = Math.Abs(gx) + Math.Abs(gy) == 1
                        && ((gx != 0 && gx == sdx) || (gy != 0 && gy == sdy));
                    if (exactShift || partialScrollInMoveDir)
                    {
                        shiftedFromIgnored = true;
                        break;
                    }
                }
                if (shiftedFromIgnored)
                    continue;
            }

            LootTargetProgress? candProg = FindLootProgress(currentFloor, drop.Tile, drop.Kind);
            int maxPathDist = exitingSlow ? 2 : (drop.Kind == LootKind.Jinhobak ? 13 : 12);
            int pathDist = FindPathLengthBfs(here, drop.Tile, spec, obs.ElapsedMs, maxPathDist, excludedEdges: candProg?.DeferredEdges);
            // A short-lived block (monster in the way) should not hide a nearby drop, but a drop we
            // already had to release as unreachable must respect what the failed walk learned.
            if (pathDist < 0 && blockedEdgesUntilMs.Count > 0 && here.ManhattanTo(drop.Tile) <= 6
                && (candProg is null || (candProg.DeferredEdges.Count == 0 && candProg.UnreachableReleases == 0)))
                pathDist = FindPathLengthBfs(here, drop.Tile, spec, obs.ElapsedMs, maxPathDist, ignoreDynamicBlocks: true);
            if (pathDist < 0 || pathDist > maxPathDist)
            {
                if (candProg is not null && candProg.DeferredEdges.Count > 0 && candProg.DeferredUntilMs is null)
                {
                    DeferLootProgress(candProg, currentFloor, drop.Tile, obs.ElapsedMs, ReleaseUnreachable(candProg, DropDeferralMs), "all_edges_unreachable");
                    RecordLootDiagnostic(drop.Tile, drop.Kind, null, null, null, "release_deferred",
                        candProg.TotalApproachAttempts, 0, "all_edges_unreachable");
                }
                nextIgnored.Add((drop.Kind, drop.Tile));
                continue;
            }

            int score = pathDist * 10;
            if (drop.Kind == LootKind.Jinhobak)
            {
                // Compare travel plus pickup cost per point (Hobak 1, Jinhobak 1.25).
                score = options.UseRecordedSweep ? (score + 20) * 4 / 5 - 20 : score - 3;
            }
            if (pathDist == 0)
                score -= 100;
            if (pathDist == 1 && activeLootTarget is TilePos distant && here.ManhattanTo(distant) >= 3)
                score -= 40;
            if (activeLootTarget == drop.Tile)
                score -= here.ManhattanTo(drop.Tile) <= 3 ? 36 : 24;
            if (score < bestScore)
            {
                bestScore = score;
                best = drop;
            }
        }
        prevFrameIgnoredLoot.Clear();
        prevFrameIgnoredLoot.AddRange(nextIgnored);

        if (best is null)
        {
            lootShiftCandidate = null;
            lootShiftStreak = 0;
            // Committed looting: keep walking through momentary fireball/monster/2-tile sprite occlusion!
            if (activeLootTarget is TilePos cur && currentFloor > 0)
            {
                LootTargetProgress? curProg = FindLootProgress(currentFloor, cur, activeLootKind);
                bool progNotDeferred = curProg is null || (curProg.DeferredUntilMs is null && curProg.TotalFailedLandings < MaxTotalApproachFailures);
                bool activelyClosing = lootChaseWallStartMs > 0 && obs.ElapsedMs - lootChaseWallStartMs <= 1200 && here.ManhattanTo(cur) <= 6;
                bool withinOcclusionGrace = obs.ElapsedMs - lootLastSeenMs <= (here == cur ? 1800 : activelyClosing ? 2400 : 1200)
                    || (here.X == cur.X && here.Y == cur.Y + 1 && obs.ElapsedMs - lootLastSeenMs <= 2600)
                    || (curProg is { DeferredEdges.Count: > 0 } && here.ManhattanTo(cur) <= 4 && obs.ElapsedMs - curProg.LastAttemptMs <= 2600);
                bool pathStillExists = curProg is null || curProg.DeferredEdges.Count == 0
                    || FindPathLengthBfs(here, cur, spec, obs.ElapsedMs, 12, excludedEdges: curProg.DeferredEdges) >= 0;
                if (!IsBlacklisted(currentFloor, cur, obs.ElapsedMs)
                    && progNotDeferred
                    && withinOcclusionGrace
                    && pathStillExists
                    && here.ManhattanTo(cur) <= 12
                    && lootEffortMs.GetValueOrDefault((currentFloor, cur)) < 5500
                    && (lootChaseWallStartMs == 0 || obs.ElapsedMs - lootChaseWallStartMs < 8500)
                    && (!lootTappedOnTile || lootPickupAttempts < 2))
                {
                    if (LastLootDiagnostic is null || LastLootDiagnostic.TargetDecision is not ("defer_edge_reroute" or "release_deferred"))
                        RecordLootDiagnostic(cur, activeLootKind, null, null, here == cur ? "on_tile" : "occluded",
                            "retain_occluded", curProg?.TotalApproachAttempts ?? lootPickupAttempts,
                            curProg?.EdgeFailures.Values.DefaultIfEmpty(0).Max() ?? 0, curProg?.DeferralReason);
                    matched = new DetectedLoot(activeLootKind, cur, 0, 0, here.ManhattanTo(cur), 0);
                    return true;
                }
                if (curProg is not null && curProg.DeferredEdges.Count > 0 && !pathStillExists)
                {
                    DeferLootProgress(curProg, currentFloor, cur, obs.ElapsedMs, ReleaseUnreachable(curProg, DropDeferralMs), "all_edges_unreachable");
                    RecordLootDiagnostic(cur, activeLootKind, null, null, "occluded", "release_deferred",
                        curProg.TotalApproachAttempts, curProg.EdgeFailures.Values.DefaultIfEmpty(0).Max(), "all_edges_unreachable");
                }
                else
                {
                    RecordLootDiagnostic(cur, activeLootKind, null, null, null, "release_lost",
                        curProg?.TotalApproachAttempts ?? lootPickupAttempts, 0, curProg?.DeferralReason ?? "occlusion_expired");
                }
            }
            activeLootTarget = null;
            lootChaseWallStartMs = 0;
            return false;
        }

        if (activeLootTarget == best.Value.Tile)
            lootLastSeenMs = obs.ElapsedMs;

        if (activeLootTarget is TilePos existing && !IsBlacklisted(currentFloor, existing, obs.ElapsedMs))
        {
            DetectedLoot next = best.Value;
            bool existingSeen = obs.LootDrops.Any(d => d.Tile == existing);
            // If the camera settles while our HUD tile stays fixed, use the corrected tile of the same sprite.
            bool sameSpriteReprojected = !existingSeen && prevCoord == here && !lootTappedOnTile
                && here.ManhattanTo(existing) <= 3 && next.Tile.ManhattanTo(existing) == 1
                && trackedLootSight is { } sight && sight.Drop.Tile == existing
                && sight.Drop.Kind == activeLootKind && next.Kind == activeLootKind
                && obs.ElapsedMs - sight.SeenMs is >= 0 and <= 700
                && Math.Abs(sight.Drop.PixelX - next.PixelX) <= 16
                && Math.Abs(sight.Drop.PixelY - next.PixelY) <= 16;
            if ((next.Tile == here && existing != here) || sameSpriteReprojected)
            {
                lootLastSeenMs = obs.ElapsedMs;
                if (lootChaseWallStartMs == 0) lootChaseWallStartMs = obs.ElapsedMs;
                if (lootSessionStartedMs == 0) lootSessionStartedMs = obs.ElapsedMs;
                activeLootTarget = next.Tile;
                activeLootKind = next.Kind;
                activeLootBestDist = here.ManhattanTo(next.Tile);
                if (!sameSpriteReprojected)
                    lootPickupAttempts = 0;
                lootTappedOnTile = false;
                lootShiftCandidate = null;
                lootShiftStreak = 0;
                matched = best;
                return true;
            }

            int stepDx = prevCoord is TilePos prevP ? here.X - prevP.X : 0;
            int stepDy = prevCoord is TilePos prevP2 ? here.Y - prevP2.Y : 0;
            bool playerMoved = stepDx != 0 || stepDy != 0;

            if (playerMoved && !existingSeen && !spec.IsStaticBlocked(existing))
            {
                var expectedShifted = new TilePos(existing.X + stepDx, existing.Y + stepDy);
                int sdx = Math.Sign(stepDx), sdy = Math.Sign(stepDy);
                bool scrollShifted = obs.LootDrops.Any(d =>
                {
                    if (d.Kind != activeLootKind) return false;
                    if (lastLootFrame is { } prevF && prevF.Floor == currentFloor
                        && prevF.Drops.Any(p => p.Kind == d.Kind && p.Tile == d.Tile))
                        return false;
                    if (d.Tile == expectedShifted) return true;
                    int gx = d.Tile.X - existing.X, gy = d.Tile.Y - existing.Y;
                    return Math.Abs(gx) + Math.Abs(gy) == 1
                        && ((gx != 0 && gx == sdx && gy == 0) || (gy != 0 && gy == sdy && gx == 0));
                });
                if (scrollShifted)
                {
                    lootLastSeenMs = obs.ElapsedMs;
                    lootShiftCandidate = null;
                    lootShiftStreak = 0;
                    matched = new DetectedLoot(activeLootKind, existing, best.Value.PixelX, best.Value.PixelY, here.ManhattanTo(existing), best.Value.Area);
                    return true;
                }
            }

            if (!existingSeen && here.ManhattanTo(existing) <= 2
                && existing.ManhattanTo(best.Value.Tile) != 1
                && obs.ElapsedMs - lootLastSeenMs <= 700
                && lootEffortMs.GetValueOrDefault((currentFloor, existing)) < 5000
                && (lootChaseWallStartMs == 0 || obs.ElapsedMs - lootChaseWallStartMs < 8500))
            {
                matched = new DetectedLoot(activeLootKind, existing, 0, 0, here.ManhattanTo(existing), 0);
                return true;
            }

            if (existing != best.Value.Tile && existing.ManhattanTo(best.Value.Tile) <= 1)
            {
                bool existingBlocked = spec.IsStaticBlocked(existing);
                bool trulyStationary = !playerMoved && lastCmdHold is null && obs.ElapsedMs - lastMoveCmdMs >= 160;
                int ox = best.Value.Tile.X - existing.X;
                int oy = best.Value.Tile.Y - existing.Y;
                bool nonScrollShift = !existingSeen && !lootTappedOnTile && lootPickupAttempts == 0
                    && next.Kind == activeLootKind
                    && ((ox != 0 && ox != Math.Sign(stepDx)) || (oy != 0 && oy != Math.Sign(stepDy)));
                if (existingBlocked && !spec.IsStaticBlocked(best.Value.Tile))
                {
                    if (next.Kind != activeLootKind)
                        lootPickupAttempts = 0;
                    lootLastSeenMs = obs.ElapsedMs;
                    activeLootTarget = best.Value.Tile;
                    activeLootKind = best.Value.Kind;
                    activeLootBestDist = here.ManhattanTo(best.Value.Tile);
                    lootTappedOnTile = false;
                    lootShiftCandidate = null;
                    lootShiftStreak = 0;
                    matched = best;
                    return true;
                }
                if (trulyStationary || nonScrollShift)
                {
                    lootShiftStreak = lootShiftCandidate == best.Value.Tile ? lootShiftStreak + 1 : 1;
                    lootShiftCandidate = best.Value.Tile;
                    bool correctedAfterScroll = nonScrollShift && playerMoved
                        && ox * stepDx + oy * stepDy < 0
                        && trackedLootSight is { } prior && prior.Drop.Kind == next.Kind
                        && prior.Drop.Tile == existing && obs.ElapsedMs - prior.SeenMs is > 0 and <= 550
                        && Math.Abs(next.PixelX - prior.Drop.PixelX + stepDx * 54) <= 12
                        && Math.Abs(next.PixelY - prior.Drop.PixelY + stepDy * 54) <= 12;
                    if (lootShiftStreak >= 2 || correctedAfterScroll)
                    {
                        if (existingSeen || next.Kind != activeLootKind)
                            lootPickupAttempts = 0;
                        lootLastSeenMs = obs.ElapsedMs;
                        activeLootTarget = best.Value.Tile;
                        activeLootKind = best.Value.Kind;
                        activeLootBestDist = here.ManhattanTo(best.Value.Tile);
                        lootTappedOnTile = false;
                        lootShiftCandidate = null;
                        lootShiftStreak = 0;
                        matched = best;
                        return true;
                    }
                }
                else
                {
                    lootShiftCandidate = null;
                    lootShiftStreak = 0;
                }
            }

            if (existing.ManhattanTo(best.Value.Tile) <= 1 && (here.ManhattanTo(existing) <= 3 || lootShiftStreak > 0))
            {
                matched = new DetectedLoot(activeLootKind, existing, best.Value.PixelX, best.Value.PixelY, here.ManhattanTo(existing), best.Value.Area);
                return true;
            }
        }

        matched = best;
        lootShiftCandidate = null;
        lootShiftStreak = 0;
        if (activeLootTarget is null || activeLootTarget.Value.ManhattanTo(best.Value.Tile) > 1)
        {
            LootTargetProgress prog = GetOrCreateLootProgress(currentFloor, best.Value.Tile, best.Value.Kind, obs.ElapsedMs, obs.LootDrops);
            lootLastSeenMs = obs.ElapsedMs;
            activeLootTarget = best.Value.Tile;
            activeLootKind = best.Value.Kind;
            activeLootBestDist = here.ManhattanTo(best.Value.Tile);
            lootLastTickMs = obs.ElapsedMs;
            lootChaseWallStartMs = obs.ElapsedMs;
            if (lootSessionStartedMs == 0) lootSessionStartedMs = obs.ElapsedMs;
            if (prog.OnTileCommasSent == 0)
                lootPickupAttempts = 0;
            lootTappedOnTile = false;
            lootArrivalCorrected = false;
            prePickupDistinctAdjacentDrops.Clear();
            RecordLootDiagnostic(best.Value.Tile, best.Value.Kind, null, null, null,
                prog.TotalApproachAttempts > 0 ? "reacquire_persistent" : "acquire_fresh",
                prog.TotalApproachAttempts, prog.EdgeFailures.Values.DefaultIfEmpty(0).Max(), prog.DeferralReason);
        }
        return true;
    }

    private void RecordLootDiagnostic(
        TilePos? targetTile,
        LootKind kind,
        string? approachEdge,
        string? sendResult,
        string? landingObservation,
        string? targetDecision,
        int cumulativeAttempts,
        int edgeFailures,
        string? deferralReason)
    {
        LastLootDiagnostic = new LootDiagnostic(
            targetTile,
            kind.ToString(),
            approachEdge,
            sendResult,
            landingObservation,
            targetDecision,
            cumulativeAttempts,
            edgeFailures,
            deferralReason);
    }

    private LootTargetProgress? FindLootProgress(int floor, TilePos tile, LootKind kind, IReadOnlyList<DetectedLoot>? visibleDrops = null, bool allowAdjacentShift = true)
    {
        foreach (LootTargetProgress entry in lootProgressEntries)
        {
            if (entry.Floor == floor && entry.Kind == kind && entry.AnchorTile == tile)
                return entry;
        }
        if (!allowAdjacentShift)
            return null;
        foreach (LootTargetProgress entry in lootProgressEntries)
        {
            if (entry.Floor != floor || entry.Kind != kind || entry.AnchorTile.ManhattanTo(tile) != 1)
                continue;
            if (entry.KnownDistinctNeighbors.Contains(tile) || prePickupDistinctAdjacentDrops.Contains(tile))
                continue;
            if (visibleDrops?.Any(d => d.Kind == kind && d.Tile == entry.AnchorTile) == true)
                continue;
            if (entry.TotalFailedLandings > 0 || entry.DeferredUntilMs is not null || activeLootTarget == entry.AnchorTile)
                return entry;
        }
        return null;
    }

    private LootTargetProgress GetOrCreateLootProgress(int floor, TilePos tile, LootKind kind, long nowMs, IReadOnlyList<DetectedLoot>? visibleDrops = null)
    {
        if (FindLootProgress(floor, tile, kind, visibleDrops) is LootTargetProgress existing)
        {
            existing.LastSeenMs = nowMs;
            existing.UnoccludedAbsentSinceMs = null;
            return existing;
        }
        var created = new LootTargetProgress
        {
            Floor = floor,
            AnchorTile = tile,
            Kind = kind,
            FirstSeenMs = nowMs,
            LastSeenMs = nowMs,
            LastAttemptMs = nowMs
        };
        lootProgressEntries.Add(created);
        return created;
    }

    private void DeferLootProgress(LootTargetProgress progress, int floor, TilePos targetTile, long nowMs, long deferMs, string reason, bool blacklist = true, bool countFailure = true)
    {
        progress.DeferredUntilMs = nowMs + deferMs;
        progress.DeferralReason = reason;
        if (blacklist)
            BlacklistLoot(floor, targetTile, nowMs + deferMs, countFailure: countFailure);
    }

    private bool IsLootDeferred(int floor, TilePos tile, LootKind kind, TilePos here, long nowMs, TilePos? stepDelta, IReadOnlyList<DetectedLoot>? visible)
    {
        foreach (LootTargetProgress entry in lootProgressEntries)
        {
            if (entry.Floor != floor || entry.Kind != kind || entry.DeferredUntilMs is not long until || nowMs >= until)
                continue;
            if (entry.AnchorTile == tile)
                return true;
            if (here == tile || entry.KnownDistinctNeighbors.Contains(tile))
                continue;
            if (stepDelta is TilePos delta && entry.AnchorTile.ManhattanTo(tile) == 1
                && nowMs - entry.LastSeenMs <= 2500
                && visible?.Any(d => d.Tile == entry.AnchorTile && d.Kind == kind) != true)
            {
                int gx = tile.X - entry.AnchorTile.X;
                int gy = tile.Y - entry.AnchorTile.Y;
                int sdx = Math.Sign(delta.X), sdy = Math.Sign(delta.Y);
                if ((gx == delta.X && gy == delta.Y) || (gx != 0 && gx == sdx && gy == 0) || (gy != 0 && gy == sdy && gx == 0))
                    return true;
            }
        }
        return false;
    }

    private void UpdateLootProgressObservations(in HyunggaObservation obs, TilePos here, long nowMs)
    {
        for (int i = 0; i < obs.LootDrops.Count; i++)
        {
            DetectedLoot d1 = obs.LootDrops[i];
            for (int j = i + 1; j < obs.LootDrops.Count; j++)
            {
                DetectedLoot d2 = obs.LootDrops[j];
                if (d1.Kind != d2.Kind || d1.Tile.ManhattanTo(d2.Tile) != 1)
                    continue;
                FindLootProgress(currentFloor, d1.Tile, d1.Kind, allowAdjacentShift: false)?.KnownDistinctNeighbors.Add(d2.Tile);
                FindLootProgress(currentFloor, d2.Tile, d2.Kind, allowAdjacentShift: false)?.KnownDistinctNeighbors.Add(d1.Tile);
            }
        }

        for (int i = lootProgressEntries.Count - 1; i >= 0; i--)
        {
            LootTargetProgress entry = lootProgressEntries[i];
            if (entry.Floor != currentFloor)
            {
                lootProgressEntries.RemoveAt(i);
                continue;
            }
            if (entry.DeferredUntilMs is long until && nowMs >= until && nowMs - entry.LastSeenMs > 5000)
            {
                lootProgressEntries.RemoveAt(i);
                continue;
            }
            bool visible = obs.LootDrops.Any(d => d.Kind == entry.Kind && d.Tile == entry.AnchorTile);
            if (visible)
            {
                entry.LastSeenMs = nowMs;
                entry.UnoccludedAbsentSinceMs = null;
                entry.SeenFrom.Add(here);
                continue;
            }
            if (activeLootTarget == entry.AnchorTile || pendingPickupStep?.TargetTile == entry.AnchorTile)
                continue;
            bool clearView = here != entry.AnchorTile && here.ManhattanTo(entry.AnchorTile) <= 4
                && !(here.X == entry.AnchorTile.X && here.Y == entry.AnchorTile.Y + 1)
                && obs.VisibleMonsters?.Contains(entry.AnchorTile) != true;
            if (!clearView)
            {
                entry.UnoccludedAbsentSinceMs = null;
                continue;
            }
            entry.UnoccludedAbsentSinceMs ??= nowMs;
            if (nowMs - entry.UnoccludedAbsentSinceMs.Value >= 420)
                lootProgressEntries.RemoveAt(i);
        }
    }

    private HyunggaCommand? ResolvePendingPickupStep(in HyunggaObservation obs, TilePos here, FloorSpec spec, long now)
    {
        if (pendingPickupStep is not { } pending || pending.Floor != currentFloor)
            return null;

        LootTargetProgress progress = GetOrCreateLootProgress(pending.Floor, pending.TargetTile, pending.Kind, now, obs.LootDrops);
        int edgeFailCount = progress.EdgeFailures.GetValueOrDefault((pending.FromTile, pending.Direction));
        string edgeLabel = $"{pending.FromTile}-{pending.Direction}->{pending.TargetTile}";

        if (here == pending.TargetTile)
        {
            pendingPickupStep = null;
            progress.LastAttemptMs = now;
            activeLootTarget = pending.TargetTile;
            activeLootKind = pending.Kind;
            RecordLootDiagnostic(pending.TargetTile, pending.Kind, edgeLabel, pending.KeySequenceSent ? "sent" : "observed", "landed", "landed_before_pickup", progress.TotalApproachAttempts, edgeFailCount, progress.DeferralReason);
            return null;
        }

        if (here == pending.FromTile)
        {
            pending.OriginObservationsAfterSend++;
            long refMs = pending.SentAtMs ?? pending.CommandMs;
            bool sendAttempted = pending.KeySequenceSent;
            bool sendFailedExplicitly = pending.SentAtMs.HasValue && !pending.KeySequenceSent;
            bool shouldWait = !sendFailedExplicitly
                && (sendAttempted || (pending.IsPlainStepRetry && pending.OriginObservationsAfterSend == 1))
                && now - refMs < PendingLandingWaitMs;
            if (shouldWait)
            {
                PauseWaypointTimer(now, lastFloorStepMs >= 0 ? Math.Clamp(now - lastFloorStepMs, 0, 250) : 0);
                if (lastFloorStepMs >= 0)
                    lastFloorStepMs = now;
                activeLootTarget = pending.TargetTile;
                activeLootKind = pending.Kind;
                lootLastSeenMs = Math.Max(lootLastSeenMs, now - 100);
                lastSteerProgressMs = now;
                Phase = PilotPhase.LootPickup;
                RecordLootDiagnostic(pending.TargetTile, pending.Kind, edgeLabel,
                    sendAttempted ? "sent" : "plain_step_wait", "origin_wait", "retain_pending_landing",
                    progress.TotalApproachAttempts, edgeFailCount, progress.DeferralReason);
                return new(null, null, null, false, null, $"{currentFloor}굴 {pending.Kind} 착지 관측 대기 {pending.FromTile}->{pending.TargetTile}");
            }

            pendingPickupStep = null;
            lootPickupAttempts = Math.Min(lootPickupAttempts, 1);
            bool mobOccupiedDest = visibleOccupants.Contains(pending.TargetTile);
            progress.LastAttemptMs = now;
            string decision = "keep_retry";
            if (mobOccupiedDest)
            {
                int strikes = blockedEdgeStrikes.GetValueOrDefault((pending.FromTile, pending.Direction)) + 1;
                blockedEdgeStrikes[(pending.FromTile, pending.Direction)] = strikes;
                blockedEdgesUntilMs[(pending.FromTile, pending.Direction)] = now + 2_500;
                StuckDetoursTriggered++;
                ResetDiscreteStepAttempt();
                decision = "mob_occupied_retry";
                activeLootTarget = pending.TargetTile;
                activeLootKind = pending.Kind;
                lootLastSeenMs = Math.Max(lootLastSeenMs, now - 100);
            }
            else
            {
                progress.TotalFailedLandings++;
                if (!sendFailedExplicitly)
                {
                    edgeFailCount++;
                    progress.EdgeFailures[(pending.FromTile, pending.Direction)] = edgeFailCount;
                }
                if (edgeFailCount >= MaxEdgeApproachFailures && progress.DeferredEdges.Add((pending.FromTile, pending.Direction)))
                {
                    int strikes = blockedEdgeStrikes.GetValueOrDefault((pending.FromTile, pending.Direction)) + 1;
                    blockedEdgeStrikes[(pending.FromTile, pending.Direction)] = strikes;
                    blockedEdgesUntilMs[(pending.FromTile, pending.Direction)] = now + Math.Max(12_000, BlockedEdgeTtl(obs.AdjacentMonsters, strikes));
                    StuckDetoursTriggered++;
                    ResetDiscreteStepAttempt();
                    decision = "defer_edge_reroute";
                    progress.DeferralReason = $"edge_blocked:{pending.FromTile}-{pending.Direction}";
                }
                if (progress.TotalFailedLandings >= MaxTotalApproachFailures)
                {
                    DeferLootProgress(progress, currentFloor, pending.TargetTile, now, DropDeferralMs, "attempt_budget_exhausted");
                    activeLootTarget = null;
                    completedBurstTarget = null;
                    lootTappedOnTile = false;
                    lootArrivedTile = null;
                    decision = "release_deferred";
                }
                else
                {
                    activeLootTarget = pending.TargetTile;
                    activeLootKind = pending.Kind;
                    lootLastSeenMs = Math.Max(lootLastSeenMs, now - 100);
                }
            }
            RecordLootDiagnostic(pending.TargetTile, pending.Kind, edgeLabel,
                sendFailedExplicitly ? "send_failed" : (sendAttempted ? "sent" : "untracked_step"),
                "origin_failed", decision, progress.TotalApproachAttempts, edgeFailCount, progress.DeferralReason);
            return null;
        }

        // Landed on a third tile (knockback/drift/unrelated move): do not confirm burst pickup.
        pendingPickupStep = null;
        lootPickupAttempts = 0;
        progress.TotalFailedLandings++;
        progress.LastAttemptMs = now;
        string driftDecision = "drifted_keep";
        if (progress.TotalFailedLandings >= MaxTotalApproachFailures)
        {
            DeferLootProgress(progress, currentFloor, pending.TargetTile, now, DropDeferralMs, "attempt_budget_exhausted");
            activeLootTarget = null;
            completedBurstTarget = null;
            lootTappedOnTile = false;
            lootArrivedTile = null;
            driftDecision = "release_deferred";
        }
        RecordLootDiagnostic(pending.TargetTile, pending.Kind, edgeLabel,
            pending.KeySequenceSent ? "sent" : (pending.SentAtMs.HasValue ? "send_failed" : "untracked_step"),
            "drifted", driftDecision, progress.TotalApproachAttempts, edgeFailCount, progress.DeferralReason);
        return null;
    }

    private void BlacklistCluster(TilePos center, long untilMs)
    {
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
                clusterBlacklistUntilMs[new TilePos(center.X + dx, center.Y + dy)] = untilMs;
        }
    }

    private bool IsClusterBlacklisted(TilePos tile, long nowMs) =>
        clusterBlacklistUntilMs.TryGetValue(tile, out long until) && nowMs < until;

    private void PruneClusterBlacklist(long nowMs)
    {
        if (clusterBlacklistUntilMs.Count == 0)
            return;
        var expired = new List<TilePos>();
        foreach (var kv in clusterBlacklistUntilMs)
        {
            if (nowMs >= kv.Value)
                expired.Add(kv.Key);
        }
        foreach (TilePos k in expired)
            clusterBlacklistUntilMs.Remove(k);
    }

    private void BlacklistLoot(int floor, TilePos tile, long untilMs, bool countFailure)
    {
        distantApproachRetries.Remove((floor, tile));
        if (countFailure)
            LootBlacklistsTriggered++;
        lootEffortMs.Remove((floor, tile));
        lootBlacklistUntilMs[(floor, tile)] = untilMs;
    }

    private bool IsBlacklisted(int floor, TilePos tile, long nowMs) =>
        lootBlacklistUntilMs.TryGetValue((floor, tile), out long until) && nowMs < until;

    private void PruneBlacklist(long nowMs)
    {
        if (lootBlacklistUntilMs.Count == 0)
            return;
        var expired = new List<(int, TilePos)>();
        foreach (var kv in lootBlacklistUntilMs)
        {
            if (nowMs >= kv.Value)
                expired.Add(kv.Key);
        }
        foreach (var k in expired)
            lootBlacklistUntilMs.Remove(k);
    }

    private static readonly GameKey[] BfsHorizFirst = [GameKey.Left, GameKey.Right, GameKey.Up, GameKey.Down];

    private GameKey? SteerTowards(TilePos from, TilePos to, FloorSpec? spec, int closeMonsters, long nowMs,
        bool preferForward = false, bool retryObstructions = true, IReadOnlySet<(TilePos From, GameKey Dir)>? excludedEdges = null)
    {
        PruneBlockedEdges(nowMs);

        if (lastSteerFrom == from && lastSteerDir is GameKey prevDir)
        {
            long stuckThresholdMs = closeMonsters >= 1 ? 550 : 380;
            bool blocked = options.UseRecordedSweep
                ? consecutiveHoldSamples >= 2 && nowMs - lastSteerProgressMs >= (closeMonsters >= 1 ? 760 : 640)
                : nowMs - lastSteerProgressMs >= stuckThresholdMs || nowMs - sameTileSinceMs >= stuckThresholdMs + 280;
            if (blocked && !IsEdgeBlocked(from, prevDir, nowMs))
            {
                int strikes = blockedEdgeStrikes.GetValueOrDefault((from, prevDir)) + 1;
                blockedEdgeStrikes[(from, prevDir)] = strikes;
                long ttl = BlockedEdgeTtl(closeMonsters, strikes);
                blockedEdgesUntilMs[(from, prevDir)] = nowMs + ttl;
                StuckDetoursTriggered++;
                lastSteerProgressMs = nowMs;
                sameTileSinceMs = nowMs;
            }
        }
        else
        {
            if (lastSteerFrom is TilePos previous && lastSteerDir is GameKey successful
                && StepTile(previous, successful) == from)
            {
                blockedEdgesUntilMs.Remove((previous, successful));
                mixedInputBlockedUntilMs.Remove((previous, successful));
                blockedEdgeStrikes.Remove((previous, successful));
            }
            lastSteerFrom = from;
            lastSteerProgressMs = nowMs;
            sameTileSinceMs = nowMs;
        }

        GameKey? nextDir = FindNextStep(from, to, spec, nowMs, preferForward: preferForward, excludedEdges: excludedEdges);
        if (retryObstructions && nextDir is null && from != to && blockedEdgesUntilMs.Count > 0)
            nextDir = FindNextStep(from, to, spec, nowMs, retryObstructions: true, preferForward: preferForward, excludedEdges: excludedEdges);
        if (lastSteerDir != nextDir)
            lastSteerProgressMs = nowMs;
        lastSteerDir = nextDir;
        return nextDir;
    }

    private long BlockedEdgeTtl(int adjacent, int strikes)
    {
        if (options.UseRecordedSweep)
            return adjacent > 0 ? Math.Min(9_000, 3_000L * strikes) : Math.Min(30_000, 10_000L * strikes);
        return adjacent > 0 ? Math.Min(15_000, 5_000L * strikes) : Math.Min(90_000, 30_000L * strikes);
    }

    private int FindPathLengthBfs(TilePos from, TilePos to, FloorSpec spec, long nowMs, int maxDist = 48, bool ignoreDynamicBlocks = false,
        IReadOnlySet<(TilePos From, GameKey Dir)>? excludedEdges = null)
    {
        if (from == to)
            return 0;

        int minX = Math.Min(0, Math.Min(from.X, to.X));
        int maxX = Math.Max(spec.MaxX, Math.Max(from.X, to.X));
        int minY = Math.Min(0, Math.Min(from.Y, to.Y));
        int maxY = Math.Max(spec.MaxY, Math.Max(from.Y, to.Y));

        var visited = new HashSet<TilePos> { from };
        var queue = new Queue<(TilePos Pos, int Dist)>();
        queue.Enqueue((from, 0));

        while (queue.Count > 0)
        {
            var (cur, dist) = queue.Dequeue();
            if (dist >= maxDist)
                continue;

            foreach (GameKey dir in BfsHorizFirst)
            {
                if (excludedEdges?.Contains((cur, dir)) == true
                    || (!ignoreDynamicBlocks && IsEdgeBlocked(cur, dir, nowMs))
                    || !spec.CanStep(cur, dir))
                    continue;
                TilePos next = StepTile(cur, dir);
                if (next.X < minX || next.X > maxX || next.Y < minY || next.Y > maxY)
                    continue;
                if (next == to)
                    return dist + 1;
                if (visited.Add(next))
                    queue.Enqueue((next, dist + 1));
            }
        }

        return -1;
    }

    private GameKey? FindNextStep(TilePos from, TilePos to, FloorSpec? spec, long nowMs, bool retryObstructions = false, bool preferForward = false,
        IReadOnlySet<(TilePos From, GameKey Dir)>? excludedEdges = null)
    {
        if (from == to)
            return null;
        int minX = spec is null ? Math.Min(from.X, to.X) - 2 : 0;
        int maxX = spec?.MaxX ?? Math.Max(from.X, to.X) + 2;
        int minY = spec is null ? Math.Min(from.Y, to.Y) - 2 : 0;
        int maxY = spec?.MaxY ?? Math.Max(from.Y, to.Y) + 2;

        var costs = new Dictionary<TilePos, int> { [from] = 0 };
        var queue = new PriorityQueue<(TilePos Tile, GameKey? First, int Cost), (int Estimate, int Order)>();
        int order = 0;
        queue.Enqueue((from, null, 0), (from.ManhattanTo(to), order++));
        while (queue.TryDequeue(out var node, out _))
        {
            if (costs[node.Tile] != node.Cost)
                continue;
            if (node.Tile == to)
                return node.First;
            foreach (GameKey dir in BfsHorizFirst)
            {
                if (excludedEdges?.Contains((node.Tile, dir)) == true)
                    continue;
                TilePos next = StepTile(node.Tile, dir);
                if (next.X < minX || next.X > maxX || next.Y < minY || next.Y > maxY)
                    continue;
                if (f10NeedsSouthClearance && spec?.Floor == 10 && (next.Y < 7 || next == spec.Spawn))
                    continue;
                if (spec is not null && !spec.CanStep(node.Tile, dir, explicitTarget: to))
                    continue;
                bool demonstrated = spec is null || (options.UseRecordedSweep
                    ? DemonstratedWalk.ContainsRecorded(spec.Floor, node.Tile, next)
                    : DemonstratedWalk.Contains(spec.Floor, node.Tile, next));
                int cost = node.Cost + (demonstrated ? 1 : 3);
                if (node.Tile == from && visibleOccupants.Contains(next) && next != to)
                    cost += 8;
                if (preferForward && node.Tile == from && next == prevCoord && next != to)
                    cost += 2;
                if (blockedEdgesUntilMs.TryGetValue((node.Tile, dir), out long until) && until > nowMs)
                {
                    if (!retryObstructions) continue;
                    // A failed tap AND hold on the same edge is stronger evidence than
                    // a short hold alone. Prefer probing other exits when all are obstructed.
                    if (node.Tile == from && mixedInputBlockedUntilMs.GetValueOrDefault((from, dir)) > nowMs)
                        cost += 120;
                    int strikes = blockedEdgeStrikes.GetValueOrDefault((node.Tile, dir));
                    int baseRetry = spec is not null && demonstrated ? 80 : 120;
                    cost += baseRetry + (strikes * 25);
                }
                if (costs.TryGetValue(next, out int old) && cost >= old)
                    continue;
                costs[next] = cost;
                queue.Enqueue((next, node.First ?? dir, cost), (cost + next.ManhattanTo(to), order++));
            }
        }
        return null;
    }

    private bool IsDashLaneClear(TilePos from, GameKey dir, int steps, FloorSpec spec, long nowMs)
    {
        TilePos cur = from;
        for (int s = 0; s < steps; s++)
        {
            if (IsEdgeBlocked(cur, dir, nowMs) || !spec.CanStep(cur, dir))
                return false;
            TilePos next = StepTile(cur, dir);
            if (next.X < 1 || next.X > spec.MaxX - 1)
                return false;
            cur = next;
        }
        return true;
    }

    private bool IsEdgeBlocked(TilePos from, GameKey dir, long nowMs) =>
        blockedEdgesUntilMs.TryGetValue((from, dir), out long until) && nowMs < until;

    private void PruneBlockedEdges(long nowMs)
    {
        if (blockedEdgesUntilMs.Count == 0)
            return;
        var expired = new List<(TilePos, GameKey)>();
        foreach (var kv in blockedEdgesUntilMs)
        {
            if (nowMs >= kv.Value)
                expired.Add(kv.Key);
        }
        foreach (var k in expired)
        {
            blockedEdgesUntilMs.Remove(k);
            mixedInputBlockedUntilMs.Remove(k);
        }
    }

    private static TilePos StepTile(TilePos from, GameKey key) => key switch
    {
        GameKey.Up => new(from.X, from.Y - 1),
        GameKey.Down => new(from.X, from.Y + 1),
        GameKey.Left => new(from.X - 1, from.Y),
        GameKey.Right => new(from.X + 1, from.Y),
        _ => from
    };

    private static TilePos StepTileOffset(TilePos from, GameKey key, int steps) => key switch
    {
        GameKey.Up => new(from.X, from.Y - steps),
        GameKey.Down => new(from.X, from.Y + steps),
        GameKey.Left => new(from.X - steps, from.Y),
        GameKey.Right => new(from.X + steps, from.Y),
        _ => from
    };

}
