using System.Diagnostics;
using OpenCvSharp;

sealed record HuntRunnerOptions
{
    public bool Screen { get; init; }
    public string? WindowTitle { get; init; }
    public bool DryRun { get; init; }
    public double MpThreshold { get; init; } = 0.30;
    public GameKey PickupKey { get; init; } = GameKey.Comma;
    public bool EnableTelemetry { get; init; } = true;
}

static class HyunggaRunner
{
    public static int Run(HuntRunnerOptions options)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("실시간 흉가 사냥(--hunt)은 Windows에서만 지원됩니다.");
            return 1;
        }

        WindowLocator.TryEnablePerMonitorDpiAwareness();

        string logPath = Path.Combine(AppContext.BaseDirectory, "HyunggaHunt.log");
        string clipsDir = Path.Combine(AppContext.BaseDirectory, "clips");
        string recordingsRoot = Path.Combine(AppContext.BaseDirectory, "recordings");
        using var log = new LiveLogger(logPath);
        using var hud = new HudCore();
        using var hyunggaHud = new HyunggaHud();
        using var vision = new HyunggaVision();
        using var monsters = new VisibleMonsterDetector();
        using var clipRecorder = new ModalClipRecorder(clipsDir);
        var pilot = new HyunggaPilot(new HyunggaPilotOptions
        {
            MpThreshold = options.MpThreshold,
            PickupKey = options.PickupKey,
            EngageMonsterClusters = true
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
        log.Write("  F11 : 사냥 시작 / 일시정지");
        log.Write("  END : 즉시 종료 (모든 키 즉시 해제)");
        log.Write("==================================================");
        log.Write("[대기 중] 게임 창을 띄운 뒤 F11 키를 눌러 시작하세요.");

        using var raw = new Mat();
        using var frame = new Mat();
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
            string sumPath = telemetry.SummaryPath;
            telemetry.SetEndReason(reason);
            telemetry.Dispose();
            telemetry = null;
            log.Write($"[자가진단 저장] {sumPath}");
        }

        try
        {
            while (!cts.IsCancellationRequested)
            {
                HotkeyEvent ev = hotkeyWatcher.Poll(hotkey);
                if (ev == HotkeyEvent.Exit)
                {
                    input?.ReleaseAll();
                    CloseTelemetry("END 키 종료");
                    log.Write("[종료] END 키가 눌려 안전하게 종료합니다.");
                    break;
                }

                if (ev == HotkeyEvent.Started)
                {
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
                    input.ReleaseAll();
                    hotkey.ForcePause();
                    CloseTelemetry("게임 창 닫힘");
                    log.Write("[일시정지] 게임 창이 닫혔습니다.");
                    continue;
                }

                long nowMs = clock.ElapsedMilliseconds;
                if (!capturer.TryCapture(raw) || raw.Empty())
                {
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
                clipRecorder.PushFrame(norm, nowMs);

                bool hasCoord = hud.TryReadCoordinate(norm, out int cx, out int cy);
                hud.ReadVitalRatios(norm, out double hp, out double mp);
                bool parchmentModal = hud.HasCenterParchmentDialog(norm);
                MapLocation mapLoc = hyunggaHud.ReadMapLocation(norm);
                bool unknownOverlay = vision.HasUnknownLargeOverlay(norm, mapLoc.Kind, parchmentModal);

                ClickTarget? emptyClick = null;
                string modalSummary = "";
                if (parchmentModal && mapLoc.Kind == MapKind.Town)
                    emptyClick = hyunggaHud.TryFindEmptyDungeonRow(norm, out modalSummary);

                int scanFloor = mapLoc.Kind == MapKind.DungeonFloor && mapLoc.Floor > 0
                    ? mapLoc.Floor
                    : Math.Max(1, pilot.CurrentFloor);
                IReadOnlyList<DetectedLoot> loot = !parchmentModal && hasCoord && mapLoc.Kind == MapKind.DungeonFloor
                    ? vision.DetectLootDrops(norm, cx, cy, scanFloor)
                    : [];
                DetectedPinkBalloon? pinkBalloon = !parchmentModal && hasCoord && mapLoc.Kind == MapKind.DungeonFloor
                    ? vision.DetectPinkBalloon(norm, cx, cy, scanFloor)
                    : null;

                var here = new TilePos(cx, cy);
                FloorSpec spec = HyunggaMaps.GetFloor(scanFloor);
                List<TilePos> visible = !parchmentModal && hasCoord && mapLoc.Kind == MapKind.DungeonFloor
                    ? monsters.Detect(norm, vision.TryLocatePlayerFoot(norm,
                        HyunggaVision.ComputeExactPlayerFoot(scanFloor, cx, cy)), here, spec)
                    : [];
                int nearby = visible.Count(m => here.ManhattanTo(m) <= 5 && spec.HasClearSight(here, m));
                int adjacent = visible.Count(m => here.ManhattanTo(m) <= 2 && spec.HasClearSight(here, m));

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
                    visible);

                HyunggaCommand cmd = pilot.Step(obs);
                long huntMs = huntClock?.ElapsedMilliseconds ?? nowMs;
                telemetry?.RecordTick(norm, huntMs, obs, cmd, pilot, firstTelemetryTick);
                firstTelemetryTick = false;

                if (cmd.PauseAndAlert)
                {
                    input.ReleaseAll();
                    hotkey.ForcePause();
                    AlertSound.Play();
                    clipRecorder.TriggerSave(cmd.AlertReason ?? "unknown");
                    CloseTelemetry($"긴급정지: {cmd.AlertReason}");
                    log.Write($"[긴급정지+알람] {cmd.AlertReason} | 좌표:({cx},{cy}) 맵:{mapLoc}");
                    continue;
                }

                input.ApplyMove(cmd.Hold, cmd.Tap, cmd.Click);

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

                hotkeyWatcher.SleepInterruptible(80, cts.Token);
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
