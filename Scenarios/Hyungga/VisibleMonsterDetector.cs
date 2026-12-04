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
        var ghostBalloons = new HashSet<TilePos>();
        var eyeBalloons = new HashSet<TilePos>();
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
                        tiles.Add(tile);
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
        // A different species can occupy a speaker's last known tile after occlusion.
        ignoredTiles.ExceptWith(tiles);
        previousSpeakerTiles.ExceptWith(tiles);
        return tiles.ToList();
    }

    private static bool HasSpeechBalloon(Mat frame, int x, int footY)
    {
        // Reject the speaker, not other ghosts under the same wide caption. The
        // balloon has two bright borders 33–34 px apart and a tail over the sprite.
        bool checkLeft = x - 68 >= View.Left;
        bool checkRight = x + 68 < View.Right;
        if ((!checkLeft && !checkRight) || footY > View.Bottom + 30)
            return false;

        int firstTop = Math.Max(View.Top, footY - 164);
        int lastTop = Math.Min(View.Bottom - 41, footY - 125);
        for (int top = firstTop; top <= lastTop; top++)
        {
            if (!HasBrightBorder(frame, x, top, checkLeft, checkRight))
                continue;
            for (int bottom = top + 33; bottom <= top + 34; bottom++)
            {
                if (!HasBrightBorder(frame, x, bottom, checkLeft, checkRight))
                    continue;
                for (int dx = -12; dx <= 12; dx++)
                {
                    if (x + dx >= View.Left && x + dx < View.Right
                        && IsBorderPixel(frame.At<Vec3b>(bottom + 5, x + dx))
                        && IsBorderPixel(frame.At<Vec3b>(bottom + 6, x + dx)))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasBrightBorder(Mat frame, int x, int y, bool checkLeft, bool checkRight)
    {
        if ((checkLeft && !IsBorderPixel(frame.At<Vec3b>(y, x - 56)))
            || (checkRight && !IsBorderPixel(frame.At<Vec3b>(y, x + 56))))
            return false;
        int left = 0, right = 0;
        for (int dx = 8; dx <= 68; dx += 4)
        {
            if (checkLeft && IsBorderPixel(frame.At<Vec3b>(y, x - dx))) left++;
            if (checkRight && IsBorderPixel(frame.At<Vec3b>(y, x + dx))) right++;
        }
        return (!checkLeft || left >= 12) && (!checkRight || right >= 12);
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

