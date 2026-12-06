using System.Runtime.InteropServices;

enum GameKey
{
    Up,
    Down,
    Left,
    Right,
    Enter,
    Escape,
    Backspace,
    Space,
    Tab,
    Comma,
    RightControl,
    Digit0,
    Digit1,
    Digit2,
    Digit3,
    Digit4,
    Digit5,
    Digit6,
    Digit7,
    Digit8,
    Digit9,
    Delete,
    Numpad8,
    NumpadDivide
}

readonly record struct ClickTarget(int X, int Y, bool DoubleClick = false);

sealed class InputController : IDisposable
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFExtendedKey = 0x0001;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;

    private readonly nint targetWindow;
    private readonly bool dryRun;
    private long lastHoldRefreshMs;

    public InputController(nint targetWindow = 0, bool dryRun = false)
    {
        this.targetWindow = targetWindow;
        this.dryRun = dryRun;
    }

    public GameKey? ActiveHold { get; private set; }

    public bool ApplyMove(GameKey? hold, GameKey? tap = null, ClickTarget? click = null, int tapDurationMs = 30,
        GameKey? accompanyingTap = null, Func<bool>? interrupted = null)
    {
        if (!OperatingSystem.IsWindows() || dryRun)
        {
            ActiveHold = hold;
            return false;
        }

        if (targetWindow != 0 && GetForegroundWindow() != targetWindow)
        {
            ReleaseAll();
            return false;
        }

        if (click is ClickTarget target)
        {
            ReleaseAll();
            PerformClick(target);
            if (tap is not null)
                Thread.Sleep(110);
        }

        if (tap is GameKey direction && accompanyingTap is GameKey pickup)
        {
            if (ActiveHold != direction)
                ReleaseAll();

            // Keep an existing hold in the same direction continuous through the last step.
            try
            {
                return SendPickupStep(direction, pickup, tapDurationMs,
                    (key, up) => (up || (interrupted?.Invoke() != true
                        && (targetWindow == 0 || GetForegroundWindow() == targetWindow)))
                        && SendCheckedKey(key, up), Thread.Sleep);
            }
            finally
            {
                ActiveHold = null;
            }
        }

        long nowMs = Environment.TickCount64;
        bool releasedHold = false;
        if (ActiveHold != hold)
        {
            GameKey? previous = ActiveHold;
            if (previous is GameKey prevKey)
            {
                SendKey(prevKey, keyUp: true);
                releasedHold = true;
            }
            ActiveHold = hold;
            if (hold is GameKey next)
            {
                if (previous is not null)
                    Thread.Sleep(15);
                SendKey(next, keyUp: false);
                lastHoldRefreshMs = nowMs;
            }
        }
        else if (hold is GameKey kept && nowMs - lastHoldRefreshMs >= 80)
        {
            SendKey(kept, keyUp: false);
            lastHoldRefreshMs = nowMs;
        }

        if (tap is GameKey tapKey)
        {
            if (releasedHold && hold is null)
                Thread.Sleep(20);
            Tap(tapKey, tapDurationMs);
        }
        return true;
    }

    public void ReleaseAll()
    {
        if (ActiveHold is not GameKey held)
            return;

        if (OperatingSystem.IsWindows() && !dryRun)
            SendKey(held, keyUp: true);
        ActiveHold = null;
    }

    public void Tap(GameKey key, int durationMs = 30)
    {
        if (!OperatingSystem.IsWindows() || dryRun)
            return;
        SendKey(key, keyUp: false);
        Thread.Sleep(Math.Clamp(durationMs, 15, 200));
        SendKey(key, keyUp: true);
    }

    private static readonly GameKey[] CombatSequence =
        [GameKey.Digit3, GameKey.Delete, GameKey.Digit3, GameKey.Numpad8, GameKey.Digit3, GameKey.NumpadDivide, GameKey.Digit3];
    private CancellationTokenSource? combatStop;
    private Thread? combatWorker;

    public void StartCombatRepeat(Func<bool> interrupted)
    {
        if (combatWorker is not null || dryRun || !OperatingSystem.IsWindows())
            return;

        combatStop = new CancellationTokenSource();
        CancellationToken token = combatStop.Token;
        combatWorker = new Thread(() =>
        {
            int index = 0;
            while (!token.IsCancellationRequested)
            {
                if (interrupted() || (targetWindow != 0 && GetForegroundWindow() != targetWindow))
                {
                    token.WaitHandle.WaitOne(21);
                    continue;
                }
                GameKey key = CombatSequence[index];
                bool pressed = SendCheckedKey(key, keyUp: false);
                try { token.WaitHandle.WaitOne(15); }
                finally
                {
                    if (pressed) SendKey(key, keyUp: true);
                }
                index = (index + 1) % CombatSequence.Length;
                token.WaitHandle.WaitOne(6);
            }
        }) { IsBackground = true, Name = "Combat key repeat" };
        combatWorker.Start();
    }

    public void StopCombatRepeat()
    {
        if (combatStop is null)
            return;

        combatStop.Cancel();
        combatWorker!.Join();
        combatStop.Dispose();
        combatStop = null;
        combatWorker = null;
    }

    public void Dispose()
    {
        StopCombatRepeat();
        ReleaseAll();
    }

    internal static bool SendPickupStep(GameKey direction, GameKey pickup, int durationMs,
        Func<GameKey, bool, bool> send, Action<int> wait)
    {
        bool TapAndRelease(GameKey key, int milliseconds)
        {
            if (!send(key, false))
                return false;
            bool released;
            try { wait(milliseconds); }
            finally { released = send(key, true); }
            return released;
        }

        try
        {
            if (!TapAndRelease(pickup, 15) || !TapAndRelease(direction, Math.Clamp(durationMs, 15, 100)))
                return false;
            // Leave time for the one-tile move to settle without waiting for another HUD frame.
            wait(140);
            return TapAndRelease(pickup, 15);
        }
        finally
        {
            // The direction may already have been held before this sequence.
            send(direction, true);
        }
    }

    private void PerformClick(ClickTarget click)
    {
        if (!WindowLocator.TryGetClientScreenRect(targetWindow, out int left, out int top, out int width, out int height))
            return;

        int screenX = left + (int)Math.Round(click.X * (width / 1920.0));
        int screenY = top + (int)Math.Round(click.Y * (height / 1080.0));
        SetCursorPos(screenX, screenY);
        Thread.Sleep(20);
        SendMouseClick();
        if (click.DoubleClick)
        {
            Thread.Sleep(70);
            SendMouseClick();
        }
    }

    private static void SendKey(GameKey key, bool keyUp) =>
        _ = SendCheckedKey(key, keyUp);

    private static bool SendCheckedKey(GameKey key, bool keyUp) =>
        SendInput(1, [KeyInput(key, keyUp)], Marshal.SizeOf<NativeInput>()) == 1;

    private static NativeInput KeyInput(GameKey key, bool keyUp)
    {
        ushort vk = VirtualKey(key);
        ushort scan = (ushort)MapVirtualKey(vk, 0);
        uint flags = (IsExtended(key) ? KeyEventFExtendedKey : 0u) | (keyUp ? KeyEventFKeyUp : 0u);
        return new NativeInput
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = vk,
                    ScanCode = scan,
                    Flags = flags
                }
            }
        };
    }

    private static void SendMouseClick()
    {
        var inputs = new[]
        {
            new NativeInput { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Flags = MouseEventFLeftDown } } },
            new NativeInput { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Flags = MouseEventFLeftUp } } }
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeInput>());
    }

    private static ushort VirtualKey(GameKey key) => key switch
    {
        GameKey.Up => 0x26,
        GameKey.Down => 0x28,
        GameKey.Left => 0x25,
        GameKey.Right => 0x27,
        GameKey.Enter => 0x0D,
        GameKey.Escape => 0x1B,
        GameKey.Backspace => 0x08,
        GameKey.Space => 0x20,
        GameKey.Tab => 0x09,
        GameKey.Comma => 0xBC,
        GameKey.RightControl => 0xA3,
        GameKey.Digit0 => 0x30,
        GameKey.Digit1 => 0x31,
        GameKey.Digit2 => 0x32,
        GameKey.Digit3 => 0x33,
        GameKey.Digit4 => 0x34,
        GameKey.Digit5 => 0x35,
        GameKey.Digit6 => 0x36,
        GameKey.Digit7 => 0x37,
        GameKey.Digit8 => 0x38,
        GameKey.Digit9 => 0x39,
        GameKey.Delete => 0x2E,
        GameKey.Numpad8 => 0x68,
        GameKey.NumpadDivide => 0x6F,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "지원하지 않는 키입니다.")
    };

    private static bool IsExtended(GameKey key) =>
        key is GameKey.Up or GameKey.Down or GameKey.Left or GameKey.Right or GameKey.RightControl or GameKey.Delete or GameKey.NumpadDivide;

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, NativeInput[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Msg;
        public ushort ParamL;
        public ushort ParamH;
    }
}
