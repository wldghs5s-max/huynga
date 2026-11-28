using OpenCvSharp;

// Positions refer to the floor beneath the sprite, not its face.
// The minimap can be closed throughout an entire live run.
sealed class VisibleMonsterDetector : IDisposable
{
    private sealed record Sprite(Mat Gray, Scalar Color, int FootOffset, double MinScore);
    private readonly List<Sprite> sprites = [];
    private readonly Mat small = new();
    private readonly Mat gray = new();
    private readonly Mat scores = new();
    private static readonly Rect View = new(36, 46, 1368, 788);

    public VisibleMonsterDetector()
    {
        foreach (var (name, offset) in new[] { ("ghost-front", 75), ("ghost-side", 74),
            ("ghost-back", 65), ("eye-front", 54), ("eye-back", 45), ("flame-front", 29),
            ("flame-back", 39), ("flame-side", 42) })
        {
            string file = Path.Combine(BundledFiles.TemplateDirectory, "monsters", name + ".png");
            using var raw = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Color);
            using var half = new Mat();
            Cv2.Resize(raw, half, new Size(), 0.5, 0.5, InterpolationFlags.Area);
            var tmpl = new Mat();
            Cv2.CvtColor(half, tmpl, ColorConversionCodes.BGR2GRAY);
            // The brown back pose has less detail than the eye or face. A lower score also matches door lintels.
            sprites.Add(new(tmpl, Cv2.Mean(half), offset, name == "eye-back" ? 0.96 : 0.82));
        }
    }

    public List<TilePos> Detect(Mat frame, Point foot, TilePos here, FloorSpec spec)
    {
        using var view = new Mat(frame, View);
        Cv2.Resize(view, small, new Size(), 0.5, 0.5, InterpolationFlags.Area);
        Cv2.Rectangle(small, new Rect(614, 0, 70, 58), Scalar.Black, -1);
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
        var tiles = new HashSet<TilePos>();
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
                if (Math.Abs(color.Val0 - sprite.Color.Val0) <= 38
                    && Math.Abs(color.Val1 - sprite.Color.Val1) <= 38
                    && Math.Abs(color.Val2 - sprite.Color.Val2) <= 38
                    && tile.X >= 0 && tile.Y >= 0 && tile.X <= spec.MaxX && tile.Y <= spec.MaxY)
                    tiles.Add(tile);
                Cv2.Rectangle(scores, new Point(point.X - 8, point.Y - 8),
                    new Point(point.X + 8, point.Y + 8), Scalar.All(-1), -1);
            }
        }
        return tiles.ToList();
    }

    public void Dispose()
    {
        foreach (Sprite sprite in sprites) sprite.Gray.Dispose();
        small.Dispose();
        gray.Dispose();
        scores.Dispose();
    }
}

