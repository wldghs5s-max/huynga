using OpenCvSharp;

enum LootKind
{
    Hobak,
    Jinhobak
}

readonly record struct DetectedLoot(LootKind Kind, TilePos Tile, int PixelX, int PixelY, int DistanceTiles, int Area);

readonly record struct DetectedPinkBalloon(TilePos Tile, int PixelX, int PixelY, int DistanceTiles, int Area);

readonly record struct MinimapMonsterScan(
    int NearbyMonsters,
    int TotalMonsters,
    TilePos? NearestClusterTile,
    int NearestClusterSize,
    int AdjacentMonsters = 0);

sealed class HyunggaVision : IDisposable
{
    private static readonly Rect PlayfieldRect = new(35, 45, 1370, 790);
    private static readonly Rect CenterOverlayRect = new(360, 170, 700, 500);
    private const double TileWidthPx = 54.0;
    private const double TileHeightPx = 54.0;

    private readonly Mat pfCopy = new();
    private readonly Mat pfHsv = new();
    private readonly Mat greenMask = new();
    private readonly Mat oliveGreenMask = new();
    private readonly Mat greenCombinedMask = new();
    private readonly Mat haloMask = new();
    private readonly Mat purpleMask = new();
    private readonly Mat purpleBrightMask = new();
    private readonly Mat purpleDimMask = new();
    private readonly Mat carrotMask = new();
    private readonly Mat hobakCore = new();
    private readonly Mat jinhobakCore = new();

    public HyunggaVision()
    {
        using var bgr = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(BundledFiles.TemplateDirectory,
            "hyungga", "hobak-core.png")), ImreadModes.Color);
        ReadChroma(bgr, hobakCore);

        using var jinBgr = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(BundledFiles.TemplateDirectory,
            "hyungga", "jinhobak-core.png")), ImreadModes.Color);
        ReadChroma(jinBgr, jinhobakCore);
    }

    private static void ReadChroma(Mat bgr, Mat output)
    {
        Cv2.CvtColor(bgr, output, ColorConversionCodes.BGR2YCrCb);
        using var zero = new Mat(output.Size(), MatType.CV_8UC1, Scalar.Black);
        Cv2.InsertChannel(zero, output, 0);
    }
    private readonly Mat coreScore = new();
    private readonly Mat pinkBalloonMask = new();
    private readonly Mat minimapRedMask = new(128, 128, MatType.CV_8UC1);
    private readonly Mat closeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
    private readonly Mat closeKernel5 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
    private readonly Mat labels = new();
    private readonly Mat stats = new();
    private readonly Mat centroids = new();
    private readonly byte[] overlayRowBuf = new byte[CenterOverlayRect.Width * 3];
    private readonly byte[] overlayPrevRowBuf = new byte[CenterOverlayRect.Width * 3];
    private readonly byte[] minimapRowBuf = new byte[128 * 3];

    private int consecutiveGenericOverlayFrames;

    public static Point ComputeExactPlayerFoot(int floor, int coordX, int coordY)
    {
        FloorSpec spec = HyunggaMaps.GetFloor(floor);
        int fx;
        if (spec.MaxX <= 24)
            fx = 731 + (coordX - ((spec.MaxX + 1) / 2)) * 54;
        else if (coordX <= 12)
            fx = 83 + (coordX * 54);
        else if (coordX >= spec.MaxX - 12)
            fx = 1381 - ((spec.MaxX - coordX) * 54);
        else
            fx = 731;

        int fy;
        if (spec.MaxY <= 14)
            fy = 429 + (coordY - (spec.MaxY / 2)) * 54;
        else if (coordY <= 7)
            fy = 53 + (coordY * 54);
        else if (coordY >= spec.MaxY - 7)
            fy = 807 - ((spec.MaxY - coordY) * 54);
        else
            fy = 429;

        return new Point(fx, fy);
    }

    public Point TryLocatePlayerFoot(Mat frame1080p, Point? expectedFoot = null)
    {
        Point fallback = expectedFoot ?? new Point(731, 429);
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return fallback;

        // A moving sprite and the coordinate HUD can differ by a tile during a step.
        const int tolerance = 78;
        Rect search = PlayfieldRect;
        if (expectedFoot is Point center)
        {
            int left = Math.Max(search.X, center.X - tolerance - 48);
            int right = Math.Min(search.Right, center.X + tolerance + 49);
            int top = Math.Max(search.Y, center.Y - tolerance - 125);
            int bottom = Math.Min(search.Bottom, center.Y + tolerance + 11);
            if (left >= right || top >= bottom)
                return fallback;
            search = new Rect(left, top, right - left, bottom - top);
        }

        using var roi = new Mat(frame1080p, search);
        using var mask = new Mat();
        Cv2.InRange(roi, new Scalar(85, 85, 220), new Scalar(150, 150, 255), mask);
        int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
        Point? best = null;
        int bestDistSq = int.MaxValue;
        for (int i = 1; i < n; i++)
        {
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (w is >= 42 and <= 96 && h is >= 50 and <= 125 && area >= 200)
            {
                int bx = stats.At<int>(i, (int)ConnectedComponentsTypes.Left) + search.X;
                int by = stats.At<int>(i, (int)ConnectedComponentsTypes.Top) + search.Y;
                var candidate = new Point(bx + (w / 2), by + h - 10);
                if (expectedFoot is Point exp)
                {
                    if (Math.Abs(candidate.X - exp.X) > tolerance || Math.Abs(candidate.Y - exp.Y) > tolerance)
                        continue;
                    int d2 = ((candidate.X - exp.X) * (candidate.X - exp.X)) + ((candidate.Y - exp.Y) * (candidate.Y - exp.Y));
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        best = candidate;
                    }
                }
                else
                {
                    return candidate;
                }
            }
        }

        return best ?? fallback;
    }

    public List<DetectedLoot> DetectLootDrops(Mat frame1080p, int coordX, int coordY, int floor = 1)
    {
        var drops = new List<DetectedLoot>();
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return drops;

        FloorSpec spec = HyunggaMaps.GetFloor(floor > 0 ? floor : 1);
        Point playerFoot = ResolvePlayerProjectionOrigin(frame1080p, spec.Floor, coordX, coordY);
        Point spriteFoot = TryLocatePlayerFoot(frame1080p, playerFoot);

        using (var pf = new Mat(frame1080p, PlayfieldRect))
            pf.CopyTo(pfCopy);

        // Mask out top-right minimap inside playfield crop so minimap pixels never trigger loot.
        Cv2.Rectangle(pfCopy, new Rect(1225, 0, 145, 130), Scalar.Black, -1);

        Cv2.CvtColor(pfCopy, pfHsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(pfHsv, new Scalar(38, 75, 55), new Scalar(84, 255, 255), greenMask);
        Cv2.InRange(pfHsv, new Scalar(27, 115, 50), new Scalar(37, 255, 165), oliveGreenMask);
        Cv2.BitwiseOr(greenMask, oliveGreenMask, greenCombinedMask);
        Cv2.MorphologyEx(greenCombinedMask, greenCombinedMask, MorphTypes.Close, closeKernel);
        Cv2.InRange(pfHsv, new Scalar(98, 32, 70), new Scalar(168, 255, 255), haloMask);
        Cv2.InRange(pfHsv, new Scalar(122, 36, 100), new Scalar(166, 255, 255), purpleMask);
        Cv2.InRange(pfHsv, new Scalar(122, 42, 135), new Scalar(166, 255, 255), purpleBrightMask);
        Cv2.InRange(pfHsv, new Scalar(120, 30, 62), new Scalar(168, 255, 255), purpleDimMask);
        Cv2.MorphologyEx(purpleMask, purpleMask, MorphTypes.Close, closeKernel5);
        Cv2.MorphologyEx(purpleDimMask, purpleDimMask, MorphTypes.Close, closeKernel5);
        Cv2.InRange(pfHsv, new Scalar(8, 145, 150), new Scalar(26, 255, 255), carrotMask);

        int gn = Cv2.ConnectedComponentsWithStats(greenCombinedMask, labels, stats, centroids);
        for (int i = 1; i < gn; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            double ratio = w / (double)Math.Max(1, h);
            if (area is < 32 or > 540 || w is < 7 or > 36 || h is < 7 or > 36 || ratio < 0.45 || ratio > 2.20)
                continue;

            int left = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
            int top = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
            int cxGlobal = (int)Math.Round(centroids.At<double>(i, 0)) + PlayfieldRect.X;
            int cyGlobal = (int)Math.Round(centroids.At<double>(i, 1)) + PlayfieldRect.Y;
            bool coreOk = MatchesHobakCore(cxGlobal - PlayfieldRect.X, cyGlobal - PlayfieldRect.Y);
            if (IsCarrotCursor(left, top, w, h) && !coreOk)
                continue;
            // Ignore the character's own glowing green hand lantern inside the player sprite box unless it truly matches a spherical Hobak core.
            if (area < 95 && !coreOk
                && Math.Abs(cxGlobal - spriteFoot.X) <= 34
                && cyGlobal >= spriteFoot.Y - 62 && cyGlobal <= spriteFoot.Y + 6)
                continue;

            int hx0 = Math.Max(0, left - 8);
            int hy0 = Math.Max(0, top - 8);
            int hx1 = Math.Min(haloMask.Width, left + w + 8);
            int hy1 = Math.Min(haloMask.Height, top + h + 8);
            if (hx1 <= hx0 || hy1 <= hy0)
                continue;
            using var haloRegion = new Mat(haloMask, new Rect(hx0, hy0, hx1 - hx0, hy1 - hy0));
            int haloPx = Cv2.CountNonZero(haloRegion);
            bool hasCoreMatch = haloPx >= 24 && area >= 55 && coreOk;
            if (haloPx < 40 && !hasCoreMatch)
                continue;
            if (area < 65 && haloPx < 85 && !hasCoreMatch)
                continue;

            AddLootCandidateUnique(drops, LootKind.Hobak, cxGlobal, cyGlobal, area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
        }

        int pn = Cv2.ConnectedComponentsWithStats(purpleMask, labels, stats, centroids);
        for (int i = 1; i < pn; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            double ratio = w / (double)Math.Max(1, h);
            double fill = area / (double)Math.Max(1, w * h);
            if (area is < 130 or > 1350 || w is < 15 or > 46 || h is < 15 or > 46 || ratio < 0.58 || ratio > 1.80 || fill < 0.28)
                continue;

            int left = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
            int top = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
            using var greenInside = new Mat(greenCombinedMask, new Rect(left, top, w, h));
            int greenIn = Cv2.CountNonZero(greenInside);
            using var brightInside = new Mat(purpleBrightMask, new Rect(left, top, w, h));
            int brightPx = Cv2.CountNonZero(brightInside);

            int cxPf = (int)Math.Round(centroids.At<double>(i, 0));
            int cyPf = (int)Math.Round(centroids.At<double>(i, 1));
            int px = cxPf + PlayfieldRect.X;
            int py = cyPf + PlayfieldRect.Y;
            if (greenIn >= 22)
            {
                // Semi-transparent wall overlays split a Hobak's green center while keeping its violet ring intact.
                if (area >= 180 && (brightPx >= 45 || MatchesHobakCore(cxPf, cyPf)))
                    AddLootCandidateUnique(drops, LootKind.Hobak, px, py, area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
            }
            else if (area >= 280 && w >= 22 && h >= 22 && ratio <= 1.60 && fill >= 0.30 && brightPx >= 80)
            {
                AddLootCandidateUnique(drops, LootKind.Jinhobak, px, py, area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
            }
            else if (area >= 150 && w >= 17 && h >= 17 && ratio <= 1.75 && fill >= 0.28 && brightPx >= 24 && MatchesJinhobakCore(cxPf, cyPf, 0.62))
            {
                // Dimmed behind-wall or partially occluded Jinhobak confirmed by its violet/magenta core.
                AddLootCandidateUnique(drops, LootKind.Jinhobak, px, py, area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
            }
        }

        // Second pass on dimmer violet regions for wall-occluded Jinhobak (V=62..135) verified strictly by chroma template.
        int pnd = Cv2.ConnectedComponentsWithStats(purpleDimMask, labels, stats, centroids);
        for (int i = 1; i < pnd; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            double ratio = w / (double)Math.Max(1, h);
            double fill = area / (double)Math.Max(1, w * h);
            if (area is < 165 or > 1350 || w is < 18 or > 44 || h is < 18 or > 44 || ratio < 0.62 || ratio > 1.65 || fill < 0.30)
                continue;

            int left = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
            int top = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
            using var greenInside = new Mat(greenCombinedMask, new Rect(left, top, w, h));
            if (Cv2.CountNonZero(greenInside) >= 18)
                continue;

            int cxPf = (int)Math.Round(centroids.At<double>(i, 0));
            int cyPf = (int)Math.Round(centroids.At<double>(i, 1));
            if (!MatchesJinhobakCore(cxPf, cyPf, 0.65))
                continue;

            int px = cxPf + PlayfieldRect.X;
            int py = cyPf + PlayfieldRect.Y;
            AddLootCandidateUnique(drops, LootKind.Jinhobak, px, py, area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
        }

        drops.Sort((a, b) => a.DistanceTiles.CompareTo(b.DistanceTiles));
        return drops;
    }

    public DetectedPinkBalloon? DetectPinkBalloon(Mat frame1080p, int coordX, int coordY, int floor = 1)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return null;

        FloorSpec spec = HyunggaMaps.GetFloor(floor > 0 ? floor : 1);
        Point playerFoot = ResolvePlayerProjectionOrigin(frame1080p, spec.Floor, coordX, coordY);
        Point spriteFoot = TryLocatePlayerFoot(frame1080p, playerFoot);

        using (var pf = new Mat(frame1080p, PlayfieldRect))
            pf.CopyTo(pfCopy);

        // Mask out top-right minimap inside playfield crop so UI never triggers false positives.
        Cv2.Rectangle(pfCopy, new Rect(1225, 0, 145, 130), Scalar.Black, -1);

        Cv2.CvtColor(pfCopy, pfHsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(pfHsv, new Scalar(164, 95, 175), new Scalar(179, 215, 255), pinkBalloonMask);
        Cv2.MorphologyEx(pinkBalloonMask, pinkBalloonMask, MorphTypes.Close, closeKernel);

        DetectedPinkBalloon? best = null;
        int n = Cv2.ConnectedComponentsWithStats(pinkBalloonMask, labels, stats, centroids);
        for (int i = 1; i < n; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            double ratio = w / (double)Math.Max(1, h);
            double fill = area / (double)Math.Max(1, w * h);
            if (area is < 220 or > 1200 || w is < 18 or > 56 || h is < 20 or > 56
                || ratio < 0.55 || ratio > 1.65 || fill < 0.35)
                continue;

            int px = (int)Math.Round(centroids.At<double>(i, 0)) + PlayfieldRect.X;
            int py = (int)Math.Round(centroids.At<double>(i, 1)) + PlayfieldRect.Y;
            if (Math.Abs(px - playerFoot.X) <= 22 && Math.Abs(py - (playerFoot.Y - 45)) <= 35)
                continue;

            int dtx = (int)Math.Round((px - playerFoot.X) / TileWidthPx);
            int dty = (int)Math.Round((py + 54.0 - playerFoot.Y) / TileHeightPx);
            int tx = Math.Clamp(coordX + dtx, 0, spec.MaxX);
            int ty = Math.Clamp(coordY + dty, 0, spec.MaxY);
            int dist = Math.Abs(tx - coordX) + Math.Abs(ty - coordY);
            if (dist > 16)
                continue;

            if (best is null || dist < best.Value.DistanceTiles || (dist == best.Value.DistanceTiles && area > best.Value.Area))
                best = new DetectedPinkBalloon(new TilePos(tx, ty), px, py, dist, area);
        }

        return best;
    }

    public Point ResolvePlayerProjectionOrigin(Mat frame1080p, int floor, int coordX, int coordY)
    {
        FloorSpec spec = HyunggaMaps.GetFloor(floor > 0 ? floor : 1);
        Point exact = ComputeExactPlayerFoot(spec.Floor, coordX, coordY);
        bool clampedX = spec.MaxX <= 24 || coordX <= 12 || coordX >= spec.MaxX - 12;
        bool clampedY = spec.MaxY <= 14 || coordY <= 7 || coordY >= spec.MaxY - 7;
        if (clampedX && clampedY)
            return exact;

        Point located = TryLocatePlayerFoot(frame1080p, exact);
        // Keep clamped axes locked to ground camera anchors against mid-stride sprite lag or broken overlays,
        // while still honoring unambiguous full-tile sprite shifts (e.g., offline composite fixtures).
        int dx = located.X - exact.X;
        int dy = located.Y - exact.Y;
        int px = (!clampedX && Math.Abs(dx) <= 42) || (clampedX && Math.Abs(dx) is >= 48 and <= 64 && Math.Abs(dy) <= 8)
            ? located.X
            : exact.X;
        int py = !clampedY && Math.Abs(dy) <= 28 ? located.Y : exact.Y;
        return new Point(px, py);
    }

    // Orange fire effects can touch the green drop and satisfy the cursor colour test.
    // Check the core only around that candidate; the halo and size checks still apply.
    private bool MatchesHobakCore(int x, int y)
    {
        return MatchesLootCore(x, y, hobakCore, 0.76);
    }

    private bool MatchesJinhobakCore(int x, int y, double minConfidence)
    {
        return MatchesLootCore(x, y, jinhobakCore, minConfidence);
    }

    private bool MatchesLootCore(int x, int y, Mat templateCore, double minConfidence)
    {
        int left = Math.Max(0, x - 22);
        int top = Math.Max(0, y - 22);
        int right = Math.Min(pfCopy.Width, x + 23);
        int bottom = Math.Min(pfCopy.Height, y + 23);
        if (right - left < templateCore.Width || bottom - top < templateCore.Height)
            return false;
        using var region = new Mat(pfCopy, new Rect(left, top, right - left, bottom - top));
        using var chroma = new Mat();
        ReadChroma(region, chroma);
        Cv2.MatchTemplate(chroma, templateCore, coreScore, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(coreScore, out _, out double confidence);
        return confidence >= minConfidence;
    }

    private bool IsCarrotCursor(int left, int top, int w, int h)
    {
        int x0 = Math.Max(0, left - 6);
        int y0 = Math.Max(0, top);
        int x1 = Math.Min(carrotMask.Width, left + w + 20);
        int y1 = Math.Min(carrotMask.Height, top + h + 30);
        if (x1 <= x0 || y1 <= y0)
            return false;

        using var region = new Mat(carrotMask, new Rect(x0, y0, x1 - x0, y1 - y0));
        return Cv2.CountNonZero(region) >= 35;
    }

    private static void AddLootCandidateUnique(
        List<DetectedLoot> drops,
        LootKind kind,
        int px,
        int py,
        int area,
        Point playerFoot,
        int coordX,
        int coordY,
        int maxX,
        int maxY)
    {
        foreach (DetectedLoot existing in drops)
        {
            if (Math.Abs(existing.PixelX - px) <= 22 && Math.Abs(existing.PixelY - py) <= 22)
                return;
        }

        int dtx = (int)Math.Round((px - playerFoot.X) / TileWidthPx);
        int dty = (int)Math.Round((py - playerFoot.Y) / TileHeightPx);
        int tx = coordX + dtx;
        int ty = coordY + dty;
        if (tx < 0 || tx > maxX || ty < 0 || ty > maxY)
            return;
        int dist = Math.Abs(tx - coordX) + Math.Abs(ty - coordY);
        if (dist > 20)
            return;

        drops.Add(new DetectedLoot(kind, new TilePos(tx, ty), px, py, dist, area));
    }

    public int CountNearbyMinimapMonsters(Mat frame1080p)
    {
        MeasureMinimapMonsters(frame1080p, out int nearby, out _);
        return nearby;
    }

    public void MeasureMinimapMonsters(Mat frame1080p, out int nearbyMonsters, out int totalMonsters)
    {
        MinimapMonsterScan scan = ScanMinimapMonsters(frame1080p, 1, 15, 15);
        nearbyMonsters = scan.NearbyMonsters;
        totalMonsters = scan.TotalMonsters;
    }

    public MinimapMonsterScan ScanMinimapMonsters(Mat frame1080p, int floor, int coordX, int coordY)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return new MinimapMonsterScan(0, -1, null, 0);

        FloorSpec spec = HyunggaMaps.GetFloor(floor > 0 ? floor : 1);
        double expectedMmX = Math.Clamp(spec.MinimapOriginX + (coordX * 4.0), 6.0, 121.0);
        double expectedMmY = Math.Clamp(spec.MinimapOriginY + (coordY * 4.0), 6.0, 121.0);

        const int mx0 = 1275;
        const int my0 = 30;
        const int size = 128;
        int stride = (int)frame1080p.Step();
        int maskStride = (int)minimapRedMask.Step();
        minimapRedMask.SetTo(Scalar.Black);
        byte[] redRow = new byte[size];

        int yellowSumX = 0, yellowSumY = 0, yellowCount = 0;

        for (int dy = 6; dy < size - 6; dy++)
        {
            nint rowPtr = frame1080p.Data + ((my0 + dy) * stride) + (mx0 * 3);
            System.Runtime.InteropServices.Marshal.Copy(rowPtr, minimapRowBuf, 0, size * 3);
            Array.Clear(redRow);
            bool anyRed = false;

            for (int dx = 6; dx < size - 6; dx++)
            {
                // Explicitly exclude minimap top-left pin and top-right [X] button icons.
                if (dy < 32 && (dx < 28 || dx >= 78))
                    continue;

                int off = dx * 3;
                int b = minimapRowBuf[off];
                int g = minimapRowBuf[off + 1];
                int r = minimapRowBuf[off + 2];

                if (Math.Abs(dx - expectedMmX) <= 16.0
                    && Math.Abs(dy - expectedMmY) <= 16.0
                    && r >= 185 && g >= 155 && b <= 85 && (r - b) >= 100)
                {
                    yellowSumX += dx;
                    yellowSumY += dy;
                    yellowCount++;
                }
                else if (r >= 172 && (r - g) >= 95 && (r - b) >= 100 && Math.Abs(g - b) <= 24)
                {
                    redRow[dx] = 255;
                    anyRed = true;
                }
            }

            if (anyRed)
                System.Runtime.InteropServices.Marshal.Copy(redRow, 0, minimapRedMask.Data + (dy * maskStride), size);
        }

        double playerMmX = yellowCount >= 3 ? (yellowSumX / (double)yellowCount) : expectedMmX;
        double playerMmY = yellowCount >= 3 ? (yellowSumY / (double)yellowCount) : expectedMmY;

        int n = Cv2.ConnectedComponentsWithStats(minimapRedMask, labels, stats, centroids);
        var blobs = new List<(TilePos Tile, int Count)>();
        int totalMonsters = 0;
        int nearbyMonsters = 0;
        int adjacentMonsters = 0;

        for (int i = 1; i < n; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            if (area is < 2 or > 48 || w > 14 || h > 14)
                continue;

            int count = Math.Max(1, (area + 4) / 7);
            double cx = centroids.At<double>(i, 0);
            double cy = centroids.At<double>(i, 1);
            int dtx = (int)Math.Round((cx - playerMmX) / 4.0);
            int dty = (int)Math.Round((cy - playerMmY) / 4.0);
            int tx = Math.Clamp(coordX + dtx, 0, spec.MaxX);
            int ty = Math.Clamp(coordY + dty, 0, spec.MaxY);

            totalMonsters += count;
            if (Math.Abs(dtx) <= 4 && Math.Abs(dty) <= 4)
                nearbyMonsters += count;
            if (Math.Abs(dtx) <= 2 && Math.Abs(dty) <= 2)
                adjacentMonsters += count;

            blobs.Add((new TilePos(tx, ty), count));
        }

        TilePos? bestClusterTile = null;
        int bestClusterSize = 0;
        int bestClusterScore = int.MinValue;
        var here = new TilePos(coordX, coordY);

        foreach (var candidate in blobs)
        {
            int dist = candidate.Tile.ManhattanTo(here);
            if (dist is < 2 or > 14)
                continue;
            if (spec.AvoidPortal is TilePos avoid && candidate.Tile == avoid)
                continue;
            bool insideWall = false;
            foreach (TileRect rect in spec.StaticBlockedRects)
            {
                if (rect.Contains(candidate.Tile))
                {
                    insideWall = true;
                    break;
                }
            }
            if (insideWall)
                continue;

            int clusterSize = 0;
            foreach (var other in blobs)
            {
                if (candidate.Tile.ManhattanTo(other.Tile) <= 2)
                    clusterSize += other.Count;
            }
            if (clusterSize < 3)
                continue;

            int clusterScore = (clusterSize * 14) - (dist * 4);
            if (clusterScore > bestClusterScore || (clusterScore == bestClusterScore && clusterSize > bestClusterSize))
            {
                bestClusterScore = clusterScore;
                bestClusterSize = clusterSize;
                bestClusterTile = candidate.Tile;
            }
        }

        return new MinimapMonsterScan(nearbyMonsters, totalMonsters, bestClusterTile, bestClusterSize, adjacentMonsters);
    }

    public bool HasUnknownLargeOverlay(Mat frame1080p, MapKind mapKind, bool parchmentModalOpen)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return false;

        // 1. A parchment modal dialog appearing OUTSIDE Town dungeon picker is immediately an unknown popup.
        if (parchmentModalOpen && mapKind != MapKind.Town)
        {
            consecutiveGenericOverlayFrames++;
            return true;
        }

        // 2. Scan center playfield region for large solid/flat/bright UI modals covering normal textured ground.
        int stride = (int)frame1080p.Step();
        int rowBytes = CenterOverlayRect.Width * 3;
        // A tiled floor can have many identical neighbours without having a panel interior.
        // Count flat pixels within 48x48 blocks; require a continuous 192x192 patch as well.
        const int blockSize = 48, blockCols = 14, blockRows = 10;
        Span<int> flatByBlock = stackalloc int[blockCols * blockRows];
        flatByBlock.Clear();
        int flatPixels = 0;
        int brightPanelPixels = 0;
        int veryDarkPanelPixels = 0;
        int samples = 0;

        for (int dy = 2; dy < CenterOverlayRect.Height; dy += 3)
        {
            nint curPtr = frame1080p.Data + ((CenterOverlayRect.Y + dy) * stride) + (CenterOverlayRect.X * 3);
            nint upPtr = frame1080p.Data + ((CenterOverlayRect.Y + dy - 2) * stride) + (CenterOverlayRect.X * 3);
            System.Runtime.InteropServices.Marshal.Copy(curPtr, overlayRowBuf, 0, rowBytes);
            System.Runtime.InteropServices.Marshal.Copy(upPtr, overlayPrevRowBuf, 0, rowBytes);

            for (int dx = 2; dx < CenterOverlayRect.Width; dx += 3)
            {
                int off = dx * 3;
                int leftOff = (dx - 2) * 3;
                int b = overlayRowBuf[off];
                int g = overlayRowBuf[off + 1];
                int r = overlayRowBuf[off + 2];

                int db = Math.Abs(b - overlayRowBuf[leftOff]) + Math.Abs(b - overlayPrevRowBuf[off]);
                int dg = Math.Abs(g - overlayRowBuf[leftOff + 1]) + Math.Abs(g - overlayPrevRowBuf[off + 1]);
                int dr = Math.Abs(r - overlayRowBuf[leftOff + 2]) + Math.Abs(r - overlayPrevRowBuf[off + 2]);

                if (db <= 5 && dg <= 5 && dr <= 5)
                {
                    flatPixels++;
                    int bx = dx / blockSize, by = dy / blockSize;
                    if (bx < blockCols && by < blockRows)
                        flatByBlock[by * blockCols + bx]++;
                }

                int lumMin = Math.Min(r, Math.Min(g, b));
                int lumMax = Math.Max(r, Math.Max(g, b));
                if (lumMin >= 195 && db <= 16 && dg <= 16 && dr <= 16)
                    brightPanelPixels++;
                else if (lumMax <= 34 && db <= 10 && dg <= 10 && dr <= 10)
                    veryDarkPanelPixels++;

                samples++;
            }
        }

        if (samples == 0)
            return false;

        double flatRatio = flatPixels / (double)samples;
        double brightRatio = brightPanelPixels / (double)samples;
        double darkRatio = veryDarkPanelPixels / (double)samples;

        // Ignore the expected Town dungeon picker modal (dark inner list box + parchment frame).
        if (parchmentModalOpen && mapKind == MapKind.Town)
        {
            consecutiveGenericOverlayFrames = 0;
            return false;
        }

        bool flatPanel = false;
        if (flatRatio >= 0.42)
        {
            // Each complete block has 16x16 samples. Permit text and borders in the interior.
            const int panelSamples = 195;
            Span<int> columnHeights = stackalloc int[blockCols];
            columnHeights.Clear();
            for (int by = 0; by < blockRows && !flatPanel; by++)
            {
                int width = 0;
                for (int bx = 0; bx < blockCols && width < 4; bx++)
                {
                    columnHeights[bx] = flatByBlock[by * blockCols + bx] >= panelSamples ? columnHeights[bx] + 1 : 0;
                    width = columnHeights[bx] >= 4 ? width + 1 : 0;
                }
                flatPanel = width >= 4;
            }
        }
        bool suspicious = flatPanel || brightRatio >= 0.22 || darkRatio >= 0.35;
        if (!suspicious)
        {
            consecutiveGenericOverlayFrames = 0;
            return false;
        }

        consecutiveGenericOverlayFrames++;
        bool strongBrightImmediate = brightRatio >= 0.35;
        return strongBrightImmediate || consecutiveGenericOverlayFrames >= 2;
    }

    public void ResetOverlayStreak() => consecutiveGenericOverlayFrames = 0;

    public void Dispose()
    {
        pfCopy.Dispose();
        pfHsv.Dispose();
        greenMask.Dispose();
        oliveGreenMask.Dispose();
        greenCombinedMask.Dispose();
        haloMask.Dispose();
        purpleMask.Dispose();
        purpleBrightMask.Dispose();
        purpleDimMask.Dispose();
        carrotMask.Dispose();
        hobakCore.Dispose();
        jinhobakCore.Dispose();
        coreScore.Dispose();
        pinkBalloonMask.Dispose();
        minimapRedMask.Dispose();
        closeKernel.Dispose();
        closeKernel5.Dispose();
        labels.Dispose();
        stats.Dispose();
        centroids.Dispose();
    }
}
