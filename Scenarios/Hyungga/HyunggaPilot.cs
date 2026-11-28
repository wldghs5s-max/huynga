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
    IReadOnlyList<TilePos>? VisibleMonsters = null);

readonly record struct HyunggaCommand(
    GameKey? Hold,
    GameKey? Tap,
    ClickTarget? Click,
    bool PauseAndAlert,
    string? AlertReason,
    string StatusNote);

sealed class HyunggaPilot
{
    private readonly HyunggaPilotOptions options;
    private readonly Dictionary<(int Floor, TilePos Tile), long> lootBlacklistUntilMs = new();
    private readonly Dictionary<(int Floor, TilePos Tile), long> lootEffortMs = new();
    private readonly Dictionary<TilePos, long> clusterBlacklistUntilMs = new();

    private long? coordLostSinceMs;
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
    private TilePos? lastSteerFrom;
    private GameKey? lastSteerDir;
    private long lastSteerProgressMs;
    private long sameTileSinceMs;
    private long waypointStartedMs;

    // MP/HP sustain state
    private long lastDigit1Ms = -10000;
    private int healBurstRemaining;
    private long nextHealTapMs;

    // Loot state
    private TilePos? activeLootTarget;
    private LootKind activeLootKind = LootKind.Hobak;
    private int activeLootBestDist = int.MaxValue;
    private long lootLastTickMs;
    private long lootLastSeenMs;
    private long lootChaseWallStartMs;
    private int lootTapsOnTile;
    private long nextLootTapMs;
    private long? lootAbsentSinceMs;
    private TilePos? lootShiftCandidate;
    private int lootShiftStreak;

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
    private TilePos? activeClusterTarget;
    private long clusterChaseStartedMs;
    private long clusterCooldownUntilMs;
    private long nextPortalNudgeMs;
    private bool committedExitDoorway;
    private long floorEnteredMs;
    private long? lowMonstersSinceMs;
    private long lastDashMs = -10000;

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
    public int CurrentFloor => currentFloor;
    public int CurrentWaypointIndex => waypointIndex;

    public void Reset()
    {
        coordLostSinceMs = null;
        currentFloor = 0;
        waypointIndex = 0;
        prevCoord = null;
        pendingFloor = 0;
        pendingFloorStreak = 0;
        pendingFloorSinceMs = 0;
        blockedEdgesUntilMs.Clear();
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
        lootTapsOnTile = 0;
        nextLootTapMs = 0;
        lootShiftCandidate = null;
        lootShiftStreak = 0;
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
        activeClusterTarget = null;
        clusterChaseStartedMs = 0;
        clusterCooldownUntilMs = 0;
        clusterBlacklistUntilMs.Clear();
        nextPortalNudgeMs = 0;
        committedExitDoorway = false;
        floorEnteredMs = 0;
        lowMonstersSinceMs = null;
        lastDashMs = -10000;
        lootBlacklistUntilMs.Clear();
        lootEffortMs.Clear();
        StuckDetoursTriggered = 0;
        LootBlacklistsTriggered = 0;
        DashesTriggered = 0;
        PinkBalloonHitsAttempted = 0;
        Phase = PilotPhase.TownWalkEntrance;
    }

    public HyunggaCommand Step(in HyunggaObservation obs)
    {
        HyunggaCommand command = Decide(obs);
        // Only time actually spent holding the requested direction is evidence of an obstruction.
        if (command.Hold != lastSteerDir || command.Hold is null)
            lastSteerFrom = null;
        return command;
    }

    private HyunggaCommand Decide(in HyunggaObservation obs)
    {
        // 1. Hard safety boundary: unknown popup / overlay -> immediate stop + alert.
        if (obs.UnknownOverlay)
        {
            Phase = PilotPhase.Paused;
            return new HyunggaCommand(null, null, null, true, "알 수 없는 팝업/오버레이 감지", "긴급정지: 팝업");
        }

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
            return new(null, null, null, false, null, "맵 제목·좌표 동기화 대기");

        bool inTown = obs.Location.Kind == MapKind.Town;
        if (inTown)
        {
            if (currentFloor > 0)
            {
                if (currentFloor == HyunggaMaps.MaxFloor) CompletedLoops++;
                blockedEdgesUntilMs.Clear();
                lastSteerFrom = null;
                lastSteerDir = null;
            }
            currentFloor = 0;
            pendingFloor = 0;
            pendingFloorStreak = 0;
            activeLootTarget = null;
            prevCoord = here;
            return TrySustain(obs, here) ?? StepTown(obs, here);
        }

        int detectedFloor = obs.Location.Floor;
        if (detectedFloor is < 1 or > HyunggaMaps.MaxFloor)
            return new(null, null, null, false, null, "굴 번호 확인 중");

        if (detectedFloor != currentFloor)
        {
            FloorSpec next = HyunggaMaps.GetFloor(detectedFloor);
            if (currentFloor > 0)
            {
                if (pendingFloor != detectedFloor)
                {
                    pendingFloor = detectedFloor;
                    pendingFloorStreak = 0;
                    pendingFloorSinceMs = obs.ElapsedMs;
                }
                pendingFloorStreak++;
                FloorSpec old = HyunggaMaps.GetFloor(currentFloor);
                TilePos? source = detectedFloor > currentFloor ? old.ExitPortal : old.AvoidPortal;
                bool stale = source is TilePos portal && here.ManhattanTo(portal) <= 1;
                if ((stale && obs.ElapsedMs - pendingFloorSinceMs < 600)
                    || (pendingFloorStreak < 2 && coordJump < 6))
                    return new(null, null, null, false, null, $"{currentFloor}굴→{detectedFloor}굴 좌표 갱신 대기");
            }
            if (currentFloor == 0 && detectedFloor == 1 && awaitingEntry)
                EmptyDungeonsEntered++;
            awaitingEntry = false;
            OnEnteredFloor(detectedFloor, obs.ElapsedMs, here, here.ManhattanTo(next.Spawn) <= 4);
        }
        pendingFloor = 0;
        pendingFloorStreak = 0;

        FloorSpec spec = HyunggaMaps.GetFloor(currentFloor);
        long now = obs.ElapsedMs;
        // Generalized doorway/tunnel exit commitment: engage ONLY after actually reaching ExitPortal,
        // then stay committed going north without ever reversing South if stepping into (ExitPortal.X, Y-1..3).
        if (here == spec.ExitPortal && waypointIndex >= spec.ExitApproachIndex)
            committedExitDoorway = true;
        else if (here.X != spec.ExitPortal.X || here.Y > spec.ExitPortal.Y || waypointIndex < spec.ExitApproachIndex)
            committedExitDoorway = false;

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
        if (here == spec.ExitPortal && currentFloor != 5)
        {
            Phase = PilotPhase.HuntFloor;
            waypointIndex = spec.SweepWaypoints.Length - 1;
            prevCoord = here;
            activeLootTarget = null;
            GameKey? tap = null;
            if (now >= nextPortalNudgeMs)
            {
                tap = spec.ExitStepKey;
                nextPortalNudgeMs = now + 300;
            }
            return new(null, tap, null, false, null, $"{currentFloor}굴 출구 통과 대기");
        }

        if (TrySustain(obs, here) is HyunggaCommand sustain)
            return sustain;
        HyunggaCommand command = StepDungeonFloor(obs, here);
        prevCoord = here;
        return command;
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
                    Phase = PilotPhase.SustainMpHp;
                    lastSteerProgressMs = obs.ElapsedMs;
                    prevCoord = here;
                    healBurstRemaining--;
                    nextHealTapMs = obs.ElapsedMs + 160;
                    return new HyunggaCommand(null, GameKey.Digit7, null, false, null, $"체력 회복(7) HP:{obs.HpRatio:P0}");
                }
            }

            if (obs.HpRatio > 0 && obs.HpRatio < 0.70 && obs.ElapsedMs >= nextHealTapMs)
            {
                Phase = PilotPhase.SustainMpHp;
                lastSteerProgressMs = obs.ElapsedMs;
                prevCoord = here;
                nextHealTapMs = obs.ElapsedMs + 180;
                return new HyunggaCommand(null, GameKey.Digit7, null, false, null, $"긴급 체력 회복(7) HP:{obs.HpRatio:P0}");
            }

            // MP below threshold -> cast `1` (공력증강) then queue 5x `7`.
            if (obs.MpRatio > 0 && obs.MpRatio < options.MpThreshold
                && obs.HpRatio >= 0.55
                && obs.ElapsedMs - lastDigit1Ms >= 2500)
            {
                Phase = PilotPhase.SustainMpHp;
                lastSteerProgressMs = obs.ElapsedMs;
                prevCoord = here;
                lastDigit1Ms = obs.ElapsedMs;
                healBurstRemaining = 5;
                nextHealTapMs = obs.ElapsedMs + 220;
                SustainsTriggered++;
                return new HyunggaCommand(null, GameKey.Digit1, null, false, null, $"마력 회복(1+7x5) MP:{obs.MpRatio:P0}");
            }
        }

        return null;
    }

    private void OnEnteredFloor(int floor, long nowMs, TilePos here, bool freshEntry)
    {
        currentFloor = floor;
        FloorSpec spec = HyunggaMaps.GetFloor(floor);
        waypointIndex = freshEntry ? 0 : ChooseBestStartWaypointIndex(spec, here);
        waypointStartedMs = nowMs;
        activeLootTarget = null;
        activeLootKind = LootKind.Hobak;
        activeLootBestDist = int.MaxValue;
        lootLastTickMs = 0;
        lootLastSeenMs = 0;
        lootAbsentSinceMs = null;
        lootChaseWallStartMs = 0;
        lootTapsOnTile = 0;
        lootShiftCandidate = null;
        lootShiftStreak = 0;
        lootEffortMs.Clear();
        blockedEdgesUntilMs.Clear();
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
        activeClusterTarget = null;
        clusterChaseStartedMs = 0;
        clusterCooldownUntilMs = 0;
        clusterBlacklistUntilMs.Clear();
        nextPortalNudgeMs = 0;
        committedExitDoorway = false;
        floorEnteredMs = nowMs;
        lowMonstersSinceMs = null;
        lastDashMs = nowMs - 2500;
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

    private HyunggaCommand StepDungeonFloor(in HyunggaObservation obs, TilePos here)
    {
        FloorSpec spec = HyunggaMaps.GetFloor(currentFloor);
        PruneClusterBlacklist(obs.ElapsedMs);

        // Step off a back-portal immediately if spawned on top or nudged near AvoidPortal.
        if (spec.AvoidPortal is TilePos avoid && here == avoid)
        {
            GameKey? stepOff = SteerTowards(here, spec.Spawn, spec, obs.AdjacentMonsters, obs.ElapsedMs);
            lastFacingDir = stepOff;
            return new(stepOff, null, null, false, null, $"{currentFloor}굴 역주행 포탈 이탈");
        }

        long nowMs = obs.ElapsedMs;
        // Finish the last steps toward the portal unless an unblacklisted drop is right nearby and we aren't stalled.
        bool hasNearbyUnblacklistedDrop = activeLootTarget is not null
            || obs.LootDrops.Any(d => !IsBlacklisted(currentFloor, d.Tile, nowMs)
                && d.Tile != spec.AvoidPortal
                && d.Tile != spec.ExitPortal
                && !IsStaticBlocked(d.Tile, spec.StaticBlockedRects)
                && d.Tile.ManhattanTo(here) <= 4);
        bool exitingTooSlow = waypointIndex == spec.SweepWaypoints.Length - 1 && nowMs - waypointStartedMs > 5000;
        if (waypointIndex >= spec.ExitApproachIndex && here.ManhattanTo(spec.ExitPortal) <= 2
            && (!hasNearbyUnblacklistedDrop || exitingTooSlow))
        {
            waypointIndex = spec.SweepWaypoints.Length - 1;
            GameKey? move = SteerTowards(here, spec.ExitPortal, spec, obs.AdjacentMonsters, nowMs);
            return new(move, null, null, false, null, $"{currentFloor}굴 출구 접근");
        }

        // Priority 1a: If a drop is already under our feet, grab it before chasing anything else.
        bool lootUnderFoot = !IsBlacklisted(currentFloor, here, obs.ElapsedMs)
            && (obs.LootDrops.Any(d => d.Tile == here)
                || (activeLootTarget is TilePos curUnder && curUnder == here && (lootTapsOnTile > 0 || obs.ElapsedMs - lootLastSeenMs <= 500)));

        // Priority 1b: Chase & Space-attack fleeing pink balloon mob before it escapes.
        if (!lootUnderFoot && TryStepPinkBalloon(obs, here, spec, out HyunggaCommand pinkCmd))
            return pinkCmd;

        // Priority 1c: Pick up dropped 호박 / 진호박 nearby (committed even when occluded behind 2-tile tall sprite/fireball).
        if (TryUpdateLootTarget(obs, here, spec, out DetectedLoot? lootObj))
        {
            Phase = PilotPhase.LootPickup;
            waypointStartedMs = obs.ElapsedMs;
            TilePos targetTile = activeLootTarget!.Value;

            if (here.ManhattanTo(targetTile) == 0)
            {
                lastSteerProgressMs = obs.ElapsedMs;
                bool stillVisible = obs.LootDrops.Any(d => d.Tile == targetTile);
                if (stillVisible) lootAbsentSinceMs = null;
                if (lootTapsOnTile > 0 && !stillVisible)
                {
                    lootAbsentSinceMs ??= obs.ElapsedMs;
                    if (obs.ElapsedMs - lootAbsentSinceMs < 420)
                        return new(null, null, null, false, null, "줍기 후 같은 칸 재확인");
                    activeLootTarget = null;
                    lootAbsentSinceMs = null;
                    return new(null, null, null, false, null, "줍기 입력 후 드랍 소실 확인");
                }
                if (lootTapsOnTile >= 2 && obs.ElapsedMs >= nextLootTapMs)
                {
                    BlacklistLoot(currentFloor, targetTile, obs.ElapsedMs + 12_000, countFailure: true);
                    activeLootTarget = null;
                    return new(null, null, null, false, null, "두 번 줍기 후에도 드랍 잔존·해당 칸 유예");
                }
                else if (obs.ElapsedMs >= nextLootTapMs)
                {
                    lootTapsOnTile++;
                    nextLootTapMs = obs.ElapsedMs + 350;
                    lootAbsentSinceMs = null;
                    PickupsAttempted++;
                    return new HyunggaCommand(null, options.PickupKey, null, false, null, $"{currentFloor}굴 줍기({lootObj?.Kind}) {here}");
                }
                else
                {
                    return new HyunggaCommand(null, null, null, false, null, $"{currentFloor}굴 아이템 위 정지");
                }
            }
            else
            {
                int curDist = here.ManhattanTo(targetTile);
                long rawDelta = lootLastTickMs > 0 ? Math.Clamp(obs.ElapsedMs - lootLastTickMs, 0, 250) : 80;
                lootLastTickMs = obs.ElapsedMs;
                var effortKey = (currentFloor, targetTile);
                long totalEffort;
                if (curDist < activeLootBestDist)
                {
                    // Reset stagnant chase timer whenever we actively close Manhattan distance toward the drop.
                    activeLootBestDist = curDist;
                    lootChaseWallStartMs = obs.ElapsedMs;
                    totalEffort = 0;
                    lootEffortMs[effortKey] = 0;
                }
                else
                {
                    long weightedDelta = obs.NearbyMonsters >= 2 ? Math.Max(20, (rawDelta * 4) / 10) : rawDelta;
                    totalEffort = lootEffortMs.GetValueOrDefault(effortKey) + weightedDelta;
                    lootEffortMs[effortKey] = totalEffort;
                }

                if (totalEffort >= 5000 || (lootChaseWallStartMs > 0 && obs.ElapsedMs - lootChaseWallStartMs >= 10000))
                {
                    BlacklistLoot(currentFloor, targetTile, obs.ElapsedMs + 180_000, countFailure: true);
                    activeLootTarget = null;
                }
                else
                {
                    GameKey? lootMove = SteerTowards(here, targetTile, spec, obs.AdjacentMonsters, obs.ElapsedMs);
                    lastFacingDir = lootMove;
                    return new HyunggaCommand(lootMove, null, null, false, null, $"{currentFloor}굴 {lootObj?.Kind ?? LootKind.Hobak} 이동 {here}->{targetTile}");
                }
            }
        }

        Phase = PilotPhase.HuntFloor;

        // Live observations contain only sprite locations on the main playfield.
        TilePos? pullTarget = obs.NearestClusterTile;
        int pullSize = obs.NearestClusterSize;
        if (options.EngageMonsterClusters && waypointIndex < spec.ExitApproachIndex
            && obs.VisibleMonsters is { } visible && activeClusterTarget is null && obs.ElapsedMs >= clusterCooldownUntilMs)
        {
            int best = int.MinValue;
            foreach (var tile in visible)
            {
                int distance = here.ManhattanTo(tile);
                if (distance is < 3 or > 11 || tile == spec.ExitPortal || tile == spec.AvoidPortal
                    || IsClusterBlacklisted(tile, obs.ElapsedMs) || !spec.HasClearSight(here, tile))
                    continue;
                int size = visible.Count(other => other.ManhattanTo(tile) <= 2 && spec.HasClearSight(tile, other));
                int followers = visible.Count(other => here.ManhattanTo(other) <= 5 && spec.HasClearSight(here, other)
                    && tile.ManhattanTo(other) <= 6 && spec.HasClearSight(tile, other));
                int score = 4 * size + 2 * followers - distance;
                if (score <= best || FindPathLengthBfs(here, tile, spec, obs.ElapsedMs, distance + 1) < 0)
                    continue;
                best = score;
                pullTarget = tile;
                pullSize = size;
            }
        }
        if (options.EngageMonsterClusters && waypointIndex < spec.ExitApproachIndex)
        {
            if (activeClusterTarget is null
                && obs.ElapsedMs >= clusterCooldownUntilMs
                && pullTarget is TilePos ct
                && !IsClusterBlacklisted(ct, obs.ElapsedMs))
            {
                int clusterDist = FindPathLengthBfs(here, ct, spec, obs.ElapsedMs, maxDist: 48);
                bool inRange = clusterDist >= 2 && clusterDist <= (obs.VisibleMonsters is null ? 9 : 11)
                    && (obs.VisibleMonsters is not null || pullSize >= 3);
                if (inRange)
                {
                    activeClusterTarget = ct;
                    clusterChaseStartedMs = obs.ElapsedMs;
                }
            }

            if (activeClusterTarget is TilePos target)
            {
                if (here.ManhattanTo(target) <= 2
                    || (obs.VisibleMonsters is { } seen && (!spec.HasClearSight(here, target)
                        || !seen.Any(m => m.ManhattanTo(target) <= 2)))
                    || obs.ElapsedMs - clusterChaseStartedMs >= 2800
                    || FindPathLengthBfs(here, target, spec, obs.ElapsedMs, maxDist: 48) < 0)
                {
                    BlacklistCluster(target, obs.ElapsedMs + 10_000);
                    clusterCooldownUntilMs = obs.ElapsedMs + 2500;
                    activeClusterTarget = null;
                }
                else
                {
                    GameKey? clusterMove = SteerTowards(here, target, spec, obs.AdjacentMonsters, obs.ElapsedMs);
                    int bfsPath = clusterMove is not null ? FindPathLengthBfs(here, target, spec, obs.ElapsedMs, maxDist: 14) : -1;
                    if (obs.VisibleMonsters is not null && (clusterMove is null || bfsPath < 0))
                    {
                        BlacklistCluster(target, obs.ElapsedMs + 10_000);
                        activeClusterTarget = null;
                        clusterCooldownUntilMs = obs.ElapsedMs + 900;
                    }
                    else
                    {
                        waypointStartedMs = obs.ElapsedMs;
                        lastFacingDir = clusterMove;
                        return new HyunggaCommand(clusterMove, null, null, false, null, $"{currentFloor}굴 몹 무리 접근 {here}->{target}");
                    }
                }
            }
        }
        else if (activeClusterTarget is TilePos activeCt)
        {
            BlacklistCluster(activeCt, obs.ElapsedMs + 10_000);
            clusterCooldownUntilMs = obs.ElapsedMs + 2500;
            activeClusterTarget = null;
        }

        // Early exit to next floor if caller provides TotalFloorMonsters <= 2 with no nearby mobs/drops/balloon.
        if (obs.TotalFloorMonsters is >= 0 and <= 2
            && obs.NearbyMonsters == 0
            && obs.LootDrops.Count == 0
            && obs.PinkBalloon is null)
        {
            lowMonstersSinceMs ??= obs.ElapsedMs;
            int minSweepIdx = Math.Min(3, spec.SweepWaypoints.Length - 1);
            if (waypointIndex < spec.ExitApproachIndex
                && (waypointIndex >= minSweepIdx || obs.ElapsedMs - floorEnteredMs >= 10_000)
                && obs.ElapsedMs - lowMonstersSinceMs.Value >= 1500)
            {
                waypointIndex = Math.Max(waypointIndex, spec.ExitApproachIndex);
                waypointStartedMs = obs.ElapsedMs;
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
            if (here == curWp || intermediateReached || obs.ElapsedMs - waypointStartedMs > 12000)
            {
                waypointIndex++;
                waypointStartedMs = obs.ElapsedMs;
                continue;
            }
            break;
        }

        TilePos wp = spec.SweepWaypoints[waypointIndex];
        GameKey? prevFacing = lastSteerDir;
        GameKey? sweepMove = SteerTowards(here, wp, spec, obs.AdjacentMonsters, obs.ElapsedMs);
        lastFacingDir = sweepMove;

        // Occasional non-spam 풍신보(2): only on straight open corridors >= 5 tiles with no mobs or drops nearby.
        GameKey? dashTap = null;
        if (obs.NearbyMonsters == 0 && obs.VisibleMonsters is not { Count: > 0 }
            && obs.LootDrops.Count == 0
            && obs.PinkBalloon is null
            && obs.MpRatio >= 0.45
            && obs.ElapsedMs - lastDashMs >= 2500
            && sweepMove is GameKey dashDir && prevFacing == sweepMove
            && (here.X == wp.X || here.Y == wp.Y)
            && here.ManhattanTo(wp) >= 5
            && IsDashLaneClear(here, dashDir, 5, spec, obs.ElapsedMs))
        {
            lastDashMs = obs.ElapsedMs;
            DashesTriggered++;
            dashTap = GameKey.Digit2;
        }

        if (sweepMove is null && here != wp)
            return new(null, null, null, false, null, $"{currentFloor}굴 순회 경로 없음 {here}->{wp}");
        return new HyunggaCommand(sweepMove, dashTap, null, false, null, $"{currentFloor}굴 순회[{waypointIndex + 1}/{spec.SweepWaypoints.Length}] {here}->{wp}");
    }

    private bool TryStepPinkBalloon(in HyunggaObservation obs, TilePos here, FloorSpec spec, out HyunggaCommand cmd)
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
        if (pathDist < 0 || pathDist > Math.Min(14, here.ManhattanTo(targetBalloon) + 1)
            || !spec.HasClearSight(here, targetBalloon) || obs.ElapsedMs - pinkChaseStartedMs >= 10_000)
        {
            pinkCooldownUntilMs = obs.ElapsedMs + 12_000;
            pinkChaseStartedMs = 0;
            lastPinkTile = null;
            return false;
        }

        Phase = PilotPhase.HuntPinkBalloon;
        waypointStartedMs = obs.ElapsedMs;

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

    private bool TryUpdateLootTarget(in HyunggaObservation obs, TilePos here, FloorSpec spec, out DetectedLoot? matched)
    {
        matched = null;
        PruneBlacklist(obs.ElapsedMs);

        if (activeLootTarget == here && lootTapsOnTile > 0 && !IsBlacklisted(currentFloor, here, obs.ElapsedMs))
        {
            matched = new DetectedLoot(activeLootKind, here, 0, 0, 0, 0);
            return true;
        }

        bool exitingSlow = waypointIndex == spec.SweepWaypoints.Length - 1 && obs.ElapsedMs - waypointStartedMs > 5000;

        DetectedLoot? best = null;
        int bestScore = int.MaxValue;
        foreach (DetectedLoot drop in obs.LootDrops)
        {
            if (IsBlacklisted(currentFloor, drop.Tile, obs.ElapsedMs)
                || drop.Tile == spec.AvoidPortal || drop.Tile == spec.ExitPortal
                || IsStaticBlocked(drop.Tile, spec.StaticBlockedRects))
                continue;

            int maxPathDist = exitingSlow ? 2 : (drop.Kind == LootKind.Jinhobak ? 13 : 12);
            int pathDist = FindPathLengthBfs(here, drop.Tile, spec, obs.ElapsedMs);
            if (pathDist < 0 || pathDist > maxPathDist)
                continue;

            // Slightly prioritize purple 진호박 if equidistant
            int score = pathDist == 0 ? -100 : (pathDist * 10) - (drop.Kind == LootKind.Jinhobak ? 3 : 0);
            if (activeLootTarget == drop.Tile)
                score -= 24; // Avoid alternating between two equally near drops on every frame.
            if (score < bestScore)
            {
                bestScore = score;
                best = drop;
            }
        }

        if (best is null)
        {
            lootShiftCandidate = null;
            lootShiftStreak = 0;
            // Committed looting: keep walking through momentary fireball/monster/2-tile sprite occlusion!
            if (activeLootTarget is TilePos cur
                && currentFloor > 0
                && !IsBlacklisted(currentFloor, cur, obs.ElapsedMs)
                && obs.ElapsedMs - lootLastSeenMs <= 1200 && here.ManhattanTo(cur) <= 12
                && lootEffortMs.GetValueOrDefault((currentFloor, cur)) < 5500
                && (lootChaseWallStartMs == 0 || obs.ElapsedMs - lootChaseWallStartMs < 9000)
                && lootTapsOnTile < 2)
            {
                matched = new DetectedLoot(activeLootKind, cur, 0, 0, here.ManhattanTo(cur), 0);
                return true;
            }
            activeLootTarget = null;
            lootChaseWallStartMs = 0;
            return false;
        }

        if (activeLootTarget == best.Value.Tile)
            lootLastSeenMs = obs.ElapsedMs;

        if (activeLootTarget is TilePos existing && !IsBlacklisted(currentFloor, existing, obs.ElapsedMs))
        {
            // Never stay pinned to an adjacent tile if the drop is directly under our feet right now.
            if (best.Value.Tile == here && existing != here)
            {
                lootLastSeenMs = lootChaseWallStartMs = obs.ElapsedMs;
                activeLootTarget = here;
                activeLootKind = best.Value.Kind;
                activeLootBestDist = 0;
                lootTapsOnTile = 0;
                lootShiftCandidate = null;
                lootShiftStreak = 0;
                matched = best;
                return true;
            }

            if (existing != best.Value.Tile && existing.ManhattanTo(best.Value.Tile) <= 1)
            {
                // Snap immediately if existing was walled, or after 2 consistent ticks when standing still.
                bool existingBlocked = IsStaticBlocked(existing, spec.StaticBlockedRects);
                if (existingBlocked && !IsStaticBlocked(best.Value.Tile, spec.StaticBlockedRects))
                {
                    lootLastSeenMs = lootChaseWallStartMs = obs.ElapsedMs;
                    activeLootTarget = best.Value.Tile;
                    activeLootKind = best.Value.Kind;
                    activeLootBestDist = here.ManhattanTo(best.Value.Tile);
                    lootTapsOnTile = 0;
                    lootShiftCandidate = null;
                    lootShiftStreak = 0;
                    matched = best;
                    return true;
                }
                if (prevCoord == here || existingBlocked)
                {
                    lootShiftStreak = lootShiftCandidate == best.Value.Tile ? lootShiftStreak + 1 : 1;
                    lootShiftCandidate = best.Value.Tile;
                    if (lootShiftStreak >= 2)
                    {
                        lootLastSeenMs = lootChaseWallStartMs = obs.ElapsedMs;
                        activeLootTarget = best.Value.Tile;
                        activeLootKind = best.Value.Kind;
                        activeLootBestDist = here.ManhattanTo(best.Value.Tile);
                        lootTapsOnTile = 0;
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

            if (existing.ManhattanTo(best.Value.Tile) <= 1 && here.ManhattanTo(existing) <= 3)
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
            lootLastSeenMs = obs.ElapsedMs;
            activeLootTarget = best.Value.Tile;
            activeLootKind = best.Value.Kind;
            activeLootBestDist = here.ManhattanTo(best.Value.Tile);
            lootLastTickMs = obs.ElapsedMs;
            lootChaseWallStartMs = obs.ElapsedMs;
            lootTapsOnTile = 0;
        }
        return true;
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

    private GameKey? SteerTowards(TilePos from, TilePos to, FloorSpec? spec, int closeMonsters, long nowMs)
    {
        PruneBlockedEdges(nowMs);

        if (lastSteerFrom == from && lastSteerDir is GameKey prevDir)
        {
            long stuckThresholdMs = closeMonsters >= 1 ? 550 : 380;
            if (nowMs - lastSteerProgressMs >= stuckThresholdMs || nowMs - sameTileSinceMs >= stuckThresholdMs + 280)
            {
                int strikes = blockedEdgeStrikes.GetValueOrDefault((from, prevDir)) + 1;
                blockedEdgeStrikes[(from, prevDir)] = strikes;
                long ttl = closeMonsters >= 1 ? Math.Min(15_000, 5_000L * strikes) : Math.Min(20_000, 8_000L * strikes);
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
                blockedEdgeStrikes.Remove((previous, successful));
            }
            lastSteerFrom = from;
            lastSteerProgressMs = nowMs;
            sameTileSinceMs = nowMs;
        }

        GameKey? nextDir = FindNextStep(from, to, spec, nowMs);
        if (nextDir is null && from != to && blockedEdgesUntilMs.Count > 0)
            nextDir = FindNextStep(from, to, spec, nowMs, retryObstructions: true);
        if (lastSteerDir != nextDir)
            lastSteerProgressMs = nowMs;
        lastSteerDir = nextDir;
        return nextDir;
    }

    private int FindPathLengthBfs(TilePos from, TilePos to, FloorSpec spec, long nowMs, int maxDist = 48)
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
                if (IsEdgeBlocked(cur, dir, nowMs) || IsStaticEdgeBlocked(cur, dir, spec))
                    continue;
                TilePos next = StepTile(cur, dir);
                if (next.X < minX || next.X > maxX || next.Y < minY || next.Y > maxY)
                    continue;
                if (next == spec.ExitPortal || next == spec.AvoidPortal || IsStaticBlocked(next, spec.StaticBlockedRects))
                    continue;
                if (next == to)
                    return dist + 1;
                if (visited.Add(next))
                    queue.Enqueue((next, dist + 1));
            }
        }

        return -1;
    }

    private GameKey? FindNextStep(TilePos from, TilePos to, FloorSpec? spec, long nowMs, bool retryObstructions = false)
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
                TilePos next = StepTile(node.Tile, dir);
                if (next.X < minX || next.X > maxX || next.Y < minY || next.Y > maxY
                    || IsStaticEdgeBlocked(node.Tile, dir, spec))
                    continue;
                if (spec is not null && (next == spec.AvoidPortal || (next == spec.ExitPortal && next != to)
                    || IsStaticBlocked(next, spec.StaticBlockedRects)))
                    continue;
                int cost = node.Cost + (spec is null || DemonstratedWalk.Contains(spec.Floor, node.Tile, next) ? 1 : 3);
                if (blockedEdgesUntilMs.TryGetValue((node.Tile, dir), out long until) && until > nowMs)
                {
                    if (!retryObstructions) continue;
                    // Use deterministic strike penalty rather than wall-clock modulo so blocked routes do not oscillate.
                    cost += 100 + Math.Min(40, blockedEdgeStrikes.GetValueOrDefault((node.Tile, dir)) * 6);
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
            if (IsEdgeBlocked(cur, dir, nowMs) || IsStaticEdgeBlocked(cur, dir, spec))
                return false;
            TilePos next = StepTile(cur, dir);
            if (next.X < 1 || next.X > spec.MaxX - 1 || next.Y < 0 || next.Y > spec.MaxY
                || IsStaticEdgeBlocked(cur, dir, spec))
                return false;
            if (next == spec.ExitPortal || next == spec.AvoidPortal)
                return false;
            if (IsStaticBlocked(next, spec.StaticBlockedRects))
                return false;
            cur = next;
        }
        return true;
    }

    private static bool IsStaticEdgeBlocked(TilePos from, GameKey dir, FloorSpec? spec) =>
        spec is not null && dir == GameKey.Down && spec.IsDownBlocked(StepTile(from, GameKey.Down));

    private static bool IsStaticBlocked(TilePos pos, TileRect[] staticBlocked)
    {
        foreach (TileRect rect in staticBlocked)
        {
            if (rect.Contains(pos))
                return true;
        }
        return false;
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
            blockedEdgesUntilMs.Remove(k);
    }

    private static TilePos StepTile(TilePos from, GameKey key) => key switch
    {
        GameKey.Up => new(from.X, from.Y - 1),
        GameKey.Down => new(from.X, from.Y + 1),
        GameKey.Left => new(from.X - 1, from.Y),
        GameKey.Right => new(from.X + 1, from.Y),
        _ => from
    };

}
