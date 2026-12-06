using System.Diagnostics;
using OpenCvSharp;

sealed record HuntRunnerOptions
{
    public bool Screen { get; init; }
    public string? WindowTitle { get; init; }
    public bool DryRun { get; init; }
    public double MpThreshold { get; init; } = 0.30;
    public GameKey PickupKey { get; init; } = GameKey.Comma;
    public bool EnableTelemetry { get; init; }
}

static class HyunggaRunner
{
    internal static string HandlePopupAlert(
        Mat? alertFrame,
        long huntMs,
        int cx,
        int cy,
        MapLocation mapLoc,
        string reason,
        Action releaseKeys,
        Action pauseHotkey,
        Action<string> writeLog,
        Action<Action<AlertPlayResult>> playAlertAsync,
        string clipsDir,
        Action<string>? triggerClipSave = null,
        Action<string>? closeTelemetry = null,
        OverlayAlertKind alertKind = OverlayAlertKind.UnknownOverlay,
        Action<string, string>? onAlertCaptured = null)
    {
        string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        releaseKeys();
        pauseHotkey();
        string eventName = alertKind == OverlayAlertKind.None ? "진행 중단" : "팝업 감지";
        writeLog($"[{eventName}] 유형={alertKind} | 사유={reason} | 시각={ts} (세션 {huntMs}ms) | 좌표=({cx},{cy}) | 맵={mapLoc}");
        writeLog("[키 해제 및 정지] 모든 키 즉시 해제 및 자동사냥 일시정지 (사용자 F11 재개 대기)");
        if (HyunggaVision.IsMenuBlockOnly(alertKind))
        {
            writeLog($"[메뉴 조작 차단] 유형={alertKind} | 경보음 생략(조작 차단 정지)");
        }
        else
        {
            int attempt = 0;
            writeLog("[경고음 재생 요청] F11 재개 또는 END 종료까지 반복");
            playAlertAsync(res => writeLog($"[Windows 재생 API 결과] 회차={++attempt} | {res.Summary}"));
        }

        string snapPath = "";
        if (alertFrame is not null && !alertFrame.Empty())
        {
            try
            {
                Directory.CreateDirectory(clipsDir);
                snapPath = Path.Combine(clipsDir, $"alert_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                Cv2.ImEncode(".png", alertFrame, out byte[] pngBytes);
                File.WriteAllBytes(snapPath, pngBytes);
                writeLog($"[팝업 장면 저장] {snapPath} ({ts})");
            }
            catch (Exception ex)
            {
                writeLog($"[팝업 장면 저장 실패] {ex.Message}");
            }
        }

        try
        {
            if (onAlertCaptured is not null)
                onAlertCaptured.Invoke(reason, snapPath);
            else
                triggerClipSave?.Invoke(reason);
        }
        catch (Exception ex) { writeLog($"[팝업 클립 저장 실패] {ex.Message}"); }
        try { closeTelemetry?.Invoke($"긴급정지: {reason}"); }
        catch (Exception ex) { writeLog($"[세션 기록 종료 실패] {ex.Message}"); }
        return snapPath;
    }

    public static int Run(HuntRunnerOptions options)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("실시간 흉가 사냥(--hunt)은 Windows에서만 지원됩니다.");
            return 1;
        }

        WindowLocator.TryEnablePerMonitorDpiAwareness();

        string recordingsRoot = RunFiles.Recordings;
        using var log = new LiveLogger(RunFiles.LogPath);
        using var alarm = new RepeatingAlert(AlertSound.PlayDetailed, TimeSpan.FromSeconds(3));
        using var hud = new HudCore();
        using var hyunggaHud = new HyunggaHud();
        using var vision = new HyunggaVision();
        using var monsters = new VisibleMonsterDetector();
        using var clipRecorder = options.EnableTelemetry ? new ModalClipRecorder(RunFiles.Clips) : null;
        var pilot = new HyunggaPilot(new HyunggaPilotOptions
        {
            MpThreshold = options.MpThreshold,
            PickupKey = options.PickupKey,
            EngageMonsterClusters = true,
            UseRecordedSweep = true
        });

        var hotkey = new HotkeyState();
        using var hotkeyWatcher = new HotkeyWatcher(WindowLocator.GetAsyncKeyState);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        log.Write(AlertSound.EnableLoudOutput());
        log.Write("==================================================");
        log.Write($"  흉가 솔로 파밍 자동화 {(options.DryRun ? "[DRY-RUN 관찰 전용]" : "[실행 모드]")}");
        log.Write($"  설정: 마력<{options.MpThreshold:P0} 시 1+7x5 | 줍기키:{options.PickupKey} | 겹사방지:(비었음) 전용");
        log.Write("  하단 문자형 허풍선은 직접 입력하고, 그림형 허풍선은 도토리 다람쥐를 눌러 풉니다.");
        log.Write("  F11 : 사냥 시작 / 일시정지");
        log.Write("  END : 즉시 종료 (모든 키 즉시 해제)");
        log.Write($"  기록 저장 위치 {RunFiles.Root}");
        log.Write("==================================================");
        log.Write("[대기 중] 게임 창을 띄운 뒤 F11 키를 눌러 시작하세요.");

        using var raw = new Mat();
        using var frame = new Mat();
        using var textPuzzle = new TextPuzzleResponder();
        using var picturePuzzle = new PicturePuzzleResponder();
        var clock = Stopwatch.StartNew();

        nint targetWindow = 0;
        WindowCapturer? capturer = null;
        InputController? input = null;
        HuntTelemetryRecorder? telemetry = null;
        Stopwatch? huntClock = null;
        bool firstTelemetryTick = true;
        long lastHeartbeatMs = -5000;
        long lastCaptureFailMs = -5000;
        string lastNote = "";

        void CloseTelemetry(string reason)
        {
            if (telemetry is null)
                return;
            var closing = telemetry;
            telemetry = null;
            string sumPath = closing.SummaryPath;
            closing.SetEndReason(reason);
            closing.Dispose();
            log.Write($"[자가진단 저장] {sumPath}");
        }

        try
        {
            while (!cts.IsCancellationRequested)
            {
                HotkeyEvent ev = hotkeyWatcher.Poll(hotkey);
                if (ev == HotkeyEvent.Exit)
                {
                    input?.StopCombatRepeat();
                    input?.ReleaseAll();
                    alarm.Stop();
                    CloseTelemetry("END 키 종료");
                    log.Write("[종료] END 키가 눌려 안전하게 종료합니다.");
                    break;
                }

                if (ev == HotkeyEvent.Started)
                {
                    alarm.Stop();
                    if (!options.Screen)
                    {
                        targetWindow = WindowLocator.FindTargetWindow(options.WindowTitle);
                        if (targetWindow == 0)
                        {
                            string hint = string.IsNullOrWhiteSpace(options.WindowTitle)
                                ? string.Join(", ", WindowLocator.DefaultKeywords)
                                : options.WindowTitle;
                            log.Write($"[대기 중] 대상 게임 창을 찾지 못했습니다. ({hint})");
                            hotkey.ForcePause();
                            Thread.Sleep(50);
                            continue;
                        }
                    }

                    CloseTelemetry("새 세션 재시작");
                    input?.Dispose();
                    capturer?.Dispose();
                    capturer = new WindowCapturer(targetWindow);
                    input = new InputController(targetWindow, dryRun: options.DryRun);
                    pilot.Reset();
                    monsters.ResetTracking();
                    vision.ResetOverlayStreak();
                    huntClock = Stopwatch.StartNew();
                    firstTelemetryTick = true;
                    lastHeartbeatMs = -5000;
                    lastCaptureFailMs = -5000;

                    if (options.EnableTelemetry)
                    {
                        HuntTelemetryRecorder.PruneOldHuntSessions(recordingsRoot);
                        string huntDir = Path.Combine(recordingsRoot, "hunt_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                        telemetry = new HuntTelemetryRecorder(huntDir);
                        log.Write($"[자동 누적 기록] {huntDir}");
                    }

                    string titleText = targetWindow == 0 ? "주 모니터 전체 화면" : WindowLocator.GetWindowTitle(targetWindow);
                    log.Write($"[사냥 시작] 대상: {titleText} | {WindowLocator.DescribeClientRect(targetWindow)}");
                }
                else if (ev == HotkeyEvent.Paused)
                {
                    input?.StopCombatRepeat();
                    input?.ReleaseAll();
                    CloseTelemetry("F11 일시정지");
                    log.Write($"[일시정지] F11 입력으로 멈췄습니다. (바퀴:{pilot.CompletedLoops}, 줍기:{pilot.PickupsAttempted}, 공력:{pilot.SustainsTriggered})");
                }

                if (!hotkey.Running || capturer is null || input is null)
                {
                    hotkeyWatcher.SleepInterruptible(50, cts.Token);
                    continue;
                }

                if (targetWindow != 0 && !WindowLocator.IsWindow(targetWindow))
                {
                    input?.StopCombatRepeat();
                    input.ReleaseAll();
                    hotkey.ForcePause();
                    CloseTelemetry("게임 창 닫힘");
                    log.Write("[일시정지] 게임 창이 닫혔습니다.");
                    continue;
                }

                long nowMs = clock.ElapsedMilliseconds;
                if (!capturer.TryCapture(raw) || raw.Empty())
                {
                    input?.StopCombatRepeat();
                    input.ReleaseAll();
                    if (nowMs - lastCaptureFailMs >= 1000)
                    {
                        lastCaptureFailMs = nowMs;
                        log.Write($"[캡처 실패] {WindowLocator.DescribeClientRect(targetWindow)}");
                    }
                    hotkeyWatcher.SleepInterruptible(80, cts.Token);
                    continue;
                }

                Mat norm = WindowLocator.Normalize1080p(raw, frame);
                clipRecorder?.PushFrame(norm, nowMs);

                bool hasCoord = hud.TryReadCoordinate(norm, out int cx, out int cy);
                hud.ReadVitalRatios(norm, out double hp, out double mp);
                bool parchmentModal = hud.HasCenterParchmentDialog(norm);
                MapLocation mapLoc = hyunggaHud.ReadMapLocation(norm);
                bool dungeonTilesLoading = mapLoc.Kind == MapKind.DungeonFloor
                    && HyunggaVision.HasUnrenderedDungeonTiles(norm, changingDungeonFloor: mapLoc.Floor != pilot.CurrentFloor);
                OverlayAlertKind overlayKind = vision.ClassifyLargeOverlay(norm, mapLoc.Kind, parchmentModal, dungeonTilesLoading,
                    hasCoord && pilot.WaitingForTownRender(nowMs, cx, cy));
                if (overlayKind == OverlayAlertKind.BottomTextAntiMacro)
                {
                    input.StopCombatRepeat();
                    input.ReleaseAll();
                    TextPuzzleOutcome puzzle;
                    try
                    {
                    puzzle = textPuzzle.Tick(
                        norm,
                        TimeSpan.FromMilliseconds(nowMs),
                        input,
                        () =>
                        {
                            if (!capturer.TryCapture(raw) || raw.Empty())
                                return null;
                            return WindowLocator.Normalize1080p(raw, frame);
                        },
                        log.Write);
                    }
                    catch (Exception error)
                    {
                        log.Write($"[허풍선] 처리 중 오류가 나서 이번 프레임은 건너뜁니다. {error.Message}");
                        hotkeyWatcher.SleepInterruptible(40, cts.Token);
                        continue;
                    }
                    if (puzzle == TextPuzzleOutcome.NeedUser)
                    {
                        HandlePopupAlert(
                            norm,
                            huntClock?.ElapsedMilliseconds ?? nowMs,
                            cx,
                            cy,
                            mapLoc,
                            "하단 문자형 허풍선 자동 입력이 받아지지 않음",
                            input.ReleaseAll,
                            hotkey.ForcePause,
                            log.Write,
                            alarm.Start,
                            RunFiles.Clips,
                            closeTelemetry: CloseTelemetry,
                            alertKind: overlayKind);
                    }
                    hotkeyWatcher.SleepInterruptible(40, cts.Token);
                    continue;
                }
                if (overlayKind == OverlayAlertKind.PictureAntiMacro)
                {
                    input.StopCombatRepeat();
                    input.ReleaseAll();
                    TextPuzzleOutcome picture;
                    try
                    {
                    picture = picturePuzzle.Tick(
                        norm,
                        TimeSpan.FromMilliseconds(nowMs),
                        parchmentModal,
                        input,
                        log.Write);
                    }
                    catch (Exception error)
                    {
                        log.Write($"[다람쥐] 처리 중 오류가 나서 이번 프레임은 건너뜁니다. {error.Message}");
                        hotkeyWatcher.SleepInterruptible(40, cts.Token);
                        continue;
                    }
                    if (picture == TextPuzzleOutcome.NeedUser)
                    {
                        HandlePopupAlert(
                            norm,
                            huntClock?.ElapsedMilliseconds ?? nowMs,
                            cx,
                            cy,
                            mapLoc,
                            "그림형 허풍선 판을 확인하지 못함",
                            input.ReleaseAll,
                            hotkey.ForcePause,
                            log.Write,
                            alarm.Start,
                            RunFiles.Clips,
                            closeTelemetry: CloseTelemetry,
                            alertKind: overlayKind);
                    }
                    hotkeyWatcher.SleepInterruptible(picturePuzzle.WantsFastFrames ? 0 : 40, cts.Token);
                    continue;
                }
                bool unknownOverlay = overlayKind != OverlayAlertKind.None;

                ClickTarget? emptyClick = null;
                string modalSummary = "";
                if (parchmentModal && mapLoc.Kind == MapKind.Town)
                    emptyClick = hyunggaHud.TryFindEmptyDungeonRow(norm, out modalSummary);

                int scanFloor = mapLoc.Kind == MapKind.DungeonFloor && mapLoc.Floor > 0
                    ? mapLoc.Floor
                    : Math.Max(1, pilot.CurrentFloor);
                bool canScanPlayfield = !unknownOverlay && !dungeonTilesLoading && !parchmentModal && hasCoord && mapLoc.Kind == MapKind.DungeonFloor;
                var here = new TilePos(cx, cy);
                FloorSpec spec = HyunggaMaps.GetFloor(scanFloor);
                Point? observedFoot = null;
                (List<DetectedLoot> loot, DetectedPinkBalloon? pinkBalloon, Point projectionOrigin) = canScanPlayfield
                    ? vision.ScanPlayfield(norm, spec, cx, cy, out observedFoot)
                    : ([], null, default);
                List<TilePos> visible = canScanPlayfield
                    ? monsters.Detect(norm, projectionOrigin, here, spec, nowMs)
                    : [];
                List<TilePos> deathSkulls = canScanPlayfield
                    ? monsters.DetectDeathSkulls(norm, projectionOrigin, here, spec)
                    : [];
                int nearby = visible.Count(m => here.ManhattanTo(m) <= 5 && spec.HasClearSight(here, m));
                int adjacent = visible.Count(m => here.ManhattanTo(m) == 1 && spec.HasClearSight(here, m));

                var obs = new HyunggaObservation(
                    nowMs,
                    hasCoord,
                    cx,
                    cy,
                    hp,
                    mp,
                    mapLoc,
                    parchmentModal,
                    emptyClick,
                    modalSummary,
                    loot,
                    nearby,
                    unknownOverlay,
                    -1,
                    null,
                    0,
                    adjacent,
                    pinkBalloon,
                    visible,
                    deathSkulls,
                    canScanPlayfield ? monsters.SpeakingGhostTiles : null,
                    dungeonTilesLoading,
                    overlayKind)
                {
                    PreviousSpeakerTiles = canScanPlayfield ? monsters.PreviousSpeakerTiles : null,
                    ObservedFoot = observedFoot
                };

                HyunggaCommand cmd = pilot.Step(obs);
                if (mapLoc.Kind == MapKind.Town && pilot.CurrentFloor == 0)
                    monsters.ResetTracking();
                long huntMs = huntClock?.ElapsedMilliseconds ?? nowMs;
                if (cmd.PauseAndAlert)
                {
                    input.StopCombatRepeat();
                    HandlePopupAlert(
                        norm,
                        huntMs,
                        cx,
                        cy,
                        mapLoc,
                        cmd.AlertReason ?? "알 수 없는 팝업",
                        input.ReleaseAll,
                        hotkey.ForcePause,
                        log.Write,
                        alarm.Start,
                        RunFiles.Clips,
                        triggerClipSave: null,
                        closeTelemetry: CloseTelemetry,
                        alertKind: overlayKind,
                        onAlertCaptured: (r, snap) =>
                        {
                            telemetry?.RecordTick(norm, huntMs, obs, cmd, pilot, firstTelemetryTick, snap, overlayKind.ToString());
                            clipRecorder?.TriggerSave(r);
                            clipRecorder?.FlushPending();
                        });
                    continue;
                }

                if (hotkeyWatcher.HasPending || cts.Token.IsCancellationRequested)
                {
                    input?.StopCombatRepeat();
                    input.ReleaseAll();
                    continue;
                }
                if (canScanPlayfield && cmd.Click is null)
                    input.StartCombatRepeat(() => hotkeyWatcher.HasPending || cts.IsCancellationRequested);
                else
                    input.StopCombatRepeat();

                bool applied = input.ApplyMove(cmd.Hold, cmd.Tap, cmd.Click, cmd.TapDurationMs,
                    accompanyingTap: cmd.PickupWithStep ? options.PickupKey : null,
                    interrupted: () => hotkeyWatcher.HasPending || cts.IsCancellationRequested);
                if (cmd.PickupWithStep)
                {
                    long sentMs = huntClock?.ElapsedMilliseconds ?? huntMs;
                    pilot.RecordPickupStepSendResult(sentMs, applied);
                    if (!applied)
                        log.Write($"[이동과 동시 줍기 미송신] 세션 {sentMs}ms | {mapLoc} ({cx},{cy})");
                }
                if (applied && (cmd.PickupWithStep || cmd.Tap == options.PickupKey))
                {
                    string action = cmd.PickupWithStep ? "이동과 동시 줍기" : "발밑 줍기";
                    log.Write($"[{action}] 세션 {huntClock?.ElapsedMilliseconds ?? clock.ElapsedMilliseconds}ms | {mapLoc} ({cx},{cy})");
                }
                telemetry?.RecordTick(norm, huntMs, obs, cmd, pilot, firstTelemetryTick);
                firstTelemetryTick = false;

                if (cmd.StatusNote != lastNote && (cmd.Tap is not null || cmd.Click is not null || nowMs - lastHeartbeatMs >= 1500))
                {
                    lastNote = cmd.StatusNote;
                    log.Write($"[{pilot.Phase}] {cmd.StatusNote}");
                }

                if (nowMs - lastHeartbeatMs >= 5000)
                {
                    lastHeartbeatMs = nowMs;
                    string cText = hasCoord ? $"{cx},{cy}" : "미인식";
                    log.Write($"[상태] {mapLoc} ({cText}) | HP:{hp:P0} MP:{mp:P0} | 드랍:{loot.Count} | 바퀴:{pilot.CompletedLoops}");
                }

                // Capture cadence includes vision, telemetry and key dispatch; pay only the remaining time.
                int remainingMs = cmd.PickupWithStep || cmd.Tap == options.PickupKey ? 0
                    : (int)Math.Clamp(160 - (clock.ElapsedMilliseconds - nowMs), 0, 80);
                hotkeyWatcher.SleepInterruptible(remainingMs, cts.Token);
            }
        }
        finally
        {
            CloseTelemetry("프로세스 종료");
            input?.Dispose();
            capturer?.Dispose();
        }

        return 0;
    }
}
