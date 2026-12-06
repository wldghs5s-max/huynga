using OpenCvSharp;

// 그림형 허풍선(다람쥐 야바위). 만리장성 봇과 같은 판독으로 도토리 다람쥐를 따라가 한 번 누른다.
// 확실한 자리가 없어도 섞임 8.5초 또는 판이 열린 지 20초가 지나면 마지막 자리를 누른다.
// 수리 창이 오른쪽 자리를 22초 넘게 가리면 가려지지 않은 1번 자리를 누른다.
// 클릭 뒤 2초가 지나도 판이 남아 있으면 같은 자리를 최대 두 번 더 누른다.
sealed class PicturePuzzleResponder : IDisposable
{
    private static readonly TimeSpan RepairGiveUp = TimeSpan.FromSeconds(22);
    private static readonly TimeSpan RetryGap = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UnseenLimit = TimeSpan.FromSeconds(1);

    private readonly SquirrelTracker tracker = new();
    private TimeSpan lastClickAt = TimeSpan.MinValue;
    private int lastX;
    private int lastY;
    private int retryClicks;
    private bool covered;
    private TimeSpan unseenSince = TimeSpan.MinValue;

    public bool WantsFastFrames => tracker.WantsFastFrames;

    public void Dispose() => tracker.Dispose();

    public TextPuzzleOutcome Tick(Mat frame, TimeSpan now, bool repairCovering, InputController input, Action<string> log)
    {
        tracker.Observe(frame, now, boardCovered: repairCovering && tracker.IsOpen);
        if (tracker.IsOpen && repairCovering)
            covered = true;
        else if (covered && tracker.IsOpen)
            covered = false;
        else if (!tracker.IsOpen)
            covered = false;

        if (tracker.JustOpened)
        {
            retryClicks = 0;
            lastClickAt = TimeSpan.MinValue;
            log("[다람쥐] 그림형 허풍선이 열렸습니다. 도토리 다람쥐를 따라갑니다.");
        }

        if (!tracker.IsOpen)
        {
            if (unseenSince == TimeSpan.MinValue)
                unseenSince = now;
            if (now - unseenSince >= UnseenLimit)
                return TextPuzzleOutcome.NeedUser;
            return TextPuzzleOutcome.Working;
        }
        unseenSince = TimeSpan.MinValue;

        input.BringGameToFront();
        if (tracker.TryGetClick(out int x, out int y, out string detail))
            Click(x, y, detail, now, input, log, fallback: false);
        else if (tracker.ClickCount == 0
            && (!repairCovering || now - tracker.OpenedAt >= RepairGiveUp)
            && TooLate(now, out string lateWhy)
            && tracker.TryGetFallbackClick(out int fx, out int fy, out string fallbackDetail, leftOnly: repairCovering))
        {
            Click(fx, fy, $"{lateWhy} 확실한 자리가 없어 마지막 클릭 | {fallbackDetail}", now, input, log, fallback: true);
        }

        if (tracker.IsOpen
            && tracker.ClickCount >= 1
            && retryClicks < 2
            && lastClickAt != TimeSpan.MinValue
            && now - lastClickAt >= RetryGap
            && !repairCovering)
        {
            lastClickAt = now;
            input.BringGameToFront();
            bool resent = input.ClickGamePoint(lastX, lastY);
            if (resent)
                retryClicks++;
            log($"[다람쥐] 클릭 뒤 2초가 지나도 판이 그대로라 같은 자리를 다시 누릅니다 ({lastX},{lastY}) | {(resent ? $"재클릭 {retryClicks}회" : "클릭이 나가지 않음")}");
        }

        return TextPuzzleOutcome.Working;
    }

    private void Click(int x, int y, string detail, TimeSpan now, InputController input, Action<string> log, bool fallback)
    {
        log($"[다람쥐] {(fallback ? "마지막 " : "")}클릭 ({x},{y}) | {detail}");
        if (!input.ClickGamePoint(x, y))
        {
            log($"[다람쥐] 클릭이 나가지 않았습니다(게임 창이 앞에 없거나 화면 밖). 다시 누릅니다. ({x},{y})");
            return;
        }
        tracker.ConfirmClick();
        lastClickAt = now;
        lastX = x;
        lastY = y;
    }

    private bool TooLate(TimeSpan now, out string why)
    {
        why = "";
        if (tracker.ShuffleStartedAt != TimeSpan.MinValue && now - tracker.ShuffleStartedAt >= TimeSpan.FromSeconds(8.5))
        {
            why = $"섞임 시작 {(now - tracker.ShuffleStartedAt).TotalSeconds:0.0}초가 지나도";
            return true;
        }
        if (now - tracker.OpenedAt >= TimeSpan.FromSeconds(20))
        {
            why = $"판이 열린 지 {(now - tracker.OpenedAt).TotalSeconds:0.0}초가 지나도";
            return true;
        }
        return false;
    }
}
