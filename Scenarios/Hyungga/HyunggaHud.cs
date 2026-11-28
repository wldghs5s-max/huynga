using OpenCvSharp;

enum MapKind
{
    Unknown,
    Town,
    DungeonFloor
}

readonly record struct MapLocation(MapKind Kind, int Floor = 0, double Confidence = 0)
{
    public override string ToString() => Kind switch
    {
        MapKind.Town => $"동부여성({Confidence:0.00})",
        MapKind.DungeonFloor => $"흉가{Floor}굴({Confidence:0.00})",
        _ => "알수없음"
    };
}

readonly record struct DungeonRowScan(int RowIndex, bool HasText, bool IsEmpty, double EmptyScore, double OccupiedScore, ClickTarget ClickTarget);

sealed class HyunggaHud : IDisposable
{
    private static readonly Rect TitleBannerRect = new(650, 4, 200, 22);
    private const int ModalListX = 605;
    private const int ModalListWidth = 555;
    private const int ModalFirstRowY = 408;
    private const int ModalRowStride = 27;
    private const int ModalRowHeight = 32;
    private const int ModalMaxRows = 9;

    public static readonly ClickTarget ScrollDownClick = new(1278, 718);
    public static readonly ClickTarget ModalOkClick = new(685, 742);

    private readonly Mat titleTown;
    private readonly Mat titleHyungga;
    private readonly Mat[] floorDigits;
    private readonly Mat modalEmpty;
    private readonly Mat modalOccupied;

    private readonly Mat titleBgr = new();
    private readonly Mat titleGray = new();
    private readonly Mat titleBin = new();
    private readonly Mat scoreBuf = new();
    private readonly byte[] modalRowBuf = new byte[ModalListWidth * 3];

    public HyunggaHud()
    {
        string dir = Path.Combine(BundledFiles.TemplateDirectory, "hyungga");
        titleTown = LoadTpl(Path.Combine(dir, "title-town.png"));
        titleHyungga = LoadTpl(Path.Combine(dir, "title-hyungga.png"));
        modalEmpty = LoadTpl(Path.Combine(dir, "modal-empty.png"));
        modalOccupied = LoadTpl(Path.Combine(dir, "modal-occupied.png"));

        floorDigits = new Mat[HyunggaMaps.MaxFloor];
        for (int i = 0; i < floorDigits.Length; i++)
            floorDigits[i] = LoadTpl(Path.Combine(dir, $"floor-{i + 1}.png"));
    }

    public MapLocation ReadMapLocation(Mat frame1080p)
    {
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return new MapLocation(MapKind.Unknown);

        using var roi = new Mat(frame1080p, TitleBannerRect);
        roi.CopyTo(titleBgr);
        Cv2.CvtColor(titleBgr, titleGray, ColorConversionCodes.BGR2GRAY);
        Cv2.Threshold(titleGray, titleBin, 145, 255, ThresholdTypes.Binary);

        Cv2.MatchTemplate(titleBin, titleTown, scoreBuf, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scoreBuf, out _, out double townScore);

        Cv2.MatchTemplate(titleBin, titleHyungga, scoreBuf, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scoreBuf, out _, out double hgScore, out _, out Point hgLoc);

        if (townScore >= 0.72 && townScore > hgScore + 0.08)
            return new MapLocation(MapKind.Town, 0, townScore);

        // Resampling a small game window softens the title strokes. Recheck a
        // near-match for town at a lower binarization level, with the same margin.
        if (townScore >= 0.60 && townScore > hgScore + 0.08)
        {
            Cv2.Threshold(titleGray, titleBin, 125, 255, ThresholdTypes.Binary);
            Cv2.MatchTemplate(titleBin, titleTown, scoreBuf, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scoreBuf, out _, out double softTown);
            Cv2.MatchTemplate(titleBin, titleHyungga, scoreBuf, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scoreBuf, out _, out double softDungeon);
            if (softTown >= 0.72 && softTown > softDungeon + 0.08)
                return new MapLocation(MapKind.Town, 0, softTown);
            Cv2.Threshold(titleGray, titleBin, 145, 255, ThresholdTypes.Binary);
        }

        if (hgScore >= 0.68)
        {
            int rx = Math.Max(0, hgLoc.X + titleHyungga.Width - 2);
            int rw = Math.Min(titleBin.Width - rx, 36);
            if (rw >= 12)
            {
                using var digitArea = new Mat(titleBin, new Rect(rx, 0, rw, titleBin.Height));
                int bestFloor = 0;
                double bestScore = 0;
                double score10 = 0;

                for (int fl = 1; fl <= HyunggaMaps.MaxFloor; fl++)
                {
                    Mat tpl = floorDigits[fl - 1];
                    if (digitArea.Width < tpl.Width || digitArea.Height < tpl.Height)
                        continue;

                    Cv2.MatchTemplate(digitArea, tpl, scoreBuf, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(scoreBuf, out _, out double sc);
                    if (fl == 10)
                        score10 = sc;
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestFloor = fl;
                    }
                }

                if (score10 >= 0.76)
                    return new MapLocation(MapKind.DungeonFloor, 10, Math.Min(hgScore, score10));

                if (bestFloor > 0 && bestScore >= 0.65)
                    return new MapLocation(MapKind.DungeonFloor, bestFloor, Math.Min(hgScore, bestScore));
            }
        }

        return new MapLocation(MapKind.Unknown);
    }

    public List<DungeonRowScan> ScanDungeonModalRows(Mat frame1080p)
    {
        var results = new List<DungeonRowScan>(ModalMaxRows);
        if (frame1080p.Width != 1920 || frame1080p.Height != 1080 || frame1080p.Type() != MatType.CV_8UC3)
            return results;

        int stride = (int)frame1080p.Step();
        int rowBytes = ModalListWidth * 3;
        using var rowBin = new Mat(ModalRowHeight, ModalListWidth, MatType.CV_8UC1);
        byte[] binRow = new byte[ModalListWidth];

        for (int k = 0; k < ModalMaxRows; k++)
        {
            int y0 = ModalFirstRowY + (k * ModalRowStride);
            if (y0 + ModalRowHeight > frame1080p.Height)
                break;

            int creamPixels = 0;
            for (int dy = 0; dy < ModalRowHeight; dy++)
            {
                nint ptr = frame1080p.Data + ((y0 + dy) * stride) + (ModalListX * 3);
                System.Runtime.InteropServices.Marshal.Copy(ptr, modalRowBuf, 0, rowBytes);
                for (int dx = 0; dx < ModalListWidth; dx++)
                {
                    int off = dx * 3;
                    if (modalRowBuf[off + 2] > 135 && modalRowBuf[off + 1] > 125 && modalRowBuf[off] > 70)
                        creamPixels++;
                }
            }

            bool highlighted = creamPixels > (ModalRowHeight * ModalListWidth * 0.35);
            int textPixels = 0;
            for (int dy = 0; dy < ModalRowHeight; dy++)
            {
                nint ptr = frame1080p.Data + ((y0 + dy) * stride) + (ModalListX * 3);
                System.Runtime.InteropServices.Marshal.Copy(ptr, modalRowBuf, 0, rowBytes);
                for (int dx = 0; dx < ModalListWidth; dx++)
                {
                    int off = dx * 3;
                    int b = modalRowBuf[off];
                    int g = modalRowBuf[off + 1];
                    int r = modalRowBuf[off + 2];
                    bool lit = highlighted
                        ? (r < 135 && g < 135 && b < 135)
                        : (r > 135 && g > 125 && b > 70);
                    binRow[dx] = lit ? (byte)255 : (byte)0;
                    if (lit)
                        textPixels++;
                }
                System.Runtime.InteropServices.Marshal.Copy(binRow, 0, rowBin.Data + (dy * (int)rowBin.Step()), ModalListWidth);
            }

            if (textPixels < 40)
            {
                results.Add(new DungeonRowScan(k, false, false, 0, 0, new ClickTarget(980, 424 + (k * ModalRowStride), DoubleClick: true)));
                continue;
            }

            Cv2.MatchTemplate(rowBin, modalEmpty, scoreBuf, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scoreBuf, out _, out double emptyScore);

            Cv2.MatchTemplate(rowBin, modalOccupied, scoreBuf, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scoreBuf, out _, out double occScore);

            // Strict anti-KS rule: require strong "(비었음)" confidence AND clear margin over "(점유중".
            double minEmpty = highlighted ? 0.70 : 0.78;
            bool isEmpty = emptyScore >= minEmpty && occScore < 0.65 && emptyScore > occScore + 0.22;
            results.Add(new DungeonRowScan(k, true, isEmpty, emptyScore, occScore, new ClickTarget(980, 424 + (k * ModalRowStride), DoubleClick: true)));
        }

        return results;
    }

    public ClickTarget? TryFindEmptyDungeonRow(Mat frame1080p, out string summary)
    {
        List<DungeonRowScan> rows = ScanDungeonModalRows(frame1080p);
        var parts = new List<string>();
        ClickTarget? firstEmpty = null;
        foreach (DungeonRowScan row in rows)
        {
            if (!row.HasText)
                continue;
            parts.Add($"r{row.RowIndex}:{(row.IsEmpty ? "비었음" : "점유/불명")}({row.EmptyScore:0.00}/{row.OccupiedScore:0.00})");
            if (row.IsEmpty && firstEmpty is null)
                firstEmpty = row.ClickTarget;
        }
        summary = parts.Count == 0 ? "목록없음" : string.Join(", ", parts);
        return firstEmpty;
    }

    private static Mat LoadTpl(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"흉가 템플릿을 찾을 수 없습니다: {path}");
        Mat img = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Grayscale);
        if (img.Empty())
            throw new InvalidDataException($"흉가 템플릿 로드 실패: {path}");
        return img;
    }

    public void Dispose()
    {
        titleTown.Dispose();
        titleHyungga.Dispose();
        foreach (Mat m in floorDigits)
            m.Dispose();
        modalEmpty.Dispose();
        modalOccupied.Dispose();
        titleBgr.Dispose();
        titleGray.Dispose();
        titleBin.Dispose();
        scoreBuf.Dispose();
    }
}
