using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using OpenCvSharp;

static class HyunggaStressTest
{
    public static int Run(string? sessionPath, string? referencePhotoPath)
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("  HyunggaHunt 오프라인 6종 전수 검증 (--stress-test)");
        Console.WriteLine("==================================================");

        int totalFailures = 0;
        string? resolvedSession = ResolveSessionDir(sessionPath);
        string? resolvedRefPhoto = ResolveReferencePhoto(referencePhotoPath);

        totalFailures += RunSuite1VideoReplay(resolvedSession);
        totalFailures += RunSuite2ModalAntiKs(resolvedSession);
        totalFailures += RunRecordedRegressions();
        totalFailures += RunSuite3LootAndPopups(resolvedSession, resolvedRefPhoto);
        totalFailures += RunSuite4PhysicsSimulation(resolvedSession);
        totalFailures += RunSuite5CoreAndClipRecorder();
        totalFailures += RunSuite6FullReplayAndHuntAudit(resolvedSession);

        Console.WriteLine("==================================================");
        Console.WriteLine($"TotalFailures={totalFailures}");
        Console.WriteLine(totalFailures == 0 ? "ALL 6 SUITES PASSED" : "FAILED");
        Console.WriteLine("==================================================");
        return totalFailures == 0 ? 0 : 1;
    }

    private static int RunRecordedRegressions()
    {
        int failures = 0;
        using var vision = new HyunggaVision();
        using var monsters = new VisibleMonsterDetector();
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        void Place(string name, int x, int y)
        {
            using var stream = typeof(HyunggaStressTest).Assembly.GetManifestResourceStream($"fixtures/{name}.png")
                ?? throw new InvalidDataException(name);
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            using var crop = Cv2.ImDecode(bytes.ToArray(), ImreadModes.Color);
            frame.SetTo(Scalar.Black);
            using var roi = new Mat(frame, new Rect(x, y, crop.Width, crop.Height));
            crop.CopyTo(roi);
        }
        void Check(bool pass, string reason)
        {
            if (!pass) { failures++; Console.WriteLine($"  실패 [녹화 회귀] {reason}"); }
        }

        foreach (string wood in new[] { "floor2-wood", "floor2-wood-strip" })
        {
            Place(wood, 360, 170);
            for (int i = 0; i < 3; i++)
                Check(!vision.HasUnknownLargeOverlay(frame, MapKind.DungeonFloor, false), $"2굴 나무 바닥 팝업 오탐 {wood}");
        }
        Place("town-title-soft", 650, 4);
        using var hud = new HyunggaHud();
        MapKind town = hud.ReadMapLocation(frame).Kind;
        Check(town == MapKind.Town && !vision.HasUnknownLargeOverlay(frame, town, true), "축소된 마을 제목 및 던전 선택창");
        Check(vision.HasUnknownLargeOverlay(frame, MapKind.Unknown, true), "미확인 장소의 양피지 경고");
        Place("side-loot", 560, 300);
        var side = vision.DetectLootDrops(frame, 18, 19, 3);
        Check(side.Count == 1 && side[0].Tile == new TilePos(19, 19), "3굴 오른쪽 진호박을 발밑으로 오인");
        Place("fire-loot", 540, 280);
        Check(vision.DetectLootDrops(frame, 15, 21, 3).Any(d => d.Kind == LootKind.Hobak
            && d.Tile == new TilePos(13, 20)), "불꽃 옆 호박 누락");
        Place("empty-wall", 245, 165);
        var emptyRoom = monsters.Detect(frame, new Point(678, 700), new(9, 28), HyunggaMaps.GetFloor(5));
        Check(emptyRoom.Count == 0, $"5굴 빈 문틀 몬스터 오탐 {emptyRoom.Count}칸");
        Place("crowd", 300, 105);
        var seen = monsters.Detect(frame, new Point(623, 430), new(8, 18), HyunggaMaps.GetFloor(5));
        Check(seen.Count >= 6, $"미니맵 없는 5굴 본화면 군집 탐지 {seen.Count}칸");

        var pilot = new HyunggaPilot(new() { EngageMonsterClusters = true });
        HyunggaObservation At(long t, int f, int x, int y) =>
            new(t, true, x, y, 1, 1, new(MapKind.DungeonFloor, f, 1), false, null, "", [], 0, false);
        var start = pilot.Step(At(100, 5, 16, 6));
        var ahead = pilot.Step(At(280, 5, 16, 5));
        var stale = pilot.Step(At(410, 6, 16, 6));
        var arrived = pilot.Step(At(570, 6, 22, 27));
        Check(start.Hold == GameKey.Up && start.Tap == GameKey.Digit2 && ahead.Hold == GameKey.Up
            && stale.Hold == null && stale.Tap == null && pilot.CurrentFloor == 6 && arrived.Hold == GameKey.Up,
            "5굴 풍신보 시작·전진 유지·6굴 좌표 확인");
        pilot.Reset();
        var wall = pilot.Step(At(0, 1, 9, 10) with { VisibleMonsters = [new(14, 10)] });
        var corner = pilot.Step(At(200, 1, 5, 14) with { VisibleMonsters = [new(2, 14)] });
        Check(!wall.StatusNote.Contains("몹 무리 접근") && corner.StatusNote.Contains("몹 무리 접근"),
            "막힌 벽 너머 추격 차단 및 같은 통로의 단일 몹 유인");
        pilot.Reset();
        var dense = pilot.Step(At(0, 1, 5, 14) with { AdjacentMonsters = 3, NearbyMonsters = 5,
            VisibleMonsters = [new(5, 13), new(5, 15), new(4, 14), new(2, 14), new(2, 13)] });
        Check(dense.Hold == GameKey.Left && dense.StatusNote.Contains("몹 무리 접근"), "세 마리 인접 상태에서 구석 무리 추가 유인");
        foreach (var (floor, x, y) in new[] { (1, 24, 12), (2, 10, 11), (2, 11, 11) })
        {
            pilot.Reset();
            for (int t = 0; t <= 9500; t += 350)
                Check(pilot.Step(At(t, floor, x, y)).Hold is not null, $"임시 장애물 재탐색 {floor}굴 ({x},{y}) {t}ms");
        }
        Console.WriteLine($"  실전 장면 회귀 | 본화면 몹 {seen.Count}칸 | 실패={failures}");
        return failures;
    }

    private static string? ResolveSessionDir(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && Directory.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        string[] roots =
        [
            Path.Combine(AppContext.BaseDirectory, "recordings"),
            Path.Combine(Environment.CurrentDirectory, "bin", "publish", "HyunggaHunt-win-x64", "recordings"),
            Path.Combine(Environment.CurrentDirectory, "recordings")
        ];

        foreach (string root in roots)
        {
            if (!Directory.Exists(root))
                continue;
            string? latest = Directory.GetDirectories(root, "session_*")
                .OrderByDescending(Path.GetFileName)
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "video.avi")));
            if (latest is not null)
                return latest;
        }
        return null;
    }

    private static string? ResolveReferencePhoto(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        string[] candidates =
        [
            @"C:\Users\wldgh\.gemini\antigravity\brain\541cb84e-4bfb-41e4-916f-3e07bf44b385\.user_uploaded\media_1795848063571_984aae44.jpg"
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    // Suite 1: Replay EVERY frame of real video.avi
    private static int RunSuite1VideoReplay(string? sessionDir)
    {
        Console.WriteLine("\n[Suite 1] 실제 녹화 영상 전 프레임 리플레이 검증");
        if (sessionDir is null)
        {
            Console.WriteLine("  실패: video.avi가 포함된 세션 폴더를 찾지 못했습니다.");
            return 1;
        }

        string videoPath = Path.Combine(sessionDir, "video.avi");
        using var cap = new VideoCapture(videoPath);
        if (!cap.IsOpened())
        {
            Console.WriteLine($"  실패: video.avi 열기 실패 ({videoPath})");
            return 1;
        }

        using var hud = new HudCore();
        using var hyunggaHud = new HyunggaHud();
        using var vision = new HyunggaVision();
        using var mobDetector = new VisibleMonsterDetector();
        using var raw = new Mat();
        using var buf = new Mat();

        int frames = 0;
        int coordOk = 0;
        int unknownOverlayFp = 0;
        double minHp = 1.0;
        double minMp = 1.0;
        var seenFloors = new HashSet<int>();
        bool seenTown = false;

        int dungeonFrames = 0;
        int negativeTotalMobs = 0;

        // Verified real-video keyframes (0-based frame index from session_sync) for drop recall & F2-F10 mob coverage
        var mobSampleSet = new HashSet<int> { 50, 134, 219, 520, 620, 820, 1080, 1268, 1301, 1500, 1714, 1754, 1950, 2087, 2110, 2240, 2347 };
        int mobSampleChecked = 0;
        int mobSampleHit = 0;
        int[] dropAnchors = [43, 134, 262, 461, 1064, 1110, 1172, 1286, 1637, 2087, 2169, 2287, 2329];
        var dropAnchorHits = new bool[dropAnchors.Length];

        var sw = Stopwatch.StartNew();
        while (cap.Read(raw) && !raw.Empty())
        {
            int frameIdx0 = frames;
            frames++;
            Mat norm = WindowLocator.Normalize1080p(raw, buf);
            bool hasCoord = hud.TryReadCoordinate(norm, out int cx, out int cy);
            if (hasCoord)
                coordOk++;

            hud.ReadVitalRatios(norm, out double hp, out double mp);
            if (hp > 0 && hp < minHp) minHp = hp;
            if (mp > 0 && mp < minMp) minMp = mp;

            bool modal = hud.HasCenterParchmentDialog(norm);
            MapLocation loc = hyunggaHud.ReadMapLocation(norm);
            if (loc.Kind == MapKind.Town)
                seenTown = true;
            else if (loc.Kind == MapKind.DungeonFloor && loc.Floor is >= 1 and <= 10)
            {
                seenFloors.Add(loc.Floor);
                if (hasCoord && !modal)
                {
                    dungeonFrames++;
                    MinimapMonsterScan mscan = vision.ScanMinimapMonsters(norm, loc.Floor, cx, cy);
                    if (mscan.TotalMonsters < 0)
                        negativeTotalMobs++;

                    if (mobSampleSet.Contains(frameIdx0))
                    {
                        FloorSpec spec = HyunggaMaps.GetFloor(loc.Floor);
                        Point foot = vision.ResolvePlayerProjectionOrigin(norm, loc.Floor, cx, cy);
                        var detectedMobs = mobDetector.Detect(norm, foot, new(cx, cy), spec);
                        mobSampleChecked++;
                        if (detectedMobs.Count > 0)
                            mobSampleHit++;
                    }
                    for (int a = 0; a < dropAnchors.Length; a++)
                    {
                        if (!dropAnchorHits[a] && frameIdx0 >= dropAnchors[a] - 4 && frameIdx0 <= dropAnchors[a] + 1)
                        {
                            var drops = vision.DetectLootDrops(norm, cx, cy, loc.Floor);
                            if (drops.Count > 0)
                                dropAnchorHits[a] = true;
                        }
                    }
                }
            }

            if (vision.HasUnknownLargeOverlay(norm, loc.Kind, modal))
            {
                unknownOverlayFp++;
                if (unknownOverlayFp <= 5)
                    Console.WriteLine($"    오탐 상세: frame={frames} loc={loc} modal={modal}");
            }
        }
        sw.Stop();

        double coordRate = frames > 0 ? coordOk / (double)frames : 0;
        int dropHitCount = dropAnchorHits.Count(x => x);
        int failures = 0;
        if (frames < 500)
        {
            Console.WriteLine($"  실패: 프레임 수 부족 ({frames})");
            failures++;
        }
        if (coordRate < 0.98)
        {
            Console.WriteLine($"  실패: 좌표 인식률 저조 ({coordRate:P1}, 기대>=98%)");
            failures++;
        }
        if (minHp is < 0.35 or > 0.58 || minMp is < 0.35 or > 0.52)
        {
            Console.WriteLine($"  실패: 우측 정렬 HP/MP 최소값 이상 (minHP={minHp:P1}, minMP={minMp:P1})");
            failures++;
        }
        if (!seenTown || seenFloors.Count != 10)
        {
            Console.WriteLine($"  실패: 맵/층 인식 누락 (Town={seenTown}, Floors={seenFloors.Count}/10: [{string.Join(",", seenFloors.OrderBy(x => x))}])");
            failures++;
        }
        if (unknownOverlayFp > 0)
        {
            Console.WriteLine($"  실패: 정상 영상에서 미지 팝업 오탐 {unknownOverlayFp}건");
            failures++;
        }
        if (dungeonFrames == 0 || negativeTotalMobs > 0)
        {
            Console.WriteLine($"  실패: 미니맵 몬스터 TotalMonsters<0 발생 ({negativeTotalMobs}/{dungeonFrames})");
            failures++;
        }
        if (mobSampleChecked == 0 || mobSampleHit < mobSampleChecked - 1)
        {
            Console.WriteLine($"  실패: 실제 녹화 F2~F10 몹 샘플 재현율 부족 ({mobSampleHit}/{mobSampleChecked})");
            failures++;
        }
        if (dropHitCount < dropAnchors.Length)
        {
            Console.WriteLine($"  실패: 실제 녹화 확인 드랍 창 회수 부족 ({dropHitCount}/{dropAnchors.Length})");
            failures++;
        }

        // Also replay hunt_20261128_173254/video.avi if present (Live Test #3 regression).
        string hunt3Video = Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_173254", "video.avi");
        int hunt3Frames = 0;
        if (File.Exists(hunt3Video))
        {
            using var hcap = new VideoCapture(hunt3Video);
            vision.ResetOverlayStreak();
            int hFp = 0;
            int hNegMobs = 0;
            while (hcap.IsOpened() && hcap.Read(raw) && !raw.Empty())
            {
                hunt3Frames++;
                Mat norm = WindowLocator.Normalize1080p(raw, buf);
                bool hHasCoord = hud.TryReadCoordinate(norm, out int hx, out int hy);
                bool hModal = hud.HasCenterParchmentDialog(norm);
                MapLocation hLoc = hyunggaHud.ReadMapLocation(norm);
                if (hLoc.Kind == MapKind.DungeonFloor && hLoc.Floor > 0 && hHasCoord && !hModal)
                {
                    if (vision.ScanMinimapMonsters(norm, hLoc.Floor, hx, hy).TotalMonsters < 0)
                        hNegMobs++;
                }
                if (vision.HasUnknownLargeOverlay(norm, hLoc.Kind, hModal) && !hModal)
                    hFp++;
            }
            if (hFp > 0 || hNegMobs > 0)
            {
                Console.WriteLine($"  실패 [Live Test #3 영상 리플레이]: 프레임={hunt3Frames}, 팝업오탐={hFp}, 미니맵음수={hNegMobs}");
                failures++;
            }
        }

        Console.WriteLine($"  결과: {frames}프레임(+실전3:{hunt3Frames}) | 좌표:{coordRate:P1} | minHP={minHp:P1} minMP={minMp:P1} | 층:{seenFloors.Count}/10+Town | 팝업오탐:{unknownOverlayFp} | {sw.Elapsed.TotalSeconds:0.0}s -> {(failures == 0 ? "PASS" : "FAIL")}");
        return failures;
    }

    // Suite 2: (비었음) vs (점유중) anti-KS guarantee
    private static int RunSuite2ModalAntiKs(string? sessionDir)
    {
        Console.WriteLine("\n[Suite 2] (비었음) 전용 겹사 방지 모달 검증");
        if (sessionDir is null)
            return 1;

        string snap03 = Path.Combine(sessionDir, "snapshots", "0003_2003ms_modal.png");
        string snap53 = Path.Combine(sessionDir, "snapshots", "0053_577520ms_modal.png");
        if (!File.Exists(snap03) || !File.Exists(snap53))
        {
            Console.WriteLine("  실패: 0003/0053 모달 스냅샷이 없습니다.");
            return 1;
        }

        using var im03 = Cv2.ImDecode(File.ReadAllBytes(snap03), ImreadModes.Color);
        using var im53 = Cv2.ImDecode(File.ReadAllBytes(snap53), ImreadModes.Color);
        using var hyunggaHud = new HyunggaHud();
        int failures = 0;

        // Test A: Real 0003 (Row 0 Empty, Row 1 Occupied, Row 2 Empty) -> picks Row 0
        List<DungeonRowScan> rows03 = hyunggaHud.ScanDungeonModalRows(im03);
        ClickTarget? pick03 = hyunggaHud.TryFindEmptyDungeonRow(im03, out string sum03);
        if (rows03.Count < 3 || !rows03[0].IsEmpty || rows03[1].IsEmpty || !rows03[2].IsEmpty || pick03 is null || Math.Abs(pick03.Value.Y - 424) > 4)
        {
            Console.WriteLine($"  실패 [Test A]: {sum03}");
            failures++;
        }

        // Test B: Synthetic "Row 0 OCCUPIED + Row 1 EMPTY + Row 2 OCCUPIED" -> MUST pick Row 1 (y~451)
        using (Mat synthB = im03.Clone())
        {
            // Copy occupied row1 strip onto row0 & row2
            using var row1Occ = new Mat(im03, new Rect(605, 439, 555, 25));
            using var dst0 = new Mat(synthB, new Rect(605, 412, 555, 25));
            using var dst2 = new Mat(synthB, new Rect(605, 466, 555, 25));
            row1Occ.CopyTo(dst0);
            row1Occ.CopyTo(dst2);
            using var emptyRow0 = new Mat(im03, new Rect(605, 412, 555, 25));
            using var dst1 = new Mat(synthB, new Rect(605, 439, 555, 25));
            emptyRow0.CopyTo(dst1);

            ClickTarget? pickB = hyunggaHud.TryFindEmptyDungeonRow(synthB, out string sumB);
            if (pickB is null || Math.Abs(pickB.Value.Y - 451) > 4)
            {
                Console.WriteLine($"  실패 [Test B - 점유중 회피]: pick={pickB} | {sumB}");
                failures++;
            }
        }

        // Test C: Synthetic "ALL OCCUPIED" -> MUST return null and Pilot must scroll / wait / never click a dungeon row!
        using (Mat synthC = im03.Clone())
        {
            using var row1Occ = new Mat(im03, new Rect(605, 439, 555, 25));
            for (int k = 0; k < 3; k++)
            {
                using var dst = new Mat(synthC, new Rect(605, 412 + (k * 27), 555, 25));
                row1Occ.CopyTo(dst);
            }
            ClickTarget? pickC = hyunggaHud.TryFindEmptyDungeonRow(synthC, out string sumC);
            if (pickC is not null)
            {
                Console.WriteLine($"  실패 [Test C - 전체점유 차단]: 오선택 {pickC} | {sumC}");
                failures++;
            }
        }

        // Test D: Real 0053 (All 3 empty) -> picks Row 0
        ClickTarget? pick53 = hyunggaHud.TryFindEmptyDungeonRow(im53, out string sum53);
        if (pick53 is null || Math.Abs(pick53.Value.Y - 424) > 4)
        {
            Console.WriteLine($"  실패 [Test D]: {sum53}");
            failures++;
        }

        // Test E: Live highlighted modal snapshot (Row 0 highlighted Occupied, Row 1 Empty -> picks Row 1 y~451)
        string huntModal = Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_170304", "snapshots", "0002_470ms_modal.png");
        if (File.Exists(huntModal))
        {
            using var imHuntModal = Cv2.ImDecode(File.ReadAllBytes(huntModal), ImreadModes.Color);
            List<DungeonRowScan> huntRows = hyunggaHud.ScanDungeonModalRows(imHuntModal);
            ClickTarget? pickHunt = hyunggaHud.TryFindEmptyDungeonRow(imHuntModal, out string sumHunt);
            if (huntRows.Count < 2 || huntRows[0].IsEmpty || huntRows[0].OccupiedScore < 0.75 || !huntRows[1].IsEmpty || pickHunt is null || Math.Abs(pickHunt.Value.Y - 451) > 4)
            {
                Console.WriteLine($"  실패 [Test E - 하이라이트 점유중 판별]: pick={pickHunt} | {sumHunt}");
                failures++;
            }
        }

        // Test F: Live modal 0002 & highlighted empty row (video frame 7 in hunt_20261128_190902)
        string huntModalDir = Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_190902");
        string huntModalSnap = Path.Combine(huntModalDir, "snapshots", "0002_877ms_modal.png");
        if (File.Exists(huntModalSnap))
        {
            using var imF0 = Cv2.ImDecode(File.ReadAllBytes(huntModalSnap), ImreadModes.Color);
            ClickTarget? pickF0 = hyunggaHud.TryFindEmptyDungeonRow(imF0, out string sumF0);
            if (pickF0 is not ClickTarget p0 || p0.X != 980 || !p0.DoubleClick || Math.Abs(p0.Y - 451) > 4)
            {
                Console.WriteLine($"  실패 [Test F - 190902 모달 r1 비었음 더블클릭 위치]: pick={pickF0} | {sumF0}");
                failures++;
            }
        }
        string huntModalVid = Path.Combine(huntModalDir, "video.avi");
        if (File.Exists(huntModalVid))
        {
            using var vcap = new VideoCapture(huntModalVid);
            if (vcap.IsOpened())
            {
                vcap.Set(VideoCaptureProperties.PosFrames, 7);
                using var rawF7 = new Mat();
                using var bufF7 = new Mat();
                if (vcap.Read(rawF7) && !rawF7.Empty())
                {
                    Mat normF7 = WindowLocator.Normalize1080p(rawF7, bufF7);
                    List<DungeonRowScan> rowsF7 = hyunggaHud.ScanDungeonModalRows(normF7);
                    ClickTarget? pickF7 = hyunggaHud.TryFindEmptyDungeonRow(normF7, out string sumF7);
                    if (rowsF7.Count < 3 || rowsF7[0].IsEmpty || !rowsF7[1].IsEmpty || rowsF7[2].IsEmpty
                        || pickF7 is not ClickTarget p7 || p7.X != 980 || !p7.DoubleClick || Math.Abs(p7.Y - 451) > 4)
                    {
                        Console.WriteLine($"  실패 [Test F - 하이라이트된 비었음(r1) 인식]: pick={pickF7} | {sumF7}");
                        failures++;
                    }
                }
            }
        }

        Console.WriteLine($"  결과: Test A/B/C/D/E/F 겹사방지 100% ({failures}건 실패) -> {(failures == 0 ? "PASS" : "FAIL")}");
        return failures;
    }

    // Suite 3: Hobak/Jinhobak detection + 0 false drops on non-loot snapshots + 12 unknown popup variants
    private static int RunSuite3LootAndPopups(string? sessionDir, string? refPhotoPath)
    {
        Console.WriteLine("\n[Suite 3] 호박/진호박 탐지 및 미지 대형 팝업 12종 감도 검증");
        int failures = 0;
        using var hud = new HudCore();
        using var hyunggaHud = new HyunggaHud();
        using var vision = new HyunggaVision();

        if (refPhotoPath is not null)
        {
            using var raw = Cv2.ImDecode(File.ReadAllBytes(refPhotoPath), ImreadModes.Color);
            using var buf = new Mat();
            Mat norm = WindowLocator.Normalize1080p(raw, buf);
            hud.TryReadCoordinate(norm, out int rx, out int ry);
            MapLocation rloc = hyunggaHud.ReadMapLocation(norm);
            List<DetectedLoot> drops = vision.DetectLootDrops(norm, rx, ry);
            int greens = drops.Count(d => d.Kind == LootKind.Hobak);
            int purples = drops.Count(d => d.Kind == LootKind.Jinhobak);
            if (rloc.Kind != MapKind.DungeonFloor || rloc.Floor != 1 || greens < 2 || purples < 1)
            {
                Console.WriteLine($"  실패 [참조 스크린샷]: loc={rloc}, green={greens}, purple={purples}");
                failures++;
            }
            else
            {
                Console.WriteLine($"  참조 스크린샷(제4부여흉가1): loc={rloc}, 호박={greens}개, 진호박={purples}개 정상 탐지");
            }
        }
        else
        {
            Console.WriteLine("  주의: 참조 스크린샷 없음 — 합성 호박/진호박 테스트로 대체");
        }

        // Test live occluded Hobak screenshot (media_1795853066106_b48b225c.jpg -> 2 green occluded Hobaks!)
        string occludedShot = @"C:\Users\wldgh\.gemini\antigravity\brain\541cb84e-4bfb-41e4-916f-3e07bf44b385\.user_uploaded\media_1795853066106_b48b225c.jpg";
        if (File.Exists(occludedShot))
        {
            using var rawOcc = Cv2.ImDecode(File.ReadAllBytes(occludedShot), ImreadModes.Color);
            using var bufOcc = new Mat();
            Mat normOcc = WindowLocator.Normalize1080p(rawOcc, bufOcc);
            List<DetectedLoot> occDrops = vision.DetectLootDrops(normOcc, 10, 10);
            int occGreen = occDrops.Count(d => d.Kind == LootKind.Hobak);
            if (occGreen < 2)
            {
                Console.WriteLine($"  실패 [가려진 호박 2개 탐지]: green={occGreen}");
                failures++;
            }
            else
            {
                Console.WriteLine($"  가려진 호박 스냅샷(제2동부여흉가1): 호박={occGreen}개 정상 탐지");
            }
        }

        // Test user-uploaded occluded Jinhobak (semi-transparent wall, F2) & occluded Hobak (rock/stump, F1)
        string occludedJinhobakShot = @"C:\Users\wldgh\.gemini\antigravity\brain\541cb84e-4bfb-41e4-916f-3e07bf44b385\.user_uploaded\media_1795856689857_84dd85a4.jpg";
        if (File.Exists(occludedJinhobakShot))
        {
            using var rawJin = Cv2.ImDecode(File.ReadAllBytes(occludedJinhobakShot), ImreadModes.Color);
            using var bufJin = new Mat();
            Mat normJin = WindowLocator.Normalize1080p(rawJin, bufJin);
            hud.TryReadCoordinate(normJin, out int jx, out int jy);
            List<DetectedLoot> jinDrops = vision.DetectLootDrops(normJin, jx, jy, floor: 2);
            bool hasJin = jinDrops.Any(d => d.Kind == LootKind.Jinhobak && Math.Abs(d.Tile.X - 24) <= 1 && Math.Abs(d.Tile.Y - 18) <= 1);
            if (jinDrops.Count != 1 || !hasJin)
            {
                Console.WriteLine($"  실패 [반투명 벽 뒤 진호박 탐지]: {string.Join(",", jinDrops.Select(d => $"{d.Kind}@{d.Tile}"))}");
                failures++;
            }
            else
            {
                Console.WriteLine($"  반투명 벽 뒤 진호박(2굴): {jinDrops[0].Kind}@{jinDrops[0].Tile} 정상 탐지");
            }
        }

        string occludedStumpShot = @"C:\Users\wldgh\.gemini\antigravity\brain\541cb84e-4bfb-41e4-916f-3e07bf44b385\.user_uploaded\media_1795856706989_714a1a46.jpg";
        if (File.Exists(occludedStumpShot))
        {
            using var rawStump = Cv2.ImDecode(File.ReadAllBytes(occludedStumpShot), ImreadModes.Color);
            using var bufStump = new Mat();
            Mat normStump = WindowLocator.Normalize1080p(rawStump, bufStump);
            hud.TryReadCoordinate(normStump, out int sx, out int sy);
            List<DetectedLoot> stumpDrops = vision.DetectLootDrops(normStump, sx, sy, floor: 1);
            bool hasStumpHobak = stumpDrops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 26) <= 1 && Math.Abs(d.Tile.Y - 26) <= 1);
            if (stumpDrops.Count != 1 || !hasStumpHobak)
            {
                Console.WriteLine($"  실패 [반투명 장애물 뒤 호박 탐지]: {string.Join(",", stumpDrops.Select(d => $"{d.Kind}@{d.Tile}"))}");
                failures++;
            }
            else
            {
                Console.WriteLine($"  반투명 장애물 뒤 호박(1굴): {stumpDrops[0].Kind}@{stumpDrops[0].Tile} 정상 탐지");
            }
        }

        // Test negative snapshots (carrot cursor must NEVER trigger Hobak false positives, pink balloon 0 purple FP)
        var negPaths = new List<string>();
        if (sessionDir is not null)
        {
            negPaths.AddRange(new[]
            {
                Path.Combine(sessionDir, "snapshots", "0007_10859ms_key_Comma.png"),
                Path.Combine(sessionDir, "snapshots", "0021_193424ms_key_Digit1.png"),
                Path.Combine(sessionDir, "snapshots", "0037_347652ms_key_Digit1.png"),
                Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_170304", "snapshots", "0018_42045ms_stuck.png")
            });
        }
        foreach (string sp in negPaths)
        {
            if (!File.Exists(sp)) continue;
            using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
            hud.TryReadCoordinate(im, out int sx, out int sy);
            List<DetectedLoot> falseDrops = vision.DetectLootDrops(im, sx, sy);
            if (falseDrops.Count > 0)
            {
                Console.WriteLine($"  실패 [{Path.GetFileName(sp)} 커서/풍선 오탐]: {string.Join(",", falseDrops)}");
                failures++;
            }
        }

        // Live Test #3 snapshot regression checks (edge camera coords & minimap crimson monster detection)
        if (sessionDir is not null)
        {
            string hunt3Snaps = Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_173254", "snapshots");
            if (Directory.Exists(hunt3Snaps))
            {
                string[] f3EdgeSnaps =
                [
                    "0080_185199ms_stuck.png",
                    "0085_194133ms_stuck.png",
                    "0086_195685ms_stuck.png",
                    "0088_199667ms_stuck.png"
                ];
                foreach (string sName in f3EdgeSnaps)
                {
                    string sp = Path.Combine(hunt3Snaps, sName);
                    if (!File.Exists(sp)) continue;
                    using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
                    if (!hud.TryReadCoordinate(im, out int sx, out int sy))
                    {
                        Console.WriteLine($"  실패 [{sName}]: 좌표 인식 실패");
                        failures++;
                        continue;
                    }
                    List<DetectedLoot> f3Drops = vision.DetectLootDrops(im, sx, sy, floor: 3);
                    bool near17_1 = f3Drops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 17) <= 1 && Math.Abs(d.Tile.Y - 1) <= 1);
                    bool near17_2 = f3Drops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 17) <= 1 && Math.Abs(d.Tile.Y - 2) <= 1);
                    bool phantomRight = f3Drops.Any(d => d.Tile.X >= 25 && d.Tile.Y == 0);
                    if (!near17_1 || !near17_2 || phantomRight)
                    {
                        Console.WriteLine($"  실패 [{sName} F3 가장자리 좌표 왜곡]: {string.Join(",", f3Drops.Select(d => d.Tile))}");
                        failures++;
                    }
                }

                string f2LootSnap = Path.Combine(hunt3Snaps, "0052_108252ms_loot_try.png");
                if (File.Exists(f2LootSnap))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(f2LootSnap), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> f2Drops = vision.DetectLootDrops(im, sx, sy, floor: 2);
                    bool hasNear = f2Drops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 26) <= 1 && Math.Abs(d.Tile.Y - 20) <= 1);
                    bool hasFarG = f2Drops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 15) <= 1 && Math.Abs(d.Tile.Y - 25) <= 1);
                    bool hasFarP = f2Drops.Any(d => d.Kind == LootKind.Jinhobak && Math.Abs(d.Tile.X - 16) <= 1 && Math.Abs(d.Tile.Y - 25) <= 1);
                    if (!hasNear || !hasFarG || !hasFarP)
                    {
                        Console.WriteLine($"  실패 [0052 F2 원거리 호박/진호박 탐지]: {string.Join(",", f2Drops.Select(d => $"{d.Kind}@{d.Tile}"))}");
                        failures++;
                    }
                }

                string f2CrowdSnap = Path.Combine(hunt3Snaps, "0043_92486ms_loot_fail.png");
                if (File.Exists(f2CrowdSnap))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(f2CrowdSnap), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    MinimapMonsterScan m2 = vision.ScanMinimapMonsters(im, 2, sx, sy);
                    if (m2.NearbyMonsters < 3 || m2.TotalMonsters < 15)
                    {
                        Console.WriteLine($"  실패 [0043 F2 미니맵 몹 인식]: nearby={m2.NearbyMonsters}, total={m2.TotalMonsters}");
                        failures++;
                    }
                }

                string f3FewSnap = Path.Combine(hunt3Snaps, "0086_195685ms_stuck.png");
                if (File.Exists(f3FewSnap))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(f3FewSnap), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    MinimapMonsterScan m3 = vision.ScanMinimapMonsters(im, 3, sx, sy);
                    if (m3.TotalMonsters > 6)
                    {
                        Console.WriteLine($"  실패 [0086 F3 미니맵 몹 오탐 과다]: total={m3.TotalMonsters}");
                        failures++;
                    }
                }
            }

            // Live Test #5 snapshot regression checks (bright glow Jinhobak, wall-occluded Hobak, 0 mossy-doorway FPs)
            string hunt5Snaps = Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_181439", "snapshots");
            if (Directory.Exists(hunt5Snaps))
            {
                foreach (string jinName in new[] { "0024_68802ms_stuck.png", "0026_75004ms_stuck.png" })
                {
                    string sp = Path.Combine(hunt5Snaps, jinName);
                    if (!File.Exists(sp)) continue;
                    using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> drops = vision.DetectLootDrops(im, sx, sy, floor: 1);
                    if (!drops.Any(d => d.Kind == LootKind.Jinhobak && Math.Abs(d.Tile.X - 25) <= 1 && Math.Abs(d.Tile.Y - 26) <= 1))
                    {
                        Console.WriteLine($"  실패 [{jinName} 1굴 밝은 진호박 탐지]: {string.Join(",", drops.Select(d => $"{d.Kind}@{d.Tile}"))}");
                        failures++;
                    }
                }

                string wallHobSnap = Path.Combine(hunt5Snaps, "0056_150165ms_stuck.png");
                if (File.Exists(wallHobSnap))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(wallHobSnap), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> drops = vision.DetectLootDrops(im, sx, sy, floor: 2);
                    bool has12_8 = drops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 12) <= 1 && Math.Abs(d.Tile.Y - 8) <= 1);
                    bool has13_8 = drops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 13) <= 1 && Math.Abs(d.Tile.Y - 8) <= 1);
                    bool fakeDoor9 = drops.Any(d => d.Tile == new TilePos(13, 9) && d.Area < 250);
                    if (!has12_8 || !has13_8 || fakeDoor9)
                    {
                        Console.WriteLine($"  실패 [0056 2굴 벽 가림 호박 2개/이끼 문틀 제외]: {string.Join(",", drops.Select(d => $"{d.Kind}@{d.Tile}(a={d.Area})"))}");
                        failures++;
                    }
                }

                foreach (string cleanSnap in new[] { "0042_128101ms_stuck.png", "0031_103600ms_stuck.png" })
                {
                    string sp = Path.Combine(hunt5Snaps, cleanSnap);
                    if (!File.Exists(sp)) continue;
                    using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> falseDrops = vision.DetectLootDrops(im, sx, sy, floor: 2);
                    DetectedPinkBalloon? falsePink = vision.DetectPinkBalloon(im, sx, sy, floor: 2);
                    if (falseDrops.Count > 0 || falsePink is not null)
                    {
                        Console.WriteLine($"  실패 [{cleanSnap} 이끼/바닥/풍선 오탐]: drops={falseDrops.Count}, pink={falsePink}");
                        failures++;
                    }
                }
            }

            // Live Test #6 snapshot regression checks (pink balloon mob + 0033 Hobak + 0131 F4 south wall)
            string hunt6Snaps = Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_182821", "snapshots");
            if (Directory.Exists(hunt6Snaps))
            {
                string pinkSnap = Path.Combine(hunt6Snaps, "0007_12540ms_stuck.png");
                if (File.Exists(pinkSnap))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(pinkSnap), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    DetectedPinkBalloon? pb = vision.DetectPinkBalloon(im, sx, sy, floor: 1);
                    if (pb is null || Math.Abs(pb.Value.Tile.X - 8) > 1 || Math.Abs(pb.Value.Tile.Y - 8) > 1)
                    {
                        Console.WriteLine($"  실패 [0007 1굴 분홍풍선 몹 탐지]: pink={pb}");
                        failures++;
                    }
                    else
                    {
                        Console.WriteLine($"  분홍풍선 몹 탐지(실전6 0007): {pb.Value.Tile}(d={pb.Value.DistanceTiles},a={pb.Value.Area}) 정상 탐지");
                    }
                }

                string hobak33Snap = Path.Combine(hunt6Snaps, "0033_62485ms_loot_fail.png");
                if (File.Exists(hobak33Snap))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(hobak33Snap), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> drops = vision.DetectLootDrops(im, sx, sy, floor: 1);
                    DetectedPinkBalloon? pb = vision.DetectPinkBalloon(im, sx, sy, floor: 1);
                    bool has24_21 = drops.Any(d => d.Kind == LootKind.Hobak && Math.Abs(d.Tile.X - 24) <= 1 && Math.Abs(d.Tile.Y - 21) <= 1);
                    if (!has24_21 || pb is not null)
                    {
                        Console.WriteLine($"  실패 [0033 1굴 호박 탐지/풍선 오탐]: drops={string.Join(",", drops.Select(d => d.Tile))}, pink={pb}");
                        failures++;
                    }
                }

                string south131Snap = Path.Combine(hunt6Snaps, "0131_312334ms_stuck.png");
                if (File.Exists(south131Snap))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(south131Snap), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> drops = vision.DetectLootDrops(im, sx, sy, floor: 4);
                    DetectedPinkBalloon? pb = vision.DetectPinkBalloon(im, sx, sy, floor: 4);
                    if (drops.Count > 0 || pb is not null)
                    {
                        Console.WriteLine($"  실패 [0131 4굴 오탐]: drops={drops.Count}, pink={pb}");
                        failures++;
                    }
                }
            }

            // Live Test #8 snapshot regression checks (Floor 3 phantom Jinhobak FP elimination + user F2 full minimap radar)
            string hunt8Snaps = Path.Combine(Path.GetDirectoryName(sessionDir)!, "hunt_20261128_191758", "snapshots");
            if (Directory.Exists(hunt8Snaps))
            {
                foreach (string fpName in new[] { "0009_25996ms_loot_try.png", "0022_61228ms_loot_try.png" })
                {
                    string sp = Path.Combine(hunt8Snaps, fpName);
                    if (!File.Exists(sp)) continue;
                    using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> falseDrops = vision.DetectLootDrops(im, sx, sy, floor: 3);
                    if (falseDrops.Count > 0)
                    {
                        Console.WriteLine($"  실패 [{fpName} 3굴 허상 진호박 오탐]: {string.Join(",", falseDrops.Select(d => $"{d.Kind}@{d.Tile}(a={d.Area})"))}");
                        failures++;
                    }
                }

                string realJin12 = Path.Combine(hunt8Snaps, "0012_33936ms_loot_try.png");
                if (File.Exists(realJin12))
                {
                    using var im = Cv2.ImDecode(File.ReadAllBytes(realJin12), ImreadModes.Color);
                    hud.TryReadCoordinate(im, out int sx, out int sy);
                    List<DetectedLoot> drops = vision.DetectLootDrops(im, sx, sy, floor: 3);
                    if (!drops.Any(d => d.Kind == LootKind.Jinhobak))
                    {
                        Console.WriteLine($"  실패 [0012 3굴 실제 진호박 탐지]: drops={drops.Count}");
                        failures++;
                    }
                }
            }
        }

        // Test 12 synthetic unknown popup overlays on top of a real Floor 4 background
        using Mat baseFrame = LoadAnyDungeonBackground(sessionDir);
        var popupVariants = new (string Name, Action<Mat> Draw)[]
        {
            ("흰색 중앙 알림창", m => Cv2.Rectangle(m, new Rect(460, 250, 520, 320), new Scalar(245, 245, 245), -1)),
            ("밝은 베이지 안내창", m => Cv2.Rectangle(m, new Rect(430, 220, 560, 360), new Scalar(215, 232, 242), -1)),
            ("회색 시스템 모달", m => Cv2.Rectangle(m, new Rect(450, 240, 520, 330), new Scalar(208, 208, 208), -1)),
            ("파란 계열 공지창", m => Cv2.Rectangle(m, new Rect(420, 210, 580, 380), new Scalar(190, 120, 40), -1)),
            ("검정 연결종료 창", m => Cv2.Rectangle(m, new Rect(410, 200, 600, 400), new Scalar(14, 14, 14), -1)),
            ("던전 내 양피지(미지)", m => Cv2.Rectangle(m, new Rect(500, 220, 460, 380), new Scalar(70, 140, 195), -1)),
            ("반투명 밝은 오버레이", m =>
            {
                using var over = m.Clone();
                Cv2.Rectangle(over, new Rect(380, 190, 660, 440), new Scalar(240, 240, 240), -1);
                Cv2.AddWeighted(over, 0.85, m, 0.15, 0, m);
            }),
            ("작은 흰 입력창+테두리", m =>
            {
                Cv2.Rectangle(m, new Rect(440, 240, 540, 320), new Scalar(235, 235, 235), -1);
                Cv2.Rectangle(m, new Rect(440, 240, 540, 320), new Scalar(30, 30, 30), 3);
            }),
            ("중간 크기 어두운 상자", m => Cv2.Rectangle(m, new Rect(420, 200, 580, 390), new Scalar(22, 24, 28), -1)),
            ("크림색 중앙 대화창", m => Cv2.Rectangle(m, new Rect(430, 230, 560, 340), new Scalar(210, 238, 250), -1)),
            ("좌표가려진 대형 팝업", m => Cv2.Rectangle(m, new Rect(400, 180, 620, 440), new Scalar(228, 228, 228), -1)),
            ("전체 딤드+중앙 흰창", m =>
            {
                m.ConvertTo(m, -1, 0.25, 0);
                Cv2.Rectangle(m, new Rect(480, 260, 480, 300), new Scalar(245, 245, 245), -1);
            })
        };

        int popupHits = 0;
        foreach (var (name, draw) in popupVariants)
        {
            vision.ResetOverlayStreak();
            using Mat copy = baseFrame.Clone();
            draw(copy);
            bool hit = false;
            for (int f = 0; f < 2; f++)
            {
                if (vision.HasUnknownLargeOverlay(copy, MapKind.DungeonFloor, parchmentModalOpen: false))
                {
                    hit = true;
                    break;
                }
            }
            if (hit) popupHits++;
            else
            {
                Console.WriteLine($"  실패 [합성 팝업 미탐지]: {name}");
                failures++;
            }
        }

        Console.WriteLine($"  결과: 합성 미지 팝업 {popupHits}/{popupVariants.Length}종 탐지 -> {(failures == 0 ? "PASS" : "FAIL")}");
        return failures;
    }

    private static Mat LoadAnyDungeonBackground(string? sessionDir)
    {
        if (sessionDir is not null)
        {
            string s21 = Path.Combine(sessionDir, "snapshots", "0021_193424ms_key_Digit1.png");
            if (File.Exists(s21))
                return Cv2.ImDecode(File.ReadAllBytes(s21), ImreadModes.Color);
        }
        var m = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(48, 72, 102));
        var rng = new Random(7);
        for (int y = 45; y < 830; y += 6)
        {
            for (int x = 35; x < 1400; x += 6)
                m.Set(y, x, new Vec3b((byte)rng.Next(30, 90), (byte)rng.Next(50, 120), (byte)rng.Next(70, 150)));
        }
        return m;
    }

    // Suite 4: 100-seed x 2-loop adversarial physics simulation (2,000 floor clears!) + 10-floor wall/BFS proof
    public static int RunSuite4PhysicsSimulation(string? sessionDir)
    {
        Console.WriteLine("\n[Suite 4] 100시드 x 2회전(총 2,000개 층) SimWorld v2 적대적 시뮬레이션 + 전 층 벽/BFS 회귀 검증");
        int failures = 0;
        long totalLootPicked = 0;
        long totalLootSpawned = 0;
        long totalSustains = 0;
        int totalEmptyEnters = 0;
        long totalDashes = 0;
        long totalStaticRubs = 0;
        long totalFloorClears = 0;

        for (int seed = 1; seed <= 100; seed++)
        {
            bool adversarial = seed > 50;
            var sim = new SimWorld(seed, adversarial);
            var pilot = new HyunggaPilot(new() { EngageMonsterClusters = adversarial && seed % 2 == 1 });

            int safetyTicks = 0;
            const int maxTicks = 55000;
            while (pilot.CompletedLoops < 2 && safetyTicks < maxTicks)
            {
                safetyTicks++;
                HyunggaObservation obs = sim.Observe();
                HyunggaCommand cmd = pilot.Step(obs);
                if (cmd.PauseAndAlert)
                {
                    Console.WriteLine($"  실패 [Seed {seed}]: 예기치 않은 PauseAndAlert ({cmd.AlertReason})");
                    failures++;
                    break;
                }
                sim.Advance(cmd, dtMs: 80);

                if (sim.EnteredOccupiedDungeon)
                {
                    Console.WriteLine($"  실패 [Seed {seed}]: 점유중 던전 입장(겹사) 발생!");
                    failures++;
                    break;
                }
                if (sim.EnteredBackPortal)
                {
                    Console.WriteLine($"  실패 [Seed {seed}]: 역주행 포탈 진입 발생 (Floor {sim.Floor})!");
                    failures++;
                    break;
                }
                if (sim.Hp <= 0)
                {
                    Console.WriteLine($"  실패 [Seed {seed}]: 체력 고갈 사망!");
                    failures++;
                    break;
                }
            }

            if (pilot.CompletedLoops < 2)
            {
                Console.WriteLine($"  실패 [Seed {seed}]: 2회전 완주 실패 (loops={pilot.CompletedLoops}, phase={pilot.Phase}, floor={sim.Floor}, pos=({sim.X},{sim.Y}))");
                failures++;
            }

            totalLootPicked += sim.LootCollected;
            totalLootSpawned += sim.ReachableLootSpawned;
            totalSustains += pilot.SustainsTriggered;
            totalEmptyEnters += pilot.EmptyDungeonsEntered;
            totalDashes += pilot.DashesTriggered;
            totalStaticRubs += sim.StaticWallRubTicks;
            totalFloorClears += sim.FloorsCleared;

            if (seed <= 20)
            {
                // Verify immediate 1-tick popup halt and 5s HUD-loss halt
                HyunggaCommand popCmd = pilot.Step(sim.Observe(forceOverlay: true));
                if (!popCmd.PauseAndAlert || popCmd.Hold is not null)
                {
                    Console.WriteLine($"  실패 [Seed {seed}]: UnknownOverlay 1틱 즉시 정지 실패");
                    failures++;
                }
                pilot.Reset();
                bool hudHalted = false;
                for (long t = 0; t <= 5200; t += 100)
                {
                    HyunggaCommand hc = pilot.Step(new HyunggaObservation(t, false, 0, 0, 0, 0, new(MapKind.Unknown), false, null, "", [], 0, false));
                    if (hc.PauseAndAlert)
                    {
                        hudHalted = true;
                        break;
                    }
                }
                if (!hudHalted)
                {
                    Console.WriteLine($"  실패 [Seed {seed}]: 5초 HUD 소실 정지 실패");
                    failures++;
                }
            }
        }

        double lootRate = totalLootSpawned > 0 ? totalLootPicked / (double)totalLootSpawned : 0;
        if (totalStaticRubs > 0)
        {
            Console.WriteLine($"  실패 [정적 벽 비비기 0건 기준 위반]: StaticWallRubTicks={totalStaticRubs}");
            failures++;
        }
        if (totalFloorClears < 2000 || lootRate < 0.99 || totalEmptyEnters < 200)
        {
            Console.WriteLine($"  실패 [SimWorld v2 정량 기준 미달]: clears={totalFloorClears}/2000, loot={totalLootPicked}/{totalLootSpawned} ({lootRate:P2}), enters={totalEmptyEnters}, sustains={totalSustains}, dash={totalDashes}");
            failures++;
        }

        // Verify map table integrity across ALL 10 FLOORS: walls, waypoints, AvoidPortal, and full BFS reachability!
        Dictionary<int, HashSet<TilePos>> walkedByFloor = LoadWalkedCoordsFromActions(sessionDir);
        for (int fl = 1; fl <= HyunggaMaps.MaxFloor; fl++)
        {
            FloorSpec spec = HyunggaMaps.GetFloor(fl);
            if (spec.StaticBlockedRects.Length < 2)
            {
                Console.WriteLine($"  실패 [벽 테이블 누락]: Floor {fl} StaticBlockedRects={spec.StaticBlockedRects.Length}");
                failures++;
            }
            if (fl == 1 && (spec.ExitPortal != new TilePos(11, 24) || spec.ExitStepKey != GameKey.Up))
            {
                Console.WriteLine($"  실패 [1굴 출구 좌표]: {spec.ExitPortal} {spec.ExitStepKey}");
                failures++;
            }
            foreach (TileRect rect in spec.StaticBlockedRects)
            {
                if (rect.Contains(spec.Spawn) || rect.Contains(spec.ExitPortal) || spec.SweepWaypoints.Any(rect.Contains))
                {
                    Console.WriteLine($"  실패 [StaticBlockedRect 겹침]: Floor {fl} rect={rect}");
                    failures++;
                }
                if (walkedByFloor.TryGetValue(fl, out var wset) && wset.Any(rect.Contains))
                {
                    Console.WriteLine($"  실패 [실제 보행 좌표와 벽 겹침]: Floor {fl} rect={rect} walked={wset.First(rect.Contains)}");
                    failures++;
                }
            }
            if (spec.AvoidPortal is TilePos av && (av == spec.Spawn || av == spec.ExitPortal || spec.SweepWaypoints.Contains(av)))
            {
                Console.WriteLine($"  실패 [AvoidPortal 겹침]: Floor {fl} avoid={av}");
                failures++;
            }
            TilePos prev = spec.Spawn;
            foreach (TilePos wp in spec.SweepWaypoints)
            {
                if (!HasBfsPath(spec, prev, wp))
                {
                    Console.WriteLine($"  실패 [BFS 경로 단절]: Floor {fl} {prev}->{wp}");
                    failures++;
                    break;
                }
                prev = wp;
            }
        }

        // Targeted regression test 1: Stale-coord Floor 2->3 transition must hold instead of jumping wp or walking into AvoidPortal (21,15)
        {
            var p = new HyunggaPilot();
            p.Step(new HyunggaObservation(0, true, 23, 2, 1.0, 0.9, new(MapKind.DungeonFloor, 2, 1.0), false, null, "", [], 0, false, 10));
            p.Step(new HyunggaObservation(100, true, 23, 0, 1.0, 0.9, new(MapKind.DungeonFloor, 2, 1.0), false, null, "", [], 0, false, 10));
            HyunggaCommand staleCmd = p.Step(new HyunggaObservation(200, true, 23, 0, 1.0, 0.9, new(MapKind.DungeonFloor, 3, 1.0), false, null, "", [], 0, false, 20));
            HyunggaCommand loadedCmd = p.Step(new HyunggaObservation(300, true, 21, 16, 1.0, 0.9, new(MapKind.DungeonFloor, 3, 1.0), false, null, "", [], 0, false, 20));
            if (staleCmd.Hold is not null || loadedCmd.Hold == GameKey.Up || p.CurrentWaypointIndex != 0)
            {
                Console.WriteLine($"  실패 [2->3굴 전환 스테일 좌표 가드]: stale={staleCmd.Hold}, loaded={loadedCmd.Hold}, wp={p.CurrentWaypointIndex}");
                failures++;
            }
        }

        // Targeted regression test 2: Cluster Engage -> One-hit Kill -> Loot Drop Pickup
        {
            var cp = new HyunggaPilot(new HyunggaPilotOptions { EngageMonsterClusters = true });
            int px = 5, py = 12;
            TilePos clusterTile = new(9, 12);
            int clusterMobs = 4;
            bool dropSpawned = false;
            bool dropPicked = false;
            bool steeredTowardCluster = false;
            bool reachedPack = false;
            for (long ms = 0; ms <= 8000; ms += 80)
            {
                int distToCluster = Math.Abs(px - clusterTile.X) + Math.Abs(py - clusterTile.Y);
                int adj = distToCluster <= 2 ? clusterMobs : 0;
                IReadOnlyList<DetectedLoot> drops = (dropSpawned && !dropPicked)
                    ? [new DetectedLoot(LootKind.Hobak, clusterTile, 700, 400, distToCluster, 120)]
                    : [];
                var cobs = new HyunggaObservation(
                    ms, true, px, py, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "",
                    drops, clusterMobs, false, Math.Max(8, clusterMobs + 5),
                    clusterMobs >= 3 ? clusterTile : null, clusterMobs >= 3 ? clusterMobs : 0, adj);
                HyunggaCommand ccmd = cp.Step(cobs);
                if (ccmd.StatusNote.Contains("몹 무리 접근")) steeredTowardCluster = true;
                if (distToCluster <= 2 && ccmd.Hold is not null)
                {
                    reachedPack = true;
                    clusterMobs = 0;
                }
                if (clusterMobs == 0 && !dropSpawned) dropSpawned = true;
                if (ccmd.Tap == GameKey.Comma && px == clusterTile.X && py == clusterTile.Y)
                {
                    dropPicked = true;
                    break;
                }
                if (ccmd.Hold is GameKey mk)
                {
                    px += mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0;
                    py += mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0;
                }
            }
            if (!steeredTowardCluster || !reachedPack || !dropPicked)
            {
                Console.WriteLine($"  실패 [몹 무리 추적+이동 중 처치+루팅]: steer={steeredTowardCluster}, reach={reachedPack}, pick={dropPicked}");
                failures++;
            }
        }

        // Targeted regression test 3: Snappy 380ms obstacle detour vs 550ms adjacent-mob patience
        {
            var rockPilot = new HyunggaPilot();
            for (long ms = 0; ms <= 450; ms += 50)
                rockPilot.Step(new HyunggaObservation(ms, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 1, false, 10, null, 0, AdjacentMonsters: 0));
            var adjMobPilot = new HyunggaPilot();
            for (long ms = 0; ms <= 400; ms += 50)
                adjMobPilot.Step(new HyunggaObservation(ms, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 2, false, 10, null, 0, AdjacentMonsters: 2));
            if (rockPilot.StuckDetoursTriggered == 0 || adjMobPilot.StuckDetoursTriggered != 0)
            {
                Console.WriteLine($"  실패 [장애물 380ms 우회 vs 인접몹 550ms 대기]: rockDetours={rockPilot.StuckDetoursTriggered}, mobDetours={adjMobPilot.StuckDetoursTriggered}");
                failures++;
            }
        }

        // Targeted regression test 4: Anti-Yo-Yo mid-range loot occlusion (drop at dist=5 briefly hidden for 400ms must keep walking Right!)
        {
            var yoyoPilot = new HyunggaPilot();
            int yx = 18, yy = 22;
            TilePos lootTile = new(23, 22);
            bool bouncedBack = false;
            bool arrivedLoot = false;
            for (int tick = 0; tick < 25; tick++)
            {
                long ms = tick * 80L;
                bool occludedBySpell = tick is >= 2 and <= 6; // 400ms hidden mid-approach!
                IReadOnlyList<DetectedLoot> drops = occludedBySpell
                    ? []
                    : [new DetectedLoot(LootKind.Hobak, lootTile, 950, 420, Math.Abs(lootTile.X - yx), 180)];
                HyunggaCommand cmd = yoyoPilot.Step(new HyunggaObservation(ms, true, yx, yy, 1.0, 0.9, new(MapKind.DungeonFloor, 2, 1.0), false, null, "", drops, 0, false, 10));
                if (cmd.Hold == GameKey.Left)
                    bouncedBack = true;
                if (cmd.Tap == GameKey.Comma && yx == lootTile.X && yy == lootTile.Y)
                {
                    arrivedLoot = true;
                    break;
                }
                if (cmd.Hold is GameKey mk)
                {
                    yx += mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0;
                    yy += mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0;
                }
            }
            if (bouncedBack || !arrivedLoot)
            {
                Console.WriteLine($"  실패 [원거리 루팅 순간 가림 와리가리 방지]: bounce={bouncedBack}, arrived={arrivedLoot}");
                failures++;
            }
        }

        // Targeted regression test 5: Adjacent Back-to-Back Loot Pickup (picking (13,9) must NEVER blacklist (13,8)!)
        {
            var adjPilot = new HyunggaPilot();
            int ax = 13, ay = 10;
            var remaining = new List<TilePos> { new(13, 9), new(13, 8) };
            for (long ms = 0; ms <= 1500 && remaining.Count > 0; ms += 60)
            {
                List<DetectedLoot> drops = remaining
                    .Select(t => new DetectedLoot(LootKind.Hobak, t, 730, 380, Math.Abs(t.X - ax) + Math.Abs(t.Y - ay), 200))
                    .ToList();
                HyunggaCommand cmd = adjPilot.Step(new HyunggaObservation(ms, true, ax, ay, 1.0, 0.9, new(MapKind.DungeonFloor, 2, 1.0), false, null, "", drops, 0, false, 10));
                if (cmd.Tap == GameKey.Comma)
                    remaining.Remove(new TilePos(ax, ay));
                if (cmd.Hold is GameKey mk)
                {
                    ax += mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0;
                    ay += mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0;
                }
            }
            if (remaining.Count > 0)
            {
                Console.WriteLine($"  실패 [인접 연속 호박 줍기(3x3 블랙리스트 버그)]: 미회수={string.Join(",", remaining)}");
                failures++;
            }
        }

        // Targeted regression test 6: One-way DownBlockedTiles (must NOT press Down onto (24,22), must enter from side/bottom!)
        {
            var owPilot = new HyunggaPilot();
            int ox = 24, oy = 21;
            bool triedDownOntoStone = false;
            bool pickedStoneHobak = false;
            for (long ms = 0; ms <= 3000; ms += 80)
            {
                var stoneDrop = new TilePos(24, 22);
                IReadOnlyList<DetectedLoot> drops = pickedStoneHobak
                    ? []
                    : [new DetectedLoot(LootKind.Hobak, stoneDrop, 730, 480, Math.Abs(stoneDrop.X - ox) + Math.Abs(stoneDrop.Y - oy), 200)];
                HyunggaCommand cmd = owPilot.Step(new HyunggaObservation(ms, true, ox, oy, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", drops, 0, false, 10));
                if (ox == 24 && oy == 21 && cmd.Hold == GameKey.Down)
                    triedDownOntoStone = true;
                if (cmd.Tap == GameKey.Comma && ox == 24 && oy == 22)
                {
                    pickedStoneHobak = true;
                    break;
                }
                if (cmd.Hold is GameKey mk)
                {
                    int nx = ox + (mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0);
                    int ny = oy + (mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0);
                    bool downBlocked = mk == GameKey.Down && HyunggaMaps.GetFloor(1).IsDownBlocked(new TilePos(nx, ny));
                    if (!downBlocked && !HyunggaMaps.GetFloor(1).StaticBlockedRects.Any(r => r.Contains(new TilePos(nx, ny))))
                    {
                        ox = nx;
                        oy = ny;
                    }
                }
            }
            if (triedDownOntoStone || !pickedStoneHobak)
            {
                Console.WriteLine($"  실패 [1굴 아래차단 장애물(24,22) 우회 루팅]: triedDown={triedDownOntoStone}, picked={pickedStoneHobak}, pos=({ox},{oy})");
                failures++;
            }
        }

        // Targeted regression test 7 & 8: Floor 5 (9,28) Spawn Up escape + Accidental 5->4 Backward Transition + F4 South Exterior Wall
        {
            var f5Pilot = new HyunggaPilot();
            HyunggaCommand escCmd = f5Pilot.Step(new HyunggaObservation(0, true, 9, 28, 1.0, 0.9, new(MapKind.DungeonFloor, 5, 1.0), false, null, "", [], 0, false, 10));
            if (escCmd.Hold != GameKey.Up)
            {
                Console.WriteLine($"  실패 [5굴 스폰(9,28) 즉시 위쪽 이탈]: hold={escCmd.Hold}, note={escCmd.StatusNote}");
                failures++;
            }
            // Simulate accidental 5->4 backward bounce at (6,3) (near ExitPortal (5,2)): MUST NOT reset wp=0!
            f5Pilot.Step(new HyunggaObservation(100, true, 6, 3, 1.0, 0.9, new(MapKind.DungeonFloor, 4, 1.0), false, null, "", [], 0, false, 10));
            HyunggaCommand backCmd = f5Pilot.Step(new HyunggaObservation(200, true, 6, 3, 1.0, 0.9, new(MapKind.DungeonFloor, 4, 1.0), false, null, "", [], 0, false, 10));
            if (f5Pilot.CurrentWaypointIndex < 10 || backCmd.Hold == GameKey.Down)
            {
                Console.WriteLine($"  실패 [5->4 역행시 웨이포인트 복귀]: wp={f5Pilot.CurrentWaypointIndex}, hold={backCmd.Hold}, note={backCmd.StatusNote}");
                failures++;
            }
            // Verify F4 (9,27) -> (17,23) cannot tunnel along y=28 (must go Up through y=14..15 doorway!)
            var f4WallPilot = new HyunggaPilot();
            f4WallPilot.Step(new HyunggaObservation(0, true, 9, 27, 1.0, 0.9, new(MapKind.DungeonFloor, 4, 1.0), false, null, "", [new DetectedLoot(LootKind.Hobak, new(17, 23), 700, 400, 12, 200)], 0, false, 10));
            HyunggaCommand f4Cmd = f4WallPilot.Step(new HyunggaObservation(80, true, 9, 27, 1.0, 0.9, new(MapKind.DungeonFloor, 4, 1.0), false, null, "", [new DetectedLoot(LootKind.Hobak, new(17, 23), 700, 400, 12, 200)], 0, false, 10));
            if (f4Cmd.Hold == GameKey.Down)
            {
                Console.WriteLine($"  실패 [4굴 남쪽 외벽 유령터널 차단]: (9,27)에서 Down 지시");
                failures++;
            }
        }

        // Targeted regression test 9: 0033 Loot failure blacklist isolation ((24,22) fails -> (24,21) must STILL be picked up!)
        {
            var isoPilot = new HyunggaPilot();
            // Exhaust effort on unreachable phantom tile (24,22) while standing at (21,25)
            long t = 0;
            for (; t <= 6200; t += 150)
                isoPilot.Step(new HyunggaObservation(t, true, 21, 25, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [new DetectedLoot(LootKind.Hobak, new(24, 22), 700, 400, 6, 120)], 0, false, 10));
            // Now real Hobak is seen at (24,21): MUST immediately lock & approach!
            HyunggaCommand isoCmd = isoPilot.Step(new HyunggaObservation(t + 100, true, 22, 25, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [new DetectedLoot(LootKind.Hobak, new(24, 21), 700, 400, 6, 140)], 0, false, 10));
            if (isoPilot.Phase != PilotPhase.LootPickup || !isoCmd.StatusNote.Contains("Hobak"))
            {
                Console.WriteLine($"  실패 [0033 블랙리스트 인접 타일 오염 방지]: phase={isoPilot.Phase}, note={isoCmd.StatusNote}");
                failures++;
            }
        }

        // Targeted regression test 10: Pink Balloon Chase -> Face -> Space Attack
        {
            var pinkPilot = new HyunggaPilot();
            int bx = 9, by = 13;
            var balloonTile = new TilePos(12, 13);
            for (long ms = 0; ms <= 1500 && pinkPilot.PinkBalloonHitsAttempted == 0; ms += 80)
            {
                int d = Math.Abs(balloonTile.X - bx) + Math.Abs(balloonTile.Y - by);
                var pb = new DetectedPinkBalloon(balloonTile, 850, 400, d, 640);
                HyunggaCommand cmd = pinkPilot.Step(new HyunggaObservation(ms, true, bx, by, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 1, false, 10, PinkBalloon: pb));
                if (cmd.Hold is GameKey mk)
                {
                    bx += mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0;
                    by += mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0;
                }
            }
            if (pinkPilot.PinkBalloonHitsAttempted < 1)
            {
                Console.WriteLine($"  실패 [분홍풍선 몹 추격+조준+스페이스 타격]: hits={pinkPilot.PinkBalloonHitsAttempted}, pos=({bx},{by})");
                failures++;
            }
        }

        // Targeted regression test 11: Moving one-hit combat (when EngageMonsterClusters enabled) & Default Floor 1 Sweep (never rubs cliff (3,17))
        {
            var mobPilot = new HyunggaPilot(new HyunggaPilotOptions { EngageMonsterClusters = true });
            mobPilot.Step(new HyunggaObservation(0, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 3, false, 12, AdjacentMonsters: 3));
            HyunggaCommand holdCmd = mobPilot.Step(new HyunggaObservation(300, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 3, false, 12, AdjacentMonsters: 3));
            HyunggaCommand waitCmd = mobPilot.Step(new HyunggaObservation(450, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 1, false, 10, AdjacentMonsters: 1));
            if (holdCmd.Hold is null || waitCmd.Hold is null)
            {
                Console.WriteLine($"  실패 [한방 사냥 중 연속 이동]: hold={holdCmd.StatusNote}, wait={waitCmd.StatusNote}");
                failures++;
            }

            // Default live runner options: must ignore minimap fields and cleanly follow Floor 1 waypoint Right from (1,13)
            var defaultPilot = new HyunggaPilot();
            HyunggaCommand f1Cmd = defaultPilot.Step(new HyunggaObservation(0, true, 1, 13, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, false, -1, null, 0, 0, null));
            if (f1Cmd.Hold != GameKey.Right || !f1Cmd.StatusNote.Contains("순회"))
            {
                Console.WriteLine($"  실패 [미니맵 철회 기본 순회 1굴]: hold={f1Cmd.Hold}, note={f1Cmd.StatusNote}");
                failures++;
            }
        }

        // Verify early-exit skip jumps safely to ExitApproachIndex (doorway approach, not behind building walls!)
        var earlyPilot = new HyunggaPilot();
        FloorSpec f1 = HyunggaMaps.GetFloor(1);
        for (int i = 0; i < 4; i++)
        {
            TilePos wp = f1.SweepWaypoints[i];
            earlyPilot.Step(new HyunggaObservation(i * 100L, true, wp.X, wp.Y, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, false, TotalFloorMonsters: 12));
        }
        TilePos cur = f1.SweepWaypoints[3];
        HyunggaCommand beforeSkip = earlyPilot.Step(new HyunggaObservation(1000, true, cur.X, cur.Y, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, false, TotalFloorMonsters: 2));
        HyunggaCommand afterSkip = earlyPilot.Step(new HyunggaObservation(2600, true, cur.X, cur.Y, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, false, TotalFloorMonsters: 2));
        string approachLabel = $"{f1.ExitApproachIndex + 1}/{f1.SweepWaypoints.Length}";
        if (earlyPilot.EarlyExitsTriggered < 1 || beforeSkip.StatusNote.Contains(approachLabel) || !afterSkip.StatusNote.Contains(approachLabel))
        {
            Console.WriteLine($"  실패 [조기 다음굴 스킵]: count={earlyPilot.EarlyExitsTriggered}, before={beforeSkip.StatusNote}, after={afterSkip.StatusNote}");
            failures++;
        }

        // Verify 바람의나라 vertical-only tree obstacle + 2-tile sprite occlusion committed looting!
        // Loot is at (10,10); moving Up from (10,11) or Down from (10,9) is blocked by a tree,
        // AND standing at (10,11) hides the loot behind the tall player sprite (drops == []).
        // Side entry (11,10)->Left and (9,10)->Right are open!
        {
            var treePilot = new HyunggaPilot();
            int px = 10, py = 13;
            bool pickedTreeLoot = false;
            long ms = 0;
            for (int tick = 0; tick < 120; tick++, ms += 80)
            {
                bool occluded = (px == 10 && (py == 11 || py == 12));
                IReadOnlyList<DetectedLoot> treeDrops = (pickedTreeLoot || occluded)
                    ? []
                    : [new DetectedLoot(LootKind.Hobak, new(10, 10), 700, 350, Math.Abs(10 - px) + Math.Abs(10 - py), 100)];
                var tobs = new HyunggaObservation(ms, true, px, py, 1.0, 0.9, new(MapKind.DungeonFloor, 2, 1.0), false, null, "", treeDrops, 0, false, 10);
                HyunggaCommand tcmd = treePilot.Step(tobs);
                if (tcmd.Tap == GameKey.Comma && px == 10 && py == 10)
                {
                    pickedTreeLoot = true;
                    break;
                }
                GameKey? mv = tcmd.Hold ?? (tcmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? tcmd.Tap : null);
                if (mv is GameKey mk)
                {
                    int nx = px + (mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0);
                    int ny = py + (mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0);
                    bool verticalBlocked = (px == 10 && py == 11 && mk == GameKey.Up) || (px == 10 && py == 9 && mk == GameKey.Down);
                    if (!verticalBlocked && nx is >= 1 and <= 28 && ny is >= 0 and <= 30)
                    {
                        px = nx;
                        py = ny;
                    }
                }
            }
            if (!pickedTreeLoot)
            {
                Console.WriteLine($"  실패 [나무 수직차단 + 2타일 가림 루팅 단위]: 최종위치=({px},{py}), phase={treePilot.Phase}");
                failures++;
            }
        }

        // Verify adversarial edge cases: 5-tick stale coords, 3-mob F5 blockade, 5 stacked drops, 2.5s coord drop recovery
        failures += RunAdversarialEdgeScenarios();

        Console.WriteLine($"  결과: 100시드 x 2회전 ({totalFloorClears}층) | 빈방입장={totalEmptyEnters} | 회수호박={totalLootPicked}/{totalLootSpawned} ({lootRate:P2}) | 정적벽비빔={totalStaticRubs} | 공력={totalSustains} | 실패={failures} -> {(failures == 0 ? "PASS" : "FAIL")}");
        return failures;
    }

    private static int RunAdversarialEdgeScenarios()
    {
        int failures = 0;
        // A. 5-tick stale coords on F9->F10 transition (including momentary AvoidPortal (16,6) overshoot)
        {
            var p = new HyunggaPilot();
            p.Step(new HyunggaObservation(0, true, 20, 2, 1.0, 0.9, new(MapKind.DungeonFloor, 9, 1.0), false, null, "", [], 0, false, 10));
            p.Step(new HyunggaObservation(100, true, 20, 1, 1.0, 0.9, new(MapKind.DungeonFloor, 9, 1.0), false, null, "", [], 0, false, 10));
            bool heldSafely = true;
            for (long t = 200; t <= 520; t += 80)
            {
                var c = p.Step(new HyunggaObservation(t, true, 20, 1, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
                if (c.Hold is not null) heldSafely = false;
            }
            var escapeAvoid = p.Step(new HyunggaObservation(600, true, 16, 6, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
            var settled = p.Step(new HyunggaObservation(760, true, 16, 7, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
            if (!heldSafely || escapeAvoid.Hold != GameKey.Down || settled.Hold is null)
            {
                Console.WriteLine($"  실패 [5틱 스테일 좌표 + 10굴 역주행 회피]: heldSafely={heldSafely}, escape={escapeAvoid.Hold}, settled={settled.Hold}");
                failures++;
            }
        }
        // B. 3-mob F5 exit doorway blockade at (16,6)->(16,5) -> clears and never pulls Down
        {
            var p = new HyunggaPilot();
            for (int t = 0; t <= 200; t += 100)
                p.Step(new HyunggaObservation(t, true, 16, 7, 1.0, 0.9, new(MapKind.DungeonFloor, 5, 1.0), false, null, "", [], 3, false, 12));
            var atPortal = p.Step(new HyunggaObservation(300, true, 16, 6, 1.0, 0.9, new(MapKind.DungeonFloor, 5, 1.0), false, null, "", [], 3, false, 12,
                VisibleMonsters: [new(16, 5), new(15, 5), new(17, 5)]));
            var blockedInside = p.Step(new HyunggaObservation(500, true, 16, 5, 1.0, 0.9, new(MapKind.DungeonFloor, 5, 1.0), false, null, "", [], 3, false, 12,
                VisibleMonsters: [new(16, 4), new(15, 4), new(17, 4)]));
            if (atPortal.Hold != GameKey.Up || blockedInside.Hold != GameKey.Up)
            {
                Console.WriteLine($"  실패 [5굴 출구 3몹 봉쇄 중 역주행 금지]: atPortal={atPortal.Hold}, inside={blockedInside.Hold}");
                failures++;
            }
        }
        // C. 5 stacked/adjacent drops (3 Hobak + 2 Jinhobak) on F4 -> collects all 5
        {
            var p = new HyunggaPilot();
            int px = 15, py = 20;
            var stack = new List<(TilePos Pos, LootKind Kind)>
            {
                (new(15, 19), LootKind.Hobak),
                (new(15, 19), LootKind.Jinhobak),
                (new(16, 19), LootKind.Hobak),
                (new(14, 20), LootKind.Jinhobak),
                (new(15, 18), LootKind.Hobak)
            };
            long t = 0;
            for (int tick = 0; tick < 180 && stack.Count > 0; tick++, t += 80)
            {
                var seen = stack.Select(s => new DetectedLoot(s.Kind, s.Pos, 700, 400, Math.Abs(s.Pos.X - px) + Math.Abs(s.Pos.Y - py), 200))
                    .GroupBy(d => d.Tile)
                    .Select(g => g.First())
                    .ToList();
                var obs = new HyunggaObservation(t, true, px, py, 1.0, 0.9, new(MapKind.DungeonFloor, 4, 1.0), false, null, "", seen, 1, false, 10);
                var cmd = p.Step(obs);
                if (cmd.Tap == GameKey.Comma)
                {
                    int idx = stack.FindIndex(s => s.Pos == new TilePos(px, py));
                    if (idx >= 0) stack.RemoveAt(idx);
                }
                if (cmd.Hold is GameKey mk)
                {
                    px += mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0;
                    py += mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0;
                }
            }
            if (stack.Count > 0)
            {
                Console.WriteLine($"  실패 [인접 5중첩 드랍 전부 줍기]: 잔여={stack.Count}");
                failures++;
            }
        }
        // D. 2.5s temporary HUD coord blackout recovers cleanly without halting
        {
            var p = new HyunggaPilot();
            bool prematureHalt = false;
            for (long t = 0; t <= 2400; t += 100)
            {
                var c = p.Step(new HyunggaObservation(t, false, 0, 0, 1.0, 0.9, new(MapKind.DungeonFloor, 3, 1.0), false, null, "", [], 0, false, 8));
                if (c.PauseAndAlert) prematureHalt = true;
            }
            var recovered = p.Step(new HyunggaObservation(2500, true, 15, 18, 1.0, 0.9, new(MapKind.DungeonFloor, 3, 1.0), false, null, "", [], 0, false, 8));
            if (prematureHalt || recovered.PauseAndAlert || recovered.Hold is null)
            {
                Console.WriteLine($"  실패 [2.5초 좌표 유실 후 정상 복귀]: prematureHalt={prematureHalt}, recPause={recovered.PauseAndAlert}, hold={recovered.Hold}");
                failures++;
            }
        }
        return failures;
    }

    private static Dictionary<int, HashSet<TilePos>> LoadWalkedCoordsFromActions(string? sessionDir)
    {
        var result = new Dictionary<int, HashSet<TilePos>>();
        if (sessionDir is null)
            return result;
        string actPath = Path.Combine(sessionDir, "actions.jsonl");
        if (!File.Exists(actPath))
            return result;

        var segs = new List<(long T0, long T1, List<TilePos> Pts)>();
        var curPts = new List<TilePos>();
        long curT0 = 0, curT1 = 0;
        TilePos? prev = null;

        foreach (string line in File.ReadLines(actPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("x", out JsonElement xEl) || !root.TryGetProperty("y", out JsonElement yEl)) continue;
            if (xEl.ValueKind != System.Text.Json.JsonValueKind.Number || yEl.ValueKind != System.Text.Json.JsonValueKind.Number) continue;
            int x = xEl.GetInt32();
            int y = yEl.GetInt32();
            long ms = root.TryGetProperty("ms", out JsonElement msEl) ? msEl.GetInt64() : 0;
            var pos = new TilePos(x, y);
            if (prev is TilePos p && p.ManhattanTo(pos) >= 8 && curPts.Count > 0)
            {
                segs.Add((curT0, curT1, curPts));
                curPts = [];
            }
            if (curPts.Count == 0)
                curT0 = ms;
            curT1 = ms;
            curPts.Add(pos);
            prev = pos;
        }
        if (curPts.Count > 0)
            segs.Add((curT0, curT1, curPts));

        int floor = 0;
        foreach (var (t0, t1, pts) in segs)
        {
            if (pts[0].X >= 50 || pts[0].Y >= 50) continue;
            if (t1 - t0 > 10_000 && floor < HyunggaMaps.MaxFloor)
            {
                floor++;
                result[floor] = new HashSet<TilePos>(pts);
            }
        }
        return result;
    }

    private static bool HasBfsPath(FloorSpec spec, TilePos from, TilePos to, Func<TilePos, int, bool>? blocked = null)
    {
        if (from == to) return true;
        var visited = new HashSet<TilePos> { from };
        var queue = new Queue<TilePos>();
        queue.Enqueue(from);
        (int Dx, int Dy)[] dirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];
        while (queue.Count > 0)
        {
            TilePos cur = queue.Dequeue();
            foreach (var (dx, dy) in dirs)
            {
                var next = new TilePos(cur.X + dx, cur.Y + dy);
                if (next.X < 0 || next.X > spec.MaxX || next.Y < 0 || next.Y > spec.MaxY || blocked?.Invoke(next, dy) == true) continue;
                if (spec.AvoidPortal is TilePos av && next == av) continue;
                if (dy == 1 && spec.IsDownBlocked(next)) continue;
                if (next != to && spec.StaticBlockedRects.Any(r => r.Contains(next))) continue;
                if (next == to) return true;
                if (visited.Add(next))
                    queue.Enqueue(next);
            }
        }
        return false;
    }

    // Suite 5: Core modules + ModalClipRecorder stress check
    private static int RunSuite5CoreAndClipRecorder()
    {
        Console.WriteLine("\n[Suite 5] 코어 & ModalClipRecorder 통합 검증");
        int failures = 0;

        string clipDir = Path.Combine(Path.GetTempPath(), "hyungga-clip-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var synth = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(30, 30, 30)))
            using (var recorder = new ModalClipRecorder(clipDir))
            {
                for (int i = 0; i < 6; i++)
                    recorder.PushFrame(synth, i * 200L);
                recorder.TriggerSave("test_popup");
                for (int i = 6; i < 36; i++)
                    recorder.PushFrame(synth, i * 200L);
                recorder.FlushPending();
            }

            string[] avis = Directory.Exists(clipDir) ? Directory.GetFiles(clipDir, "popup_*.avi") : [];
            if (avis.Length != 1 || new FileInfo(avis[0]).Length == 0)
            {
                Console.WriteLine($"  실패: ModalClipRecorder AVI 생성 실패 (count={avis.Length})");
                failures++;
            }
        }
        finally
        {
            if (Directory.Exists(clipDir))
                Directory.Delete(clipDir, recursive: true);
        }

        string telDir = Path.Combine(Path.GetTempPath(), "hyungga-tel-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var synth = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(45, 65, 95)))
            using (var tel = new HuntTelemetryRecorder(telDir))
            {
                var p = new HyunggaPilot();
                for (int i = 0; i < 6; i++)
                {
                    long ms = i * 250L;
                    bool isAlert = i == 5;
                    var obs = new HyunggaObservation(ms, i != 3, 10 + i, 10, 0.9, 0.8, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, isAlert, 8);
                    HyunggaCommand cmd = p.Step(obs);
                    tel.RecordTick(synth, ms, obs, cmd, p, i == 0);
                }
                tel.SetEndReason("단위 테스트 종료");
            }

            string videoPath = Path.Combine(telDir, "video.avi");
            string tracePath = Path.Combine(telDir, "trace.jsonl");
            string summaryPath = Path.Combine(telDir, "summary.txt");
            string[] snaps = Directory.Exists(Path.Combine(telDir, "snapshots"))
                ? Directory.GetFiles(Path.Combine(telDir, "snapshots"), "*.png")
                : [];
            string summaryText = File.Exists(summaryPath) ? File.ReadAllText(summaryPath) : "";

            if (!File.Exists(videoPath) || new FileInfo(videoPath).Length == 0
                || !File.Exists(tracePath) || File.ReadAllLines(tracePath).Length < 4
                || snaps.Length < 3
                || !summaryText.Contains("[자동 감지 하자 후보]")
                || !summaryText.Contains("긴급정지 발생"))
            {
                Console.WriteLine($"  실패: HuntTelemetryRecorder 산출물 누락 (snaps={snaps.Length})");
                failures++;
            }
        }
        finally
        {
            if (Directory.Exists(telDir))
                Directory.Delete(telDir, recursive: true);
        }

        Console.WriteLine($"  결과: 실패={failures} -> {(failures == 0 ? "PASS" : "FAIL")}");
        return failures;
    }

    // Suite 6: Full hunt_* trace/snapshot replay, 10-floor obstacle zero-overlap, & DemonstratedWalk 100% check
    private static int RunSuite6FullReplayAndHuntAudit(string? sessionDir)
    {
        Console.WriteLine("\n[Suite 6] 전수 hunt_* 추적·스냅샷 회귀 + DemonstratedWalk 100% 검증");
        int failures = 0;
        if (sessionDir is null)
        {
            Console.WriteLine("  실패: 세션 경로가 없습니다.");
            return 1;
        }

        string recRoot = Path.GetDirectoryName(sessionDir)!;
        using var hud = new HudCore();
        using var hyunggaHud = new HyunggaHud();
        using var vision = new HyunggaVision();
        using var mobDetector = new VisibleMonsterDetector();

        // 1. Verify EVERY walked tile in all hunt_* traces has zero StaticBlockedRect overlap
        int traceChecked = 0;
        int snapChecked = 0;
        int wallOverlaps = 0;
        int overlayFps = 0;
        int coordMiss = 0;

        foreach (string hDir in Directory.GetDirectories(recRoot, "hunt_*").OrderBy(x => x))
        {
            string tracePath = Path.Combine(hDir, "trace.jsonl");
            if (File.Exists(tracePath))
            {
                traceChecked++;
                foreach (string line in File.ReadLines(tracePath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var doc = System.Text.Json.JsonDocument.Parse(line);
                    JsonElement r = doc.RootElement;
                    int fl = r.TryGetProperty("floor", out var fe) ? fe.GetInt32() : 0;
                    if (fl is < 1 or > 10) continue;
                    if (!r.TryGetProperty("x", out var xe) || !r.TryGetProperty("y", out var ye)) continue;
                    if (xe.ValueKind != System.Text.Json.JsonValueKind.Number || ye.ValueKind != System.Text.Json.JsonValueKind.Number) continue;
                    int x = xe.GetInt32(), y = ye.GetInt32();
                    FloorSpec spec = HyunggaMaps.GetFloor(fl);
                    if (x < 0 || x > spec.MaxX || y < 0 || y > spec.MaxY) continue;
                    var pt = new TilePos(x, y);
                    if (spec.StaticBlockedRects.Any(rc => rc.Contains(pt)))
                        wallOverlaps++;
                }
            }

            string snapsDir = Path.Combine(hDir, "snapshots");
            if (Directory.Exists(snapsDir))
            {
                foreach (string sp in Directory.GetFiles(snapsDir, "*.png"))
                {
                    snapChecked++;
                    using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
                    if (!hud.TryReadCoordinate(im, out _, out _)) coordMiss++;
                    var loc = hyunggaHud.ReadMapLocation(im);
                    bool modal = hud.HasCenterParchmentDialog(im);
                    vision.ResetOverlayStreak();
                    vision.HasUnknownLargeOverlay(im, loc.Kind, modal);
                    if (vision.HasUnknownLargeOverlay(im, loc.Kind, modal) && !modal)
                        overlayFps++;
                }
            }
        }

        if (wallOverlaps > 0 || overlayFps > 0 || coordMiss > 0)
        {
            Console.WriteLine($"  실패 [hunt_* 전수 검사]: wallOverlaps={wallOverlaps}, overlayFP={overlayFps}, coordMiss={coordMiss}");
            failures++;
        }

        // 2. Assert key recorded loot/mob regression fixes on live hunt_* snapshots
        void CheckSnap(string rel, int floor, Action<Mat, int, int, List<DetectedLoot>, List<TilePos>> verify)
        {
            string p = Path.Combine(recRoot, rel);
            if (!File.Exists(p)) return;
            using var im = Cv2.ImDecode(File.ReadAllBytes(p), ImreadModes.Color);
            if (!hud.TryReadCoordinate(im, out int cx, out int cy))
            {
                failures++;
                return;
            }
            var drops = vision.DetectLootDrops(im, cx, cy, floor);
            FloorSpec spec = HyunggaMaps.GetFloor(floor);
            Point foot = vision.ResolvePlayerProjectionOrigin(im, floor, cx, cy);
            var mobs = mobDetector.Detect(im, foot, new(cx, cy), spec);
            verify(im, cx, cy, drops, mobs);
        }

        CheckSnap(@"hunt_20261128_194400\snapshots\0050_100213ms_loot_fail.png", 2, (_, _, _, drops, mobs) =>
        {
            if (!drops.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(13, 2)) || mobs.Count < 2)
            {
                Console.WriteLine($"  실패 [194400/0050 2굴 진호박(13,2) + 측면눈알]: drops=[{string.Join(",", drops.Select(d => d.Tile))}], mobs={mobs.Count}");
                failures++;
            }
        });
        CheckSnap(@"hunt_20261128_194400\snapshots\0009_14258ms_stuck.png", 1, (_, _, _, drops, mobs) =>
        {
            if (drops.Count(d => d.Kind == LootKind.Jinhobak) < 2 || mobs.Count < 3)
            {
                Console.WriteLine($"  실패 [194400/0009 1굴 진호박 2개+몹]: drops={drops.Count}, mobs={mobs.Count}");
                failures++;
            }
        });
        CheckSnap(@"hunt_20261128_194243\snapshots\0035_66616ms_loot_fail.png", 1, (_, _, _, drops, mobs) =>
        {
            if (!drops.Any(d => d.Kind == LootKind.Hobak && d.Tile == new TilePos(25, 24)) || mobs.Count < 4)
            {
                Console.WriteLine($"  실패 [194243/0035 1굴 호박(25,24) 정확투영]: drops=[{string.Join(",", drops.Select(d => d.Tile))}], mobs={mobs.Count}");
                failures++;
            }
        });
        CheckSnap(@"hunt_20261128_191422\snapshots\0022_69100ms_loot_try.png", 1, (_, _, _, drops, _) =>
        {
            if (drops.Count != 0)
            {
                Console.WriteLine($"  실패 [191422/0022 초록등불 오탐 제거]: drops=[{string.Join(",", drops.Select(d => d.Tile))}]");
                failures++;
            }
        });

        // 3. Verify 100% DemonstratedWalk edge coverage on synced session segments
        int demoCheckedEdges = 0;
        int demoMissingEdges = 0;
        string? syncJsonl = new[]
        {
            Path.GetFullPath(Path.Combine(recRoot, "..", "analysis", "session_sync.jsonl")),
            Path.GetFullPath(Path.Combine(recRoot, "..", "..", "..", "..", "analysis", "session_sync.jsonl")),
            Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "analysis", "session_sync.jsonl")),
        }.FirstOrDefault(File.Exists);
        if (syncJsonl is not null)
        {
            int prevFl = 0;
            TilePos? prevPos = null;
            foreach (string line in File.ReadLines(syncJsonl))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                JsonElement r = doc.RootElement;
                int fl = r.GetProperty("floor").GetInt32();
                bool hc = r.GetProperty("hasCoord").GetBoolean();
                if (!hc || fl is < 1 or > 10)
                {
                    prevFl = 0;
                    prevPos = null;
                    continue;
                }
                var curPos = new TilePos(r.GetProperty("x").GetInt32(), r.GetProperty("y").GetInt32());
                if (fl == prevFl && prevPos is TilePos pp && pp.ManhattanTo(curPos) == 1)
                {
                    demoCheckedEdges++;
                    if (!DemonstratedWalk.Contains(fl, pp, curPos))
                        demoMissingEdges++;
                }
                prevFl = fl;
                prevPos = curPos;
            }
        }
        if (demoCheckedEdges == 0 || demoMissingEdges > 0)
        {
            Console.WriteLine($"  실패 [DemonstratedWalk 커버리지]: checked={demoCheckedEdges}, missing={demoMissingEdges}, sync={syncJsonl ?? "(없음)"}");
            failures++;
        }

        Console.WriteLine($"  결과: hunt추적={traceChecked}개 | 스냅샷={snapChecked}장 | 시연간선누락={demoMissingEdges}/{demoCheckedEdges} | 벽겹침={wallOverlaps} | 팝업오탐={overlayFps} | 실패={failures} -> {(failures == 0 ? "PASS" : "FAIL")}");
        return failures;
    }

    private sealed class SimWorld
    {
        private readonly Random rng;
        private readonly bool adversarial;
        private readonly HashSet<TilePos> pillars = new();
        private readonly HashSet<TilePos> verticalTrees = new(); // 바람의나라 스타일: 위/아래 진입만 막고 좌/우는 통과 가능
        private readonly List<(TilePos Pos, LootKind Kind, bool Reachable)> floorLoot = new();
        private readonly List<TilePos> movingMobs = new();
        private TilePos? pinkBalloon;
        private int staleTicksRemaining;
        private int staleX;
        private int staleY;
        private bool modalOpen;
        private bool modalHasEmptyOnCurrentPage;
        private int modalScrollIndex;

        public SimWorld(int seed, bool adversarial = false)
        {
            rng = new Random(seed * 7919);
            this.adversarial = adversarial;
            ResetFloorState(town: true);
        }

        public long ElapsedMs { get; private set; }
        public int Floor { get; private set; } // 0 = town, 1..10 = dungeon
        public int X { get; private set; } = 68;
        public int Y { get; private set; } = 125;
        public double Hp { get; private set; } = 1.0;
        public double Mp { get; private set; } = 0.90;
        public int LootCollected { get; private set; }
        public int ReachableLootSpawned { get; private set; }
        public long StaticWallRubTicks { get; private set; }
        public int FloorsCleared { get; private set; }
        public bool EnteredOccupiedDungeon { get; private set; }
        public bool EnteredBackPortal { get; private set; }

        public HyunggaObservation Observe(bool forceOverlay = false)
        {
            var loc = Floor == 0
                ? new MapLocation(MapKind.Town, 0, 1.0)
                : new MapLocation(MapKind.DungeonFloor, Floor, 1.0);

            int obsX = staleTicksRemaining > 0 ? staleX : X;
            int obsY = staleTicksRemaining > 0 ? staleY : Y;
            if (staleTicksRemaining > 0)
                staleTicksRemaining--;

            ClickTarget? emptyClick = null;
            if (modalOpen && modalHasEmptyOnCurrentPage)
                emptyClick = new ClickTarget(760, 451); // Row 1 empty while Row 0 occupied!

            var drops = new List<DetectedLoot>();
            foreach (var item in floorLoot)
            {
                if (adversarial && item.Reachable && rng.Next(100) < 12)
                    continue; // Simulate brief 1-tick fireball/ghost occlusion flicker
                int d = Math.Abs(item.Pos.X - obsX) + Math.Abs(item.Pos.Y - obsY);
                if (d <= 6)
                    drops.Add(new DetectedLoot(item.Kind, item.Pos, 700, 400, d, 200));
            }

            List<TilePos>? visibleMobs = null;
            int nearbyMobs = Floor > 0 ? rng.Next(0, 4) : 0;
            int totalMobs = Floor > 0 ? rng.Next(3, 18) : -1;
            if (adversarial && Floor > 0)
            {
                visibleMobs = movingMobs.Where(m => Math.Abs(m.X - obsX) <= 12 && Math.Abs(m.Y - obsY) <= 7).ToList();
                nearbyMobs = visibleMobs.Count(m => m.ManhattanTo(new(obsX, obsY)) <= 4);
                totalMobs = Math.Max(movingMobs.Count, 5);
            }

            DetectedPinkBalloon? pbObs = null;
            if (adversarial && Floor > 0 && pinkBalloon is TilePos pb && pb.ManhattanTo(new(obsX, obsY)) <= 7)
                pbObs = new DetectedPinkBalloon(pb, 750, 400, pb.ManhattanTo(new(obsX, obsY)), 520);

            return new HyunggaObservation(
                ElapsedMs,
                true,
                obsX,
                obsY,
                Hp,
                Mp,
                loc,
                modalOpen,
                emptyClick,
                modalHasEmptyOnCurrentPage ? "r0:점유중, r1:비었음" : "r0:점유중, r1:점유중",
                drops,
                nearbyMobs,
                forceOverlay,
                totalMobs,
                VisibleMonsters: visibleMobs,
                PinkBalloon: pbObs);
        }

        public void Advance(in HyunggaCommand cmd, int dtMs)
        {
            ElapsedMs += dtMs;

            if (modalOpen)
            {
                if (cmd.Click == HyunggaHud.ScrollDownClick)
                {
                    modalScrollIndex++;
                    if (modalScrollIndex >= 1)
                        modalHasEmptyOnCurrentPage = true;
                    return;
                }
                if (cmd.Click is ClickTarget clk && cmd.Tap == GameKey.Enter)
                {
                    if (!modalHasEmptyOnCurrentPage || clk.Y < 410 || clk.Y > 700)
                        EnteredOccupiedDungeon = true;
                    modalOpen = false;
                    ResetFloorState(town: false, nextFloor: 1);
                    return;
                }
                if (cmd.Tap == GameKey.Escape)
                {
                    modalOpen = false;
                    return;
                }
                return;
            }

            // Vitals decay & skills
            if (Floor > 0)
            {
                Mp = Math.Max(0.05, Mp - 0.0045);
                Hp = Math.Max(0.10, Hp - 0.0012);
                if (adversarial && movingMobs.Count > 0 && rng.Next(100) < 25)
                {
                    // Rotate wandering mobs slightly so corridors occasionally block then clear
                    int idx = rng.Next(movingMobs.Count);
                    var m = movingMobs[idx];
                    var cand = new TilePos(m.X + rng.Next(-1, 2), m.Y);
                    FloorSpec s = HyunggaMaps.GetFloor(Floor);
                    if (cand.X is >= 1 && cand.X < s.MaxX && cand != s.ExitPortal && cand != s.AvoidPortal
                        && !s.StaticBlockedRects.Any(r => r.Contains(cand)) && !pillars.Contains(cand))
                        movingMobs[idx] = cand;
                }
            }

            if (cmd.Tap == GameKey.Digit1 && Mp < 0.85)
            {
                Hp = Math.Max(0.20, Hp - 0.50);
                Mp = 1.0;
            }
            if (cmd.Tap == GameKey.Digit7)
                Hp = Math.Min(1.0, Hp + 0.22);

            if (cmd.Tap == GameKey.Space && pinkBalloon is TilePos pb && pb.ManhattanTo(new(X, Y)) <= 1)
                pinkBalloon = null;

            if (cmd.Tap == GameKey.Comma || cmd.Tap == GameKey.RightControl)
            {
                int idx = floorLoot.FindIndex(l => l.Reachable && l.Pos.X == X && l.Pos.Y == Y);
                if (idx >= 0)
                {
                    floorLoot.RemoveAt(idx);
                    LootCollected++;
                }
            }

            if (Floor == 0 && (X == 70 || X == 69) && Y == 122 && cmd.Tap == GameKey.Up)
            {
                modalOpen = true;
                modalScrollIndex = 0;
                modalHasEmptyOnCurrentPage = rng.Next(2) == 0; // 50% requires scroll-down!
                return;
            }

            if (Floor > 0)
            {
                FloorSpec spec = HyunggaMaps.GetFloor(Floor);
                bool crossed = Floor == 5
                    ? X == 16 && Y <= 6 && (Y <= 4 || (cmd.Hold == GameKey.Up && cmd.Tap == GameKey.Digit2))
                    : X == spec.ExitPortal.X && Y == spec.ExitPortal.Y && (cmd.Tap == spec.ExitStepKey || cmd.Hold == spec.ExitStepKey);
                if (crossed)
                {
                    FloorsCleared++;
                    int oldX = X, oldY = Y;
                    int nextFl = Floor >= HyunggaMaps.MaxFloor ? 0 : Floor + 1;
                    if (nextFl == 0)
                        ResetFloorState(town: true);
                    else
                        ResetFloorState(town: false, nextFloor: nextFl);

                    if (adversarial && nextFl > 0 && rng.Next(100) < 40)
                    {
                        staleX = oldX;
                        staleY = oldY;
                        staleTicksRemaining = 1;
                    }
                    return;
                }
            }

            GameKey? moveKey = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
            if (moveKey is GameKey mk)
            {
                int steps = cmd.Tap == GameKey.Digit2 && Floor > 0 && Mp >= 0.15 ? 5 : 1;
                if (steps == 5)
                    Mp = Math.Max(0.05, Mp - 0.02);

                for (int s = 0; s < steps; s++)
                {
                    int nx = X + (mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0);
                    int ny = Y + (mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0);
                    var nextPos = new TilePos(nx, ny);

                    if (Floor == 0)
                    {
                        X = Math.Clamp(nx, 60, 80);
                        Y = Math.Clamp(ny, 122, 130);
                        break;
                    }

                    FloorSpec spec = HyunggaMaps.GetFloor(Floor);
                    if (spec.AvoidPortal is TilePos av && nextPos == av)
                    {
                        EnteredBackPortal = true;
                        return;
                    }
                    bool staticBlocked = spec.StaticBlockedRects.Any(r => r.Contains(nextPos))
                        || (mk == GameKey.Down && spec.IsDownBlocked(nextPos));
                    bool outOfBounds = nx < 1 || nx > spec.MaxX - 1 || ny < 0 || ny > spec.MaxY;
                    if (s == 0 && (staticBlocked || outOfBounds) && !(Floor == 5 && X == 16 && Y <= 6 && mk == GameKey.Up))
                        StaticWallRubTicks++;

                    bool verticalBlocked = verticalTrees.Contains(nextPos) && (mk == GameKey.Up || mk == GameKey.Down);
                    if (!outOfBounds && !pillars.Contains(nextPos) && !staticBlocked && !verticalBlocked)
                    {
                        X = nx;
                        Y = ny;
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }

        private void ResetFloorState(bool town, int nextFloor = 0)
        {
            pillars.Clear();
            verticalTrees.Clear();
            floorLoot.Clear();
            movingMobs.Clear();
            pinkBalloon = null;
            staleTicksRemaining = 0;

            if (town)
            {
                Floor = 0;
                X = 70;
                Y = 123;
                Hp = 1.0;
                Mp = 0.90;
                return;
            }

            Floor = nextFloor;
            FloorSpec spec = HyunggaMaps.GetFloor(nextFloor);
            X = spec.Spawn.X;
            Y = spec.Spawn.Y;

            // Place 10 4-way pillars + 8 vertical-only trees NOT overlapping spawn, portals, waypoints, or static walls
            bool IsProtected(TilePos p) =>
                p == spec.Spawn || p == spec.ExitPortal || p == spec.AvoidPortal
                || (nextFloor == 5 && p.Y >= 22)
                || spec.StaticBlockedRects.Any(r => r.Contains(p))
                || spec.SweepWaypoints.Contains(p);

            // Random obstacles must leave Spawn->Exit reachable AND never create 1-way dead-end traps around DownBlocked / verticalTrees.
            bool TopologySafe()
            {
                if (!HasBfsPath(spec, spec.Spawn, spec.ExitPortal, (tile, dy) =>
                    tile.X < 1 || tile.X >= spec.MaxX || pillars.Contains(tile) || (dy != 0 && verticalTrees.Contains(tile))))
                    return false;
                foreach (TilePos vt in verticalTrees)
                {
                    foreach (var d in new TilePos[] { new(vt.X, vt.Y - 1), new(vt.X, vt.Y + 1) })
                    {
                        if (d.X is >= 1 and < 30 && d.X < spec.MaxX && d.Y >= 0 && d.Y <= spec.MaxY
                            && !pillars.Contains(d) && !spec.StaticBlockedRects.Any(r => r.Contains(d))
                            && !HasBfsPath(spec, d, spec.ExitPortal, (tile, dy) =>
                                tile.X < 1 || tile.X >= spec.MaxX || pillars.Contains(tile) || (dy != 0 && verticalTrees.Contains(tile))))
                            return false;
                    }
                }
                if (spec.DownBlockedTiles is not null)
                {
                    foreach (TilePos db in spec.DownBlockedTiles)
                    {
                        var above = new TilePos(db.X, db.Y - 1);
                        if (above.Y >= 0 && !pillars.Contains(above) && !spec.StaticBlockedRects.Any(r => r.Contains(above))
                            && !HasBfsPath(spec, above, spec.ExitPortal, (tile, dy) =>
                                tile.X < 1 || tile.X >= spec.MaxX || pillars.Contains(tile) || (dy != 0 && verticalTrees.Contains(tile))))
                            return false;
                    }
                }
                return true;
            }
            int maxPx = Math.Max(4, spec.MaxX - 2);
            int maxPy = Math.Max(4, spec.MaxY - 2);

            for (int i = 0; i < 10; i++)
            {
                var p = new TilePos(rng.Next(2, maxPx), rng.Next(2, maxPy));
                if (!IsProtected(p) && pillars.Add(p) && !TopologySafe())
                    pillars.Remove(p);
            }
            for (int i = 0; i < 8; i++)
            {
                var t = new TilePos(rng.Next(2, maxPx), rng.Next(2, maxPy));
                if (!IsProtected(t) && !pillars.Contains(t) && verticalTrees.Add(t) && !TopologySafe())
                    verticalTrees.Remove(t);
            }

            // Place 2 reachable drops near sweep waypoints (including 1 under a vertical-only tree near waypoints!) + 1 unreachable drop inside pillar
            for (int i = 0; i < 2; i++)
            {
                TilePos baseWp = spec.SweepWaypoints[Math.Min(i * 3, spec.SweepWaypoints.Length - 1)];
                TilePos? nearTree = verticalTrees.FirstOrDefault(vt => spec.SweepWaypoints.Any(wp => wp.ManhattanTo(vt) <= 4));
                bool isTree = i == 1 && nearTree is TilePos;
                var drop = isTree
                    ? nearTree!.Value
                    : new TilePos(Math.Clamp(baseWp.X + rng.Next(-1, 2), 2, maxPx), Math.Clamp(baseWp.Y + rng.Next(-1, 2), 2, maxPy));
                if (!pillars.Contains(drop) && !spec.StaticBlockedRects.Any(r => r.Contains(drop)) && drop != spec.AvoidPortal
                    && HasBfsPath(spec, spec.Spawn, drop, (tile, dy) =>
                        tile.X < 1 || tile.X >= spec.MaxX || pillars.Contains(tile) || (dy != 0 && verticalTrees.Contains(tile))))
                {
                    floorLoot.Add((drop, i == 0 ? LootKind.Hobak : LootKind.Jinhobak, true));
                    ReachableLootSpawned++;
                }
            }
            if (pillars.Count > 0)
                floorLoot.Add((pillars.First(), LootKind.Hobak, false));

            if (adversarial)
            {
                for (int m = 0; m < 4; m++)
                {
                    TilePos baseWp = spec.SweepWaypoints[rng.Next(spec.SweepWaypoints.Length)];
                    var mp = new TilePos(Math.Clamp(baseWp.X + rng.Next(-2, 3), 2, maxPx), Math.Clamp(baseWp.Y + rng.Next(-2, 3), 2, maxPy));
                    if (!pillars.Contains(mp) && !spec.StaticBlockedRects.Any(r => r.Contains(mp)) && mp != spec.AvoidPortal)
                        movingMobs.Add(mp);
                }
                if (rng.Next(100) < 35)
                {
                    TilePos bwp = spec.SweepWaypoints[Math.Min(2, spec.SweepWaypoints.Length - 1)];
                    var pb = new TilePos(Math.Clamp(bwp.X + 1, 2, maxPx), Math.Clamp(bwp.Y, 2, maxPy));
                    if (!pillars.Contains(pb) && !spec.StaticBlockedRects.Any(r => r.Contains(pb)) && pb != spec.AvoidPortal && pb != spec.ExitPortal)
                        pinkBalloon = pb;
                }
            }
        }
    }
}
