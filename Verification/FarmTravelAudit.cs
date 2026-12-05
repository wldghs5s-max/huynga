using System.Text.Json;
using OpenCvSharp;

// Physical outcomes are supplied independently of the pilot's route-selection rules.
static class FarmTravelAudit
{
    public static int Run()
    {
        int failures = CheckF9SouthDrop() + CheckSlideLandings() + CheckSubPcStall(false) + CheckSubPcStall(true);
        // 011239 at 1754418ms: first Left was sent, the second was suppressed
        // for a HUD sample. A missing sample cannot prove two failed steps.
        var retryPilot = NewPilot();
        var adjacentJin = new DetectedLoot(LootKind.Jinhobak, new(12, 11), 731, 429, 1, 520);
        var waiting = Observe(9, new(13, 11), 5000) with { LootDrops = [adjacentJin] };
        var first = retryPilot.Step(waiting);
        var heldBack = retryPilot.Step(waiting with { ElapsedMs = 5345 });
        var second = retryPilot.Step(waiting with { ElapsedMs = 5731 });
        var arrived = waiting with { CoordX = 12, ElapsedMs = 6090 };
        var pickup = retryPilot.Step(arrived);
        var later = retryPilot.Step(arrived with { ElapsedMs = 6450 });
        bool retryOk = first.Tap == GameKey.Left && first.PickupWithStep && heldBack.Tap is null
            && heldBack.Hold is null && second.Tap == GameKey.Left && !second.PickupWithStep
            && pickup.Tap == GameKey.Comma && later.Tap != GameKey.Comma;
        Console.WriteLine($"F9 011239 withheld retry: first={first.Tap} wait={heldBack.StatusNote} retry={second.Tap} pickup={pickup.Tap} pass={retryOk}");
        if (!retryOk) failures++;
        // 06:12 and 06:44 main-PC sessions detoured to the north side on the same F1 visit.
        var cliffPilot = NewPilot();
        cliffPilot.Step(Observe(1, new(20, 17), 5000));
        var cliffPos = new TilePos(13, 14);
        int collisions = 0, steps = 0;
        for (; steps < 60 && cliffPos != new TilePos(12, 17); steps++)
        {
            var cmd = cliffPilot.Step(Observe(1, cliffPos, 5300 + steps * 310) with
                { VisibleMonsters = [new(12, 15), new(11, 15)], MpRatio = .4 });
            TilePos next = (cmd.Hold ?? cmd.Tap) switch
            {
                GameKey.Up => new(cliffPos.X, cliffPos.Y - 1), GameKey.Down => new(cliffPos.X, cliffPos.Y + 1),
                GameKey.Left => new(cliffPos.X - 1, cliffPos.Y), GameKey.Right => new(cliffPos.X + 1, cliffPos.Y), _ => cliffPos
            };
            if ((next.X <= 15 && next.Y is 15 or 16) || (next.X is 11 or 12 && next.Y == 14))
                collisions++;
            else cliffPos = next;
        }
        Console.WriteLine($"F1 main-PC cliff: ticks={steps} blockedInputs={collisions} reached={cliffPos == new TilePos(12, 17)}");
        if (collisions > 0 || cliffPos != new TilePos(12, 17)) failures++;

        foreach (int floor in new[] { 2, 6 })
        {
            var portalPilot = NewPilot();
            int x = floor == 2 ? 23 : 24;
            var entry = portalPilot.Step(Observe(floor, new(x, 1), 5000));
            int duplicates = 0;
            foreach (int ms in new[] { 5180, 5360, 5540 })
            {
                var delayed = portalPilot.Step(Observe(floor, new(x, 0), ms));
                if (delayed.Tap is not null || delayed.Hold is not null) duplicates++;
            }
            var retry = portalPilot.Step(Observe(floor, new(x, 0), 5980));
            Console.WriteLine($"F{floor} delayed portal: step={entry.Tap} hold={entry.Hold} duplicate={duplicates} retry={retry.Tap}");
            if (entry.Tap != GameKey.Up || entry.Hold != null || duplicates != 0 || retry.Tap != GameKey.Up) failures++;
        }
        foreach (string mode in new[] { "open", "lateral", "low-mp", "occupied", "speaker-only", "miss" })
        {
            var pilot = NewPilot();
            var pos = mode == "lateral" ? new TilePos(25, 24) : new TilePos(26, 25);
            GameKey? facing = mode == "lateral" ? GameKey.Right : null;
            var goal = new TilePos(25, 14);
            int moves = 0, casts = 0, tick = 0;
            int missedUntil = -1;
            for (; tick < 220 && pos != goal; tick++)
            {
                var obs = Observe(8, pos, 5_000 + tick * 300) with
                {
                    MpRatio = mode == "low-mp" ? .4 : .85,
                    VisibleMonsters = mode == "occupied" ? [new(26, 19)] : [],
                    IgnoredMonsterTiles = mode == "speaker-only" ? [new(26, 19)] : []
                };
                var cmd = pilot.Step(obs);
                var dir = cmd.Hold ?? cmd.Tap;
                if (cmd.PauseAndAlert) break;
                if (pos == new TilePos(26, 24) && cmd.Tap == GameKey.Digit2)
                {
                    casts++;
                    if (cmd.Hold != null || facing != GameKey.Up || cmd.TapDurationMs < 75) failures++;
                    if (mode == "miss") missedUntil = tick + 2;
                    else if (mode is "open" or "lateral") { pos = new(26, 19); moves++; }
                    continue;
                }
                if (tick <= missedUntil || dir is not (GameKey.Left or GameKey.Right or GameKey.Up or GameKey.Down))
                    continue;
                int count = cmd.Tap == GameKey.Digit2 ? 5 : 1;
                facing = dir;
                for (int i = 0; i < count; i++)
                {
                    if (!HyunggaMaps.GetFloor(8).CanStep(pos, dir.Value)) break;
                    pos = dir switch
                    {
                        GameKey.Up => new(pos.X, pos.Y - 1), GameKey.Down => new(pos.X, pos.Y + 1),
                        GameKey.Left => new(pos.X - 1, pos.Y), _ => new(pos.X + 1, pos.Y)
                    };
                    moves++;
                }
            }
            Console.WriteLine($"F8 {mode}: ms={tick * 300} moves={moves} crossingCasts={casts} reached={pos == goal}");
            if (pos != goal || ((mode is "open" or "lateral") && (casts != 1 || moves > 14))
                || (mode is "low-mp" or "occupied" or "speaker-only" && casts != 0) || (mode == "miss" && casts != 1))
                failures++;
        }

        var contact = NewPilot();
        var pair = Observe(4, new(15, 23), 1000) with { VisibleMonsters = [new(16, 23), new(15, 22)] };
        var firstContact = contact.Step(pair);
        var neighbor = contact.Step(pair with { ElapsedMs = 1360, VisibleMonsters = [new(17, 23), new(15, 22)] });
        bool heldContact = firstContact.StatusNote.Contains("X = 16, Y = 23") && neighbor.Hold is null
            && neighbor.Tap is null && neighbor.StatusNote.Contains("처치 확인") && neighbor.StatusNote.Contains("X = 15, Y = 22");
        Console.WriteLine($"F4 target moved out of range with adjacent live mob: stayed={heldContact} decision={neighbor.StatusNote}");
        if (!heldContact) failures++;

        // Preserve drop priority in a permitted aisle. The original 244349ms location
        // is now deliberately outside the hunting route.
        var pickupPilot = NewPilot();
        pickupPilot.Step(Observe(10, new(16, 7), 3500));
        pickupPilot.Step(Observe(10, new(16, 8), 4000));
        var purple = new DetectedLoot(LootKind.Jinhobak, new(11, 14), 0, 0, 3, 450);
        var approachLoot = Observe(10, new(12, 12), 5000) with { LootDrops = [purple] };
        pickupPilot.Step(approachLoot);
        var interrupted = pickupPilot.Step(approachLoot with { ElapsedMs = 5350,
            PinkBalloon = new(new(13, 12), 0, 0, 1, 400) });
        Console.WriteLine($"F10 tracked drop near balloon: {interrupted.StatusNote}");
        if (pickupPilot.Phase != PilotPhase.LootPickup || interrupted.Tap == GameKey.Space) failures++;

        var f4 = NewPilot();
        var pocket = new TilePos(20, 8);
        foreach (var (direction, next) in new[] { (GameKey.Left, new TilePos(19, 8)),
            (GameKey.Up, new TilePos(19, 7)), (GameKey.Up, new TilePos(19, 6)) })
        {
            var move = f4.Step(Observe(4, pocket, 5000 + (20 - pocket.X + 8 - pocket.Y) * 400));
            if ((move.Hold ?? move.Tap) != direction) { failures++; break; }
            pocket = next;
        }
        Console.WriteLine($"F4 manual escape 203649: reached={pocket}");

        var cornerPilot = NewPilot();
        var cornerPos = new TilePos(16, 8);
        var lure = new DetectedLoot(LootKind.Hobak, new(14, 9), 0, 0, 2, 400);
        bool enteredCorner = false;
        for (int t = 0; t < 50 && cornerPos != new TilePos(17, 17); t++)
        {
            var move = cornerPilot.Step(Observe(10, cornerPos, 5000 + 350 * t) with
                { LootDrops = [lure], VisibleMonsters = [new(14, 8), new(13, 8)], MpRatio = .40 });
            cornerPos = (move.Hold ?? move.Tap) switch
            {
                GameKey.Up => cornerPos with { Y = cornerPos.Y - 1 }, GameKey.Down => cornerPos with { Y = cornerPos.Y + 1 },
                GameKey.Left => cornerPos with { X = cornerPos.X - 1 }, GameKey.Right => cornerPos with { X = cornerPos.X + 1 }, _ => cornerPos
            };
            enteredCorner |= cornerPos.X is >= 8 and <= 15 && cornerPos.Y <= 9;
        }
        Console.WriteLine($"F10 entry corner: entered={enteredCorner} destination={cornerPos}");
        if (enteredCorner || cornerPos != new TilePos(17, 17)) failures++;

        foreach (int interval in new[] { 230, 320, 480 })
        {
            var pilot = NewPilot();
            int down = 0, sideways = 0;
            var pos = new TilePos(16, 7);
            for (int tick = 0; tick < 25 && pos.Y < 8; tick++)
            {
                var cmd = pilot.Step(Observe(10, pos, 1000 + tick * interval));
                var dir = cmd.Hold ?? cmd.Tap;
                if (dir is GameKey.Left or GameKey.Right or GameKey.Up) sideways++;
                if (dir == GameKey.Down && ++down == 4) pos = new(16, 8);
            }
            Console.WriteLine($"F10 interval={interval} unsafe={sideways} down={down} cleared={pos.Y == 8}");
            if (sideways != 0 || pos.Y != 8) failures++;
        }

        var blocked = NewPilot();
        var tile = new TilePos(16, 7);
        bool recrossed = false;
        int elapsed = 0;
        for (; elapsed < 16000 && tile.Y < 8; elapsed += 320)
        {
            var cmd = blocked.Step(Observe(10, tile, elapsed));
            TilePos next = (cmd.Hold ?? cmd.Tap) switch
            {
                GameKey.Up => new(tile.X, tile.Y - 1), GameKey.Down => new(tile.X, tile.Y + 1),
                GameKey.Left => new(tile.X - 1, tile.Y), GameKey.Right => new(tile.X + 1, tile.Y), _ => tile
            };
            if (next == new TilePos(16, 8)) continue;
            if (next.Y < 7 || (tile != next && next == new TilePos(16, 7))) recrossed = true;
            tile = next;
        }
        Console.WriteLine($"F10 persistent obstruction: ms={elapsed} recrossed={recrossed} cleared={tile.Y >= 8}");
        if (tile.Y < 8 || recrossed) failures++;
        return failures;
    }

    private static int CheckF9SouthDrop()
    {
        using var resource = typeof(FarmTravelAudit).Assembly.GetManifestResourceStream("fixtures/f9-south-drop.png")
            ?? throw new InvalidDataException("Missing F9 south-room replay crop");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        using var raw = Cv2.ImDecode(buffer.ToArray(), ImreadModes.Color);
        using var crop = new Mat();
        Cv2.Resize(raw, crop, new Size(raw.Width * 2, raw.Height * 2));
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        using var vision = new HyunggaVision();
        var pilot = NewPilot();
        var target = new TilePos(7, 18);
        long now = 1000;
        int failures = 0;
        foreach (var (y, scroll) in new[] { (14, 108), (15, 54), (16, 44), (16, 0), (17, 0), (18, 0), (18, 0) })
        {
            frame.SetTo(Scalar.Black);
            using var window = new Mat(frame, new Rect(104, 470 + scroll, crop.Width, crop.Height));
            crop.CopyTo(window);
            var loot = vision.DetectLootDrops(frame, 7, y, 9);
            var cmd = pilot.Step(Observe(9, new(7, y), now) with { LootDrops = loot });
            if (!loot.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == target)
                || (y < 17 && (cmd.Hold ?? cmd.Tap) != GameKey.Down)
                || (y == 17 && (cmd.Tap != GameKey.Down || !cmd.PickupWithStep))
                || (now == 2750 && cmd.Tap != GameKey.Comma)
                || (now == 3100 && cmd.Tap == GameKey.Comma))
            {
                Console.WriteLine($"F9 drop mismatch: y={y} scroll={scroll} drops={string.Join(' ', loot)} decision={cmd}");
                failures++;
            }
            now += 350;
        }
        Console.WriteLine($"F9 002349 moving camera to pickup at (7,18): failures={failures}");
        return failures;
    }

    private static int CheckSlideLandings()
    {
        var edges = new List<(GameKey, bool, int)>();
        int clock = 0;
        bool sent = InputController.SendPickupStep(GameKey.Left, GameKey.Comma, 60,
            (key, up) => { edges.Add((key, up, clock)); return true; }, ms => clock += ms);
        bool ordered = sent && edges.SequenceEqual(new[] { (GameKey.Comma, false, 0),
            (GameKey.Comma, true, 15), (GameKey.Left, false, 15), (GameKey.Left, true, 75),
            (GameKey.Comma, false, 215), (GameKey.Comma, true, 230), (GameKey.Left, true, 230) });
        int failures = ordered ? 0 : 1;
        foreach (var (hp, expected) in new[] { (.68, GameKey.Comma), (.30, GameKey.Digit7) })
        {
            // 005121 F4 at 1190722 ms. A heal interrupted an already committed one-tile pickup.
            var pilot = NewPilot();
            var drop = new DetectedLoot(LootKind.Hobak, new(5, 16), 730, 430, 1, 220);
            var adjacent = Observe(4, new(6, 16), 1190555) with { LootDrops = [drop] };
            var first = pilot.Step(adjacent);
            var landing = adjacent with { CoordX = 5, ElapsedMs = 1190722, HpRatio = hp };
            var landed = pilot.Step(landing);
            var after = pilot.Step(landing with { ElapsedMs = 1191000, LootDrops = [] });
            if (!first.PickupWithStep || landed.Tap != expected || (hp >= .55 && after.Tap != GameKey.Digit7))
                failures++;
        }
        using var fixture = typeof(FarmTravelAudit).Assembly.GetManifestResourceStream("fixtures/slide-landing.jsonl")
            ?? throw new InvalidDataException("Missing sub-PC slide observations");
        using var reader = new StreamReader(fixture);
        var rows = new List<HuntTraceEntry>();
        while (reader.ReadLine() is string line)
            rows.Add(JsonSerializer.Deserialize<HuntTraceEntry>(line)!);
        foreach (var (floor, approach, arrival, oldComma) in new[] { (1, 36750, 37103, 37268), (10, 375968, 376303, 376486) })
        {
            var pilot = NewPilot();
            int taps = 0;
            long picked = -1;
            bool stepped = false, resumed = false;
            var target = floor == 1 ? new TilePos(21, 20) : new TilePos(20, 19);
            var decisions = new List<string>();
            foreach (var r in rows.Where(r => r.Floor == floor))
            {
                var obs = ObserveTrace(r);
                var pos = new TilePos(obs.CoordX, obs.CoordY);
                var cmd = pilot.Step(obs);
                if (r.Ms >= approach - 1000)
                    decisions.Add($"{r.Ms} {pos} {cmd.StatusNote} {cmd.Tap} paired={cmd.PickupWithStep}");
                if (r.Ms >= approach && r.Ms <= oldComma)
                {
                    if (cmd.PickupWithStep && cmd.Tap == GameKey.Left && new TilePos(pos.X - 1, pos.Y) == target)
                    {
                        taps++;
                        stepped |= r.Ms == approach;
                    }
                    if (cmd.Tap == GameKey.Comma && pos == target) { taps++; picked = r.Ms; }
                }
                if (r.Ms > arrival && (cmd.Hold ?? cmd.Tap) is not null) resumed = true;
            }
            bool ok = stepped && picked == arrival && taps == 2 && resumed;
            Console.WriteLine($"sub-PC F{floor} slide old={oldComma}ms new={picked}ms paired={stepped} pickupInputs={taps} resumed={resumed} pass={ok}");
            if (!ok)
            {
                failures++;
                Console.WriteLine(string.Join(Environment.NewLine, decisions));
            }
        }
        return failures;
    }

    public static int ReplaySnapshots(string recordings)
    {
        using var vision = new HyunggaVision();
        using var mapHud = new HyunggaHud();
        int compared = 0, mismatches = 0, loggedLootDiff = 0, alerts = 0, unexpectedAlerts = 0;
        int unretained = 0, missing = 0;
        bool archive = string.Equals(new DirectoryInfo(recordings).Name, "replay-cases", StringComparison.OrdinalIgnoreCase);
        foreach (string dir in Directory.EnumerateDirectories(recordings, "hunt_*").Order())
        {
            if (Path.GetFileName(dir) == "hunt_20261204_011227")
                mismatches += CheckRecordedStalls(Path.Combine(dir, "trace.jsonl"));
            if (Path.GetFileName(dir) == "hunt_20261204_160255")
                mismatches += CheckCombatDirectionRetries(Path.Combine(dir, "trace.jsonl"));
            if (Path.GetFileName(dir) == "hunt_20261204_205251")
            {
                var pickup = NewPilot();
                bool corrected = false, recoveredNearDrop = false;
                foreach (var line in File.ReadLines(Path.Combine(dir, "trace.jsonl")))
                {
                    var row = JsonSerializer.Deserialize<HuntTraceEntry>(line)!;
                    if (row.Ms < 1_176_000 || row.Ms > 1_813_396) continue;
                    if (row.Ms > 1_186_063 && row.Ms < 1_770_000) continue;
                    var decision = pickup.Step(ObserveTrace(row));
                    if (row.Ms == 1_185_905)
                        corrected = (decision.Hold ?? decision.Tap) == GameKey.Up && !decision.PickupWithStep;
                    if (row.Ms is >= 1_807_826 and <= 1_811_280 && decision.StatusNote.Contains("Hobak") && decision.StatusNote.EndsWith("X = 18, Y = 19 }"))
                        recoveredNearDrop = true;
                }
                Console.WriteLine($"205251 F6 corrected landing={corrected} F3 close pickup={recoveredNearDrop}");
                if (!corrected || !recoveredNearDrop) mismatches++;
            }
            foreach (string line in File.ReadLines(Path.Combine(dir, "trace.jsonl")))
            {
                HuntTraceEntry? row = JsonSerializer.Deserialize<HuntTraceEntry>(line);
                if (row?.Snapshot is null || row.Floor is < 1 or > 10 || row.X is not int x || row.Y is not int y)
                    continue;
                string path = Path.Combine(dir, row.Snapshot);
                if (archive && !File.Exists(path)) path = Path.Combine(dir, Path.GetFileName(row.Snapshot));
                if (!File.Exists(path))
                {
                    if (archive) unretained++;
                    else { missing++; Console.WriteLine($"Missing snapshot: {path}"); }
                    continue;
                }
                using var image = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
                if (image.Empty()) throw new InvalidDataException(row.Snapshot);
                if (row.AlertKind == nameof(OverlayAlertKind.UnknownOverlay)
                    && Path.GetFileName(dir) is "hunt_20261204_150458" or "hunt_20261204_160225")
                {
                    var map = mapHud.ReadMapLocation(image);
                    bool loading = HyunggaVision.HasUnrenderedDungeonTiles(image, changingDungeonFloor: map.Floor != row.Floor);
                    vision.ResetOverlayStreak();
                    var first = vision.ClassifyLargeOverlay(image, map.Kind, row.Modal, loading);
                    var kind = vision.ClassifyLargeOverlay(image, map.Kind, row.Modal, loading);
                    var cmd = NewPilot().Step(ObserveTrace(row) with
                    {
                        Location = map, DungeonTilesLoading = loading, OverlayKind = kind
                    });
                    bool pass = map.Floor == row.Floor + 1 && loading && first == OverlayAlertKind.None && kind == OverlayAlertKind.None
                        && !cmd.PauseAndAlert && cmd.Hold is null && cmd.Tap is null;
                    Console.WriteLine($"{Path.GetFileName(dir)} transition {row.Floor}->{map.Floor}: loading={loading} kind={kind} pass={pass}");
                    if (!pass) mismatches++;
                    using var covered = image.Clone();
                    Cv2.Rectangle(covered, new Rect(445, 247, 535, 340), new Scalar(85, 75, 65), -1);
                    Cv2.PutText(covered, "NOTICE", new Point(600, 355), HersheyFonts.HersheySimplex, 1, Scalar.White, 2);
                    bool coveredLoading = HyunggaVision.HasUnrenderedDungeonTiles(covered, changingDungeonFloor: true);
                    vision.ResetOverlayStreak();
                    vision.ClassifyLargeOverlay(covered, map.Kind, false, coveredLoading);
                    var coveredKind = vision.ClassifyLargeOverlay(covered, map.Kind, false, coveredLoading);
                    var coveredCmd = NewPilot().Step(ObserveTrace(row) with
                    {
                        Location = map, DungeonTilesLoading = coveredLoading, OverlayKind = coveredKind
                    });
                    bool stopped = (row.Floor != 6 || coveredLoading)
                        && coveredKind == OverlayAlertKind.UnknownOverlay && coveredCmd.PauseAndAlert
                        && coveredCmd.Hold is null && coveredCmd.Tap is null && coveredCmd.Click is null;
                    Console.WriteLine($"  superimposed panel loading={coveredLoading} kind={coveredKind} stopped={stopped}");
                    if (!stopped) mismatches++;
                    vision.ResetOverlayStreak();
                    continue;
                }
                if (Path.GetFileName(dir) == "hunt_20261204_074539" && row.Ms == 887009)
                {
                    alerts++;
                    vision.ResetOverlayStreak();
                    if (vision.ClassifyLargeOverlay(image, MapKind.DungeonFloor, row.Modal) != OverlayAlertKind.ServerConnectionLost)
                        mismatches++;
                    vision.ResetOverlayStreak();
                    continue;
                }
                // All 78 saved frames in this interval show the picture prompt or its failure notice.
                // The old build continued moving and recorded them as ordinary "stuck" frames.
                bool incidentDialog = Path.GetFileName(dir) == "hunt_20261202_190823"
                    && row.Ms is >= 297964 and <= 690630;
                if (Path.GetFileName(dir) == "hunt_20261202_235607" && row.Ms == 507228)
                {
                    if (vision.HasUnknownLargeOverlay(image, MapKind.Town, false, false, true)) mismatches++;
                    continue;
                }
                if ((row.Alert is not null && row.AlertKind != nameof(OverlayAlertKind.None)) || incidentDialog)
                {
                    alerts++;
                    vision.ResetOverlayStreak();
                    if (!vision.HasUnknownLargeOverlay(image, MapKind.DungeonFloor, row.Modal)) mismatches++;
                    continue;
                }
                if (row.Modal || HyunggaVision.HasUnrenderedDungeonTiles(image)) continue;
                if (vision.HasUnknownLargeOverlay(image, MapKind.DungeonFloor, false))
                    unexpectedAlerts++;
                var scan = vision.ScanPlayfield(image, HyunggaMaps.GetFloor(row.Floor), x, y);
                var separateLoot = vision.DetectLootDrops(image, x, y, row.Floor);
                if (!scan.Loot.SequenceEqual(separateLoot) || scan.Balloon != vision.DetectPinkBalloon(image, x, y, row.Floor)
                    || scan.Origin != vision.ResolvePlayerProjectionOrigin(image, row.Floor, x, y))
                    mismatches++;
                if (!scan.Loot.SequenceEqual(row.LootTargets ?? [])) loggedLootDiff++;
                compared++;
            }
        }
        Console.WriteLine($"recorded snapshots={compared} alerts={alerts} unexpectedAlerts={unexpectedAlerts} combinedMismatch={mismatches} historicalLootDifferences={loggedLootDiff} archiveUnretained={unretained} missing={missing}");
        return mismatches + unexpectedAlerts + missing + (compared == 0 ? 1 : 0);
    }

    private static int CheckSubPcStall(bool intermittentHud)
    {
        // 011227 at 3141.144s: the player stayed at (2,17) for almost 32 minutes.
        // Keep returning the same coordinate as the crowded room absorbs every move.
        var pilot = NewPilot();
        var observation = Observe(5, new(2, 17), 0);
        HyunggaCommand command = default;
        long elapsed = 0;
        int moves = 0;
        for (; elapsed <= 25_000; elapsed += 360)
        {
            command = pilot.Step(observation with { ElapsedMs = elapsed,
                HasCoord = !intermittentHud || elapsed % 5040 != 360 });
            if (command.PauseAndAlert) break;
            if ((command.Hold ?? command.Tap) is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right)
                moves++;
        }
        bool stopped = elapsed >= 20_000 && elapsed < (intermittentHud ? 25_000 : 21_000) && moves >= 12
            && command.PauseAndAlert && command.Hold is null && command.Tap is null;
        var paused = pilot.Step(observation with { ElapsedMs = elapsed + 360 });
        stopped &= paused.PauseAndAlert && paused.Hold is null && paused.Tap is null;
        Console.WriteLine($"F5 011227 frozen position: intermittentHud={intermittentHud} ms={elapsed} moveAttempts={moves} stopped={stopped}");
        return stopped ? 0 : 1;
    }

    private static HyunggaPilot NewPilot() =>
        new(new() { UseRecordedSweep = true, EngageMonsterClusters = true });

    private static HyunggaObservation ObserveTrace(HuntTraceEntry row)
    {
        var pos = new TilePos(row.X.GetValueOrDefault(), row.Y.GetValueOrDefault());
        var floor = HyunggaMaps.GetFloor(row.Floor);
        return Observe(row.Floor, pos, row.Ms) with
        {
            HasCoord = row.X.HasValue && row.Y.HasValue, HpRatio = row.Hp, MpRatio = row.Mp,
            ParchmentModalOpen = row.Modal, LootDrops = row.LootTargets, NearbyMonsters = row.NearbyMonsters,
            ObservedFoot = row.FootX is int fx && row.FootY is int fy ? new Point(fx, fy) : null,
            VisibleMonsters = row.ScreenMobs, IgnoredMonsterTiles = row.SpeakingGhosts,
            PreviousSpeakerTiles = row.PreviousSpeakerTiles, DeathSkulls = row.DeathSkulls,
            AdjacentMonsters = row.ScreenMobs?.Count(m => pos.ManhattanTo(m) == 1 && floor.HasClearSight(pos, m)) ?? 0
        };
    }

    private static int CheckRecordedStalls(string trace)
    {
        long[] starts = [2_955_494, 3_141_144];
        var pilot = NewPilot();
        int window = 0, passed = 0;
        foreach (string line in File.ReadLines(trace))
        {
            var row = JsonSerializer.Deserialize<HuntTraceEntry>(line)!;
            if (row.Ms < starts[window]) continue;
            long elapsed = row.Ms - starts[window];
            var cmd = pilot.Step(ObserveTrace(row));
            // First window: repeated target loss during combat. Second: attempted moves into an obstruction.
            long expectedAlarmMs = window == 0 ? 90_000 : 20_000;
            if (!cmd.PauseAndAlert && elapsed < expectedAlarmMs + 10_000) continue;
            bool stopped = elapsed >= expectedAlarmMs && elapsed < expectedAlarmMs + 10_000 && cmd.PauseAndAlert
                && cmd.Hold is null && cmd.Tap is null && cmd.StatusNote.Contains("같은 칸 진행 정체");
            Console.WriteLine($"F5 011227 trace {starts[window]}ms: elapsed={elapsed} stopped={stopped}");
            if (stopped) passed++;
            if (++window == starts.Length) break;
            pilot = NewPilot();
        }
        return starts.Length - passed;
    }

    private static int CheckCombatDirectionRetries(string trace)
    {
        var pilot = NewPilot();
        int loggedSouthSteps = 0, failedSouthSteps = 0;
        bool changedDirection = false;
        int loggedAfterDetour = 0, retriesAfterDetour = 0;
        foreach (string line in File.ReadLines(trace))
        {
            var row = JsonSerializer.Deserialize<HuntTraceEntry>(line)!;
            if (row.Ms < 125_531) continue;
            if (row.Ms > 136_513) break;
            var cmd = pilot.Step(ObserveTrace(row));
            if (row.Ms < 128_400) continue;
            if (row.Ms > 131_866)
            {
                if ((row.Hold ?? row.Tap) == nameof(GameKey.Down)) loggedAfterDetour++;
                if ((cmd.Hold ?? cmd.Tap) == GameKey.Down) retriesAfterDetour++;
                continue;
            }
            if ((row.Hold ?? row.Tap) == nameof(GameKey.Down))
                loggedSouthSteps++;
            if ((cmd.Hold ?? cmd.Tap) == GameKey.Down)
                failedSouthSteps++;
            else if ((cmd.Hold ?? cmd.Tap) is GameKey.Left or GameKey.Right or GameKey.Up)
                changedDirection = true;
        }
        bool pass = changedDirection && loggedSouthSteps >= 8 && failedSouthSteps <= 5
            && loggedAfterDetour >= 8 && retriesAfterDetour == 0;
        Console.WriteLine($"F8 160255 retry at (20,15): oldSouth={loggedSouthSteps}+{loggedAfterDetour} newSouth={failedSouthSteps}+{retriesAfterDetour} detoured={changedDirection} pass={pass}");
        return pass ? 0 : 1;
    }

    private static HyunggaObservation Observe(int floor, TilePos pos, long ms) =>
        new(ms, true, pos.X, pos.Y, 1, .85, new(MapKind.DungeonFloor, floor, 1), false, null, "", [], 0, false);
}
