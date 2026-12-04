using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;

sealed class RecorderOptions
{
    public bool Screen { get; init; }
    public string? WindowTitle { get; init; }
}

sealed record InputActionEvent(
    long Ms,
    string Type,
    string? Key,
    int? Mx,
    int? My);

sealed record ActionLogEntry(
    [property: JsonPropertyName("ms")] long Ms,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("key")] string? Key,
    [property: JsonPropertyName("mx")] int? Mx,
    [property: JsonPropertyName("my")] int? My,
    [property: JsonPropertyName("x")] int? X,
    [property: JsonPropertyName("y")] int? Y,
    [property: JsonPropertyName("hp")] double? Hp,
    [property: JsonPropertyName("mp")] double? Mp,
    [property: JsonPropertyName("modal")] bool Modal,
    [property: JsonPropertyName("snapshot")] string? Snapshot,
    [property: JsonPropertyName("frame")] int Frame);

sealed class SessionEpisodeWriter : IDisposable
{
    private const double TargetFps = 6.0;
    private const int MaxSnapshots = 160;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string snapshotsDir;
    private readonly StreamWriter actionWriter;
    private readonly StreamWriter frameWriter;
    private readonly VideoWriter videoWriter;
    private readonly Dictionary<string, long> lastSnapByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> keyCounts = new(StringComparer.Ordinal);
    private readonly Stopwatch? ownClock;

    private int? lastX;
    private int? lastY;
    private bool lastModal;
    private long lastHudSampleMs = -2000;
    private int writtenFrames;
    private int snapshotCount;
    private int mouseEvents;
    private int keyDownEvents;
    private long lastEventMs;
    private double lastHp;
    private double lastMp;

    public string SessionDir { get; }

    public SessionEpisodeWriter(string sessionDir)
    {
        SessionDir = sessionDir;
        Directory.CreateDirectory(sessionDir);
        snapshotsDir = Path.Combine(sessionDir, "snapshots");
        Directory.CreateDirectory(snapshotsDir);

        actionWriter = new StreamWriter(
            Path.Combine(sessionDir, "actions.jsonl"),
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };

        string videoPath = Path.Combine(sessionDir, "video.avi");
        videoWriter = new VideoWriter(videoPath, FourCC.MJPG, TargetFps, new Size(1920, 1080));
        if (!videoWriter.IsOpened())
            throw new IOException($"영상 파일을 열 수 없습니다: {videoPath}");
        frameWriter = new StreamWriter(Path.Combine(sessionDir, "frames.jsonl"), false, new UTF8Encoding(false));
        ownClock = Stopwatch.StartNew();
    }

    public int WrittenFrames => writtenFrames;
    public int SnapshotCount => snapshotCount;

    public void RecordFrame(
        Mat frame1080p,
        long elapsedMs,
        int? x,
        int? y,
        double hpRatio,
        double mpRatio,
        bool modalOpen,
        IReadOnlyList<InputActionEvent> inputs)
    {
        if (frame1080p.Empty() || frame1080p.Width != 1920 || frame1080p.Height != 1080)
            return;

        videoWriter.Write(frame1080p);
        int frameIndex = writtenFrames++;
        frameWriter.WriteLine(JsonSerializer.Serialize(new { frame = frameIndex, ms = elapsedMs, x, y, modal = modalOpen }, JsonOpts));
        lastEventMs = Math.Max(lastEventMs, elapsedMs);

        double hpRounded = Math.Round(hpRatio, 3);
        double mpRounded = Math.Round(mpRatio, 3);
        string? frameSnap = null;

        string? autoReason = null;
        if (writtenFrames == 1)
            autoReason = "start";
        else if (modalOpen && !lastModal)
            autoReason = "modal";
        else if (x is int cx && y is int cy && lastX is int px && lastY is int py
            && Math.Abs(cx - px) + Math.Abs(cy - py) >= 12)
            autoReason = "jump";

        if (autoReason is not null)
            frameSnap = TrySaveSnapshot(frame1080p, elapsedMs, autoReason, rateLimitMs: autoReason == "start" ? 0 : 1200);

        foreach (InputActionEvent ev in inputs)
        {
            string? evSnap = null;
            if (ev.Type is "mouse_left" or "mouse_right")
                evSnap = frameSnap ??= TrySaveSnapshot(frame1080p, elapsedMs, "click", 800);
            else if (ev.Type == "key_down" && ev.Key is "Digit1" or "Digit7" or "Comma" or "RightControl" or "Enter")
                evSnap = frameSnap ??= TrySaveSnapshot(frame1080p, elapsedMs, $"key_{ev.Key}", 2000);

            WriteInput(ev, x, y, hpRounded, mpRounded, modalOpen, evSnap, frameIndex);
        }

        if (inputs.Count == 0 && (autoReason is not null || elapsedMs - lastHudSampleMs >= 1000))
        {
            lastHudSampleMs = elapsedMs;
            var sample = new ActionLogEntry(elapsedMs, "hud_sample", null, null, null, x, y, hpRounded, mpRounded, modalOpen, frameSnap, frameIndex);
            actionWriter.WriteLine(JsonSerializer.Serialize(sample, JsonOpts));
        }

        lastX = x;
        lastY = y;
        lastModal = modalOpen;
        lastHp = hpRounded;
        lastMp = mpRounded;
    }

    public void RecordRemainingInputs(IReadOnlyList<InputActionEvent> inputs)
    {
        foreach (InputActionEvent ev in inputs)
        {
            bool hasFrame = writtenFrames > 0;
            WriteInput(ev, lastX, lastY, hasFrame ? lastHp : null, hasFrame ? lastMp : null,
                lastModal, null, writtenFrames - 1);
        }
    }

    private void WriteInput(InputActionEvent ev, int? x, int? y, double? hp, double? mp,
        bool modalOpen, string? snapshot, int frameIndex)
    {
        if (ev.Type is "mouse_left" or "mouse_right")
            mouseEvents++;
        else if (ev.Type == "key_down" && ev.Key is not null)
        {
            keyDownEvents++;
            keyCounts[ev.Key] = keyCounts.GetValueOrDefault(ev.Key) + 1;
        }
        lastEventMs = Math.Max(lastEventMs, ev.Ms);
        var entry = new ActionLogEntry(ev.Ms, ev.Type, ev.Key, ev.Mx, ev.My, x, y, hp, mp, modalOpen, snapshot, frameIndex);
        actionWriter.WriteLine(JsonSerializer.Serialize(entry, JsonOpts));
    }

    private string? TrySaveSnapshot(Mat frame1080p, long elapsedMs, string tag, long rateLimitMs)
    {
        if (snapshotCount >= MaxSnapshots)
            return null;
        if (rateLimitMs > 0 && lastSnapByKey.TryGetValue(tag, out long prevMs) && elapsedMs - prevMs < rateLimitMs)
            return null;

        lastSnapByKey[tag] = elapsedMs;
        snapshotCount++;
        string fileName = $"{snapshotCount:0000}_{elapsedMs}ms_{tag}.png";
        string fullPath = Path.Combine(snapshotsDir, fileName);
        Cv2.ImWrite(fullPath, frame1080p);
        return Path.Combine("snapshots", fileName).Replace('\\', '/');
    }

    public void Dispose()
    {
        ownClock?.Stop();
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"세션 폴더: {SessionDir}");
            sb.AppendLine($"기록 시간: {TimeSpan.FromMilliseconds(lastEventMs):hh\\:mm\\:ss\\.fff}");
            sb.AppendLine($"영상 프레임: {writtenFrames}장 (6fps MJPG 1920x1080)");
            sb.AppendLine($"프레임별 실측 시각: frames.jsonl (frame은 0부터 시작)");
            sb.AppendLine($"핵심 스냅샷: {snapshotCount}장");
            sb.AppendLine($"키 눌림: {keyDownEvents}회 | 마우스 클릭: {mouseEvents}회");
            sb.AppendLine("키별 입력 횟수:");
            foreach (var kv in keyCounts.OrderByDescending(k => k.Value))
                sb.AppendLine($"  {kv.Key,-14}: {kv.Value}");
            File.WriteAllText(Path.Combine(SessionDir, "summary.txt"), sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
        }

        videoWriter.Release();
        videoWriter.Dispose();
        frameWriter.Dispose();
        actionWriter.Dispose();
    }
}

sealed class InputObserver : IDisposable
{
    private static readonly (int Vk, string Name)[] WatchKeys = BuildWatchList();

    private readonly nint targetWindow;
    private readonly Stopwatch clock;
    private readonly ConcurrentQueue<InputActionEvent> queue = new();
    private readonly CancellationTokenSource stopCts = new();
    private readonly Thread thread;
    private readonly bool[] prevDown;

    public InputObserver(nint targetWindow, Stopwatch clock)
    {
        this.targetWindow = targetWindow;
        this.clock = clock;
        prevDown = new bool[WatchKeys.Length];
        if (OperatingSystem.IsWindows())
        {
            for (int i = 0; i < WatchKeys.Length; i++)
                _ = WindowLocator.GetAsyncKeyState(WatchKeys[i].Vk);
        }
        thread = new Thread(ObserveLoop)
        {
            IsBackground = true,
            Name = "InputObserver"
        };
        thread.Start();
    }

    public List<InputActionEvent> Drain()
    {
        var list = new List<InputActionEvent>();
        while (queue.TryDequeue(out InputActionEvent? ev))
            list.Add(ev);
        return list;
    }

    private void ObserveLoop()
    {
        bool wasFocused = targetWindow == 0 || WindowLocator.GetForegroundWindow() == targetWindow;
        while (!stopCts.IsCancellationRequested)
        {
            bool focused = targetWindow == 0 || WindowLocator.GetForegroundWindow() == targetWindow;
            long ms = clock.ElapsedMilliseconds;

            if (!focused)
            {
                if (wasFocused)
                {
                    for (int i = 0; i < WatchKeys.Length; i++)
                    {
                        if (prevDown[i] && WatchKeys[i].Vk is not (0x01 or 0x02))
                            queue.Enqueue(new InputActionEvent(ms, "key_up", WatchKeys[i].Name, null, null));
                    }
                    Array.Clear(prevDown);
                }
                wasFocused = false;
                Thread.Sleep(25);
                continue;
            }

            for (int i = 0; i < WatchKeys.Length; i++)
            {
                int vk = WatchKeys[i].Vk;
                short state = WindowLocator.GetAsyncKeyState(vk);
                bool down = (state & 0x8000) != 0;
                if (!wasFocused)
                {
                    // Discard transitions that accumulated while another window had focus.
                    prevDown[i] = down;
                    continue;
                }
                bool tapped = (state & 0x0001) != 0;

                if (vk is 0x01 or 0x02)
                {
                    if ((down && !prevDown[i]) || (!prevDown[i] && tapped))
                    {
                        TryGetNormalizedCursor(out int? mx, out int? my);
                        string mtype = vk == 0x01 ? "mouse_left" : "mouse_right";
                        queue.Enqueue(new InputActionEvent(ms, mtype, WatchKeys[i].Name, mx, my));
                    }
                    prevDown[i] = down;
                    continue;
                }

                if ((down && !prevDown[i]) || (!prevDown[i] && tapped))
                {
                    queue.Enqueue(new InputActionEvent(ms, "key_down", WatchKeys[i].Name, null, null));
                    if (!down && tapped)
                        queue.Enqueue(new InputActionEvent(ms, "key_up", WatchKeys[i].Name, null, null));
                }
                else if (!down && prevDown[i])
                {
                    queue.Enqueue(new InputActionEvent(ms, "key_up", WatchKeys[i].Name, null, null));
                }

                prevDown[i] = down;
            }

            wasFocused = true;
            Thread.Sleep(10);
        }
    }

    private void TryGetNormalizedCursor(out int? mx, out int? my)
    {
        mx = null;
        my = null;
        if (!WindowLocator.GetCursorPos(out WindowLocator.NativePoint pt))
            return;
        if (!WindowLocator.TryGetClientScreenRect(targetWindow, out int left, out int top, out int width, out int height))
            return;
        int relX = pt.X - left;
        int relY = pt.Y - top;
        if (relX < 0 || relX >= width || relY < 0 || relY >= height)
            return;
        mx = Math.Clamp((int)Math.Round(relX * 1920.0 / width), 0, 1919);
        my = Math.Clamp((int)Math.Round(relY * 1080.0 / height), 0, 1079);
    }

    private static (int Vk, string Name)[] BuildWatchList()
    {
        var list = new List<(int, string)>
        {
            (0x01, "MouseLeft"),
            (0x02, "MouseRight"),
            (0x26, "Up"),
            (0x28, "Down"),
            (0x25, "Left"),
            (0x27, "Right"),
            (0xBC, "Comma"),
            (0xA3, "RightControl"),
            (0xA2, "LeftControl"),
            (0xA0, "LeftShift"),
            (0xA1, "RightShift"),
            (0x0D, "Enter"),
            (0x1B, "Escape"),
            (0x20, "Space"),
            (0x09, "Tab"),
            (0x08, "Backspace")
        };
        for (int d = 0; d <= 9; d++)
            list.Add((0x30 + d, $"Digit{d}"));
        for (int d = 0; d <= 9; d++)
            list.Add((0x60 + d, $"NumPad{d}"));
        for (int c = 'A'; c <= 'Z'; c++)
            list.Add((c, ((char)c).ToString()));
        for (int f = 1; f <= 10; f++)
            list.Add((0x6F + f, $"F{f}"));
        return [.. list];
    }

    public void Dispose()
    {
        stopCts.Cancel();
        if (thread.IsAlive)
            thread.Join(200);
        stopCts.Dispose();
    }
}

static class SessionRecorder
{
    public static int Run(RecorderOptions options)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("실시간 화면·입력 동시 기록(--record)은 Windows에서만 지원됩니다.");
            return 1;
        }

        WindowLocator.TryEnablePerMonitorDpiAwareness();

        string recordingsRoot = RunFiles.Recordings;
        using var log = new LiveLogger(RunFiles.LogPath);
        using var hud = new HudCore();
        var hotkey = new HotkeyState();
        using var hotkeyWatcher = new HotkeyWatcher(WindowLocator.GetAsyncKeyState);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        using var raw = new Mat();
        using var frame = new Mat();

        nint targetWindow = 0;
        WindowCapturer? capturer = null;
        InputObserver? observer = null;
        SessionEpisodeWriter? writer = null;
        Stopwatch? sessionClock = null;
        long lastHeartbeatMs = -5000;
        long lastCaptureFailMs = -5000;

        void SaveSession()
        {
            observer?.Dispose();
            try
            {
                if (writer is not null)
                {
                    try
                    {
                        if (observer is not null)
                            writer.RecordRemainingInputs(observer.Drain());
                    }
                    finally
                    {
                        writer.Dispose();
                    }
                    log.Write($"[저장 완료] {writer.WrittenFrames}프레임 / 스냅샷 {writer.SnapshotCount}장 | {writer.SessionDir}");
                }
            }
            finally
            {
                observer = null;
                writer = null;
                capturer?.Dispose();
                capturer = null;
            }
        }

        log.Write("==================================================");
        log.Write("  흉가 파밍 학습용 화면 + 키/클릭 동시 기록기");
        log.Write("  F11 : 녹화 시작 / 중지 (평소대로 사냥 플레이)");
        log.Write("  END : 즉시 종료");
        log.Write($"  저장 위치: {recordingsRoot}");
        log.Write("  * 읽기 전용 관찰 모드: 게임에 어떠한 키/마우스도 전송하지 않습니다.");
        log.Write("==================================================");
        log.Write("[대기 중] 게임 창을 띄운 뒤 F11 키를 눌러 녹화를 시작하세요.");

        try
        {
            while (!cts.IsCancellationRequested)
            {
                HotkeyEvent ev = hotkeyWatcher.Poll(hotkey);

                if (ev == HotkeyEvent.Exit)
                {
                    log.Write("[종료] END 키가 눌려 기록기를 종료합니다.");
                    break;
                }

                if (ev == HotkeyEvent.Started)
                {
                    if (!options.Screen)
                    {
                        targetWindow = WindowLocator.FindTargetWindow(options.WindowTitle);
                        if (targetWindow == 0 || targetWindow != WindowLocator.GetForegroundWindow())
                        {
                            string hint = string.IsNullOrWhiteSpace(options.WindowTitle)
                                ? string.Join(", ", WindowLocator.DefaultKeywords)
                                : options.WindowTitle;
                            log.Write($"[대기 중] 게임 창을 앞으로 가져온 뒤 F11을 다시 누르세요. ({hint})");
                            hotkey.ForcePause();
                            Thread.Sleep(50);
                            continue;
                        }
                    }

                    sessionClock = Stopwatch.StartNew();
                    string sessionDir = Path.Combine(recordingsRoot, "session_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
                    capturer = new WindowCapturer(targetWindow);
                    writer = new SessionEpisodeWriter(sessionDir);
                    observer = new InputObserver(targetWindow, sessionClock);
                    lastHeartbeatMs = -5000;
                    lastCaptureFailMs = -5000;

                    string titleText = targetWindow == 0 ? "주 모니터 전체 화면" : WindowLocator.GetWindowTitle(targetWindow);
                    string rectNote = targetWindow == 0 ? "" : $" | HWND=0x{targetWindow:X} {WindowLocator.DescribeClientRect(targetWindow)}";
                    log.Write($"[녹화 시작] 대상: {titleText}{rectNote}");
                    log.Write($"[세션 폴더] {sessionDir}");
                }
                else if (ev == HotkeyEvent.Paused)
                {
                    SaveSession();
                }

                if (!hotkey.Running || capturer is null || writer is null || observer is null || sessionClock is null)
                {
                    hotkeyWatcher.SleepInterruptible(50, cts.Token);
                    continue;
                }

                if (targetWindow != 0 && !WindowLocator.IsWindow(targetWindow))
                {
                    hotkey.ForcePause();
                    SaveSession();
                    log.Write("[대기 중] 대상 게임 창이 닫혀 녹화를 마무리하고 대기합니다.");
                    continue;
                }

                if (targetWindow != 0 && targetWindow != WindowLocator.GetForegroundWindow())
                {
                    hotkeyWatcher.SleepInterruptible(50, cts.Token);
                    continue;
                }

                long nowMs = sessionClock.ElapsedMilliseconds;
                if (!capturer.TryCapture(raw) || raw.Empty())
                {
                    if (nowMs - lastCaptureFailMs >= 1000)
                    {
                        lastCaptureFailMs = nowMs;
                        log.Write($"[캡처 실패] {WindowLocator.DescribeClientRect(targetWindow)}");
                    }
                    hotkeyWatcher.SleepInterruptible(100, cts.Token);
                    continue;
                }

                if (targetWindow != 0 && targetWindow != WindowLocator.GetForegroundWindow())
                    continue;

                Mat norm = WindowLocator.Normalize1080p(raw, frame);
                int? coordX = hud.TryReadCoordinate(norm, out int rx, out int ry) ? rx : null;
                int? coordY = coordX is not null ? ry : null;
                hud.ReadVitalRatios(norm, out double hpRatio, out double mpRatio);
                bool modalOpen = hud.HasCenterParchmentDialog(norm);
                List<InputActionEvent> inputs = observer.Drain();

                writer.RecordFrame(norm, nowMs, coordX, coordY, hpRatio, mpRatio, modalOpen, inputs);

                if (nowMs - lastHeartbeatMs >= 5000)
                {
                    lastHeartbeatMs = nowMs;
                    string coordText = coordX is not null ? $"{coordX},{coordY}" : "미인식";
                    log.Write($"[녹화중 {sessionClock.Elapsed:mm\\:ss}] 좌표:({coordText}) | HP:{hpRatio:P0} MP:{mpRatio:P0} | 모달:{(modalOpen ? "Y" : "N")} | 프레임:{writer.WrittenFrames} 스냅:{writer.SnapshotCount}");
                }

                int remainingMs = 167 - (int)Math.Min(167, sessionClock.ElapsedMilliseconds - nowMs);
                if (remainingMs > 0)
                    hotkeyWatcher.SleepInterruptible(remainingMs, cts.Token);
            }
        }
        finally
        {
            SaveSession();
        }

        return 0;
    }
}
