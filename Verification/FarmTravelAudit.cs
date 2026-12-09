using System.Text.Json;
using OpenCvSharp;

// Physical outcomes are supplied independently of the pilot's route-selection rules.
static class FarmTravelAudit
{
    public static int Run()
    {
        int failures = CheckF9SouthDrop() + CheckSlideLandings() + CheckReappearingBurstDrop() + CheckSubPcStall(false) + CheckSubPcStall(true) + CheckDeadlock025031AndClosedLoopPickups() + CheckLandingSinglePickupRegressions() + CheckLootReviewRegressions() + CheckPostCapExceptionSnapshots();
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
        bool retryOk = first.Tap == GameKey.Left && !first.PickupWithStep && heldBack.Tap is null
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
        // 2026-12-08 011329 1142210ms / 005912 2956062ms: a Windows logoff notice took focus, the inactive
        // game dimmed its title to an unreadable gray and the hunt waited silently for 10 minutes.
        var syncPilot = NewPilot();
        syncPilot.Step(Observe(2, new(23, 22), 1000));
        var dimTitle = Observe(2, new(23, 22), 1300) with { Location = new(MapKind.Unknown) };
        var syncFirst = syncPilot.Step(dimTitle);
        var syncBefore = syncPilot.Step(dimTitle with { ElapsedMs = 9200 });
        var syncAlert = syncPilot.Step(dimTitle with { ElapsedMs = 9400 });
        var glitchPilot = NewPilot();
        glitchPilot.Step(Observe(2, new(23, 22), 1000));
        var glitch1 = glitchPilot.Step(dimTitle with { ElapsedMs = 6000 });
        glitchPilot.Step(Observe(2, new(23, 22), 6300));
        var glitch2 = glitchPilot.Step(dimTitle with { ElapsedMs = 6600 });
        var glitch3 = glitchPilot.Step(dimTitle with { ElapsedMs = 12000 });
        bool syncOk = !syncFirst.PauseAndAlert && !syncBefore.PauseAndAlert && syncAlert.PauseAndAlert
            && syncPilot.Phase == PilotPhase.Paused
            && !glitch1.PauseAndAlert && !glitch2.PauseAndAlert && !glitch3.PauseAndAlert;
        Console.WriteLine($"1208 unreadable title alert: first={syncFirst.StatusNote} before={syncBefore.PauseAndAlert} alert={syncAlert.AlertReason} glitchReset={!glitch3.PauseAndAlert} pass={syncOk}");
        if (!syncOk) failures++;

        // 2026-12-08 settle wait: a character pushed back to the source tile before the 600 ms comma
        // sends no comma, so the edge-failure deferral and chase-effort limit must still end the re-approaches.
        {
            var bouncePilot = NewPilot();
            TilePos from = new(8, 7), onto = new(8, 6);
            var item = new DetectedLoot(LootKind.Hobak, onto, 514, 378, 1, 430);
            int approaches = 0, commas = 0;
            var trail = new List<string>();
            long t = 1000;
            for (int cycle = 0; cycle < 10; cycle++, t += 900)
            {
                var step = bouncePilot.Step(Observe(1, from, t) with { LootDrops = [item] });
                trail.Add($"{t} {step.Hold}/{step.Tap}/{step.TrackStepAttempt} {step.StatusNote}");
                if (step.Tap == GameKey.Comma) commas++;
                if (!step.TrackStepAttempt) continue;
                approaches++;
                bouncePilot.RecordCompletedPickupStep(t + 230);
                var land = bouncePilot.Step(Observe(1, onto, t + 360));
                trail.Add($"{t + 360} {land.Hold}/{land.Tap} {land.StatusNote}");
                if (land.Tap == GameKey.Comma) commas++;
            }
            bool released = trail[^1].Contains("순회");
            bool bounceOk = approaches is >= 1 and <= 4 && commas == 0 && released;
            Console.WriteLine($"1208 displaced before settle comma: approaches={approaches} commas={commas} released={released} pass={bounceOk}");
            if (!bounceOk || Environment.GetEnvironmentVariable("HYUNGGA_AUDIT_VERBOSE") == "1")
                Console.WriteLine("  " + string.Join(Environment.NewLine + "  ", trail));
            if (!bounceOk) failures++;
        }

        failures += CheckWallBlockedDropLoop();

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

    // Drives the pilot through a physical world: a move succeeds only if the map allows it and
    // `wall` (an obstruction the map does not know) does not block it.
    private static (List<string> Trail, TilePos End) WalkWithLoot(int floor, TilePos start, DetectedLoot[] drops,
        Func<TilePos, TilePos, bool> wall, long startMs, int ticks, int tickMs = 350, int adjacentMonsters = 0)
    {
        var pilot = NewPilot();
        var spec = HyunggaMaps.GetFloor(floor);
        var pos = start;
        var trail = new List<string>();
        long t = startMs;
        for (int i = 0; i < ticks; i++, t += tickMs)
        {
            var cmd = pilot.Step(Observe(floor, pos, t) with { LootDrops = drops, AdjacentMonsters = adjacentMonsters });
            trail.Add($"{t} ({pos.X},{pos.Y}) {cmd.Hold}/{cmd.Tap} {cmd.StatusNote}");
            if (cmd.TrackStepAttempt)
                pilot.RecordCompletedPickupStep(t + 230);
            if (cmd.PauseAndAlert)
                break;
            GameKey? dir = cmd.Hold ?? cmd.Tap;
            if (dir is not (GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right))
                continue;
            TilePos next = dir switch
            {
                GameKey.Up => new(pos.X, pos.Y - 1), GameKey.Down => new(pos.X, pos.Y + 1),
                GameKey.Left => new(pos.X - 1, pos.Y), _ => new(pos.X + 1, pos.Y)
            };
            if (spec.CanStep(pos, dir.Value, allowExitPortal: true) && !wall(pos, next))
                pos = next;
        }
        return (trail, pos);
    }

    private static int CountChaseEpisodes(List<string> trail, string tileText)
    {
        int episodes = 0;
        bool inChase = false;
        foreach (string line in trail)
        {
            bool chasing = line.Contains(tileText) && (line.Contains("Hobak") || line.Contains("Jinhobak"));
            if (chasing && !inChase) episodes++;
            inChase = chasing;
        }
        return episodes;
    }

    private static int CheckWallBlockedDropLoop()
    {
        int failures = 0;
        bool verbose = Environment.GetEnvironmentVariable("HYUNGGA_AUDIT_VERBOSE") == "1";

        // 2026-12-08 234900 697612..716474ms and 000104 8873ms: an area spell killed ghosts beyond F9's south
        // wall. J(8,21) lay in the west strip under the wall, which no session ever entered ((12,21)->Left 0/19,
        // ->Down 0/24). The pilot walked to (12,21), pushed into the wall and re-chased every ~7 s.
        {
            var jin = new DetectedLoot(LootKind.Jinhobak, new(8, 21), 515, 702, 5, 1105);
            var hob = new DetectedLoot(LootKind.Hobak, new(9, 20), 560, 650, 5, 400);
            var (trail, end) = WalkWithLoot(9, new(13, 16), [jin, hob], (_, _) => false, 8_000, 60);
            int chases = CountChaseEpisodes(trail, "X = 8, Y = 21 }") + CountChaseEpisodes(trail, "X = 9, Y = 20 }");
            bool ok = chases == 0;
            Console.WriteLine($"1209 F9 south-strip drop beyond wall: chases={chases} end=({end.X},{end.Y}) pass={ok}");
            if (!ok || verbose)
                Console.WriteLine("  " + string.Join(Environment.NewLine + "  ", trail.Take(30)));
            if (!ok) failures++;
        }

        // Guard for the same failure where the map is wrong elsewhere. Obstructions the map does not know keep
        // the character in a pocket of F9's west room ((5,16)..(5,17)) next to ghosts, and H(5,18) stays one
        // tile away for 40 s. It may be chased at most twice. (This synthetic pocket does not reproduce the
        // 3.5 s re-chase of 234900 on the old pilot; the F9 strip check above does fail on the old map.)
        {
            var drop = new DetectedLoot(LootKind.Hobak, new(5, 18), 400, 540, 3, 420);
            static bool Inside(TilePos p) => p.X == 5 && p.Y is >= 16 and <= 17;
            bool Barrier(TilePos from, TilePos to) => Inside(from) && !Inside(to);
            var (trail, end) = WalkWithLoot(9, new(5, 16), [drop], Barrier, 8_000, 115, adjacentMonsters: 1);
            int chases = CountChaseEpisodes(trail, "X = 5, Y = 18 }");
            bool ok = chases is >= 1 and <= 2;
            Console.WriteLine($"1209 unknown barrier drop re-chase: chases={chases} ticks={trail.Count} end=({end.X},{end.Y}) pass={ok}");
            if (!ok || verbose)
                Console.WriteLine("  " + string.Join(Environment.NewLine + "  ", trail));
            if (!ok) failures++;
        }

        // 2026-12-09 010245 1706886..1710380ms F8: J(19,19) was seen there from (19,18) and from the corridor,
        // but standing on (19,19) the detector put it one tile down on the wall (19,20). The pilot took that
        // for a wall drop, let go of the target, never sent a comma, and gave up after 8 approaches.
        {
            var pilot = NewPilot();
            var spec = HyunggaMaps.GetFloor(8);
            TilePos dropTile = new(19, 19), wallSide = new(19, 20);
            var pos = new TilePos(19, 16);
            var trail = new List<string>();
            int commasOnDrop = 0;
            long t = 8_000;
            for (int i = 0; i < 40 && commasOnDrop == 0; i++, t += 350)
            {
                DetectedLoot[] seen = pos == dropTile
                    ? [new DetectedLoot(LootKind.Jinhobak, wallSide, 715, 470, 1, 1100)]
                    : [new DetectedLoot(LootKind.Jinhobak, dropTile, 715, 400, pos.ManhattanTo(dropTile), 1100)];
                var cmd = pilot.Step(Observe(8, pos, t) with { LootDrops = seen });
                trail.Add($"{t} ({pos.X},{pos.Y}) {cmd.Hold}/{cmd.Tap} {cmd.StatusNote}");
                if (cmd.TrackStepAttempt)
                    pilot.RecordCompletedPickupStep(t + 230);
                if (cmd.Tap == GameKey.Comma && pos == dropTile)
                    commasOnDrop++;
                GameKey? dir = cmd.Hold ?? cmd.Tap;
                if (dir is not (GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right))
                    continue;
                TilePos next = dir switch
                {
                    GameKey.Up => new(pos.X, pos.Y - 1), GameKey.Down => new(pos.X, pos.Y + 1),
                    GameKey.Left => new(pos.X - 1, pos.Y), _ => new(pos.X + 1, pos.Y)
                };
                if (spec.CanStep(pos, dir.Value, allowExitPortal: true))
                    pos = next;
            }
            bool ok = commasOnDrop > 0;
            Console.WriteLine($"1209 F8 drop read onto wall from its own tile: commasOnDrop={commasOnDrop} ticks={trail.Count} pass={ok}");
            if (!ok || verbose)
                Console.WriteLine("  " + string.Join(Environment.NewLine + "  ", trail));
            if (!ok) failures++;
        }

        // 2026-12-09 193455 210615..219338ms F4 (trace-f4-drop-tile-wobble.jsonl): J(14,20) read as (14,20) while
        // standing still but one tile ahead in the step direction on frames where the HUD tile had just changed
        // ((14,21) after Down, (14,19) after Up, (13,20) after Left, (15,20) after Right). The pilot kept
        // retargeting to those tiles, never pressed comma on (14,20), and gave up with chase_effort_exhausted.
        // Replays the recorded HUD tiles and readings: every Jinhobak reading must come out as (14,20).
        {
            (long Ms, int X, int Y, (LootKind Kind, int X, int Y)[] Drops)[] frames =
            [
                (210615, 14, 20, []), (210790, 14, 20, []), (210963, 14, 20, []), (211140, 14, 20, []),
                (211326, 15, 20, []), (211487, 15, 20, [(LootKind.Jinhobak, 14, 20)]),
                (211695, 15, 21, [(LootKind.Jinhobak, 14, 21)]), (211950, 15, 21, [(LootKind.Jinhobak, 14, 20)]),
                (212120, 15, 21, [(LootKind.Jinhobak, 14, 20)]), (212307, 15, 21, [(LootKind.Jinhobak, 14, 20)]),
                (212522, 15, 21, [(LootKind.Jinhobak, 14, 20)]), (212691, 15, 21, []),
                (212893, 15, 21, [(LootKind.Jinhobak, 14, 20)]), (213059, 15, 21, [(LootKind.Jinhobak, 14, 20)]),
                (213457, 15, 21, [(LootKind.Jinhobak, 14, 20)]),
                (213616, 15, 20, [(LootKind.Hobak, 15, 18), (LootKind.Jinhobak, 14, 19)]),
                (213783, 15, 20, [(LootKind.Jinhobak, 14, 20)]), (213980, 15, 19, [(LootKind.Jinhobak, 14, 20)]),
                (214223, 15, 18, [(LootKind.Jinhobak, 14, 19)]), (214577, 15, 18, [(LootKind.Jinhobak, 14, 20)]),
                (214939, 15, 18, [(LootKind.Jinhobak, 14, 20)]), (215283, 15, 17, [(LootKind.Jinhobak, 14, 20)]),
                (215639, 14, 17, [(LootKind.Jinhobak, 13, 20)]), (216004, 15, 17, [(LootKind.Jinhobak, 15, 20)]),
                (216172, 15, 17, [(LootKind.Jinhobak, 14, 20)]), (216394, 15, 17, [(LootKind.Jinhobak, 14, 20)]),
                (216567, 15, 17, [(LootKind.Jinhobak, 14, 20)]), (216773, 14, 17, [(LootKind.Jinhobak, 13, 20)]),
                (217144, 14, 17, [(LootKind.Jinhobak, 14, 20)]), (217326, 14, 17, [(LootKind.Jinhobak, 14, 20)]),
                (217488, 15, 17, [(LootKind.Jinhobak, 15, 20)]), (217846, 15, 18, [(LootKind.Jinhobak, 14, 21)]),
                (218193, 15, 19, [(LootKind.Jinhobak, 14, 21)]), (218560, 15, 20, [(LootKind.Jinhobak, 14, 20)]),
                (218794, 15, 21, [(LootKind.Jinhobak, 14, 21)]), (218963, 15, 20, [(LootKind.Jinhobak, 14, 19)]),
                (219166, 15, 20, [(LootKind.Jinhobak, 14, 20)]), (219338, 15, 19, [(LootKind.Jinhobak, 14, 19)]),
            ];
            var pilot = NewPilot();
            var trail = new List<string>();
            int readings = 0, raw = 0, onTile = 0, otherKinds = 0;
            foreach (var f in frames)
            {
                var pos = new TilePos(f.X, f.Y);
                DetectedLoot[] seen = f.Drops.Select(d => new DetectedLoot(d.Kind, new TilePos(d.X, d.Y),
                    960 + (d.X - f.X) * 54, 470 + (d.Y - f.Y) * 54, pos.ManhattanTo(new TilePos(d.X, d.Y)), 1100)).ToArray();
                var obs = pilot.StabilizeGroupScroll(Observe(4, pos, f.Ms) with { LootDrops = seen });
                foreach (var d in obs.LootDrops)
                {
                    if (d.Kind != LootKind.Jinhobak)
                    {
                        if (f.Drops.Any(o => o.Kind == d.Kind && o.X == d.Tile.X && o.Y == d.Tile.Y)) otherKinds++;
                        continue;
                    }
                    readings++;
                    if (d.Tile == new TilePos(14, 20)) onTile++;
                }
                raw += f.Drops.Count(d => d.Kind == LootKind.Jinhobak && d.X == 14 && d.Y == 20);
                trail.Add($"{f.Ms} ({f.X},{f.Y}) {string.Join(' ', f.Drops.Select(d => $"{d.Kind}({d.X},{d.Y})"))} -> {string.Join(' ', obs.LootDrops.Select(d => $"{d.Kind}{d.Tile}"))}");
            }
            bool ok = readings > 0 && onTile == readings && otherKinds == 1;
            Console.WriteLine($"1209 F4 drop read one tile ahead while stepping: onTile={onTile}/{readings} raw={raw}/{readings} hobakKept={otherKinds} pass={ok}");
            if (!ok || verbose)
                Console.WriteLine("  " + string.Join(Environment.NewLine + "  ", trail));
            if (!ok) failures++;
        }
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
                || (y == 17 && (cmd.Tap != GameKey.Down || cmd.PickupWithStep))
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

    private static int CheckReappearingBurstDrop()
    {
        // 094613: the F1 pumpkin at (8,6) was hidden at landing and visible again from (8,7).
        var pilot = NewPilot();
        TilePos source = new(8, 7), target = new(8, 6);
        var drop = new DetectedLoot(LootKind.Hobak, target, 514, 378, 1, 430);
        var approach = pilot.Step(Observe(1, source, 1000) with { LootDrops = [drop] });
        pilot.RecordCompletedPickupStep(1230);
        // 2026-12-08: the landing comma waits for the 600 ms settle point, so each landing holds one extra frame.
        var hiddenLanding = pilot.Step(Observe(1, target, 1360));
        var settledComma = pilot.Step(Observe(1, target, 1620));
        var firstSight = pilot.Step(Observe(1, source, 1910) with { LootDrops = [drop] });
        var retry = pilot.Step(Observe(1, source, 2160) with { LootDrops = [drop] });
        pilot.RecordCompletedPickupStep(2390);
        pilot.Step(Observe(1, target, 2520));
        pilot.Step(Observe(1, target, 2780));
        var afterFailure = new[] { 3070, 3320, 3620, 5520 }.Select(ms =>
            pilot.Step(Observe(1, source, ms) with { LootDrops = [drop] })).ToArray();
        bool passed = hiddenLanding.Tap is null && hiddenLanding.Hold is null && settledComma.Tap == GameKey.Comma
            && approach.TrackStepAttempt && !approach.PickupWithStep && !firstSight.PickupWithStep
            && !retry.PickupWithStep && retry.Tap == GameKey.Up
            && afterFailure.All(cmd => !cmd.PickupWithStep && cmd.Tap != GameKey.Comma);
        Console.WriteLine($"F1 094613 remaining pumpkin: first={firstSight.PickupWithStep} retry={retry.PickupWithStep}/{retry.Tap} bounded={passed}");
        if (!passed)
            Console.WriteLine($"  approach={approach.Tap}/{approach.StatusNote} landing={hiddenLanding.Tap}/{hiddenLanding.StatusNote} "
                + $"settled={settledComma.Tap}/{settledComma.StatusNote} "
                + $"first={firstSight.Tap}/{firstSight.StatusNote} retry={retry.Hold}/{retry.Tap}/{retry.StatusNote} "
                + $"after={string.Join(" | ", afterFailure.Select(c => $"{c.Hold}/{c.Tap}/{c.StatusNote}"))}");
        int failures = passed ? 0 : 1;
        // Main PC 014022: both items were still detected on the first HUD-confirmed landing.
        foreach (var (from, to, kind) in new[] {
            (new TilePos(2, 11), new TilePos(2, 12), LootKind.Hobak),
            (new TilePos(5, 10), new TilePos(4, 10), LootKind.Jinhobak) })
        {
            var landingPilot = NewPilot();
            var item = drop with { Tile = to, Kind = kind };
            if (!landingPilot.Step(Observe(1, from, 1000) with { LootDrops = [item] }).TrackStepAttempt)
            {
                Console.WriteLine($"F1 014022 landing {to}: step not tracked pass=False");
                failures++;
                continue;
            }
            landingPilot.RecordCompletedPickupStep(1230);
            // 2026-12-08 sub-PC: a comma under 600 ms after the step key missed 12-16% of the time,
            // so the HUD-confirmed landing at 369 ms waits in place and picks at the settle point.
            var landed = landingPilot.Step(Observe(1, to, 1369) with { LootDrops = [item] });
            var settled = landingPilot.Step(Observe(1, to, 1620) with { LootDrops = [item] });
            var next = landingPilot.Step(Observe(1, to, 1780) with { LootDrops = [item] });
            if (landed.Tap != null || landed.Hold != null || settled.Tap != GameKey.Comma || settled.Hold != null
                || next.Tap == GameKey.Comma)
            {
                Console.WriteLine($"F1 014022 landing {to}: landed={landed.Hold}/{landed.Tap}/{landed.StatusNote} "
                    + $"settled={settled.Tap} next={next.Tap}/{next.StatusNote} pass=False");
                failures++;
            }
        }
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
            if (first.Tap != GameKey.Left || first.PickupWithStep || landed.Tap != expected || (hp >= .55 && after.Tap != GameKey.Digit7))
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
                    if (!cmd.PickupWithStep && cmd.Tap == GameKey.Left && new TilePos(pos.X - 1, pos.Y) == target)
                    {
                        stepped |= r.Ms == approach;
                    }
                    if (cmd.Tap == GameKey.Comma && pos == target) { taps++; picked = r.Ms; }
                }
                if (r.Ms > arrival && (cmd.Hold ?? cmd.Tap) is not null) resumed = true;
            }
            bool ok = stepped && picked == arrival && taps == 1 && resumed;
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
            if (archive && !File.Exists(Path.Combine(dir, "trace.jsonl")))
                continue;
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

    private static int CheckDeadlock025031AndClosedLoopPickups()
    {
        int failures = 0;
        void Verify(bool cond, string msg)
        {
            Console.WriteLine($"  [025031/ClosedLoop] {msg} {(cond ? "PASS" : "FAIL")}");
            if (!cond) failures++;
        }

        // 1. Real 025031 trace slice replay: fixed F3 BlockedEdges (24,5)-(24,4) prevents Up-into-wall at 1862176ms
        using var slice = typeof(FarmTravelAudit).Assembly.GetManifestResourceStream("fixtures/f3-loot-deadlock.jsonl")
            ?? throw new InvalidDataException("Missing F3 loot regression observations");
        using (var reader = new StreamReader(slice))
        {
            var slicePilot = NewPilot();
            var sliceRows = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => JsonSerializer.Deserialize<HuntTraceEntry>(l)!);
            HyunggaCommand? at1862176 = null;
            foreach (HuntTraceEntry r in sliceRows)
            {
                if (r.Ms < 1859000 || r.Ms > 1864000) continue;
                var c = slicePilot.Step(ObserveTrace(r));
                if (r.Ms == 1862176) at1862176 = c;
            }
            bool reroutedFrom245 = at1862176 is { } c186 && c186.Tap != GameKey.Up
                && (c186.Hold ?? c186.Tap) is GameKey.Left or GameKey.Right;
            Verify(reroutedFrom245, $"025031 1862176ms (24,5) wall-edge Up blocked -> detour ({at1862176?.Hold}/{at1862176?.Tap}: {at1862176?.StatusNote})");
        }

        // 2. Closed-loop: North fails, East succeeds (on unblocked F3 (26,11)->(26,10) with occlusion on south tile)
        Verify(RecordedSweep.GetFloor(3).CanStep(new(26, 11), GameKey.Up), "F3 (26,11)->(26,10) is unblocked in map spec");
        {
            var p = NewPilot();
            p.Step(Observe(3, new(24, 9), 1000)); // Enter near wp 10->11 ((24,17) south)
            TilePos pos = new(26, 11), dropPos = new(26, 10);
            DetectedLoot drop = new(LootKind.Hobak, dropPos, 756, 375, 1, 350);
            bool collected = false, sawOriginWait = false, oppositeCutIn = false, dashCutIn = false, sawEdgeDefer = false;
            int maxAttempts = 0;
            bool budgetRegressed = false;
            long t = 1300;
            for (int tick = 0; tick < 45; tick++)
            {
                bool occluded = tick > 0 && pos == new TilePos(26, 11);
                var drops = (collected || occluded) ? Array.Empty<DetectedLoot>() : [drop with { DistanceTiles = pos.ManhattanTo(dropPos) }];
                var cmd = p.Step(Observe(3, pos, t) with { LootDrops = drops });
                if (cmd.TrackStepAttempt) p.RecordCompletedPickupStep(t + 230);
                var diag = p.LastLootDiagnostic;
                if (diag is not null)
                {
                    if (diag.LandingObservation == "origin_wait")
                    {
                        sawOriginWait = true;
                        if (cmd.Hold == GameKey.Down || cmd.Tap == GameKey.Digit2) oppositeCutIn = true;
                    }
                    if (diag.TargetDecision == "defer_edge_reroute") sawEdgeDefer = true;
                    if (diag.CumulativeAttempts < maxAttempts) budgetRegressed = true;
                    maxAttempts = Math.Max(maxAttempts, diag.CumulativeAttempts);
                }
                if (cmd.Tap == GameKey.Digit2 && pos == new TilePos(26, 11)) dashCutIn = true;
                if (pos == dropPos && (cmd.Tap == GameKey.Comma || collected)) collected = true;
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                {
                    TilePos next = mk switch
                    {
                        GameKey.Up => new(pos.X, pos.Y - 1),
                        GameKey.Down => new(pos.X, pos.Y + 1),
                        GameKey.Left => new(pos.X - 1, pos.Y),
                        GameKey.Right => new(pos.X + 1, pos.Y),
                        _ => pos
                    };
                    bool blockedSouthEdge = pos == new TilePos(26, 11) && mk == GameKey.Up;
                    if (!blockedSouthEdge && RecordedSweep.GetFloor(3).CanStep(pos, mk))
                    {
                        pos = next;
                        if (pos == dropPos && cmd.PickupWithStep) collected = true;
                    }
                }
                t += 260;
                if (collected && p.Phase == PilotPhase.HuntFloor && pos.Y >= 12) break;
            }
            bool resumed = collected && p.Phase == PilotPhase.HuntFloor;
            Verify(sawOriginWait && !oppositeCutIn && !dashCutIn && sawEdgeDefer && !budgetRegressed && collected && resumed,
                $"north fails & east succeeds (wait={sawOriginWait}, oppCut={oppositeCutIn}, dash={dashCutIn}, defer={sawEdgeDefer}, bugReset={budgetRegressed}, picked={collected}, resumed={resumed})");
        }

        // 3. Closed-loop: All 4 approaches unreachable -> bounded attempts, deferred, waypoint sweep resumes
        {
            var p = NewPilot();
            p.Step(Observe(3, new(24, 9), 1000));
            TilePos pos = new(26, 11), dropPos = new(26, 10);
            DetectedLoot drop = new(LootKind.Hobak, dropPos, 756, 375, 1, 350);
            bool deferred = false, reacquiredAfterDefer = false, sweepResumed = false;
            int totalPickupSteps = 0;
            long t = 1300;
            for (int tick = 0; tick < 45; tick++)
            {
                bool occluded = tick > 0 && pos == new TilePos(26, 11);
                var drops = occluded ? Array.Empty<DetectedLoot>() : [drop with { DistanceTiles = pos.ManhattanTo(dropPos) }];
                var cmd = p.Step(Observe(3, pos, t) with { LootDrops = drops });
                if (cmd.PickupWithStep)
                {
                    totalPickupSteps++;
                    p.RecordCompletedPickupStep(t + 230);
                }
                if (deferred && p.Phase == PilotPhase.LootPickup && cmd.StatusNote.Contains("26, Y = 10"))
                    reacquiredAfterDefer = true;
                if (p.LastLootDiagnostic?.DeferralReason is "attempt_budget_exhausted" or "all_edges_unreachable")
                    deferred = true;
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                {
                    TilePos next = mk switch
                    {
                        GameKey.Up => new(pos.X, pos.Y - 1),
                        GameKey.Down => new(pos.X, pos.Y + 1),
                        GameKey.Left => new(pos.X - 1, pos.Y),
                        GameKey.Right => new(pos.X + 1, pos.Y),
                        _ => pos
                    };
                    if (next != dropPos && RecordedSweep.GetFloor(3).CanStep(pos, mk))
                        pos = next;
                }
                if (deferred && p.Phase == PilotPhase.HuntFloor && pos.Y >= 14)
                {
                    sweepResumed = true;
                    break;
                }
                t += 260;
            }
            Verify(deferred && !reacquiredAfterDefer && sweepResumed && totalPickupSteps <= 3,
                $"all directions unreachable deferred cleanly (deferred={deferred}, reacq={reacquiredAfterDefer}, sweep={sweepResumed}, bursts={totalPickupSteps})");
        }

        // 4. Closed-loop: Delayed HUD update (Subcase A: picked on arrival; Subcase B: underfoot on arrival)
        {
            TilePos from = new(26, 11), to = new(26, 10);
            DetectedLoot item = new(LootKind.Hobak, to, 756, 375, 1, 350);

            var pGone = NewPilot();
            pGone.Step(Observe(3, new(24, 9), 700));
            var appA = pGone.Step(Observe(3, from, 1000) with { LootDrops = [item] });
            pGone.RecordCompletedPickupStep(1230);
            var waitA = pGone.Step(Observe(3, from, 1350)); // HUD delayed, drop occluded
            var settleA = pGone.Step(Observe(3, to, 1500)); // HUD catches up, drop gone; the step is 500 ms old
            var landA = pGone.Step(Observe(3, to, 1620));
            Verify(appA.Tap == GameKey.Up && !appA.PickupWithStep && waitA.Hold is null && waitA.Tap is null && !waitA.PickupWithStep
                && pGone.LastLootDiagnostic is not { TargetDecision: "release_deferred" }
                && settleA.Tap is null && settleA.Hold is null
                && landA.Tap == GameKey.Comma && pGone.Phase == PilotPhase.LootPickup,
                $"delayed HUD gone-on-landing (wait={waitA.StatusNote}, settle={settleA.Tap}, landPhase={pGone.Phase}, landTap={landA.Tap})");

            var pRem = NewPilot();
            pRem.Step(Observe(3, new(24, 9), 700));
            var appB = pRem.Step(Observe(3, from, 1000) with { LootDrops = [item] });
            pRem.RecordCompletedPickupStep(1230);
            var waitB = pRem.Step(Observe(3, from, 1350));
            var settleB = pRem.Step(Observe(3, to, 1500) with { LootDrops = [item with { DistanceTiles = 0 }] });
            var landB = pRem.Step(Observe(3, to, 1620) with { LootDrops = [item with { DistanceTiles = 0 }] });
            var reviewB = pRem.Step(Observe(3, to, 1820) with { LootDrops = [item with { DistanceTiles = 0 }] });
            var doneB = pRem.Step(Observe(3, to, 1900) with { LootDrops = [item with { DistanceTiles = 0 }] });
            var sweepB = pRem.Step(Observe(3, to, 2120));
            Verify(appB.Tap == GameKey.Up && !appB.PickupWithStep && waitB.Hold is null && waitB.Tap is null
                && settleB.Tap is null && settleB.Hold is null
                && landB.Tap == GameKey.Comma && landB.Hold is null
                && reviewB.Tap != GameKey.Comma && doneB.Tap != GameKey.Comma
                && sweepB.Tap != GameKey.Comma && pRem.Phase == PilotPhase.HuntFloor,
                $"delayed HUD still-underfoot (wait={waitB.Tap}, land={landB.Tap}, done={doneB.Tap}, sweep={sweepB.Hold}/{pRem.Phase})");
        }

        // 5. Normal one-shot pickup: one settle wait until the step is 600 ms old, then exactly one comma
        //    (2026-12-08 sub-PC: commas 300-499 ms after the step were dropped 12-16% of the time).
        {
            var pNorm = NewPilot();
            pNorm.Step(Observe(3, new(24, 9), 700));
            var appN = pNorm.Step(Observe(3, new(26, 11), 1000) with { LootDrops = [new(LootKind.Hobak, new(26, 10), 756, 375, 1, 350)] });
            pNorm.RecordCompletedPickupStep(1230);
            var settleN = pNorm.Step(Observe(3, new(26, 10), 1360));
            var early = pNorm.Step(Observe(3, new(26, 10), 1560));
            var landN = pNorm.Step(Observe(3, new(26, 10), 1620));
            var nextN = pNorm.Step(Observe(3, new(26, 10), 1750));
            Verify(appN.Tap == GameKey.Up && !appN.PickupWithStep && settleN.Tap is null && settleN.Hold is null
                && early.Tap is null && early.Hold is null
                && landN.Tap == GameKey.Comma && landN.Hold is null && nextN.Tap != GameKey.Comma,
                $"normal one-shot after 600 ms settle (tap={appN.Tap}/pws={appN.PickupWithStep}, settle={settleN.Tap}, early={early.Tap}, landTap={landN.Tap}, phase={pNorm.Phase})");
        }

        {
            var pilot = NewPilot();
            TilePos near = new(26, 11), target = new(26, 10);
            var item = new DetectedLoot(LootKind.Hobak, target, 756, 375, 1, 350);
            pilot.Step(Observe(3, new(24, 9), 700));
            long failedAt = 0;
            for (long t = 1000; t <= 12_000; t += 250)
            {
                TilePos far = new(26, t % 500 == 0 ? 14 : 15);
                pilot.Step(Observe(3, far, t) with { LootDrops = [item with { DistanceTiles = far.ManhattanTo(target) }] });
                if (pilot.LastLootDiagnostic?.DeferralReason == "chase_effort_exhausted")
                {
                    failedAt = t;
                    break;
                }
            }
            var nearby = pilot.Step(Observe(3, near, failedAt + 2000) with { LootDrops = [item] });
            Verify(failedAt > 0 && !nearby.PickupWithStep && nearby.Tap == GameKey.Up,
                $"distant chase deferred, one direct retry when patrol gets close (failedAt={failedAt}, action={nearby.StatusNote})");
        }

        // 6. Distinct adjacent drops of same kind + AoE wall drop ignored
        {
            var pAdj = NewPilot();
            pAdj.Step(Observe(3, new(24, 9), 1000));
            TilePos pos = new(26, 11), blockedDrop = new(26, 10), openDrop = new(27, 10), wallDrop = new(20, 10);
            bool pickedOpen = false;
            long t = 1300;
            for (int tick = 0; tick < 35; tick++)
            {
                var drops = new List<DetectedLoot> { new(LootKind.Hobak, wallDrop, 450, 375, pos.ManhattanTo(wallDrop), 350), new(LootKind.Hobak, blockedDrop, 756, 375, pos.ManhattanTo(blockedDrop), 350) };
                if (!pickedOpen) drops.Add(new(LootKind.Hobak, openDrop, 810, 375, pos.ManhattanTo(openDrop), 350));
                var cmd = pAdj.Step(Observe(3, pos, t) with { LootDrops = drops });
                if (cmd.PickupWithStep) pAdj.RecordCompletedPickupStep(t + 230);
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey mk)
                {
                    TilePos next = mk switch
                    {
                        GameKey.Up => new(pos.X, pos.Y - 1),
                        GameKey.Down => new(pos.X, pos.Y + 1),
                        GameKey.Left => new(pos.X - 1, pos.Y),
                        GameKey.Right => new(pos.X + 1, pos.Y),
                        _ => pos
                    };
                    if (next != blockedDrop && RecordedSweep.GetFloor(3).CanStep(pos, mk))
                    {
                        pos = next;
                        if (pos == openDrop && cmd.PickupWithStep) pickedOpen = true;
                    }
                }
                if (pos == openDrop && cmd.Tap == GameKey.Comma) pickedOpen = true;
                t += 260;
                if (pickedOpen && pAdj.Phase == PilotPhase.HuntFloor) break;
            }
            Verify(pickedOpen, $"distinct adjacent drops + wall drop isolation (pickedOpen={pickedOpen}, endPos={pos})");
        }

        return failures;
    }

    private static int CheckLandingSinglePickupRegressions()
    {
        int failures = 0;
        void Verify(bool cond, string msg)
        {
            Console.WriteLine($"  [landing-1shot] {msg} {(cond ? "PASS" : "FAIL")}");
            if (!cond) failures++;
        }

        // 1. Exact-landing 1-shot pickup + foot-position wait (fixed Y axis at y=6 <= 7) + stacked different-kind reveal
        {
            var p = NewPilot();
            p.Step(Observe(3, new(24, 9), 700));
            Point center = HyunggaVision.ComputeExactPlayerFoot(3, 26, 6);
            DetectedLoot jin = new(LootKind.Jinhobak, new(26, 6), center.X, center.Y, 1, 500);
            DetectedLoot stackedHobak = new(LootKind.Hobak, new(26, 6), center.X, center.Y, 0, 380);

            var stepCmd = p.Step(Observe(3, new(26, 7), 1000) with { LootDrops = [jin] });
            p.RecordPickupStepSendResult(1080, true);
            var waitFoot = p.Step(Observe(3, new(26, 6), 1240) with
            {
                ObservedFoot = new Point(center.X, center.Y + 40),
                LootDrops = Array.Empty<DetectedLoot>()
            });
            var settle = p.Step(Observe(3, new(26, 6), 1380) with
            {
                ObservedFoot = center,
                LootDrops = [jin with { DistanceTiles = 0 }]
            });
            var comma1 = p.Step(Observe(3, new(26, 6), 1620) with
            {
                ObservedFoot = center,
                LootDrops = [jin with { DistanceTiles = 0 }]
            });
            var comma2 = p.Step(Observe(3, new(26, 6), 1780) with
            {
                ObservedFoot = center,
                LootDrops = [stackedHobak]
            });
            var after2 = p.Step(Observe(3, new(26, 6), 1940) with
            {
                ObservedFoot = center,
                LootDrops = Array.Empty<DetectedLoot>()
            });

            bool ok = stepCmd.Tap == GameKey.Up && !stepCmd.PickupWithStep && stepCmd.TrackStepAttempt
                && waitFoot.Tap is null && waitFoot.StatusNote.Contains("발 위치 확인")
                && settle.Tap is null && settle.StatusNote.Contains("발 위치 확인")
                && comma1.Tap == GameKey.Comma && comma1.Hold is null
                && comma2.Tap == GameKey.Comma && comma2.Hold is null
                && after2.Tap != GameKey.Comma;
            Verify(ok, $"exact-landing 1-shot + stacked drop (step={stepCmd.Tap}/pws={stepCmd.PickupWithStep}/track={stepCmd.TrackStepAttempt}, wait={waitFoot.Tap}/{waitFoot.StatusNote}, c1={comma1.Tap}, c2={comma2.Tap}, after={after2.Tap})");
        }

        // 2. Wall-ahead guard must never strip Tap while leaving TrackStepAttempt=true on 1-tile loot approach
        {
            var p = NewPilot();
            p.Step(Observe(3, new(24, 16), 800));
            var priorCmd = p.Step(Observe(3, new(24, 17), 1000)); // Sweep/steers Down toward (24,18) next to (24,19) wall
            var dropAhead = new DetectedLoot(LootKind.Hobak, new(24, 18), 731, 483, 1, 360);
            var lootCmd = p.Step(Observe(3, new(24, 17), 1250) with { LootDrops = [dropAhead] });
            var followCmd = p.Step(Observe(3, new(24, 17), 1450) with { LootDrops = [dropAhead] });

            bool noOrphanTrack = (!lootCmd.TrackStepAttempt || (lootCmd.Hold ?? lootCmd.Tap) is not null)
                && (!followCmd.TrackStepAttempt || (followCmd.Hold ?? followCmd.Tap) is not null);
            bool validStepOrWait = lootCmd.Tap is null ? !lootCmd.TrackStepAttempt && lootCmd.StatusNote.Contains("좌표 확인")
                : lootCmd.Tap == GameKey.Down && !lootCmd.PickupWithStep && lootCmd.TrackStepAttempt;
            Verify((priorCmd.Hold ?? priorCmd.Tap) is not null && noOrphanTrack && validStepOrWait,
                $"wall-ahead guard preserves TrackStepAttempt invariant (prior={priorCmd.Hold ?? priorCmd.Tap}, loot={lootCmd.Tap}/track={lootCmd.TrackStepAttempt}, follow={followCmd.Tap}/track={followCmd.TrackStepAttempt})");
        }

        // 3. Non-fixed-axis settle wait (F8 (3,16)->(3,15)), fixed-axis 19px remaining wait (F8 (3,15)->(4,15)),
        //    and large process-clock offset origin_wait (2026-12-07 211828 regressions)
        {
            var p = NewPilot();
            p.Step(Observe(8, new(3, 17), 1_499_700));
            Point footCenter = HyunggaVision.ComputeExactPlayerFoot(8, 4, 15);
            DetectedLoot drop315 = new(LootKind.Hobak, new(3, 15), 240, 319, 1, 350);
            DetectedLoot drop415 = new(LootKind.Hobak, new(4, 15), footCenter.X, footCenter.Y, 1, 350);

            var step315 = p.Step(Observe(8, new(3, 16), 1_500_000) with { LootDrops = [drop315] });
            p.RecordPickupStepSendResult(1_500_095, true);
            var originWait = p.Step(Observe(8, new(3, 16), 1_500_200)); // still on source tile within 280ms
            bool originWaitOk = p.LastLootDiagnostic?.LandingObservation == "origin_wait"
                && p.LastLootDiagnostic.EdgeFailures == 0
                && originWait.Hold is null && originWait.Tap is null;
            var earlyNonFixed = p.Step(Observe(8, new(3, 15), 1_500_250)); // landed on HUD, <600ms since step cmd
            var late380 = p.Step(Observe(8, new(3, 15), 1_500_380)); // 2026-12-08: commas at 300-499 ms were dropped
            var settled315 = p.Step(Observe(8, new(3, 15), 1_500_620));

            // Fixed-axis (4,15) with remaining=19px (<27px old cutoff, >=14px new cutoff)
            var step415 = p.Step(Observe(8, new(3, 15), 1_500_800) with { LootDrops = [drop415] });
            p.RecordPickupStepSendResult(1_500_895, true);
            var wait19px = p.Step(Observe(8, new(4, 15), 1_501_150) with
            {
                ObservedFoot = new Point(footCenter.X - 19, footCenter.Y)
            });
            var settled415 = p.Step(Observe(8, new(4, 15), 1_501_420) with
            {
                ObservedFoot = footCenter
            });

            bool ok = step315.Tap == GameKey.Up && step315.TapDurationMs == 85
                && originWaitOk
                && earlyNonFixed.Tap is null && earlyNonFixed.StatusNote.Contains("발 위치 확인")
                && late380.Tap is null && late380.StatusNote.Contains("발 위치 확인")
                && settled315.Tap == GameKey.Comma && settled315.TapDurationMs == 45
                && step415.Tap == GameKey.Right && step415.TapDurationMs == 85
                && wait19px.Tap is null && wait19px.StatusNote.Contains("발 위치 확인")
                && settled415.Tap == GameKey.Comma && settled415.TapDurationMs == 45;
            Verify(ok, $"settle-600ms + 19px-foot + origin-wait (originWait={originWaitOk}, early={earlyNonFixed.Tap}, at380={late380.Tap}, s315={settled315.Tap}/{settled315.TapDurationMs}, w19={wait19px.Tap}, s415={settled415.Tap})");
        }

        // 4. Hold-brake before Comma when arriving after consecutive continuous Hold ticks (2026-12-07 200900 F8 (24,11))
        {
            var p = NewPilot();
            p.Step(Observe(8, new(24, 7), 1000));
            DetectedLoot drop2411 = new(LootKind.Jinhobak, new(24, 11), 731, 429, 3, 500);
            var hold1 = p.Step(Observe(8, new(24, 8), 1180) with { LootDrops = [drop2411] });
            var hold2 = p.Step(Observe(8, new(24, 9), 1360) with { LootDrops = [drop2411 with { DistanceTiles = 2 }] });
            var brakeCmd = p.Step(Observe(8, new(24, 11), 1540) with { LootDrops = [drop2411 with { DistanceTiles = 0 }] });
            var commaCmd = p.Step(Observe(8, new(24, 11), 1700) with { LootDrops = [drop2411 with { DistanceTiles = 0 }] });
            bool ok = hold1.Hold == GameKey.Down && hold2.Hold == GameKey.Down
                && brakeCmd.Hold is null && brakeCmd.Tap is null && brakeCmd.StatusNote.Contains("정지 확인")
                && commaCmd.Tap == GameKey.Comma && commaCmd.Hold is null;
            Verify(ok, $"hold-brake before comma (hold1={hold1.Hold}, hold2={hold2.Hold}, brake={brakeCmd.Hold}/{brakeCmd.Tap}/{brakeCmd.StatusNote}, comma={commaCmd.Tap})");
        }

        // 5. Active-approach occlusion grace (2026-12-07 200900 F7 (25,6))
        {
            var pF7 = NewPilot();
            pF7.Step(Observe(7, new(18, 4), 1000));
            DetectedLoot jinF7 = new(LootKind.Jinhobak, new(25, 6), 950, 480, 8, 450);
            var f7Start = pF7.Step(Observe(7, new(19, 4), 1200) with { LootDrops = [jinF7] });
            pF7.Step(Observe(7, new(21, 4), 1450)); // dist 8 -> 6
            pF7.Step(Observe(7, new(22, 4), 1850)); // dist 6 -> 5
            pF7.Step(Observe(7, new(22, 5), 2250)); // dist 5 -> 4, refreshes lootChaseWallStartMs
            var f7Keep = pF7.Step(Observe(7, new(22, 6), 2700)); // 1500ms occluded while actively closing (<2400ms)
            bool f7Held = f7Start.StatusNote.Contains("25, Y = 6") && pF7.Phase == PilotPhase.LootPickup && f7Keep.StatusNote.Contains("25, Y = 6");

            Verify(f7Held, $"F7 active-approach occlusion grace (f7Held={f7Held}/{f7Keep.StatusNote})");
        }

        return failures;
    }

    private static int CheckLootReviewRegressions()
    {
        string? repoRoot = TryFindRepoRoot();
        string? casesRoot = repoRoot is not null ? Path.Combine(repoRoot, "analysis", "replay-cases") : null;
        if (casesRoot is null || !Directory.Exists(casesRoot))
        {
            Console.WriteLine("  [loot-review] analysis/replay-cases not found; skipping external clip regression.");
            return 0;
        }

        int failures = 0;
        void Verify(bool cond, string msg)
        {
            Console.WriteLine($"  [loot-review] {msg} {(cond ? "PASS" : "FAIL")}");
            if (!cond) failures++;
        }

        using var vision = new HyunggaVision();

        // 1. F3 persistent Jinhobak (101116/186000-192000) -> exact tile (7,2) across PNG + clip frames + pilot approach
        {
            string dir = Path.Combine(casesRoot, "hunt_20261206_101116", "loot-review-186000-192000");
            using Mat img0030 = DecodeImage(Path.Combine(dir, "0030_188500ms_stuck.png"));
            List<DetectedLoot> drops0030 = vision.DetectLootDrops(img0030, 12, 2, 3);
            bool pngDetected = drops0030.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(7, 2) && d.DistanceTiles == 5);
            Verify(pngDetected, $"F3 0030 PNG detects Jinhobak@(7,2) (count={drops0030.Count}, got={string.Join(",", drops0030.Select(d => $"{d.Kind}@{d.Tile}"))})");

            Dictionary<int, long> frameMs = LoadClipTimestamps(Path.Combine(dir, "video-frame-times.csv"));
            Dictionary<long, HuntTraceEntry> traceByMs = LoadTraceRows(Path.Combine(dir, "trace-slice.jsonl")).ToDictionary(r => r.Ms);
            List<Mat> frames = LoadNormalizedClipFrames(Path.Combine(dir, "clip.avi"));
            try
            {
                int exact72Frames = 0, nearFrames = 0;
                for (int fi = 1; fi <= 13 && fi < frames.Count; fi++)
                {
                    if (!frameMs.TryGetValue(fi, out long ms) || !traceByMs.TryGetValue(ms, out HuntTraceEntry? row)
                        || row.X is not int px || row.Y is not int py)
                        continue;
                    List<DetectedLoot> clipDrops = vision.DetectLootDrops(frames[fi], px, py, 3);
                    if (fi <= 11 && clipDrops.Any(d => d.Kind == LootKind.Jinhobak && d.Tile == new TilePos(7, 2)))
                        exact72Frames++;
                    else if (fi >= 12 && clipDrops.Any(d => d.Kind == LootKind.Jinhobak && d.Tile.Y == 2 && d.Tile.X is 7 or 8))
                        nearFrames++;
                }
                Verify(exact72Frames == 11 && nearFrames == 2,
                    $"F3 clip frames 1..11@(7,2)={exact72Frames}/11, frames 12..13@(7..8,2)={nearFrames}/2");
            }
            finally
            {
                foreach (Mat f in frames) f.Dispose();
            }

            // End-to-end pilot path from (12,2) to Jinhobak@(7,2)
            HuntTraceEntry? row188500 = LoadTraceRows(Path.Combine(dir, "trace-slice.jsonl")).FirstOrDefault(r => r.Ms == 188500);
            var pF3 = NewPilot();
            pF3.Step(Observe(3, new(11, 2), 187500));
            HyunggaCommand firstCmd = row188500 is not null
                ? pF3.Step(ObserveTrace(row188500) with { LootDrops = drops0030 })
                : pF3.Step(Observe(3, new(12, 2), 188500) with { LootDrops = drops0030 });
            bool enteredLoot = pF3.Phase == PilotPhase.LootPickup && firstCmd.Hold == GameKey.Left
                && firstCmd.StatusNote.Contains("X = 7, Y = 2");

            TilePos simPos = new(12, 2);
            bool steppedOnTile = false, resumed = false;
            long simMs = 188500;
            FloorSpec f3Spec = HyunggaMaps.GetFloor(3);
            for (int tick = 0; tick < 20; tick++)
            {
                var simDrops = steppedOnTile
                    ? Array.Empty<DetectedLoot>()
                    : new[] { new DetectedLoot(LootKind.Jinhobak, new(7, 2), 457, 155, simPos.ManhattanTo(new(7, 2)), 530) };
                var cmd = tick == 0 ? firstCmd : pF3.Step(Observe(3, simPos, simMs) with { LootDrops = simDrops });
                if (cmd.PickupWithStep)
                    pF3.RecordCompletedPickupStep(simMs + 220);
                GameKey? mv = cmd.Hold ?? (cmd.Tap is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right ? cmd.Tap : null);
                if (mv is GameKey dirKey && f3Spec.CanStep(simPos, dirKey))
                {
                    simPos = dirKey switch
                    {
                        GameKey.Up => new(simPos.X, simPos.Y - 1),
                        GameKey.Down => new(simPos.X, simPos.Y + 1),
                        GameKey.Left => new(simPos.X - 1, simPos.Y),
                        _ => new(simPos.X + 1, simPos.Y)
                    };

                }
                if (simPos == new TilePos(7, 2) && cmd.Tap == GameKey.Comma) steppedOnTile = true;
                if (steppedOnTile && pF3.Phase == PilotPhase.HuntFloor)
                {
                    resumed = true;
                    break;
                }
                simMs += 260;
            }
            Verify(enteredLoot && steppedOnTile && resumed,
                $"F3 end-to-end 0030->(7,2) pickup flow (enter={enteredLoot}, burstStep={steppedOnTile}, resumed={resumed})");
        }

        // 2. F9 intermittent Hobak (085213/506000-521000) -> 0087 & 0089 detect Hobak@(13,11) and clear-combat pickup executes
        {
            string dir = Path.Combine(casesRoot, "hunt_20261206_085213", "loot-review-506000-521000");
            using Mat img0087 = DecodeImage(Path.Combine(dir, "0087_512959ms_stuck.png"));
            using Mat img0089 = DecodeImage(Path.Combine(dir, "0089_516742ms_stuck.png"));
            List<DetectedLoot> drops87 = vision.DetectLootDrops(img0087, 13, 10, 9);
            List<DetectedLoot> drops89 = vision.DetectLootDrops(img0089, 15, 9, 9);
            bool ok87 = drops87.Any(d => d.Kind == LootKind.Hobak && d.Tile == new TilePos(13, 11));
            bool ok89 = drops89.Any(d => d.Kind == LootKind.Hobak && d.Tile == new TilePos(13, 11));
            Verify(ok87 && ok89,
                $"F9 0087/0089 detect Hobak@(13,11) (87={string.Join(",", drops87.Select(d => $"{d.Kind}@{d.Tile}"))}, 89={string.Join(",", drops89.Select(d => $"{d.Kind}@{d.Tile}"))})");

            // Replay trace injecting recovered drops on 512959ms & 516742ms: preserve combat priority while fighting, then pick up cleanly once clear
            var pF9 = NewPilot();
            HyunggaCommand? cmd512959 = null, cmd516742 = null;
            foreach (HuntTraceEntry r in LoadTraceRows(Path.Combine(dir, "trace-slice.jsonl")))
            {
                HyunggaObservation obs = ObserveTrace(r);
                if (r.Ms == 512959) obs = obs with { LootDrops = drops87 };
                else if (r.Ms == 516742) obs = obs with { LootDrops = drops89 };
                var c = pF9.Step(obs);
                if (r.Ms == 512959) cmd512959 = c;
                if (r.Ms == 516742) cmd516742 = c;
            }
            bool combatPreserved = cmd512959 is { Hold: not null } or { Tap: not null } && cmd516742 is not null;
            var pF9Clear = NewPilot();
            pF9Clear.Step(Observe(9, new(13, 9), 512600));
            HyunggaCommand pickup9 = pF9Clear.Step(Observe(9, new(13, 10), 512959) with { LootDrops = drops87 });
            Verify(combatPreserved && pF9Clear.Phase == PilotPhase.LootPickup && pickup9.Tap == GameKey.Down && !pickup9.PickupWithStep,
                $"F9 combat preserved + clear-field 1-tile pickup@(13,11) (combatOk={combatPreserved}, tap={pickup9.Tap}, pws={pickup9.PickupWithStep})");
        }

        // 3. F2 adjacent distinct drops (105644/708000-716000) -> Jinhobak@(18,4) and Hobak@(18,3) never merged
        {
            string dir = Path.Combine(casesRoot, "hunt_20261206_105644", "loot-review-708000-716000");
            var pF2 = NewPilot();
            HyunggaCommand? at710862 = null, at711196 = null, at711761 = null, at712459 = null, at713580 = null;
            foreach (HuntTraceEntry r in LoadTraceRows(Path.Combine(dir, "trace-slice.jsonl")))
            {
                var c = pF2.Step(ObserveTrace(r));
                if (Environment.GetEnvironmentVariable("HYUNGGA_AUDIT_VERBOSE") == "1")
                    Console.WriteLine($"    F2 {r.Ms} ({r.X},{r.Y}) {c.Hold}/{c.Tap} {c.StatusNote}");
                if (c.PickupWithStep) pF2.RecordCompletedPickupStep(r.Ms + 220);
                if (r.Ms == 710862) at710862 = c;
                else if (r.Ms == 711196) at711196 = c;
                else if (r.Ms == 711761) at711761 = c;
                else if (r.Ms == 712459) at712459 = c;
                else if (r.Ms == 713580) at713580 = c;
            }
            // At 710513 the Jinhobak reads (19,4) one tile ahead of the Right step; since 2026-12-09 it is mapped back
            // to (18,4) and taken with a one-tile step and landing check, so the comma may land on the next frame.
            bool f2Ok = (at710862?.Tap == GameKey.Comma || at711196?.Tap == GameKey.Comma)
                && at711761?.StatusNote.Contains("X = 18, Y = 3") == true
                && at712459 is { Tap: GameKey.Up, PickupWithStep: false }
                && at713580?.Tap == GameKey.Comma;
            Verify(f2Ok,
                $"F2 105644 adjacent drops separate (710862={at710862?.Tap}, 711196={at711196?.Tap}, 711761={at711761?.StatusNote}, 712459={at712459?.Tap}/pws={at712459?.PickupWithStep}, 713580={at713580?.Tap})");
        }

        // 4. Negative check (112254/0-2500): cloud skill effects must NOT trigger Jinhobak false positives
        {
            string dir = Path.Combine(casesRoot, "hunt_20261206_112254", "loot-review-0-2500");
            using Mat imgStart = DecodeImage(Path.Combine(dir, "0001_129ms_start.png"));
            List<DetectedLoot> startDrops = vision.DetectLootDrops(imgStart, 25, 15, 2);
            List<Mat> frames = LoadNormalizedClipFrames(Path.Combine(dir, "clip.avi"));
            try
            {
                int cloudFp = 0;
                for (int fi = 0; fi < frames.Count; fi++)
                {
                    if (fi is 4 or 5)
                        cloudFp += vision.DetectLootDrops(frames[fi], 25, 17, 2).Count(d => d.Kind == LootKind.Jinhobak);
                }
                Verify(startDrops.Count == 0 && cloudFp == 0,
                    $"F2 112254 negative check (startDrops={startDrops.Count}, cloudJinhobakFP={cloudFp})");
            }
            finally
            {
                foreach (Mat f in frames) f.Dispose();
            }
        }

        return failures;
    }

    private static string? TryFindRepoRoot()
    {
        foreach (string seed in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            DirectoryInfo? cur = new(seed);
            while (cur is not null)
            {
                if (File.Exists(Path.Combine(cur.FullName, "HyunggaHunt.csproj")))
                    return cur.FullName;
                cur = cur.Parent;
            }
        }
        return null;
    }

    private static Mat DecodeImage(string path)
    {
        Mat m = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
        if (m.Empty())
            throw new InvalidDataException($"이미지를 디코딩할 수 없습니다: {path}");
        return m;
    }

    private static Dictionary<int, long> LoadClipTimestamps(string csvPath)
    {
        var map = new Dictionary<int, long>();
        foreach (string line in File.ReadLines(csvPath).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] parts = line.Split(',');
            if (parts.Length >= 3 && int.TryParse(parts[0], out int fi) && long.TryParse(parts[2], out long ms))
                map[fi] = ms;
        }
        return map;
    }

    private static List<HuntTraceEntry> LoadTraceRows(string tracePath)
    {
        var rows = new List<HuntTraceEntry>();
        foreach (string line in File.ReadLines(tracePath))
        {
            if (!string.IsNullOrWhiteSpace(line))
                rows.Add(JsonSerializer.Deserialize<HuntTraceEntry>(line)!);
        }
        return rows;
    }

    private static List<Mat> LoadNormalizedClipFrames(string aviPath)
    {
        string tempAvi = Path.Combine(Path.GetTempPath(), $"hyungga-clip-{Guid.NewGuid():N}.avi");
        File.Copy(aviPath, tempAvi, overwrite: true);
        var result = new List<Mat>();
        try
        {
            using var cap = new VideoCapture(tempAvi);
            if (!cap.IsOpened())
                throw new InvalidDataException($"AVI를 열 수 없습니다: {aviPath}");
            using var raw = new Mat();
            using var buf = new Mat();
            while (cap.Read(raw) && !raw.Empty())
            {
                Mat norm = WindowLocator.Normalize1080p(raw, buf);
                result.Add(norm.Clone());
            }
            return result;
        }
        finally
        {
            try { if (File.Exists(tempAvi)) File.Delete(tempAvi); } catch { }
        }
    }

    private static int CheckPostCapExceptionSnapshots()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "hyungga-exc-snap-" + Guid.NewGuid().ToString("N")[..8]);
        int failures = 0;
        try
        {
            using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
            var pilot = NewPilot();
            using (var recorder = new HuntTelemetryRecorder(tempDir))
            {
                long ms = 100;
                var obsBase = Observe(3, new(24, 9), ms);
                // First tick + 159 loot_try ticks reach the normal 160 snapshot cap (pace so bounded worker queue encodes every PNG).
                for (int i = 0; i < 160; i++)
                {
                    var o = i < 159 ? (obsBase with { ElapsedMs = ms }) : Observe(3, new(25, 7), ms);
                    if (i == 0 || i == 159) pilot.Step(o);
                    var c = new HyunggaCommand(null, i == 0 ? null : GameKey.Comma, null, false, null, "norm");
                    recorder.RecordTick(frame, ms, o, c, pilot, isFirstTick: i == 0);
                    ms += 1300;
                    Thread.Sleep(28);
                }
                Thread.Sleep(250);
                // Normal tick after 160 cap must NOT create a snapshot; prolonged loot repeat tick MUST create a repeat_* exception snapshot.
                var extraNormal = new HyunggaCommand(null, GameKey.Comma, null, false, null, "norm");
                recorder.RecordTick(frame, ms, Observe(3, new(25, 7), ms), extraNormal, pilot, isFirstTick: false);
                ms += 1300;
                Thread.Sleep(60);
                int beforeExceptionCount = Directory.GetFiles(Path.Combine(tempDir, "snapshots"), "*.png").Length;

                var d = new DetectedLoot(LootKind.Hobak, new(26, 10), 756, 375, 1, 350);
                for (int k = 0; k < 5; k++)
                {
                    var lo = Observe(3, new(26, 11), ms) with { LootDrops = [d] };
                    var lc = pilot.Step(lo);
                    if (lc.PickupWithStep) pilot.RecordCompletedPickupStep(ms + 100);
                    recorder.RecordTick(frame, ms, lo, lc, pilot, isFirstTick: false);
                    ms += 400;
                    Thread.Sleep(35);
                }
                Thread.Sleep(250);
                if (beforeExceptionCount != 160)
                {
                    Console.WriteLine($"  [Telemetry] expected 160 before exception, got {beforeExceptionCount}");
                    failures++;
                }
            }
            string[] snaps = Directory.GetFiles(Path.Combine(tempDir, "snapshots"), "*.png");
            bool hasRepeat = snaps.Any(s => Path.GetFileName(s).Contains("repeat_"));
            bool pass = snaps.Length > 160 && snaps.Length <= 172 && hasRepeat;
            Console.WriteLine($"  [Telemetry] post-cap exception snapshot count={snaps.Length} hasRepeat={hasRepeat} pass={pass}");
            if (!pass) failures++;
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
        return failures;
    }

    private static HyunggaObservation Observe(int floor, TilePos pos, long ms) =>
        new(ms, true, pos.X, pos.Y, 1, .85, new(MapKind.DungeonFloor, floor, 1), false, null, "", [], 0, false);
}
