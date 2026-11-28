enum HotkeyEvent
{
    None,
    Started,
    Paused,
    Exit
}

sealed class HotkeyState
{
    private bool prevF11;
    private bool prevEnd;

    public bool Running { get; private set; }
    public bool ExitRequested { get; private set; }

    public HotkeyEvent Update(bool f11Down, bool endDown)
    {
        bool f11Edge = f11Down && !prevF11;
        bool endEdge = endDown && !prevEnd;
        prevF11 = f11Down;
        prevEnd = endDown;

        if (endEdge)
        {
            ExitRequested = true;
            Running = false;
            return HotkeyEvent.Exit;
        }

        if (f11Edge)
        {
            Running = !Running;
            return Running ? HotkeyEvent.Started : HotkeyEvent.Paused;
        }

        return HotkeyEvent.None;
    }

    public HotkeyEvent TriggerF11()
    {
        Running = !Running;
        return Running ? HotkeyEvent.Started : HotkeyEvent.Paused;
    }

    public HotkeyEvent TriggerExit()
    {
        ExitRequested = true;
        Running = false;
        return HotkeyEvent.Exit;
    }

    public void ForcePause() => Running = false;
}

sealed class HotkeyWatcher : IDisposable
{
    private const int VkEnd = 0x23;
    private const int VkF11 = 0x7A;
    private readonly Func<int, short> pollKey;
    private readonly CancellationTokenSource stopCts = new();
    private readonly Thread thread;
    private int pendingF11;
    private int pendingEnd;

    public HotkeyWatcher(Func<int, short> pollKey)
    {
        this.pollKey = pollKey;
        _ = pollKey(VkF11);
        _ = pollKey(VkEnd);
        thread = new Thread(WatchLoop)
        {
            IsBackground = true,
            Name = "HotkeyWatcher"
        };
        thread.Start();
    }

    public bool HasPending =>
        Volatile.Read(ref pendingEnd) != 0 || Volatile.Read(ref pendingF11) != 0;

    public HotkeyEvent Poll(HotkeyState state)
    {
        if (Interlocked.Exchange(ref pendingEnd, 0) != 0)
            return state.TriggerExit();
        if (Interlocked.Exchange(ref pendingF11, 0) != 0)
            return state.TriggerF11();
        return HotkeyEvent.None;
    }

    public void SleepInterruptible(int totalMs, CancellationToken token)
    {
        int remaining = totalMs;
        while (remaining > 0 && !token.IsCancellationRequested && !HasPending)
        {
            int slice = Math.Min(remaining, 15);
            Thread.Sleep(slice);
            remaining -= slice;
        }
    }

    private void WatchLoop()
    {
        bool prevF11 = (pollKey(VkF11) & 0x8000) != 0;
        bool prevEnd = (pollKey(VkEnd) & 0x8000) != 0;
        long lastF11Ms = 0;
        long lastEndMs = 0;

        while (!stopCts.IsCancellationRequested)
        {
            short sF11 = pollKey(VkF11);
            short sEnd = pollKey(VkEnd);
            bool f11Down = (sF11 & 0x8000) != 0;
            bool f11Tapped = (sF11 & 0x0001) != 0;
            bool endDown = (sEnd & 0x8000) != 0;
            bool endTapped = (sEnd & 0x0001) != 0;
            long nowMs = Environment.TickCount64;

            if (((f11Down && !prevF11) || (!prevF11 && f11Tapped)) && nowMs - lastF11Ms >= 250)
            {
                lastF11Ms = nowMs;
                Interlocked.Exchange(ref pendingF11, 1);
            }
            if (((endDown && !prevEnd) || (!prevEnd && endTapped)) && nowMs - lastEndMs >= 250)
            {
                lastEndMs = nowMs;
                Interlocked.Exchange(ref pendingEnd, 1);
            }

            prevF11 = f11Down;
            prevEnd = endDown;
            Thread.Sleep(15);
        }
    }

    public void Dispose()
    {
        stopCts.Cancel();
        if (thread.IsAlive)
            thread.Join(200);
        stopCts.Dispose();
    }
}
