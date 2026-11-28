using System.Runtime.InteropServices;
using System.Text;
using OpenCvSharp;

static class WindowLocator
{
    public static readonly string[] DefaultKeywords = ["MapleStory Worlds", "신바람", "봉황", "바람"];

    public static void TryEnablePerMonitorDpiAwareness()
    {
        try
        {
            _ = SetProcessDpiAwarenessContext(new nint(-4));
        }
        catch
        {
        }
    }

    public static nint FindTargetWindow(string? titleFilter)
    {
        nint consoleWindow = GetConsoleWindow();
        uint currentPid = (uint)Environment.ProcessId;

        bool IsCandidate(nint hWnd, out string title)
        {
            title = "";
            if (hWnd == 0 || hWnd == consoleWindow || !IsWindowVisible(hWnd))
                return false;
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == currentPid)
                return false;
            title = GetWindowTitle(hWnd);
            return !string.IsNullOrWhiteSpace(title);
        }

        int MatchPriority(string title)
        {
            if (!string.IsNullOrWhiteSpace(titleFilter))
                return title.Contains(titleFilter, StringComparison.OrdinalIgnoreCase) ? 0 : -1;

            for (int i = 0; i < DefaultKeywords.Length; i++)
            {
                if (title.Contains(DefaultKeywords[i], StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        nint fg = GetForegroundWindow();
        if (IsCandidate(fg, out string fgTitle) && MatchPriority(fgTitle) >= 0)
            return fg;

        nint bestWindow = 0;
        int bestPriority = int.MaxValue;
        EnumWindows((hWnd, _) =>
        {
            if (!IsCandidate(hWnd, out string title))
                return true;

            int priority = MatchPriority(title);
            if (priority >= 0 && priority < bestPriority)
            {
                bestPriority = priority;
                bestWindow = hWnd;
                if (priority == 0)
                    return false;
            }
            return true;
        }, 0);
        return bestWindow;
    }

    public static bool TryGetClientScreenRect(nint hWnd, out int left, out int top, out int width, out int height)
    {
        left = 0;
        top = 0;
        width = 0;
        height = 0;
        if (hWnd == 0)
        {
            width = GetSystemMetrics(0);
            height = GetSystemMetrics(1);
            return width > 0 && height > 0;
        }
        if (!IsWindow(hWnd) || IsIconic(hWnd) || !GetClientRect(hWnd, out NativeRect rect))
            return false;
        var origin = new NativePoint(0, 0);
        if (!ClientToScreen(hWnd, ref origin))
            return false;
        left = origin.X;
        top = origin.Y;
        width = rect.Right - rect.Left;
        height = rect.Bottom - rect.Top;
        return width > 0 && height > 0;
    }

    public static string DescribeClientRect(nint hWnd)
    {
        if (hWnd == 0)
            return $"Screen {GetSystemMetrics(0)}x{GetSystemMetrics(1)}";
        if (!IsWindow(hWnd))
            return "(창 없음)";
        if (IsIconic(hWnd))
            return "(최소화됨)";
        if (!TryGetClientScreenRect(hWnd, out int left, out int top, out int width, out int height))
            return "(영역 조회 실패)";
        return $"({left},{top}) {width}x{height}";
    }

    public static string GetWindowTitle(nint hWnd)
    {
        int length = GetWindowTextLengthW(hWnd);
        if (length <= 0)
            return "";
        var sb = new StringBuilder(length + 1);
        _ = GetWindowTextW(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static Mat Normalize1080p(Mat raw, Mat buffer)
    {
        if (raw.Width == 1920 && raw.Height == 1080)
            return raw;
        Cv2.Resize(raw, buffer, new Size(1920, 1080));
        return buffer;
    }

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(nint value);

    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, StringBuilder buffer, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint hWnd, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}

sealed class WindowCapturer : IDisposable
{
    private const uint Srccopy = 0x00CC0020;
    private const uint DibRgbColors = 0;

    private readonly nint window;

    public WindowCapturer(nint window) => this.window = window;

    public bool TryCapture(Mat output)
    {
        if (!WindowLocator.TryGetClientScreenRect(window, out int srcX, out int srcY, out int width, out int height))
            return false;

        nint sourceDc = GetDC(0);
        if (sourceDc == 0)
            return false;

        nint memoryDc = 0;
        nint bitmap = 0;
        nint previous = 0;
        try
        {
            memoryDc = CreateCompatibleDC(sourceDc);
            if (memoryDc == 0)
                return false;

            bitmap = CreateCompatibleBitmap(sourceDc, width, height);
            if (bitmap == 0)
                return false;

            previous = SelectObject(memoryDc, bitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, sourceDc, srcX, srcY, Srccopy))
                return false;

            output.Create(height, width, MatType.CV_8UC3);
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 24,
                    Compression = 0
                }
            };
            int copied = GetDIBits(memoryDc, bitmap, 0, (uint)height, output.Data, ref info, DibRgbColors);
            return copied == height;
        }
        finally
        {
            if (previous != 0)
                SelectObject(memoryDc, previous);
            if (bitmap != 0)
                DeleteObject(bitmap);
            if (memoryDc != 0)
                DeleteDC(memoryDc);
            _ = ReleaseDC(0, sourceDc);
        }
    }

    public void Dispose()
    {
    }

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint destDc, int x, int y, int width, int height, nint srcDc, int srcX, int srcY, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, nint bits, ref BitmapInfo info, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }
}
