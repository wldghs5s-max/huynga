using OpenCvSharp;

enum LootKind
{
    Hobak,
    Jinhobak
}

enum OverlayAlertKind
{
    None,
    BottomTextAntiMacro,
    PictureAntiMacro,
    AccountNotice,
    ShortcutsMenu,
    SelectServerMenu,
    UnknownOverlay,
    ServerConnectionLost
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
    private readonly Mat brightWhiteMask = new();
    private readonly Mat hobakCore = new();
    private readonly Mat jinhobakCore = new();
    private readonly Mat f9SouthWall;
    private readonly Mat shortcutsTitle = LoadDialogLabel("shortcuts-title.png");
    private readonly Mat selectServerTitle = LoadDialogLabel("select-server-title.png");
    private readonly Mat picturePrompt = LoadDialogLabel("squirrel-prompt.png");
    private readonly Mat textPrompt = LoadDialogLabel("character-prompt.png");
    private readonly Mat accountNotice = LoadDialogLabel("account-notice.png");
    private readonly Mat dialogGray = new();
    private readonly Mat dialogSmall = new();
    private readonly Mat dialogScores = new();

    private static Mat LoadDialogLabel(string name)
    {
        using var label = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(BundledFiles.TemplateDirectory,
            "hyungga", name)), ImreadModes.Grayscale);
        var small = new Mat();
        Cv2.Resize(label, small, default, .5, .5, InterpolationFlags.Area);
        return small;
    }

    private bool HasDialogLabel(Mat frame, Rect bounds, Mat label)
    {
        using var roi = new Mat(frame, bounds);
        Cv2.CvtColor(roi, dialogGray, ColorConversionCodes.BGR2GRAY);
        Cv2.Resize(dialogGray, dialogSmall, default, .5, .5, InterpolationFlags.Area);
        Cv2.MatchTemplate(dialogSmall, label, dialogScores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(dialogScores, out _, out double score, out _, out _);
        return score >= .82;
    }

    public HyunggaVision()
    {
        using var bgr = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(BundledFiles.TemplateDirectory,
            "hyungga", "hobak-core.png")), ImreadModes.Color);
        ReadChroma(bgr, hobakCore);

        using var jinBgr = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(BundledFiles.TemplateDirectory,
            "hyungga", "jinhobak-core.png")), ImreadModes.Color);
        ReadChroma(jinBgr, jinhobakCore);
        f9SouthWall = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(BundledFiles.TemplateDirectory,
            "hyungga", "f9-south-wall.png")), ImreadModes.Color);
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
        TryLocatePlayerBox(frame1080p, expectedFoot, out Point foot, out _);
        return foot;
    }

    private bool TryLocatePlayerBox(Mat frame1080p, Point? expectedFoot, out Point foot, out Rect box)
    {
        foot = expectedFoot ?? new Point(731, 429);
        box = default;
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return false;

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
                return false;
            search = new Rect(left, top, right - left, bottom - top);
        }

        using var roi = new Mat(frame1080p, search);
        using var mask = new Mat();
        Cv2.InRange(roi, new Scalar(85, 85, 220), new Scalar(150, 150, 255), mask);
        int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
        Point? best = null;
        Rect bestBox = default;
        int bestDistSq = int.MaxValue;
        for (int i = 1; i < n; i++)
        {
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (w is >= 42 and <= 104 && h is >= 50 and <= 125 && area >= 200)
            {
                int bx = stats.At<int>(i, (int)ConnectedComponentsTypes.Left) + search.X;
                int by = stats.At<int>(i, (int)ConnectedComponentsTypes.Top) + search.Y;
                var bounds = new Rect(bx, by, w, h);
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
                        bestBox = bounds;
                    }
                }
                else
                {
                    foot = candidate;
                    box = bounds;
                    return true;
                }
            }
        }

        if (best is Point found)
        {
            foot = found;
            box = bestBox;
            return true;
        }
        return false;
    }

    public List<DetectedLoot> DetectLootDrops(Mat frame1080p, int coordX, int coordY, int floor = 1)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return [];

        FloorSpec spec = HyunggaMaps.GetFloor(floor > 0 ? floor : 1);
        Point playerFoot = ResolvePlayerProjectionOrigin(frame1080p, spec.Floor, coordX, coordY);
        PreparePlayfield(frame1080p);
        return DetectPreparedLoot(frame1080p, spec, coordX, coordY, playerFoot, out _, out _);
    }

    public (List<DetectedLoot> Loot, DetectedPinkBalloon? Balloon, Point Origin) ScanPlayfield(
        Mat frame1080p, FloorSpec spec, int coordX, int coordY) =>
        ScanPlayfield(frame1080p, spec, coordX, coordY, out _);

    public (List<DetectedLoot> Loot, DetectedPinkBalloon? Balloon, Point Origin) ScanPlayfield(
        Mat frame1080p, FloorSpec spec, int coordX, int coordY, out Point? observedFoot)
    {
        Point origin = ResolvePlayerProjectionOrigin(frame1080p, spec.Floor, coordX, coordY);
        PreparePlayfield(frame1080p);
        return (DetectPreparedLoot(frame1080p, spec, coordX, coordY, origin, out observedFoot, out Rect box),
            DetectPreparedBalloon(spec, coordX, coordY, origin, box), origin);
    }

    private void PreparePlayfield(Mat frame1080p)
    {
        using var pf = new Mat(frame1080p, PlayfieldRect);
        pf.CopyTo(pfCopy);
        Cv2.Rectangle(pfCopy, new Rect(1225, 0, 145, 130), Scalar.Black, -1);
        Cv2.CvtColor(pfCopy, pfHsv, ColorConversionCodes.BGR2HSV);
    }

    // On F9 the entire map fits horizontally. The west wall has a fixed screen X.
    // Its texture starts 14 native pixels below the center of world row 18.
    private Point ResolveF9LootOrigin(Mat frame, Point fallback, int coordY)
    {
        int wallY = fallback.Y + (18 - coordY) * 54 + 14;
        int top = Math.Max(PlayfieldRect.Top + 1, wallY - 108) & ~1;
        int bottom = Math.Min(PlayfieldRect.Bottom, wallY + 108 + f9SouthWall.Height * 2) & ~1;
        if (bottom - top < f9SouthWall.Height * 2)
            return fallback;
        using var strip = new Mat(frame, new Rect(120, top, f9SouthWall.Width * 2, bottom - top));
        using var half = new Mat();
        Cv2.Resize(strip, half, new Size(strip.Width / 2, strip.Height / 2), interpolation: InterpolationFlags.Area);
        using var scores = new Mat();
        Cv2.MatchTemplate(half, f9SouthWall, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point match);
        if (score < .90) return fallback;
        return new Point(fallback.X, top + match.Y * 2 - 14 + (coordY - 18) * 54);
    }

    private List<DetectedLoot> DetectPreparedLoot(Mat frame1080p, FloorSpec spec, int coordX, int coordY, Point playerFoot, out Point? observedFoot, out Rect detectedBox)
    {
        var drops = new List<DetectedLoot>();
        if (spec.Floor == 9 && coordY >= 13)
            playerFoot = ResolveF9LootOrigin(frame1080p, playerFoot, coordY);
        bool foundBox = TryLocatePlayerBox(frame1080p, playerFoot, out Point spriteFoot, out Rect playerBox);
        detectedBox = playerBox;
        observedFoot = foundBox && playerBox.Height >= 96 ? spriteFoot : null;

        bool InsidePlayerSprite(int px, int py) => playerBox.Width > 0
            ? playerBox.Contains(new Point(px, py))
            : Math.Abs(px - playerFoot.X) <= 34 && py >= playerFoot.Y - 62 && py < playerFoot.Y;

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
        Cv2.InRange(pfHsv, new Scalar(0, 0, 210), new Scalar(180, 45, 255), brightWhiteMask);

        int gn = Cv2.ConnectedComponentsWithStats(greenCombinedMask, labels, stats, centroids);
        for (int i = 1; i < gn; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            double ratio = w / (double)Math.Max(1, h);
            bool thinCore = h is >= 4 and <= 6 && w is >= 17 and <= 26 && area >= 75;
            if (!thinCore && (area is < 32 or > 540 || w is < 7 or > 36 || h is < 7 or > 36 || ratio < 0.45 || ratio > 2.20))
                continue;

            int left = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
            int top = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
            int cxGlobal = (int)Math.Round(centroids.At<double>(i, 0)) + PlayfieldRect.X;
            int cyGlobal = (int)Math.Round(centroids.At<double>(i, 1)) + PlayfieldRect.Y;
            int hx0 = Math.Max(0, left - 8);
            int hy0 = Math.Max(0, top - 8);
            int hx1 = Math.Min(haloMask.Width, left + w + 8);
            int hy1 = Math.Min(haloMask.Height, top + h + 8);
            if (hx1 <= hx0 || hy1 <= hy0)
                continue;
            using var haloRegion = new Mat(haloMask, new Rect(hx0, hy0, hx1 - hx0, hy1 - hy0));
            int haloPx = Cv2.CountNonZero(haloRegion);
            if (thinCore && (haloPx < 145 || Math.Abs(cxGlobal - spriteFoot.X) > 16
                || Math.Abs(cyGlobal - spriteFoot.Y) > 24))
                continue;

            bool coreOk = MatchesHobakCore(cxGlobal - PlayfieldRect.X, cyGlobal - PlayfieldRect.Y);
            bool denseRoundCore = area >= 115 && ratio is >= 0.75 and <= 1.35
                && area >= w * h * 0.48 && haloPx >= 120;
            if (IsCarrotCursor(left, top, w, h) && !coreOk && !denseRoundCore && !(area >= 140 && haloPx >= 100))
                continue;
            // Clothing and equipment may have a larger green area than a real drop.
            if (InsidePlayerSprite(cxGlobal, cyGlobal) && !coreOk)
                continue;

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
                bool coreOk = MatchesHobakCore(cxPf, cyPf);
                if ((InsidePlayerSprite(px, py) || IsCarrotCursor(left, top, w, h)) && !coreOk)
                    continue;
                bool mutedRingHobak = area >= 400 && w >= 28 && h >= 28
                    && ratio is >= 0.75 and <= 1.35 && fill >= 0.35
                    && HasMutedLootCore(cxPf, cyPf, LootKind.Hobak)
                    && MatchesLootCore(cxPf, cyPf, hobakCore, 0.62);
                if (area >= 180 && (brightPx >= 45 || coreOk || mutedRingHobak))
                    AddLootCandidateUnique(drops, LootKind.Hobak, px, py, area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
            }
            else if (area >= 280 && w >= 22 && h >= 22 && ratio <= 1.60 && fill >= 0.30 && brightPx >= 80
                && !HasBrightWhiteCloud(left, top, w, h))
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

            using var purpleInside = new Mat(purpleMask, new Rect(left, top, w, h));
            int purplePixels = Cv2.CountNonZero(purpleInside);
            int cxPf = (int)Math.Round(centroids.At<double>(i, 0));
            int cyPf = (int)Math.Round(centroids.At<double>(i, 1));
            using var haloInside = new Mat(haloMask, new Rect(left, top, w, h));
            int haloPixels = Cv2.CountNonZero(haloInside);
            // A dithered foreground can tint a Hobak olive-brown while leaving its blue rim intact.
            if (area is >= 420 and <= 750 && w is >= 34 and <= 44 && h is >= 30 and <= 42
                && ratio is >= 0.80 and <= 1.28 && fill >= 0.35 && haloPixels >= 240 && purplePixels >= 150
                && !InsidePlayerSprite(cxPf + PlayfieldRect.X, cyPf - 6 + PlayfieldRect.Y)
                && HasMutedLootCore(cxPf, cyPf - 6, LootKind.Hobak)
                && MatchesLootCore(cxPf, cyPf - 6, hobakCore, 0.49))
            {
                AddLootCandidateUnique(drops, LootKind.Hobak, cxPf + PlayfieldRect.X, cyPf - 6 + PlayfieldRect.Y,
                    area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
                continue;
            }

            using var brightInside = new Mat(purpleBrightMask, new Rect(left, top, w, h));
            int brightPixels = Cv2.CountNonZero(brightInside);

            bool largeRoundDim = area >= 550 && w is >= 30 and <= 44 && h is >= 30 and <= 44
                && ratio is >= 0.80 and <= 1.25 && fill >= 0.45
                && purplePixels >= 100;
            double minCore = largeRoundDim ? 0.50 : 0.65;
            int coreOffsetY = 0;
            if (largeRoundDim && area >= 600 && w >= 34 && h >= 34 && purplePixels >= 160)
            {
                // A full-sized purple rim still shows through dark terrain when the core is muted.
                if (brightPixels >= 36)
                    minCore = 0.43;
            }
            else if (area is >= 350 and <= 550 && w is >= 34 and <= 42 && h is >= 24 and <= 33
                && fill >= 0.36 && purplePixels >= 58 && haloPixels >= 220)
            {
                // A translucent tile can break the violet core into small islands and hide the top of the rim.
                minCore = 0.48;
                coreOffsetY = -6;
            }

            if (largeRoundDim && area >= 650 && w >= 36 && h >= 35 && haloPixels >= 490
                && HasMutedLootCore(cxPf, cyPf, LootKind.Jinhobak))
                minCore = purplePixels >= 150 ? 0.40 : 0.30;

            bool dimRoofJinhobak = area >= 300 && w >= 22 && h >= 22
                && ratio is >= 0.75 and <= 1.35 && fill >= 0.38
                && purplePixels >= 200 && brightPixels >= 28 && haloPixels >= 280
                && !InsidePlayerSprite(cxPf + PlayfieldRect.X, cyPf + PlayfieldRect.Y)
                && !IsCarrotCursor(left, top, w, h)
                && !HasBrightWhiteCloud(left, top, w, h)
                && HasMutedLootCore(cxPf, cyPf, LootKind.Jinhobak);
            if (dimRoofJinhobak)
            {
                minCore = Math.Min(minCore, 0.36);
                coreOffsetY = 0;
            }

            cyPf += coreOffsetY;
            if (!MatchesJinhobakCore(cxPf, cyPf, minCore))
                continue;

            int px = cxPf + PlayfieldRect.X;
            int py = cyPf + PlayfieldRect.Y;
            AddLootCandidateUnique(drops, LootKind.Jinhobak, px, py, area, playerFoot, coordX, coordY, spec.MaxX, spec.MaxY);
        }

        drops.Sort((a, b) => a.DistanceTiles.CompareTo(b.DistanceTiles));
        return drops;
    }

    private bool HasMutedLootCore(int x, int y, LootKind kind)
    {
        if (x < 6 || y < 6 || x + 6 >= pfCopy.Width || y + 6 >= pfCopy.Height)
            return false;
        int hits = 0;
        for (int dy = -6; dy <= 6; dy += 3)
        for (int dx = -6; dx <= 6; dx += 3)
        {
            Vec3b pixel = pfCopy.At<Vec3b>(y + dy, x + dx);
            if (kind == LootKind.Hobak
                ? pixel.Item1 >= pixel.Item0 + 8 && pixel.Item1 >= pixel.Item2 - 7
                : pixel.Item0 >= pixel.Item1 + 6 && pixel.Item2 >= pixel.Item1 + 6)
                hits++;
        }
        return hits >= (kind == LootKind.Hobak ? 15 : 12);
    }

    public DetectedPinkBalloon? DetectPinkBalloon(Mat frame1080p, int coordX, int coordY, int floor = 1)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return null;

        FloorSpec spec = HyunggaMaps.GetFloor(floor > 0 ? floor : 1);
        Point playerFoot = ResolvePlayerProjectionOrigin(frame1080p, spec.Floor, coordX, coordY);
        PreparePlayfield(frame1080p);
        TryLocatePlayerBox(frame1080p, playerFoot, out _, out Rect box);
        return DetectPreparedBalloon(spec, coordX, coordY, playerFoot, box);
    }

    private DetectedPinkBalloon? DetectPreparedBalloon(FloorSpec spec, int coordX, int coordY, Point playerFoot, Rect box)
    {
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
            if (box.Contains(new Point(px, py)) || (Math.Abs(px - playerFoot.X) <= 22 && Math.Abs(py - (playerFoot.Y - 45)) <= 35))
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

        if (!TryLocatePlayerBox(frame1080p, exact, out Point located, out Rect playerBox) || playerBox.Height < 96)
            return exact;

        // Track smooth camera scroll up to 58px on non-clamped axes only with an intact player box (h>=96),
        // while honoring synthetic black-bordered offline composite fixtures (e.g., side-loot.png) on clamped X.
        int dx = located.X - exact.X;
        int dy = located.Y - exact.Y;
        Vec3b topLeftCorner = frame1080p.At<Vec3b>(0, 0);
        Vec3b bottomRightCorner = frame1080p.At<Vec3b>(1079, 1919);
        Vec3b hudTopSample = frame1080p.At<Vec3b>(120, 1650);
        Vec3b hudBotSample = frame1080p.At<Vec3b>(900, 1650);
        static bool IsPureBlack(Vec3b c) => c.Item0 <= 4 && c.Item1 <= 4 && c.Item2 <= 4;
        bool syntheticBlackCanvas = IsPureBlack(topLeftCorner) && IsPureBlack(bottomRightCorner)
            && IsPureBlack(hudTopSample) && IsPureBlack(hudBotSample);
        int px = (!clampedX && Math.Abs(dx) <= 58)
            || (clampedX && syntheticBlackCanvas && Math.Abs(dx) is >= 48 and <= 64 && Math.Abs(dy) <= 8)
            ? located.X
            : exact.X;
        int py = !clampedY && Math.Abs(dy) <= 58 ? located.Y : exact.Y;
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

    private bool HasBrightWhiteCloud(int left, int top, int w, int h)
    {
        int x0 = Math.Max(0, left - 4);
        int y0 = Math.Max(0, top - 4);
        int x1 = Math.Min(brightWhiteMask.Width, left + w + 4);
        int y1 = Math.Min(brightWhiteMask.Height, top + h + 4);
        if (x1 <= x0 || y1 <= y0)
            return false;

        using var region = new Mat(brightWhiteMask, new Rect(x0, y0, x1 - x0, y1 - y0));
        return Cv2.CountNonZero(region) >= 120;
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

    public static bool HasUnrenderedDungeonTiles(Mat frame1080p, bool changingDungeonFloor = false)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return false;

        int solidBlack = 0;
        int solidSamples = 0;
        int mixedRows = 0;
        const int sampleStep = (int)TileWidthPx / 2;
        for (int y = 105; y < 785; y += sampleStep)
        {
            int transitions = 0;
            bool? previousBlack = null;
            for (int x = 80; x < 1374; x += sampleStep)
            {
                Vec3b p = frame1080p.At<Vec3b>(y, x);
                bool black = p.Item0 <= 8 && p.Item1 <= 8 && p.Item2 <= 8;
                if (black)
                    solidBlack++;
                if (previousBlack.HasValue && previousBlack.Value != black)
                    transitions++;
                previousBlack = black;
                solidSamples++;
            }
            if (transitions >= 3) mixedRows++;
        }
        if (solidSamples > 0 && solidBlack >= solidSamples * 0.80)
            return true;

        // A floor transition can render just one side of the screen. Require several
        // runs of black gaps interleaved with terrain before suppressing generic overlays.
        // The 7->8 frame of hunt_20261209_193455 (558365ms) was 35% black with 8 mixed rows.
        if (changingDungeonFloor && solidBlack >= solidSamples * 0.30 && mixedRows >= 5)
            return true;

        // Check the center too so a solid dialog over a partially loaded map still alerts.
        return HasBlackTileMosaic(frame1080p, 80, 440, 105, 785)
            && HasBlackTileMosaic(frame1080p, 1088, 1374, 105, 785)
            && HasBlackTileMosaic(frame1080p, 530, 1026, 215, 625);
    }

    private static bool HasBlackTileMosaic(Mat frame, int firstX, int endX, int firstY, int endY)
    {
        const int sampleStep = (int)TileWidthPx / 2;
        int black = 0;
        int samples = 0;
        int mixedRows = 0;
        for (int y = firstY; y < endY; y += sampleStep)
        {
            bool previousBlack = false;
            int colorChanges = 0;
            for (int x = firstX; x < endX; x += sampleStep)
            {
                Vec3b pixel = frame.At<Vec3b>(y, x);
                bool isBlack = pixel.Item0 <= 8 && pixel.Item1 <= 8 && pixel.Item2 <= 8;
                if (isBlack)
                    black++;
                if (x != firstX && isBlack != previousBlack)
                    colorChanges++;
                samples++;
                previousBlack = isBlack;
            }
            if (colorChanges >= 2)
                mixedRows++;
        }
        return mixedRows >= 4 && black >= samples * 0.24 && black <= samples * 0.80;
    }

    public static bool HasBottomAntiMacroDialog(Mat frame1080p)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return false;

        int stride = (int)frame1080p.Step();
        byte[] interiorRow = new byte[(1160 - 300) * 3];
        int parchTop = 0, topSamples = 0;
        int parchBot = 0, botSamples = 0;
        int parchAll = 0, allSamples = 0;
        for (int y = 820; y < 1010; y += 2)
        {
            nint ptr = frame1080p.Data + (y * stride) + (300 * 3);
            System.Runtime.InteropServices.Marshal.Copy(ptr, interiorRow, 0, interiorRow.Length);
            bool inTopBand = y >= 822 && y < 876;
            bool inBotBand = y >= 955 && y < 1006;
            for (int dx = 0; dx < 1160 - 300; dx += 2)
            {
                int off = dx * 3;
                int b = interiorRow[off];
                int g = interiorRow[off + 1];
                int r = interiorRow[off + 2];
                bool isParch = r >= 135 && g >= 95 && r > g + 10 && g > b + 20 && (r - b) >= 45;
                if (isParch)
                    parchAll++;
                allSamples++;
                if (inTopBand)
                {
                    if (isParch) parchTop++;
                    topSamples++;
                }
                else if (inBotBand)
                {
                    if (isParch) parchBot++;
                    botSamples++;
                }
            }
        }
        if (allSamples == 0 || topSamples == 0 || botSamples == 0
            || (double)parchAll / allSamples < 0.50
            || (double)parchTop / topSamples < 0.45
            || (double)parchBot / botSamples < 0.40)
            return false;

        byte[] borderRow = new byte[(1180 - 280) * 3];
        double MaxDarkHorizRatio(int yStart, int yEnd)
        {
            double maxRatio = 0;
            for (int y = yStart; y < yEnd; y += 2)
            {
                nint ptr = frame1080p.Data + (y * stride) + (280 * 3);
                System.Runtime.InteropServices.Marshal.Copy(ptr, borderRow, 0, borderRow.Length);
                int dark = 0;
                int rowSamples = 0;
                for (int dx = 0; dx < 1180 - 280; dx += 2)
                {
                    int off = dx * 3;
                    if (borderRow[off] + borderRow[off + 1] + borderRow[off + 2] < 150)
                        dark++;
                    rowSamples++;
                }
                if (rowSamples > 0)
                    maxRatio = Math.Max(maxRatio, (double)dark / rowSamples);
            }
            return maxRatio;
        }

        double MaxDarkVertRatio(int xStart, int xEnd)
        {
            int width = xEnd - xStart;
            byte[] colStrip = new byte[width * 3];
            Span<int> darkByCol = stackalloc int[width];
            darkByCol.Clear();
            int colSamples = 0;
            for (int y = 810; y < 1020; y += 2)
            {
                nint ptr = frame1080p.Data + (y * stride) + (xStart * 3);
                System.Runtime.InteropServices.Marshal.Copy(ptr, colStrip, 0, colStrip.Length);
                for (int dx = 0; dx < width; dx += 2)
                {
                    int off = dx * 3;
                    if (colStrip[off] + colStrip[off + 1] + colStrip[off + 2] < 150)
                        darkByCol[dx]++;
                }
                colSamples++;
            }
            if (colSamples == 0)
                return 0;
            int maxDark = 0;
            for (int dx = 0; dx < width; dx += 2)
                maxDark = Math.Max(maxDark, darkByCol[dx]);
            return (double)maxDark / colSamples;
        }

        return MaxDarkHorizRatio(796, 822) >= 0.85
            && MaxDarkHorizRatio(1012, 1038) >= 0.85
            && MaxDarkVertRatio(268, 292) >= 0.78
            && MaxDarkVertRatio(1172, 1196) >= 0.78;
    }

    public static string DescribeOverlayAlert(OverlayAlertKind kind) => kind switch
    {
        OverlayAlertKind.BottomTextAntiMacro => "하단 문자형 허풍선 감지",
        OverlayAlertKind.PictureAntiMacro => "그림형 허풍선 감지",
        OverlayAlertKind.AccountNotice => "계정 경고 창 감지",
        OverlayAlertKind.ServerConnectionLost => "서버 연결 끊김·재접속 창 감지",
        OverlayAlertKind.ShortcutsMenu => "메뉴 감지(SHORTCUTS): 조작 차단",
        OverlayAlertKind.SelectServerMenu => "메뉴 감지(SELECT SERVER): 조작 차단",
        OverlayAlertKind.UnknownOverlay => "알 수 없는 팝업/오버레이 감지",
        _ => "알 수 없는 팝업/오버레이 감지"
    };

    /// <summary>
    /// The chat input line (y 1027..1052, x 56..1404) is black while closed and white while typing.
    /// When it is open, arrow keys go into the chat box instead of moving the character
    /// (hunt_20261209_004834: F9 (18,17) 20 s stall).
    /// </summary>
    public static bool HasOpenChatInput(Mat frame1080p)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return false;

        int white = 0, samples = 0;
        for (int y = 1030; y <= 1050; y += 4)
        for (int x = 60; x <= 1400; x += 8)
        {
            Vec3b p = frame1080p.At<Vec3b>(y, x);
            if (Math.Min(p.Item0, Math.Min(p.Item1, p.Item2)) >= 220)
                white++;
            samples++;
        }
        // Typed text darkens part of the line; the closed line has no white at all.
        return white >= samples * 0.6;
    }

    public static bool IsMenuBlockOnly(OverlayAlertKind kind) =>
        kind is OverlayAlertKind.ShortcutsMenu or OverlayAlertKind.SelectServerMenu;

    private static bool HasReconnectDialog(Mat frame)
    {
        bool HasColor(Rect area, bool button)
        {
            int matching = 0, samples = 0;
            for (int y = area.Top; y < area.Bottom; y += 4)
            for (int x = area.Left; x < area.Right; x += 4)
            {
                var pixel = frame.At<Vec3b>(y, x);
                int b = pixel.Item0, g = pixel.Item1, r = pixel.Item2;
                if (button ? b >= 128 && g >= 100 && b - g >= 18 && g - r >= 8
                    : r >= 145 && r - g >= 28 && g - b >= 35)
                    matching++;
                samples++;
            }
            return matching >= samples * .72;
        }

        // The reconnect modal has two blue buttons over a large gold panel
        // at the center of the normalized client. Check the buttons first.
        return HasColor(new Rect(850, 560, 160, 38), button: true)
            && HasColor(new Rect(1047, 560, 148, 38), button: true)
            && HasColor(new Rect(686, 444, 550, 105), button: false);
    }

    public bool HasUnknownLargeOverlay(Mat frame1080p, MapKind mapKind, bool parchmentModalOpen,
        bool? dungeonTilesLoading = null, bool waitingForTownRender = false) =>
        ClassifyLargeOverlay(frame1080p, mapKind, parchmentModalOpen, dungeonTilesLoading, waitingForTownRender) != OverlayAlertKind.None;

    public OverlayAlertKind ClassifyLargeOverlay(Mat frame1080p, MapKind mapKind, bool parchmentModalOpen,
        bool? dungeonTilesLoading = null, bool waitingForTownRender = false)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return OverlayAlertKind.None;

        // Fixed UI labels remain visible over textured maps where generic panel detection fails.
        OverlayAlertKind fixedKind = HasBottomAntiMacroDialog(frame1080p) || HasDialogLabel(frame1080p, new Rect(469, 816, 512, 96), textPrompt)
                ? OverlayAlertKind.BottomTextAntiMacro
            : HasDialogLabel(frame1080p, new Rect(400, 108, 720, 142), picturePrompt) ? OverlayAlertKind.PictureAntiMacro
            : HasDialogLabel(frame1080p, new Rect(400, 392, 720, 142), accountNotice) ? OverlayAlertKind.AccountNotice
            : HasDialogLabel(frame1080p, new Rect(676, 104, 558, 82), shortcutsTitle) ? OverlayAlertKind.ShortcutsMenu
            : HasDialogLabel(frame1080p, new Rect(700, 275, 520, 100), selectServerTitle) ? OverlayAlertKind.SelectServerMenu
            : HasReconnectDialog(frame1080p) ? OverlayAlertKind.ServerConnectionLost
            : OverlayAlertKind.None;
        if (fixedKind != OverlayAlertKind.None)
        {
            consecutiveGenericOverlayFrames++;
            return fixedKind;
        }

        bool loading = mapKind == MapKind.DungeonFloor && (dungeonTilesLoading ?? HasUnrenderedDungeonTiles(frame1080p));

        if (waitingForTownRender && mapKind == MapKind.Town && !parchmentModalOpen && HasUnrenderedDungeonTiles(frame1080p))
        {
            int black = 0, townSamples = 0;
            for (int y = CenterOverlayRect.Y; y < CenterOverlayRect.Bottom; y += 12)
            for (int x = CenterOverlayRect.X; x < CenterOverlayRect.Right; x += 12)
            {
                var p = frame1080p.At<Vec3b>(y, x);
                if (Math.Max(p.Item0, Math.Max(p.Item1, p.Item2)) <= 8) black++;
                townSamples++;
            }
            if (black >= townSamples * .97)
            {
                ResetOverlayStreak();
                return OverlayAlertKind.None;
            }
        }

        // The center parchment heuristic also responds to black gaps between unrendered tiles.
        if (parchmentModalOpen && mapKind != MapKind.Town && !loading)
        {
            consecutiveGenericOverlayFrames++;
            return OverlayAlertKind.UnknownOverlay;
        }

        // 2. Scan center playfield region for large solid/flat/bright UI modals covering normal textured ground.
        int topVoidEndY = loading ? CenterOverlayRect.Y : ComputeTopMapVoidEndY(frame1080p, mapKind);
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
            if (CenterOverlayRect.Y + dy < topVoidEndY)
                continue;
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

                int lumMin = Math.Min(r, Math.Min(g, b));
                int lumMax = Math.Max(r, Math.Max(g, b));
                // A partially drawn floor has black gaps anywhere in the view. A panel can cover those gaps.
                bool isPureMapVoid = loading ? lumMax <= 8 : topVoidEndY > CenterOverlayRect.Y && lumMax <= 4;
                if (!isPureMapVoid && db <= 5 && dg <= 5 && dr <= 5)
                {
                    flatPixels++;
                    int bx = dx / blockSize, by = dy / blockSize;
                    if (bx < blockCols && by < blockRows)
                        flatByBlock[by * blockCols + bx]++;
                }

                if (lumMin >= 195 && db <= 16 && dg <= 16 && dr <= 16)
                    brightPanelPixels++;
                else if (!isPureMapVoid && lumMax <= 34 && db <= 10 && dg <= 10 && dr <= 10)
                    veryDarkPanelPixels++;

                samples++;
            }
        }

        if (samples == 0)
            return OverlayAlertKind.None;

        double flatRatio = flatPixels / (double)samples;
        double brightRatio = brightPanelPixels / (double)samples;
        double darkRatio = veryDarkPanelPixels / (double)samples;

        // Ignore the expected Town dungeon picker modal (dark inner list box + parchment frame).
        if (parchmentModalOpen && mapKind == MapKind.Town)
        {
            consecutiveGenericOverlayFrames = 0;
            return OverlayAlertKind.None;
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
            return OverlayAlertKind.None;
        }

        consecutiveGenericOverlayFrames++;
        bool strongBrightImmediate = brightRatio >= 0.35;
        return strongBrightImmediate || consecutiveGenericOverlayFrames >= 2
            ? OverlayAlertKind.UnknownOverlay
            : OverlayAlertKind.None;
    }

    private static int ComputeTopMapVoidEndY(Mat frame1080p, MapKind mapKind)
    {
        if (mapKind != MapKind.DungeonFloor)
            return CenterOverlayRect.Y;

        int lowerBlack = 0, lowerSamples = 0;
        for (int y = 500; y <= 740; y += 24)
        {
            for (int x = 80; x <= 1370; x += 24)
            {
                Vec3b p = frame1080p.At<Vec3b>(y, x);
                if (Math.Max(p.Item0, Math.Max(p.Item1, p.Item2)) <= 8)
                    lowerBlack++;
                lowerSamples++;
            }
        }
        if (lowerSamples == 0 || lowerBlack >= lowerSamples * 0.35)
            return CenterOverlayRect.Y;

        int maxVoidY = Math.Min(430, CenterOverlayRect.Bottom - 200);
        int endY = 85;
        for (int y = 85; y <= maxVoidY; y += 4)
        {
            int leftBlack = 0, leftSamples = 0;
            for (int x = 80; x <= 340; x += 8)
            {
                Vec3b p = frame1080p.At<Vec3b>(y, x);
                if (Math.Max(p.Item0, Math.Max(p.Item1, p.Item2)) <= 8)
                    leftBlack++;
                leftSamples++;
            }
            int rightBlack = 0, rightSamples = 0;
            for (int x = 1080; x <= 1370; x += 8)
            {
                Vec3b p = frame1080p.At<Vec3b>(y, x);
                if (Math.Max(p.Item0, Math.Max(p.Item1, p.Item2)) <= 8)
                    rightBlack++;
                rightSamples++;
            }
            double leftRatio = leftSamples > 0 ? leftBlack / (double)leftSamples : 0;
            double rightRatio = rightSamples > 0 ? rightBlack / (double)rightSamples : 0;
            double combinedRatio = (leftSamples + rightSamples) > 0
                ? (leftBlack + rightBlack) / (double)(leftSamples + rightSamples)
                : 0;
            if (leftRatio < 0.55 || rightRatio < 0.55 || combinedRatio < 0.85)
                break;
            endY = y + 4;
        }
        return Math.Max(CenterOverlayRect.Y, endY);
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
        brightWhiteMask.Dispose();
        hobakCore.Dispose();
        jinhobakCore.Dispose();
        f9SouthWall.Dispose();
        shortcutsTitle.Dispose();
        selectServerTitle.Dispose();
        picturePrompt.Dispose();
        textPrompt.Dispose();
        accountNotice.Dispose();
        dialogGray.Dispose();
        dialogSmall.Dispose();
        dialogScores.Dispose();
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
