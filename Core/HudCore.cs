using OpenCvSharp;

sealed class HudCore : IDisposable
{
    private static readonly Rect[] DigitSlots =
    [
        new(1660, 1034, 16, 16),
        new(1680, 1034, 16, 16),
        new(1700, 1034, 16, 16),
        new(1720, 1034, 16, 16),
        new(1765, 1034, 16, 16),
        new(1785, 1034, 16, 16),
        new(1805, 1034, 16, 16),
        new(1825, 1034, 16, 16)
    ];

    // Measured on 1920x1080 right-aligned vital bars: x=1663..1865 (w=203), HP y=913..927, MP y=944..955.
    // Gauges deplete left-to-right (filled bar hugs the right edge).
    private static readonly Rect HpBarRect = new(1663, 913, 203, 15);
    private static readonly Rect MpBarRect = new(1663, 944, 203, 12);
    private static readonly Rect CenterModalArea = new(600, 260, 580, 460);

    private readonly Mat gray = new();
    private readonly Mat score = new();
    private readonly Mat[] digits;
    private readonly byte[] barRowBuffer = new byte[220 * 3];
    private readonly byte[] modalRowBuffer = new byte[CenterModalArea.Width * 3];

    public string LastDiagnostic { get; private set; } = "";

    public HudCore()
    {
        string hudDir = Path.Combine(BundledFiles.TemplateDirectory, "hud");
        digits = new Mat[10];
        for (int i = 0; i < digits.Length; i++)
        {
            string path = Path.Combine(hudDir, $"digit-{i}.png");
            Mat img = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Grayscale);
            if (img.Empty() || img.Width != 16 || img.Height != 16)
            {
                img.Dispose();
                throw new InvalidDataException($"digit-{i}.png 템플릿을 읽을 수 없습니다.");
            }
            digits[i] = img;
        }
    }

    public bool TryReadCoordinate(Mat frame1080p, out int x, out int y)
    {
        x = 0;
        y = 0;
        LastDiagnostic = "";
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080)
        {
            LastDiagnostic = $"해상도불일치({frame1080p.Width}x{frame1080p.Height})";
            return false;
        }

        Cv2.CvtColor(frame1080p, gray, ColorConversionCodes.BGR2GRAY);
        int value = 0;
        for (int i = 0; i < DigitSlots.Length; i++)
        {
            if (i == 4)
                x = value;
            if (!TryDigit(DigitSlots[i], i, out int digit))
                return false;
            value = i == 4 ? digit : (value * 10) + digit;
        }
        y = value;
        return true;
    }

    public void ReadVitalRatios(Mat frame1080p, out double hpRatio, out double mpRatio)
    {
        hpRatio = 0;
        mpRatio = 0;
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return;

        hpRatio = MeasureBarRatio(frame1080p, HpBarRect, isHp: true);
        mpRatio = MeasureBarRatio(frame1080p, MpBarRect, isHp: false);
    }

    public bool HasCenterParchmentDialog(Mat frame1080p)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return false;

        int stride = (int)frame1080p.Step();
        int rowBytes = CenterModalArea.Width * 3;
        int parchCount = 0;
        int totalSamples = 0;

        for (int dy = 0; dy < CenterModalArea.Height; dy += 2)
        {
            nint rowPtr = frame1080p.Data + ((CenterModalArea.Y + dy) * stride) + (CenterModalArea.X * 3);
            System.Runtime.InteropServices.Marshal.Copy(rowPtr, modalRowBuffer, 0, rowBytes);
            for (int dx = 0; dx < CenterModalArea.Width; dx += 2)
            {
                int off = dx * 3;
                int b = modalRowBuffer[off];
                int g = modalRowBuffer[off + 1];
                int r = modalRowBuffer[off + 2];
                if (r >= 145 && g >= 95 && r > g + 15 && g > b + 20 && (r - b) >= 50)
                    parchCount++;
                totalSamples++;
            }
        }

        if (totalSamples == 0 || (double)parchCount / totalSamples < 0.25)
            return false;

        int titleXStart = 680;
        int titleWidth = 440;
        byte[] titleBuffer = new byte[titleWidth * 3];
        // The fixed play-time banner ends above the centered dialog title area.
        // A dialog title band is one unbroken dark run. Scattered dark pieces that only add up
        // (a pit, HP bars and a speech bubble, or black gaps of a half-drawn floor) are not a dialog
        // (hunt_20261209_190431 810536ms, hunt_20261209_193455 558365ms).
        for (int y = 174; y <= 360; y += 2)
        {
            nint rowPtr = frame1080p.Data + (y * stride) + (titleXStart * 3);
            System.Runtime.InteropServices.Marshal.Copy(rowPtr, titleBuffer, 0, titleBuffer.Length);
            int run = 0;
            int longestRun = 0;
            int samples = 0;
            for (int dx = 0; dx < titleWidth; dx += 2)
            {
                int off = dx * 3;
                int sum = titleBuffer[off] + titleBuffer[off + 1] + titleBuffer[off + 2];
                run = sum < 165 ? run + 1 : 0;
                longestRun = Math.Max(longestRun, run);
                samples++;
            }
            if (samples > 0 && (double)longestRun / samples >= 0.80)
                return true;
        }

        int innerXStart = 700;
        int innerWidth = 420;
        byte[] innerBuffer = new byte[innerWidth * 3];
        int innerDark = 0;
        int innerTotal = 0;
        for (int y = 380; y <= 620; y += 2)
        {
            nint rowPtr = frame1080p.Data + (y * stride) + (innerXStart * 3);
            System.Runtime.InteropServices.Marshal.Copy(rowPtr, innerBuffer, 0, innerBuffer.Length);
            for (int dx = 0; dx < innerWidth; dx += 2)
            {
                int off = dx * 3;
                int sum = innerBuffer[off] + innerBuffer[off + 1] + innerBuffer[off + 2];
                if (sum < 120)
                    innerDark++;
                innerTotal++;
            }
        }

        return innerTotal > 0 && (double)innerDark / innerTotal >= 0.45;
    }

    private double MeasureBarRatio(Mat frame1080p, Rect bar, bool isHp)
    {
        int stride = (int)frame1080p.Step();
        int rowBytes = bar.Width * 3;
        Span<int> colHits = stackalloc int[bar.Width];
        int totalHits = 0;

        for (int dy = 0; dy < bar.Height; dy++)
        {
            nint rowPtr = frame1080p.Data + ((bar.Y + dy) * stride) + (bar.X * 3);
            System.Runtime.InteropServices.Marshal.Copy(rowPtr, barRowBuffer, 0, rowBytes);
            for (int dx = 0; dx < bar.Width; dx++)
            {
                int off = dx * 3;
                int b = barRowBuffer[off];
                int g = barRowBuffer[off + 1];
                int r = barRowBuffer[off + 2];
                bool match = isHp
                    ? (r >= 120 && r > g + 45 && r > b + 45)
                    : (b >= 115 && b > r + 35 && b > g + 10);
                if (match)
                {
                    colHits[dx]++;
                    totalHits++;
                }
            }
        }

        if (totalHits < 15)
            return 0;

        int leftmostCol = -1;
        for (int dx = 0; dx < bar.Width; dx++)
        {
            if (colHits[dx] >= 2)
            {
                leftmostCol = dx;
                break;
            }
        }
        if (leftmostCol < 0)
            return 0;

        return Math.Clamp((bar.Width - leftmostCol) / (double)bar.Width, 0, 1);
    }

    private bool TryDigit(Rect area, int slotIndex, out int digit)
    {
        digit = 0;
        int x0 = Math.Max(0, area.X - 3);
        int y0 = Math.Max(0, area.Y - 3);
        int right = Math.Min(gray.Width, area.X + area.Width + 3);
        int bottom = Math.Min(gray.Height, area.Y + area.Height + 3);
        using var region = new Mat(gray, new Rect(x0, y0, right - x0, bottom - y0));

        int best = -1;
        double scoreBest = 0;
        double scoreSecond = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            Cv2.MatchTemplate(region, digits[i], score, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(score, out _, out double value);
            if (value > scoreBest)
            {
                scoreSecond = scoreBest;
                scoreBest = value;
                best = i;
            }
            else if (value > scoreSecond)
            {
                scoreSecond = value;
            }
        }

        if (best < 0 || (scoreBest < 0.75 && !(scoreBest >= 0.62 && scoreBest - scoreSecond >= 0.08)))
        {
            string diag = $"좌표{slotIndex}:{best}({scoreBest:0.00}/{scoreSecond:0.00})";
            LastDiagnostic = string.IsNullOrEmpty(LastDiagnostic) ? diag : $"{LastDiagnostic},{diag}";
            return false;
        }
        digit = best;
        return true;
    }

    public void Dispose()
    {
        gray.Dispose();
        score.Dispose();
        foreach (Mat d in digits)
            d.Dispose();
    }
}
