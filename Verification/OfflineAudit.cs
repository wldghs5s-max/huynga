using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenCvSharp;

static class OfflineAudit
{
    private sealed record ActionRec(long Ms, string Type, string? Key, int? Mx, int? My, int? X, int? Y, double? Hp, double? Mp, bool Modal);

    private sealed class FrameMeta
    {
        public int Frame { get; init; }
        public bool HasCoord { get; init; }
        public int X { get; init; }
        public int Y { get; init; }
        public double Hp { get; init; }
        public double Mp { get; init; }
        public bool Modal { get; init; }
        public MapKind MapKind { get; init; }
        public int RawFloor { get; init; }
        public double MapConf { get; init; }
        public int Floor { get; set; }
        public byte[] Thumb { get; init; } = [];
        public long SyncMs { get; set; }
        public string SyncSource { get; set; } = "";
        public int MinimapNearby { get; set; }
        public int MinimapTotal { get; set; }
        public List<TilePos> ScreenMobs { get; init; } = [];
        public int ClearSightMobs { get; set; }
        public List<DetectedLoot> Drops { get; init; } = [];
        public bool UnknownOverlay { get; set; }
        public DetectedPinkBalloon? PinkBalloon { get; set; }
        public int? MatchedActionX { get; set; }
        public int? MatchedActionY { get; set; }
        public bool? MatchedActionModal { get; set; }
        public long? MatchedActionMs { get; set; }
    }

    private sealed record AnchorMatch(int SnapIdx, string FileName, long SnapMs, int FrameIdx, double ThumbMad, double FullMad, bool? ModalMatch, int? FrameX, int? FrameY);

    private sealed record SyncJsonEntry(
        [property: JsonPropertyName("frame")] int Frame,
        [property: JsonPropertyName("ms")] long Ms,
        [property: JsonPropertyName("syncSrc")] string SyncSrc,
        [property: JsonPropertyName("mapKind")] string MapKind,
        [property: JsonPropertyName("floor")] int Floor,
        [property: JsonPropertyName("hasCoord")] bool HasCoord,
        [property: JsonPropertyName("x")] int X,
        [property: JsonPropertyName("y")] int Y,
        [property: JsonPropertyName("hp")] double Hp,
        [property: JsonPropertyName("mp")] double Mp,
        [property: JsonPropertyName("modal")] bool Modal,
        [property: JsonPropertyName("actionX")] int? ActionX,
        [property: JsonPropertyName("actionY")] int? ActionY,
        [property: JsonPropertyName("actionMs")] long? ActionMs,
        [property: JsonPropertyName("keysDown")] string[] KeysDown,
        [property: JsonPropertyName("moveKey")] string? MoveKey,
        [property: JsonPropertyName("commaPressed")] bool CommaPressed,
        [property: JsonPropertyName("dashPressed")] bool DashPressed,
        [property: JsonPropertyName("drops")] string[] Drops,
        [property: JsonPropertyName("screenMobs")] int ScreenMobs,
        [property: JsonPropertyName("clearSightMobs")] int ClearSightMobs,
        [property: JsonPropertyName("mmTotalMobs")] int MmTotalMobs,
        [property: JsonPropertyName("mmNearbyMobs")] int MmNearbyMobs,
        [property: JsonPropertyName("unknownOverlay")] bool UnknownOverlay);

    private static string RepoRoot => ResolveRepoRoot();

    private sealed record RouteSample(int Frame, int Floor, TilePos Tile, long? Ms);

    public static int RunDemonstrationRoute(string? sessionPath)
    {
        string recordings = Path.Combine(RepoRoot, "bin", "publish", "HyunggaHunt-win-x64", "recordings");
        string? session = sessionPath is not null ? Path.GetFullPath(sessionPath) :
            (Directory.Exists(recordings) ? Directory.EnumerateDirectories(recordings, "session_*") : [])
                .Where(d => File.Exists(Path.Combine(d, "summary.txt")) && File.Exists(Path.Combine(d, "frames.jsonl"))
                    && File.Exists(Path.Combine(d, "video.avi")) && File.Exists(Path.Combine(d, "actions.jsonl")))
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                .FirstOrDefault();
        if (session is null)
        {
            Console.Error.WriteLine("완료된 새 수동 녹화 세션을 찾지 못했습니다.");
            return 1;
        }

        string framePath = Path.Combine(session, "frames.jsonl");
        bool hasFrameLog = File.Exists(framePath);
        var frameLog = new List<(long Ms, TilePos? Tile)>();
        if (hasFrameLog)
        {
            foreach (string line in File.ReadLines(framePath))
            {
                using var row = JsonDocument.Parse(line);
                int index = row.RootElement.GetProperty("frame").GetInt32();
                long ms = row.RootElement.GetProperty("ms").GetInt64();
                if (index != frameLog.Count || (index > 0 && ms < frameLog[^1].Ms))
                    throw new InvalidDataException($"프레임 시각 정보의 순서가 맞지 않습니다. frame={index}");
                TilePos? tile = row.RootElement.TryGetProperty("x", out var px) && px.ValueKind == JsonValueKind.Number
                    && row.RootElement.TryGetProperty("y", out var py) && py.ValueKind == JsonValueKind.Number
                    ? new(px.GetInt32(), py.GetInt32()) : null;
                frameLog.Add((ms, tile));
            }
        }

        using var video = new VideoCapture(Path.Combine(session, "video.avi"));
        if (!video.IsOpened())
        {
            Console.Error.WriteLine($"수동 녹화 영상을 열 수 없습니다. {session}");
            return 1;
        }
        using var hud = new HudCore();
        using var mapHud = new HyunggaHud();
        using var raw = new Mat();
        using var buffer = new Mat();
        var visits = new List<List<RouteSample>>();
        RouteSample? pending = null;
        int decoded = 0;
        while (video.Read(raw) && !raw.Empty())
        {
            int index = decoded++;
            Mat frame = WindowLocator.Normalize1080p(raw, buffer);
            MapLocation map = mapHud.ReadMapLocation(frame);
            if (map.Kind == MapKind.Unknown)
            {
                pending = null;
                continue;
            }

            TilePos? observed = index < frameLog.Count ? frameLog[index].Tile :
                hud.TryReadCoordinate(frame, out int px, out int py) ? new(px, py) : null;
            if (observed is not { } here)
            {
                pending = null;
                continue;
            }
            int floor = map.Kind == MapKind.Town ? 0 : map.Floor;
            if (floor > 0)
            {
                FloorSpec spec = HyunggaMaps.GetFloor(floor);
                if (here.X < 0 || here.X > spec.MaxX || here.Y < 0 || here.Y > spec.MaxY)
                {
                    pending = null;
                    continue;
                }
            }
            else if (here.X < 50 && here.Y < 50)
            {
                pending = null;
                continue;
            }

            var sample = new RouteSample(index, floor, here, index < frameLog.Count ? frameLog[index].Ms : null);
            if (visits.Count > 0 && visits[^1][0].Floor == floor)
            {
                visits[^1].Add(sample);
                pending = null;
            }
            else if (pending is { } prior && prior.Floor == floor && prior.Frame == index - 1)
            {
                visits.Add([prior, sample]);
                pending = null;
            }
            else
            {
                pending = sample;
            }
        }
        if (hasFrameLog && decoded != frameLog.Count)
            throw new InvalidDataException($"영상({decoded})과 프레임 시각 파일({frameLog.Count})의 개수가 다릅니다.");

        string actionsPath = Path.Combine(session, "actions.jsonl");
        var directions = frameLog.Count > 0 && File.Exists(actionsPath)
            ? LoadActions(actionsPath).Where(a => (a.Type is "key_down" or "key_up")
                && (a.Key is "Up" or "Down" or "Left" or "Right")).ToList()
            : [];
        Console.WriteLine($"수동 녹화 {Path.GetFileName(session)} | 영상 {decoded}프레임 | 실측 시각 {frameLog.Count}건");
        int furthestFloor = 0;
        int backtracks = 0;
        bool completed = false;
        bool returnedToTown = false;
        for (int i = 0; i < visits.Count; i++)
        {
            var visit = visits[i];
            int floor = visit[0].Floor;
            int priorFloor = i == 0 ? 0 : visits[i - 1][0].Floor;
            if (floor == 0)
            {
                returnedToTown |= furthestFloor == HyunggaMaps.MaxFloor && priorFloor == HyunggaMaps.MaxFloor;
                furthestFloor = 0;
            }
            else if (floor == furthestFloor + 1)
            {
                furthestFloor = floor;
                completed |= floor == HyunggaMaps.MaxFloor;
            }
            if (floor > 0 && floor < priorFloor)
                backtracks++;

            // The map title can change before the coordinate HUD leaves the old portal.
            int start = 0;
            if (priorFloor > 0 && floor == priorFloor + 1)
            {
                FloorSpec next = HyunggaMaps.GetFloor(floor);
                TilePos oldPortal = HyunggaMaps.GetFloor(priorFloor).ExitPortal;
                for (int candidate = 1; candidate < Math.Min(visit.Count, 6); candidate++)
                {
                    if (visit[candidate - 1].Tile.ManhattanTo(oldPortal) > 1
                        || visit[candidate - 1].Tile.ManhattanTo(next.Spawn) <= 4)
                        break;
                    if (visit[candidate].Tile.ManhattanTo(next.Spawn) <= 4)
                    {
                        start = candidate;
                        break;
                    }
                }
            }
            RouteSample first = visit[start], last = visit[^1];
            var steps = new List<RouteSample>();
            foreach (RouteSample sample in visit.Skip(start))
            {
                if (steps.Count == 0 || steps[^1].Tile != sample.Tile)
                    steps.Add(sample);
            }
            string tail = string.Join(" → ", steps.TakeLast(10).Select(s =>
                $"({s.Tile.X},{s.Tile.Y})@{(s.Ms is long ms ? $"{ms}ms" : $"f{s.Frame}")}"));
            string label = first.Floor == 0 ? "마을" : $"{first.Floor}굴";
            Console.WriteLine($"  {label} | 시작 ({first.Tile.X},{first.Tile.Y}) f{first.Frame} | 마지막 f{last.Frame} | 끝 구간 {tail}");
            if (first.Floor > 0 && last.Ms is long before && i + 1 < visits.Count && visits[i + 1][0].Ms is long after)
            {
                string keys = string.Join(" ", directions.Where(a => a.Ms >= before - 800 && a.Ms <= after + 400)
                    .Select(a => $"{a.Ms}ms/{a.Key}/{(a.Type == "key_down" ? "누름" : "뗌")}"));
                Console.WriteLine($"    전환 구간 {before}–{after}ms | 방향키 {keys}");
            }
        }
        Console.WriteLine($"1→10굴 순차 확인 {(completed ? "완료" : "미완료")} | 이전 굴로 되돌아간 전환 {backtracks}건");
        Console.WriteLine($"10굴 후 마을 복귀 {(returnedToTown ? "확인" : "미확인")}");
        return completed ? 0 : 1;
    }

    private static string ResolveRepoRoot()
    {
        foreach (string seed in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (string? dir = seed; dir is not null; dir = Directory.GetParent(dir)?.FullName)
                if (File.Exists(Path.Combine(dir, "HyunggaHunt.csproj")))
                    return dir;
        }
        return Environment.CurrentDirectory;
    }

    public static int Run(string phase)
    {
        if (phase == "sim")
            return HyunggaStressTest.RunSuite4PhysicsSimulation(null);
        if (phase == "followup")
            return HyunggaStressTest.RunFollowUpReproductionSuite();
        if (phase == "recorded")
            return HyunggaStressTest.RunRecordedSweepSuite();
        if (phase == "entry")
            return HyunggaStressTest.RunDungeonEntryRegression();

        string root = RepoRoot;
        string recRoot = Path.Combine(root, "bin", "publish", "HyunggaHunt-win-x64", "recordings");
        string sessionDir = Path.Combine(recRoot, "session_20261128_160211");
        string analysisDir = Path.Combine(root, "analysis");
        Directory.CreateDirectory(analysisDir);

        Console.WriteLine($"[Audit] Root={root} | Phase={phase}");

        if (phase is "all" or "1" or "sync")
            RunPhase1SessionSyncAndAudit(sessionDir, recRoot, analysisDir);

        if (phase is "all" or "2" or "hunts")
            RunPhase2HuntAudit(recRoot, analysisDir);

        return 0;
    }

    private static void RunPhase1SessionSyncAndAudit(string sessionDir, string recRoot, string analysisDir)
    {
        string videoPath = Path.Combine(sessionDir, "video.avi");
        string actionsPath = Path.Combine(sessionDir, "actions.jsonl");
        string snapsDir = Path.Combine(sessionDir, "snapshots");

        Console.WriteLine("[Phase 1] Reading actions.jsonl...");
        List<ActionRec> actions = LoadActions(actionsPath);
        Console.WriteLine($"  actions.jsonl: {actions.Count} entries, ms={actions[0].Ms}..{actions[^1].Ms}");

        // Build coarse 1-per-state / epoch sequence from actions for DP matching
        List<ActionRec> timeline = BuildCompressedActionTimeline(actions);
        Console.WriteLine($"  compressed state timeline: {timeline.Count} states");

        using var cap = new VideoCapture(videoPath);
        if (!cap.IsOpened())
            throw new IOException($"Cannot open {videoPath}");

        using var hud = new HudCore();
        using var hyunggaHud = new HyunggaHud();
        using var vision = new HyunggaVision();
        using var mobDetector = new VisibleMonsterDetector();
        using var raw = new Mat();
        using var thumbMat = new Mat();

        const int tw = 48;
        const int th = 27;
        var frames = new List<FrameMeta>(2500);

        Console.WriteLine("[Phase 1] Scanning all video.avi frames...");
        int idx = 0;
        int curFloor = 0;
        while (cap.Read(raw) && !raw.Empty())
        {
            Mat norm = raw;
            bool hasCoord = hud.TryReadCoordinate(norm, out int x, out int y);
            hud.ReadVitalRatios(norm, out double hp, out double mp);
            bool modal = hud.HasCenterParchmentDialog(norm);
            MapLocation loc = hyunggaHud.ReadMapLocation(norm);

            if (loc.Kind == MapKind.Town)
                curFloor = 0;
            else if (loc.Kind == MapKind.DungeonFloor && loc.Floor is >= 1 and <= 10)
                curFloor = loc.Floor;

            Cv2.Resize(norm, thumbMat, new Size(tw, th), 0, 0, InterpolationFlags.Area);
            byte[] thumbBytes = new byte[tw * th * 3];
            System.Runtime.InteropServices.Marshal.Copy(thumbMat.Data, thumbBytes, 0, thumbBytes.Length);

            int probeFloor = curFloor > 0 ? curFloor : 1;
            int mmNearby = 0;
            int mmTotal = -1;
            List<TilePos> screenMobs = [];
            int clearSight = 0;
            List<DetectedLoot> drops = [];
            DetectedPinkBalloon? pink = null;
            if (curFloor > 0 && hasCoord && !modal)
            {
                FloorSpec spec = HyunggaMaps.GetFloor(probeFloor);
                var mscan = vision.ScanMinimapMonsters(norm, probeFloor, x, y);
                mmNearby = mscan.NearbyMonsters;
                mmTotal = mscan.TotalMonsters;
                Point foot = vision.ResolvePlayerProjectionOrigin(norm, probeFloor, x, y);
                var here = new TilePos(x, y);
                screenMobs = mobDetector.Detect(norm, foot, here, spec);
                clearSight = screenMobs.Count(m => spec.HasClearSight(here, m));
                drops = vision.DetectLootDrops(norm, x, y, probeFloor);
                pink = vision.DetectPinkBalloon(norm, x, y, probeFloor);
            }
            bool overlay = vision.HasUnknownLargeOverlay(norm, loc.Kind, modal);

            frames.Add(new FrameMeta
            {
                Frame = idx,
                HasCoord = hasCoord,
                X = x,
                Y = y,
                Hp = Math.Round(hp, 3),
                Mp = Math.Round(mp, 3),
                Modal = modal,
                MapKind = loc.Kind,
                RawFloor = loc.Floor,
                MapConf = Math.Round(loc.Confidence, 3),
                Floor = curFloor,
                Thumb = thumbBytes,
                ScreenMobs = screenMobs,
                ClearSightMobs = clearSight,
                Drops = drops,
                PinkBalloon = pink,
                MinimapNearby = mmNearby,
                MinimapTotal = mmTotal,
                UnknownOverlay = overlay
            });
            idx++;
        }
        Console.WriteLine($"  Total video frames decoded: {frames.Count}");

        // Load all 55 snapshots and anchor via monotonic DP on thumbnail MAD + coord match
        Console.WriteLine("[Phase 1] Anchoring 55 snapshots...");
        List<(string Path, string Name, int Seq, long Ms, byte[] Thumb, int X, int Y, bool Modal, bool HasCoord)> snaps = LoadSnapshots(snapsDir, hud, tw, th);
        List<AnchorMatch> anchors = AnchorSnapshotsMonotonicDp(snaps, frames, videoPath, tw * th * 3);
        Console.WriteLine($"  Anchoring complete ({anchors.Count} anchors). Running segment DP...");

        Console.WriteLine("=== ANCHOR MATCH VERIFICATION (55 snapshots) ===");
        double maxMad = anchors.Max(a => a.FullMad);
        int coordMismatches = anchors.Count(a => a.FrameX != snaps[a.SnapIdx].X || a.FrameY != snaps[a.SnapIdx].Y);
        int strictIncreasingViolations = 0;
        for (int i = 1; i < anchors.Count; i++)
        {
            if (anchors[i].FrameIdx < anchors[i - 1].FrameIdx)
                strictIncreasingViolations++;
        }
        Console.WriteLine($"  Anchors matched: {anchors.Count}/{snaps.Count} | MaxFullFrameMAD={maxMad:0.00} | CoordMismatches={coordMismatches} | MonotonicViolations={strictIncreasingViolations}");
        foreach (var a in anchors.OrderByDescending(x => x.FullMad).Take(8))
            Console.WriteLine($"    top-MAD {a.FileName}: frame={a.FrameIdx}, snapMs={a.SnapMs}, fullMAD={a.FullMad:0.00}, xy=({a.FrameX},{a.FrameY})");

        // Monotonic DP alignment between anchors against actions timeline
        AlignFramesBetweenAnchors(frames, anchors, timeline);

        // Evaluate anchor leave-one-out interpolation error (prove sync accuracy <= 250ms)
        var looErrors = new List<(string Name, long TrueMs, long EstMs, long ErrMs)>();
        for (int i = 1; i < anchors.Count - 1; i++)
        {
            var prevA = anchors[i - 1];
            var curA = anchors[i];
            var nextA = anchors[i + 1];
            if (nextA.FrameIdx <= prevA.FrameIdx) continue;
            // Aligncur frame inside [prevA..nextA] using DP or check linear baseline
            long linearEst = prevA.SnapMs + (long)Math.Round((nextA.SnapMs - prevA.SnapMs) * ((curA.FrameIdx - prevA.FrameIdx) / (double)(nextA.FrameIdx - prevA.FrameIdx)));
            // Also find exact coord+action match nearest curA.FrameIdx
            long dpEst = EstimateFrameTimeByDpOnly(frames, prevA, nextA, curA.FrameIdx, timeline);
            looErrors.Add((curA.FileName, curA.SnapMs, dpEst, Math.Abs(dpEst - curA.SnapMs)));
        }
        long maxLooErr = looErrors.Count > 0 ? looErrors.Max(e => e.ErrMs) : 0;
        double meanLooErr = looErrors.Count > 0 ? looErrors.Average(e => e.ErrMs) : 0;
        int gt250 = looErrors.Count(e => e.ErrMs > 250);
        Console.WriteLine($"  Leave-one-out DP sync verification ({looErrors.Count} interior anchors): meanErr={meanLooErr:0.0}ms, maxErr={maxLooErr}ms, >250ms={gt250}");
        foreach (var le in looErrors.OrderByDescending(e => e.ErrMs).Take(8))
            Console.WriteLine($"    LOO worst {le.Name}: true={le.TrueMs}ms, dpEst={le.EstMs}ms, err={le.ErrMs}ms");

        // Compare per-frame coords vs synced action coords across all 2,433 frames
        int exactCoordMatches = 0;
        int within1Matches = 0;
        int checkedFrames = 0;
        foreach (var f in frames)
        {
            if (f.HasCoord && f.MatchedActionX is int ax && f.MatchedActionY is int ay)
            {
                checkedFrames++;
                int d = Math.Abs(f.X - ax) + Math.Abs(f.Y - ay);
                if (d == 0) exactCoordMatches++;
                if (d <= 1) within1Matches++;
            }
        }
        Console.WriteLine($"  Frame<->Action coord agreement across {checkedFrames}/{frames.Count} frames: exact={exactCoordMatches} ({exactCoordMatches / (double)Math.Max(1, checkedFrames):P1}), dist<=1={within1Matches} ({within1Matches / (double)Math.Max(1, checkedFrames):P1})");

        // Assign key inputs in (prevSyncMs, SyncMs] and write analysis/session_sync.jsonl
        string syncPath = Path.Combine(analysisDir, "session_sync.jsonl");
        var syncOpts = new JsonSerializerOptions();
        var sbSync = new StringBuilder();
        var frameInputs = new List<ActionRec>[frames.Count];
        for (int i = 0; i < frames.Count; i++) frameInputs[i] = [];

        int fPtr = 0;
        foreach (var act in actions)
        {
            while (fPtr + 1 < frames.Count && act.Ms > frames[fPtr].SyncMs)
                fPtr++;
            frameInputs[fPtr].Add(act);
        }

        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            var evs = frameInputs[i];
            var downKeys = evs.Where(e => e.Type == "key_down" && e.Key is not null).Select(e => e.Key!).Distinct().ToArray();
            string? moveKey = evs.LastOrDefault(e => e.Type == "key_down" && e.Key is "Up" or "Down" or "Left" or "Right")?.Key;
            bool comma = evs.Any(e => e.Type == "key_down" && e.Key == "Comma");
            bool dash = evs.Any(e => e.Type == "key_down" && e.Key == "Digit2");
            string[] dropStrings = f.Drops.Select(d => $"{d.Kind}@{d.Tile.X},{d.Tile.Y}").ToArray();
            var entry = new SyncJsonEntry(
                f.Frame, f.SyncMs, f.SyncSource, f.MapKind.ToString(), f.Floor,
                f.HasCoord, f.X, f.Y, f.Hp, f.Mp, f.Modal,
                f.MatchedActionX, f.MatchedActionY, f.MatchedActionMs,
                downKeys, moveKey, comma, dash, dropStrings,
                f.ScreenMobs.Count, f.ClearSightMobs, f.MinimapTotal, f.MinimapNearby, f.UnknownOverlay);
            sbSync.AppendLine(JsonSerializer.Serialize(entry, syncOpts));
        }
        File.WriteAllText(syncPath, sbSync.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"  Wrote {syncPath}");

        // Generate comprehensive Phase 1 report
        var report = new StringBuilder();
        report.AppendLine("# Phase 1 Deep Audit Report (session_20261128_160211)");
        report.AppendLine($"- Anchors: {anchors.Count}/{snaps.Count}, MaxFullFrameMAD={maxMad:0.00}, CoordMismatches={coordMismatches}");
        report.AppendLine($"- Leave-one-out DP Sync Error: mean={meanLooErr:0.0}ms, max={maxLooErr}ms, >250ms={gt250}");
        report.AppendLine($"- Frame<->Action coord exact={exactCoordMatches}/{checkedFrames} ({exactCoordMatches / (double)Math.Max(1, checkedFrames):P1}), <=1={within1Matches}/{checkedFrames}");

        // A. Floor Transitions (1->2..10->Town)
        report.AppendLine("\n## A. Floor Transitions (Exact Protocol)");
        for (int i = 1; i < frames.Count; i++)
        {
            if (frames[i].Floor != frames[i - 1].Floor && (frames[i - 1].Floor > 0 || frames[i].Floor > 0))
            {
                report.AppendLine($"\n### Transition F{frames[i - 1].Floor} -> F{frames[i].Floor} at frame {i} (syncMs={frames[i].SyncMs})");
                int lo = Math.Max(0, i - 10);
                int hi = Math.Min(frames.Count - 1, i + 6);
                for (int k = lo; k <= hi; k++)
                {
                    var fm = frames[k];
                    string keys = string.Join(",", frameInputs[k].Where(e => e.Type == "key_down" && e.Key is not "Digit3" and not "NumPad4" and not "NumPad6").Select(e => e.Key!).Distinct());
                    report.AppendLine($"  f={fm.Frame:0000} ms={fm.SyncMs,6} map={fm.MapKind}/{fm.RawFloor}({fm.Floor}) xy=({fm.X},{fm.Y}) modal={fm.Modal} keys=[{keys}] actXY=({fm.MatchedActionX},{fm.MatchedActionY})");
                }
            }
        }

        // B. Edge coverage compared to DemonstratedWalk
        report.AppendLine("\n## B. Walked Edges vs DemonstratedWalk + Stagnant Directional Inputs");
        var obsEdgesByFloor = new Dictionary<int, HashSet<(TilePos From, TilePos To)>>();
        for (int fl = 1; fl <= 10; fl++) obsEdgesByFloor[fl] = new();
        for (int i = 1; i < frames.Count; i++)
        {
            var a = frames[i - 1];
            var b = frames[i];
            if (a.Floor >= 1 && a.Floor == b.Floor && a.HasCoord && b.HasCoord)
            {
                var p1 = new TilePos(a.X, a.Y);
                var p2 = new TilePos(b.X, b.Y);
                if (p1.ManhattanTo(p2) == 1)
                    obsEdgesByFloor[a.Floor].Add((p1, p2));
            }
        }
        var actionEdgesByFloor = new Dictionary<int, HashSet<(TilePos From, TilePos To)>>();
        for (int fl = 1; fl <= 10; fl++) actionEdgesByFloor[fl] = new();
        ActionRec? prevAct = null;
        foreach (var act in actions)
        {
            if (act.X is int ax && act.Y is int ay && prevAct?.X is int px && prevAct?.Y is int py)
            {
                int dist = Math.Abs(ax - px) + Math.Abs(ay - py);
                if (dist == 1)
                {
                    int fl = FindFloorAtMs(frames, act.Ms);
                    int flPrev = FindFloorAtMs(frames, prevAct.Ms);
                    if (fl > 0 && fl == flPrev)
                        actionEdgesByFloor[fl].Add((new TilePos(px, py), new TilePos(ax, ay)));
                }
            }
            prevAct = act;
        }

        // Compare against DemonstratedWalk AND check DownBlocked conflicts AND StaticBlocked overlaps
        for (int fl = 1; fl <= 10; fl++)
        {
            FloorSpec spec = HyunggaMaps.GetFloor(fl);
            var combined = new HashSet<(TilePos From, TilePos To)>(obsEdgesByFloor[fl]);
            combined.UnionWith(actionEdgesByFloor[fl]);
            int notInDemo = combined.Count(e => !DemonstratedWalk.Contains(fl, e.From, e.To));
            int rectOverlap = combined.Count(e => spec.StaticBlockedRects.Any(r => r.Contains(e.From) || r.Contains(e.To)));
            var downConflicts = combined.Where(e => e.To.Y == e.From.Y + 1 && e.To.X == e.From.X && spec.IsDownBlocked(e.To)).ToList();
            report.AppendLine($"  F{fl:00}: videoEdges={obsEdgesByFloor[fl].Count}, actionEdges={actionEdgesByFloor[fl].Count}, union={combined.Count}, missingInDemoWalk={notInDemo}, staticRectOverlap={rectOverlap}, downBlockedConflicts={downConflicts.Count} {string.Join(" ", downConflicts.Select(c => $"{c.From}->{c.To}"))}");
        }

        // C. Monster inventory per floor: ScreenMobs vs MinimapTotal
        report.AppendLine("\n## C. Monster Detection Coverage (ScreenMobs vs Minimap Oracle by Floor)");
        for (int fl = 1; fl <= 10; fl++)
        {
            var flDungeon = frames.Where(f => f.Floor == fl && f.HasCoord && !f.Modal).ToList();
            int totalFrames = flDungeon.Count;
            int framesWithMmNearby = flDungeon.Count(f => f.MinimapNearby > 0);
            int framesWithScreenMob = flDungeon.Count(f => f.ScreenMobs.Count > 0);
            int framesWithMmNoScreen = flDungeon.Count(f => f.MinimapNearby >= 2 && f.ScreenMobs.Count == 0);
            int totalScreen = flDungeon.Sum(f => f.ScreenMobs.Count);
            int totalMmNear = flDungeon.Sum(f => f.MinimapNearby);
            report.AppendLine($"  F{fl:00}: frames={totalFrames,3} | mmNearFrames={framesWithMmNearby,3} | screenMobFrames={framesWithScreenMob,3} | mmNear>=2&Screen==0: {framesWithMmNoScreen,3} | sumScreen={totalScreen,4} | sumMmNear={totalMmNear,4}");
            // Sample top missed frames for floors with high mmNear>=2 & Screen==0
            if (framesWithMmNoScreen > 0)
            {
                var missed = flDungeon.Where(f => f.MinimapNearby >= 2 && f.ScreenMobs.Count == 0).Take(5);
                report.AppendLine($"    missed sample frames: {string.Join(", ", missed.Select(m => $"f{m.Frame}({m.X},{m.Y},mmN={m.MinimapNearby})"))}");
            }
        }

        // D. Loot detection recall on all 44 Comma events
        report.AppendLine("\n## D. Loot Recall Across All Comma Presses in session_20261128_160211");
        int commaTotal = 0;
        int commaDetectedBefore = 0;
        int commaDetectedExactTile = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            bool pressedComma = frameInputs[i].Any(e => e.Type == "key_down" && e.Key == "Comma");
            if (!pressedComma) continue;
            commaTotal++;
            var fm = frames[i];
            int lo = Math.Max(0, i - 6);
            int hi = Math.Min(frames.Count - 1, i + 1);
            var window = frames.Skip(lo).Take(hi - lo + 1).ToList();
            bool anyDrop = window.Any(w => w.Drops.Count > 0);
            bool exactDrop = window.Any(w => w.Drops.Any(d => d.Tile.ManhattanTo(new TilePos(fm.X, fm.Y)) <= 1));
            if (anyDrop) commaDetectedBefore++;
            if (exactDrop) commaDetectedExactTile++;
            string note = exactDrop
                ? $"OK ({string.Join(",", window.SelectMany(w => w.Drops).Select(d => $"{d.Kind}@{d.Tile.X},{d.Tile.Y}").Distinct().Take(3))})"
                : (anyDrop ? $"FAR ({string.Join(",", window.SelectMany(w => w.Drops).Select(d => $"{d.Kind}@{d.Tile.X},{d.Tile.Y}").Distinct().Take(3))})" : "MISSED!");
            report.AppendLine($"  Comma #{commaTotal:00}: f={fm.Frame:0000} ms={fm.SyncMs,6} F{fm.Floor} ({fm.X},{fm.Y}) -> {note}");
        }
        report.AppendLine($"  TOTAL Comma={commaTotal} | AnyDropNearWindow={commaDetectedBefore} ({commaDetectedBefore / (double)Math.Max(1, commaTotal):P1}) | ExactTile<=1={commaDetectedExactTile} ({commaDetectedExactTile / (double)Math.Max(1, commaTotal):P1})");

        int overlayFp = frames.Count(f => f.UnknownOverlay && !f.Modal);
        report.AppendLine($"\n## E. UnknownOverlay False Positives on session_20261128_160211: {overlayFp}");

        string reportPath = Path.Combine(analysisDir, "phase1_report.md");
        File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"  Wrote {reportPath}");
    }

    private static void RunPhase2HuntAudit(string recRoot, string analysisDir)
    {
        Console.WriteLine("[Phase 2] Auditing all hunt_* sessions (videos + traces + snapshots)...");
        var huntDirs = Directory.GetDirectories(recRoot, "hunt_*").OrderBy(Path.GetFileName).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("# Phase 2 Audit Report (All 8 hunt_* Recordings)");

        using var hud = new HudCore();
        using var hyunggaHud = new HyunggaHud();
        using var vision = new HyunggaVision();
        using var mobDetector = new VisibleMonsterDetector();

        foreach (string hDir in huntDirs)
        {
            string name = Path.GetFileName(hDir);
            string tracePath = Path.Combine(hDir, "trace.jsonl");
            string vidPath = Path.Combine(hDir, "video.avi");
            if (!File.Exists(tracePath)) continue;

            var entries = File.ReadAllLines(tracePath)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Select(l => JsonDocument.Parse(l))
                .ToList();

            sb.AppendLine($"\n## {name} (trace={entries.Count} lines)");
            var stuckAgg = new Dictionary<(int Floor, int X, int Y, string Hold), int>();
            var blacklists = new List<string>();
            var coordPrev = (Floor: 0, X: 0, Y: 0, Hold: (string?)null, SinceMs: 0L);

            foreach (var doc in entries)
            {
                var r = doc.RootElement;
                long ms = r.GetProperty("ms").GetInt64();
                int fl = r.GetProperty("floor").GetInt32();
                int x = r.TryGetProperty("x", out var xe) && xe.ValueKind == JsonValueKind.Number ? xe.GetInt32() : -1;
                int y = r.TryGetProperty("y", out var ye) && ye.ValueKind == JsonValueKind.Number ? ye.GetInt32() : -1;
                string? hold = r.TryGetProperty("hold", out var he) ? he.GetString() : null;
                string? snap = r.TryGetProperty("snapshot", out var se) ? se.GetString() : null;
                string note = r.GetProperty("note").GetString() ?? "";

                if (snap is not null && snap.Contains("loot_fail"))
                    blacklists.Add($"ms={ms} F{fl} ({x},{y}) {note} snap={snap}");

                if (fl > 0 && x >= 0 && hold is "Up" or "Down" or "Left" or "Right")
                {
                    if (coordPrev.Floor == fl && coordPrev.X == x && coordPrev.Y == y && coordPrev.Hold == hold)
                    {
                        if (ms - coordPrev.SinceMs >= 350)
                            stuckAgg[(fl, x, y, hold)] = stuckAgg.GetValueOrDefault((fl, x, y, hold)) + 1;
                    }
                    else
                    {
                        coordPrev = (fl, x, y, hold, ms);
                    }
                }
                else
                {
                    coordPrev = (0, 0, 0, null, ms);
                }
            }

            foreach (var kv in stuckAgg.OrderByDescending(k => k.Value).Take(20))
            {
                var spec = HyunggaMaps.GetFloor(kv.Key.Floor);
                var from = new TilePos(kv.Key.X, kv.Key.Y);
                var to = kv.Key.Hold switch
                {
                    "Up" => new TilePos(from.X, from.Y - 1),
                    "Down" => new TilePos(from.X, from.Y + 1),
                    "Left" => new TilePos(from.X - 1, from.Y),
                    _ => new TilePos(from.X + 1, from.Y)
                };
                bool inRect = spec.StaticBlockedRects.Any(rc => rc.Contains(to));
                bool isDownBlk = kv.Key.Hold == "Down" && spec.IsDownBlocked(to);
                sb.AppendLine($"  STUCK F{kv.Key.Floor} {from}->{kv.Key.Hold}->{to} x{kv.Value} | currentStaticRect={inRect} | currentDownBlk={isDownBlk}");
            }
            foreach (string bl in blacklists)
                sb.AppendLine($"  BLACKLIST: {bl}");

            // Check snapshots with current vision/hud/mobs
            string snapsDir = Path.Combine(hDir, "snapshots");
            if (Directory.Exists(snapsDir))
            {
                vision.ResetOverlayStreak();
                int fpOverlay = 0;
                int coordFail = 0;
                foreach (string sp in Directory.GetFiles(snapsDir, "*.png").OrderBy(x => x))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
                    if (im.Empty()) continue;
                    bool hc = hud.TryReadCoordinate(im, out int cx, out int cy);
                    if (!hc) coordFail++;
                    var loc = hyunggaHud.ReadMapLocation(im);
                    bool modal = hud.HasCenterParchmentDialog(im);
                    vision.ResetOverlayStreak();
                    bool ov1 = vision.HasUnknownLargeOverlay(im, loc.Kind, modal);
                    bool ov2 = vision.HasUnknownLargeOverlay(im, loc.Kind, modal);
                    if (ov2 && !modal)
                        fpOverlay++;
                }
                sb.AppendLine($"  Current detector check on snapshots: coordFail={coordFail}, unknownOverlayFP={fpOverlay}");
            }

            // Replay hunt video frames for UnknownOverlay FP and floor/coord stability
            if (File.Exists(vidPath))
            {
                using var vcap = new VideoCapture(vidPath);
                using var raw = new Mat();
                using var buf = new Mat();
                int vf = 0, vCoordMiss = 0, vOvFp = 0;
                vision.ResetOverlayStreak();
                while (vcap.IsOpened() && vcap.Read(raw) && !raw.Empty())
                {
                    vf++;
                    Mat norm = WindowLocator.Normalize1080p(raw, buf);
                    if (!hud.TryReadCoordinate(norm, out _, out _)) vCoordMiss++;
                    var loc = hyunggaHud.ReadMapLocation(norm);
                    bool modal = hud.HasCenterParchmentDialog(norm);
                    if (vision.HasUnknownLargeOverlay(norm, loc.Kind, modal) && !modal)
                        vOvFp++;
                }
                sb.AppendLine($"  Video replay ({vf} frames): coordMiss={vCoordMiss}, unknownOverlayFP={vOvFp}");
            }
            foreach (var d in entries) d.Dispose();
        }

        string outPath = Path.Combine(analysisDir, "phase2_hunt_audit.md");
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"  Wrote {outPath}");
    }

    private static int FindFloorAtMs(List<FrameMeta> frames, long ms)
    {
        if (frames.Count == 0) return 0;
        int lo = 0, hi = frames.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (frames[mid].SyncMs < ms) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && Math.Abs(frames[lo - 1].SyncMs - ms) < Math.Abs(frames[lo].SyncMs - ms))
            lo--;
        return frames[lo].Floor;
    }

    private static List<ActionRec> LoadActions(string path)
    {
        var list = new List<ActionRec>(27000);
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            list.Add(new ActionRec(
                r.GetProperty("ms").GetInt64(),
                r.GetProperty("type").GetString() ?? "",
                r.TryGetProperty("key", out var ke) ? ke.GetString() : null,
                r.TryGetProperty("mx", out var mxe) && mxe.ValueKind == JsonValueKind.Number ? mxe.GetInt32() : null,
                r.TryGetProperty("my", out var mye) && mye.ValueKind == JsonValueKind.Number ? mye.GetInt32() : null,
                r.TryGetProperty("x", out var xe) && xe.ValueKind == JsonValueKind.Number ? xe.GetInt32() : null,
                r.TryGetProperty("y", out var ye) && ye.ValueKind == JsonValueKind.Number ? ye.GetInt32() : null,
                r.TryGetProperty("hp", out var hpe) && hpe.ValueKind == JsonValueKind.Number ? hpe.GetDouble() : null,
                r.TryGetProperty("mp", out var mpe) && mpe.ValueKind == JsonValueKind.Number ? mpe.GetDouble() : null,
                r.TryGetProperty("modal", out var me) && me.GetBoolean()));
        }
        return list;
    }

    private static List<ActionRec> BuildCompressedActionTimeline(List<ActionRec> actions)
    {
        var result = new List<ActionRec>();
        foreach (var a in actions)
        {
            if (a.X is null || a.Y is null) continue;
            if (result.Count == 0)
            {
                result.Add(a);
                continue;
            }
            var prev = result[^1];
            if (prev.X != a.X || prev.Y != a.Y || prev.Modal != a.Modal || a.Ms - prev.Ms >= 160)
                result.Add(a);
        }
        return result;
    }

    private static List<(string Path, string Name, int Seq, long Ms, byte[] Thumb, int X, int Y, bool Modal, bool HasCoord)> LoadSnapshots(
        string snapsDir, HudCore hud, int tw, int th)
    {
        var rx = new Regex(@"^(\d+)_(\d+)ms_", RegexOptions.Compiled);
        var list = new List<(string Path, string Name, int Seq, long Ms, byte[] Thumb, int X, int Y, bool Modal, bool HasCoord)>();
        using var tMat = new Mat();
        foreach (string p in Directory.GetFiles(snapsDir, "*.png").OrderBy(x => x))
        {
            string name = Path.GetFileName(p);
            var m = rx.Match(name);
            if (!m.Success) continue;
            int seq = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            long ms = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            using var im = Cv2.ImDecode(File.ReadAllBytes(p), ImreadModes.Color);
            bool hc = hud.TryReadCoordinate(im, out int x, out int y);
            bool modal = hud.HasCenterParchmentDialog(im);
            Cv2.Resize(im, tMat, new Size(tw, th), 0, 0, InterpolationFlags.Area);
            byte[] bytes = new byte[tw * th * 3];
            System.Runtime.InteropServices.Marshal.Copy(tMat.Data, bytes, 0, bytes.Length);
            list.Add((p, name, seq, ms, bytes, x, y, modal, hc));
        }
        return list.OrderBy(s => s.Seq).ToList();
    }

    private static List<AnchorMatch> AnchorSnapshotsMonotonicDp(
        List<(string Path, string Name, int Seq, long Ms, byte[] Thumb, int X, int Y, bool Modal, bool HasCoord)> snaps,
        List<FrameMeta> frames,
        string videoPath,
        int thumbLen)
    {
        int S = snaps.Count;
        int F = frames.Count;
        var cost = new double[S, F];
        for (int s = 0; s < S; s++)
        {
            byte[] st = snaps[s].Thumb;
            for (int f = 0; f < F; f++)
            {
                // Quick coord gate unless coords unreadable or modal
                double coordPenalty = 0;
                if (snaps[s].HasCoord && frames[f].HasCoord && (snaps[s].X != frames[f].X || snaps[s].Y != frames[f].Y))
                    coordPenalty = 100.0;
                if (snaps[s].Modal != frames[f].Modal)
                    coordPenalty += 100.0;

                byte[] ft = frames[f].Thumb;
                long sum = 0;
                for (int k = 0; k < thumbLen; k++)
                    sum += Math.Abs(st[k] - ft[k]);
                cost[s, f] = (sum / (double)thumbLen) + coordPenalty;
            }
        }

        // DP: s -> f strictly increasing (or non-decreasing)
        var dp = new double[S, F];
        var back = new int[S, F];
        for (int f = 0; f < F; f++)
            dp[0, f] = cost[0, f];

        for (int s = 1; s < S; s++)
        {
            double bestPrev = double.MaxValue;
            int bestPrevF = -1;
            for (int f = 0; f < F; f++)
            {
                if (dp[s - 1, f] < bestPrev)
                {
                    bestPrev = dp[s - 1, f];
                    bestPrevF = f;
                }
                dp[s, f] = bestPrev + cost[s, f];
                back[s, f] = bestPrevF;
            }
        }

        int curF = 0;
        double bestEnd = double.MaxValue;
        for (int f = 0; f < F; f++)
        {
            if (dp[S - 1, f] < bestEnd)
            {
                bestEnd = dp[S - 1, f];
                curF = f;
            }
        }

        int[] matchedFrames = new int[S];
        for (int s = S - 1; s >= 0; s--)
        {
            matchedFrames[s] = curF;
            if (s > 0) curF = back[s, curF];
        }

        // Full-res verification in ONE forward pass (never random-seek a 2.2 GB AVI!)
        var results = new List<AnchorMatch>(S);
        var fullMadByPair = new Dictionary<(int SnapIdx, int FrameIdx), double>();
        var candidatesByFrame = new Dictionary<int, List<int>>();
        var snapMats = new Mat[S];
        for (int s = 0; s < S; s++)
        {
            snapMats[s] = Cv2.ImDecode(File.ReadAllBytes(snaps[s].Path), ImreadModes.Color);
            int bestF = matchedFrames[s];
            int loF = Math.Max(0, bestF - 2);
            int hiF = Math.Min(F - 1, bestF + 2);
            for (int cf = loF; cf <= hiF; cf++)
            {
                if (!candidatesByFrame.TryGetValue(cf, out var list))
                {
                    list = [];
                    candidatesByFrame[cf] = list;
                }
                list.Add(s);
            }
        }

        int maxTargetFrame = candidatesByFrame.Count > 0 ? candidatesByFrame.Keys.Max() : -1;
        using (var cap = new VideoCapture(videoPath))
        using (var vmat = new Mat())
        using (var diff = new Mat())
        {
            for (int cf = 0; cf <= maxTargetFrame && cap.Grab(); cf++)
            {
                if (!candidatesByFrame.TryGetValue(cf, out var sList))
                    continue;
                if (!cap.Retrieve(vmat) || vmat.Empty())
                    continue;
                foreach (int s in sList)
                {
                    Cv2.Absdiff(snapMats[s], vmat, diff);
                    Scalar m = Cv2.Mean(diff);
                    fullMadByPair[(s, cf)] = (m.Val0 + m.Val1 + m.Val2) / 3.0;
                }
            }
        }
        for (int s = 0; s < S; s++)
            snapMats[s].Dispose();

        for (int s = 0; s < S; s++)
        {
            int bestF = matchedFrames[s];
            int loF = Math.Max(s > 0 ? results[s - 1].FrameIdx : 0, bestF - 2);
            int hiF = Math.Min(F - 1, bestF + 2);
            double bestFull = double.MaxValue;
            int chosenF = Math.Max(loF, bestF);
            for (int cf = loF; cf <= hiF; cf++)
            {
                if (fullMadByPair.TryGetValue((s, cf), out double mad) && mad < bestFull)
                {
                    bestFull = mad;
                    chosenF = cf;
                }
            }
            var fm = frames[chosenF];
            results.Add(new AnchorMatch(s, snaps[s].Name, snaps[s].Ms, chosenF, cost[s, chosenF], bestFull == double.MaxValue ? 999 : bestFull, fm.Modal == snaps[s].Modal, fm.X, fm.Y));
        }

        return results;
    }

    private static void AlignFramesBetweenAnchors(List<FrameMeta> frames, List<AnchorMatch> anchors, List<ActionRec> timeline)
    {
        for (int a = 0; a < anchors.Count; a++)
        {
            frames[anchors[a].FrameIdx].SyncMs = anchors[a].SnapMs;
            frames[anchors[a].FrameIdx].SyncSource = $"anchor:{anchors[a].FileName}";
        }

        for (int a = 0; a < anchors.Count - 1; a++)
            AlignSegmentDp(frames, anchors[a].FrameIdx, anchors[a].SnapMs, anchors[a + 1].FrameIdx, anchors[a + 1].SnapMs, timeline);

        // Trailing frames after last anchor
        if (anchors.Count > 0)
        {
            int lastF = anchors[^1].FrameIdx;
            long lastMs = anchors[^1].SnapMs;
            long endMs = timeline[^1].Ms;
            AlignSegmentDp(frames, lastF, lastMs, frames.Count - 1, endMs, timeline, fixEndToMs: true);
        }
    }

    private static long EstimateFrameTimeByDpOnly(
        List<FrameMeta> frames,
        AnchorMatch prevA,
        AnchorMatch nextA,
        int targetFrame,
        List<ActionRec> timeline)
    {
        var saved = new Dictionary<int, (long, string, int?, int?, bool?, long?)>();
        for (int f = prevA.FrameIdx + 1; f < nextA.FrameIdx; f++)
            saved[f] = (frames[f].SyncMs, frames[f].SyncSource, frames[f].MatchedActionX, frames[f].MatchedActionY, frames[f].MatchedActionModal, frames[f].MatchedActionMs);

        AlignSegmentDp(frames, prevA.FrameIdx, prevA.SnapMs, nextA.FrameIdx, nextA.SnapMs, timeline);
        long result = frames[targetFrame].SyncMs;

        foreach (var kv in saved)
        {
            frames[kv.Key].SyncMs = kv.Value.Item1;
            frames[kv.Key].SyncSource = kv.Value.Item2;
            frames[kv.Key].MatchedActionX = kv.Value.Item3;
            frames[kv.Key].MatchedActionY = kv.Value.Item4;
            frames[kv.Key].MatchedActionModal = kv.Value.Item5;
            frames[kv.Key].MatchedActionMs = kv.Value.Item6;
        }
        return result;
    }

    private static void AlignSegmentDp(
        List<FrameMeta> frames,
        int fStart,
        long msStart,
        int fEnd,
        long msEnd,
        List<ActionRec> timeline,
        bool fixEndToMs = false)
    {
        int nFrames = fEnd - fStart + 1;
        if (nFrames <= 1) return;

        int tLo = FindFirstTimelineIndexAtOrAfter(timeline, msStart - 250);
        int tHi = FindLastTimelineIndexAtOrBefore(timeline, msEnd + 250);
        if (tHi < tLo)
        {
            for (int f = fStart + 1; f < (fixEndToMs ? fEnd + 1 : fEnd); f++)
            {
                double r = (f - fStart) / (double)(fEnd - fStart);
                frames[f].SyncMs = msStart + (long)Math.Round((msEnd - msStart) * r);
                frames[f].SyncSource = "linear_fallback";
            }
            return;
        }

        int M = tHi - tLo + 1;
        var dp = new double[nFrames, M];
        var back = new int[nFrames, M];
        const double Inf = 1e12;
        for (int i = 0; i < nFrames; i++)
            for (int j = 0; j < M; j++)
                dp[i, j] = Inf;

        double PairCost(int fi, int ti)
        {
            var fm = frames[fStart + fi];
            var ac = timeline[tLo + ti];
            double c = 0;
            if (fm.Modal != ac.Modal) c += 40.0;
            if (fm.HasCoord && ac.X is int ax && ac.Y is int ay)
            {
                int d = Math.Abs(fm.X - ax) + Math.Abs(fm.Y - ay);
                if (d == 1) c += 1.5;
                else if (d == 2) c += 12.0;
                else if (d >= 3) c += 80.0 + d;
            }
            double r = (fi) / (double)(nFrames - 1);
            double expectedMs = msStart + (msEnd - msStart) * r;
            c += Math.Abs(ac.Ms - expectedMs) / 600.0;
            return c;
        }

        for (int j = 0; j < M; j++)
        {
            long dtStart = Math.Abs(timeline[tLo + j].Ms - msStart);
            dp[0, j] = PairCost(0, j) + dtStart / 120.0;
        }

        for (int i = 1; i < nFrames; i++)
        {
            for (int j = 0; j < M; j++)
            {
                double baseCost = PairCost(i, j);
                double best = Inf;
                int bestK = j;
                for (int k = 0; k <= j; k++)
                {
                    if (dp[i - 1, k] >= Inf) continue;
                    long gapMs = timeline[tLo + j].Ms - timeline[tLo + k].Ms;
                    // Real capture frame interval is typically ~167..350ms, penalize large backward/skipped or tiny gaps mildly
                    double stepPen = Math.Abs(gapMs - ((msEnd - msStart) / (double)(nFrames - 1))) / 450.0;
                    double cand = dp[i - 1, k] + baseCost + stepPen;
                    if (cand < best)
                    {
                        best = cand;
                        bestK = k;
                    }
                }
                dp[i, j] = best;
                back[i, j] = bestK;
            }
        }

        int curJ = M - 1;
        double bestLast = Inf;
        for (int j = 0; j < M; j++)
        {
            double endPen = Math.Abs(timeline[tLo + j].Ms - msEnd) / 120.0;
            if (dp[nFrames - 1, j] + endPen < bestLast)
            {
                bestLast = dp[nFrames - 1, j] + endPen;
                curJ = j;
            }
        }

        int[] path = new int[nFrames];
        for (int i = nFrames - 1; i >= 0; i--)
        {
            path[i] = curJ;
            curJ = back[i, curJ];
        }

        int lastIdxToWrite = fixEndToMs ? fEnd : fEnd - 1;
        for (int i = 1; i <= lastIdxToWrite - fStart; i++)
        {
            var fm = frames[fStart + i];
            var ac = timeline[tLo + path[i]];
            fm.SyncMs = Math.Clamp(ac.Ms, msStart, msEnd);
            fm.MatchedActionX = ac.X;
            fm.MatchedActionY = ac.Y;
            fm.MatchedActionModal = ac.Modal;
            fm.MatchedActionMs = ac.Ms;
            fm.SyncSource = "dp_action";
        }

        // Guarantee monotonic non-decreasing timestamps across segment
        long prevT = msStart;
        for (int f = fStart + 1; f <= lastIdxToWrite; f++)
        {
            if (frames[f].SyncMs < prevT)
                frames[f].SyncMs = prevT;
            prevT = frames[f].SyncMs;
        }
    }

    private static int FindFirstTimelineIndexAtOrAfter(List<ActionRec> timeline, long ms)
    {
        for (int i = 0; i < timeline.Count; i++)
            if (timeline[i].Ms >= ms) return i;
        return Math.Max(0, timeline.Count - 1);
    }

    private static int FindLastTimelineIndexAtOrBefore(List<ActionRec> timeline, long ms)
    {
        for (int i = timeline.Count - 1; i >= 0; i--)
            if (timeline[i].Ms <= ms) return i;
        return 0;
    }
}
