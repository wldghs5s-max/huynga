using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;

sealed record HuntTraceEntry(
    [property: JsonPropertyName("ms")] long Ms,
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("map")] string Map,
    [property: JsonPropertyName("floor")] int Floor,
    [property: JsonPropertyName("wp")] int WaypointIndex,
    [property: JsonPropertyName("x")] int? X,
    [property: JsonPropertyName("y")] int? Y,
    [property: JsonPropertyName("hp")] double Hp,
    [property: JsonPropertyName("mp")] double Mp,
    [property: JsonPropertyName("modal")] bool Modal,
    [property: JsonPropertyName("modalSum")] string? ModalSummary,
    [property: JsonPropertyName("drops")] int Drops,
    [property: JsonPropertyName("nearbyMobs")] int NearbyMonsters,
    [property: JsonPropertyName("totalMobs")] int TotalMonsters,
    [property: JsonPropertyName("hold")] string? Hold,
    [property: JsonPropertyName("tap")] string? Tap,
    [property: JsonPropertyName("click")] string? Click,
    [property: JsonPropertyName("alert")] string? Alert,
    [property: JsonPropertyName("note")] string Note,
    [property: JsonPropertyName("snapshot")] string? Snapshot,
    [property: JsonPropertyName("screenMobs")] IReadOnlyList<TilePos>? ScreenMobs,
    [property: JsonPropertyName("speakingGhosts")] IReadOnlyCollection<TilePos>? SpeakingGhosts,
    [property: JsonPropertyName("lootTargets")] IReadOnlyList<DetectedLoot> LootTargets,
    [property: JsonPropertyName("pickupWithStep")] bool? PickupWithStep,
    [property: JsonPropertyName("deathSkulls")] IReadOnlyList<TilePos>? DeathSkulls,
    [property: JsonPropertyName("alertKind")] string? AlertKind = null,
    [property: JsonPropertyName("alertFile")] string? AlertFile = null,
    [property: JsonPropertyName("footX")] int? FootX = null,
    [property: JsonPropertyName("footY")] int? FootY = null,
    [property: JsonPropertyName("previousSpeakerTiles")] IReadOnlyCollection<TilePos>? PreviousSpeakerTiles = null,
    [property: JsonPropertyName("lootDiag")] LootDiagnostic? LootDiag = null);

sealed class HuntTelemetryRecorder : IDisposable
{
    private const double VideoFps = 4.0;
    private const long VideoIntervalMs = 250;
    private const long TraceIntervalMs = 250;
    private const long FarmScoreWindowMs = 420_000;
    private const int MaxSnapshots = 160;
    private const int MaxExceptionSnapshots = 12;
    private const int MaxKeepHuntDirs = 8;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record MediaJob(Mat Frame1080p, bool WriteVideo, string? SnapshotPath, long ElapsedMs);

    private sealed class FloorStat
    {
        public long DwellMs;
        public int Detours;
        public int LootBlacklists;
        public int EarlyExits;
    }

    private readonly string snapshotsDir;
    private readonly BlockingCollection<MediaJob> queue = new(boundedCapacity: 32);
    private readonly StreamWriter traceWriter;
    private readonly Thread workerThread;
    private readonly Dictionary<string, long> lastSnapByTag = new(StringComparer.Ordinal);
    private readonly Dictionary<int, FloorStat> floorStats = new();

    private long lastVideoMs = -VideoIntervalMs;
    private long lastTraceMs = -TraceIntervalMs;
    private long lastTickMs;
    private int lastFloor = -1;
    private int lastTrackedWaypoint = -1;
    private long sameWaypointSinceMs;
    private PilotPhase lastPhase = PilotPhase.Paused;
    private bool lastModal;
    private int prevDetours;
    private int prevBlacklists;
    private int prevEarlyExits;
    private int snapshotCount;
    private int exceptionSnapshotCount;
    private int writtenVideoFrames;
    private int coordMissCount;
    private int completedLoops;
    private int pickupsAttempted;
    private int sustainsTriggered;
    private int emptyDungeonsEntered;
    private int totalDetours;
    private int totalBlacklists;
    private int totalEarlyExits;
    private int dashesTriggered;
    private string? lastAlertReason;
    private string? farmScoreSnapshot;
    private string endReason = "정상 종료";
    private int disposed;

    public string SessionDir { get; }
    public string SummaryPath { get; }

    public HuntTelemetryRecorder(string sessionDir)
    {
        SessionDir = sessionDir;
        SummaryPath = Path.Combine(sessionDir, "summary.txt");
        snapshotsDir = Path.Combine(sessionDir, "snapshots");
        Directory.CreateDirectory(sessionDir);
        Directory.CreateDirectory(snapshotsDir);

        traceWriter = new StreamWriter(
            Path.Combine(sessionDir, "trace.jsonl"),
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };

        workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "HuntTelemetryWorker"
        };
        workerThread.Start();
    }

    public static void PruneOldHuntSessions(string recordingsRoot)
    {
        try
        {
            if (!Directory.Exists(recordingsRoot))
                return;
            // Only manage hunt_* folders; never touch --record session_* folders.
            var huntDirs = new DirectoryInfo(recordingsRoot)
                .GetDirectories("hunt_*")
                .OrderByDescending(d => d.Name, StringComparer.Ordinal)
                .ToArray();
            for (int i = MaxKeepHuntDirs; i < huntDirs.Length; i++)
                huntDirs[i].Delete(recursive: true);
        }
        catch
        {
        }
    }

    public void RecordTick(
        Mat frame1080p,
        long elapsedMs,
        in HyunggaObservation obs,
        in HyunggaCommand cmd,
        HyunggaPilot pilot,
        bool isFirstTick,
        string? alertFilePath = null,
        string? alertKind = null)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;

        int floor = pilot.CurrentFloor;
        if (!floorStats.TryGetValue(floor, out FloorStat? fStat))
        {
            fStat = new FloorStat();
            floorStats[floor] = fStat;
        }

        if (lastTickMs > 0 && elapsedMs > lastTickMs)
            fStat.DwellMs += Math.Min(elapsedMs - lastTickMs, 1000);
        lastTickMs = elapsedMs;

        int detoursDelta = Math.Max(0, pilot.StuckDetoursTriggered - prevDetours);
        int blacklistsDelta = Math.Max(0, pilot.LootBlacklistsTriggered - prevBlacklists);
        int earlyDelta = Math.Max(0, pilot.EarlyExitsTriggered - prevEarlyExits);
        prevDetours = pilot.StuckDetoursTriggered;
        prevBlacklists = pilot.LootBlacklistsTriggered;
        prevEarlyExits = pilot.EarlyExitsTriggered;

        fStat.Detours += detoursDelta;
        fStat.LootBlacklists += blacklistsDelta;
        fStat.EarlyExits += earlyDelta;

        if (!obs.HasCoord)
            coordMissCount++;

        completedLoops = pilot.CompletedLoops;
        pickupsAttempted = pilot.PickupsAttempted;
        sustainsTriggered = pilot.SustainsTriggered;
        emptyDungeonsEntered = pilot.EmptyDungeonsEntered;
        totalDetours = pilot.StuckDetoursTriggered;
        totalBlacklists = pilot.LootBlacklistsTriggered;
        totalEarlyExits = pilot.EarlyExitsTriggered;
        dashesTriggered = pilot.DashesTriggered;

        if (cmd.PauseAndAlert && !string.IsNullOrWhiteSpace(cmd.AlertReason))
            lastAlertReason = cmd.AlertReason;

        if (floor <= 0 || floor != lastFloor || pilot.CurrentWaypointIndex != lastTrackedWaypoint)
        {
            lastTrackedWaypoint = pilot.CurrentWaypointIndex;
            sameWaypointSinceMs = elapsedMs;
        }
        bool repeatedLootAnom = pilot.LastLootDiagnostic is { } lootDiag
            && (lootDiag.CumulativeAttempts >= 3 || lootDiag.EdgeFailures >= 2 || !string.IsNullOrEmpty(lootDiag.DeferralReason));
        bool prolongedWaypointStall = floor > 0 && elapsedMs - sameWaypointSinceMs >= 25_000;

        string? snapTag = ChooseSnapshotTag(obs, cmd, floor, isFirstTick, detoursDelta, blacklistsDelta, earlyDelta);
        bool alertDue = snapTag == "alert";
        bool scoreDue = elapsedMs >= FarmScoreWindowMs && farmScoreSnapshot is null
            && snapTag is not ("start" or "alert");
        if (scoreDue)
            snapTag = "score_7min";
        bool exceptionDue = snapshotCount >= MaxSnapshots
            && !alertDue && !scoreDue
            && exceptionSnapshotCount < MaxExceptionSnapshots
            && (repeatedLootAnom || prolongedWaypointStall);
        if (snapTag is null && exceptionDue)
            snapTag = "repeat_anom";
        else if (exceptionDue)
            snapTag = "repeat_" + snapTag;

        string? snapRel = null;
        string? snapFull = null;
        if (snapTag is not null && (snapshotCount < MaxSnapshots || scoreDue || alertDue || exceptionDue))
        {
            string rateTag = exceptionDue ? "repeat_anom" : snapTag;
            long cooldownMs = exceptionDue ? 8000 : (snapTag is "start" or "alert" or "floor" or "score_7min" ? 0 : (snapTag == "coord_miss" ? 3000 : 1200));
            if (cooldownMs == 0 || !lastSnapByTag.TryGetValue(rateTag, out long prevSnapMs) || elapsedMs - prevSnapMs >= cooldownMs)
            {
                lastSnapByTag[rateTag] = elapsedMs;
                snapshotCount++;
                if (exceptionDue)
                    exceptionSnapshotCount++;
                string fileName = $"{snapshotCount:0000}_{elapsedMs}ms_{snapTag}.png";
                snapRel = $"snapshots/{fileName}";
                snapFull = Path.Combine(snapshotsDir, fileName);
            }
        }

        bool writeVideo = elapsedMs - lastVideoMs >= VideoIntervalMs;
        if (writeVideo)
            lastVideoMs = elapsedMs;

        bool queued = false;
        if ((writeVideo || snapFull is not null) && !frame1080p.Empty() && frame1080p.Width == 1920 && frame1080p.Height == 1080)
        {
            var job = new MediaJob(frame1080p.Clone(), writeVideo, snapFull, elapsedMs);
            queued = queue.TryAdd(job);
            if (!queued)
                job.Frame1080p.Dispose();
        }
        if (scoreDue && queued)
            farmScoreSnapshot = snapRel;
        else if (!queued && snapRel is not null)
        {
            snapshotCount--;
            if (exceptionDue)
                exceptionSnapshotCount--;
            snapRel = null;
        }
        if (cmd.PauseAndAlert && snapRel is null && !string.IsNullOrWhiteSpace(alertFilePath))
            snapRel = alertFilePath;

        bool notableEvent = isFirstTick
            || floor != lastFloor
            || pilot.Phase != lastPhase
            || obs.ParchmentModalOpen != lastModal
            || cmd.Tap is not null
            || cmd.Click is not null
            || cmd.PauseAndAlert
            || pilot.LastLootDiagnostic is not null
            || detoursDelta > 0
            || blacklistsDelta > 0
            || earlyDelta > 0
            || snapRel is not null;

        if (notableEvent || (writeVideo && queued) || elapsedMs - lastTraceMs >= TraceIntervalMs)
        {
            lastTraceMs = elapsedMs;
            var entry = new HuntTraceEntry(
                elapsedMs,
                pilot.Phase.ToString(),
                obs.Location.ToString(),
                floor,
                pilot.CurrentWaypointIndex,
                obs.HasCoord ? obs.CoordX : null,
                obs.HasCoord ? obs.CoordY : null,
                Math.Round(obs.HpRatio, 3),
                Math.Round(obs.MpRatio, 3),
                obs.ParchmentModalOpen,
                string.IsNullOrEmpty(obs.ModalSummary) ? null : obs.ModalSummary,
                obs.LootDrops.Count,
                obs.NearbyMonsters,
                obs.TotalFloorMonsters,
                cmd.Hold?.ToString(),
                cmd.Tap?.ToString(),
                cmd.Click is ClickTarget c ? $"{c.X},{c.Y}" : null,
                cmd.AlertReason,
                cmd.StatusNote,
                snapRel, obs.VisibleMonsters, obs.IgnoredMonsterTiles is { Count: > 0 } speakers ? speakers : null,
                obs.LootDrops, cmd.PickupWithStep ? true : null, obs.DeathSkulls is { Count: > 0 } skulls ? skulls : null,
                cmd.PauseAndAlert ? (alertKind ?? (obs.OverlayKind != OverlayAlertKind.None ? obs.OverlayKind.ToString() : null)) : null,
                cmd.PauseAndAlert && !string.IsNullOrWhiteSpace(alertFilePath) ? alertFilePath : null,
                obs.ObservedFoot?.X, obs.ObservedFoot?.Y,
                obs.PreviousSpeakerTiles is { Count: > 0 } previous ? previous : null,
                pilot.LastLootDiagnostic);
            traceWriter.WriteLine(JsonSerializer.Serialize(entry, JsonOpts));
        }

        lastFloor = floor;
        lastPhase = pilot.Phase;
        lastModal = obs.ParchmentModalOpen;
    }

    public void SetEndReason(string reason)
    {
        if (!string.IsNullOrWhiteSpace(reason))
            endReason = reason;
    }

    private string? ChooseSnapshotTag(
        in HyunggaObservation obs,
        in HyunggaCommand cmd,
        int floor,
        bool isFirstTick,
        int detoursDelta,
        int blacklistsDelta,
        int earlyDelta)
    {
        if (cmd.PauseAndAlert) return "alert";
        if (isFirstTick) return "start";
        if (blacklistsDelta > 0) return "loot_fail";
        if (earlyDelta > 0) return "early_exit";
        if (detoursDelta > 0) return "stuck";
        if (floor != lastFloor && lastFloor >= 0) return "floor";
        if (obs.ParchmentModalOpen && !lastModal) return "modal";
        if (!obs.HasCoord) return "coord_miss";
        if (cmd.Tap == GameKey.Digit1) return "sustain";
        if (cmd.Tap is GameKey.Comma or GameKey.RightControl) return "loot_try";
        return null;
    }

    private void WorkerLoop()
    {
        using var resized = new Mat();
        using var videoWriter = new VideoWriter(Path.Combine(SessionDir, "video.avi"), FourCC.MJPG, VideoFps, new Size(960, 540));

        using var frameTimes = OpenFrameTimes();
        foreach (MediaJob job in queue.GetConsumingEnumerable())
        {
            try
            {
                if (job.SnapshotPath is not null)
                    Cv2.ImWrite(job.SnapshotPath, job.Frame1080p);

                if (job.WriteVideo && videoWriter.IsOpened())
                {
                    Cv2.Resize(job.Frame1080p, resized, new Size(960, 540));
                    videoWriter.Write(resized);
                    int frameIndex = writtenVideoFrames++;
                    frameTimes?.WriteLine(FormattableString.Invariant($"{frameIndex},{job.ElapsedMs}"));
                }
            }
            catch
            {
            }
            finally
            {
                job.Frame1080p.Dispose();
            }
        }

        videoWriter.Release();
    }

    private StreamWriter? OpenFrameTimes()
    {
        try
        {
            return new StreamWriter(Path.Combine(SessionDir, "video-frame-times.csv"))
            {
                AutoFlush = true
            };
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteSummary()
    {
        var anomalies = new List<string>();
        if (!string.IsNullOrWhiteSpace(lastAlertReason))
            anomalies.Add($"- 긴급정지 발생: {lastAlertReason}");
        if (coordMissCount >= 10)
            anomalies.Add($"- 좌표 미인식 다수 발생: {coordMissCount}회");
        if (totalBlacklists >= 2)
            anomalies.Add($"- 줍기 실패/블랙리스트 누적: {totalBlacklists}회");

        foreach (var kv in floorStats.OrderBy(k => k.Key))
        {
            if (kv.Value.DwellMs > 90_000)
                anomalies.Add($"- {FloorLabel(kv.Key)} 체류 과다: {kv.Value.DwellMs / 1000.0:0.0}초");
            if (kv.Value.Detours >= 4)
                anomalies.Add($"- {FloorLabel(kv.Key)} 길막 우회 다발: {kv.Value.Detours}회");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"세션 폴더: {SessionDir}");
        sb.AppendLine($"실행 시간: {TimeSpan.FromMilliseconds(lastTickMs):hh\\:mm\\:ss\\.fff} | 종료 사유: {endReason}");
        sb.AppendLine($"영상 프레임: {writtenVideoFrames}장 (4fps MJPG 960x540) | 스냅샷: {snapshotCount}장");
        sb.AppendLine($"요약 통계: 바퀴={completedLoops} | 빈방입장={emptyDungeonsEntered} | 줍기시도={pickupsAttempted} (블랙리스트={totalBlacklists}) | 공력(1+7)={sustainsTriggered} | 풍신보={dashesTriggered} | 조기이동={totalEarlyExits} | 우회={totalDetours} | 좌표미인식={coordMissCount}");
        sb.AppendLine();
        if (farmScoreSnapshot is not null && File.Exists(Path.Combine(SessionDir, farmScoreSnapshot)))
        {
            sb.AppendLine($"7분 목표: 100점 (호박×1 + 진호박×1.25) | 인벤토리 비교: 시작 캡처 → {farmScoreSnapshot}");
            sb.AppendLine();
        }
        sb.AppendLine("층별 상세:");
        foreach (var kv in floorStats.OrderBy(k => k.Key))
        {
            FloorStat fs = kv.Value;
            sb.AppendLine($"  {FloorLabel(kv.Key),-8}: 체류 {fs.DwellMs / 1000.0,5:0.0}s | 우회 {fs.Detours,2} | 블랙리스트 {fs.LootBlacklists,2} | 조기탈출 {fs.EarlyExits,2}");
        }
        sb.AppendLine();
        sb.AppendLine("[자동 감지 하자 후보]");
        if (anomalies.Count == 0)
            sb.AppendLine("- 특이 하자 없음 (정상 순환)");
        else
        {
            foreach (string a in anomalies)
                sb.AppendLine(a);
        }

        File.WriteAllText(SummaryPath, sb.ToString(), new UTF8Encoding(false));
    }

    private static string FloorLabel(int floor) => floor <= 0 ? "동부여성" : $"흉가{floor}굴";

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        queue.CompleteAdding();
        if (workerThread.IsAlive)
            workerThread.Join(4000);

        while (queue.TryTake(out MediaJob? leftover))
            leftover.Frame1080p.Dispose();
        queue.Dispose();

        try
        {
            traceWriter.Dispose();
            WriteSummary();
        }
        catch
        {
        }
    }
}
