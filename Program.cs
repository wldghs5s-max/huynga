using System.Globalization;
using System.Text;
using OpenCvSharp;

Console.OutputEncoding = Encoding.UTF8;

const string Usage =
    "사용법: HyunggaHunt.exe [--hunt | --record | --stress-test [세션경로] | --verify-core | --test-alert | --probe-img 경로]\n" +
    "옵션:\n" +
    "  --hunt                  실시간 흉가 솔로 사냥 시작 (Windows 기본값, F11: 시작/일시정지, END: 종료)\n" +
    "  --dry-run               --hunt 와 함께 사용 시 실제 키/마우스를 누르지 않고 판단 로그만 출력\n" +
    "  --telemetry             --hunt 진단용 영상·추적·스냅샷 저장 (기본 꺼짐)\n" +
    "  --mp-threshold <0.1~0.8> 마력 회복(1+7x5) 기준 비율 (기본 0.30)\n" +
    "  --pickup-key <comma|rctrl> 아이템 줍기 키 (기본 comma)\n" +
    "  --record                화면+키/클릭 동시 녹화기 실행\n" +
    "  --stress-test [경로]    녹화 영상 리플레이 + 모달 겹사방지 + 호박/팝업 + 20시드 시뮬 검증\n" +
    "  --verify-core           코어 모듈 자체 검증\n" +
    "  --test-alert            게임 입력 없이 팝업 경고음 API 및 로그만 단독 점검\n" +
    "  --audit route [세션경로] 수동 녹화의 1~10굴 이동 및 포탈 접근 확인\n" +
    "  --probe-img <경로>      이미지 1장 HUD/맵/모달/호박/팝업 진단\n" +
    "  --ref-img <경로>        --stress-test 용 참조 스크린샷 지정\n" +
    "  --window <제목> | --screen";

bool noArgs = args.Length == 0;
bool hunt = noArgs && OperatingSystem.IsWindows();
bool record = false;
bool dryRun = false;
bool enableTelemetry = false;
bool verifyCore = false;
bool testAlert = false;
bool stressTest = false;
bool screenOnly = false;
int auditIndex = -1;
double mpThreshold = 0.30;
GameKey pickupKey = GameKey.Comma;
string? windowTitle = null;
string? probeImagePath = null;
string? stressSessionPath = null;
string? refPhotoPath = null;

for (int i = 0; i < args.Length; i++)
{
    string arg = args[i];
    if (arg is "--help" or "-h")
    {
        Console.WriteLine(Usage);
        return 0;
    }
    if (arg == "--hunt")
    {
        hunt = true;
        record = false;
        continue;
    }
    if (arg == "--dry-run")
    {
        dryRun = true;
        continue;
    }
    if (arg is "--telemetry" or "--no-telemetry")
    {
        enableTelemetry = arg == "--telemetry";
        continue;
    }
    if (arg == "--mp-threshold" && i + 1 < args.Length
        && double.TryParse(args[++i], CultureInfo.InvariantCulture, out double parsedMp))
    {
        mpThreshold = Math.Clamp(parsedMp, 0.10, 0.80);
        continue;
    }
    if (arg == "--pickup-key" && i + 1 < args.Length)
    {
        string pk = args[++i].Trim().ToLowerInvariant();
        pickupKey = pk is "rctrl" or "rightcontrol" or "ctrl" ? GameKey.RightControl : GameKey.Comma;
        continue;
    }
    if (arg == "--record")
    {
        record = true;
        hunt = false;
        continue;
    }
    if (arg == "--verify-core")
    {
        verifyCore = true;
        hunt = false;
        continue;
    }
    if (arg == "--test-alert")
    {
        testAlert = true;
        hunt = false;
        continue;
    }
    if (arg == "--stress-test")
    {
        stressTest = true;
        hunt = false;
        if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            stressSessionPath = args[++i];
        continue;
    }
    if (arg == "--ref-img" && i + 1 < args.Length)
    {
        refPhotoPath = args[++i];
        continue;
    }
    if (arg == "--screen")
    {
        screenOnly = true;
        continue;
    }
    if (arg == "--window" && i + 1 < args.Length)
    {
        windowTitle = args[++i];
        continue;
    }
    if (arg == "--probe-img" && i + 1 < args.Length)
    {
        probeImagePath = args[++i];
        hunt = false;
        continue;
    }
    if (arg == "--audit")
    {
        auditIndex = i;
        break;
    }

    Console.Error.WriteLine(Usage);
    return 2;
}

static int RunAuditMode(string[] args, int idx)
{
    string phase = idx + 1 < args.Length ? args[idx + 1] : "all";
    if (phase == "farm")
        return HyunggaStressTest.RunFarmAudit() + (idx + 2 < args.Length ? FarmTravelAudit.ReplaySnapshots(args[idx + 2]) : 0);
    if (phase == "route")
        return OfflineAudit.RunDemonstrationRoute(idx + 2 < args.Length ? args[idx + 2] : null);
    return OfflineAudit.Run(phase);
}

StreamWriter? launchReport = null;
try
{
    if (RunFiles.Portable)
    {
        string mode = auditIndex >= 0 ? "--audit " + (auditIndex + 1 < args.Length ? args[auditIndex + 1] : "all")
            : verifyCore ? "--verify-core"
            : testAlert ? "--test-alert"
            : stressTest ? "--stress-test"
            : probeImagePath is not null ? "--probe-img"
            : record ? "--record"
            : dryRun ? "--hunt --dry-run"
            : "--hunt";
        launchReport = RunFiles.OpenLaunchReport(mode);
    }
    BundledFiles.Prepare();
    int result = RunSelectedMode();
    launchReport?.WriteLine($"Finished: {DateTimeOffset.Now:O}");
    launchReport?.WriteLine($"ExitCode: {result}");
    return result;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    launchReport?.WriteLine($"Failed: {DateTimeOffset.Now:O}");
    launchReport?.WriteLine(error.ToString());
    if (noArgs && !Console.IsInputRedirected)
    {
        Console.WriteLine("종료하려면 Enter 키를 누르세요...");
        Console.ReadLine();
    }
    return 1;
}
finally
{
    launchReport?.Dispose();
}

int RunSelectedMode()
{
    if (auditIndex >= 0)
        return RunAuditMode(args, auditIndex);
    if (verifyCore)
        return RunCoreVerification();
    if (testAlert)
        return RunTestAlert();

    if (stressTest)
        return HyunggaStressTest.Run(stressSessionPath, refPhotoPath);

    if (probeImagePath is not null)
        return RunProbeImage(probeImagePath);

    if (record)
    {
        return SessionRecorder.Run(new RecorderOptions
        {
            Screen = screenOnly,
            WindowTitle = windowTitle
        });
    }

    if (hunt)
    {
        return HyunggaRunner.Run(new HuntRunnerOptions
        {
            Screen = screenOnly,
            WindowTitle = windowTitle,
            DryRun = dryRun,
            MpThreshold = mpThreshold,
            PickupKey = pickupKey,
            EnableTelemetry = enableTelemetry
        });
    }

    Console.WriteLine(Usage);
    return 0;
}

static int RunTestAlert()
{
    using var log = new LiveLogger(RunFiles.LogPath);
    log.Write(AlertSound.EnableLoudOutput());
    log.Write("[경고음 재생 요청] --test-alert 수동 경고음 점검 (게임 입력 없음)");
    AlertPlayResult res = AlertSound.PlayDetailed();
    log.Write($"[Windows 재생 API 결과] {res.Summary}");
    log.Write("[안내] Windows 재생 API 성공 여부와 실제 스피커/헤드셋에서 소리가 들렸는지는 별개이므로 물리 음량·출력 장치를 함께 확인하세요.");
    return res.Success ? 0 : 1;
}

static int RunProbeImage(string path)
{
    string full = Path.GetFullPath(path);
    if (!File.Exists(full))
        throw new FileNotFoundException($"이미지를 찾을 수 없습니다: {full}");

    using Mat raw = Cv2.ImDecode(File.ReadAllBytes(full), ImreadModes.Color);
    if (raw.Empty())
        throw new InvalidDataException($"이미지를 열 수 없습니다: {full}");

    using var buf = new Mat();
    Mat norm = WindowLocator.Normalize1080p(raw, buf);
    using var hud = new HudCore();
    using var hyunggaHud = new HyunggaHud();
    using var vision = new HyunggaVision();

    bool hasCoord = hud.TryReadCoordinate(norm, out int x, out int y);
    hud.ReadVitalRatios(norm, out double hp, out double mp);
    bool modal = hud.HasCenterParchmentDialog(norm);
    MapLocation loc = hyunggaHud.ReadMapLocation(norm);
    OverlayAlertKind overlayKind = vision.ClassifyLargeOverlay(norm, loc.Kind, modal);
    bool overlay = overlayKind != OverlayAlertKind.None;
    string modalSum = "";
    ClickTarget? emptyRow = modal && loc.Kind == MapKind.Town
        ? hyunggaHud.TryFindEmptyDungeonRow(norm, out modalSum)
        : null;
    string modalInfo = modal && loc.Kind == MapKind.Town
        ? $"Modal=True(Pick={emptyRow}, {modalSum})"
        : $"Modal={modal}";
    int probeFloor = loc.Kind == MapKind.DungeonFloor && loc.Floor > 0 ? loc.Floor : 1;
    List<DetectedLoot> drops = !modal && hasCoord && loc.Kind == MapKind.DungeonFloor
        ? vision.DetectLootDrops(norm, x, y, probeFloor)
        : [];
    DetectedPinkBalloon? pinkBalloon = !modal && hasCoord && loc.Kind == MapKind.DungeonFloor
        ? vision.DetectPinkBalloon(norm, x, y, probeFloor)
        : null;
    using var monsterDetector = new VisibleMonsterDetector();
    var here = new TilePos(x, y);
    var spec = HyunggaMaps.GetFloor(probeFloor);
    bool canScan = !modal && hasCoord && loc.Kind == MapKind.DungeonFloor;
    Point origin = canScan ? vision.ResolvePlayerProjectionOrigin(norm, probeFloor, x, y) : default;
    var visible = canScan ? monsterDetector.Detect(norm, origin, here, spec) : [];
    var deadSkulls = canScan ? monsterDetector.DetectDeathSkulls(norm, origin, here, spec) : [];
    int inSight = visible.Count(m => spec.HasClearSight(here, m));

    Console.WriteLine(
        $"{Path.GetFileName(full)} ({raw.Width}x{raw.Height}) -> Map={loc}, Coord={(hasCoord ? $"{x},{y}" : $"FAIL({hud.LastDiagnostic})")}, " +
        $"HP={hp:P1}, MP={mp:P1}, {modalInfo}, Drops={drops.Count}({string.Join(",", drops.Select(d => $"{d.Kind}@{d.Tile}"))}), " +
        $"PinkBalloon={(pinkBalloon is DetectedPinkBalloon pb ? $"{pb.Tile}(d={pb.DistanceTiles},a={pb.Area})" : "None")}, " +
        $"ScreenMobs={visible.Count}, ClearSight={inSight}, Tiles={string.Join(" ", visible.Select(m => $"({m.X},{m.Y})"))}, DeadSkulls={deadSkulls.Count}({string.Join(" ", deadSkulls.Select(s => $"({s.X},{s.Y})"))}), UnknownOverlay={overlay}, OverlayKind={overlayKind}");
    return 0;
}

static int RunCoreVerification()
{
    Console.WriteLine("코어 모듈 + 동시 기록기 자체 검증 시작...");
    var failures = new List<string>();

    var state = new HotkeyState();
    if (state.Update(true, false) != HotkeyEvent.Started || !state.Running)
        failures.Add("HotkeyState F11 시작 전환 실패");
    if (state.Update(true, false) != HotkeyEvent.None)
        failures.Add("HotkeyState F11 길게 누름 에지 오작동");
    if (state.Update(false, false) != HotkeyEvent.None)
        failures.Add("HotkeyState 키 뗌 오작동");
    if (state.Update(true, false) != HotkeyEvent.Paused || state.Running)
        failures.Add("HotkeyState F11 일시정지 전환 실패");

    int polls = 0;
    using (var watcher = new HotkeyWatcher(vk =>
    {
        if (vk == 0x7A && Interlocked.Increment(ref polls) == 5)
            return 0x0001;
        return 0;
    }))
    using (var cts = new CancellationTokenSource())
    {
        var hk2 = new HotkeyState();
        watcher.SleepInterruptible(1000, cts.Token);
        if (watcher.Poll(hk2) != HotkeyEvent.Started)
            failures.Add("HotkeyWatcher 백그라운드 탭 래치 감지 실패");
    }

    using (var ctrl = new InputController(dryRun: true))
    {
        ctrl.ApplyMove(GameKey.Right);
        if (ctrl.ActiveHold != GameKey.Right)
            failures.Add("InputController Hold 상태 반영 실패");
        ctrl.ReleaseAll();
        if (ctrl.ActiveHold is not null)
            failures.Add("InputController ReleaseAll 해제 실패");
    }

    // Right-aligned HP (100%) and MP (~25% clinging to right edge!)
    using (var synth = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(60, 50, 40)))
    using (var hud = new HudCore())
    {
        Cv2.Rectangle(synth, new Rect(1663, 913, 203, 15), new Scalar(20, 20, 210), -1);
        Cv2.Rectangle(synth, new Rect(1663, 944, 203, 12), new Scalar(5, 5, 5), -1);
        Cv2.Rectangle(synth, new Rect(1663 + 203 - 51, 944, 51, 12), new Scalar(220, 130, 30), -1);
        hud.ReadVitalRatios(synth, out double hp, out double mp);
        if (hp < 0.90 || mp < 0.20 || mp > 0.32)
            failures.Add($"HudCore 우측정렬 HP/MP 게이지 비율 오차: hp={hp:P1}, mp={mp:P1}");
        if (hud.HasCenterParchmentDialog(synth))
            failures.Add("HudCore 배경 화면 모달 오탐");

        string tempSession = Path.Combine(Path.GetTempPath(), "hyungga-rec-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var ep = new SessionEpisodeWriter(tempSession))
            {
                ep.RecordFrame(synth, 0, 7, 10, hp, mp, false,
                [
                    new InputActionEvent(10, "key_down", "RightControl", null, null),
                    new InputActionEvent(60, "key_up", "RightControl", null, null)
                ]);
                ep.RecordFrame(synth, 1500, 70, 122, hp, mp, true,
                [
                    new InputActionEvent(1520, "mouse_left", "MouseLeft", 800, 500)
                ]);
                ep.RecordRemainingInputs(
                [
                    new InputActionEvent(1570, "key_down", "Up", null, null),
                    new InputActionEvent(1620, "key_up", "Up", null, null)
                ]);
            }

            if (!File.Exists(Path.Combine(tempSession, "video.avi"))
                || new FileInfo(Path.Combine(tempSession, "video.avi")).Length == 0)
                failures.Add("SessionEpisodeWriter video.avi 생성 실패");
            string[] lines = File.ReadAllLines(Path.Combine(tempSession, "actions.jsonl"));
            if (lines.Length < 3 || !lines[0].Contains("\"RightControl\""))
                failures.Add("SessionEpisodeWriter actions.jsonl 키 기록 실패");
            var timeline = File.ReadAllLines(Path.Combine(tempSession, "frames.jsonl"));
            if (timeline.Length != 2 || !timeline[0].Contains("\"frame\":0,\"ms\":0")
                || !timeline[1].Contains("\"frame\":1,\"ms\":1500") || !lines[2].Contains("\"frame\":1"))
                failures.Add("영상 프레임과 키로그 연결 실패");
            if (lines.Length != 5 || !lines[^1].Contains("\"ms\":1620,\"type\":\"key_up\",\"key\":\"Up\"")
                || !lines[^1].Contains("\"frame\":1"))
                failures.Add("종료 직전 프레임 사이 키 입력 저장 실패");
            string[] snaps = Directory.GetFiles(Path.Combine(tempSession, "snapshots"), "*.png");
            if (snaps.Length < 2)
                failures.Add($"SessionEpisodeWriter 스냅샷 생성 부족: {snaps.Length}");
            if (!File.Exists(Path.Combine(tempSession, "summary.txt")))
                failures.Add("SessionEpisodeWriter summary.txt 생성 실패");
        }
        finally
        {
            if (Directory.Exists(tempSession))
                Directory.Delete(tempSession, recursive: true);
        }
    }

    if (HangulKeyboard.ToDubeolsik("사다마사주람") != "tkekaktkwnfka"
        || HangulKeyboard.ToDubeolsik("파성령연지청") != "vktjdfudduswlcjd")
        failures.Add("두벌식 변환이 만리장성 검증 문자열과 다릅니다.");
    foreach (string template in new[] { "character-prompt.png", "fail-count-suffix.png", "squirrel-prompt.png" })
    {
        if (!File.Exists(Path.Combine(BundledFiles.TemplateDirectory, template)))
            failures.Add("허풍선 템플릿이 없습니다: " + template);
    }
    try
    {
        using var reader = new CharacterPuzzleReader("verify");
        using var blank = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(0));
        if (reader.PanelVisible(blank) || reader.IsOpen)
            failures.Add("빈 화면을 문자 허풍선으로 봅니다.");
        reader.Observe(blank, TimeSpan.Zero);
        if (reader.IsOpen)
            failures.Add("빈 화면 관찰 뒤 문자 판이 열렸습니다.");
    }
    catch (Exception error)
    {
        failures.Add("문자 판독기를 준비하지 못했습니다: " + error.Message);
    }
    try
    {
        using var squirrels = new SquirrelTracker();
        using var blank = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(0));
        if (squirrels.ShowsPrompt(blank))
            failures.Add("빈 화면을 다람쥐 판으로 봅니다.");
        squirrels.Observe(blank, TimeSpan.Zero);
        if (squirrels.IsOpen || squirrels.TryGetClick(out _, out _, out _))
            failures.Add("빈 화면에서 다람쥐 클릭이 나왔습니다.");
    }
    catch (Exception error)
    {
        failures.Add("다람쥐 판독기를 준비하지 못했습니다: " + error.Message);
    }
    PuzzleField.Check(failures);

    if (failures.Count > 0)
    {
        foreach (string f in failures)
            Console.WriteLine("실패 " + f);
        return 4;
    }

    Console.WriteLine("통과 | HotkeyWatcher | InputController | HudCore(우측정렬) | SessionRecorder | 허풍선 템플릿·두벌식·빈 화면");
    return 0;
}
