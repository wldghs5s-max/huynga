using OpenCvSharp;

// Positions refer to the floor beneath the sprite, not its face.
// The minimap can be closed throughout an entire live run.
sealed class VisibleMonsterDetector : IDisposable
{
    private enum MonsterKind { Ghost, Eye, Flame }
    private sealed record Sprite(Mat Gray, Scalar Color, int FootOffset, double MinScore, double MaxColorDiff, MonsterKind Kind);
    private readonly List<Sprite> sprites = [];
    private readonly Mat small = new();
    private readonly Mat gray = new();
    private readonly Mat scores = new();
    private readonly Mat? deadSkullGray;
    private readonly Mat deadScores = new();
    private readonly GhostTracker ghosts = new();
    private readonly GhostTracker eyes = new();
    private readonly GhostTracker flames = new();
    private readonly GhostTracker standaloneSpeakers = new();
    private readonly HashSet<TilePos> ignoredTiles = [];
    private readonly HashSet<TilePos> previousSpeakerTiles = [];
    public IReadOnlyCollection<TilePos> PreviousSpeakerTiles => previousSpeakerTiles;
    private int speakingGhostFloor;
    private static readonly Rect View = new(36, 46, 1368, 788);
    public IReadOnlyCollection<TilePos> SpeakingGhostTiles => ignoredTiles;

    public void ResetTracking()
    {
        ghosts.Clear();
        eyes.Clear();
        flames.Clear();
        standaloneSpeakers.Clear();
        ignoredTiles.Clear();
        previousSpeakerTiles.Clear();
        speakingGhostFloor = 0;
    }

    public VisibleMonsterDetector()
    {
        foreach (var (name, offset, minScore, maxColorDiff) in new[]
        {
            ("ghost-front", 75, 0.82, 72.0),
            ("ghost-side", 74, 0.82, 72.0),
            ("ghost-back", 65, 0.82, 72.0),
            ("eye-front", 54, 0.82, 72.0),
            ("eye-side", 43, 0.82, 72.0),
            // The brown back pose has less detail than the eye or face; keep strict thresholds to avoid wood lintels.
            ("eye-back", 45, 0.95, 38.0),
            ("flame-front", 29, 0.82, 72.0),
            ("flame-back", 39, 0.82, 72.0),
            ("flame-side", 42, 0.82, 72.0)
        })
        {
            string file = Path.Combine(BundledFiles.TemplateDirectory, "monsters", name + ".png");
            using var raw = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Color);
            using var half = new Mat();
            Cv2.Resize(raw, half, new Size(), 0.5, 0.5, InterpolationFlags.Area);
            var tmpl = new Mat();
            Cv2.CvtColor(half, tmpl, ColorConversionCodes.BGR2GRAY);
            Scalar meanColor = Cv2.Mean(half);
            MonsterKind kind = name.Split('-')[0] switch
            {
                "ghost" => MonsterKind.Ghost, "eye" => MonsterKind.Eye, "flame" => MonsterKind.Flame,
                _ => throw new InvalidDataException(name)
            };
            sprites.Add(new(tmpl, meanColor, offset, minScore, maxColorDiff, kind));

            if (name.EndsWith("-side", StringComparison.Ordinal))
            {
                var flipped = new Mat();
                Cv2.Flip(tmpl, flipped, FlipMode.Y);
                sprites.Add(new(flipped, meanColor, offset, minScore, maxColorDiff, kind));
            }
        }

        string deadFile = Path.Combine(BundledFiles.TemplateDirectory, "monsters", "dead-skull.png");
        if (File.Exists(deadFile))
        {
            using var deadRaw = Cv2.ImDecode(File.ReadAllBytes(deadFile), ImreadModes.Color);
            deadSkullGray = new Mat();
            Cv2.CvtColor(deadRaw, deadSkullGray, ColorConversionCodes.BGR2GRAY);
        }
    }

    public List<TilePos> Detect(Mat frame, Point foot, TilePos here, FloorSpec spec, long? elapsedMs = null)
    {
        if (elapsedMs is null || speakingGhostFloor != spec.Floor)
            ResetTracking();
        speakingGhostFloor = spec.Floor;

        using var view = new Mat(frame, View);
        Cv2.Resize(view, small, new Size(), 0.5, 0.5, InterpolationFlags.Area);
        Cv2.Rectangle(small, new Rect(614, 0, 70, 58), Scalar.Black, -1);
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
        var tiles = new HashSet<TilePos>();
        var ghostTiles = new HashSet<TilePos>();
        var eyeTiles = new HashSet<TilePos>();
        var flameTiles = new HashSet<TilePos>();
        var ghostBalloons = new HashSet<TilePos>();
        var eyeBalloons = new HashSet<TilePos>();
        var flameBalloons = new HashSet<TilePos>();
        foreach (Sprite sprite in sprites)
        {
            Cv2.MatchTemplate(gray, sprite.Gray, scores, TemplateMatchModes.CCoeffNormed);
            for (int hit = 0; hit < 40; hit++)
            {
                Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point point);
                if (score < sprite.MinScore) break;
                using var patch = new Mat(small, new Rect(point, sprite.Gray.Size()));
                Scalar color = Cv2.Mean(patch);
                int x = View.X + point.X * 2 + sprite.Gray.Width;
                int y = View.Y + point.Y * 2 + sprite.Gray.Height + sprite.FootOffset;
                var tile = new TilePos(here.X + (int)Math.Round((x - foot.X) / 54.0),
                    here.Y + (int)Math.Round((y - foot.Y) / 54.0));
                if (Math.Abs(color.Val0 - sprite.Color.Val0) <= sprite.MaxColorDiff
                    && Math.Abs(color.Val1 - sprite.Color.Val1) <= sprite.MaxColorDiff
                    && Math.Abs(color.Val2 - sprite.Color.Val2) <= sprite.MaxColorDiff
                    && tile.X >= 0 && tile.Y >= 0 && tile.X <= spec.MaxX && tile.Y <= spec.MaxY)
                {
                    if (sprite.Kind == MonsterKind.Flame)
                    {
                        flameTiles.Add(tile);
                        if (HasSpeechBalloon(frame, x, y))
                            flameBalloons.Add(tile);
                    }
                    else
                    {
                        bool eye = sprite.Kind == MonsterKind.Eye;
                        (eye ? eyeTiles : ghostTiles).Add(tile);
                        if (HasSpeechBalloon(frame, x, y))
                            (eye ? eyeBalloons : ghostBalloons).Add(tile);
                    }
                }
                Cv2.Rectangle(scores, new Point(point.X - 8, point.Y - 8),
                    new Point(point.X + 8, point.Y + 8), Scalar.All(-1), -1);
            }
        }

        // Catch speaking monsters whose sprite missed template matching due to hit-flash, occlusion, or edge clipping.
        var standaloneBalloonTiles = DetectStandaloneSpeechBalloons(frame, foot, here, spec);
        var observedSprites = new HashSet<TilePos>(ghostTiles);
        observedSprites.UnionWith(eyeTiles);
        observedSprites.UnionWith(flameTiles);
        var observations = new HashSet<TilePos>(observedSprites);
        observations.UnionWith(standaloneBalloonTiles);
        standaloneSpeakers.Update(observations, standaloneBalloonTiles, spec, elapsedMs ?? 0);
        // A balloon without a body may acquire a species on a later frame.
        // Once identified, only that species tracker owns its speech history.
        foreach (var track in standaloneSpeakers.Tracks)
        {
            if (!track.Spoken || !observedSprites.Contains(track.Tile)) continue;
            TilePos tile = track.Tile;
            if (ghostTiles.Contains(tile)) ghostBalloons.Add(tile);
            else if (eyeTiles.Contains(tile)) eyeBalloons.Add(tile);
            else flameBalloons.Add(tile);
        }
        standaloneSpeakers.RetainUnidentifiedSpeakers(observedSprites);

        ignoredTiles.Clear();
        previousSpeakerTiles.Clear();
        void AddTrackedSpecies(GhostTracker tracker, HashSet<TilePos> observations, HashSet<TilePos> speaking)
        {
            tracker.Update(observations, speaking, spec, elapsedMs ?? 0);
            previousSpeakerTiles.UnionWith(tracker.PreviousSpeakerTiles);
            foreach (var track in tracker.Tracks)
            {
                if (!track.Spoken) continue;
                ignoredTiles.Add(track.Tile);
                observations.Remove(track.Tile);
            }
            tiles.UnionWith(observations);
        }
        AddTrackedSpecies(ghosts, ghostTiles, ghostBalloons);
        AddTrackedSpecies(eyes, eyeTiles, eyeBalloons);
        AddTrackedSpecies(flames, flameTiles, flameBalloons);

        previousSpeakerTiles.UnionWith(standaloneSpeakers.PreviousSpeakerTiles);
        foreach (var track in standaloneSpeakers.Tracks)
            ignoredTiles.Add(track.Tile);

        // Old tracks can share a tile with a newly visible, silent monster of another species.
        ignoredTiles.ExceptWith(tiles);
        tiles.ExceptWith(standaloneBalloonTiles);
        ignoredTiles.UnionWith(standaloneBalloonTiles);
        previousSpeakerTiles.ExceptWith(tiles);
        return tiles.ToList();
    }

    private static bool HasSpeechBalloon(Mat frame, int x, int footY)
    {
        // Speech balloons are 1-line (32..36px) or 2-line (57..62px) bright rectangles centered above
        // the speaker's head with a centered V-tail protruding downward below the bottom border.
        int minBottom = Math.Max(View.Top + 34, footY - 142);
        int maxBottom = Math.Min(View.Bottom - 8, footY - 72);
        if (minBottom > maxBottom || x < View.Left || x >= View.Right)
            return false;

        int searchLeft = Math.Max(View.Left, x - 140);
        int searchRight = Math.Min(View.Right - 1, x + 140);
        for (int bottom = minBottom; bottom <= maxBottom; bottom++)
        {
            if (!TryGetBorderSpanNear(frame, bottom, x, searchLeft, searchRight, out int bLeft, out int bRight))
                continue;
            int width = bRight - bLeft + 1;
            if (width < 44)
                continue;
            int cx = (bLeft + bRight) / 2;
            if (!HasBalloonTail(frame, bottom, cx, x))
                continue;

            foreach (int h in new[] { 33, 34, 35, 32, 58, 59, 60, 57, 61 })
            {
                int top = bottom - h;
                if (top < View.Top)
                    continue;
                if (!HasMatchingTopAndDarkInterior(frame, top, bottom, bLeft, bRight)
                    || FindBorderTailX(frame, top, bLeft, bRight, false, -1).HasValue)
                    continue;
                return true;
            }
        }
        return false;
    }

    private static bool TryGetBorderSpanNear(Mat frame, int y, int anchorX, int minX, int maxX, out int left, out int right)
    {
        left = right = -1;
        int startX = -1;
        for (int probe = -22; probe <= 22; probe += 2)
        {
            int px = anchorX + probe;
            if (px >= minX && px <= maxX && IsBorderPixel(frame.At<Vec3b>(y, px)))
            {
                startX = px;
                break;
            }
        }
        if (startX < 0)
            return false;

        left = startX;
        int gaps = 0;
        for (int px = startX - 1; px >= minX; px--)
        {
            if (IsBorderPixel(frame.At<Vec3b>(y, px)))
            {
                left = px;
                gaps = 0;
            }
            else if (++gaps > 3)
                break;
        }
        right = startX;
        gaps = 0;
        for (int px = startX + 1; px <= maxX; px++)
        {
            if (IsBorderPixel(frame.At<Vec3b>(y, px)))
            {
                right = px;
                gaps = 0;
            }
            else if (++gaps > 3)
                break;
        }
        return right - left + 1 >= 44;
    }

    private static bool HasMatchingTopAndDarkInterior(Mat frame, int top, int bottom, int bLeft, int bRight)
    {
        int x0 = Math.Max(View.Left, bLeft + 2);
        int x1 = Math.Min(View.Right - 1, bRight - 2);
        if (x1 - x0 < 36)
            return false;

        int topHits = 0, topTotal = 0;
        for (int px = x0; px <= x1; px += 2)
        {
            if (IsBorderPixel(frame.At<Vec3b>(top, px)))
                topHits++;
            topTotal++;
        }
        // Tolerate left-edge clipping when overlapping the top-left buff box (x < 296, y < 166).
        bool buffClip = top < 166 && bLeft < 296;
        int requiredHits = buffClip ? Math.Min(topTotal / 2, 18) : (topTotal * 65) / 100;
        if (topTotal == 0 || topHits < Math.Max(14, requiredHits))
            return false;

        int midY = (top + bottom) / 2;
        int dark = 0, interiorSamples = 0;
        for (int px = Math.Max(View.Left, bLeft + 6); px <= Math.Min(View.Right - 1, bRight - 6); px += 3)
        {
            Vec3b p = frame.At<Vec3b>(midY, px);
            if ((p.Item0 + p.Item1 + p.Item2) / 3 < 148)
                dark++;
            interiorSamples++;
        }
        return interiorSamples > 0 && dark * 100 >= interiorSamples * 38;
    }

    private static bool HasThinBorderContrast(Mat frame, int top, int bottom, int tl, int tr, int bLeft, int bRight, out bool isCrispTailless)
    {
        isCrispTailless = false;
        int ix0 = Math.Max(View.Left, Math.Max(tl, bLeft) + 8);
        int ix1 = Math.Min(View.Right - 1, Math.Min(tr, bRight) - 8);
        if (ix1 - ix0 < 24)
            return false;

        int inTopDark = 0, inBotDark = 0, outTopBright = 0, total = 0;
        int inTopY = Math.Min(View.Bottom - 1, top + 3);
        int inBotY = Math.Max(View.Top, bottom - 3);
        int outTopY = Math.Max(View.Top, top - 2);
        for (int px = ix0; px <= ix1; px += 3)
        {
            Vec3b pt = frame.At<Vec3b>(inTopY, px);
            if ((pt.Item0 + pt.Item1 + pt.Item2) / 3 < 128)
                inTopDark++;
            Vec3b pb = frame.At<Vec3b>(inBotY, px);
            if ((pb.Item0 + pb.Item1 + pb.Item2) / 3 < 128)
                inBotDark++;
            if (IsBorderPixel(frame.At<Vec3b>(outTopY, px)))
                outTopBright++;
            total++;
        }
        if (total == 0
            || inTopDark * 100 < total * 55
            || inBotDark * 100 < total * 35
            || outTopBright * 100 > total * 40)
            return false;

        isCrispTailless = bRight - bLeft + 1 >= 120
            && inTopDark * 100 >= total * 85
            && inBotDark * 100 >= total * 80
            && outTopBright * 100 <= total * 15;
        return true;
    }

    private static bool HasCleanBottomOutsideSides(Mat frame, int bottom, int bLeft, int bRight, int centerX,
        int maxBrightPercent = 28, bool ignoreTailZone = true)
    {
        int y = Math.Min(View.Bottom - 1, bottom + 5);
        int bright = 0, total = 0;
        for (int px = Math.Max(View.Left, bLeft + 4); px <= Math.Min(View.Right - 1, bRight - 4); px += 3)
        {
            if (ignoreTailZone && Math.Abs(px - centerX) <= 14)
                continue;
            if (IsBorderPixel(frame.At<Vec3b>(y, px)))
                bright++;
            total++;
        }
        return total == 0 || bright * 100 <= total * maxBrightPercent;
    }

    private static bool HasBalloonTail(Mat frame, int border, int centerX, int spriteX, int direction = 1)
    {
        int xLo = Math.Max(View.Left, Math.Min(centerX, spriteX) - 18);
        int xHi = Math.Min(View.Right - 1, Math.Max(centerX, spriteX) + 18);
        int tailRows = 0;
        for (int offset = 4; offset <= 8; offset++)
        {
            int y = border + direction * offset;
            if (y < View.Top || y >= View.Bottom) continue;
            bool rowHit = false;
            for (int px = xLo; px <= xHi; px++)
            {
                if (IsBorderPixel(frame.At<Vec3b>(y, px)))
                {
                    rowHit = true;
                    break;
                }
            }
            if (rowHit)
                tailRows++;
        }
        return tailRows >= 2;
    }

    private static int? FindBorderTailX(Mat frame, int border, int bLeft, int bRight, bool buffClip, int direction)
    {
        int xStart = Math.Max(View.Left, bLeft + (buffClip ? 12 : 24));
        int xEnd = Math.Min(View.Right - 1, bRight - 24);
        int bMid = (bLeft + bRight) / 2;
        int? bestX = null;
        int bestDist = int.MaxValue;
        int gapStart = -1;
        for (int px = xStart; px <= xEnd; px++)
        {
            if (!IsBorderPixel(frame.At<Vec3b>(border, px)))
            {
                if (gapStart < 0)
                    gapStart = px;
                continue;
            }
            if (gapStart >= 0)
            {
                int gapLen = px - gapStart;
                if (gapLen is >= 4 and <= 14)
                {
                    int gapMidX = (gapStart + px - 1) / 2;
                    int dist = Math.Abs(gapMidX - bMid);
                    if (dist < bestDist && HasBalloonTail(frame, border, gapMidX, gapMidX, direction))
                    {
                        bestDist = dist;
                        bestX = gapMidX;
                    }
                }
                gapStart = -1;
            }
        }
        return bestX;
    }

    private static HashSet<TilePos> DetectStandaloneSpeechBalloons(Mat frame, Point foot, TilePos here, FloorSpec spec)
    {
        var result = new HashSet<TilePos>();
        if (frame.Width != 1920 || frame.Height != 1080 || frame.Type() != MatType.CV_8UC3)
            return result;

        int stride = (int)frame.Step();
        byte[] rowBuf = new byte[View.Width * 3];
        var runs = new List<(int Y, int Left, int Right)>();
        for (int ry = 4; ry < View.Height - 16; ry++)
        {
            nint ptr = frame.Data + ((View.Top + ry) * stride) + (View.Left * 3);
            System.Runtime.InteropServices.Marshal.Copy(ptr, rowBuf, 0, rowBuf.Length);
            int runStart = -1;
            int lastHit = -1;
            for (int rx = 0; rx < View.Width; rx++)
            {
                int off = rx * 3;
                byte b = rowBuf[off], g = rowBuf[off + 1], r = rowBuf[off + 2];
                bool ok = b >= 200 && g >= 200 && r >= 200 && Math.Abs(r - b) <= 46;
                if (ok)
                {
                    if (runStart < 0) runStart = rx;
                    lastHit = rx;
                }
                else if (runStart >= 0 && rx - lastHit > 12)
                {
                    if (lastHit - runStart + 1 >= 44)
                        runs.Add((View.Top + ry, View.Left + runStart, View.Left + lastHit));
                    runStart = -1;
                }
            }
            if (runStart >= 0 && lastHit - runStart + 1 >= 44)
                runs.Add((View.Top + ry, View.Left + runStart, View.Left + lastHit));
        }

        var kept = new List<(int Top, int Left)>();
        foreach (var bRun in runs)
        {
            if (bRun.Right - bRun.Left + 1 < 90)
                continue;
            bool matchedTop = false;
            foreach (var tRun in runs)
            {
                int h = bRun.Y - tRun.Y;
                if (h is not ((>= 31 and <= 36) or (>= 56 and <= 62)))
                    continue;
                int ov = Math.Min(tRun.Right, bRun.Right) - Math.Max(tRun.Left, bRun.Left);
                if (ov < 44 || Math.Abs(tRun.Right - bRun.Right) > 36)
                    continue;
                if (!HasMatchingTopAndDarkInterior(frame, tRun.Y, bRun.Y, bRun.Left, bRun.Right))
                    continue;
                if (!HasThinBorderContrast(frame, tRun.Y, bRun.Y, tRun.Left, tRun.Right, bRun.Left, bRun.Right, out bool isCrispTailless))
                    continue;
                bool buffClip = tRun.Y < 166 && bRun.Left < 296;
                int? topTailX = FindBorderTailX(frame, tRun.Y, tRun.Left, tRun.Right, buffClip, -1);
                int? tailGapX = topTailX ?? FindBorderTailX(frame, bRun.Y, bRun.Left, bRun.Right, buffClip, 1);
                int cx = tailGapX ?? (bRun.Left + bRun.Right) / 2;
                bool hasTail = tailGapX is not null || HasBalloonTail(frame, bRun.Y, cx, cx);
                if (!hasTail && (!isCrispTailless || !HasCleanBottomOutsideSides(frame, bRun.Y, bRun.Left, bRun.Right, cx, maxBrightPercent: 10, ignoreTailZone: false)))
                    continue;
                if (hasTail && !HasCleanBottomOutsideSides(frame, bRun.Y, bRun.Left, bRun.Right, cx))
                    continue;
                if (kept.Any(k => Math.Abs(k.Top - tRun.Y) <= 14 && Math.Abs(k.Left - bRun.Left) <= 40))
                {
                    matchedTop = true;
                    break;
                }
                kept.Add((tRun.Y, bRun.Left));
                // At the top of the viewport the caption flips below its owner.
                int estFootY = topTailX.HasValue ? tRun.Y - 16 : bRun.Y + 106;
                var tile = new TilePos(
                    here.X + (int)Math.Round((cx - foot.X) / 54.0),
                    here.Y + (int)Math.Round((estFootY - foot.Y) / 54.0));
                if (tile != here && tile.X >= 0 && tile.Y >= 0 && tile.X <= spec.MaxX && tile.Y <= spec.MaxY)
                    result.Add(tile);
                matchedTop = true;
                break;
            }
            if (matchedTop)
                continue;
        }
        return result;
    }

    private static bool IsBorderPixel(Vec3b bgr) =>
        bgr.Item0 >= 205 && bgr.Item1 >= 205 && bgr.Item2 >= 205
        && Math.Abs(bgr.Item2 - bgr.Item0) <= 46;

    /// <summary>
    /// Detects combat kill "💀 DEAD" badges on full-resolution 1080p frames near the player
    /// (top bright-gray skull dome + bottom bright-red DEAD text, rejecting static gray floor skulls).
    /// </summary>
    public List<TilePos> DetectDeathSkulls(Mat frame, Point foot, TilePos here, FloorSpec spec)
    {
        var tiles = new List<TilePos>();
        if (deadSkullGray is null || deadSkullGray.Empty()
            || frame.Width != 1920 || frame.Height != 1080 || frame.Type() != MatType.CV_8UC3)
            return tiles;

        int rx0 = Math.Max(View.X, foot.X - 270);
        int ry0 = Math.Max(View.Y, foot.Y - 340);
        int rx1 = Math.Min(View.Right, foot.X + 270);
        int ry1 = Math.Min(View.Bottom, foot.Y + 200);
        if (rx1 - rx0 < deadSkullGray.Width || ry1 - ry0 < deadSkullGray.Height)
            return tiles;

        var roiRect = new Rect(rx0, ry0, rx1 - rx0, ry1 - ry0);
        using var roiBgr = new Mat(frame, roiRect).Clone();
        // Mask top-right minimap if ROI overlaps it
        var minimapGlobal = new Rect(View.X + 1228, View.Y, 140, 116);
        int mx0 = Math.Max(0, minimapGlobal.X - roiRect.X);
        int my0 = Math.Max(0, minimapGlobal.Y - roiRect.Y);
        int mx1 = Math.Min(roiRect.Width, minimapGlobal.Right - roiRect.X);
        int my1 = Math.Min(roiRect.Height, minimapGlobal.Bottom - roiRect.Y);
        if (mx1 > mx0 && my1 > my0)
            Cv2.Rectangle(roiBgr, new Rect(mx0, my0, mx1 - mx0, my1 - my0), Scalar.Black, -1);

        using var roiGray = new Mat();
        Cv2.CvtColor(roiBgr, roiGray, ColorConversionCodes.BGR2GRAY);
        Cv2.MatchTemplate(roiGray, deadSkullGray, deadScores, TemplateMatchModes.CCoeffNormed);

        var seen = new HashSet<TilePos>();
        for (int hit = 0; hit < 16; hit++)
        {
            Cv2.MinMaxLoc(deadScores, out _, out double score, out _, out Point pt);
            if (score < 0.65)
                break;

            int sx0 = Math.Max(0, pt.X - 10);
            int sy0 = Math.Max(0, pt.Y - 10);
            int sx1 = Math.Min(deadScores.Width, pt.X + 11);
            int sy1 = Math.Min(deadScores.Height, pt.Y + 11);
            Cv2.Rectangle(deadScores, new Rect(sx0, sy0, sx1 - sx0, sy1 - sy0), Scalar.All(-1), -1);

            int skullPx = 0;
            int topEnd = Math.Min(roiBgr.Rows, pt.Y + 16);
            int colEnd = Math.Min(roiBgr.Cols, pt.X + 24);
            for (int y = pt.Y + 2; y < topEnd; y++)
            {
                for (int x = pt.X + 4; x < colEnd; x++)
                {
                    Vec3b bgr = roiBgr.At<Vec3b>(y, x);
                    if (bgr.Item0 >= 110 && bgr.Item1 >= 110 && bgr.Item2 >= 110
                        && Math.Abs(bgr.Item2 - bgr.Item0) <= 38)
                        skullPx++;
                }
            }
            if (skullPx < 80)
                continue;

            int deadRed = 0;
            int botEnd = Math.Min(roiBgr.Rows, pt.Y + 34);
            int redColEnd = Math.Min(roiBgr.Cols, pt.X + 28);
            for (int y = pt.Y + 17; y < botEnd; y++)
            {
                for (int x = pt.X; x < redColEnd; x++)
                {
                    Vec3b bgr = roiBgr.At<Vec3b>(y, x);
                    if (bgr.Item2 >= 145 && (bgr.Item2 - bgr.Item1) >= 55 && (bgr.Item2 - bgr.Item0) >= 45)
                        deadRed++;
                }
            }
            if (deadRed < 22)
                continue;

            int gx = roiRect.X + pt.X + (deadSkullGray.Width / 2);
            int gy = roiRect.Y + pt.Y + (deadSkullGray.Height / 2) + 80;
            var tile = new TilePos(
                here.X + (int)Math.Round((gx - foot.X) / 54.0),
                here.Y + (int)Math.Round((gy - foot.Y) / 54.0));
            if (tile.X >= 0 && tile.Y >= 0 && tile.X <= spec.MaxX && tile.Y <= spec.MaxY && seen.Add(tile))
                tiles.Add(tile);
        }

        return tiles;
    }

    public void Dispose()
    {
        foreach (Sprite sprite in sprites) sprite.Gray.Dispose();
        deadSkullGray?.Dispose();
        small.Dispose();
        gray.Dispose();
        scores.Dispose();
        deadScores.Dispose();
    }
}

