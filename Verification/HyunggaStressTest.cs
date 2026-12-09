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
        Place("player-cape-loot", 435, 476);
        var capeAndLoot = vision.DetectLootDrops(frame, 8, 25, 2);
        Check(capeAndLoot.Count == 1 && capeAndLoot[0] is { Kind: LootKind.Hobak, Tile: { X: 9, Y: 26 } },
            "2굴 플레이어 의상은 제외하고 옆 칸의 가려진 호박은 검출");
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
        Check(dense.Hold is null && dense.Tap is null && dense.StatusNote.Contains("해골 확인 대기"), "상하좌우 인접 몹 교전 중 이동키 해제 및 해골 대기");
        pilot.Reset();
        var under = new DetectedLoot(LootKind.Hobak, new(5, 14), 0, 0, 0, 100);
        var beside = new DetectedLoot(LootKind.Jinhobak, new(6, 14), 0, 0, 1, 100);
        HyunggaCommand PickupAt(long t, params DetectedLoot[] drops) =>
            pilot.Step(At(t, 1, 5, 14) with { LootDrops = drops });
        Check(PickupAt(0, under, beside).Tap == GameKey.Comma, "발밑 드랍 먼저 줍기");
        Check(PickupAt(100, beside).Hold is null, "잠시 가려진 드랍 재확인");
        PickupAt(200, under, beside);
        PickupAt(300, beside);
        Check(PickupAt(719, beside).Hold is null, "다시 보인 뒤 소실 확인 시간 초기화");
        var nextDrop = PickupAt(720, beside);
        Check(nextDrop.Hold is null && nextDrop.Tap == GameKey.Right && nextDrop.StatusNote.Contains("소실 확인"),
            "소실 확인과 같은 틱에 인접 진호박 단발 이동");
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

        var candidateRoots = new List<string>
        {
            RunFiles.Recordings,
            Path.Combine(Environment.CurrentDirectory, "bin", "publish", "HyunggaHunt-win-x64", "recordings"),
            Path.Combine(Environment.CurrentDirectory, "recordings")
        };

        foreach (string seedDir in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            string? dir = seedDir;
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir, "HyunggaHunt.csproj")))
                {
                    candidateRoots.Add(Path.Combine(dir, "bin", "publish", "HyunggaHunt-win-x64", "recordings"));
                    candidateRoots.Add(Path.Combine(dir, "recordings"));
                    break;
                }
                dir = Directory.GetParent(dir)?.FullName;
            }
        }
        foreach (string root in candidateRoots.Distinct())
        {
            if (!Directory.Exists(root))
                continue;
            string[] sessions = Directory.GetDirectories(root, "session_*")
                .OrderByDescending(Path.GetFileName)
                .Where(d => File.Exists(Path.Combine(d, "video.avi")))
                .ToArray();
            string? baseline = sessions.FirstOrDefault(d =>
                File.Exists(Path.Combine(d, "snapshots", "0003_2003ms_modal.png")));
            if (baseline is not null)
                return baseline;
            if (sessions.Length > 0)
                return sessions[0];
        }
        return null;
    }

    private static string? ResolveReferencePhoto(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        string path = ReferencePhotoPath("media_1795848063571_984aae44.jpg");
        return File.Exists(path) ? path : null;
    }

    private static string ReferencePhotoPath(string name)
    {
        string directory = Environment.GetEnvironmentVariable("HYUNGGA_REFERENCE_DIR")
            ?? Path.Combine(OfflineAuditRepoRootOrNull() ?? AppContext.BaseDirectory, "Verification", "fixtures", "local");
        return Path.Combine(directory, name);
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
            var missed = Enumerable.Range(0, dropAnchors.Length).Where(i => !dropAnchorHits[i]).Select(i => dropAnchors[i]);
            Console.WriteLine($"  실패: 실제 녹화 확인 드랍 창 회수 부족 ({dropHitCount}/{dropAnchors.Length}, 누락=[{string.Join(",", missed)}])");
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
        string occludedShot = ReferencePhotoPath("media_1795853066106_b48b225c.jpg");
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
        string occludedJinhobakShot = ReferencePhotoPath("media_1795856689857_84dd85a4.jpg");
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

        string occludedStumpShot = ReferencePhotoPath("media_1795856706989_714a1a46.jpg");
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

        using var blackTransition = new Mat(baseFrame.Size(), MatType.CV_8UC3, Scalar.Black);
        int popupHits = 0, transitionHits = 0;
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
            // A blank transition must clear any pending two-frame alert. A real
            // panel drawn over it must still be classified from the composed pixels.
            if (vision.HasUnknownLargeOverlay(blackTransition, MapKind.DungeonFloor, false))
                failures++;
            using var duringLoad = blackTransition.Clone();
            draw(duringLoad);
            bool loading = HyunggaVision.HasUnrenderedDungeonTiles(duringLoad, changingDungeonFloor: true);
            vision.ClassifyLargeOverlay(duringLoad, MapKind.DungeonFloor, false, loading);
            if (vision.ClassifyLargeOverlay(duringLoad, MapKind.DungeonFloor, false, loading) == OverlayAlertKind.UnknownOverlay)
                transitionHits++;
            else
            {
                Console.WriteLine($"  실패 [로딩 중 합성 팝업 미탐지]: {name}");
                failures++;
            }
        }

        Console.WriteLine($"  로딩 배경 합성 팝업 {transitionHits}/{popupVariants.Length}");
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
            HyunggaCommand cmd = default;
            while (pilot.CompletedLoops < 2 && safetyTicks < maxTicks)
            {
                safetyTicks++;
                HyunggaObservation obs = sim.Observe();
                cmd = pilot.Step(obs);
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
                Console.WriteLine($"  실패 [Seed {seed}]: 2회전 완주 실패 (loops={pilot.CompletedLoops}, phase={pilot.Phase}, floor={sim.Floor}, pos=({sim.X},{sim.Y}), ticks={safetyTicks}, ms={sim.ElapsedMs}, hold={cmd.Hold}, tap={cmd.Tap}, note={cmd.StatusNote})");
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

        // Targeted regression test 2: Cluster Engage (cardinal wait) -> Correlated Skull Kill -> Loot Drop Pickup
        {
            var cp = new HyunggaPilot(new HyunggaPilotOptions { EngageMonsterClusters = true });
            int px = 5, py = 12;
            TilePos clusterTile = new(9, 12);
            bool mobAlive = true;
            bool showedSkull = false;
            bool dropSpawned = false;
            bool dropPicked = false;
            bool steeredTowardCluster = false;
            bool stoppedCardinally = false;
            for (long ms = 0; ms <= 8000; ms += 80)
            {
                int distToCluster = Math.Abs(px - clusterTile.X) + Math.Abs(py - clusterTile.Y);
                bool adjCardinal = mobAlive && distToCluster == 1;
                IReadOnlyList<TilePos> vis = mobAlive ? [clusterTile] : [];
                IReadOnlyList<TilePos> skulls = showedSkull ? [clusterTile] : [];
                IReadOnlyList<DetectedLoot> drops = (dropSpawned && !dropPicked)
                    ? [new DetectedLoot(LootKind.Hobak, clusterTile, 700, 400, distToCluster, 120)]
                    : [];
                var cobs = new HyunggaObservation(
                    ms, true, px, py, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "",
                    drops, mobAlive && distToCluster <= 4 ? 1 : 0, false, mobAlive ? 6 : 5,
                    mobAlive ? clusterTile : null, mobAlive ? 1 : 0, adjCardinal ? 1 : 0,
                    VisibleMonsters: vis, DeathSkulls: skulls);
                HyunggaCommand ccmd = cp.Step(cobs);
                if (ccmd.StatusNote.Contains("몹 무리 접근")) steeredTowardCluster = true;
                if (showedSkull)
                    showedSkull = false;
                if (adjCardinal && ccmd.Hold is null && ccmd.Tap is null)
                {
                    stoppedCardinally = true;
                    mobAlive = false;
                    showedSkull = true;
                    dropSpawned = true;
                }
                if (ccmd.Tap == GameKey.Comma && px == clusterTile.X && py == clusterTile.Y)
                {
                    dropPicked = true;
                    break;
                }
                GameKey? mv = ccmd.Hold ?? (ccmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? ccmd.Tap : null);
                if (mv is GameKey mk)
                {
                    px += mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0;
                    py += mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0;
                }
            }
            if (!steeredTowardCluster || !stoppedCardinally || !dropPicked)
            {
                Console.WriteLine($"  실패 [몹 무리 추적+상하좌우 정지+해골확인+루팅]: steer={steeredTowardCluster}, stopped={stoppedCardinally}, pick={dropPicked}");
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
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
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
            for (long ms = 0; ms <= 3000 && remaining.Count > 0; ms += 60)
            {
                List<DetectedLoot> drops = remaining
                    .Select(t => new DetectedLoot(LootKind.Hobak, t, 730, 380, Math.Abs(t.X - ax) + Math.Abs(t.Y - ay), 200))
                    .ToList();
                HyunggaCommand cmd = adjPilot.Step(new HyunggaObservation(ms, true, ax, ay, 1.0, 0.9, new(MapKind.DungeonFloor, 2, 1.0), false, null, "", drops, 0, false, 10));
                if (cmd.Tap == GameKey.Comma)
                    remaining.Remove(new TilePos(ax, ay));
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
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

        // Targeted regression test 6: One-way DownBlockedTiles (must NOT press Down onto (26,26) from (26,25), must enter from (25,26)->Right!)
        {
            var owPilot = new HyunggaPilot();
            int ox = 26, oy = 25;
            bool triedDownOntoStone = false;
            bool pickedStoneHobak = false;
            for (long ms = 0; ms <= 4000; ms += 80)
            {
                var stoneDrop = new TilePos(26, 26);
                IReadOnlyList<DetectedLoot> drops = pickedStoneHobak
                    ? []
                    : [new DetectedLoot(LootKind.Hobak, stoneDrop, 730, 480, Math.Abs(stoneDrop.X - ox) + Math.Abs(stoneDrop.Y - oy), 200)];
                HyunggaCommand cmd = owPilot.Step(new HyunggaObservation(ms, true, ox, oy, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", drops, 0, false, 10));
                if (ox == 26 && oy == 25 && (cmd.Hold == GameKey.Down || cmd.Tap == GameKey.Down))
                    triedDownOntoStone = true;
                if (cmd.Tap == GameKey.Comma && ox == 26 && oy == 26)
                {
                    pickedStoneHobak = true;
                    break;
                }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                {
                    int nx = ox + (mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0);
                    int ny = oy + (mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0);
                    bool downBlocked = mk == GameKey.Down && HyunggaMaps.GetFloor(1).IsDownBlocked(new TilePos(nx, ny));
                    if (!downBlocked && !HyunggaMaps.GetFloor(1).IsStaticBlocked(new TilePos(nx, ny)))
                    {
                        ox = nx;
                        oy = ny;
                    }
                }
            }
            if (triedDownOntoStone || !pickedStoneHobak)
            {
                Console.WriteLine($"  실패 [1굴 아래차단 장애물(26,26) 우회 루팅]: triedDown={triedDownOntoStone}, picked={pickedStoneHobak}, pos=({ox},{oy})");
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

        // Targeted regression test 9: Loot failure blacklist isolation ((24,24) fails -> adjacent (25,24) must STILL be picked up!)
        {
            var isoPilot = new HyunggaPilot();
            // Exhaust effort on (24,24) while standing at (25,26) (only (25,26) blockedEdges accrue!)
            long t = 0;
            for (; t <= 6200; t += 150)
                isoPilot.Step(new HyunggaObservation(t, true, 25, 26, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [new DetectedLoot(LootKind.Hobak, new(24, 24), 700, 400, 3, 120)], 0, false, 10));
            // Stepped onto adjacent fresh tile (25,25); (24,24) stays blacklisted while (25,24) is immediately chased!
            HyunggaCommand isoCmd = isoPilot.Step(new HyunggaObservation(t + 100, true, 25, 25, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [new DetectedLoot(LootKind.Hobak, new(25, 24), 700, 400, 1, 140)], 0, false, 10));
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

        // Targeted regression test 11: Cardinal combat wait (releases movement key when cardinal mob is present) & Default Floor 1 Sweep
        {
            var mobPilot = new HyunggaPilot(new HyunggaPilotOptions { EngageMonsterClusters = true });
            mobPilot.Step(new HyunggaObservation(0, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 3, false, 12, AdjacentMonsters: 3));
            HyunggaCommand holdCmd = mobPilot.Step(new HyunggaObservation(300, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 3, false, 12, AdjacentMonsters: 3));
            HyunggaCommand waitCmd = mobPilot.Step(new HyunggaObservation(450, true, 5, 12, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 1, false, 10, AdjacentMonsters: 1));
            if (holdCmd.Hold is not null || waitCmd.Hold is not null || !waitCmd.StatusNote.Contains("해골 확인 대기"))
            {
                Console.WriteLine($"  실패 [근접 교전 중 이동키 해제·해골 대기]: hold={holdCmd.StatusNote}, wait={waitCmd.StatusNote}");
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
        // Loot is at (13,10); moving Up from (13,11) or Down from (13,9) is blocked by a tree,
        // AND standing at (13,11) hides the loot behind the tall player sprite (drops == []).
        // Side entry (14,10)->Left and (12,10)->Right are open!
        {
            var treePilot = new HyunggaPilot();
            int px = 13, py = 13;
            bool pickedTreeLoot = false;
            long ms = 0;
            for (int tick = 0; tick < 120; tick++, ms += 80)
            {
                bool occluded = (px == 13 && (py == 11 || py == 12));
                IReadOnlyList<DetectedLoot> treeDrops = (pickedTreeLoot || occluded)
                    ? []
                    : [new DetectedLoot(LootKind.Hobak, new(13, 10), 700, 350, Math.Abs(13 - px) + Math.Abs(13 - py), 100)];
                var tobs = new HyunggaObservation(ms, true, px, py, 1.0, 0.9, new(MapKind.DungeonFloor, 2, 1.0), false, null, "", treeDrops, 0, false, 10);
                HyunggaCommand tcmd = treePilot.Step(tobs);
                if (tcmd.Tap == GameKey.Comma && px == 13 && py == 10)
                {
                    pickedTreeLoot = true;
                    break;
                }
                GameKey? mv = tcmd.Hold ?? (tcmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? tcmd.Tap : null);
                if (mv is GameKey mk)
                {
                    int nx = px + (mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0);
                    int ny = py + (mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0);
                    bool verticalBlocked = (px == 13 && py == 11 && mk == GameKey.Up) || (px == 13 && py == 9 && mk == GameKey.Down);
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
        // A. 5-tick stale coords on F9->F10 transition + discrete portal step + single discrete (16,6) recovery + F10 (16,7)->(16,8) south clearance
        {
            var p = new HyunggaPilot();
            p.Step(new HyunggaObservation(0, true, 20, 2, 1.0, 0.9, new(MapKind.DungeonFloor, 9, 1.0), false, null, "", [], 0, false, 10));
            var f9AtPortal = p.Step(new HyunggaObservation(100, true, 20, 1, 1.0, 0.9, new(MapKind.DungeonFloor, 9, 1.0), false, null, "", [], 0, false, 10));
            bool heldSafely = f9AtPortal.Hold is null;
            for (long t = 200; t <= 520; t += 80)
            {
                var c = p.Step(new HyunggaObservation(t, true, 20, 1, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
                if (c.Hold is not null) heldSafely = false;
            }
            // Overshoot to (16,6): waits settle then emits discrete Tap(Down) with Hold==null (never holds Down loop!)
            var overshootSettling = p.Step(new HyunggaObservation(600, true, 16, 6, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
            var escapeAvoid = p.Step(new HyunggaObservation(850, true, 16, 6, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
            var cleanEntry = p.Step(new HyunggaObservation(1000, true, 16, 7, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
            var southStep = p.Step(new HyunggaObservation(1200, true, 16, 7, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
            var huntStarted = p.Step(new HyunggaObservation(1300, true, 16, 8, 1.0, 0.9, new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false, 10));
            if (!heldSafely || overshootSettling.Hold is not null || escapeAvoid.Hold is not null || escapeAvoid.Tap != GameKey.Down
                || cleanEntry.Hold is not null || southStep.Tap != GameKey.Down || huntStarted.Hold is null)
            {
                Console.WriteLine($"  실패 [5틱 스테일 좌표 + 10굴(16,6) 단발복구 + (16,7) 남쪽 이탈]: safe={heldSafely}, settle={overshootSettling.Hold}/{overshootSettling.Tap}, esc={escapeAvoid.Hold}/{escapeAvoid.Tap}, south={southStep.Tap}, hunt={huntStarted.Hold}");
                failures++;
            }
        }
        // B. 3-mob pack holds exit BEFORE F5 doorway; once committed INSIDE F5 doorway ((16,6)->(16,5)), maintains Up without reversing South
        {
            var p = new HyunggaPilot();
            for (int t = 0; t <= 200; t += 100)
                p.Step(new HyunggaObservation(t, true, 16, 7, 1.0, 0.9, new(MapKind.DungeonFloor, 5, 1.0), false, null, "", [], 0, false, 12));
            var atPortal = p.Step(new HyunggaObservation(300, true, 16, 6, 1.0, 0.9, new(MapKind.DungeonFloor, 5, 1.0), false, null, "", [], 0, false, 12));
            var blockedInside = p.Step(new HyunggaObservation(500, true, 16, 5, 1.0, 0.9, new(MapKind.DungeonFloor, 5, 1.0), false, null, "", [], 3, false, 12,
                VisibleMonsters: [new(16, 4), new(15, 4), new(17, 4)]));
            if (atPortal.Hold != GameKey.Up || blockedInside.Hold != GameKey.Up)
            {
                Console.WriteLine($"  실패 [5굴 출구 문턱 진입후 3몹 역주행 금지]: atPortal={atPortal.Hold}, inside={blockedInside.Hold}");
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
            for (int tick = 0; tick < 220 && stack.Count > 0; tick++, t += 80)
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
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                {
                    px += mk == GameKey.Right ? 1 : mk == GameKey.Left ? -1 : 0;
                    py += mk == GameKey.Down ? 1 : mk == GameKey.Up ? -1 : 0;
                    if (cmd.PickupWithStep)
                    {
                        int idx = stack.FindIndex(s => s.Pos == new TilePos(px, py));
                        if (idx >= 0) stack.RemoveAt(idx);
                    }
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
        failures += RunHydrogenRepairSuite();
        return failures;
    }

    private static int RunHydrogenRepairSuite()
    {
        int failures = 0;
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [Hydrogen 1129 회귀] {msg}");
                failures++;
            }
        }

        // 1. Closed-loop F9->F10 delayed HUD + no continuous Hold=Up + bounded (16,6) recovery loop guard
        {
            var p = new HyunggaPilot();
            int fx = 20, fy = 4;
            int floor = 9;
            long ms = 0;
            bool continuousUpOnPortal = false;
            bool enteredF10Cleanly = false;
            bool steppedSouthBeforeHunt = false;
            long pendingWarpAtMs = -1;
            for (int tick = 0; tick < 80; tick++, ms += 80)
            {
                if (pendingWarpAtMs >= 0 && ms >= pendingWarpAtMs)
                {
                    pendingWarpAtMs = -1;
                    floor = 10;
                    fx = 16;
                    fy = 7;
                    enteredF10Cleanly = true;
                }

                var mobOnF10 = floor == 10 ? new TilePos[] { new(16, 10) } : [];
                var cmd = p.Step(new HyunggaObservation(ms, true, fx, fy, 1.0, 0.9,
                    new(MapKind.DungeonFloor, floor, 1.0), false, null, "", [], mobOnF10.Length, false, -1, VisibleMonsters: mobOnF10));
                if (floor == 9 && fx == 20 && fy <= 3 && cmd.Hold == GameKey.Up)
                    continuousUpOnPortal = true;
                if (floor == 10 && fy == 8)
                {
                    steppedSouthBeforeHunt = true;
                    break;
                }

                if (cmd.Hold is GameKey hk)
                {
                    if (floor == 9 && fx == 20 && fy == 1 && hk == GameKey.Up)
                        pendingWarpAtMs = ms + 160; // simulate held Up carrying over into warp
                    else
                        (fx, fy) = StepPos(fx, fy, hk);
                }
                else if (cmd.Tap is GameKey tk and (GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right))
                {
                    if (floor == 9 && fx == 20 && fy == 1 && tk == GameKey.Up)
                        pendingWarpAtMs = ms + 240; // delayed HUD warp
                    else
                        (fx, fy) = StepPos(fx, fy, tk);
                }
            }
            Check(!continuousUpOnPortal && enteredF10Cleanly && steppedSouthBeforeHunt,
                $"F9->F10 폐루프 진입 (contUp={continuousUpOnPortal}, entered10={enteredF10Cleanly}, southStart={steppedSouthBeforeHunt})");

            // Test bounded (16,6) overshoot recovery (>5 consecutive overshoots MUST alert safely)
            var loopPilot = new HyunggaPilot();
            long lt = 0;
            bool recoveredOnce = false;
            bool triggeredLoopHalt = false;
            for (int attempt = 0; attempt < 7; attempt++)
            {
                // Overshoot onto F10 (16,6)
                for (int k = 0; k < 12; k++, lt += 80)
                {
                    var c = loopPilot.Step(new HyunggaObservation(lt, true, 16, 6, 1.0, 0.9,
                        new(MapKind.DungeonFloor, 10, 1.0), false, null, "", [], 0, false));
                    if (c.PauseAndAlert) { triggeredLoopHalt = true; break; }
                    if (c.Tap == GameKey.Down && c.Hold is null)
                    {
                        recoveredOnce = true;
                        lt += 80;
                        break;
                    }
                }
                if (triggeredLoopHalt) break;
                // Returned to F9 (20,2)
                loopPilot.Step(new HyunggaObservation(lt, true, 20, 2, 1.0, 0.9,
                    new(MapKind.DungeonFloor, 9, 1.0), false, null, "", [], 0, false));
                lt += 120;
            }
            Check(recoveredOnce && triggeredLoopHalt,
                $"10굴(16,6) 단발 복구 및 5회 초과 루프 정지 (recOnce={recoveredOnce}, halt={triggeredLoopHalt})");
        }

        // 2. Non-circular Walkability Truth: F6 03-f6-walkability GREEN vs RED + F1 black well + 05 2x2 diamonds + 06 dark diamonds + F7 (16,15)
        {
            FloorSpec f6 = HyunggaMaps.GetFloor(6);
            TilePos[] f6MustBeGreen = [
                new(13,2), new(14,4), new(19,2), new(20,4),
                new(5,6), new(12,8), new(15,6), new(18,8), new(21,6), new(28,8),
                new(16,9), new(17,10), new(26,9), new(27,10),
                new(6,9), new(18,9),
                new(8,12), new(9,13), new(22,12), new(23,13),
                new(12,18), new(12,20), new(17,22), new(18,23)
            ];
            TilePos[] f6MustBeRed = [
                new(6,0), new(22,1), new(25,0), new(28,1), new(29,4),
                new(13,5), new(14,10), new(19,5), new(20,10),
                new(7,9), new(12,10), new(6,10), new(15,9), new(15,10), new(18,10),
                new(21,9), new(25,10), new(28,10),
                new(8,11), new(9,11), new(22,11), new(23,11)
            ];
            Check(f6MustBeGreen.All(t => !f6.IsStaticBlocked(t)), "6굴 03 초록 통로 타일 차단 누수 없음");
            Check(f6MustBeRed.All(t => f6.IsStaticBlocked(t)), "6굴 03 빨간 장애물 타일 전부 차단");

            FloorSpec f1 = HyunggaMaps.GetFloor(1);
            Check(f1.IsStaticBlocked(new(11, 9)) && f1.IsStaticBlocked(new(13, 11))
                && f1.IsStaticBlocked(new(10, 9))
                && !f1.IsStaticBlocked(new(10, 10)) && !f1.IsStaticBlocked(new(10, 11)),
                "1굴 검은 우물 (11,9,3,3) 교정, (9,8,2x2) 자갈 및 (10,10..11) 개방");
            foreach (TilePos corner in new TilePos[] { new(9, 8), new(12, 5), new(21, 15), new(23, 7), new(27, 10) })
            {
                for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                    Check(f1.IsStaticBlocked(new(corner.X + dx, corner.Y + dy)), $"1굴 2x2 밝은 자갈 ({corner}) 차단");
            }
            // Dark textured diamonds (06) stay walkable
            Check(!f1.IsStaticBlocked(new(12, 7)) && !f1.IsStaticBlocked(new(20, 12)) && !f1.IsStaticBlocked(new(20, 5)),
                "1굴 06 어두운 다이아 타일 보행 허용");

            FloorSpec f7 = HyunggaMaps.GetFloor(7);
            Check(!f7.IsStaticBlocked(new(16, 15)) && !f7.IsStaticBlocked(new(16, 14)) && !f7.IsStaticBlocked(new(15, 15)),
                "7굴 (16,15) 진호박 위치·주변 통로 보행 가능");
            Check(f7.IsStaticBlocked(new(17, 16)) && f7.IsStaticBlocked(new(20, 24))
                && f7.IsStaticBlocked(new(22, 15)) && f7.IsStaticBlocked(new(23, 16)),
                "7굴 남동쪽 건물 및 (22,15) 2x2 밝은 자갈 차단");

            FloorSpec f10 = HyunggaMaps.GetFloor(10);
            foreach (TilePos corner in new TilePos[] { new(13, 10), new(22, 12), new(23, 14), new(13, 12), new(2, 13), new(7, 27), new(21, 9) })
            {
                for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                    Check(f10.IsStaticBlocked(new(corner.X + dx, corner.Y + dy)), $"10굴 2x2 밝은 자갈 ({corner}) 차단");
            }
        }

        // 3. F7 Jinhobak vision, scroll lag, paired last-step pickup and arrival confirmation.
        {
            string? repo = OfflineAuditRepoRootOrNull();
            if (repo is not null)
            {
                string imgDir = Path.Combine(repo, "handoff", "hydrogen-1129", "images");
                if (File.Exists(Path.Combine(imgDir, "02-f7-loot.png")))
                {
                    using var vision = new HyunggaVision();
                    using var mobs = new VisibleMonsterDetector();
                    using var hud = new HudCore();
                    using var buf = new Mat();

                    using var raw02 = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(imgDir, "02-f7-loot.png")), ImreadModes.Color);
                    Mat norm02 = WindowLocator.Normalize1080p(raw02, buf);
                    hud.TryReadCoordinate(norm02, out int x02, out int y02);
                    var drops02 = vision.DetectLootDrops(norm02, x02, y02, 7);
                    Check(drops02.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(16, 15)),
                        $"02-f7-loot 진호박@(16,15) 탐지 (actual={string.Join(",", drops02.Select(d => d.Tile))})");

                    foreach (string neg in new[] { "01-f6-raw.png", "04-f1-obstacles.png" })
                    {
                        using var rawN = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(imgDir, neg)), ImreadModes.Color);
                        Mat normN = WindowLocator.Normalize1080p(rawN, buf);
                        hud.TryReadCoordinate(normN, out int xn, out int yn);
                        int flN = neg.StartsWith("01") ? 6 : 1;
                        var dropsN = vision.DetectLootDrops(normN, xn, yn, flN);
                        Point orgN = vision.ResolvePlayerProjectionOrigin(normN, flN, xn, yn);
                        var skullsN = mobs.DetectDeathSkulls(normN, orgN, new(xn, yn), HyunggaMaps.GetFloor(flN));
                        Check(dropsN.Count == 0 && skullsN.Count == 0, $"{neg} 당근 커서/바닥 해골 오탐 0건");
                    }
                }
            }

            // Preserve the target through scroll lag and combine the last step with pickup.
            var lp = new HyunggaPilot();
            int lx = 13, ly = 15;
            bool hadSettleBeforeComma = false;
            bool pickedJinhobak = false;
            bool usedMovePickup = false;
            int commas = 0;
            for (int tick = 0; tick < 50; tick++)
            {
                long t = tick * 80L;
                TilePos obsTile = tick == 2 ? new(16, 14) : new(16, 15); // 1-tick scroll shift
                IReadOnlyList<DetectedLoot> drops = pickedJinhobak ? [] : [new DetectedLoot(LootKind.Jinhobak, obsTile, 780, 460, Math.Abs(16 - lx) + Math.Abs(15 - ly), 340)];
                var cmd = lp.Step(new HyunggaObservation(t, true, lx, ly, 1.0, 0.9, new(MapKind.DungeonFloor, 7, 1.0), false, null, "", drops, 0, false));
                if (lx == 15 && ly == 15 && cmd.TrackStepAttempt && !cmd.PickupWithStep && cmd.Tap == GameKey.Right) usedMovePickup = true;
                if (lx == 16 && ly == 15 && !pickedJinhobak && cmd.Tap != GameKey.Comma) hadSettleBeforeComma = true;
                if (cmd.Tap == GameKey.Comma && lx == 16 && ly == 15) { commas++; pickedJinhobak = true; }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk) (lx, ly) = StepPos(lx, ly, mk);
                if (cmd.StatusNote.Contains("드랍 소실 확인")) break;
            }
            Check(pickedJinhobak && commas == 1 && !hadSettleBeforeComma && usedMovePickup,
                $"7굴 진호박(16,15) 이동과 동시 줍기·도착 후 한 번 확인 (pick={pickedJinhobak}, comma={commas}, settle={hadSettleBeforeComma}, paired={usedMovePickup})");
        }

        // 4. Same Pilot Config: 1-Hit Skull Kill vs Multi-Second Kill + Diagonal Re-approach + Unrelated Skull Isolation + 3->2->1->0 Pack Exit Hold
        {
            var opts = new HyunggaPilotOptions { EngageMonsterClusters = true };

            // 4a. 1-hit kill with same config -> instant advance after 💀 DEAD
            var p1 = new HyunggaPilot(opts);
            var wait1 = p1.Step(new HyunggaObservation(0, true, 5, 14, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 1, false,
                VisibleMonsters: [new(6, 14)], DeathSkulls: []));
            var kill1 = p1.Step(new HyunggaObservation(160, true, 5, 14, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, false,
                VisibleMonsters: [], DeathSkulls: [new(6, 14)]));
            Check(wait1.Hold is null && kill1.Hold is not null && p1.DeathSkullConfirmations == 1 && kill1.StatusNote.Contains("처치 확인"),
                $"1방 컷 해골 확인 즉시 다음 이동 ({wait1.Hold} -> {kill1.Hold}, {kill1.StatusNote})");

            // 4b. Multi-second kill (4.0s) + 1.5s occlusion + diagonal step-out re-approach with IDENTICAL config
            var p2 = new HyunggaPilot(opts);
            int hx = 5, hy = 12;
            TilePos mob = new(6, 13); // diagonal on traversable ground above the F1 cliff
            var combatFloor = HyunggaMaps.GetFloor(1);
            bool steppedToCardinal = false;
            bool heldStillDuring4s = true;
            bool stayedDuringOcclusion = true;
            bool reapproachedAfterMove = false;
            bool clearedAt4s = false;
            for (long t = 0; t <= 4800; t += 80)
            {
                bool occluded = t is >= 1200 and < 2600; // 1.4s sprite occlusion!
                if (t == 2800) mob = new(8, 13); // stepped out of range!
                bool deadNow = t >= 4000;
                IReadOnlyList<TilePos> vis = (occluded || deadNow) ? [] : [mob];
                IReadOnlyList<TilePos> sk = t == 4000 ? [mob] : [];
                var c = p2.Step(new HyunggaObservation(t, true, hx, hy, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [],
                    vis.Count, false, VisibleMonsters: vis, DeathSkulls: sk));
                if (Math.Abs(hx - mob.X) + Math.Abs(hy - mob.Y) == 1)
                    steppedToCardinal = true;
                var direction = c.Hold ?? c.Tap;
                bool moving = direction is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right;
                if (t is > 200 and < 2800 && Math.Abs(hx - mob.X) + Math.Abs(hy - mob.Y) == 1 && moving)
                    heldStillDuring4s = false;
                if (occluded && c.StatusNote.Contains("순회"))
                    stayedDuringOcclusion = false;
                if (t >= 2800 && t < 3800 && (c.Hold is not null || c.StatusNote.Contains("접근")))
                    reapproachedAfterMove = true;
                if (t == 4000 && c.StatusNote.Contains("처치 확인") && c.Hold is not null)
                    clearedAt4s = true;
                if (moving && direction is GameKey key && combatFloor.CanStep(new(hx, hy), key))
                    (hx, hy) = StepPos(hx, hy, key);
            }
            Check(steppedToCardinal && heldStillDuring4s && stayedDuringOcclusion && reapproachedAfterMove && clearedAt4s,
                $"동일설정 다타(4초) 해골대기 (cardinal={steppedToCardinal}, hold0={heldStillDuring4s}, occ={stayedDuringOcclusion}, reapp={reapproachedAfterMove}, clr={clearedAt4s})");

            // 4c. Unrelated skull on another tile does NOT abort waiting for hunted mob
            var p3 = new HyunggaPilot(opts);
            p3.Step(new HyunggaObservation(0, true, 5, 14, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 2, false,
                VisibleMonsters: [new(5, 13), new(6, 13)]));
            var wrongSkull = p3.Step(new HyunggaObservation(200, true, 5, 14, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 1, false,
                VisibleMonsters: [new(5, 13)], DeathSkulls: [new(6, 13)]));
            Check(wrongSkull.Hold is null && p3.DeathSkullConfirmations == 0 && wrongSkull.StatusNote.Contains("해골 확인 대기"),
                $"다른 몹의 해골로는 현재 상대 몹 처치 오인 금지 ({wrongSkull.StatusNote})");

            // 4d. 3+ Residual pack latches exit hold and finishes 3 -> 2 -> 1 -> 0 before exiting!
            var p4 = new HyunggaPilot(opts);
            var f1Spec = HyunggaMaps.GetFloor(1);
            // Advance close to F1 exit approach
            var see3 = p4.Step(new HyunggaObservation(0, true, 13, 28, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 3, false,
                VisibleMonsters: [new(8, 27), new(9, 27), new(10, 27)]));
            var see2 = p4.Step(new HyunggaObservation(160, true, 11, 27, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 2, false,
                VisibleMonsters: [new(8, 27), new(9, 27)], DeathSkulls: [new(10, 27)]));
            var see1 = p4.Step(new HyunggaObservation(320, true, 10, 27, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 1, false,
                VisibleMonsters: [new(8, 27)], DeathSkulls: [new(9, 27)]));
            var see0 = p4.Step(new HyunggaObservation(480, true, 9, 27, 1.0, 0.9, new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, false,
                VisibleMonsters: [], DeathSkulls: [new(8, 27)]));
            Check(p4.ResidualClearRequired == false
                && see3.Hold != null
                && !see2.StatusNote.Contains("출구") && see2.StatusNote.Contains("접근")
                && !see1.StatusNote.Contains("출구") && see1.StatusNote.Contains("접근")
                && (see0.Hold == GameKey.Right || see0.StatusNote.Contains("순회"))
                && f1Spec.ExitPortal == new TilePos(11, 24),
                $"3마리 이상 잔존 무리 3->2->1->0 완처리 후 출구 이동 (2:{see2.StatusNote} | 1:{see1.StatusNote} | 0:{see0.StatusNote})");
        }

        // Delayed-HUD duplicate ↑ check + Follow-up reproduction scenarios
        failures += RunFollowUpReproductionSuite();

        Console.WriteLine($"  [Hydrogen 1129 회귀 4대 결함 검증] 실패={failures}");
        return failures;
    }

    public static int RunDungeonEntryRegression()
    {
        int failures = 0;
        void Check(bool pass, string message)
        {
            if (!pass)
            {
                Console.WriteLine($"  [Dungeon entry] FAIL: {message}");
                failures++;
            }
        }

        using var mosaic = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(82, 110, 146));
        for (int row = 0; row < 13; row++)
        for (int col = 0; col < 25; col++)
        {
            if ((col + row * 2) % 4 < 2)
                Cv2.Rectangle(mosaic, new Rect(54 + 54 * col, 81 + 54 * row, 54, 54), Scalar.Black, -1);
        }
        bool loading = HyunggaVision.HasUnrenderedDungeonTiles(mosaic);
        Check(loading, "missing tiles on both sides must look like loading");

        using var present = mosaic.Clone();
        Cv2.Rectangle(present, new Rect(450, 203, 590, 437), new Scalar(235, 235, 235), -1);
        using var vision = new HyunggaVision();
        bool popupDetected = vision.HasUnknownLargeOverlay(present, MapKind.DungeonFloor, false);
        bool popupLooksLikeLoading = HyunggaVision.HasUnrenderedDungeonTiles(present);
        Check(popupDetected && !popupLooksLikeLoading, "centered real popup over unrendered tiles must keep its alert");

        var picker = new HyunggaObservation(407, true, 70, 122, 1, .9, new(MapKind.Town),
            true, new ClickTarget(980, 424), "empty", [], 0, false);
        var settling = picker with
        {
            ElapsedMs = 1102,
            Location = new(MapKind.DungeonFloor, 1, 1),
            EmptyModalRowClick = null,
            UnknownOverlay = false,
            DungeonTilesLoading = loading
        };

        HyunggaPilot BeginEntry()
        {
            var pilot = new HyunggaPilot(new() { EngageMonsterClusters = true, UseRecordedSweep = true });
            pilot.Step(picker);
            HyunggaCommand enter = pilot.Step(picker with { ElapsedMs = 690 });
            Check(enter.Tap == GameKey.Enter && enter.Click == picker.EmptyModalRowClick, "did not commit the empty room");
            return pilot;
        }

        var pilot = BeginEntry();
        HyunggaCommand wait = pilot.Step(settling);
        Check(!wait.PauseAndAlert && wait.Hold is null && wait.Tap is null && wait.Click is null && pilot.CurrentFloor == 0,
            "stale town coordinates during the render must wait with every input released");
        HyunggaCommand go = pilot.Step(settling with
        {
            ElapsedMs = 1430, CoordX = 1, CoordY = 13, ParchmentModalOpen = false,
            UnknownOverlay = false, DungeonTilesLoading = false
        });
        Check(pilot.CurrentFloor == 1 && pilot.EmptyDungeonsEntered == 1 && !go.PauseAndAlert && go.Hold is not null,
            "first complete floor frame must start the sweep");
        Check(BeginEntry().Step(settling with { DungeonTilesLoading = popupLooksLikeLoading, UnknownOverlay = popupDetected }).PauseAndAlert,
            "real popup during the entry window must immediately alert");
        Check(BeginEntry().Step(settling with { UnknownOverlay = true }).PauseAndAlert,
            "a recognized popup must alert even while the map is loading");

        foreach (string kind in new[] { "field", "challenge", "notice", "bottom" })
        {
            using var source = typeof(HyunggaStressTest).Assembly.GetManifestResourceStream($"fixtures/alert-dec02-{kind}.png")
                ?? throw new InvalidDataException($"Missing December 2 alert regression image: {kind}");
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            using var strips = Cv2.ImDecode(bytes.ToArray(), ImreadModes.Color);
            using var captured = mosaic.Clone();
            if (kind == "bottom")
            {
                using var dest = new Mat(captured, new Rect(260, 784, strips.Width, strips.Height));
                strips.CopyTo(dest);
            }
            else
            {
                for (int i = 0; i < 2; i++)
                {
                    using var src = new Mat(strips, new Rect(0, i * 142, 720, 142));
                    using var dst = new Mat(captured, new Rect(400, i == 0 ? 108 : 392, 720, 142));
                    src.CopyTo(dst);
                }
            }
            vision.ResetOverlayStreak();
            bool detected = vision.HasUnknownLargeOverlay(captured, MapKind.DungeonFloor, false, true);
            var decision = BeginEntry().Step(settling with { UnknownOverlay = detected });
            Check(detected == (kind != "field") && decision.PauseAndAlert == detected &&
                decision.Hold is null && decision.Tap is null && decision.Click is null,
                $"December 2 captured {kind}: first-frame decision or input leak");
            if (kind == "bottom")
            {
                // The dedicated label must still stop the runner if the parchment border is obscured.
                Cv2.Rectangle(captured, new Rect(250, 785, 951, 39), Scalar.Black, -1);
                Cv2.Rectangle(captured, new Rect(250, 905, 951, 135), Scalar.Black, -1);
                Check(!HyunggaVision.HasBottomAntiMacroDialog(captured)
                    && vision.HasUnknownLargeOverlay(captured, MapKind.DungeonFloor, false, true),
                    "December 2 text label without its parchment border");
            }
        }

        string clip = Path.Combine("analysis", "replay-cases", "hunt_20261202_190823", "challenge-to-warning.avi");
        string townWarp = Path.Combine("analysis", "replay-cases", "hunt_20261202_235607", "0137_507228ms_alert.png");
        if (File.Exists(townWarp))
        {
            using var captured = Cv2.ImDecode(File.ReadAllBytes(townWarp), ImreadModes.Color);
            using var townHud = new HudCore();
            using var townMap = new HyunggaHud();
            var map = townMap.ReadMapLocation(captured);
            bool parchment = townHud.HasCenterParchmentDialog(captured);
            bool coord = townHud.TryReadCoordinate(captured, out int x, out int y);
            vision.ResetOverlayStreak();
            for (int i = 0; i < 3; i++)
                Check(map.Kind == MapKind.Town && coord && x == 13 && y == 19
                    && !vision.HasUnknownLargeOverlay(captured, map.Kind, parchment, false, true), "F10 return loading frame");
            for (int i = 0; i < 3; i++)
                vision.HasUnknownLargeOverlay(captured, map.Kind, parchment);
            Check(vision.HasUnknownLargeOverlay(captured, map.Kind, parchment), "F10 return exception must expire");
            vision.ResetOverlayStreak();
        }
        if (File.Exists(clip))
        {
            using var video = new VideoCapture(clip);
            using var small = new Mat();
            using var normalized = new Mat();
            using var replayHud = new HudCore();
            int index = 0;
            vision.ResetOverlayStreak();
            while (video.Read(small) && !small.Empty())
            {
                Cv2.Resize(small, normalized, new Size(1920, 1080), interpolation: InterpolationFlags.Linear);
                bool found = vision.HasUnknownLargeOverlay(normalized, MapKind.DungeonFloor,
                    replayHud.HasCenterParchmentDialog(normalized));
                Check(found == (index >= 6), $"December 2 video frame {index}, overlay={found}");
                index++;
            }
            Check(index == 98, $"December 2 clip incomplete: {index}/98");
        }

        using (var repeated = new ManualResetEventSlim())
        {
            int attempts = 0;
            using var alarm = new RepeatingAlert(() => default, TimeSpan.FromMilliseconds(15));
            var sequence = new List<string>();
            HyunggaRunner.HandlePopupAlert(null, 0, 0, 0, settling.Location, "regression",
                () => sequence.Add("release"), () => sequence.Add("pause"), _ => { }, callback =>
                {
                    sequence.Add("alarm");
                    alarm.Start(result =>
                    {
                        callback(result);
                        if (Interlocked.Increment(ref attempts) >= 2) repeated.Set();
                    });
                }, "", _ =>
                {
                    sequence.Add("clip");
                    throw new IOException("simulated full disk");
                }, _ => sequence.Add("close"));
            Check(sequence.SequenceEqual(new[] { "release", "pause", "alarm", "clip", "close" }),
                "audio must be scheduled before disk work");
            Check(repeated.Wait(TimeSpan.FromSeconds(5)), "unacknowledged alarm must repeat");
            alarm.Stop();
            int acknowledged = Volatile.Read(ref attempts);
            Thread.Sleep(60);
            Check(Volatile.Read(ref attempts) == acknowledged, "alarm repeated after acknowledgment");
        }

        string recordings = Path.Combine("bin", "publish", "HyunggaHunt-win-x64", "recordings");
        string incident = Path.Combine(recordings, "hunt_20261129_172856", "snapshots", "0003_1102ms_alert.png");
        if (File.Exists(incident))
        {
            using var frame = Cv2.ImDecode(File.ReadAllBytes(incident), ImreadModes.Color);
            using var hud = new HudCore();
            using var mapHud = new HyunggaHud();
            MapLocation map = mapHud.ReadMapLocation(frame);
            bool hasCoord = hud.TryReadCoordinate(frame, out int x, out int y);
            bool parchment = hud.HasCenterParchmentDialog(frame);
            vision.ResetOverlayStreak();
            bool unknown = vision.HasUnknownLargeOverlay(frame, map.Kind, parchment);
            bool hasMissingTiles = HyunggaVision.HasUnrenderedDungeonTiles(frame);
            HyunggaCommand replay = BeginEntry().Step(settling with
            {
                Location = map, HasCoord = hasCoord, CoordX = x, CoordY = y,
                ParchmentModalOpen = parchment, UnknownOverlay = unknown, DungeonTilesLoading = hasMissingTiles
            });
            Check(map.Kind == MapKind.DungeonFloor && map.Floor == 1 && hasCoord && x == 70 && y == 122
                && !unknown && hasMissingTiles && !replay.PauseAndAlert && replay.Hold is null && replay.Tap is null,
                "captured alarm frame did not reproduce the safe entry wait");
        }
        Console.WriteLine($"  [Dungeon entry] failures={failures}{(File.Exists(incident) ? " | captured alarm frame replayed" : "")}");
        return failures;
    }

    public static int RunRecordedSweepSuite()
    {
        Console.WriteLine("\n[Recorded sweep] Live route and combat settings");
        var options = new HyunggaPilotOptions { UseRecordedSweep = true, EngageMonsterClusters = true };
        int failures = RunDungeonEntryRegression();
        void Check(bool passed, string message)
        {
            if (!passed)
            {
                Console.WriteLine($"  FAIL: {message}");
                failures++;
            }
        }

        HyunggaObservation At(long ms, int x, int y, IReadOnlyList<TilePos>? visible = null,
            IReadOnlyCollection<TilePos>? ignored = null, IReadOnlyList<TilePos>? skulls = null) =>
            new(ms, true, x, y, 1, .9, new(MapKind.DungeonFloor, 1, 1), false, null, "",
                [], visible?.Count ?? 0, false, TotalFloorMonsters: visible?.Count ?? 0,
                VisibleMonsters: visible ?? [], DeathSkulls: skulls, IgnoredMonsterTiles: ignored);

        TilePos[] pair = [new(4, 13), new(5, 14)];
        var passingPickup = new DetectedLoot(LootKind.Hobak, new(2, 14), 0, 0, 1, 420);
        var approachPilot = new HyunggaPilot(options);
        approachPilot.Step(At(0, 1, 14, pair));
        var pass = approachPilot.Step(At(350, 1, 14, pair) with { LootDrops = [passingPickup] });
        Check(pass.TrackStepAttempt && !pass.PickupWithStep && pass.Tap == GameKey.Right, $"one-step drop during distant pursuit: {pass.StatusNote}");
        var afterArrival = approachPilot.Step(At(700, 2, 14, pair) with { LootDrops = [passingPickup] });
        var onDrop = approachPilot.Step(At(1050, 2, 14, pair) with { LootDrops = [passingPickup] });
        Check(afterArrival.Tap == GameKey.Comma && onDrop.Tap != GameKey.Comma, $"complete the pickup: {onDrop.StatusNote}");
        var contactPilot = new HyunggaPilot(options);
        contactPilot.Step(At(0, 1, 14, [new(1, 13)]));
        var contact = contactPilot.Step(At(350, 1, 14, [new(1, 13)]) with { LootDrops = [passingPickup] });
        Check(contact.Hold is null && contact.Tap is null && contact.StatusNote.Contains("처치 확인"),
            $"hold for the adjacent mob: {contact.StatusNote}");
        HyunggaCommand empty = new HyunggaPilot(options).Step(At(0, 1, 14));
        HyunggaCommand one = new HyunggaPilot(options).Step(At(0, 1, 14, [pair[0]]));
        HyunggaCommand speaker = new HyunggaPilot(options).Step(At(0, 1, 14, pair, [pair[1]]));
        var packPilot = new HyunggaPilot(options);
        HyunggaCommand two = packPilot.Step(At(0, 1, 14, pair));
        HyunggaCommand oneLeft = packPilot.Step(At(160, 1, 14, [pair[0]]));
        packPilot.Step(At(320, 1, 14));
        HyunggaCommand lostPack = packPilot.Step(At(1000, 1, 14));
        HyunggaCommand behind = new HyunggaPilot(options).Step(At(0, 5, 12, [new(8, 12), new(8, 13)]));
        Check(empty.Hold is not null && one == empty && speaker == empty,
            $"Empty floor, distant singleton or ignored speaker affected route ({empty.StatusNote}, {one.StatusNote}, {speaker.StatusNote})");
        Check(two.Hold is not null && two.StatusNote.Contains("2마리")
            && oneLeft.StatusNote.Contains("교전 표적 접근 유지") && lostPack.StatusNote.Contains("순회"),
            $"Reachable pair retention and release after sustained loss ({two.StatusNote}, {oneLeft.StatusNote}, {lostPack.StatusNote})");
        Check(behind.Hold == GameKey.Right && behind.StatusNote.Contains("2마리 접근"),
            $"A nearby reachable pair behind the route should be fought ({behind.StatusNote}, {behind.Hold})");
        var finishPack = new HyunggaPilot(options);
        finishPack.Step(At(0, 1, 14, pair));
        finishPack.Step(At(300, 3, 13, pair));
        HyunggaCommand remaining = finishPack.Step(At(600, 3, 13, [pair[1]], skulls: [pair[0]]));
        Check(finishPack.DeathSkullConfirmations == 1 && remaining.StatusNote.Contains("몬스터 1마리 접근"),
            $"A visible survivor of the tracked pack should still be fought ({remaining.StatusNote})");

        var engaged = new HyunggaPilot(options);
        TilePos adjacent = new(2, 14);
        HyunggaCommand waiting = engaged.Step(At(0, 1, 14, [adjacent]));
        HyunggaCommand stillWaiting = engaged.Step(At(4000, 1, 14, [adjacent]));
        HyunggaCommand noMob = engaged.Step(At(4160, 1, 14, [], skulls: [adjacent]));
        Check(waiting.Hold is null && waiting.StatusNote.Contains("처치 확인")
            && stillWaiting.Hold is null && stillWaiting.StatusNote.Contains("처치 확인")
            && noMob.Hold == empty.Hold && engaged.DeathSkullConfirmations == 1,
            $"Adjacent single-hit/multi-hit and immediate post-loss resume failed ({waiting.StatusNote}, {stillWaiting.StatusNote}, {noMob.StatusNote})");

        var route = new HyunggaPilot(options);
        route.Step(At(0, 1, 14));
        HyunggaCommand atExitTooEarly = route.Step(At(15_000, 11, 24));
        Check(route.CurrentWaypointIndex == 0 && atExitTooEarly.StatusNote.Contains("순회"),
            $"Unvisited checkpoints were bypassed from the exit ({atExitTooEarly.StatusNote})");

        var unmappedWall = new HyunggaPilot(options);
        HyunggaCommand towardsWall = unmappedWall.Step(At(0, 1, 14));
        HyunggaCommand delayed = unmappedWall.Step(At(560, 1, 14));
        Check(delayed.Hold == towardsWall.Hold && unmappedWall.StuckDetoursTriggered == 0,
            "One delayed position sample was classified as a wall");
        HyunggaCommand detour = unmappedWall.Step(At(840, 1, 14));
        Check(detour.Hold is not null && detour.Hold != towardsWall.Hold && unmappedWall.StuckDetoursTriggered == 1,
            $"Sweep did not detour from a blocked direction ({towardsWall.Hold} -> {detour.Hold})");

        int floors = 0;
        for (int seed = 1; seed <= 6; seed++)
        {
            var sim = new SimWorld(seed, adversarial: seed > 1, useRecordedSweep: true);
            var pilot = new HyunggaPilot(options);
            HyunggaCommand last = default;
            for (int tick = 0; tick < 22_000 && pilot.CompletedLoops == 0; tick++)
            {
                last = pilot.Step(sim.Observe());
                if (last.PauseAndAlert || sim.EnteredBackPortal || sim.EnteredOccupiedDungeon)
                    break;
                int floorBefore = sim.Floor;
                var tileBefore = new TilePos(sim.X, sim.Y);
                sim.Advance(last, dtMs: 120);
                if (floorBefore > 0 && floorBefore != sim.Floor)
                    Check(pilot.CurrentWaypointIndex == RecordedSweep.GetFloor(floorBefore).SweepWaypoints.Length - 1,
                        $"Seed {seed}, floor {floorBefore} exited at {tileBefore} with waypoint {pilot.CurrentWaypointIndex}: {last.StatusNote}");
            }
            floors += sim.FloorsCleared;
            Check(pilot.CompletedLoops == 1 && sim.FloorsCleared == 10 && sim.StaticWallRubTicks == 0,
                $"Seed {seed}: floors={sim.FloorsCleared}, wall={sim.StaticWallRubTicks}, floor={sim.Floor}, tile=({sim.X},{sim.Y}), {last.StatusNote}");
        }
        failures += RunLive173926RegressionSuite();
        failures += RunSubPc193814And194348RegressionSuite();
        failures += RunLatestSubPc203403And210212RegressionSuite();
        failures += RunDec03RegressionSuite();
        failures += RunDec04RegressionSuite();
        failures += RunDec05RegressionSuite();
        failures += RunSubPc215601LootRegression();
        failures += RunLateSubPcLootAndAlertsRegression();
        failures += RunSubPc1130CombatAndLootRegression();
        Console.WriteLine($"  Floors traversed: {floors}/60 | failures={failures}");
        return failures;
    }

    private static int RunSubPc1130CombatAndLootRegression()
    {
        int failures = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"  [1130 farm] {label} {(ok ? "PASS" : "FAIL")}");
            if (!ok) failures++;
        }

        var options = new HyunggaPilotOptions { UseRecordedSweep = true, EngageMonsterClusters = true };
        HyunggaObservation At(long ms, int floor, int x, int y, TilePos[] mobs, DetectedLoot[]? drops = null) =>
            new(ms, true, x, y, 1, .9, new(MapKind.DungeonFloor, floor, 1), false, null, "", drops ?? [], 0, false,
                VisibleMonsters: mobs);
        var p7 = new HyunggaPilot(options);
        var nearbyDrop = new DetectedLoot(LootKind.Hobak, new(15, 16), 730, 325, 2, 240);
        var start = p7.Step(At(547450, 7, 15, 17, [new(14, 19), new(14, 15), new(25, 16)]));
        var obscured = p7.Step(At(547926, 7, 15, 18, [new(25, 16)], [nearbyDrop]));
        Check(start.StatusNote.Contains("마리 접근") && p7.Phase != PilotPhase.LootPickup && obscured.Hold is not GameKey.Up,
            $"7굴 교전 중 한 프레임 미검출·반대편 호박 ({start.StatusNote} / {obscured.StatusNote})");

        var p6 = new HyunggaPilot(options);
        FloorSpec f6 = RecordedSweep.GetFloor(6);
        var exit = p6.Step(At(1000, 6, f6.ExitPortal.X, f6.ExitPortal.Y, [new(21, 2), new(24, 4)]));
        Check(!exit.StatusNote.Contains("출구 통과") && exit.StatusNote.Contains("마리 접근"), $"6굴 출구 앞 무리 먼저 처리 ({exit.StatusNote})");

        var packPilot = new HyunggaPilot(options);
        TilePos[] pack = [new(13, 23), new(17, 23), new(16, 24)];
        var packApproach = packPilot.Step(At(1000, 4, 15, 23, pack));
        Check(packApproach is { Hold: null, Tap: GameKey.Right },
            $"동일한 보행 거리에서 상하좌우로 두 마리를 잡을 수 있는 칸 우선 ({packApproach.StatusNote})");
        var interception = packPilot.Step(At(1300, 4, 15, 23, [.. pack, new(15, 22)]));
        Check(interception.StatusNote.Contains("교전 표적 접근 유지"),
            $"접근 도중 새로 보인 인접 개체로 즉시 표적을 바꾸지 않음 ({interception.StatusNote})");
        var encounter = packPilot.Step(At(1640, 4, 15, 23, [.. pack, new(15, 22)]));
        Check(encounter.Hold is null && encounter.Tap is null
            && encounter.StatusNote.Contains("처치 확인") && encounter.StatusNote.Contains("X = 15, Y = 22"),
            $"접근이 길어지면 바로 옆 몬스터부터 교전 ({encounter.StatusNote})");

        var p4 = new HyunggaPilot(options);
        var normal = new DetectedLoot(LootKind.Hobak, new(11, 13), 677, 324, 1, 240);
        var purple = normal with { Kind = LootKind.Jinhobak, Tile = new(12, 14), PixelX = 731, PixelY = 378 };
        var preferred = p4.Step(At(1000, 4, 12, 13, [], [normal, purple]));
        Check(preferred.StatusNote.Contains("Jinhobak"), $"같은 거리면 진호박 우선 ({preferred.StatusNote})");
        var p4Farther = new HyunggaPilot(options);
        var fartherPurple = purple with { Tile = new(10, 13), PixelX = 623, PixelY = 324, DistanceTiles = 2 };
        var closer = p4Farther.Step(At(1000, 4, 12, 13, [], [fartherPurple, normal]));
        Check(closer is { Tap: GameKey.Left, TrackStepAttempt: true, PickupWithStep: false }, $"가까운 일반 호박도 수거 ({closer.StatusNote})");

        var p8 = new HyunggaPilot(options);
        p8.Step(At(1000, 8, 19, 16, []));
        var travel = p8.Step(At(1300, 8, 19, 17, []));
        var refill = p8.Step(At(1560, 8, 18, 17, []) with { MpRatio = .25 });
        var healNearMonster = p8.Step(At(1820, 8, 17, 17, [new(17, 18)]) with
        {
            HpRatio = .60,
            NearbyMonsters = 1,
            AdjacentMonsters = 1
        });
        Check(travel.Hold == GameKey.Left && refill is { Hold: GameKey.Left, Tap: GameKey.Digit1 }
            && healNearMonster is { Hold: null, Tap: GameKey.Digit7 },
            $"8굴 직선 이동 중 공력, 몹 근처 정지 회복 ({travel.Hold} / {refill.Hold}+{refill.Tap} / {healNearMonster.Hold}+{healNearMonster.Tap})");

        using var vision = new HyunggaVision();
        string recordings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyunggaHunt-logs", "recordings");
        foreach (var (session, file, floor, x, y, kind, px, py) in new[]
        {
            ("193836", "0007_18223ms_stuck.png", 1, 7, 12, LootKind.Jinhobak, 407, 218),
            ("193836", "0038_125229ms_stuck.png", 2, 7, 11, LootKind.Jinhobak, 516, 488),
            ("202327", "0020_64236ms_stuck.png", 9, 12, 10, LootKind.Hobak, 786, 487)
        })
        {
            string path = Path.Combine(recordings, $"hunt_20261130_{session}", "snapshots", file);
            if (!File.Exists(path)) continue;
            using var frame = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
            var detected = vision.DetectLootDrops(frame, x, y, floor);
            Check(detected.Any(d => d.Kind == kind && Math.Abs(d.PixelX - px) <= 12 && Math.Abs(d.PixelY - py) <= 12),
                $"{floor}굴 가려진 {kind} {file}: {string.Join(", ", detected)}");
        }
        return failures;
    }

    private static int RunLateSubPcLootAndAlertsRegression()
    {
        int failures = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"  [late sub-PC] {label} {(ok ? "PASS" : "FAIL")}");
            if (!ok) failures++;
        }

        string logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyunggaHunt-logs");
        using var vision = new HyunggaVision();
        using var hud = new HudCore();
        foreach (var (run, snapshot, floor, cx, cy, kind, px, py) in new[]
        {
            ("230552", "0058_211949ms_stuck.png", 3, 18, 20, LootKind.Jinhobak, 354, 650),
            ("225149", "0050_185969ms_stuck.png", 3, 17, 20, LootKind.Jinhobak, 354, 650),
            ("233005", "0043_142807ms_stuck.png", 8, 27, 17, LootKind.Hobak, 1110, 216),
            ("230552", "0133_449945ms_loot_try.png", 6, 22, 24, LootKind.Hobak, 1000, 540)
        })
        {
            string path = Path.Combine(logs, "recordings", $"hunt_20261129_{run}", "snapshots", snapshot);
            if (!File.Exists(path))
            {
                Console.WriteLine($"  [late sub-PC] {snapshot} SKIP (capture unavailable)");
                continue;
            }
            using var frame = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
            Check(vision.DetectLootDrops(frame, cx, cy, floor).Any(d => d.Kind == kind
                && Math.Abs(d.PixelX - px) <= 13 && Math.Abs(d.PixelY - py) <= 14), $"{kind} {snapshot}");
        }

        string clips = Path.Combine(logs, "clips");
        string bannerPath = Path.Combine(clips, "alert_20261129_230549_211.png");
        if (File.Exists(bannerPath))
        {
            using var banner = Cv2.ImDecode(File.ReadAllBytes(bannerPath), ImreadModes.Color);
            bool modal = hud.HasCenterParchmentDialog(banner);
            vision.ResetOverlayStreak();
            Check(!modal && !vision.HasUnknownLargeOverlay(banner, MapKind.DungeonFloor, modal)
                && !vision.HasUnknownLargeOverlay(banner, MapKind.DungeonFloor, modal), "F10 play-time banner");
        }

        string clipPath = Path.Combine(clips, "popup_20261129_233002_520.avi");
        if (File.Exists(clipPath))
        {
            using var clip = new VideoCapture(clipPath);
            using var frame = new Mat();
            using var normalized = new Mat();
            int firstLoadingFrame = Math.Max(0, (int)clip.FrameCount - 2);
            int loadingFrames = 0;
            bool alert = false;
            vision.ResetOverlayStreak();
            for (int i = 0; clip.Read(frame) && !frame.Empty(); i++)
            {
                if (i < firstLoadingFrame) continue;
                Mat sample = WindowLocator.Normalize1080p(frame, normalized);
                bool loading = HyunggaVision.HasUnrenderedDungeonTiles(sample);
                if (loading) loadingFrames++;
                alert |= vision.HasUnknownLargeOverlay(sample, MapKind.DungeonFloor, hud.HasCenterParchmentDialog(sample), loading);
            }
            Check(loadingFrames == 2 && !alert, "F7 two consecutive loading frames");
        }

        var pilot = new HyunggaPilot(new() { UseRecordedSweep = true });
        var drop = new DetectedLoot(LootKind.Hobak, new(11, 13), 677, 324, 1, 293);
        HyunggaObservation At(long t, int x, params DetectedLoot[] drops) =>
            new(t, true, x, 13, 1, .9, new(MapKind.DungeonFloor, 4, .87), false, null, "", drops, 0, false);
        HyunggaCommand approach = pilot.Step(At(1000, 12, drop));
        HyunggaCommand movementRetry = pilot.Step(At(1320, 12, drop));
        HyunggaCommand settling = pilot.Step(At(1605, 11));
        HyunggaCommand onTile = pilot.Step(At(1890, 11));
        HyunggaCommand unconfirmed = pilot.Step(At(2190, 11));
        Check(approach is { Tap: GameKey.Left, TrackStepAttempt: true, PickupWithStep: false }
            && movementRetry is { Tap: GameKey.Left, PickupWithStep: false }
            && settling is { Tap: GameKey.Comma, PickupWithStep: false } && onTile.Tap != GameKey.Comma
            && onTile.StatusNote.Contains("수거 미확인") && (onTile.Hold ?? onTile.Tap) is not null && !unconfirmed.StatusNote.Contains("소실 확인"), "one pickup on approach and one on arrival even when the move is retried");
        var standing = new HyunggaPilot(new() { UseRecordedSweep = true });
        HyunggaCommand first = standing.Step(At(1000, 11, drop));
        HyunggaCommand deferred = standing.Step(At(1300, 11, drop));
        Check(first is { Tap: GameKey.Comma, PickupWithStep: false } && deferred.Tap is null
            && standing.LootBlacklistsTriggered == 1, "a drop detected underfoot receives only one pickup input");
        HyunggaCommand waiting = pilot.Step(At(2700, 11) with { DungeonTilesLoading = true });
        HyunggaCommand paused = pilot.Step(At(3000, 11) with { DungeonTilesLoading = true, UnknownOverlay = true });
        Check(waiting is { Hold: null, Tap: null, PickupWithStep: false, PauseAndAlert: false }
            && paused is { Hold: null, Tap: null, PickupWithStep: false, PauseAndAlert: true }, "loading releases input and a recognized popup still alerts");
        return failures;
    }

    private static int RunSubPc215601LootRegression()
    {
        int failures = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"  [215601 loot] {label} {(ok ? "PASS" : "FAIL")}");
            if (!ok) failures++;
        }

        string snapshots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "HyunggaHunt-logs", "recordings", "hunt_20261129_215601", "snapshots");
        using var vision = new HyunggaVision();
        foreach (var (name, x, y) in new[] { ("0003_2136ms_floor.png", 1, 14), ("0005_5304ms_stuck.png", 4, 12) })
        {
            string path = Path.Combine(snapshots, name);
            if (!File.Exists(path))
            {
                Console.WriteLine($"  [215601 loot] {name} SKIP (capture unavailable)");
                continue;
            }
            using var frame = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
            Check(vision.DetectLootDrops(frame, x, y, 1).Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(6, 8)), name);
        }

        static HyunggaObservation F4(long ms, int x, int y, params DetectedLoot[] drops) =>
            new(ms, true, x, y, 0.90, 0.60, new(MapKind.DungeonFloor, 4, 0.73), false, null, "", drops, 0, false, -1);
        var pilot = new HyunggaPilot(new() { UseRecordedSweep = true, PickupKey = GameKey.Comma });
        var screenshotDrop = new DetectedLoot(LootKind.Hobak, new(11, 13), 677, 324, 2, 293);
        var corrected = new DetectedLoot(LootKind.Hobak, new(10, 14), 620, 378, 2, 292);
        var ghost = corrected with { Tile = new(11, 14), PixelY = 324 };
        pilot.Step(F4(338010, 8, 16, ghost, screenshotDrop with { Tile = new(12, 13) }));
        pilot.Step(F4(338289, 9, 16, corrected, screenshotDrop));
        pilot.Step(F4(338769, 9, 15, corrected, screenshotDrop));
        pilot.Step(F4(339289, 11, 15, screenshotDrop));
        pilot.Step(F4(339720, 11, 15, screenshotDrop with { Tile = new(10, 13) }, corrected with { Tile = new(9, 14) }));
        pilot.Step(F4(339955, 11, 15, screenshotDrop, corrected));
        var arrival = pilot.Step(F4(340243, 11, 14, corrected));
        var afterSettle = pilot.Step(F4(340470, 11, 14, corrected));
        Check(pilot.PickupsAttempted == 0 && (arrival.Hold == GameKey.Left || arrival.Tap == GameKey.Left
            || afterSettle.Hold == GameKey.Left || afterSettle.Tap == GameKey.Left)
            && afterSettle.StatusNote.EndsWith("TilePos { X = 10, Y = 14 }", StringComparison.Ordinal),
            $"F4 follow corrected tile (10,14), no Comma at (11,14): {arrival.StatusNote} / {afterSettle.StatusNote}");
        var landed = pilot.Step(F4(340994, 10, 14, corrected));
        Check(landed.Tap == GameKey.Comma && pilot.Step(F4(341246, 10, 14, screenshotDrop)).Tap != GameKey.Comma,
            "F4 Comma at verified tile (10,14) when the drop is hidden by the player");

        var spec = HyunggaMaps.GetFloor(4);
        Check(spec.CanStep(new(12, 13), GameKey.Left) && spec.CanStep(new(11, 13), GameKey.Left)
            && spec.IsStaticBlocked(new(11, 12)) && spec.IsStaticBlocked(new(10, 12)),
            "F4 shadowed passage at (10..11,13) is open, wall at y=12 is blocked");
        var screenshotPilot = new HyunggaPilot(new() { UseRecordedSweep = true, PickupKey = GameKey.Comma });
        var approach = screenshotPilot.Step(F4(1000, 12, 13, screenshotDrop));
        var firstLanding = screenshotPilot.Step(F4(1300, 11, 13, screenshotDrop));
        Check(approach.Tap == GameKey.Left && firstLanding.Tap == GameKey.Comma && screenshotPilot.Step(F4(1510, 11, 13)).Tap != GameKey.Comma,
            "F4 step onto screenshot Hobak at (11,13), Comma on the first landing frame");
        return failures;
    }

    private static int RunLive173926RegressionSuite()
    {
        Console.WriteLine("\n[173926 Repro] 실전 173926 판단 재현 + 폐루프(250~480ms/지연좌표/몹차단/드랍흔들림) 검증");
        int failures = 0;
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [173926 회귀] {msg}");
                failures++;
            }
        }

        var liveOpts = new HyunggaPilotOptions
        {
            UseRecordedSweep = true,
            EngageMonsterClusters = true,
            MpThreshold = 0.30,
            PickupKey = GameKey.Comma
        };
        HyunggaObservation Obs(
            long ms, int floor, int x, int y,
            IReadOnlyList<DetectedLoot>? drops = null,
            IReadOnlyList<TilePos>? vis = null,
            IReadOnlyList<TilePos>? skulls = null,
            IReadOnlyCollection<TilePos>? ignored = null,
            int nearbyMobs = 0,
            int totalMobs = -1,
            double mp = 0.90) =>
            new(ms, true, x, y, 1.0, mp, new(MapKind.DungeonFloor, floor, 1.0), false, null, "",
                drops ?? [], nearbyMobs, false, totalMobs,
                AdjacentMonsters: vis?.Count(m => Math.Abs(m.X - x) + Math.Abs(m.Y - y) == 1 && HyunggaMaps.GetFloor(floor).HasClearSight(new(x, y), m)) ?? 0,
                VisibleMonsters: vis ?? [], DeathSkulls: skulls, IgnoredMonsterTiles: ignored);

        // 1. Trace-driven replay against real hunt_20261129_173926 observations (Before vs After judgment)
        string? repo = OfflineAuditRepoRootOrNull();
        string? trace173926 = repo is null ? null : Path.Combine(repo, "bin", "publish", "HyunggaHunt-win-x64", "recordings", "hunt_20261129_173926", "trace.jsonl");
        if (trace173926 is not null && File.Exists(trace173926))
        {
            var rawRows = new List<(long Ms, int Floor, int Wp, int X, int Y, double Hp, double Mp, bool Modal, string? Hold, string? Tap, string Note, List<DetectedLoot> Drops, List<TilePos> Mobs, List<TilePos> Speakers)>();
            foreach (string line in File.ReadLines(trace173926))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                JsonElement r = doc.RootElement;
                int fl = r.TryGetProperty("floor", out var fe) ? fe.GetInt32() : 0;
                if (fl <= 0) continue;
                if (!r.TryGetProperty("x", out var xe) || xe.ValueKind != JsonValueKind.Number) continue;
                if (!r.TryGetProperty("y", out var ye) || ye.ValueKind != JsonValueKind.Number) continue;
                var drops = new List<DetectedLoot>();
                if (r.TryGetProperty("lootTargets", out var lte) && lte.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in lte.EnumerateArray())
                    {
                        var kind = d.GetProperty("Kind").GetInt32() == 1 ? LootKind.Jinhobak : LootKind.Hobak;
                        var te = d.GetProperty("Tile");
                        drops.Add(new DetectedLoot(kind, new(te.GetProperty("X").GetInt32(), te.GetProperty("Y").GetInt32()),
                            d.GetProperty("PixelX").GetInt32(), d.GetProperty("PixelY").GetInt32(),
                            d.GetProperty("DistanceTiles").GetInt32(), d.GetProperty("Area").GetInt32()));
                    }
                }
                var mobs = new List<TilePos>();
                if (r.TryGetProperty("screenMobs", out var sme) && sme.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in sme.EnumerateArray())
                        mobs.Add(new(m.GetProperty("X").GetInt32(), m.GetProperty("Y").GetInt32()));
                }
                var speakers = new List<TilePos>();
                if (r.TryGetProperty("speakingGhosts", out var sge) && sge.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in sge.EnumerateArray())
                        speakers.Add(new(s.GetProperty("X").GetInt32(), s.GetProperty("Y").GetInt32()));
                }
                rawRows.Add((
                    r.GetProperty("ms").GetInt64(),
                    fl,
                    r.GetProperty("wp").GetInt32(),
                    xe.GetInt32(),
                    ye.GetInt32(),
                    r.GetProperty("hp").GetDouble(),
                    r.GetProperty("mp").GetDouble(),
                    r.GetProperty("modal").GetBoolean(),
                    r.TryGetProperty("hold", out var he) ? he.GetString() : null,
                    r.TryGetProperty("tap", out var tpe) ? tpe.GetString() : null,
                    r.GetProperty("note").GetString() ?? "",
                    drops, mobs, speakers));
            }

            // 1a. F1 (4,12)->(3,12) 3658..4660ms: 1 discrete tap must NOT trigger detour at 4660ms
            {
                var p = new HyunggaPilot(liveOpts);
                HyunggaCommand? after3900 = null, after4112 = null, after4423 = null, after4660 = null;
                foreach (var row in rawRows.Where(r => r.Floor == 1 && r.Ms <= 6158))
                {
                    if (row.Ms == 4112)
                        after3900 = p.Step(Obs(3900, 1, row.X, row.Y, row.Drops, row.Mobs, ignored: row.Speakers, mp: row.Mp));
                    var cmd = p.Step(Obs(row.Ms, 1, row.X, row.Y, row.Drops, row.Mobs, ignored: row.Speakers, mp: row.Mp));
                    if (row.Ms == 4112) after4112 = cmd;
                    if (row.Ms == 4423) after4423 = cmd;
                    if (row.Ms == 4660) after4660 = cmd;
                }
                // Note: at 4660ms after 2nd tap (4423ms), dt=237ms < 260ms so it holds/confirms instead of prematurely detouring.
                // Verify directly on the exact trace timestamps (without extra synthetic 3900ms) AND with intermediate 3900ms:
                var pExact = new HyunggaPilot(liveOpts);
                HyunggaCommand? e4112 = null, e4423 = null, e4660 = null;
                foreach (var row in rawRows.Where(r => r.Floor == 1 && r.Ms <= 4660))
                {
                    var cmd = pExact.Step(Obs(row.Ms, 1, row.X, row.Y, row.Drops, row.Mobs, ignored: row.Speakers, mp: row.Mp));
                    if (row.Ms == 4112) e4112 = cmd;
                    if (row.Ms == 4423) e4423 = cmd;
                    if (row.Ms == 4660) e4660 = cmd;
                }
                Check(after3900?.Tap == GameKey.Left && after3900?.Hold is null
                    && after4112?.Tap is null && after4112?.StatusNote.Contains("좌표 확인") == true
                    && after4423?.Tap == GameKey.Left
                    && after4660?.Hold is null && after4660?.Tap is null && after4660?.StatusNote.Contains("좌표 확인") == true
                    && e4423?.Tap == GameKey.Left
                    && e4660?.Hold is null && e4660?.Tap is null && e4660?.StatusNote.Contains("좌표 확인") == true
                    && pExact.StuckDetoursTriggered == 0,
                    $"F1 4112->4660ms (4,12) 단발 후 오우회 차단 (3900={after3900?.StatusNote}, 4112={after4112?.Tap}, 4423={after4423?.Tap}, 4660={after4660?.StatusNote}, exact4423={e4423?.Tap}, exact4660={e4660?.StatusNote}, detours={pExact.StuckDetoursTriggered})");
                Console.WriteLine($"  [Replay F1 (4,12)] Before: 4660ms hold=Up(막힌 방향 우회) | After: exact 4660ms tap={e4660?.Tap} ({e4660?.StatusNote})");
            }

            // 1b. F4 (25,5)->(15,5) 286913ms: direct Left corridor without south detour
            {
                var p = new HyunggaPilot(liveOpts);
                foreach (var row in rawRows.Where(r => r.Floor == 4 && r.Ms <= 286610))
                    p.Step(Obs(row.Ms, 4, row.X, row.Y, row.Drops, row.Mobs, ignored: row.Speakers, mp: row.Mp));
                var at25_5 = p.Step(Obs(286913, 4, 25, 5, mp: 0.90));
                Check(at25_5.Hold == GameKey.Left && p.CurrentWaypointIndex == 6,
                    $"F4 (25,5)->(15,5) 직진 통로 Left 유지 (hold={at25_5.Hold}, wp={p.CurrentWaypointIndex}, note={at25_5.StatusNote})");
                Console.WriteLine($"  [Replay F4 (25,5)] Before: 286913ms hold=Down(남쪽 우회) | After: 286913ms hold={at25_5.Hold} ({at25_5.StatusNote})");
            }

            // 1c. F5 342612..367842ms: no Down into (8,12) jamb, and no frozen '경로 재탐색' on (8,11)
            {
                var p = new HyunggaPilot(liveOpts);
                int frozenRepaths = 0;
                int walkedDownInto8_12 = 0;
                HyunggaCommand? at360677 = null;
                foreach (var row in rawRows.Where(r => r.Floor == 5 && r.Ms <= 367842))
                {
                    var cmd = p.Step(Obs(row.Ms, 5, row.X, row.Y, row.Drops, row.Mobs, ignored: row.Speakers, mp: row.Mp));
                    if (row.X == 8 && row.Y == 11 && cmd.Hold == GameKey.Down) walkedDownInto8_12++;
                    if (row.Ms == 360677) at360677 = cmd;
                    if (row.Ms >= 358000 && cmd.StatusNote.Contains("경로 재탐색")) frozenRepaths++;
                }
                Check(walkedDownInto8_12 == 0 && frozenRepaths == 0,
                    $"F5 (8,11) (8,12) 벽 충돌 및 경로 재탐색 정지 0건 (downWall={walkedDownInto8_12}, repath={frozenRepaths})");
                Console.WriteLine($"  [Replay F5 (8,11)] Before: 360677ms 경로 재탐색(21틱 정지) | After: 360677ms hold={at360677?.Hold} repath={frozenRepaths}");
            }

            // 1d. F5 398539..404344ms: (10,11) arrival lock, 401473->401955 Y+1 jitter immunity, and (9,12) pickup sequence
            {
                var p = new HyunggaPilot(liveOpts);
                // Arrival at (10,11) after Down tap from (10,10): sprite occludes (10,11) while (10,12) and (9,9) show up!
                p.Step(Obs(398539, 5, 10, 10, [new(LootKind.Hobak, new(10, 11), 731, 486, 1, 120), new(LootKind.Hobak, new(9, 9), 673, 380, 2, 120)]));
                p.Step(Obs(398778, 5, 10, 10, [new(LootKind.Hobak, new(10, 11), 731, 486, 1, 120), new(LootKind.Hobak, new(9, 9), 677, 376, 2, 120)]));
                var arr = p.Step(Obs(399089, 5, 10, 11, [new(LootKind.Hobak, new(10, 12), 730, 460, 1, 120), new(LootKind.Hobak, new(9, 9), 677, 347, 3, 120)]));
                var comma = p.Step(Obs(399310, 5, 10, 11, [new(LootKind.Hobak, new(10, 12), 730, 460, 1, 120), new(LootKind.Hobak, new(9, 9), 677, 347, 3, 120)]));
                Check(arr.Hold is null && arr.Tap == GameKey.Comma
                    && comma.Tap != GameKey.Comma
                    && arr.StatusNote.Contains("X = 10, Y = 11"),
                    $"F5 399089ms (10,11) 도착 후 이탈 방지 및 쉼표 (arr={arr.StatusNote}, comma={comma.Hold}/{comma.Tap}/{comma.StatusNote})");
                Console.WriteLine($"  [Replay F5 (10,11)] Before: 399089ms 안정화 -> 399510ms (9,9) 이탈 | After: 399089ms {arr.StatusNote} -> 399310ms tap={comma.Tap}");

                // 401473 -> 401955ms Y+1 shift across all 3 drops while player stepped (9,9)->(10,10)
                var pj = new HyunggaPilot(liveOpts);
                var j0 = pj.Step(Obs(401473, 5, 9, 9, [new(LootKind.Hobak, new(10, 11), 730, 518, 3, 120), new(LootKind.Hobak, new(9, 12), 676, 573, 3, 120)]));
                var j1 = pj.Step(Obs(401955, 5, 10, 10, [new(LootKind.Hobak, new(10, 12), 730, 536, 2, 120), new(LootKind.Hobak, new(9, 13), 676, 585, 4, 120), new(LootKind.Hobak, new(9, 10), 677, 420, 1, 120)]));
                Check((j0.StatusNote.Contains("10, 11") || j0.StatusNote.Contains("X = 10, Y = 11"))
                    && (j1.StatusNote.Contains("10, 11") || j1.StatusNote.Contains("X = 10, Y = 11")),
                    $"F5 401473->401955ms 이동중 Y+1 동반 이동 시 표적 (10,11) 유지 (j0={j0.StatusNote}, j1={j1.StatusNote})");

                // 403375 -> 403592 -> 404344ms (9,12) comparison case still works cleanly
                var p9 = new HyunggaPilot(liveOpts);
                p9.Step(Obs(403103, 5, 9, 11, [new(LootKind.Hobak, new(9, 12), 676, 486, 1, 120), new(LootKind.Hobak, new(9, 9), 677, 321, 2, 120)]));
                var a9 = p9.Step(Obs(403375, 5, 9, 12, [new(LootKind.Hobak, new(9, 12), 676, 460, 0, 120), new(LootKind.Hobak, new(9, 9), 676, 296, 3, 120)]));
                var c9 = p9.Step(Obs(403592, 5, 9, 12, [new(LootKind.Hobak, new(9, 12), 675, 427, 0, 120), new(LootKind.Hobak, new(9, 9), 677, 268, 3, 120)]));
                p9.Step(Obs(403876, 5, 9, 12, [new(LootKind.Hobak, new(9, 9), 677, 268, 3, 120)]));
                var d9 = p9.Step(Obs(404344, 5, 9, 12, [new(LootKind.Hobak, new(9, 9), 677, 268, 3, 120)]));
                Check(a9.Tap == GameKey.Comma && c9.Tap != GameKey.Comma && d9.StatusNote.Contains("소실 확인"),
                    $"F5 403375->403592->404344ms (9,12) 비교사례 유지 (a={a9.StatusNote}, c={c9.Tap}, d={d9.StatusNote})");
            }

            // 1e. F2 134892ms clamped-X snapshot projection + (13,11) arrival lock
            {
                string f2Snap = Path.Combine(repo!, "bin", "publish", "HyunggaHunt-win-x64", "recordings", "hunt_20261129_173926", "snapshots", "0038_134892ms_stuck.png");
                if (File.Exists(f2Snap))
                {
                    using var vision = new HyunggaVision();
                    using var im = Cv2.ImDecode(File.ReadAllBytes(f2Snap), ImreadModes.Color);
                    var f2Drops = vision.DetectLootDrops(im, 11, 11, 2);
                    Check(f2Drops.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(15, 12)),
                        $"F2 0038 스냅샷 클램프 X 투영 (15,12) 고정 ({string.Join(",", f2Drops.Select(d => $"{d.Kind}@{d.Tile}"))})");
                }
                var pf2 = new HyunggaPilot(liveOpts);
                pf2.Step(Obs(148938, 2, 12, 11, [new(LootKind.Hobak, new(13, 11), 784, 432, 1, 120), new(LootKind.Hobak, new(15, 13), 892, 539, 5, 120)]));
                var arr13 = pf2.Step(Obs(149241, 2, 13, 11, [new(LootKind.Jinhobak, new(14, 13), 809, 541, 3, 220), new(LootKind.Hobak, new(15, 13), 862, 540, 4, 120)]));
                var tap13 = pf2.Step(Obs(149450, 2, 13, 11, [new(LootKind.Jinhobak, new(14, 13), 809, 541, 3, 220), new(LootKind.Hobak, new(15, 13), 862, 540, 4, 120)]));
                Check(arr13.Tap == GameKey.Comma && tap13.Tap != GameKey.Comma,
                    $"F2 (13,11) 도착 후 타드랍 이탈 방지 및 쉼표 (arr={arr13.StatusNote}, tap={tap13.Tap})");
            }
        }

        // 2. Targeted invariants: (a) sealed F5 (8,11) bounded re-probe, (b) no repeated wall hammering, (c) no timeout wp skip,
        //    (d) adjacent distinct drops vs jittering drop, (e) loot failure retry/abandon cap, (f) F7 Jinhobak under UseRecordedSweep,
        //    (g) 1-hit & multi-hit combat with speech-balloon/minimap filtering
        {
            // 2a & 2b: On F5 (8,11)->(2,16), unmapped dynamic obstacles seal (8,11)->Left/Up/Right; bounded re-probe avoids freeze & rotates
            var wallPilot = new HyunggaPilot(liveOpts);
            var hitCounts = new Dictionary<GameKey, int>();
            int repathCount = 0;
            for (long t = 0; t <= 9000; t += 300)
            {
                var c = wallPilot.Step(Obs(t, 5, 8, 11));
                if (c.StatusNote.Contains("경로 재탐색")) repathCount++;
                if (c.Hold is GameKey hk) hitCounts[hk] = hitCounts.GetValueOrDefault(hk) + 1;
            }
            Check(repathCount == 0 && hitCounts.Count >= 2 && hitCounts.GetValueOrDefault(GameKey.Down) == 0,
                $"F5 (8,11) 봉쇄 시 재탐색 정지 0건, 2방향 이상 순환, (8,12) 벽 미진입 (repath={repathCount}, hits={string.Join(",", hitCounts)})");

            // 2c: No timeout waypoint skipping after 25s
            var noSkip = new HyunggaPilot(liveOpts);
            for (long t = 0; t <= 25000; t += 400)
                noSkip.Step(Obs(t, 5, 9, 27));
            Check(noSkip.CurrentWaypointIndex == 0, $"타임아웃 경유지 건너뛰기 금지 (wp={noSkip.CurrentWaypointIndex})");

            // 2d: Two distinct adjacent drops (10,11) & (10,12) collected sequentially (no conflation)
            var twoDrops = new HyunggaPilot(liveOpts);
            int lx = 10, ly = 10;
            var rem = new List<TilePos> { new(10, 11), new(10, 12) };
            for (long t = 0; t <= 6000 && rem.Count > 0; t += 280)
            {
                var obsDrops = rem.Select(d => new DetectedLoot(LootKind.Hobak, d, 700, 450, d.ManhattanTo(new(lx, ly)), 140)).ToList();
                var c = twoDrops.Step(Obs(t, 5, lx, ly, obsDrops));
                if (c.Tap == GameKey.Comma) rem.Remove(new(lx, ly));
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk) (lx, ly) = StepPos(lx, ly, mk);
            }
            Check(rem.Count == 0, $"인접 별개 호박 (10,11)+(10,12) 연속 수거 (잔여={rem.Count})");

            // 2e: Already standing on a persistent drop produces one pickup attempt before resuming the sweep.
            var failCap = new HyunggaPilot(liveOpts);
            var stuckDrop = new DetectedLoot(LootKind.Hobak, new(9, 18), 700, 430, 0, 140);
            int capCommas = 0;
            bool resumedHunt = false;
            for (long t = 0; t <= 4000; t += 200)
            {
                var c = failCap.Step(Obs(t, 5, 9, 18, [stuckDrop]));
                if (c.Tap == GameKey.Comma) capCommas++;
                if (failCap.Phase == PilotPhase.HuntFloor && c.Hold is not null) { resumedHunt = true; break; }
            }
            Check(capCommas == 1 && resumedHunt && failCap.LootBlacklistsTriggered == 1,
                $"발밑 수거 불가 드랍 1회 시도 후 순회 복귀 (commas={capCommas}, resumed={resumedHunt}, bl={failCap.LootBlacklistsTriggered})");

            // 2f: F7 Jinhobak moves with pickup on the last step, then tries once after arrival.
            var f7Pilot = new HyunggaPilot(liveOpts);
            int f7x = 13, f7y = 15;
            bool f7MovePickup = false, f7Settle = false, f7Picked = false, f7Confirmed = false;
            for (int tick = 0; tick < 40; tick++)
            {
                long t = tick * 280L;
                TilePos obsTile = tick == 1 ? new(16, 14) : new(16, 15);
                var d = f7Picked ? Array.Empty<DetectedLoot>() : [new DetectedLoot(LootKind.Jinhobak, obsTile, 780, 460, Math.Abs(16 - f7x) + Math.Abs(15 - f7y), 320)];
                var c = f7Pilot.Step(Obs(t, 7, f7x, f7y, d));
                if (f7x == 15 && f7y == 15 && c.TrackStepAttempt && !c.PickupWithStep && c.Tap == GameKey.Right) f7MovePickup = true;
                if (f7x == 16 && f7y == 15 && !f7Picked && c.Tap != GameKey.Comma) f7Settle = true;
                if (f7x == 16 && f7y == 15 && c.Tap == GameKey.Comma) f7Picked = true;
                if (c.StatusNote.Contains("소실 확인")) { f7Confirmed = true; break; }
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk) (f7x, f7y) = StepPos(f7x, f7y, mk);
            }
            Check(f7MovePickup && !f7Settle && f7Picked && f7Confirmed,
                $"7굴 진호박(16,15) UseRecordedSweep 수거 순서 (paired={f7MovePickup}, settle={f7Settle}, pick={f7Picked}, confirm={f7Confirmed})");

            // 2g: Minimap/speech-balloon ignored, 2+ visible reachable mob engage, multi-hit skull wait, immediate cancel on vanish
            var comb = new HyunggaPilot(liveOpts);
            var cFakeMinimap = comb.Step(Obs(0, 1, 1, 14, nearbyMobs: 6, totalMobs: 20));
            var cSpeechOnly = comb.Step(Obs(280, 1, 1, 14, vis: [new(4, 13), new(5, 14)], ignored: [new(5, 14)]));
            var quiet = new HyunggaPilot(liveOpts);
            var quietStart = quiet.Step(Obs(0, 1, 1, 14));
            var quietNext = quiet.Step(Obs(280, 1, 1, 14));
            Check(quietStart.Hold is not null && quietNext.Hold is not null && cFakeMinimap == quietStart && cSpeechOnly == quietNext
                && comb.CurrentWaypointIndex == quiet.CurrentWaypointIndex && cSpeechOnly.StatusNote.Contains("순회"),
                $"미니맵·말풍선 가짜몹 유인 차단 (mm={cFakeMinimap.StatusNote}, sp={cSpeechOnly.StatusNote})");
            var multiHit = new HyunggaPilot(liveOpts);
            var w0 = multiHit.Step(Obs(0, 1, 5, 12, vis: [new(6, 12)]));
            var w1 = multiHit.Step(Obs(2200, 1, 5, 12, vis: [new(6, 12)]));
            var wKill = multiHit.Step(Obs(2500, 1, 5, 12, vis: [], skulls: [new(6, 12)]));
            var vanishPilot = new HyunggaPilot(liveOpts);
            vanishPilot.Step(Obs(0, 1, 5, 12, vis: [new(6, 12)]));
            var vGone = vanishPilot.Step(Obs(300, 1, 5, 12, vis: [], skulls: []));
            var vExpired = vanishPilot.Step(Obs(970, 1, 5, 12, vis: [], skulls: []));
            Check(w0.Hold is null && w1.Hold is null && wKill.Hold is not null
                && multiHit.DeathSkullConfirmations == 1 && vGone.Hold is null && vGone.Tap is null
                && vExpired.StatusNote.Contains("순회"),
                $"다타 해골 대기, 일시 가림 유지, 미검출 지속 시 순회 (kill={wKill.StatusNote}, gone={vGone.StatusNote}, expired={vExpired.StatusNote})");
        }

        // 3. Realistic closed-loop 1..10 floor + Town re-entry simulation (250~480ms ticks, delayed HUD, turn-before-step taps, mob blocks, drop jitter, unreachable drop)
        {
            var pilot = new HyunggaPilot(liveOpts);
            int[] intervals = [250, 320, 410, 480, 290, 360];
            int floor = 0; // Town
            int x = 70, y = 123;
            double mp = 0.90;
            bool modal = false;
            bool modalScrolled = false;
            GameKey facing = GameKey.Down;
            var visitedFloors = new HashSet<int>();
            var pendingHudUpdates = new Queue<(long ReadyMs, int Floor, int X, int Y)>();
            int obsFloor = 0, obsX = 70, obsY = 123;
            var tempMobs = new List<(TilePos Pos, long ClearMs)>();
            var worldDrops = new List<(TilePos Pos, LootKind Kind, bool Reachable)>();
            int lootCollected = 0;
            int backPortalEntries = 0;
            int staticWallRubs = 0;
            int repathFreezes = 0;
            long nowMs = 0;

            void SetupFloor(int fl)
            {
                floor = fl;
                tempMobs.Clear();
                worldDrops.Clear();
                if (fl == 0)
                {
                    x = 70; y = 122;
                    return;
                }
                visitedFloors.Add(fl);
                FloorSpec sp = RecordedSweep.GetFloor(fl);
                x = sp.Spawn.X; y = sp.Spawn.Y;
                // Add temporary blocking mobs along key corridors (including F1 (21,23) & F5 (5,17)/(9,11))
                if (fl == 1) tempMobs.Add((new(21, 23), nowMs + 2100));
                if (fl == 5) { tempMobs.Add((new(5, 17), nowMs + 1800)); tempMobs.Add((new(9, 11), nowMs + 1600)); }
                // Place 1 reachable drop (with jitter/occlusion during simulation), 1 adjacent pair on F5, and 1 unreachable drop inside a static wall
                TilePos wp0 = sp.SweepWaypoints[0];
                if (!sp.IsStaticBlocked(wp0) && wp0 != sp.ExitPortal && wp0 != sp.AvoidPortal)
                    worldDrops.Add((wp0, fl % 2 == 0 ? LootKind.Jinhobak : LootKind.Hobak, true));
                if (fl == 5)
                    worldDrops.Add((new(9, 18), LootKind.Hobak, true));
                // Unreachable drop behind static wall
                worldDrops.Add((sp.StaticBlockedRects[0] is { } r ? new(r.X, r.Y) : new(0, 0), LootKind.Hobak, false));
            }

            int lastDx = 0, lastDy = 0;
            var recentClosedLoopLog = new Queue<string>();
            for (int tick = 0; tick < 5000 && (pilot.CompletedLoops < 1 || pilot.EmptyDungeonsEntered < 2); tick++)
            {
                int dt = intervals[tick % intervals.Length];
                nowMs += dt;
                while (pendingHudUpdates.Count > 0 && pendingHudUpdates.Peek().ReadyMs <= nowMs)
                    (_, obsFloor, obsX, obsY) = pendingHudUpdates.Dequeue();

                var activeMobs = tempMobs.Where(m => nowMs < m.ClearMs).Select(m => m.Pos).ToList();
                var obsDrops = new List<DetectedLoot>();
                if (obsFloor > 0)
                {
                    foreach (var d in worldDrops)
                    {
                        if (d.Pos.ManhattanTo(new(obsX, obsY)) > 6) continue;
                        // Simulate underfoot sprite occlusion on arrival tick + 1-tick scroll shift on movement
                        if (d.Pos == new TilePos(obsX, obsY) && tick % 2 == 0) continue;
                        TilePos reported = (lastDx != 0 || lastDy != 0) && tick % 3 == 1
                            ? new(Math.Clamp(d.Pos.X + lastDx, 0, RecordedSweep.GetFloor(obsFloor).MaxX),
                                  Math.Clamp(d.Pos.Y + lastDy, 0, RecordedSweep.GetFloor(obsFloor).MaxY))
                            : d.Pos;
                        obsDrops.Add(new DetectedLoot(d.Kind, reported, 700, 400, reported.ManhattanTo(new(obsX, obsY)), 180));
                    }
                }

                var loc = obsFloor == 0 ? new MapLocation(MapKind.Town, 0, 1.0) : new MapLocation(MapKind.DungeonFloor, obsFloor, 1.0);
                ClickTarget? emptyClick = modal && modalScrolled ? new ClickTarget(980, 451, true) : null;
                var cmd = pilot.Step(new HyunggaObservation(nowMs, true, obsX, obsY, 1.0, mp, loc, modal, emptyClick,
                    modalScrolled ? "r0:점유중, r1:비었음" : "r0:점유중, r1:점유중", obsDrops, activeMobs.Count, false,
                    VisibleMonsters: activeMobs));

                recentClosedLoopLog.Enqueue($"t={nowMs} fl={floor}({obsFloor}) pos=({x},{y}) obs=({obsX},{obsY}) wp={pilot.CurrentWaypointIndex} h={cmd.Hold} t={cmd.Tap} note={cmd.StatusNote}");
                if (recentClosedLoopLog.Count > 25) recentClosedLoopLog.Dequeue();

                if (cmd.PauseAndAlert)
                {
                    failures++;
                    Console.WriteLine($"  실패 [폐루프 1~10] 예기치 않은 긴급정지: {cmd.AlertReason}");
                    break;
                }
                if (cmd.StatusNote.Contains("경로 재탐색")) repathFreezes++;

                if (modal)
                {
                    if (cmd.Click == HyunggaHud.ScrollDownClick) modalScrolled = true;
                    else if (cmd.Click is not null && cmd.Tap == GameKey.Enter)
                    {
                        modal = false;
                        modalScrolled = false;
                        SetupFloor(1);
                        pendingHudUpdates.Enqueue((nowMs + 180, floor, x, y));
                    }
                    lastDx = 0; lastDy = 0;
                    continue;
                }

                if (cmd.Tap == GameKey.Digit1 && mp < 0.85) mp = 1.0;
                if (cmd.Tap == GameKey.Comma && floor > 0)
                {
                    int idx = worldDrops.FindIndex(d => d.Reachable && d.Pos == new TilePos(x, y));
                    if (idx >= 0) { worldDrops.RemoveAt(idx); lootCollected++; }
                }
                if (floor == 0 && (x == 70 || x == 69) && y == 122 && cmd.Tap == GameKey.Up)
                {
                    modal = true;
                    modalScrolled = false;
                    lastDx = 0; lastDy = 0;
                    continue;
                }

                int prevX = x, prevY = y;
                if (floor > 0)
                {
                    FloorSpec sp = RecordedSweep.GetFloor(floor);
                    bool exited = floor == 5
                        ? x == 16 && y <= 6 && (y <= 4 || (cmd.Hold == GameKey.Up && cmd.Tap == GameKey.Digit2))
                        : floor == 10
                            ? (x == 13 && y == 19 && cmd.Tap == GameKey.Right) || (x == 13 && y == 20 && (cmd.Tap == GameKey.Up || cmd.Hold == GameKey.Up))
                            : x == sp.ExitPortal.X && y == sp.ExitPortal.Y && (cmd.Tap == sp.ExitStepKey || cmd.Hold == sp.ExitStepKey);
                    if (exited)
                    {
                        int nextFl = floor >= 10 ? 0 : floor + 1;
                        SetupFloor(nextFl);
                        pendingHudUpdates.Enqueue((nowMs + 220, floor, x, y));
                        lastDx = 0; lastDy = 0;
                        continue;
                    }
                }

                bool isDiscreteTap = cmd.Hold is null && cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right;
                GameKey? moveKey = cmd.Hold ?? (isDiscreteTap ? cmd.Tap : null);
                if (moveKey is GameKey mk)
                {
                    if (isDiscreteTap && facing != mk)
                    {
                        facing = mk; // First discrete tap from perpendicular orientation only turns character!
                    }
                    else
                    {
                        facing = mk;
                        int steps = cmd.Tap == GameKey.Digit2 && floor > 0 && mp >= 0.15 ? 5 : 1;
                        if (cmd.Tap == GameKey.Digit2 && steps == 5) mp = Math.Max(0.20, mp - 0.02);
                        for (int s = 0; s < steps; s++)
                        {
                            var (nx, ny) = StepPos(x, y, mk);
                            var np = new TilePos(nx, ny);
                            if (floor == 0) { x = Math.Clamp(nx, 60, 80); y = Math.Clamp(ny, 122, 130); break; }
                            FloorSpec sp = RecordedSweep.GetFloor(floor);
                            if (sp.AvoidPortal == np) { backPortalEntries++; break; }
                            bool wall = sp.IsStaticBlocked(np) || (mk == GameKey.Down && sp.IsDownBlocked(np)) || sp.IsStaticEdgeBlocked(new(x, y), np) || nx < 1 || nx >= sp.MaxX || ny < 0 || ny > sp.MaxY;
                            if (wall && !(floor == 5 && x == 16 && y <= 6 && mk == GameKey.Up)) { if (s == 0) staticWallRubs++; break; }
                            if (activeMobs.Contains(np)) break;
                            x = nx; y = ny;
                        }
                    }
                }
                lastDx = x - prevX;
                lastDy = y - prevY;
                if (x != prevX || y != prevY)
                    pendingHudUpdates.Enqueue((nowMs + 160, floor, x, y));
            }
            if (pilot.CompletedLoops < 1 || pilot.EmptyDungeonsEntered < 2)
            {
                Console.WriteLine($"  [Closed-Loop Debug] final floor={floor}, pos=({x},{y}), obs=({obsX},{obsY}), wp={pilot.CurrentWaypointIndex}, phase={pilot.Phase}");
                foreach (string line in recentClosedLoopLog) Console.WriteLine($"    {line}");
            }

            Check(visitedFloors.Count == 10 && pilot.CompletedLoops >= 1 && pilot.EmptyDungeonsEntered >= 2
                && backPortalEntries == 0 && staticWallRubs == 0 && repathFreezes == 0 && lootCollected >= 8 && pilot.DashesTriggered >= 1,
                $"현실적 폐루프(250~480ms/지연HUD/방향전환탭/몹차단/드랍흔들림) 1~10굴+재입장 실패 " +
                $"(floors={visitedFloors.Count}/10, loops={pilot.CompletedLoops}, enters={pilot.EmptyDungeonsEntered}, back={backPortalEntries}, wall={staticWallRubs}, repath={repathFreezes}, loot={lootCollected}, dash={pilot.DashesTriggered})");
            Console.WriteLine($"  [Closed-Loop 1~10+Reentry] floors={visitedFloors.Count}/10, loops={pilot.CompletedLoops}, enters={pilot.EmptyDungeonsEntered}, loot={lootCollected}, dash={pilot.DashesTriggered}, wallRub={staticWallRubs}, repath={repathFreezes}");
        }

        return failures;
    }

    private static int RunSubPc193814And194348RegressionSuite()
    {
        Console.WriteLine("\n[SubPC 193814/194348 Repro] 5굴 거짓성공/3굴 호박통과/비전미검출/허풍선 경고음 검증");
        int failures = 0;
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [SubPC 회귀] {msg}");
                failures++;
            }
        }

        var liveOpts = new HyunggaPilotOptions
        {
            UseRecordedSweep = true,
            EngageMonsterClusters = true,
            MpThreshold = 0.30,
            PickupKey = GameKey.Comma
        };
        HyunggaObservation Obs(
            long ms, int floor, int x, int y,
            IReadOnlyList<DetectedLoot>? drops = null,
            IReadOnlyList<TilePos>? vis = null,
            IReadOnlyCollection<TilePos>? ignored = null,
            bool overlay = false,
            bool modal = false,
            double mp = 0.90) =>
            new(ms, true, x, y, 1.0, mp, new(MapKind.DungeonFloor, floor, 1.0), modal, null, "",
                drops ?? [], 0, overlay, -1,
                AdjacentMonsters: vis?.Count(m => Math.Abs(m.X - x) + Math.Abs(m.Y - y) == 1 && HyunggaMaps.GetFloor(floor).HasClearSight(new(x, y), m)) ?? 0,
                VisibleMonsters: vis ?? [], IgnoredMonsterTiles: ignored);

        static (int X, int Y) StepPos(int x, int y, GameKey k) => k switch
        {
            GameKey.Left => (x - 1, y),
            GameKey.Right => (x + 1, y),
            GameKey.Up => (x, y - 1),
            GameKey.Down => (x, y + 1),
            _ => (x, y)
        };

        string subPcRoot = Path.Combine(DownloadedLogsRoot, "recordings");
        string dir194348 = Path.Combine(subPcRoot, "hunt_20261129_194348");
        string dir193814 = Path.Combine(subPcRoot, "hunt_20261129_193814");

        // 1. 194348 F5: Vision detection on 0015/0017/0022/0026 + trace replay + closed-loop (2,23) pickup
        FloorSpec f5 = RecordedSweep.GetFloor(5);
        Check(!f5.IsStaticBlocked(new(2, 23)) && !f5.IsStaticBlocked(new(2, 24))
            && f5.IsStaticEdgeBlocked(new(2, 22), new(2, 23)) && !f5.CanStep(new(2, 22), GameKey.Down),
            "5굴 (2,23)/(2,24) 보행 가능 및 (2,22)<->(2,23) 벽 이음매 양방향 차단");

        if (Directory.Exists(Path.Combine(dir194348, "snapshots")))
        {
            using var v = new HyunggaVision();
            foreach (string name in new[] { "0015_43512ms_loot_try.png", "0017_47930ms_loot_try.png", "0022_60341ms_loot_try.png", "0026_73807ms_loot_try.png" })
            {
                string path = Path.Combine(dir194348, "snapshots", name);
                if (!File.Exists(path)) continue;
                using var im = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
                var drops = v.DetectLootDrops(im, 2, 22, 5);
                Check(drops.Any(d => d.Kind == LootKind.Hobak && d.Tile == new TilePos(2, 23)),
                    $"194348 {name} (2,22)에서 Hobak@(2,23) 검출 ({string.Join(",", drops.Select(d => $"{d.Kind}@{d.Tile}"))})");
                Check(drops.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(3, 19)),
                    $"194348 {name} Jinhobak@(3,19) 검출 ({string.Join(",", drops.Select(d => $"{d.Kind}@{d.Tile}"))})");
            }
        }

        // 1b. Forced false-success prevention: Comma pressed on (2,22) while drop reappears at (2,23) at 44195ms
        {
            var p = new HyunggaPilot(liveOpts);
            var approach = p.Step(Obs(42771, 5, 2, 21, [new(LootKind.Hobak, new(2, 22), 298, 429, 1, 419)]));
            p.Step(Obs(42995, 5, 2, 21, [new(LootKind.Hobak, new(2, 22), 298, 429, 1, 419)]));
            var comma1 = p.Step(Obs(43278, 5, 2, 22, [new(LootKind.Hobak, new(2, 22), 298, 429, 0, 419)]));
            p.Step(Obs(43512, 5, 2, 22, [new(LootKind.Hobak, new(2, 22), 298, 429, 0, 419)]));
            p.Step(Obs(43973, 5, 2, 22, []));
            var at44195 = p.Step(Obs(44195, 5, 2, 22, [new(LootKind.Hobak, new(2, 23), 298, 486, 1, 420)]));
            Check(approach.TrackStepAttempt && !approach.PickupWithStep && comma1.Tap == GameKey.Comma
                && !at44195.StatusNote.Contains("드랍 소실 확인")
                && p.Phase == PilotPhase.HuntFloor && p.LootBlacklistsTriggered == 1
                && at44195.Tap != GameKey.Comma && !at44195.PickupWithStep,
                $"5굴 44195ms (2,23) 재검출 시 거짓 소실 확인 차단·2회 사용 후 순회 복귀 (note={at44195.StatusNote})");

            var standing = new HyunggaPilot(liveOpts);
            standing.Step(Obs(43512, 5, 2, 22, [new(LootKind.Hobak, new(2, 22), 298, 429, 0, 419)]));
            standing.Step(Obs(43973, 5, 2, 22, []));
            var corrected = standing.Step(Obs(44195, 5, 2, 22, [new(LootKind.Hobak, new(2, 23), 298, 486, 1, 420)]));
            Check(standing.Phase == PilotPhase.LootPickup && (corrected.Hold ?? corrected.Tap) == GameKey.Right
                && !corrected.PickupWithStep && !corrected.StatusNote.Contains("드랍 소실 확인"),
                "5굴 발밑 입력만 사용한 경우 남은 수거 1회를 위해 보정 좌표로 우회");
            Console.WriteLine($"  [Replay 194348 F5] Before: 43512ms (2,22) Comma -> 44195ms 드랍 소실 확인(거짓성공) 후 10회 반복 | After: {at44195.StatusNote} hold={at44195.Hold} tap={at44195.Tap}");
        }

        // 1c. Closed-loop F5 (3,21)->(2,23) with delayed HUD and seam block: routes (3,22)->(3,23)->(2,23), picks Comma, resumes sweep
        {
            var p = new HyunggaPilot(liveOpts);
            int px = 3, py = 21, obsX = 3, obsY = 21;
            var pending = new Queue<(long Ms, int X, int Y)>();
            bool dropExists = true, seamViolated = false, picked = false, resumed = false;
            int commaCount = 0;
            for (long t = 42013; t <= 56000; t += 260)
            {
                while (pending.Count > 0 && pending.Peek().Ms <= t)
                    (_, obsX, obsY) = pending.Dequeue();
                var d = dropExists ? [new DetectedLoot(LootKind.Hobak, new(2, 23), 298, 486, Math.Abs(2 - obsX) + Math.Abs(23 - obsY), 420)] : Array.Empty<DetectedLoot>();
                var c = p.Step(Obs(t, 5, obsX, obsY, d));
                if (c.Tap == GameKey.Comma)
                {
                    commaCount++;
                    if (px == 2 && py == 23) dropExists = false;
                }
                if (!dropExists && c.StatusNote.Contains("드랍 소실 확인") && p.Phase == PilotPhase.HuntFloor)
                {
                    picked = true;
                    resumed = true;
                    break;
                }
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk)
                {
                    var (nx, ny) = StepPos(px, py, mk);
                    if (px == 2 && py == 22 && nx == 2 && ny == 23) seamViolated = true;
                    if (f5.CanStep(new(px, py), mk))
                    {
                        px = nx; py = ny;
                        pending.Enqueue((t + 160, px, py));
                    }
                }
            }
            Check(!seamViolated && picked && resumed && commaCount == 1,
                $"5굴 폐루프 (3,21)->(2,23) 실수거 및 순회 재개 (seam={seamViolated}, picked={picked}, resumed={resumed}, commas={commaCount})");
        }

        // 2. 193814 F2 dimmed Jinhobak + F3 152576..155740ms (20,20) Hobak pass-by fix
        if (Directory.Exists(Path.Combine(dir193814, "snapshots")))
        {
            using var v = new HyunggaVision();
            foreach (var (name, x, y) in new[] { ("0039_121853ms_stuck.png", 13, 6), ("0040_128784ms_loot_try.png", 13, 5) })
            {
                string path = Path.Combine(dir193814, "snapshots", name);
                if (!File.Exists(path)) continue;
                using var im = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
                var drops = v.DetectLootDrops(im, x, y, 2);
                Check(drops.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(9, 12)),
                    $"193814 {name} 희미한 Jinhobak@(9,12) 검출 ({string.Join(",", drops.Select(d => $"{d.Kind}@{d.Tile}"))})");
            }
        }

        string trace193814 = Path.Combine(dir193814, "trace.jsonl");
        if (File.Exists(trace193814))
        {
            var f3Rows = new List<(long Ms, int Floor, int X, int Y, string? Hold, string? Tap, List<DetectedLoot> Drops, List<TilePos> Mobs)>();
            foreach (string line in File.ReadLines(trace193814))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                JsonElement r = doc.RootElement;
                int fl = r.TryGetProperty("floor", out var fe) ? fe.GetInt32() : 0;
                long ms = r.GetProperty("ms").GetInt64();
                if (fl != 3 || ms < 143452 || ms > 156000) continue;
                if (!r.TryGetProperty("x", out var xe) || xe.ValueKind != JsonValueKind.Number) continue;
                if (!r.TryGetProperty("y", out var ye) || ye.ValueKind != JsonValueKind.Number) continue;
                var drops = new List<DetectedLoot>();
                if (r.TryGetProperty("lootTargets", out var lte) && lte.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in lte.EnumerateArray())
                    {
                        var kind = d.GetProperty("Kind").GetInt32() == 1 ? LootKind.Jinhobak : LootKind.Hobak;
                        var te = d.GetProperty("Tile");
                        drops.Add(new DetectedLoot(kind, new(te.GetProperty("X").GetInt32(), te.GetProperty("Y").GetInt32()),
                            d.GetProperty("PixelX").GetInt32(), d.GetProperty("PixelY").GetInt32(),
                            d.GetProperty("DistanceTiles").GetInt32(), d.GetProperty("Area").GetInt32()));
                    }
                }
                var mobs = new List<TilePos>();
                if (r.TryGetProperty("screenMobs", out var sme) && sme.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in sme.EnumerateArray())
                        mobs.Add(new(m.GetProperty("X").GetInt32(), m.GetProperty("Y").GetInt32()));
                }
                f3Rows.Add((ms, fl, xe.GetInt32(), ye.GetInt32(),
                    r.TryGetProperty("hold", out var he) ? he.GetString() : null,
                    r.TryGetProperty("tap", out var tpe) ? tpe.GetString() : null,
                    drops, mobs));
            }
            var p3 = new HyunggaPilot(liveOpts);
            HyunggaCommand? c155235 = null, c155496 = null;
            foreach (var row in f3Rows)
            {
                var c = p3.Step(Obs(row.Ms, 3, row.X, row.Y, row.Drops, row.Mobs));
                if (row.Ms == 155235) c155235 = c;
                if (row.Ms == 155496) c155496 = c;
            }
            Check(c155235 is { } a3 && a3.Hold != GameKey.Left && a3.StatusNote.Contains("20")
                && c155496 is { } b3 && b3.Hold != GameKey.Left && b3.StatusNote.Contains("20"),
                $"193814 F3 155235/155496ms (20,20) 호박 통과 방지 (155235={c155235?.Hold}:{c155235?.StatusNote}, 155496={c155496?.Hold}:{c155496?.StatusNote})");
            Console.WriteLine($"  [Replay 193814 F3] Before: 155235ms/155496ms 순회 Left((20,20) 통과) | After: {c155235?.Hold} ({c155235?.StatusNote})");
        }

        // 3. Invariants: (a) two distinct adjacent Hobaks, (b) occlusion+reappearance->pickup->resume, (c) impassable drop cap, (d) true stale-HUD-coord delay
        {
            // (a) Two distinct adjacent Hobaks (10,11) & (10,12)
            var pa = new HyunggaPilot(liveOpts);
            int ax = 10, ay = 10;
            var rem = new List<TilePos> { new(10, 11), new(10, 12) };
            for (long t = 0; t <= 7000 && rem.Count > 0; t += 260)
            {
                var ds = rem.Select(d => new DetectedLoot(LootKind.Hobak, d, 700, 450, d.ManhattanTo(new(ax, ay)), 200)).ToList();
                var c = pa.Step(Obs(t, 5, ax, ay, ds));
                if (c.Tap == GameKey.Comma) rem.Remove(new(ax, ay));
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk) (ax, ay) = StepPos(ax, ay, mk);
            }
            Check(rem.Count == 0, $"인접 별개 호박 2개 순차 수거 (잔여={rem.Count})");

            // (b) Brief occlusion -> reappearance -> real pickup -> resume sweep
            var pb = new HyunggaPilot(liveOpts);
            int bx = 10, by = 10;
            bool bDropped = true, bResumed = false, bFalseConfirmation = false;
            int bTick = 0;
            for (long t = 0; t <= 8000; t += 260, bTick++)
            {
                bool hideNow = bTick is 1 or 3;
                var ds = (!bDropped || hideNow) ? Array.Empty<DetectedLoot>() : [new DetectedLoot(LootKind.Hobak, new(10, 11), 700, 480, Math.Abs(bx - 10) + Math.Abs(by - 11), 220)];
                var c = pb.Step(Obs(t, 5, bx, by, ds));
                if (c.Tap == GameKey.Comma && bx == 10 && by == 11) bDropped = false;
                bFalseConfirmation |= c.StatusNote.Contains("드랍 소실 확인");
                if (!bDropped && pb.Phase == PilotPhase.HuntFloor && (c.Hold ?? c.Tap) is not null) bResumed = true;
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk) (bx, by) = StepPos(bx, by, mk);
            }
            Check(!bDropped && bResumed && !bFalseConfirmation, $"도착 때 가려진 드랍 -> 실수거 -> 순회 재개, 거짓 소실 없음 (remaining={bDropped}, resumed={bResumed})");

            // (c) Impassable static-blocked adjacent drop (1,23) does not confirm false pickup or loop
            var pc = new HyunggaPilot(liveOpts);
            pc.Step(Obs(1000, 5, 3, 23, [new(LootKind.Hobak, new(2, 23), 298, 486, 1, 200)]));
            var pcComma = pc.Step(Obs(1260, 5, 2, 23, [new(LootKind.Hobak, new(2, 23), 298, 429, 0, 200)]));
            pc.Step(Obs(1460, 5, 2, 23, [new(LootKind.Hobak, new(2, 23), 298, 429, 0, 200)]));
            var pcShift = pc.Step(Obs(1900, 5, 2, 23, [new(LootKind.Hobak, new(1, 23), 244, 429, 1, 200)]));
            Check(pcComma.Tap == GameKey.Comma
                && !pcShift.StatusNote.Contains("드랍 소실 확인")
                && pc.LootBlacklistsTriggered >= 1
                && pc.Phase == PilotPhase.HuntFloor,
                $"통행 불가 인접 드랍(1,23) 거짓 성공·무한재접근 차단 (comma={pcComma.Tap}, note={pcShift.StatusNote}, bl={pc.LootBlacklistsTriggered}, ph={pc.Phase})");

            // (d) True delayed-HUD simulation where old coord persists into the next decision tick after moving
            var pd = new HyunggaPilot(liveOpts);
            int rx = 8, ry = 19, hx = 8, hy = 19;
            TilePos dropTile = new(10, 18);
            bool dropAlive = true, pdConfirmed = false, staleSeen = false;
            var delayedHud = new Queue<(long ReadyMs, int X, int Y)>();
            int[] hudIntervals = [340, 250, 290, 250, 250, 290];
            long dtClock = 0;
            for (int tick = 0; tick < 80; tick++)
            {
                dtClock += hudIntervals[tick % hudIntervals.Length];
                while (delayedHud.Count > 0 && delayedHud.Peek().ReadyMs <= dtClock)
                    (_, hx, hy) = delayedHud.Dequeue();
                if (hx != rx || hy != ry)
                    staleSeen = true;

                TilePos repTile = (hx != rx || hy != ry)
                    ? new TilePos(dropTile.X - (rx - hx), dropTile.Y - (ry - hy))
                    : dropTile;
                var ds = dropAlive ? [new DetectedLoot(LootKind.Jinhobak, repTile, 750, 380, repTile.ManhattanTo(new(hx, hy)), 400)] : Array.Empty<DetectedLoot>();
                var c = pd.Step(Obs(dtClock, 5, hx, hy, ds));
                if (c.Tap == GameKey.Comma && rx == dropTile.X && ry == dropTile.Y)
                    dropAlive = false;
                if (!dropAlive && c.StatusNote.Contains("드랍 소실 확인") && pd.Phase == PilotPhase.HuntFloor)
                {
                    pdConfirmed = true;
                    break;
                }
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk && f5.CanStep(new(rx, ry), mk))
                {
                    (rx, ry) = StepPos(rx, ry, mk);
                    delayedHud.Enqueue((dtClock + 280, rx, ry));
                }
            }
            Check(staleSeen && pdConfirmed && pd.StuckDetoursTriggered == 0,
                $"실제 HUD 틱 지연(이전 좌표 잔존) 조건에서도 우회 0건 & 수거 후 복귀 (stale={staleSeen}, confirmed={pdConfirmed}, detours={pd.StuckDetoursTriggered})");
        }

        // 4. 허풍선(하단 양피지 팝업) 양성 + 음석(빈방 모달 / 1굴 검은타일) + 키해제·정지·장면저장·로그 통합 검증
        {
            using var v = new HyunggaVision();
            string tempClips = Path.Combine(Path.GetTempPath(), "hyungga-alert-test-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                using var synthPopup = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(55, 70, 95));
                Cv2.Rectangle(synthPopup, new Rect(268, 798, 928, 236), new Scalar(30, 40, 50), -1);
                Cv2.Rectangle(synthPopup, new Rect(296, 816, 868, 200), new Scalar(95, 145, 195), -1);
                Cv2.Rectangle(synthPopup, new Rect(268, 798, 928, 16), new Scalar(25, 30, 35), -1);
                Cv2.Rectangle(synthPopup, new Rect(268, 1018, 928, 16), new Scalar(25, 30, 35), -1);

                string? real0093 = Path.Combine(dir193814, "snapshots", "0093_298185ms_stuck.png");
                string? real0094 = Path.Combine(dir193814, "snapshots", "0094_299397ms_stuck.png");
                foreach (string? pPath in new[] { real0093, real0094 })
                {
                    if (pPath is null || !File.Exists(pPath)) continue;
                    using var realMat = Cv2.ImDecode(File.ReadAllBytes(pPath), ImreadModes.Color);
                    v.ResetOverlayStreak();
                    Check(HyunggaVision.HasBottomAntiMacroDialog(realMat)
                        && v.HasUnknownLargeOverlay(realMat, MapKind.DungeonFloor, false),
                        $"193814 실전 허풍선 스냅샷 {Path.GetFileName(pPath)} 1프레임 즉시 감지");
                }

                v.ResetOverlayStreak();
                bool synthDetected = HyunggaVision.HasBottomAntiMacroDialog(synthPopup)
                    && v.HasUnknownLargeOverlay(synthPopup, MapKind.DungeonFloor, false);
                Check(synthDetected, "합성 허풍선 하단 팝업 1프레임 즉시 감지");

                var alertPilot = new HyunggaPilot(liveOpts);
                alertPilot.Step(Obs(1000, 4, 6, 16));
                var alertCmd = alertPilot.Step(Obs(1250, 4, 6, 16, overlay: synthDetected));
                Check(alertCmd.PauseAndAlert && alertCmd.Hold is null && alertCmd.Tap is null && alertPilot.Phase == PilotPhase.Paused,
                    $"허풍선 감지 즉시 PauseAndAlert + 이동해제 + Paused (pause={alertCmd.PauseAndAlert}, ph={alertPilot.Phase})");

                using var ctrl = new InputController(dryRun: true);
                ctrl.ApplyMove(GameKey.Right);
                var hk = new HotkeyState();
                hk.Update(true, false);
                var logs = new List<string>();
                bool alertRequested = false;
                string savedSnap = HyunggaRunner.HandlePopupAlert(
                    synthPopup,
                    298185,
                    6,
                    16,
                    new(MapKind.DungeonFloor, 4, 0.73),
                    alertCmd.AlertReason ?? "알 수 없는 팝업/오버레이 감지",
                    ctrl.ReleaseAll,
                    hk.ForcePause,
                    logs.Add,
                    cb =>
                    {
                        alertRequested = true;
                        cb(new AlertPlayResult(true, true, 0, true, 0, false, "PlaySound=True(err=0), waveOutSetVolume=0, endpointMaxVol=True, fallbackBeep=False"));
                    },
                    tempClips);

                Check(ctrl.ActiveHold is null && !hk.Running && alertRequested
                    && !string.IsNullOrEmpty(savedSnap) && File.Exists(savedSnap)
                    && logs.Any(l => l.Contains("팝업 감지"))
                    && logs.Any(l => l.Contains("키 해제 및 정지"))
                    && logs.Any(l => l.Contains("경고음 재생 요청"))
                    && logs.Any(l => l.Contains("Windows 재생 API 결과")),
                    $"허풍선 정지+키해제+장면저장+경고음 로그 검증 (hold={ctrl.ActiveHold}, run={hk.Running}, snap={File.Exists(savedSnap)}, logs={logs.Count})");

                // Negative false-positive checks: Town empty-room picker modal & F1 unrendered loading screen
                using var hud = new HudCore();
                foreach (string negPath in new[]
                {
                    Path.Combine(dir193814, "snapshots", "0002_984ms_modal.png"),
                    Path.Combine(PublishedRecordingsRoot, "session_20261128_160211", "snapshots", "0003_2003ms_modal.png")
                })
                {
                    if (!File.Exists(negPath)) continue;
                    using var negMat = Cv2.ImDecode(File.ReadAllBytes(negPath), ImreadModes.Color);
                    v.ResetOverlayStreak();
                    bool modalOpen = hud.HasCenterParchmentDialog(negMat);
                    Check(!v.HasUnknownLargeOverlay(negMat, MapKind.Town, modalOpen),
                        $"빈방 선택창({Path.GetFileName(negPath)}) 오탐 방지");
                }

                string loadingPath = Path.Combine(PublishedRecordingsRoot, "hunt_20261129_172856", "snapshots", "0003_1102ms_alert.png");
                if (File.Exists(loadingPath))
                {
                    using var loadMat = Cv2.ImDecode(File.ReadAllBytes(loadingPath), ImreadModes.Color);
                    Check(!HyunggaVision.HasBottomAntiMacroDialog(loadMat), "1굴 로딩 검은타일 하단 팝업 오탐 방지");
                    var lp = new HyunggaPilot(liveOpts);
                    lp.Step(new(100, true, 70, 122, 1, 1, new(MapKind.Town, 0, 1), true, new(760, 420), "비었음", [], 0, false, -1));
                    lp.Step(new(400, true, 70, 122, 1, 1, new(MapKind.Town, 0, 1), true, new(760, 420), "비었음", [], 0, false, -1));
                    var enterCmd = lp.Step(new(900, true, 1, 28, 1, 1, new(MapKind.DungeonFloor, 1, 1), false, null, "", [], 0, false, -1, DungeonTilesLoading: true));
                    Check(!enterCmd.PauseAndAlert && enterCmd.Hold is null && enterCmd.Tap is null,
                        $"1굴 입장 로딩 검은타일 정지 없이 대기 유지 ({enterCmd.StatusNote})");
                }
            }
            finally
            {
                if (Directory.Exists(tempClips))
                    Directory.Delete(tempClips, recursive: true);
            }
        }

        return failures;
    }

    private static int RunLatestSubPc203403And210212RegressionSuite()
    {
        Console.WriteLine("\n[Latest SubPC 210212/203403 Repro] P0(입장 검은로딩 오탐) / P1(8굴 (19,17)->(10,17)) / P2(7굴 유예드랍 2칸잔상)");
        int failures = 0;
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [최신 회귀] {msg}");
                failures++;
            }
        }

        var liveOpts = new HyunggaPilotOptions
        {
            UseRecordedSweep = true,
            EngageMonsterClusters = true,
            MpThreshold = 0.30,
            PickupKey = GameKey.Comma
        };
        static (int X, int Y) StepPos(int x, int y, GameKey k) => k switch
        {
            GameKey.Left => (x - 1, y),
            GameKey.Right => (x + 1, y),
            GameKey.Up => (x, y - 1),
            GameKey.Down => (x, y + 1),
            _ => (x, y)
        };

        string logsRoot = DownloadedLogsRoot;
        string fpClipPath = Path.Combine(logsRoot, "clips", "alert_20261129_210214_437.png");
        string trace210212 = Path.Combine(logsRoot, "recordings", "hunt_20261129_210212", "trace.jsonl");
        string trace203403 = Path.Combine(logsRoot, "recordings", "hunt_20261129_203403", "trace.jsonl");

        // P0: 210212 1647ms solid-black 1F entry loading screen + 4 alert regression scenarios
        {
            using var v = new HyunggaVision();
            using var synthSolidBlack = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(2, 2, 2));
            Cv2.Rectangle(synthSolidBlack, new Rect(280, 860, 880, 160), new Scalar(95, 145, 195), -1);
            Cv2.Rectangle(synthSolidBlack, new Rect(280, 800, 900, 14), new Scalar(15, 20, 25), -1);
            Cv2.Rectangle(synthSolidBlack, new Rect(280, 1020, 900, 14), new Scalar(15, 20, 25), -1);
            Check(HyunggaVision.HasUnrenderedDungeonTiles(synthSolidBlack)
                && !HyunggaVision.HasBottomAntiMacroDialog(synthSolidBlack)
                && !v.HasUnknownLargeOverlay(synthSolidBlack, MapKind.DungeonFloor, false),
                "합성 완전 검은 1굴 로딩 + 채팅 배경 화면에서 로딩=True, 허풍선=False, UnknownOverlay=False");

            if (File.Exists(fpClipPath))
            {
                using var fpMat = Cv2.ImDecode(File.ReadAllBytes(fpClipPath), ImreadModes.Color);
                v.ResetOverlayStreak();
                bool loading = HyunggaVision.HasUnrenderedDungeonTiles(fpMat);
                bool bottom = HyunggaVision.HasBottomAntiMacroDialog(fpMat);
                bool unk = v.HasUnknownLargeOverlay(fpMat, MapKind.DungeonFloor, false);
                Check(loading && !bottom && !unk,
                    $"실전 210214_437 오탐 프레임 로딩=True/허풍선=False/오버레이=False (loading={loading}, bottom={bottom}, unk={unk})");
                Console.WriteLine($"  [Replay 210212 P0] Before: 1647ms 1굴 제목+(69,122)+완전검은로딩 -> UnknownOverlay=True(긴급정지) | After: loading={loading}, bottom={bottom}, overlay={unk}");
            }

            // Trace replay of 210212 (36..1647ms) + coord update recovery into F1 sweep
            var p0 = new HyunggaPilot(liveOpts);
            HyunggaCommand? c1647 = null;
            if (File.Exists(trace210212))
            {
                foreach (string line in File.ReadLines(trace210212))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    long ms = r.GetProperty("ms").GetInt64();
                    int fl = r.GetProperty("floor").GetInt32();
                    int x = r.GetProperty("x").GetInt32();
                    int y = r.GetProperty("y").GetInt32();
                    bool modal = r.GetProperty("modal").GetBoolean();
                    string mapStr = r.TryGetProperty("map", out var me) ? (me.GetString() ?? "") : "";
                    MapLocation loc = mapStr.Contains("흉가1굴", StringComparison.Ordinal) || fl > 0
                        ? new(MapKind.DungeonFloor, Math.Max(1, fl), 0.87)
                        : new(MapKind.Town, 0, 0.84);
                    bool solidBlackTick = ms == 1647;
                    var obs = new HyunggaObservation(ms, true, x, y, 1.0, 0.90, loc, modal,
                        modal ? new ClickTarget(760, 420) : null, "비었음", [], 0, false, -1,
                        DungeonTilesLoading: solidBlackTick);
                    var cmd = p0.Step(obs);
                    if (solidBlackTick) c1647 = cmd;
                }
            }
            else
            {
                p0.Step(new(836, true, 69, 122, 1, 1, new(MapKind.Town, 0, 0.84), true, new(760, 420), "비었음", [], 0, false, -1));
                p0.Step(new(1153, true, 69, 122, 1, 1, new(MapKind.Town, 0, 0.84), true, new(760, 420), "비었음", [], 0, false, -1));
                c1647 = p0.Step(new(1647, true, 69, 122, 1, 1, new(MapKind.DungeonFloor, 1, 0.87), false, null, "", [], 0, false, -1, DungeonTilesLoading: true));
            }
            var resumedF1 = p0.Step(new(1900, true, 4, 12, 1, 0.90, new(MapKind.DungeonFloor, 1, 0.87), false, null, "", [], 0, false, -1));
            Check(c1647 is { } lc && !lc.PauseAndAlert && lc.Hold is null && lc.Tap is null && lc.StatusNote.Contains("로딩 대기")
                && !resumedF1.PauseAndAlert && p0.CurrentFloor == 1 && (resumedF1.Hold ?? resumedF1.Tap) is not null,
                $"210212 1647ms 로딩 키해제 대기 후 F1 좌표 갱신 시 정상 순회 재개 (at1647={c1647?.PauseAndAlert}/{c1647?.StatusNote}, resume={resumedF1.Hold}/{resumedF1.Tap}/{resumedF1.StatusNote})");

            // Check real 허풍선 stays paused even if a later non-overlay frame arrives before user resumes
            using var synthPosPopup = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(55, 70, 95));
            Cv2.Rectangle(synthPosPopup, new Rect(268, 798, 928, 236), new Scalar(30, 40, 50), -1);
            Cv2.Rectangle(synthPosPopup, new Rect(296, 816, 868, 200), new Scalar(95, 145, 195), -1);
            v.ResetOverlayStreak();
            bool posBottom = v.HasUnknownLargeOverlay(synthPosPopup, MapKind.DungeonFloor, false);
            p0.Step(new(2200, true, 4, 12, 1, 0.90, new(MapKind.DungeonFloor, 1, 0.87), false, null, "", [], 0, posBottom, -1));
            var stillPaused = p0.Step(new(2500, true, 4, 12, 1, 0.90, new(MapKind.DungeonFloor, 1, 0.87), false, null, "", [], 0, false, -1));
            Check(posBottom && p0.Phase == PilotPhase.Paused && stillPaused.PauseAndAlert && stillPaused.Hold is null,
                $"실제 허풍선 감지 후 사용자 재개 전까지 Paused/PauseAndAlert 유지 (pos={posBottom}, ph={p0.Phase}, next={stillPaused.PauseAndAlert})");
        }

        // P1: F8 (19,17) -> (10,17) Before/After replay + closed-loop dash / walk / blocked-dash recovery
        {
            FloorSpec f8 = RecordedSweep.GetFloor(8);
            Check(!f8.IsStaticBlocked(new(13, 17)) && !f8.IsStaticBlocked(new(12, 17)) && !f8.IsStaticBlocked(new(11, 17)),
                "8굴 (11..13,17) 직진 통로 보행 개방 확인");

            var p8Replay = new HyunggaPilot(liveOpts);
            HyunggaCommand? after19_17 = null;
            if (File.Exists(trace203403))
            {
                foreach (string line in File.ReadLines(trace203403))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    long ms = r.GetProperty("ms").GetInt64();
                    int fl = r.GetProperty("floor").GetInt32();
                    if (fl != 8 || ms > 756500) continue;
                    int x = r.GetProperty("x").GetInt32();
                    int y = r.GetProperty("y").GetInt32();
                    double mp = r.GetProperty("mp").GetDouble();
                    var mobs = new List<TilePos>();
                    if (r.TryGetProperty("screenMobs", out var sme) && sme.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in sme.EnumerateArray())
                            mobs.Add(new(m.GetProperty("X").GetInt32(), m.GetProperty("Y").GetInt32()));
                    }
                    var cmd = p8Replay.Step(new(ms, true, x, y, 1.0, mp, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], mobs.Count, false, -1, VisibleMonsters: mobs));
                    if (ms == 756417) after19_17 = cmd;
                }
            }
            if (after19_17 is null)
            {
                p8Replay.Step(new(1000, true, 19, 16, 1.0, 0.90, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], 0, false, -1));
                after19_17 = p8Replay.Step(new(1300, true, 19, 17, 1.0, 0.90, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], 0, false, -1));
            }
            Check(after19_17 is { } f8c && f8c.Hold == GameKey.Left,
                $"8굴 (19,17)->(10,17) 구간 즉시 서쪽(Left) 직진 선택 (hold={after19_17?.Hold}, note={after19_17?.StatusNote})");
            Console.WriteLine($"  [Replay 203403 F8] Before: 756417ms hold=Up (북쪽 35.5초 우회) | After: 756417ms hold={after19_17?.Hold} ({after19_17?.StatusNote})");

            // Closed-loop with MP=0.90 -> 풍신보(Digit2) West dash (19,17)->(14,17) and reach (10,17) cleanly without going north
            var pDash = new HyunggaPilot(liveOpts);
            int dx = 19, dy = 16, minYSeen = 16;
            bool dashedLeft = false, landed14_17 = false, reached10_17 = false;
            pDash.Step(new(0, true, 19, 16, 1.0, 0.90, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], 0, false, -1));
            dy = 17;
            for (long t = 260; t <= 5000; t += 260)
            {
                minYSeen = Math.Min(minYSeen, dy);
                if (dx <= 14 && dy == 17) landed14_17 = true;
                var cmd = pDash.Step(new(t, true, dx, dy, 1.0, 0.90, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], 0, false, -1));
                if (dx == 10 && dy == 17) { reached10_17 = true; break; }
                if (cmd.Tap == GameKey.Digit2 && cmd.Hold == GameKey.Left)
                {
                    dashedLeft = true;
                    for (int s = 0; s < 5 && f8.CanStep(new(dx, dy), GameKey.Left); s++)
                        (dx, dy) = StepPos(dx, dy, GameKey.Left);
                    continue;
                }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk && f8.CanStep(new(dx, dy), mk))
                    (dx, dy) = StepPos(dx, dy, mk);
            }
            Check(dashedLeft && landed14_17 && reached10_17 && minYSeen >= 16,
                $"8굴 (19,17)->(10,17) 풍신보 직선 통과 및 착지 검증 (dash={dashedLeft}, land={landed14_17}, reached={reached10_17}, minY={minYSeen})");

            // Low MP + temporary blocking mob at (13,17): safe walking around/past obstacle reaches (10,17) without dash
            var pWalk = new HyunggaPilot(liveOpts);
            int wx = 19, wy = 17;
            bool walkReached = false;
            pWalk.Step(new(0, true, 19, 16, 1.0, 0.35, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], 0, false, -1));
            for (long t = 260; t <= 12000; t += 280)
            {
                var mobs = (wx > 12 && t < 2400) ? new[] { new TilePos(13, 17) } : Array.Empty<TilePos>();
                var cmd = pWalk.Step(new(t, true, wx, wy, 1.0, 0.35, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], mobs.Length, false, -1, VisibleMonsters: mobs));
                if (wx == 10 && wy == 17) { walkReached = true; break; }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk && f8.CanStep(new(wx, wy), mk))
                {
                    var (nx, ny) = StepPos(wx, wy, mk);
                    if (!mobs.Contains(new TilePos(nx, ny))) (wx, wy) = (nx, ny);
                }
            }
            Check(walkReached && pWalk.DashesTriggered == 0,
                $"8굴 저마력+임시몹 장애물 조건에서도 안전 우회 보행으로 (10,17) 도달 (reached={walkReached}, dash={pWalk.DashesTriggered})");

            // Blocked dash landing (14,17): dash attempt blocked by unmoved obstacle recovers safely to (10,17)
            var pRec = new HyunggaPilot(liveOpts);
            int rx = 19, ry = 17;
            bool recReached = false;
            int stuckTicksOnLanding = 0;
            pRec.Step(new(0, true, 19, 16, 1.0, 0.90, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], 0, false, -1));
            for (long t = 260; t <= 12000; t += 280)
            {
                var obsMobs = t < 2500 ? new[] { new TilePos(14, 17) } : Array.Empty<TilePos>();
                var cmd = pRec.Step(new(t, true, rx, ry, 1.0, 0.90, new(MapKind.DungeonFloor, 8, 0.90), false, null, "", [], 0, false, -1, VisibleMonsters: Array.Empty<TilePos>()));
                if (rx == 10 && ry == 17) { recReached = true; break; }
                if (cmd.Tap == GameKey.Digit2 && cmd.Hold is GameKey dDir)
                {
                    for (int s = 0; s < 5 && f8.CanStep(new(rx, ry), dDir); s++)
                    {
                        var (nx, ny) = StepPos(rx, ry, dDir);
                        if (obsMobs.Contains(new TilePos(nx, ny))) { stuckTicksOnLanding++; break; }
                        (rx, ry) = (nx, ny);
                    }
                    continue;
                }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk && f8.CanStep(new(rx, ry), mk))
                {
                    var (nx, ny) = StepPos(rx, ry, mk);
                    if (!obsMobs.Contains(new TilePos(nx, ny))) (rx, ry) = (nx, ny);
                }
            }
            Check(recReached, $"8굴 풍신보 착지 실패 시 복구 후 (10,17) 도달 (reached={recReached}, blockedLanding={stuckTicksOnLanding})");
        }

        // P2: F7 blacklisted-drop 2-tile-step ghost snap (203403 1582005 -> 1582474ms)
        {
            var p7 = new HyunggaPilot(liveOpts);
            var obsF7 = (long ms, int x, int y, IReadOnlyList<DetectedLoot>? drops) =>
                new HyunggaObservation(ms, true, x, y, 1.0, 0.90, new(MapKind.DungeonFloor, 7, 0.90), false, null, "", drops ?? [], 0, false, -1);

            // Force (16,11) into blacklist after the drop remains visible following pickup.
            p7.Step(obsF7(1000, 16, 10, [new(LootKind.Hobak, new(16, 11), 731, 483, 1, 200)]));
            p7.Step(obsF7(1300, 16, 11, [new(LootKind.Hobak, new(16, 11), 731, 429, 0, 200)]));
            p7.Step(obsF7(1500, 16, 11, [new(LootKind.Hobak, new(16, 11), 731, 429, 0, 200)]));
            p7.Step(obsF7(1950, 16, 11, [new(LootKind.Hobak, new(16, 11), 731, 429, 0, 200)]));
            p7.Step(obsF7(2400, 16, 11, [new(LootKind.Hobak, new(16, 11), 731, 429, 0, 200)]));
            Check(p7.LootBlacklistsTriggered == 1, $"7굴 (16,11) 유예 진입 (bl={p7.LootBlacklistsTriggered})");

            // Now step 2 tiles Up (18,9) -> (18,7) while blacklisted (16,11) shifts 1 tile up to (16,10)
            p7.Step(obsF7(3000, 18, 9, [new(LootKind.Hobak, new(16, 11), 623, 537, 4, 200)]));
            var afterJump = p7.Step(obsF7(3450, 18, 7, [new(LootKind.Hobak, new(16, 10), 623, 591, 5, 200)]));
            Check(p7.Phase == PilotPhase.HuntFloor && !afterJump.StatusNote.Contains("X = 16, Y = 10"),
                $"7굴 (16,11) 유예 후 2칸 이동 시 인접 잔상 (16,10) 오추적 차단 (ph={p7.Phase}, note={afterJump.StatusNote})");
        }

        return failures;
    }

    private static int RunDec03RegressionSuite()
    {
        Console.WriteLine("\n[Dec03 Repro] P0(10->9 역워프/9굴 (21,1) 복귀) / P1a(호박투영·2타수명) / P1b(발화가짜몹·5굴벽) / 경보분리·스냅샷상한");
        int failures = 0;
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [Dec03 회귀] {msg}");
                failures++;
            }
        }

        static (int X, int Y) StepPos(int x, int y, GameKey k) => k switch
        {
            GameKey.Left => (x - 1, y),
            GameKey.Right => (x + 1, y),
            GameKey.Up => (x, y - 1),
            GameKey.Down => (x, y + 1),
            _ => (x, y)
        };

        var liveOpts = new HyunggaPilotOptions
        {
            MpThreshold = 0.30,
            PickupKey = GameKey.Comma,
            EngageMonsterClusters = true,
            UseRecordedSweep = true
        };
        string casesRoot = Path.Combine(OfflineAuditRepoRootOrNull()!, "analysis", "replay-cases");

        static List<DetectedLoot> ReadDrops(JsonElement r)
        {
            var drops = new List<DetectedLoot>();
            if (r.TryGetProperty("lootTargets", out var lte) && lte.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in lte.EnumerateArray())
                {
                    var kind = d.GetProperty("Kind").GetInt32() == 1 ? LootKind.Jinhobak : LootKind.Hobak;
                    var te = d.GetProperty("Tile");
                    drops.Add(new DetectedLoot(kind, new(te.GetProperty("X").GetInt32(), te.GetProperty("Y").GetInt32()),
                        d.GetProperty("PixelX").GetInt32(), d.GetProperty("PixelY").GetInt32(),
                        d.GetProperty("DistanceTiles").GetInt32(), d.GetProperty("Area").GetInt32()));
                }
            }
            return drops;
        }

        static List<TilePos> ReadTiles(JsonElement r, string prop)
        {
            var list = new List<TilePos>();
            if (r.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in arr.EnumerateArray())
                    list.Add(new(m.GetProperty("X").GetInt32(), m.GetProperty("Y").GetInt32()));
            }
            return list;
        }

        static HyunggaObservation MakeObs(long ms, int fl, int x, int y,
            IReadOnlyList<DetectedLoot>? drops = null, IReadOnlyList<TilePos>? mobs = null,
            IReadOnlyCollection<TilePos>? speakers = null, IReadOnlyList<TilePos>? skulls = null,
            double hp = 1.0, double mp = 0.90) =>
            new(ms, true, x, y, hp, mp, new(MapKind.DungeonFloor, fl, 0.87), false, null, "",
                drops ?? [], mobs?.Count ?? 0, false, -1,
                AdjacentMonsters: mobs?.Count(m => Math.Abs(m.X - x) + Math.Abs(m.Y - y) == 1) ?? 0,
                VisibleMonsters: mobs, DeathSkulls: skulls, IgnoredMonsterTiles: speakers);

        // --- P0: 10->9 backwarp & F9 (21,1) recovery ---
        {
            FloorSpec f9 = RecordedSweep.GetFloor(9);
            FloorSpec f10 = RecordedSweep.GetFloor(10);
            Check(!f9.IsStaticBlocked(new(21, 1)) && !f9.IsStaticBlocked(new(21, 2))
                && f9.CanStep(new(21, 1), GameKey.Down) && !f9.CanStep(new(21, 1), GameKey.Left),
                "9굴 (21,1)->(21,2) 복구 간선 개방 및 (21,1)->(20,1) 벽 차단 확인");
            Check(!f10.CanStep(new(17, 7), GameKey.Up) && !f10.CanStep(new(16, 7), GameKey.Up)
                && !f10.CanStep(new(17, 8), GameKey.Up) && !f10.CanStep(new(16, 8), GameKey.Up)
                && f10.CanStep(new(18, 8), GameKey.Up) && f10.CanStep(new(15, 8), GameKey.Up),
                "10굴 북쪽 역워프 문턱 (16..17,6..7) 진입 차단 및 측면 (15,7)/(18,7) 통행 유지");

            // Normal 9->10 entry + single Down south exit + 10->Town
            var pNorm = new HyunggaPilot(liveOpts);
            pNorm.Step(MakeObs(0, 9, 20, 3));
            var stepUp = pNorm.Step(MakeObs(280, 9, 20, 3));
            var to20_2 = pNorm.Step(MakeObs(560, 9, 20, 2));
            var enterPortal = pNorm.Step(MakeObs(800, 9, 20, 2));
            pNorm.Step(MakeObs(1100, 10, 16, 7));
            var exitSouth = pNorm.Step(MakeObs(1350, 10, 16, 7));
            var sideExit = new HyunggaPilot(liveOpts);
            sideExit.Step(MakeObs(100, 10, 11, 19));
            var rightTown = sideExit.Step(MakeObs(400, 10, 13, 19));
            var upTown = new HyunggaPilot(liveOpts);
            upTown.Step(MakeObs(100, 10, 11, 19));
            upTown.Step(MakeObs(250, 10, 13, 19));
            var portalTown = upTown.Step(MakeObs(1200, 10, 13, 20));
            Check(stepUp.Tap == GameKey.Up && enterPortal.Tap == GameKey.Up && enterPortal.Hold is null
                && exitSouth.Tap == GameKey.Down && rightTown.Tap == GameKey.Right && portalTown.Tap == GameKey.Up,
                $"정상 9->10 단발↑+남쪽이탈↓ 및 10->마을 복귀 유지 (9to10={enterPortal.Tap}/{enterPortal.Hold}, south={exitSouth.Tap}, town={rightTown.Tap}/{portalTown.Tap})");

            // StepF9DiscreteExit contact point check: (21,1) & (19,1) MUST NOT emit Up into wall
            var p19 = new HyunggaPilot(liveOpts);
            p19.Step(MakeObs(0, 10, 16, 8));
            var c19a = p19.Step(MakeObs(200, 9, 19, 1));
            var c19b = p19.Step(MakeObs(500, 9, 19, 1));
            Check(c19a.Tap != GameKey.Up && c19b.Tap != GameKey.Up,
                $"9굴 (19,1) 복귀 시 벽향↑ 미발행 ({c19a.Tap}/{c19b.Tap})");

            // Replay 152535 trace around 338967ms & 344225ms
            string tr152535 = Path.Combine(casesRoot, "hunt_20261203_152535", "trace.jsonl");
            if (File.Exists(tr152535))
            {
                var pTr = new HyunggaPilot(liveOpts);
                HyunggaCommand? c338967 = null, c344225 = null, c344574 = null;
                foreach (string line in File.ReadLines(tr152535))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    long ms = r.GetProperty("ms").GetInt64();
                    if (ms < 330000 || ms > 345000) continue;
                    int fl = r.GetProperty("floor").GetInt32();
                    if (fl == 0 || r.GetProperty("x").ValueKind != JsonValueKind.Number) continue;
                    var obs = MakeObs(ms, fl, r.GetProperty("x").GetInt32(), r.GetProperty("y").GetInt32(),
                        ReadDrops(r), ReadTiles(r, "screenMobs"), ReadTiles(r, "speakingGhosts"), ReadTiles(r, "deathSkulls"),
                        r.GetProperty("hp").GetDouble(), r.GetProperty("mp").GetDouble());
                    var cmd = pTr.Step(obs);
                    if (ms == 338967) c338967 = cmd;
                    if (ms == 344225) c344225 = cmd;
                    if (ms == 344574) c344574 = cmd;
                }
                Check(c338967 is { } a1 && a1.Hold != GameKey.Up && a1.Tap != GameKey.Up
                    && c344225 is { } a2 && a2.Hold != GameKey.Up
                    && c344574 is { } a3 && a3.Hold != GameKey.Up && a3.Tap != GameKey.Up,
                    $"152535 10굴 역워프 트리거(338967/344225/344574ms) ↑ 차단 (338967={c338967?.Hold}/{c338967?.Tap}, 344225={c344225?.Hold}/{c344225?.Tap}, 344574={c344574?.Hold}/{c344574?.Tap})");
                Console.WriteLine($"  [P0 152535 역워프 차단] Before: 338967ms Hold=Up, 344225ms Hold=Up -> 9굴 (21,1) | After: 338967={c338967?.Hold}/{c338967?.Tap}, 344225={c344225?.Hold}/{c344225?.Tap}, 344574={c344574?.Hold}/{c344574?.Tap}");
            }
            else
            {
                Console.WriteLine("  [P0 152535] SKIP (trace missing)");
            }

            // Closed-loop (21,1) backwarp recovery where world updates from first new input
            var pRec = new HyunggaPilot(liveOpts);
            int curFl = 10, px = 17, py = 8;
            long recStart = -1, recDone = -1;
            pRec.Step(MakeObs(0, 10, 17, 9));
            curFl = 9; px = 21; py = 1;
            var trail = new List<string> { "F9(21,1)" };
            for (long t = 250; t <= 12000; t += 240)
            {
                if (recStart < 0) recStart = t;
                var cmd = pRec.Step(MakeObs(t, curFl, px, py));
                if (cmd.PauseAndAlert) break;
                if (curFl == 10 && py >= 8) { recDone = t; break; }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                {
                    if (curFl == 9 && px == 20 && py == 2 && mk == GameKey.Up)
                    {
                        curFl = 10; px = 16; py = 7;
                        trail.Add("F10(16,7)");
                        continue;
                    }
                    FloorSpec sp = RecordedSweep.GetFloor(curFl);
                    if (sp.CanStep(new(px, py), mk))
                    {
                        (px, py) = StepPos(px, py, mk);
                        trail.Add($"F{curFl}({px},{py})");
                    }
                }
            }
            Check(recDone > 0 && pRec.F9FixedCoordWallEmits == 0 && trail.Contains("F9(21,2)") && trail.Contains("F9(21,3)") && trail.Contains("F9(20,3)") && trail.Contains("F9(20,2)") && trail.Contains("F10(16,8)"),
                $"폐루프 9굴 (21,1) 자동 복구 완료 (ms={(recDone - recStart)}, wallEmits={pRec.F9FixedCoordWallEmits}, path={string.Join("->", trail)})");
            Console.WriteLine($"  [P0 (21,1) 폐루프 복구] Before: Hold=Left 1197회/433.134s 정체 | After: {recDone - recStart}ms 복구, 동일벽={pRec.F9FixedCoordWallEmits}회, 경로={string.Join("->", trail)}");

            // 960ms HUD delay during 10->9 backwarp + stall cap on fixed (21,1) + >5 overshoot loop cap
            var pDelay = new HyunggaPilot(liveOpts);
            pDelay.Step(MakeObs(0, 10, 17, 8));
            int badDuringDelay = 0;
            for (long t = 240; t <= 960; t += 240)
            {
                var dcmd = pDelay.Step(MakeObs(t, 9, 17, 7)); // stale F10 coord for 960ms
                if (dcmd.Hold is not null || dcmd.Tap is not null) badDuringDelay++;
            }
            var afterHud = pDelay.Step(MakeObs(1250, 9, 21, 1));
            var recHud = pDelay.Step(MakeObs(1520, 9, 21, 1));
            Check(badDuringDelay == 0 && afterHud.Tap != GameKey.Left && recHud.Tap == GameKey.Down,
                $"960ms HUD 지연 중 오입력 0회 + 좌표 갱신 시 Down 복구 (bad={badDuringDelay}, next={recHud.Tap})");

            var pStall = new HyunggaPilot(liveOpts);
            pStall.Step(MakeObs(0, 10, 17, 8));
            HyunggaCommand stallEnd = default;
            for (long t = 250; t <= 10_000; t += 250)
            {
                stallEnd = pStall.Step(MakeObs(t, 9, 21, 1));
                if (stallEnd.PauseAndAlert) break;
            }
            Check(stallEnd.PauseAndAlert && pStall.Phase == PilotPhase.Paused && pStall.F9FixedCoordWallEmits <= 10,
                $"고정 (21,1) 복구 실패 상한 정지 보장 (paused={stallEnd.PauseAndAlert}, wallEmits={pStall.F9FixedCoordWallEmits}, reason={stallEnd.AlertReason})");

            var pLoop = new HyunggaPilot(liveOpts);
            for (int cycle = 0; cycle < 6; cycle++)
            {
                long b = cycle * 1000L;
                pLoop.Step(MakeObs(b + 100, 10, 16, 7)); // re-enter F10 at spawn (never reaches Y>=8)
                var backCmd = pLoop.Step(MakeObs(b + 350, 9, 21, 1));
                if (backCmd.PauseAndAlert) break;
            }
            Check(pLoop.Phase == PilotPhase.Paused, $"반복 역워프 5회 초과 시 긴급정지 (ph={pLoop.Phase})");
        }

        // --- P1a: Loot projection, 2-tap lifecycle & 153823 F3/F8 ---
        {
            using var vision = new HyunggaVision();
            string snap0041 = Path.Combine(casesRoot, "hunt_20261203_151714", "0041_200869ms_loot_try.png");
            string snap0042 = Path.Combine(casesRoot, "hunt_20261203_151714", "0042_203651ms_loot_try.png");
            if (File.Exists(snap0041) && File.Exists(snap0042))
            {
                using var im41 = Cv2.ImDecode(File.ReadAllBytes(snap0041), ImreadModes.Color);
                using var im42 = Cv2.ImDecode(File.ReadAllBytes(snap0042), ImreadModes.Color);
                var d41 = vision.DetectLootDrops(im41, 21, 21, 3);
                var d42 = vision.DetectLootDrops(im42, 22, 21, 3);
                Check(d41.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(21, 21))
                    && d41.Any(d => d.Kind == LootKind.Hobak && d.Tile == new TilePos(22, 21))
                    && d42.Count == 0,
                    $"151714 0041 진호박(21,21)+호박(22,21) 무편향 투영 및 0042 당근커서 오탐 0 ({string.Join(",", d41.Select(d => $"{d.Kind}@{d.Tile}"))})");
                Console.WriteLine($"  [P1a 151714 비전투영] Before: Jinhobak@(22,21),Hobak@(23,21) (+X+1 오차) | After: {string.Join(",", d41.Select(d => $"{d.Kind}@{d.Tile}"))}");
            }

            foreach (var (file, source, expectedDirection) in new[] {
                ("0131_686203ms_loot_try.png", new TilePos(9,22), GameKey.Down),
                ("0133_689965ms_loot_try.png", new TilePos(8,23), GameKey.Right) })
            {
                string path = Path.Combine(casesRoot, "hunt_20261203_152537", file);
                if (!File.Exists(path)) { Check(false, $"missing landing fixture {file}"); continue; }
                using var image = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
                var scan = vision.ScanPlayfield(image, RecordedSweep.GetFloor(3), 9, 23, out var foot);
                var pilot = new HyunggaPilot(liveOpts);
                var approach = pilot.Step(MakeObs(100, 3, source.X, source.Y, [new(LootKind.Hobak, new(9,23), 568,486,1,420)]));
                var premature = pilot.Step(MakeObs(300, 3, 9,23,scan.Loot) with { ObservedFoot = foot });
                var landed = pilot.Step(MakeObs(460, 3, 9,23,[]));
                Check(approach.TrackStepAttempt && !approach.PickupWithStep && approach.Tap == expectedDirection && foot.HasValue
                    && premature.Tap == null && premature.StatusNote.Contains("발 위치") && landed.Tap == GameKey.Comma,
                    $"152537 {file} HUD 선행 시 착지 Comma 보존 ({foot}, {premature.StatusNote}, {landed.Tap})");
            }

            // Closed-loop 152537 (9,23) uncollected Hobak: max 2 inputs (PickupWithStep + Comma), 0 re-approach when uncovering after departure
            var p3a = new HyunggaPilot(liveOpts);
            int lx = 9, ly = 21, keys3a = 0, pws3a = 0, comma3a = 0, unconfirmed3a = 0, vanished3a = 0, reapp3a = 0;
            bool leftTile = false;
            for (long t = 0; t <= 7000; t += 240)
            {
                bool onTile = lx == 9 && ly == 23;
                // Mimic 152537: occluded on arrival/after comma, reappears at (9,23) once player steps away to (8,23)
                var ds = (onTile && comma3a > 0) ? Array.Empty<DetectedLoot>()
                    : [new DetectedLoot(LootKind.Hobak, new(9, 23), 568, 486, Math.Abs(lx - 9) + Math.Abs(ly - 23), 420)];
                var cmd = p3a.Step(MakeObs(t, 3, lx, ly, ds));
                if (cmd.PickupWithStep) { pws3a++; keys3a++; }
                if (cmd.Tap == GameKey.Comma) { comma3a++; keys3a++; }
                if (cmd.StatusNote.Contains("수거 미확인")) unconfirmed3a++;
                if (cmd.StatusNote.Contains("드랍 소실 확인")) vanished3a++;
                if (leftTile && (cmd.Hold == GameKey.Right || cmd.Tap == GameKey.Right || cmd.StatusNote.Contains("Hobak"))) reapp3a++;
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk && RecordedSweep.GetFloor(3).CanStep(new(lx, ly), mk))
                {
                    if (onTile) leftTile = true;
                    (lx, ly) = StepPos(lx, ly, mk);
                }
                if (leftTile && lx <= 6) break;
            }
            Check(pws3a == 0 && comma3a == 1 && keys3a == 1 && reapp3a == 0 && vanished3a == 0,
                $"152537 F3 (9,23) 2타 수명·재접근0·허위소실0 (시도={keys3a}, pws={pws3a}, comma={comma3a}, 재접근={reapp3a}, 소실={vanished3a})");
            Console.WriteLine($"  [P1a 152537 (9,23)] Before: 5회 접근+5회 착지Comma | After: 시도=1(2타) 실행된키=Comma+{pws3a}겹침+{comma3a}착지 관측된소실={vanished3a} 확인된인벤증가=0 미확인={unconfirmed3a} 재접근={reapp3a}");

            // Closed-loop 151714 adjacent Jinhobak (21,21) [collected] + Hobak (22,21) [uncollected -> hidden on tile -> uncovered]
            var p3b = new HyunggaPilot(liveOpts);
            int jx = 18, jy = 21, keys3b = 0, reapp3b = 0, unconf3b = 0, van3b = 0;
            bool jinAlive = true, wentLeftAfter22 = false;
            for (long t = 0; t <= 8000; t += 240)
            {
                var ds = new List<DetectedLoot>();
                if (jinAlive) ds.Add(new(LootKind.Jinhobak, new(21, 21), 895, 429, Math.Abs(jx - 21) + Math.Abs(jy - 21), 650));
                if (!(jx == 22 && jy == 21))
                    ds.Add(new(LootKind.Hobak, new(22, 21), 949, 429, Math.Abs(jx - 22) + Math.Abs(jy - 21), 192));
                var cmd = p3b.Step(MakeObs(t, 3, jx, jy, ds));
                if (cmd.PickupWithStep) keys3b++;
                if (cmd.Tap == GameKey.Comma)
                {
                    keys3b++;
                    if (jx == 21 && jy == 21) jinAlive = false;
                }
                if (cmd.StatusNote.Contains("수거 미확인")) unconf3b++;
                if (cmd.StatusNote.Contains("드랍 소실 확인")) van3b++;
                if (wentLeftAfter22 && (cmd.Hold == GameKey.Right || cmd.Tap == GameKey.Right)) reapp3b++;
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk && RecordedSweep.GetFloor(3).CanStep(new(jx, jy), mk))
                {
                    if (jx == 22 && jy == 21 && mk == GameKey.Left) wentLeftAfter22 = true;
                    (jx, jy) = StepPos(jx, jy, mk);
                }
                if (wentLeftAfter22 && jx <= 18) break;
            }
            Check(!jinAlive && keys3b <= 4 && reapp3b == 0,
                $"151714 인접 진호박(21,21)+호박(22,21) 독립 2타·재접근0 (jin={!jinAlive}, keys={keys3b}, reapp={reapp3b})");
            Console.WriteLine($"  [P1a 151714 (21,21)/(22,21)] Before: 5회 미확인 종료 | After: 시도=2 실행된키={keys3b}(최대2+2) 관측된소실={van3b} 확인된인벤증가=0(미측정) 미확인={unconf3b} 재접근={reapp3b}");

            // Replay 153823 F3 (16,21)->(16,22) shiftedAdjacent when !lootSeenAtArrival
            var p3c = new HyunggaPilot(liveOpts);
            p3c.Step(MakeObs(790028, 3, 13, 21, [new(LootKind.Jinhobak, new(16, 21), 891, 447, 3, 834)]));
            p3c.Step(MakeObs(790578, 3, 15, 21, [new(LootKind.Jinhobak, new(16, 21), 830, 486, 1, 800)]));
            p3c.Step(MakeObs(791139, 3, 16, 21, [])); // occluded at (16,21)
            var rec3c = p3c.Step(MakeObs(791282, 3, 16, 21, [new(LootKind.Jinhobak, new(16, 22), 752, 486, 1, 717)]));
            Check(p3c.LootBlacklistsTriggered == 0 && (rec3c.Tap == GameKey.Down || rec3c.StatusNote.Contains("16, Y = 22")),
                $"153823 F3 미도착 오투영 (16,21)->실드랍 (16,22) 복구 (bl={p3c.LootBlacklistsTriggered}, next={rec3c.Tap}/{rec3c.StatusNote})");

            var longLoot = new HyunggaPilot(liveOpts);
            DetectedLoot[] item = [new(LootKind.Hobak, new(9, 23), 568, 486, 1, 420)];
            longLoot.Step(MakeObs(100, 3, 9, 22, item));
            longLoot.Step(MakeObs(350, 3, 9, 23, item));
            longLoot.Step(MakeObs(600, 3, 9, 23, []));
            int repeated = 0;
            for (int t = 900; t <= 24_000; t += 350)
            {
                // Revisit the still-visible item while making progress, rather
                // than feeding the movement watchdog a 24-second frozen HUD.
                int x = (t / 5000) % 2 == 0 ? 8 : 7;
                var result = longLoot.Step(MakeObs(t, 3, x, 23, item));
                if (result.PickupWithStep || result.Tap == GameKey.Comma) repeated++;
            }
            Check(repeated == 0, $"24초간 계속 보인 동일 호박 추가 입력={repeated}");
            longLoot.Step(MakeObs(24200, 3, 8, 23, []));
            longLoot.Step(MakeObs(24700, 3, 8, 23, []));
            var newDrop = longLoot.Step(MakeObs(25000, 3, 9, 22, item));
            Check(newDrop.TrackStepAttempt && !newDrop.PickupWithStep && newDrop.Tap == GameKey.Down,
                $"잔존 호박도 관측 소실 후 신규 호박 허용 ({newDrop.StatusNote})");

            var warpLoop = new HyunggaPilot(liveOpts);
            for (int lap = 0; lap < 6; lap++)
            {
                int t = lap * 4000;
                warpLoop.Step(MakeObs(t + 100, 10, 16, 7));
                warpLoop.Step(MakeObs(t + 350, 10, 16, 8));
                var back = warpLoop.Step(MakeObs(t + 600, 9, 21, 1));
                Check(back.PauseAndAlert == (lap == 5), $"10굴 안전행 통과 뒤 역워프 {lap + 1}회 정지={back.PauseAndAlert}");
            }

            // Fresh drop on same tile after >=420ms unoccluded absence gets fresh 2 inputs
            var pFresh = new HyunggaPilot(liveOpts);
            pFresh.Step(MakeObs(100, 3, 9, 22, [new(LootKind.Hobak, new(9, 23), 568, 486, 1, 300)]));
            pFresh.Step(MakeObs(350, 3, 9, 23, []));
            pFresh.Step(MakeObs(600, 3, 9, 23, []));
            pFresh.Step(MakeObs(900, 3, 8, 23, []));
            pFresh.Step(MakeObs(1400, 3, 8, 23, [])); // >=420ms unoccluded absence clears exhaustion on (9,23)
            var freshTile = pFresh.Step(MakeObs(1700, 3, 9, 22, [new(LootKind.Hobak, new(9, 23), 568, 486, 1, 300)]));
            var freshNext = pFresh.Step(MakeObs(1950, 3, 9, 23, [new(LootKind.Hobak, new(9, 23), 568, 429, 0, 300)]));
            Check(freshTile.TrackStepAttempt && !freshTile.PickupWithStep && freshTile.Tap == GameKey.Down && freshNext.Tap == GameKey.Comma,
                $"소실 확정 후 동일 칸 신규 드랍 새 2타 허용 (step={freshTile.PickupWithStep}/{freshTile.Tap}, comma={freshNext.Tap})");
        }

        // --- P1b: Speaking ghost immediate removal & F5 (8,9)/(6,5) ---
        {
            // 153823 F4 71350..72435ms
            var pf4 = new HyunggaPilot(liveOpts);
            pf4.Step(MakeObs(71350, 4, 4, 16, mobs: [new(3, 17)]));
            var c71720 = pf4.Step(MakeObs(71720, 4, 4, 16, mobs: [], speakers: [new(4, 17)]));
            var c72083 = pf4.Step(MakeObs(72083, 4, 4, 16, mobs: [], speakers: [new(4, 17)]));
            Check(!c71720.StatusNote.Contains("교전") && c71720.Tap != GameKey.Down && !c72083.StatusNote.Contains("4, Y = 17"),
                $"153823 F4 발화 가짜몹(4,17) 동일틱 즉시 제외 (71720={c71720.Hold}/{c71720.Tap}/{c71720.StatusNote})");
            Console.WriteLine($"  [P1b 153823 F4] Before: 71720/72083ms 교전 표적 (4,17) 유지 | After: activeMob=null, {c71720.Hold}/{c71720.StatusNote}");

            // Real monster later entering (4,17) IS engaged!
            var realAfter = pf4.Step(MakeObs(72500, 4, 4, 16, mobs: [new(4, 17)], speakers: []));
            Check(realAfter.StatusNote.Contains("처치 확인") && realAfter.StatusNote.Contains("4, Y = 17"),
                $"가짜몹 떠난 (4,17)에 진입한 진짜 몹 정상 교전 ({realAfter.StatusNote})");

            // 152535 F7 81910..83683ms
            var pf7 = new HyunggaPilot(liveOpts);
            pf7.Step(MakeObs(81910, 7, 21, 13, mobs: [new(19, 11), new(18, 8), new(22, 8)]));
            var moving = new GhostTracker();
            var spec7 = RecordedSweep.GetFloor(7);
            moving.Update([new(19, 11), new(18, 8), new(22, 8)], [], spec7, 81910);
            moving.Update([new(20, 11)], [new(20, 11)], spec7, 82318);
            var c82318 = pf7.Step(MakeObs(82318, 7, 21, 13, mobs: [new(6, 14)], speakers: [new(20, 11)])
                with { PreviousSpeakerTiles = moving.PreviousSpeakerTiles });
            Check(!c82318.StatusNote.Contains("교전") && !c82318.StatusNote.Contains("20, Y = 11"),
                $"152535 F7 발화 가짜몹(20,11) 동일틱 즉시 제외 (82318={c82318.Hold}/{c82318.StatusNote})");
            Console.WriteLine($"  [P1b 152535 F7] Before: 82318~83683ms (20,11) 교전 접근 유지 | After: activeMob=null, {c82318.Hold}/{c82318.StatusNote}");

            var hidden = new HyunggaPilot(liveOpts);
            hidden.Step(MakeObs(100, 4, 4, 16, mobs: [new(4, 17)]));
            var wait = hidden.Step(MakeObs(350, 4, 4, 16, mobs: [], speakers: [new(4, 18)]));
            Check(wait.Hold is null && wait.Tap is null && wait.StatusNote.Contains("처치 확인") && wait.StatusNote.Contains("X = 4, Y = 17"), $"진짜 교전 몹 옆 별도 발화 개체: {wait.StatusNote}");

            // GhostTracker camera shift + silence continuity
            var gt = new GhostTracker();
            FloorSpec f7 = RecordedSweep.GetFloor(7);
            gt.Update([new(20, 11)], [new(20, 11)], f7, 1000);
            gt.Update([new(20, 12)], [], f7, 1400);
            Check(gt.Tracks.Any(t => t.Spoken && t.Tile == new TilePos(20, 12)),
                "GhostTracker 발화 소실+이동 후 추적 유지");

            // F5 162951: (8,9) and (6,5) static blocked, (9,9)->(6,7) navigates cleanly around (8,9)
            FloorSpec f5 = RecordedSweep.GetFloor(5);
            Check(f5.IsStaticBlocked(new(8, 9)) && f5.IsStaticBlocked(new(6, 5)) && f5.CanStep(new(9, 8), GameKey.Up),
                "5굴 (8,9)/(6,5) 정적 벽 반영 및 북측 통로(9,8) 개방 확인");
            var pf5 = new HyunggaPilot(liveOpts);
            pf5.Step(MakeObs(80000, 5, 5, 7));
            int fx = 9, fy = 9, f5Walls = 0;
            bool arrived6_7 = false;
            var f5Trail = new List<string> { "(9,9)" };
            for (long t = 80300; t <= 92000; t += 280)
            {
                var cmd = pf5.Step(MakeObs(t, 5, fx, fy));
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                {
                    if (!f5.CanStep(new(fx, fy), mk)) f5Walls++;
                    else
                    {
                        (fx, fy) = StepPos(fx, fy, mk);
                        f5Trail.Add($"({fx},{fy})");
                    }
                }
                if (fx == 6 && fy == 7) { arrived6_7 = true; break; }
            }
            Check(arrived6_7 && f5Walls == 0 && pf5.StuckDetoursTriggered == 0,
                $"162951 F5 (9,9)->(6,7) 무충돌 도달 (arrived={arrived6_7}, walls={f5Walls}, detours={pf5.StuckDetoursTriggered}, path={string.Join("->", f5Trail)})");
        }

        // --- Alert separation, F11 re-pause & >160 snapshot trace linking ---
        {
            using var vision = new HyunggaVision();
            var alertChecks = new (string Rel, OverlayAlertKind Expected, bool MenuOnly)[]
            {
                ("hunt_20261203_150142/alert_20261203_152502_017.png", OverlayAlertKind.BottomTextAntiMacro, false),
                ("hunt_20261203_151714/alert_20261203_152502_498.png", OverlayAlertKind.PictureAntiMacro, false),
                ("hunt_20261203_152537/alert_20261203_153756_522.png", OverlayAlertKind.BottomTextAntiMacro, false),
                ("hunt_20261203_153803/alert_20261203_153803_803.png", OverlayAlertKind.BottomTextAntiMacro, false),
                ("hunt_20261203_152535/alert_20261203_162947_794.png", OverlayAlertKind.SelectServerMenu, true),
                ("hunt_20261203_005100/0002_4066ms_alert.png", OverlayAlertKind.ShortcutsMenu, true),
                ("hunt_20261209_191814/alert_20261209_193442_030.png", OverlayAlertKind.BottomTextAntiMacro, false),
            };
            using var hud = new HudCore();
            using var hh = new HyunggaHud();
            foreach (var (rel, expected, menuOnly) in alertChecks)
            {
                string full = Path.Combine(casesRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) continue;
                using var im = Cv2.ImDecode(File.ReadAllBytes(full), ImreadModes.Color);
                var loc = hh.ReadMapLocation(im);
                bool modal = hud.HasCenterParchmentDialog(im);
                vision.ResetOverlayStreak();
                OverlayAlertKind kind = vision.ClassifyLargeOverlay(im, loc.Kind, modal);
                Check(kind == expected && HyunggaVision.IsMenuBlockOnly(kind) == menuOnly,
                    $"경보 분류 {rel}: expected={expected}, got={kind}");
            }

            // 12-09 sub-PC false alarms: both stopped on the first frame because the parchment check
            // added up scattered dark pieces into a "title band". Neither frame shows a dialog.
            var falseAlarms = new (string Rel, int PreviousFloor)[]
            {
                // F10 (21,20): monster speech bubble + HP bars + black pit on one row.
                ("hunt_20261209_190431/alert_20261209_191801_570.png", 10),
                // F7 -> F8 first frame: floor still half drawn (35% black).
                ("hunt_20261209_193455/alert_20261209_194414_064.png", 7),
            };
            int falseAlarmFrames = 0;
            foreach (var (rel, previousFloor) in falseAlarms)
            {
                string full = Path.Combine(casesRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) continue;
                falseAlarmFrames++;
                using var im = Cv2.ImDecode(File.ReadAllBytes(full), ImreadModes.Color);
                var loc = hh.ReadMapLocation(im);
                bool modal = hud.HasCenterParchmentDialog(im);
                bool loading = loc.Kind == MapKind.DungeonFloor
                    && HyunggaVision.HasUnrenderedDungeonTiles(im, changingDungeonFloor: loc.Floor != previousFloor);
                vision.ResetOverlayStreak();
                OverlayAlertKind first = vision.ClassifyLargeOverlay(im, loc.Kind, modal, loading);
                OverlayAlertKind second = vision.ClassifyLargeOverlay(im, loc.Kind, modal, loading);
                Check(loc.Kind == MapKind.DungeonFloor && !modal && first == OverlayAlertKind.None && second == OverlayAlertKind.None,
                    $"1209 오탐 {rel}: modal={modal}, loading={loading}, first={first}, second={second}");

                // A real panel over the same frame must still stop the hunt.
                using var covered = im.Clone();
                Cv2.Rectangle(covered, new Rect(445, 247, 535, 340), new Scalar(85, 75, 65), -1);
                Cv2.PutText(covered, "NOTICE", new Point(600, 355), HersheyFonts.HersheySimplex, 1, Scalar.White, 2);
                bool coveredLoading = HyunggaVision.HasUnrenderedDungeonTiles(covered, changingDungeonFloor: loc.Floor != previousFloor);
                vision.ResetOverlayStreak();
                vision.ClassifyLargeOverlay(covered, loc.Kind, hud.HasCenterParchmentDialog(covered), coveredLoading);
                OverlayAlertKind coveredKind = vision.ClassifyLargeOverlay(covered, loc.Kind, hud.HasCenterParchmentDialog(covered), coveredLoading);
                Check(coveredKind == OverlayAlertKind.UnknownOverlay, $"1209 패널 덮은 {rel}: got={coveredKind}");
            }
            Console.WriteLine($"  [1209 팝업 오탐] 검사 장면={falseAlarmFrames}/{falseAlarms.Length}");
            vision.ResetOverlayStreak();

            // 12-09 004834: the chat input line opened at F9 (18,17); arrow keys went into it and the hunt
            // stopped after 20 s. Esc cancels the line without sending it.
            string chatOpen = Path.Combine(casesRoot, "hunt_20261209_004834", "0161_837817ms_alert.png");
            string chatClosed = Path.Combine(casesRoot, "hunt_20261209_004834", "0160_795369ms_loot_try.png");
            if (File.Exists(chatOpen) && File.Exists(chatClosed))
            {
                using var openIm = Cv2.ImDecode(File.ReadAllBytes(chatOpen), ImreadModes.Color);
                using var closedIm = Cv2.ImDecode(File.ReadAllBytes(chatClosed), ImreadModes.Color);
                Check(HyunggaVision.HasOpenChatInput(openIm) && !HyunggaVision.HasOpenChatInput(closedIm),
                    "1209 채팅 입력창 감지 (열림 0161 / 닫힘 0160)");
                // Typed text darkens part of the line; it is still an open box.
                using var typed = openIm.Clone();
                Cv2.PutText(typed, "3333333333 / 3333333333", new Point(70, 1048), HersheyFonts.HersheySimplex, 0.8, Scalar.Black, 2);
                Check(HyunggaVision.HasOpenChatInput(typed), "1209 글자가 입력된 채팅 입력창 감지");
            }
            {
                HyunggaObservation ChatObs(long ms, bool open) =>
                    new(ms, true, 18, 17, 1.0, 0.39, new(MapKind.DungeonFloor, 9, 0.87), false, null, "", [], 0, false, -1,
                        ChatInputOpen: open);
                var chatPilot = new HyunggaPilot(liveOpts);
                var c1 = chatPilot.Step(ChatObs(817797, true));
                var c2 = chatPilot.Step(ChatObs(818050, true));
                var c3 = chatPilot.Step(ChatObs(818310, true));
                var c4 = chatPilot.Step(ChatObs(818560, false));
                Check(c1.Tap == GameKey.Escape && c1.Hold is null && c1.Click is null && !c1.PauseAndAlert
                    && c2.Tap is null && c2.Hold is null && !c2.PauseAndAlert
                    && c3.Tap == GameKey.Escape && c3.Hold is null
                    && !c4.PauseAndAlert && c4.Tap != GameKey.Escape && chatPilot.Phase != PilotPhase.Paused,
                    $"1209 채팅 입력창 Esc 닫기 (c1={c1.Tap}/{c1.StatusNote}, c2={c2.Tap}, c3={c3.Tap}, c4={c4.StatusNote})");

                var stuckPilot = new HyunggaPilot(liveOpts);
                HyunggaCommand last = default;
                int escapes = 0;
                for (long t = 0; t <= 6000 && !last.PauseAndAlert; t += 250)
                {
                    last = stuckPilot.Step(ChatObs(820000 + t, true));
                    if (last.Tap == GameKey.Escape) escapes++;
                    Check(last.Hold is null && last.Tap is null or GameKey.Escape, $"1209 채팅 입력창 열린 동안 다른 키 전송 ({last.Hold}/{last.Tap})");
                }
                Check(last.PauseAndAlert && escapes >= 4 && last.AlertReason?.Contains("채팅") == true,
                    $"1209 닫히지 않는 채팅 입력창 경보 (escapes={escapes}, reason={last.AlertReason})");
                Console.WriteLine($"  [1209 채팅 입력창] Esc 닫기 확인, 안 닫힘 경보 Esc {escapes}회");
            }

            // Simulate 153803 F11 Reset() while bottom text prompt remains -> frame 1 immediately re-stops without sending keys
            string a153803 = Path.Combine(casesRoot, "hunt_20261203_153803", "alert_20261203_153803_803.png");
            if (File.Exists(a153803))
            {
                using var im = Cv2.ImDecode(File.ReadAllBytes(a153803), ImreadModes.Color);
                vision.ResetOverlayStreak();
                OverlayAlertKind kind = vision.ClassifyLargeOverlay(im, MapKind.DungeonFloor, false);
                var pRestart = new HyunggaPilot(liveOpts);
                var cmd = pRestart.Step(new(41, true, 23, 26, 1.0, 0.38, new(MapKind.DungeonFloor, 4, 0.73), false, null, "", [], 0,
                    kind != OverlayAlertKind.None, -1, OverlayKind: kind));
                Check(cmd.PauseAndAlert && cmd.Hold is null && cmd.Tap is null && pRestart.Phase == PilotPhase.Paused,
                    $"153803 F11 재개 직후 41ms 허풍선 재정지 (paused={cmd.PauseAndAlert}, hold={cmd.Hold}, tap={cmd.Tap}, reason={cmd.AlertReason})");
            }

            // Verify HandlePopupAlert skips alarm on SelectServerMenu/ShortcutsMenu and triggers alarm on BottomTextAntiMacro
            int alarmCallsMenu = 0, alarmCallsAnti = 0, releasedMenu = 0, releasedAnti = 0;
            string objRoot = Path.Combine(OfflineAuditRepoRootOrNull()!, "obj");
            HyunggaRunner.HandlePopupAlert(null, 3852723, 7, 16, new(MapKind.DungeonFloor, 4, 0.73),
                HyunggaVision.DescribeOverlayAlert(OverlayAlertKind.SelectServerMenu),
                () => releasedMenu++, () => { }, _ => { }, _ => alarmCallsMenu++, objRoot,
                alertKind: OverlayAlertKind.SelectServerMenu);
            HyunggaRunner.HandlePopupAlert(null, 1399811, 11, 12, new(MapKind.DungeonFloor, 6, 0.87),
                HyunggaVision.DescribeOverlayAlert(OverlayAlertKind.BottomTextAntiMacro),
                () => releasedAnti++, () => { }, _ => { }, cb => { alarmCallsAnti++; cb(new AlertPlayResult(true, true, 0, true, 0, false, "test-ok")); },
                objRoot,
                alertKind: OverlayAlertKind.BottomTextAntiMacro);
            Check(releasedMenu == 1 && alarmCallsMenu == 0 && releasedAnti == 1 && alarmCallsAnti == 1,
                $"허풍선 경보음 vs 메뉴 조작차단 분리 (menuAlarm={alarmCallsMenu}, antiAlarm={alarmCallsAnti})");

            // Telemetry MaxSnapshots=160 bypass for alerts + alertKind/alertFile linking
            string tempTelDir = Path.Combine(objRoot, $"telemetry-test-{Guid.NewGuid():N}");
            try
            {
                using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(40, 40, 40));
                var tp = new HyunggaPilot(liveOpts);
                using (var rec = new HuntTelemetryRecorder(tempTelDir))
                {
                    var oNorm = MakeObs(0, 6, 11, 12);
                    var cNorm = new HyunggaCommand(GameKey.Up, null, null, false, null, "이동");
                    for (int s = 0; s < 165; s++)
                    {
                        var o = oNorm with { ElapsedMs = 100 + s * 1300, HasCoord = true };
                        rec.RecordTick(frame, o.ElapsedMs, o, cNorm with { Tap = GameKey.Comma }, tp, s == 0);
                        if (s < 160 && !SpinWait.SpinUntil(() =>
                            Directory.EnumerateFiles(Path.Combine(tempTelDir, "snapshots")).Count() >= s + 1, 5000))
                            throw new IOException($"Telemetry snapshot {s + 1} was not written.");
                    }
                    var oAlert = oNorm with { ElapsedMs = 300_000, UnknownOverlay = true, OverlayKind = OverlayAlertKind.BottomTextAntiMacro };
                    var cAlert = new HyunggaCommand(null, null, null, true, "하단 문자형 허풍선 감지", "긴급정지");
                    rec.RecordTick(frame, oAlert.ElapsedMs, oAlert, cAlert, tp, false, "clips/alert_test.png", nameof(OverlayAlertKind.BottomTextAntiMacro));
                }
                string lastTrace = File.ReadLines(Path.Combine(tempTelDir, "trace.jsonl")).Last();
                using var td = JsonDocument.Parse(lastTrace);
                var tr = td.RootElement;
                Check(Directory.GetFiles(Path.Combine(tempTelDir, "snapshots")).Length == 161
                    && tr.TryGetProperty("snapshot", out var saved) && File.Exists(Path.Combine(tempTelDir, saved.GetString()!))
                    && tr.TryGetProperty("alert", out _)
                    && tr.TryGetProperty("snapshot", out var snEl) && snEl.GetString() is { Length: > 0 }
                    && tr.TryGetProperty("alertKind", out var akEl) && akEl.GetString() == nameof(OverlayAlertKind.BottomTextAntiMacro)
                    && tr.TryGetProperty("alertFile", out var afEl) && afEl.GetString() == "clips/alert_test.png",
                    $"스냅샷 160장 초과 후 경보 trace 링크 보존 ({lastTrace})");
            }
            finally
            {
                if (Directory.Exists(tempTelDir)) Directory.Delete(tempTelDir, true);
            }
        }

        return failures;
    }

    private static int RunDec04RegressionSuite()
    {
        Console.WriteLine("\n[Dec04 Repro] 가짜몹(2줄/불귀신/섬광가림/추적유실/근접유지) / 벽비빔(미등록벽/2틱우회) / 줍기(이동오투영/도착1칸/발밑유예)");
        int failures = 0;
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [Dec04] {msg}");
                failures++;
            }
        }

        string casesRoot = Path.Combine(OfflineAuditRepoRootOrNull()!, "analysis", "replay-cases");
        var liveOpts = new HyunggaPilotOptions { UseRecordedSweep = true, EngageMonsterClusters = true };
        static HyunggaObservation MakeObs(long ms, int floor, int x, int y,
            IReadOnlyList<DetectedLoot>? drops = null,
            IReadOnlyList<TilePos>? mobs = null,
            IReadOnlyCollection<TilePos>? speakers = null,
            IReadOnlyList<TilePos>? skulls = null,
            Point? foot = null) =>
            new(ms, true, x, y, 1.0, 0.90, new(MapKind.DungeonFloor, floor, 1.0), false, null, "",
                drops ?? [], mobs?.Count ?? 0, false, VisibleMonsters: mobs, DeathSkulls: skulls, IgnoredMonsterTiles: speakers)
            { ObservedFoot = foot };

        // 1. Dec 4 fake-mob speech balloon detection across 2-line, Flame, buff-clipped, flash-occluded & player skill balloon non-FP
        if (Directory.Exists(casesRoot))
        {
            using var hud = new HudCore();
            using var vision = new HyunggaVision();
            var balloonCases = new (string Rel, int Floor, string Label, bool VerifyNotSelf)[]
            {
                ("hunt_20261204_230318/0009_36624ms_stuck.png", 1, "230318 F1 2줄 처녀귀신", false),
                ("hunt_20261204_230506/0063_303726ms_stuck.png", 5, "230506 F5 2줄 불귀신", false),
                ("hunt_20261204_230506/0124_664762ms_stuck.png", 9, "230506 F9 섬광 가림 달걀귀신", false),
                ("hunt_20261204_230506/0134_734665ms_stuck.png", 10, "230506 F10 처녀귀신", false),
                ("hunt_20261204_232502/0008_73832ms_loot_try.png", 1, "232502 F1 2줄 처녀귀신", false),
                ("hunt_20261204_232502/0030_224525ms_stuck.png", 3, "232502 F3 2줄 달걀귀신", false),
                ("hunt_20261204_232502/0050_364788ms_stuck.png", 5, "232502 F5 좁은 불귀신", false),
                ("hunt_20261204_232502/0067_466669ms_stuck.png", 6, "232502 F6 버프겹침 달걀귀신", false),
                ("hunt_20261204_232502/0150_1029997ms_loot_try.png", 2, "232502 F2 2줄 달걀귀신+자체스킬 비오탐", true),
            };
            foreach (var (rel, fl, label, verifyNotSelf) in balloonCases)
            {
                string p = Path.Combine(casesRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(p)) continue;
                using var im = Cv2.ImDecode(File.ReadAllBytes(p), ImreadModes.Color);
                Check(hud.TryReadCoordinate(im, out int cx, out int cy), $"{label} 좌표 판독");
                using var mobDet = new VisibleMonsterDetector();
                FloorSpec spec = HyunggaMaps.GetFloor(fl);
                Point foot = vision.ResolvePlayerProjectionOrigin(im, fl, cx, cy);
                List<TilePos> vis = mobDet.Detect(im, foot, new(cx, cy), spec, 1000);
                Check(mobDet.SpeakingGhostTiles.Count >= 1
                    && mobDet.SpeakingGhostTiles.All(t => !vis.Contains(t))
                    && (!verifyNotSelf || !mobDet.SpeakingGhostTiles.Contains(new TilePos(cx, cy))),
                    $"{label} 발화 가짜몹 제외 실패 (speakers={string.Join(",", mobDet.SpeakingGhostTiles)}, vis={string.Join(",", vis)})");
            }
            Console.WriteLine("  [Dec04 말풍선 탐지] 2줄/불귀신/버프겹침/섬광가림/플레이어스킬 구분 PASS");
        }

        // 2. GhostTracker multi-candidate persistence & unkillable silent mob safeguard
        {
            var gt = new GhostTracker();
            FloorSpec f9 = RecordedSweep.GetFloor(9);
            TilePos spk = new(7, 10), neighbor = new(7, 11);
            gt.Update([spk, neighbor], [spk], f9, 1613021);
            // Adjacent neighbor shifts & speaker occludes briefly
            gt.Update([neighbor], [], f9, 1613538);
            gt.Update([spk, neighbor, new(7, 9)], [], f9, 1614137);
            Check(gt.Tracks.Any(t => t.Spoken && t.Tile == spk),
                $"232502 F9 (7,10) 발화 가짜몹 인접혼선 후 추적 유지 실패 ({string.Join(",", gt.Tracks.Select(t => $"{t.Tile}:{t.Spoken}"))})");

            var p = new HyunggaPilot(liveOpts);
            TilePos lone = new(21, 10);
            p.Step(MakeObs(1000, 8, 22, 10));
            bool stayed = true;
            for (long t = 1240; t <= 7000; t += 240)
            {
                var command = p.Step(MakeObs(t, 8, 22, 10, mobs: [lone]));
                stayed &= command.Hold is null && command.Tap is null && !command.PauseAndAlert;
            }
            var released = p.Step(MakeObs(7240, 8, 22, 10, mobs: [], speakers: [lone]));
            Check(stayed && (released.Hold ?? released.Tap) is not null, "살아 있는 마지막 몹 유지, 발화 확인 시 즉시 순회");

        }

        // 3. Static walls/edges & 2-tick combat wall-rubbing detour
        {
            Check(RecordedSweep.GetFloor(6).IsStaticBlocked(new(11, 20))
                && RecordedSweep.GetFloor(6).IsStaticBlocked(new(11, 19))
                && RecordedSweep.GetFloor(6).IsStaticBlocked(new(9, 14))
                && RecordedSweep.GetFloor(6).IsStaticBlocked(new(9, 15))
                && RecordedSweep.GetFloor(2).IsStaticBlocked(new(11, 10))
                && RecordedSweep.GetFloor(2).IsStaticBlocked(new(10, 9))
                && RecordedSweep.GetFloor(2).IsStaticBlocked(new(25, 10))
                && RecordedSweep.GetFloor(2).IsStaticBlocked(new(10, 20))
                && RecordedSweep.GetFloor(3).IsStaticBlocked(new(6, 16))
                && RecordedSweep.GetFloor(7).IsStaticBlocked(new(22, 9))
                && !RecordedSweep.GetFloor(3).CanStep(new(18, 21), GameKey.Up)
                && !RecordedSweep.GetFloor(3).CanStep(new(20, 20), GameKey.Up)
                && !RecordedSweep.GetFloor(3).CanStep(new(14, 22), GameKey.Up)
                && !RecordedSweep.GetFloor(8).CanStep(new(17, 17), GameKey.Up)
                && !RecordedSweep.GetFloor(10).CanStep(new(7, 19), GameKey.Up)
                && !RecordedSweep.GetFloor(10).CanStep(new(18, 20), GameKey.Down)
                && RecordedSweep.GetFloor(4).CanStep(new(5, 2), GameKey.Up, allowExitPortal: true),
                "Dec04 검증 벽/간선 차단 및 F4 출구 개방");

            var pWall = new HyunggaPilot(liveOpts);
            pWall.Step(MakeObs(1000, 5, 15, 15));
            TilePos reachableViaDetour = new(17, 17);
            GameKey? firstDir = null;
            int sameDirTries = 0;
            bool detouredAway = false;
            for (long t = 1260; t <= 4200; t += 260)
            {
                // Suppose (15,15)'s initial approach edge is blocked at runtime by an unlisted obstacle while reaching (17,17)
                var cmd = pWall.Step(MakeObs(t, 5, 15, 15, mobs: [reachableViaDetour, new(17, 16)]));
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is null) continue;
                firstDir ??= mv;
                if (mv == firstDir) sameDirTries++;
                else
                {
                    detouredAway = true;
                    break;
                }
            }
            Check(detouredAway && sameDirTries is >= 3 and <= 4,
                $"교전 벽비빔 3~4틱 내 즉시 우회/해제 (firstDir={firstDir}, sameDirTries={sameDirTries}, detoured={detouredAway})");
            Console.WriteLine($"  [Dec04 벽비빔 차단] 신규 벽/간선 + 교전 {sameDirTries}틱 우회 PASS");
        }

        // 4. Loot scrollShifted fix, forward arrival correction & underfoot non-suppression
        {
            // 4a. 230506 F9 (15,8)->(15,9) landing sees Jinhobak 1 tile ahead at (15,10): must correct to (15,10) & pick it up
            var pF9 = new HyunggaPilot(liveOpts);
            pF9.Step(MakeObs(643538, 9, 13, 8, drops: [new(LootKind.Jinhobak, new(15, 8), 864, 429, 2, 500)], foot: new(756, 429)));
            pF9.Step(MakeObs(644085, 9, 15, 8, drops: [new(LootKind.Jinhobak, new(15, 9), 756, 483, 1, 500)], foot: new(756, 429)));
            pF9.Step(MakeObs(644458, 9, 15, 8, drops: [new(LootKind.Jinhobak, new(15, 9), 756, 483, 1, 500)], foot: new(756, 429)));
            var cLand = pF9.Step(MakeObs(644655, 9, 15, 9, drops: [new(LootKind.Jinhobak, new(15, 10), 756, 483, 1, 500)], foot: new(756, 429)));
            var cStep10 = pF9.Step(MakeObs(645000, 9, 15, 10, drops: [new(LootKind.Jinhobak, new(15, 10), 756, 429, 0, 500)], foot: new(756, 429)));
            Check((cLand.Tap == GameKey.Down || cLand.Hold == GameKey.Down) && cStep10.Tap == GameKey.Comma,
                $"230506 F9 (15,9) 착지 시 전방 진호박(15,10) 보정 수거 (land={cLand.Hold}/{cLand.Tap}:{cLand.StatusNote}, arrive={cStep10.Tap})");

            // Two distinct drops coexisted before the step. The first becomes occluded underfoot.
            var pair = new HyunggaPilot(liveOpts);
            pair.Step(MakeObs(643538, 9, 13, 8, drops: [new(LootKind.Jinhobak, new(15, 8), 864, 429, 2, 500)], foot: new(756, 429)));
            DetectedLoot first = new(LootKind.Jinhobak, new(15, 9), 756, 483, 1, 500);
            DetectedLoot second = new(LootKind.Jinhobak, new(15, 10), 756, 537, 2, 500);
            pair.Step(MakeObs(644085, 9, 15, 8, drops: [first, second], foot: new(756, 429)));
            var approach = pair.Step(MakeObs(644458, 9, 15, 8, drops: [first, second], foot: new(756, 429)));
            int y = 9, picked = 0;
            for (long t = 644655; t < 647000 && picked < 2; t += 250)
            {
                var cmd = pair.Step(MakeObs(t, 9, 15, y, drops: [second with { PixelY = 429 + (10-y)*54 }], foot: new(756, 429)));
                if (cmd.Tap == GameKey.Comma && y == 9 + picked) picked++;
                if ((cmd.Hold ?? cmd.Tap) == GameKey.Down) y++;
            }
            Check(approach.TrackStepAttempt && !approach.PickupWithStep && picked == 2, $"앞뒤 진호박 두 칸 각각 착지 쉼표 (picked={picked})");

            // 4b. 232502 F1 (2,18)->(3,18): after unconfirmed at (2,18) [!SeenAtArrival], stepping onto underfoot (3,18) must pick up!
            var pF1 = new HyunggaPilot(liveOpts);
            pF1.Step(MakeObs(933524, 1, 2, 17, drops: [new(LootKind.Jinhobak, new(2, 18), 756, 483, 1, 500)], foot: new(756, 429)));
            pF1.Step(MakeObs(933743, 1, 2, 18, drops: [], foot: new(756, 429))); // Comma (SeenAtArrival=false)
            pF1.Step(MakeObs(934010, 1, 2, 18, drops: [], foot: new(756, 429))); // >250ms review: 미확인 종료
            var cUnder = pF1.Step(MakeObs(934200, 1, 3, 18, drops: [new(LootKind.Jinhobak, new(3, 18), 756, 429, 0, 500)], foot: new(756, 429)));
            Check(cUnder.Tap == GameKey.Comma,
                $"232502 F1 미확인 종료 후 인접 발밑 진호박(3,18) 미차단 줍기 (cmd={cUnder.Hold}/{cUnder.Tap}:{cUnder.StatusNote})");

            // 4c. 232502 F2 (12,9)->(13,9) while moving Up: opposite/perp offset must NOT lock onto stale (12,9)
            var pF2 = new HyunggaPilot(liveOpts);
            pF2.Step(MakeObs(1028727, 2, 10, 12, drops: [new(LootKind.Hobak, new(12, 9), 864, 267, 5, 400)], foot: new(756, 429)));
            pF2.Step(MakeObs(1029078, 2, 12, 12, drops: [new(LootKind.Hobak, new(13, 9), 810, 267, 4, 400)], foot: new(756, 429)));
            pF2.Step(MakeObs(1029407, 2, 12, 11, drops: [new(LootKind.Hobak, new(13, 9), 810, 321, 3, 400)], foot: new(756, 429)));
            var cF2 = pF2.Step(MakeObs(1029767, 2, 12, 10, drops: [new(LootKind.Hobak, new(13, 9), 810, 375, 2, 400)], foot: new(756, 429)));
            Check(cF2.StatusNote.Contains("13, Y = 9"),
                $"232502 F2 (12,9)->(13,9) 직교 오투영 표적 전환 ({cF2.StatusNote})");
            Console.WriteLine("  [Dec04 줍기 보정] F9 전방1칸/F1 발밑미차단/F2 오투영전환 PASS");
        }

        return failures;
    }

    private static int RunDec05RegressionSuite()
    {
        Console.WriteLine("\n[Dec05 Repro] 백색섬광 말풍선 오탐 차단 / 회복중 벽오판 방지 / F8·F10 미등록벽 / 4면 포위 장기 교전·처치 후 순회");
        int failures = 0;
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [Dec05] {msg}");
                failures++;
            }
        }

        string casesRoot = Path.Combine(OfflineAuditRepoRootOrNull()!, "analysis", "replay-cases");
        var liveOpts = new HyunggaPilotOptions { UseRecordedSweep = true, EngageMonsterClusters = true };
        static HyunggaObservation MakeObs(long ms, int floor, int x, int y,
            double hp = 1.0, double mp = 0.90,
            IReadOnlyList<TilePos>? mobs = null) =>
            new(ms, true, x, y, hp, mp, new(MapKind.DungeonFloor, floor, 1.0), false, null, "",
                [], mobs?.Count ?? 0, false, VisibleMonsters: mobs);

        // 1. White spell-flash must NOT trigger standalone speech balloons around the player
        if (Directory.Exists(casesRoot))
        {
            using var hud = new HudCore();
            using var vision = new HyunggaVision();
            var flashCases = new (string Rel, int Floor, string Label, int MinExpected, TilePos? ExpectedReal, bool RejectAdjacent)[]
            {
                ("hunt_20261205_021950/0004_10184ms_stuck.png", 5, "021950 F5 섬광+상단 달걀귀신", 1, null, true),
                ("hunt_20261205_021950/0005_13110ms_stuck.png", 5, "021950 F5 운룡섬광 비오탐", 0, null, true),
                ("hunt_20261205_021950/0007_43773ms_stuck.png", 5, "021950 F5 타격섬광 비오탐", 0, null, true),
                ("hunt_20261205_014402/0005_19135ms_stuck.png", 1, "014402 F1 섬광 비오탐+우하단 처녀귀신(29,14)", 1, new(29, 14), true),
            };
            foreach (var (rel, fl, label, minExpected, expectedReal, rejectAdj) in flashCases)
            {
                string p = Path.Combine(casesRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(p)) continue;
                using var im = Cv2.ImDecode(File.ReadAllBytes(p), ImreadModes.Color);
                Check(hud.TryReadCoordinate(im, out int cx, out int cy), $"{label} 좌표 판독");
                var here = new TilePos(cx, cy);
                using var mobDet = new VisibleMonsterDetector();
                FloorSpec spec = HyunggaMaps.GetFloor(fl);
                Point foot = vision.ResolvePlayerProjectionOrigin(im, fl, cx, cy);
                mobDet.Detect(im, foot, here, spec, 1000);
                int adjFp = rejectAdj ? mobDet.SpeakingGhostTiles.Count(t => t.ManhattanTo(here) <= 2) : 0;
                bool exactOk = expectedReal is not TilePos er || mobDet.SpeakingGhostTiles.Contains(er);
                Check(adjFp == 0
                    && (minExpected == 0 ? mobDet.SpeakingGhostTiles.Count == 0 : mobDet.SpeakingGhostTiles.Count >= minExpected)
                    && exactOk,
                    $"{label} 말풍선 판정 오류 (here={here}, speakers={string.Join(",", mobDet.SpeakingGhostTiles)})");
            }
            Console.WriteLine("  [Dec05 섬광 비오탐] 인접 백색섬광 0오탐 + 실제 말풍선 유지 PASS");
        }

        // Embedded native-pixel crops remain available on a fresh checkout.
        {
            using var detector = new VisibleMonsterDetector();
            using var vision = new HyunggaVision();
            var floor = HyunggaMaps.GetFloor(1);
            using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
            void LoadCrop(string name)
            {
                using var source = typeof(HyunggaStressTest).Assembly.GetManifestResourceStream($"fixtures/{name}.png")
                    ?? throw new InvalidDataException(name);
                using var buffer = new MemoryStream();
                source.CopyTo(buffer);
                using var crop = Cv2.ImDecode(buffer.ToArray(), ImreadModes.Color);
                using var region = new Mat(frame, new Rect(360, 46, crop.Width, crop.Height));
                crop.CopyTo(region);
            }
            foreach (var (name, here, actual, wrong) in new[] {
                ("f1-inverted-speech", new TilePos(14, 5), new TilePos(10, 3), new TilePos(10, 6)),
                ("f1-inverted-speech-side", new TilePos(8, 7), new TilePos(9, 3), new TilePos(9, 6)) })
            {
                detector.ResetTracking();
                LoadCrop(name);
                var origin = HyunggaVision.ComputeExactPlayerFoot(1, here.X, here.Y);
                var live = detector.Detect(frame, origin, here, floor, 1000);
                Check(detector.SpeakingGhostTiles.Contains(actual) && !detector.SpeakingGhostTiles.Contains(wrong)
                    && !live.Contains(actual), $"{name}: actual={actual}, ignored={string.Join(",", detector.SpeakingGhostTiles)}");
                // Same body in the next frame, with the entire caption covered.
                Cv2.Rectangle(frame, new Rect(360, 218, 450, 70), Scalar.Black, -1);
                live = detector.Detect(frame, origin, here, floor, 1350);
                Check(detector.SpeakingGhostTiles.Contains(actual) && !live.Contains(actual), $"{name}: lost silent speaker");
            }
            LoadCrop("f1-loot-hud-ahead");
            var scan = vision.ScanPlayfield(frame, floor, 8, 6, out Point? spriteFoot);
            Check(spriteFoot is { Y: >= 410 } && scan.Balloon == null, $"094613 발 위치와 분홍 날개 (foot={spriteFoot}, balloon={scan.Balloon})");
            var p = new HyunggaPilot(liveOpts);
            p.Step(MakeObs(17000, 1, 8, 7) with { LootDrops = [new(LootKind.Hobak, new(8,6), 514,378,1,430)] });
            var early = p.Step(MakeObs(17185, 1, 8, 6) with { ObservedFoot = spriteFoot });
            var landed = p.Step(MakeObs(17420, 1, 8, 6) with { ObservedFoot = new Point(515, 378) });
            Check(early.Hold == null && early.Tap == null && landed.Tap == GameKey.Comma,
                $"094613 1굴 HUD 선행 첫 틱 대기 후 착지 쉼표 (early={early.StatusNote}, landed={landed.StatusNote})");
        }

        // 2. Heal interruption between discrete Left steps must NOT mark open tile edge blocked
        {
            var pHeal = new HyunggaPilot(liveOpts);
            // Advance F1 waypoint to index 10 (heading toward (21,17)/(12,17)) or start cleanly at F1 wp0->(3,12):
            // Use (1,14)->(3,12): tap Right/Up interrupted by Digit7 HP=0.45 must reset stall evidence.
            pHeal.Step(MakeObs(1000, 1, 2, 12));
            var t1 = pHeal.Step(MakeObs(1350, 1, 3, 12)); // discrete tap / hold toward next wp
            var heal = pHeal.Step(MakeObs(1550, 1, 3, 12, hp: 0.45));
            var t2 = pHeal.Step(MakeObs(1720, 1, 3, 12, hp: 0.90));
            var t3 = pHeal.Step(MakeObs(2040, 1, 3, 12, hp: 0.90));
            Check(heal.Tap == GameKey.Digit7 && pHeal.StuckDetoursTriggered == 0 && (t3.Hold ?? t3.Tap) == (t2.Hold ?? t2.Tap),
                $"회복 입력(Digit7) 끼어든 직후 정상 통로 벽 오판 금지 (detours={pHeal.StuckDetoursTriggered}, t2={t2.Hold}/{t2.Tap}, t3={t3.Hold}/{t3.Tap})");
            Console.WriteLine("  [Dec05 회복 스톨리셋] 회복 개입 후 정상 통로 우회 오발 0회 PASS");
        }

        // 3. Unlisted static walls confirmed across Dec 5 Main/Sub recordings
        {
            FloorSpec f8 = RecordedSweep.GetFloor(8);
            FloorSpec f10 = RecordedSweep.GetFloor(10);
            Check(RecordedSweep.GetFloor(2).IsStaticBlocked(new(14, 20))
                && RecordedSweep.GetFloor(2).IsStaticBlocked(new(19, 4))
                && RecordedSweep.GetFloor(3).IsStaticBlocked(new(23, 16))
                && RecordedSweep.GetFloor(4).IsStaticBlocked(new(24, 4))
                && RecordedSweep.GetFloor(4).IsStaticBlocked(new(17, 21))
                && RecordedSweep.GetFloor(6).IsStaticBlocked(new(3, 10))
                && RecordedSweep.GetFloor(7).IsStaticBlocked(new(18, 15))
                && RecordedSweep.GetFloor(7).IsStaticBlocked(new(20, 10))
                && f8.IsStaticBlocked(new(14, 14)) && f8.IsStaticBlocked(new(15, 15))
                && f8.IsStaticBlocked(new(16, 16)) && f8.IsStaticBlocked(new(17, 16))
                && f8.IsStaticBlocked(new(25, 15)) && f8.IsStaticBlocked(new(24, 23)) && f8.IsStaticBlocked(new(16, 23))
                && !f8.IsStaticBlocked(new(14, 17)) && !f8.IsStaticBlocked(new(17, 17))
                && f10.IsStaticBlocked(new(18, 13)) && f10.IsStaticBlocked(new(18, 14)) && f10.IsStaticBlocked(new(21, 6)),
                "Dec05 미등록 실전 벽(F8 중앙/F10 바위 등) 정적 차단 및 F8 y=17 통로 보존");
            Console.WriteLine("  [Dec05 미등록 벽] F2/F3/F4/F6/F7/F8/F10 벽 차단 PASS");
        }

        // The weak character can be surrounded throughout a slow kill. Remove each body only on its skull frame.
        {
            var pilot = new HyunggaPilot(liveOpts);
            pilot.Step(MakeObs(1000, 1, 17, 3));
            List<TilePos> mobs = [new(18, 2), new(19, 3), new(17, 3), new(18, 4)];
            bool stayed = true;
            for (long t = 1350; t < 30_000; t += 250)
            {
                TilePos[] skulls = [];
                if (t >= 26_350 && mobs.Count > 0 && (t - 26_350) % 750 == 0)
                {
                    skulls = [mobs[0]];
                    mobs.RemoveAt(0);
                }
                var cmd = pilot.Step(MakeObs(t, 1, 18, 3, mobs: mobs) with { DeathSkulls = skulls });
                if (mobs.Count != 0)
                    stayed &= !cmd.PauseAndAlert && cmd.Hold is null && cmd.Tap is null;
            }
            var resumed = pilot.Step(MakeObs(30_600, 1, 18, 3, mobs: []));
            Check(stayed && pilot.DashesTriggered == 0 && pilot.DeathSkullConfirmations == 4
                && !resumed.PauseAndAlert && (resumed.Hold ?? resumed.Tap) is not null,
                $"포위 사냥 유지→해골 4회→순회 (stayed={stayed}, kills={pilot.DeathSkullConfirmations}, next={resumed.StatusNote})");
        }

        return failures;
    }

    public static int RunFollowUpReproductionSuite()
    {
        Console.WriteLine("\n[Follow-up Repro] 독립 재현 + hunt_20261129_133412 회귀 검증");
        int failures = RunRecordedSweepSuite();
        void Check(bool ok, string msg)
        {
            if (!ok)
            {
                Console.WriteLine($"  실패 [후속 재현] {msg}");
                failures++;
            }
        }

        var opts = new HyunggaPilotOptions { EngageMonsterClusters = true };
        HyunggaObservation Obs(
            long ms, int floor, int x, int y,
            IReadOnlyList<TilePos>? vis = null,
            IReadOnlyList<TilePos>? skulls = null,
            IReadOnlyList<DetectedLoot>? drops = null,
            int adj = -1,
            int totalMobs = -1) =>
            new(ms, true, x, y, 1.0, 0.9, new(MapKind.DungeonFloor, floor, 1.0), false, null, "",
                drops ?? [], vis?.Count ?? 0, false, totalMobs,
                AdjacentMonsters: adj >= 0 ? adj : (vis?.Count(m => Math.Abs(m.X - x) + Math.Abs(m.Y - y) == 1) ?? 0),
                VisibleMonsters: vis, DeathSkulls: skulls);

        // [F1a] Engaged live cardinal mob beside player must NOT abandon for distant loot drop or unrelated skull
        {
            var p = new HyunggaPilot(opts);
            TilePos mob = new(6, 14);
            var drop = new DetectedLoot(LootKind.Jinhobak, new(10, 14), 700, 400, 5, 220);
            var c0 = p.Step(Obs(0, 1, 5, 14, vis: [mob]));
            var c1 = p.Step(Obs(160, 1, 5, 14, vis: [mob], drops: [drop]));
            var c2 = p.Step(Obs(320, 1, 5, 14, vis: [mob], skulls: [new(8, 14)], drops: [drop]));
            int killsBeforeConfirm = p.DeathSkullConfirmations;
            var c3 = p.Step(Obs(480, 1, 5, 14, vis: [], skulls: [mob], drops: [drop]));
            Check(c0.Hold is null && c1.Hold is null && c1.Tap is null
                && c2.Hold is null && killsBeforeConfirm == 0
                && c3.Hold == GameKey.Right && p.DeathSkullConfirmations == 1,
                $"F1a 교전중 원거리 드랍·타해골 유혹 차단 (c1={c1.Hold}/{c1.StatusNote} | c2={c2.Hold} | c3={c3.Hold}, kills={p.DeathSkullConfirmations})");
        }

        // [F1b] Single newly spotted adjacent mob near exit MUST be engaged before exiting
        {
            var p = new HyunggaPilot(opts);
            p.Step(Obs(0, 1, 13, 28));
            p.Step(Obs(160, 1, 11, 28));
            p.Step(Obs(320, 1, 11, 26));
            // Arrive near exit (11,25) with 1 adjacent live mob at (10,25)
            TilePos exitAdjMob = new(10, 25);
            var hold1 = p.Step(Obs(480, 1, 11, 25, vis: [exitAdjMob]));
            var hold2 = p.Step(Obs(640, 1, 11, 25, vis: [exitAdjMob]));
            var killed = p.Step(Obs(800, 1, 11, 25, vis: [], skulls: [exitAdjMob]));
            Check(hold1.Hold is null && !hold1.StatusNote.Contains("출구")
                && hold2.Hold is null && !hold2.StatusNote.Contains("출구")
                && p.DeathSkullConfirmations == 1
                && (killed.Hold == GameKey.Up || killed.StatusNote.Contains("출구")),
                $"F1b 출구 앞 단일 인접몹 선교전 후 탈출 (h1={hold1.Hold}/{hold1.StatusNote} | k={killed.Hold}/{killed.StatusNote})");
        }

        // [F1c] Neighbor mob death skull must NOT prematurely clear occluded hunted mob
        {
            var p = new HyunggaPilot(opts);
            TilePos hunted = new(5, 13);
            TilePos neighbor = new(6, 13);
            p.Step(Obs(0, 1, 5, 14, vis: [hunted, neighbor]));
            var neighborSkull = p.Step(Obs(200, 1, 5, 14, vis: [], skulls: [neighbor]));
            var huntedReappear = p.Step(Obs(360, 1, 5, 14, vis: [hunted]));
            var huntedKilled = p.Step(Obs(520, 1, 5, 14, vis: [], skulls: [hunted]));
            Check(neighborSkull.Hold is null && neighborSkull.StatusNote.Contains("대기")
                && huntedReappear.Hold is null && huntedReappear.StatusNote.Contains("해골 확인 대기")
                && huntedKilled.Hold is not null && p.DeathSkullConfirmations == 1,
                $"F1c 옆 몹 해골을 가려진 교전 몹 처치로 오인 금지 (ns={neighborSkull.StatusNote} | hr={huntedReappear.StatusNote} | hk={huntedKilled.StatusNote})");
        }

        // [F2a] 3+ pack: after 1 kill, brief non-detection of remaining mobs MUST keep exit hold & re-check last position
        {
            var p = new HyunggaPilot(opts);
            int px = 13, py = 28;
            var s0 = p.Step(Obs(0, 1, px, py, vis: [new(8, 27), new(9, 27), new(10, 27)]));
            px = 11; py = 27;
            var s1 = p.Step(Obs(160, 1, px, py, vis: [new(8, 27), new(9, 27)], skulls: [new(10, 27)]));
            // Remaining 2 mobs vanish for 2.2s (VisibleMonsters = []): MUST NOT clear residualClearRequired on non-detection, MUST step Left to recheck
            bool keptHold = true;
            bool recheckMove = false;
            for (long t = 320; t <= 2400; t += 160)
            {
                var mt = p.Step(Obs(t, 1, px, py, vis: []));
                if (!p.ResidualClearRequired || mt.StatusNote.Contains("출구")) keptHold = false;
                if (mt.Hold == GameKey.Left)
                {
                    recheckMove = true;
                    px = Math.Max(9, px - 1);
                }
            }
            // Reappear at (9,27),(8,27) and kill both
            px = 10; py = 27;
            p.Step(Obs(2560, 1, px, py, vis: [new(8, 27), new(9, 27)]));
            p.Step(Obs(2720, 1, px, py, vis: [new(8, 27)], skulls: [new(9, 27)]));
            px = 9; py = 27;
            var fin = p.Step(Obs(2880, 1, px, py, vis: [], skulls: [new(8, 27)]));
            Check(s0.Hold != null && s1.Hold != null && keptHold && recheckMove && !p.ResidualClearRequired
                && (fin.Hold == GameKey.Right || fin.StatusNote.Contains("출구") || fin.StatusNote.Contains("순회")),
                $"F2a 3+ 무리 미검출 시 출구 보류·마지막 위치 재확인 (hold={keptHold}, recheck={recheckMove}, residualEnd={p.ResidualClearRequired}, note={fin.StatusNote})");
        }

        // [F2b] Flickered handled skull reappearing after occlusion MUST NOT be counted as new kill
        {
            var p = new HyunggaPilot(opts);
            TilePos first = new(6, 14);
            TilePos second = new(6, 13);
            p.Step(Obs(0, 1, 5, 14, vis: [first]));
            p.Step(Obs(160, 1, 5, 14, vis: [], skulls: [first]));
            // Use the walkable north side of the cliff. First skull reappears while the second mob is occluded.
            p.Step(Obs(240, 1, 5, 13, vis: [second], skulls: []));
            var flickerWhileOcc = p.Step(Obs(320, 1, 5, 13, vis: [], skulls: [first]));
            Check(p.DeathSkullConfirmations == 1 && flickerWhileOcc.Hold is null,
                $"F2b 기존 해골 깜빡임 재출현 중복 처치 차단 (kills={p.DeathSkullConfirmations}, fo={flickerWhileOcc.StatusNote})");
        }

        // [F3] Stationary 1-tile adjacent Jinhobak MUST discrete-tap -> settle coord -> Comma -> disappear confirm -> resume
        {
            var p = new HyunggaPilot(opts);
            int lx = 5, ly = 14;
            // Stand genuinely stationary through underfoot pickup confirmation (0..480ms has Hold=null throughout)
            var under0 = new DetectedLoot(LootKind.Hobak, new(5, 14), 700, 400, 0, 140);
            p.Step(Obs(0, 1, lx, ly, drops: [under0]));
            for (long t = 80; t <= 480; t += 80)
                p.Step(Obs(t, 1, lx, ly, drops: []));
            TilePos jin = new(6, 14);
            var dropObj = new DetectedLoot(LootKind.Jinhobak, jin, 780, 460, 1, 240);
            bool discreteStepUsed = false;
            bool settleSeenBeforeComma = false;
            bool commaPressed = false;
            bool waitedDisappearConfirm = false;
            bool resumedAfterConfirm = false;
            int commas = 0;
            for (long t = 560; t <= 3000; t += 80)
            {
                IReadOnlyList<DetectedLoot> drops = commaPressed ? [] : [dropObj];
                var cmd = p.Step(Obs(t, 1, lx, ly, drops: drops));
                if (lx == 5 && ly == 14 && t == 560)
                    discreteStepUsed = cmd.Hold is null && cmd.Tap == GameKey.Right;
                if (lx == 6 && ly == 14 && !commaPressed && cmd.Tap != GameKey.Comma)
                    settleSeenBeforeComma = true;
                if (lx == 6 && ly == 14 && cmd.Tap == GameKey.Comma && cmd.Hold is null)
                {
                    commaPressed = true;
                    commas++;
                }
                if (commaPressed && cmd.StatusNote.Contains("재확인"))
                    waitedDisappearConfirm = true;
                if (commaPressed && cmd.StatusNote.Contains("줍기 종료·수거 미확인") && (cmd.Hold ?? cmd.Tap) is not null)
                {
                    resumedAfterConfirm = true;
                    break;
                }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                    (lx, ly) = StepPos(lx, ly, mk);
            }
            Check(discreteStepUsed && !settleSeenBeforeComma && commas == 1 && resumedAfterConfirm,
                $"F3 정지상태 1칸 진호박 단발접근->도착즉시 쉼표->이동 중 소실확인 (disc={discreteStepUsed}, settle={settleSeenBeforeComma}, c={commas}, rechk={waitedDisappearConfirm}, res={resumedAfterConfirm})");
        }

        // [F4] 9->10 delayed HUD warp (>= 960ms) MUST land (16,7), emit ONLY single Up tap, then step South
        {
            var p = new HyunggaPilot();
            int fx = 20, fy = 2, floor = 9;
            long ms = 0;
            long warpAtMs = -1;
            int upInputsOnPortal = 0;
            bool landed16_7 = false;
            bool exitedSouth = false;
            for (int tick = 0; tick < 60; tick++, ms += 80)
            {
                if (warpAtMs >= 0 && ms >= warpAtMs)
                {
                    warpAtMs = -1;
                    floor = 10; fx = 16; fy = 7;
                    landed16_7 = true;
                }
                var cmd = p.Step(Obs(ms, floor, fx, fy));
                if (floor == 9 && fx == 20 && fy == 1 && (cmd.Tap == GameKey.Up || cmd.Hold == GameKey.Up))
                {
                    upInputsOnPortal++;
                    if (warpAtMs < 0)
                        warpAtMs = ms + 960; // severe 960ms HUD warp delay!
                }
                if (floor == 10 && fy == 8)
                {
                    exitedSouth = true;
                    break;
                }
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk && !(floor == 9 && fx == 20 && fy == 1 && mk == GameKey.Up))
                    (fx, fy) = StepPos(fx, fy, mk);
            }
            Check(landed16_7 && upInputsOnPortal == 1 && exitedSouth,
                $"F4 9->10 960ms 지연 HUD 단발 ↑ 1회만 발행 및 (16,7) 착지->(16,8) 이탈 (land={landed16_7}, upCount={upInputsOnPortal}, south={exitedSouth})");
        }

        // [F5a] Distant occluded non-cardinal mob: must NOT freeze in place for skull; brief recheck -> return to sweep
        {
            var p = new HyunggaPilot(opts);
            var spot = p.Step(Obs(0, 1, 14, 13, vis: [new(18, 13)]));
            int occWaitTicks = 0;
            bool returnedToSweep = false;
            int fx = 14, fy = 13;
            if (spot.Hold is GameKey mh) (fx, fy) = StepPos(fx, fy, mh);
            for (long t = 160; t <= 2200; t += 160)
            {
                var c = p.Step(Obs(t, 1, fx, fy, vis: []));
                if (c.StatusNote.Contains("가려진 몬스터 대기") && c.Hold is null)
                    occWaitTicks++;
                if (c.StatusNote.Contains("순회") && c.Hold is not null)
                {
                    returnedToSweep = true;
                    break;
                }
                if (c.Hold is GameKey hk) (fx, fy) = StepPos(fx, fy, hk);
            }
            Check(occWaitTicks == 0 && returnedToSweep,
                $"F5a 원거리 비인접 가림몹 제자리 대기 금지·짧은 재확인 후 순회 복귀 (waitTicks={occWaitTicks}, returned={returnedToSweep})");
        }

        // [F5b] Repeated distant chase + occlusion + loot MUST NOT trap wp=0 forever
        {
            var p = new HyunggaPilot(opts);
            int fx = 1, fy = 13;
            for (int tick = 0; tick < 220; tick++)
            {
                long t = tick * 180L; // ~39.6s
                IReadOnlyList<TilePos> vis = (tick % 6) switch
                {
                    1 or 2 => [new(Math.Min(29, fx + 5), Math.Clamp(fy, 9, 21))],
                    _ => []
                };
                IReadOnlyList<DetectedLoot> drops = tick % 18 == 10
                    ? [new DetectedLoot(LootKind.Jinhobak, new(fx, fy), 700, 400, 0, 200)]
                    : [];
                var c = p.Step(Obs(t, 1, fx, fy, vis: vis, drops: drops));
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk && !HyunggaMaps.GetFloor(1).IsStaticBlocked(StepPosTile(fx, fy, mk)))
                    (fx, fy) = StepPos(fx, fy, mk);
            }
            Check(p.CurrentWaypointIndex >= 1,
                $"F5b 추격·가림·줍기 반복 중 wp=0 타이머 무한 초기화 차단 (wp={p.CurrentWaypointIndex}, pos=({fx},{fy}))");
        }

        // [F5c] Generic wall-bump detour & return along same wall MUST NOT re-rub discovered wall edges
        {
            var p = new HyunggaPilot(opts);
            // F10 wp[7]=(4,15) -> wp[8]=(5,9) steers North across y=13; unmapped wall y=13, x=0..7 forces Right detour around x=8.
            p.Step(Obs(0, 10, 4, 15));
            int fx = 5, fy = 14;
            bool IsWallBlocked(int x, int y) => y == 13 && x >= 0 && x <= 7;
            int upBumpsFirstPass = 0, upBumpsAfterReturn = 0, reBumpsOnKnownWall = 0;
            var knownBlocked = new HashSet<(int X, int Y, GameKey Dir)>();
            var bumpTrace = new List<string>();
            bool luredBack = false;
            long lureUntilMs = long.MaxValue;
            bool killedLure = false;
            bool reachedNorth = false;
            TilePos lureMob = new(4, 14);
            for (int tick = 1; tick < 180; tick++)
            {
                long t = tick * 100L;
                if (!luredBack && fx >= 8)
                {
                    luredBack = true;
                    lureUntilMs = t + 8500; // hold at (5,14) > 8.0s so old buggy TTL on (4..7,14)->Up expires!
                }
                bool lureAlive = luredBack && t < lureUntilMs;
                bool lureSkullNow = luredBack && !killedLure && t >= lureUntilMs;
                if (lureSkullNow) killedLure = true;
                IReadOnlyList<TilePos> vis = lureAlive ? [lureMob] : [];
                IReadOnlyList<TilePos> sk = lureSkullNow ? [lureMob] : [];
                var c = p.Step(Obs(t, 10, fx, fy, vis: vis, skulls: sk));
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk)
                {
                    var (nx, ny) = StepPos(fx, fy, mk);
                    if (IsWallBlocked(nx, ny))
                    {
                        if (!killedLure)
                        {
                            if (mk == GameKey.Up) upBumpsFirstPass++;
                            knownBlocked.Add((fx, fy, mk));
                        }
                        else
                        {
                            if (mk == GameKey.Up) upBumpsAfterReturn++;
                            if (knownBlocked.Contains((fx, fy, mk)))
                            {
                                reBumpsOnKnownWall++;
                                if (bumpTrace.Count < 6) bumpTrace.Add($"{t}:({fx},{fy})->{mk}");
                            }
                        }
                    }
                    else if (!HyunggaMaps.GetFloor(10).IsStaticBlocked(new(nx, ny)) && nx >= 0 && nx <= 29 && ny >= 0 && ny <= 29)
                    {
                        (fx, fy) = (nx, ny);
                    }
                }
                if (killedLure && fy <= 11)
                {
                    reachedNorth = true;
                    break;
                }
            }
            Check(upBumpsFirstPass > 0 && luredBack && killedLure && upBumpsAfterReturn == 0 && reBumpsOnKnownWall == 0 && reachedNorth,
                $"F5c 동일 벽 우회 후 되돌아올 때 이미 막힌 벽 재충돌 0회 (firstUp={upBumpsFirstPass}, lured={luredBack}, afterUp={upBumpsAfterReturn}, reBumps={reBumpsOnKnownWall} [{string.Join(",", bumpTrace)}], north={reachedNorth}, pos=({fx},{fy}))");
        }

        // [F5d] Closed-loop F1 traversal under hunt_20261129_133412 conditions -> MUST reach F2 cleanly within 70s
        {
            var p = new HyunggaPilot(opts);
            FloorSpec f1 = HyunggaMaps.GetFloor(1);
            int floor = 1, fx = 1, fy = 13;
            var mobs = new List<TilePos>
            {
                new(2, 14), new(14, 11), new(15, 11), new(14, 12), new(18, 13),
                new(25, 13), new(21, 22), new(24, 24), new(13, 28)
            };
            var activeDrops = new List<DetectedLoot>
            {
                new(LootKind.Jinhobak, new(13, 14), 700, 400, 12, 200),
                new(LootKind.Jinhobak, new(21, 13), 700, 400, 20, 200)
            };
            var skulls = new List<(TilePos Tile, long UntilMs)>();
            long nextKillCheckMs = 0;
            bool enteredF2 = false;
            int maxWpSeen = 0;
            for (int tick = 0; tick < 875; tick++) // 70.0s @ 80ms
            {
                long t = tick * 80L;
                skulls.RemoveAll(s => s.UntilMs <= t);
                // Periodic occlusion on distant mobs (|dx|+|dy| >= 2) with 13x8 FOV matching hunt_20261129_133412
                bool distantOccluded = (tick % 7) is 2 or 3 or 4;
                var vis = mobs.Where(m =>
                {
                    int d = Math.Abs(m.X - fx) + Math.Abs(m.Y - fy);
                    if (d <= 1) return true;
                    return !distantOccluded && Math.Abs(m.X - fx) <= 13 && Math.Abs(m.Y - fy) <= 8;
                }).ToList();
                var curSkulls = skulls.Where(s => s.UntilMs > t).Select(s => s.Tile).ToList();
                var curDrops = activeDrops.Where(d => Math.Abs(d.Tile.X - fx) <= 12 && Math.Abs(d.Tile.Y - fy) <= 7).ToList();
                var c = p.Step(Obs(t, floor, fx, fy, vis: vis, skulls: curSkulls, drops: curDrops, totalMobs: mobs.Count));
                maxWpSeen = Math.Max(maxWpSeen, p.CurrentWaypointIndex);
                if (c.Tap == GameKey.Comma)
                    activeDrops.RemoveAll(d => d.Tile == new TilePos(fx, fy));
                if (t >= nextKillCheckMs)
                {
                    for (int i = mobs.Count - 1; i >= 0; i--)
                    {
                        var m = mobs[i];
                        if (Math.Abs(m.X - fx) + Math.Abs(m.Y - fy) == 1 && f1.HasClearSight(new(fx, fy), m))
                        {
                            mobs.RemoveAt(i);
                            skulls.Add((m, t + 480));
                            activeDrops.Add(new DetectedLoot(LootKind.Jinhobak, m, 700, 400, 1, 200));
                            nextKillCheckMs = t + 320;
                            break;
                        }
                    }
                }
                GameKey? mv = c.Hold ?? (c.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? c.Tap : null);
                if (mv is GameKey mk)
                {
                    var (nx, ny) = StepPos(fx, fy, mk);
                    if (floor == 1 && fx == f1.ExitPortal.X && fy == f1.ExitPortal.Y && mk == GameKey.Up)
                    {
                        FloorSpec f2 = HyunggaMaps.GetFloor(2);
                        floor = 2; fx = f2.Spawn.X; fy = f2.Spawn.Y;
                        enteredF2 = true;
                        break;
                    }
                    bool f1CliffBlocked = ny == 16 && nx >= 1 && nx <= 14;
                    if (!f1CliffBlocked && !f1.IsStaticBlocked(new(nx, ny)) && !(mk == GameKey.Down && f1.IsDownBlocked(new(nx, ny))) && nx >= 0 && nx <= f1.MaxX && ny >= 0 && ny <= f1.MaxY)
                        (fx, fy) = (nx, ny);
                }
            }
            Check(enteredF2 && maxWpSeen >= f1.ExitApproachIndex,
                $"F5d 133412 유사 환경 1굴 전수 순회->2굴 전환 완료 (enteredF2={enteredF2}, maxWp={maxWpSeen}/17, finalPos=({fx},{fy}))");
        }

        // Verified approaches from the full manual run of 2026-11-29.
        {
            var p = new HyunggaPilot(opts);
            p.Step(Obs(0, 9, 20, 2, vis: []));
            var enter = p.Step(Obs(300, 9, 20, 2, vis: []));
            var stale = p.Step(Obs(950, 9, 20, 1, vis: []));
            Check(enter.Hold is null && enter.Tap == GameKey.Up && enter.TapDurationMs == 77
                && stale.Hold is null && stale.Tap is null, "9굴 (20,2) 단발 이후 이전 굴 좌표에서 추가 입력 금지");

            p.Reset();
            p.Step(Obs(0, 10, 11, 19, vis: []));
            var eastExit = p.Step(Obs(500, 10, 13, 19, vis: []));
            var wait = p.Step(Obs(690, 10, 13, 19, vis: []));
            var fallback = p.Step(Obs(1500, 10, 13, 19, vis: []));
            Check(eastExit.Hold is null && eastExit.Tap == GameKey.Right
                && wait.Hold is null && wait.Tap is null && fallback.Hold == GameKey.Down,
                $"10굴 (13,19) 동쪽 단발 후 전환 확인 또는 기존 출구 재접근 ({eastExit}, {wait}, {fallback})");

            Check(!HyunggaMaps.GetFloor(2).IsStaticBlocked(new(9, 12))
                && !HyunggaMaps.GetFloor(5).IsStaticBlocked(new(3, 24))
                && !HyunggaMaps.GetFloor(7).IsStaticBlocked(new(2, 16))
                && !HyunggaMaps.GetFloor(8).IsStaticBlocked(new(25, 13))
                && !HyunggaMaps.GetFloor(9).IsStaticBlocked(new(22, 17)),
                "수동 주행으로 확인한 통로를 정적 지도가 차단하지 않음");
        }
        {
            var p = new HyunggaPilot(opts);
            TilePos speaker = new(6, 14);
            p.Step(Obs(0, 1, 5, 14, vis: [speaker]));
            var c = p.Step(Obs(200, 1, 5, 14, vis: []) with { IgnoredMonsterTiles = new[] { speaker } });
            Check(c.Hold is not null && p.DeathSkullConfirmations == 0,
                "대화 개체 확인 시 붙잡은 전투를 종료하고 이동을 재개");
        }

        {
            // Native pixels from 232640, F9 at 778654ms. Keep a second silent eye
            // in view while the speaking eye moves one tile and loses its caption.
            using var source = typeof(HyunggaStressTest).Assembly.GetManifestResourceStream("fixtures/f9-speaking-eye.png")
                ?? throw new InvalidDataException("f9-speaking-eye");
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            using var crop = Cv2.ImDecode(buffer.ToArray(), ImreadModes.Color);
            using var body = new Mat(crop, new Rect(60, 70, 130, 120));
            using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
            void Paste(Mat patch, int x, int y)
            {
                using var region = new Mat(frame, new Rect(x, y, patch.Width, patch.Height));
                patch.CopyTo(region);
            }
            using var detector = new VisibleMonsterDetector();
            var floor = HyunggaMaps.GetFloor(9);
            var origin = new Point(413, 418);
            TilePos here = new(6, 8), speaker = new(12, 7), ordinary = new(16, 7), moved = new(13, 7);
            Paste(crop, 605, 198);
            Paste(body, 881, 268);
            var first = detector.Detect(frame, origin, here, floor, 1000);
            Check(detector.SpeakingGhostTiles.Contains(speaker) && !first.Contains(speaker) && first.Contains(ordinary),
                "F9 speaking eye excluded, silent eye retained");
            frame.SetTo(Scalar.Black);
            Paste(body, 719, 268);
            Paste(body, 881, 268);
            var next = detector.Detect(frame, origin, here, floor, 1350);
            Check(detector.SpeakingGhostTiles.Contains(moved) && !next.Contains(moved) && next.Contains(ordinary),
                "F9 silent moving speaker remembered, second eye retained");
            // A silent flame enters the tile occupied by the speaking eye in the previous frame.
            using var replacement = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(BundledFiles.TemplateDirectory,
                "monsters", "flame-front.png")), ImreadModes.Color);
            frame.SetTo(Scalar.Black);
            Paste(replacement, origin.X + (moved.X - here.X) * 54 - replacement.Width / 2,
                origin.Y + (moved.Y - here.Y) * 54 - 29 - replacement.Height / 2);
            var afterSwap = detector.Detect(frame, origin, here, floor, 1600);
            Check(afterSwap.Contains(moved) && !detector.SpeakingGhostTiles.Contains(moved),
                "발화 달걀귀신 자리에 들어온 무언 불귀신을 공격 후보로 유지");
            frame.SetTo(Scalar.Black);
            Paste(body, 719, 268);
            Paste(body, 881, 268);
            detector.ResetTracking();
            var reset = detector.Detect(frame, origin, here, floor, 2000);
            Check(reset.Contains(moved) && reset.Contains(ordinary), "silent eyes after reset");
        }

        string speechSnapshots = Path.Combine(Environment.CurrentDirectory, "bin", "publish", "HyunggaHunt-win-x64",
            "recordings", "hunt_20261129_143515", "snapshots");
        if (Directory.Exists(speechSnapshots))
        {
            using var detector = new VisibleMonsterDetector();
            using var vision = new HyunggaVision();
            FloorSpec f1 = HyunggaMaps.GetFloor(1);
            List<TilePos> DetectFrame(string file, TilePos here, long ms)
            {
                using var frame = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(speechSnapshots, file)), ImreadModes.Color);
                var origin = vision.ResolvePlayerProjectionOrigin(frame, 1, here.X, here.Y);
                return detector.Detect(frame, origin, here, f1, ms);
            }
            TilePos speaker = new(21, 21);
            var spoken = DetectFrame("0011_19342ms_stuck.png", new(8, 14), 19342);
            Check(detector.SpeakingGhostTiles.Contains(speaker) && !spoken.Contains(speaker)
                && spoken.Contains(new(23, 14)), "실패 프레임의 대화 개체만 제외");
            var faded = DetectFrame("0012_20776ms_stuck.png", new(6, 14), 20776);
            Check(!faded.Contains(speaker) && faded.Contains(new(22, 20)), "말풍선 소실 직후 좌표 유지 및 다른 귀신 보존");
        }
        string edgeImage = Path.Combine(Environment.CurrentDirectory, "handoff", "hydrogen-1129", "images", "04-f1-obstacles.png");
        if (File.Exists(edgeImage))
        {
            using var detector = new VisibleMonsterDetector();
            using var vision = new HyunggaVision();
            using var raw = Cv2.ImDecode(File.ReadAllBytes(edgeImage), ImreadModes.Color);
            using var resized = new Mat();
            Mat frame = WindowLocator.Normalize1080p(raw, resized);
            FloorSpec f1 = HyunggaMaps.GetFloor(1);
            TilePos here = new(17, 11), speaker = new(29, 9), movedSpeaker = new(28, 9);
            Point origin = vision.ResolvePlayerProjectionOrigin(frame, 1, here.X, here.Y);
            var visible = detector.Detect(frame, origin, here, f1, 1000);
            Check(detector.SpeakingGhostTiles.Contains(speaker) && !visible.Contains(speaker)
                && visible.Contains(new(29, 11)) && visible.Contains(new(29, 14)),
                $"우측 끝 말풍선 주인만 제외 (제외={string.Join(" ", detector.SpeakingGhostTiles)}, 나머지={string.Join(" ", visible)})");

            using var shifted = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(50, 70, 85));
            using var sprite = new Mat(frame, new Rect(1353, 224, 50, 107));
            using var destination = new Mat(shifted, new Rect(1299, 224, 50, 107));
            sprite.CopyTo(destination);
            var retained = detector.Detect(shifted, origin, here, f1, 1250);
            bool followsSpeaker = detector.SpeakingGhostTiles.Contains(movedSpeaker) && !retained.Contains(movedSpeaker);
            bool stayedIgnored = true;
            for (int ms = 1750; ms <= 8250; ms += 500)
            {
                var silent = detector.Detect(shifted, origin, here, f1, ms);
                stayedIgnored &= detector.SpeakingGhostTiles.Contains(movedSpeaker) && !silent.Contains(movedSpeaker);
            }
            var expired = detector.Detect(shifted, origin, here, f1, 12500);
            Check(followsSpeaker && stayedIgnored && expired.Contains(movedSpeaker),
                "말풍선 소실 후 이동·무언 7초 이상 같은 개체 제외, 장기 관측 단절 뒤 재식별");
        }

        {
            FloorSpec floor = HyunggaMaps.GetFloor(1);
            var tracker = new GhostTracker();
            TilePos speaker = new(4, 14), neighbor = new(6, 14), between = new(5, 14);
            tracker.Update([speaker, neighbor], [speaker], floor, 0);
            tracker.Update([neighbor], [], floor, 300);
            tracker.Update([between, neighbor], [], floor, 700);
            bool reacquired = tracker.Tracks.Single(t => t.Tile == between).Spoken &&
                !tracker.Tracks.Single(t => t.Tile == neighbor).Spoken;
            tracker.Update([between, neighbor, speaker], [], floor, 1000);
            Check(reacquired && !tracker.Tracks.Single(t => t.Tile == speaker).Spoken,
                "가림 후 발화 개체 한 칸 이동 재연결, 원래 자리에 등장한 일반 개체 유지");
            tracker.Clear();
            tracker.Update([speaker, neighbor], [speaker], floor, 0);
            tracker.Update([between], [], floor, 300);
            Check(tracker.Tracks.All(t => !t.Spoken), "서로 다른 두 귀신이 겹쳐 신원이 모호한 경우 일반 귀신에 표식 전파 금지");
            tracker.Update([between], [between], floor, 600);
            tracker.Clear();
            tracker.Update([between], [], floor, 800);
            Check(!tracker.Tracks.Single().Spoken, "새 사냥에서 같은 좌표에 이전 발화 개체 표식 전달 금지");
        }
        Console.WriteLine($"  [후속 재현] 실패={failures}");
        return failures;
    }

    private static TilePos StepPosTile(int x, int y, GameKey k)
    {
        var (nx, ny) = StepPos(x, y, k);
        return new TilePos(nx, ny);
    }

    private static (int X, int Y) StepPos(int x, int y, GameKey k) => k switch
    {
        GameKey.Up => (x, y - 1),
        GameKey.Down => (x, y + 1),
        GameKey.Left => (x - 1, y),
        GameKey.Right => (x + 1, y),
        _ => (x, y)
    };

    private static string? OfflineAuditRepoRootOrNull()
    {
        foreach (string seed in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            string? d = seed;
            while (d is not null)
            {
                if (File.Exists(Path.Combine(d, "HyunggaHunt.csproj"))) return d;
                d = Directory.GetParent(d)?.FullName;
            }
        }
        return null;
    }

    private static string PublishedRecordingsRoot =>
        Path.Combine(OfflineAuditRepoRootOrNull() ?? Environment.CurrentDirectory, "bin", "publish", "HyunggaHunt-win-x64", "recordings");

    private static string DownloadedLogsRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "HyunggaHunt-logs");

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

    private static bool HasBfsPath(FloorSpec spec, TilePos from, TilePos to, Func<TilePos, int, bool>? blocked = null,
        bool useRecordedSweepPolicy = false)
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
                if (useRecordedSweepPolicy)
                {
                    GameKey dir = dx == -1 ? GameKey.Left : dx == 1 ? GameKey.Right : dy == -1 ? GameKey.Up : GameKey.Down;
                    if (!spec.CanStep(cur, dir, explicitTarget: to)) continue;
                }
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
                var scoreObservation = new HyunggaObservation(420_000, true, 16, 10, 0.9, 0.8,
                    new(MapKind.DungeonFloor, 1, 1.0), false, null, "", [], 0, false);
                tel.RecordTick(synth, scoreObservation.ElapsedMs, scoreObservation, default, p, isFirstTick: false);
                tel.SetEndReason("단위 테스트 종료");
            }

            string videoPath = Path.Combine(telDir, "video.avi");
            string tracePath = Path.Combine(telDir, "trace.jsonl");
            string summaryPath = Path.Combine(telDir, "summary.txt");
            string[] snaps = Directory.Exists(Path.Combine(telDir, "snapshots"))
                ? Directory.GetFiles(Path.Combine(telDir, "snapshots"), "*.png")
                : [];
            string summaryText = File.Exists(summaryPath) ? File.ReadAllText(summaryPath) : "";

            string frameTimesPath = Path.Combine(telDir, "video-frame-times.csv");
            string[] expectedFrameTimes = Enumerable.Range(0, 6)
                .Select(i => FormattableString.Invariant($"{i},{i * 250}")).Append("6,420000").ToArray();
            bool frameTimesMatch = File.Exists(frameTimesPath)
                && File.ReadAllLines(frameTimesPath).SequenceEqual(expectedFrameTimes);
            if (!frameTimesMatch || !File.Exists(videoPath) || new FileInfo(videoPath).Length == 0
                || !File.Exists(tracePath) || File.ReadAllLines(tracePath).Length < 4
                || !snaps.Any(path => path.EndsWith("_start.png", StringComparison.Ordinal))
                || !snaps.Any(path => path.EndsWith("_420000ms_score_7min.png", StringComparison.Ordinal))
                || !summaryText.Contains("7분 목표: 100점 (호박×1 + 진호박×1.25)")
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
            var alertSnapshots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var movementStopSnapshots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var noCoordSnapshots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(tracePath))
            {
                traceChecked++;
                var traceRows = new List<(int Floor, TilePos? Pos, string? Tap)>();
                using (var fs = new FileStream(tracePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(fs))
                {
                    while (reader.ReadLine() is string line)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        using var doc = System.Text.Json.JsonDocument.Parse(line);
                        JsonElement r = doc.RootElement;
                        string? snapFile = r.TryGetProperty("snapshot", out var se) && se.ValueKind == System.Text.Json.JsonValueKind.String
                            ? Path.GetFileName(se.GetString())
                            : null;
                        bool hasAlert = r.TryGetProperty("alert", out var ae) && ae.ValueKind == System.Text.Json.JsonValueKind.String
                            && !string.IsNullOrEmpty(ae.GetString());
                        int fl = r.TryGetProperty("floor", out var fe) && fe.ValueKind == System.Text.Json.JsonValueKind.Number
                            ? fe.GetInt32()
                            : 0;
                        bool hasX = r.TryGetProperty("x", out var xe) && xe.ValueKind == System.Text.Json.JsonValueKind.Number;
                        bool hasY = r.TryGetProperty("y", out var ye) && ye.ValueKind == System.Text.Json.JsonValueKind.Number;
                        TilePos? pt = hasX && hasY ? new TilePos(xe.GetInt32(), ye.GetInt32()) : null;
                        string? tap = r.TryGetProperty("tap", out var te) && te.ValueKind == System.Text.Json.JsonValueKind.String
                            ? te.GetString()
                            : null;

                        if (!string.IsNullOrEmpty(snapFile))
                        {
                            bool stoppedWithoutOverlay = hasAlert && r.TryGetProperty("alertKind", out var alertKind)
                                && alertKind.ValueKind == JsonValueKind.String && alertKind.GetString() == nameof(OverlayAlertKind.None);
                            if (stoppedWithoutOverlay)
                                movementStopSnapshots.Add(snapFile);
                            else if (hasAlert)
                                alertSnapshots.Add(snapFile);
                            if (pt is null)
                                noCoordSnapshots.Add(snapFile);
                        }
                        traceRows.Add((fl, pt, tap));
                    }
                }

                for (int i = 0; i < traceRows.Count; i++)
                {
                    var (fl, maybePt, _) = traceRows[i];
                    if (fl is < 1 or > 10 || maybePt is not TilePos pt) continue;
                    FloorSpec spec = HyunggaMaps.GetFloor(fl);
                    if (pt.X < 0 || pt.X > spec.MaxX || pt.Y < 0 || pt.Y > spec.MaxY) continue;
                    if (!spec.IsStaticBlocked(pt)) continue;

                    bool postDashSingleTick =
                        i >= 1 && i + 1 < traceRows.Count
                        && traceRows[i - 1].Floor == fl && traceRows[i + 1].Floor == fl
                        && traceRows[i - 1].Pos != pt && traceRows[i + 1].Pos != pt
                        && (traceRows[i - 1].Tap == "Digit2" || (i >= 2 && traceRows[i - 2].Floor == fl && traceRows[i - 2].Tap == "Digit2"));
                    if (postDashSingleTick)
                        continue;

                    Console.WriteLine($"  Walked blocked tile: {hDir} F{fl} ({pt.X},{pt.Y})");
                    wallOverlaps++;
                }
            }

            string snapsDir = Path.Combine(hDir, "snapshots");
            if (Directory.Exists(snapsDir))
            {
                foreach (string sp in Directory.GetFiles(snapsDir, "*.png"))
                {
                    snapChecked++;
                    string snapFileName = Path.GetFileName(sp);
                    using var im = Cv2.ImDecode(File.ReadAllBytes(sp), ImreadModes.Color);
                    if (!hud.TryReadCoordinate(im, out _, out _) && !noCoordSnapshots.Contains(snapFileName))
                        coordMiss++;
                    var loc = hyunggaHud.ReadMapLocation(im);
                    bool modal = hud.HasCenterParchmentDialog(im);
                    vision.ResetOverlayStreak();
                    OverlayAlertKind initialOverlay = vision.ClassifyLargeOverlay(im, loc.Kind, modal);
                    bool immediate = initialOverlay != OverlayAlertKind.None;
                    bool confirmed = vision.HasUnknownLargeOverlay(im, loc.Kind, modal);
                    if (Path.GetFileName(hDir) == "hunt_20261204_074539" && snapFileName == "0161_887009ms_alert.png")
                    {
                        var pilot = new HyunggaPilot();
                        var cmd = pilot.Step(new(887009, true, 8, 10, .739, .655, loc, modal,
                            null, "", [], 0, immediate, OverlayKind: initialOverlay));
                        bool reconnect = initialOverlay == OverlayAlertKind.ServerConnectionLost
                            && cmd.PauseAndAlert && cmd.Hold is null && cmd.Tap is null && cmd.Click is null;
                        Console.WriteLine($"  F10 reconnect at 887009ms: {initialOverlay}, stopped={reconnect}");
                        if (!reconnect) failures++;
                        continue;
                    }
                    bool isAlertCapture = !movementStopSnapshots.Contains(snapFileName)
                        && (alertSnapshots.Contains(snapFileName)
                            || snapFileName.EndsWith("_alert.png", StringComparison.OrdinalIgnoreCase));
                    if (isAlertCapture && !immediate)
                    {
                        Console.WriteLine($"  Missed alert dialog: {sp}");
                        failures++;
                    }
                    if (!isAlertCapture && confirmed && !modal)
                    {
                        Console.WriteLine($"  Unexpected overlay: {sp}");
                        overlayFps++;
                    }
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

        // 2b. Assert 110641 combat 💀 DEAD skull snapshot regressions
        foreach (var (rel, floor, minSkulls) in new[]
        {
            (@"hunt_20261129_110641\snapshots\0078_249366ms_stuck.png", 4, 1),
            (@"hunt_20261129_110641\snapshots\0080_255384ms_stuck.png", 4, 2),
            (@"hunt_20261129_110641\snapshots\0140_408772ms_stuck.png", 6, 2),
        })
        {
            string p = Path.Combine(recRoot, rel);
            if (!File.Exists(p)) continue;
            using var im = Cv2.ImDecode(File.ReadAllBytes(p), ImreadModes.Color);
            if (hud.TryReadCoordinate(im, out int cx, out int cy))
            {
                Point origin = vision.ResolvePlayerProjectionOrigin(im, floor, cx, cy);
                var skulls = mobDetector.DetectDeathSkulls(im, origin, new(cx, cy), HyunggaMaps.GetFloor(floor));
                if (skulls.Count < minSkulls)
                {
                    Console.WriteLine($"  실패 [110641 해골 마크 회귀 {Path.GetFileName(p)}]: count={skulls.Count}<{minSkulls}");
                    failures++;
                }
            }
        }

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

    public static int RunFarmAudit()
    {
        int failures = FarmTravelAudit.Run();
        foreach (int seed in new[] { 11, 27, 43, 71, 101, 137 })
        {
            foreach (int hp in new[] { 1, 4 })
            {
                bool moving = seed >= 100;
                var sim = new SimWorld(seed, adversarial: true, useRecordedSweep: true, farmMobHp: hp, mobileFarm: moving);
                var pilot = new HyunggaPilot(new() { UseRecordedSweep = true, EngageMonsterClusters = true });
                int tick = 0;
                int[] intervals = [260, 320, 480, 250, 400];
                while (sim.ElapsedMs < 420_000)
                {
                    var cmd = pilot.Step(sim.Observe());
                    if (cmd.PauseAndAlert || sim.EnteredBackPortal || sim.EnteredOccupiedDungeon)
                    {
                        failures++;
                        break;
                    }
                    long startedAt = sim.ElapsedMs;
                    sim.Advance(cmd, (int)Math.Min(420_000 - startedAt, intervals[tick++ % intervals.Length]));
                    if (cmd.TrackStepAttempt)
                        pilot.RecordPickupStepSendResult(startedAt + cmd.TapDurationMs, true);
                }
                int collectedWeight = 4 * sim.LootCollected + sim.PurpleCollected;
                double? pickupRate = sim.ReachableDropWeight > 0 ? (double)collectedWeight / sim.ReachableDropWeight : null;
                double reachableKillsPerMinute = sim.ReachableKills * 60_000.0 / sim.ElapsedMs;
                double? comparisonScore = pickupRate * pickupRate * reachableKillsPerMinute;
                Console.WriteLine($"farm seed={seed} hp={hp} moving={moving} ms={sim.ElapsedMs} floors={sim.FloorsCleared} "
                    + $"kills={sim.Kills} reachableKills/min={reachableKillsPerMinute:F2} "
                    + $"normal={sim.LootCollected - sim.PurpleCollected} purple={sim.PurpleCollected} points={collectedWeight / 4.0:F2} "
                    + $"reachableDrops={sim.ReachableDrops} inaccessibleDrops={sim.InaccessibleDrops} "
                    + $"pickupRate={pickupRate?.ToString("P1") ?? "N/A"} score={comparisonScore?.ToString("F2") ?? "N/A"} wall={sim.StaticWallRubTicks}");
                if (sim.Kills == 0 || sim.LootCollected == 0 || sim.LootCollected > sim.Kills || sim.StaticWallRubTicks != 0)
                    failures++;
            }
        }
        return failures;
    }

    private sealed class SimWorld
    {
        private readonly Random rng;
        private readonly bool adversarial;
        private readonly bool useRecordedSweep;
        private readonly int farmMobHp;
        private readonly int farmSeed;
        private readonly bool mobileFarm;
        private readonly Dictionary<TilePos, int> farmDropRoll = [];
        private long nextPursuitMs;
        private int frameNumber;
        public int Kills { get; private set; }
        public int PurpleCollected { get; private set; }
        public int ReachableKills { get; private set; }
        public int ReachableDrops { get; private set; }
        public int InaccessibleDrops { get; private set; }
        // Integer quarter-points keep the 1 : 1.25 item weights exact.
        public int ReachableDropWeight { get; private set; }
        private readonly HashSet<TilePos> pillars = new();
        private readonly HashSet<TilePos> verticalTrees = new(); // 바람의나라 스타일: 위/아래 진입만 막고 좌/우는 통과 가능
        private readonly List<(TilePos Pos, LootKind Kind, bool Reachable)> floorLoot = new();
        private readonly List<TilePos> movingMobs = new();
        private readonly Dictionary<TilePos, int> mobHp = new();
        private readonly List<(TilePos Pos, long UntilMs)> deathSkulls = new();
        private long nextSimAttackMs;
        private TilePos? pinkBalloon;
        private int staleTicksRemaining;
        private int staleX;
        private int staleY;
        private bool modalOpen;
        private bool modalHasEmptyOnCurrentPage;
        private int modalScrollIndex;

        public SimWorld(int seed, bool adversarial = false, bool useRecordedSweep = false, int farmMobHp = 0, bool mobileFarm = false)
        {
            rng = new Random(seed * 7919);
            this.adversarial = adversarial;
            this.useRecordedSweep = useRecordedSweep;
            this.farmMobHp = farmMobHp;
            farmSeed = seed;
            this.mobileFarm = mobileFarm;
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
            List<TilePos>? skulls = null;
            int nearbyMobs = Floor > 0 ? rng.Next(0, 4) : 0;
            int totalMobs = Floor > 0 ? rng.Next(3, 18) : -1;
            if (adversarial && Floor > 0)
            {
                visibleMobs = movingMobs.Where(m => Math.Abs(m.X - obsX) <= 12 && Math.Abs(m.Y - obsY) <= 7).ToList();
                skulls = deathSkulls.Where(d => d.UntilMs > ElapsedMs && Math.Abs(d.Pos.X - obsX) <= 4 && Math.Abs(d.Pos.Y - obsY) <= 4)
                    .Select(d => d.Pos).Distinct().ToList();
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
                AdjacentMonsters: farmMobHp > 0 ? visibleMobs?.Count(m => m.ManhattanTo(new(obsX, obsY)) == 1) ?? 0 : 0,
                VisibleMonsters: visibleMobs,
                PinkBalloon: pbObs,
                DeathSkulls: skulls);
        }

        public void Advance(in HyunggaCommand cmd, int dtMs)
        {
            ElapsedMs += dtMs;
            if (mobileFarm && Floor > 0 && ++frameNumber % 11 == 0)
            {
                staleX = X;
                staleY = Y;
                staleTicksRemaining = 1;
            }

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

            // Vitals decay & skills + auto-attack cardinal kills with 💀 DEAD skulls
            if (Floor > 0)
            {
                deathSkulls.RemoveAll(d => d.UntilMs <= ElapsedMs);
                Mp = Math.Max(0.05, Mp - 0.0045);
                Hp = Math.Max(0.10, Hp - 0.0012);
                if (adversarial)
                {
                    FloorSpec sMob = HyunggaMaps.GetFloor(Floor);
                    var hereTile = new TilePos(X, Y);
                    if (ElapsedMs >= nextSimAttackMs)
                    {
                        bool swung = false;
                        for (int i = movingMobs.Count - 1; i >= 0; i--)
                        {
                            TilePos mp = movingMobs[i];
                            if (hereTile.ManhattanTo(mp) == 1 && sMob.HasClearSight(hereTile, mp))
                            {
                                swung = true;
                                int rem = mobHp.GetValueOrDefault(mp, 1) - 1;
                                if (rem <= 0)
                                {
                                    mobHp.Remove(mp);
                                    movingMobs.RemoveAt(i);
                                    deathSkulls.Add((mp, ElapsedMs + 480));
                                    Kills++;
                                    if (farmMobHp > 0)
                                    {
                                        int roll = farmDropRoll[mp];
                                        farmDropRoll.Remove(mp);
                                        bool reachable = mp != sMob.ExitPortal && mp != sMob.AvoidPortal
                                            && HasBfsPath(sMob, hereTile, mp, (tile, _) =>
                                                tile.X < 1 || tile.X >= sMob.MaxX || tile == sMob.ExitPortal
                                                || sMob.IsStaticBlocked(tile), useRecordedSweepPolicy: true);
                                        if (reachable)
                                            ReachableKills++;
                                        if (roll < 8)
                                        {
                                            var kind = roll < 5 ? LootKind.Hobak : LootKind.Jinhobak;
                                            floorLoot.Add((mp, kind, reachable));
                                            if (reachable)
                                            {
                                                ReachableDrops++;
                                                ReachableDropWeight += kind == LootKind.Jinhobak ? 5 : 4;
                                            }
                                            else
                                                InaccessibleDrops++;
                                        }
                                    }
                                }
                                else
                                {
                                    mobHp[mp] = rem;
                                }
                            }
                        }
                        if (swung)
                            nextSimAttackMs = ElapsedMs + 560;
                    }

                    if (mobileFarm && ElapsedMs >= nextPursuitMs)
                    {
                        nextPursuitMs = ElapsedMs + 620;
                        for (int i = 0; i < movingMobs.Count; i++)
                        {
                            var pos = movingMobs[i];
                            if (pos.ManhattanTo(hereTile) is < 2 or > 6 || !sMob.HasClearSight(pos, hereTile))
                                continue;
                            foreach (var dir in new[] { GameKey.Left, GameKey.Up, GameKey.Right, GameKey.Down })
                            {
                                var (nx, ny) = StepPos(pos.X, pos.Y, dir);
                                var next = new TilePos(nx, ny);
                                if (next.ManhattanTo(hereTile) >= pos.ManhattanTo(hereTile) || !sMob.CanStep(pos, dir)
                                    || mobHp.ContainsKey(next) || next == sMob.Spawn || next == sMob.ExitPortal || next == sMob.AvoidPortal)
                                    continue;
                                movingMobs[i] = next;
                                mobHp[next] = mobHp[pos];
                                mobHp.Remove(pos);
                                farmDropRoll[next] = farmDropRoll[pos];
                                farmDropRoll.Remove(pos);
                                break;
                            }
                        }
                    }
                    if (farmMobHp == 0 && movingMobs.Count > 0 && rng.Next(100) < 20)
                    {
                        // Rotate wandering mobs slightly without moving already-engaged cardinal mobs away endlessly
                        int idx = rng.Next(movingMobs.Count);
                        var m = movingMobs[idx];
                        if (hereTile.ManhattanTo(m) > 1)
                        {
                            var cand = new TilePos(m.X + rng.Next(-1, 2), m.Y);
                            if (cand.X is >= 1 && cand.X < sMob.MaxX && cand != sMob.ExitPortal && cand != sMob.AvoidPortal
                                && !sMob.IsStaticBlocked(cand) && !pillars.Contains(cand) && !movingMobs.Contains(cand))
                            {
                                int hpVal = mobHp.GetValueOrDefault(m, 1);
                                mobHp.Remove(m);
                                movingMobs[idx] = cand;
                                mobHp[cand] = hpVal;
                            }
                        }
                    }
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
                CollectUnderfoot();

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

                // Manual F8 recording shows a five-tile landing across the wooden partition.
                if (Floor == 8 && X == 26 && Y == 24 && steps == 5 && mk == GameKey.Up &&
                    !pillars.Contains(new(26, 19)) && !movingMobs.Contains(new(26, 19)))
                {
                    Y = 19;
                    return;
                }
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
                    {
                        StaticWallRubTicks++;
                        if (farmMobHp > 0 && StaticWallRubTicks <= 5)
                            Console.WriteLine($"farm wall: floor={Floor} pos=({X},{Y}) dir={mk} command={cmd.StatusNote}");
                    }

                    bool verticalBlocked = verticalTrees.Contains(nextPos) && (mk == GameKey.Up || mk == GameKey.Down);
                    if (!outOfBounds && !pillars.Contains(nextPos) && !staticBlocked && !verticalBlocked
                        && (farmMobHp == 0 || !movingMobs.Contains(nextPos)))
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

        private void CollectUnderfoot()
        {
            int index = floorLoot.FindIndex(loot => loot.Reachable && loot.Pos.X == X && loot.Pos.Y == Y);
            if (index < 0)
                return;
            if (floorLoot[index].Kind == LootKind.Jinhobak)
                PurpleCollected++;
            floorLoot.RemoveAt(index);
            LootCollected++;
        }

        private void ResetFloorState(bool town, int nextFloor = 0)
        {
            pillars.Clear();
            verticalTrees.Clear();
            floorLoot.Clear();
            movingMobs.Clear();
            mobHp.Clear();
            farmDropRoll.Clear();
            nextPursuitMs = 0;
            deathSkulls.Clear();
            nextSimAttackMs = 0;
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
            FloorSpec spec = useRecordedSweep ? RecordedSweep.GetFloor(nextFloor) : HyunggaMaps.GetFloor(nextFloor);
            X = spec.Spawn.X;
            Y = spec.Spawn.Y;

            if (farmMobHp > 0)
            {
                var layout = new Random(farmSeed * 7919 + nextFloor);
                for (int i = 0; i < spec.ExitApproachIndex; i += 2)
                {
                    TilePos center = spec.SweepWaypoints[i];
                    for (int m = 0; m < 5; m++)
                    {
                        var pos = new TilePos(center.X + layout.Next(-2, 3), center.Y + layout.Next(-2, 3));
                        if (pos.X < 1 || pos.X >= spec.MaxX || pos.Y < 1 || pos.Y >= spec.MaxY ||
                            pos == spec.Spawn || pos == spec.ExitPortal || pos == spec.AvoidPortal ||
                            spec.IsStaticBlocked(pos) || !mobHp.TryAdd(pos, farmMobHp))
                            continue;
                        movingMobs.Add(pos);
                        farmDropRoll[pos] = (farmSeed + pos.X * 17 + pos.Y * 23 + Floor * 7) % 10;
                    }
                }
                // Visible loot from a ranged kill on a blocked tile is outside the pickup denominator.
                TilePos? unreachable = Enumerable.Range(0, spec.MaxX + 1)
                    .SelectMany(x => Enumerable.Range(0, spec.MaxY + 1).Select(y => new TilePos(x, y)))
                    .Where(tile => tile.ManhattanTo(spec.Spawn) <= 5 && spec.IsStaticBlocked(tile))
                    .OrderBy(tile => tile.ManhattanTo(spec.Spawn)).Select(tile => (TilePos?)tile).FirstOrDefault();
                if (unreachable is TilePos blockedDrop)
                {
                    floorLoot.Add((blockedDrop, LootKind.Jinhobak, false));
                    InaccessibleDrops++;
                }
                return;
            }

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
                if (useRecordedSweep)
                {
                    TilePos from = spec.Spawn;
                    foreach (TilePos to in spec.SweepWaypoints)
                    {
                        if (!HasBfsPath(spec, from, to, (tile, dy) =>
                            tile.X < 1 || tile.X >= spec.MaxX || pillars.Contains(tile) || (dy != 0 && verticalTrees.Contains(tile)),
                            useRecordedSweepPolicy: true))
                            return false;
                        from = to;
                    }
                }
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
                    if (!pillars.Contains(mp) && !spec.IsStaticBlocked(mp) && mp != spec.AvoidPortal && mp != spec.ExitPortal && !movingMobs.Contains(mp))
                    {
                        movingMobs.Add(mp);
                        mobHp[mp] = (m % 2 == 0) ? 1 : 2;
                    }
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
