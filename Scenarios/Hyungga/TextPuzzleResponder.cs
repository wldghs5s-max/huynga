using System.Diagnostics;
using OpenCvSharp;

enum TextPuzzleOutcome
{
    Idle,
    Working,
    NeedUser
}

// 하단 문자형 허풍선. 만리장성 봇과 같은 자리(1920×1080)를 읽고, 1·2회차는 답을 넣고 3회차는 사용자에게 넘긴다.
// 판 전체는 60초다. 15초까지 확정되지 않으면 그때의 답을 넣고, 38초·46초·52초에 맞춰 마감과 시도 횟수를 줄인다.
sealed class TextPuzzleResponder : IDisposable
{
    private static readonly TimeSpan RoundDeadline = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan EpisodeSoft = TimeSpan.FromSeconds(38);
    private static readonly TimeSpan EpisodeForce = TimeSpan.FromSeconds(46);
    private static readonly TimeSpan EpisodeOneTry = TimeSpan.FromSeconds(52);
    private static readonly TimeSpan EpisodeStale = TimeSpan.FromSeconds(70);

    private readonly CharacterPuzzleReader reader = new("live");
    private TimeSpan episodeStart = TimeSpan.MinValue;
    private int watchedAttempt;
    private string? deliverAnswer;
    private TimeSpan deliverAt = TimeSpan.MinValue;
    private int deliverAttempt;
    private int deliverSends;
    private bool deliverAccepted;

    public void Dispose() => reader.Dispose();

    public TextPuzzleOutcome Tick(Mat frame, TimeSpan now, InputController input, Func<Mat?> recapture, Action<string> log)
    {
        if (episodeStart != TimeSpan.MinValue && now - episodeStart > EpisodeStale && !reader.PanelVisible(frame))
            episodeStart = TimeSpan.MinValue;

        bool wasOpen = reader.IsOpen;
        reader.Observe(frame, now);
        if (!reader.IsOpen)
        {
            if (wasOpen)
            {
                ClearDelivery();
                episodeStart = TimeSpan.MinValue;
                watchedAttempt = 0;
            }
            return TextPuzzleOutcome.Idle;
        }

        if (episodeStart == TimeSpan.MinValue)
            episodeStart = reader.OpenedAt;
        if (reader.OpenAttempt != watchedAttempt)
        {
            watchedAttempt = reader.OpenAttempt;
            ClearDelivery();
            log($"[허풍선] {reader.OpenAttempt}회차 | 이전 글자는 사용하지 않음");
        }

        TimeSpan episodeAge = now - episodeStart;
        TimeSpan puzzleAge = now - reader.OpenedAt;
        bool episodeForce = episodeAge >= EpisodeForce;
        bool roundLate = puzzleAge >= RoundDeadline
            || (episodeAge >= EpisodeSoft && puzzleAge >= TimeSpan.FromSeconds(4))
            || episodeForce;
        int tries = episodeAge >= EpisodeOneTry ? 1 : episodeAge >= EpisodeForce ? 2 : 3;
        string lateLabel = puzzleAge >= RoundDeadline
            ? $"{RoundDeadline.TotalSeconds:0}초 마감"
            : $"판 {episodeAge.TotalSeconds:0}초 비상 마감";

        if (deliverSends == 0)
        {
            if (!TryPickAnswer(now, roundLate, lateLabel, out string answer, out string kind, out string detail))
                return TextPuzzleOutcome.Working;
            log($"[허풍선] {reader.OpenAttempt}회차 {kind} {answer} | 판독 {puzzleAge.TotalSeconds:0.0}초 | 판 {episodeAge.TotalSeconds:0}초 | {detail}");
            Send(answer, wholeWord: false, tries, now, input, recapture, log);
            return TextPuzzleOutcome.Working;
        }

        TimeSpan wait = deliverAccepted ? TimeSpan.FromSeconds(6) : TimeSpan.FromSeconds(1);
        if (reader.OpenAttempt == deliverAttempt && now - deliverAt >= wait && deliverAnswer is not null)
        {
            string again = reader.TryCurrentAnswer(now, out string latest, out _) ? latest : deliverAnswer;
            log($"[허풍선] {reader.OpenAttempt}회차 {deliverSends + 1}번째 제출 | {again}");
            Send(again, wholeWord: deliverSends >= 1, tries, now, input, recapture, log);
            if (deliverSends >= 4 && !deliverAccepted)
            {
                log("[허풍선] 네 번 넣어도 판이 받지 않습니다. 멈추고 알람을 울립니다.");
                return TextPuzzleOutcome.NeedUser;
            }
        }
        return TextPuzzleOutcome.Working;
    }

    private bool TryPickAnswer(TimeSpan now, bool roundLate, string lateLabel, out string answer, out string kind, out string detail)
    {
        answer = "";
        kind = "";
        detail = "";
        if (reader.TryCommittedAnswer(now, out string committed, out string committedDetail))
        {
            answer = committed;
            kind = "입력";
            detail = committedDetail;
            return true;
        }
        if (!roundLate)
            return false;
        if (reader.TryCurrentAnswer(now, out string current, out string currentDetail))
        {
            answer = current;
            kind = $"{lateLabel} 입력";
            detail = currentDetail;
            return true;
        }
        if (reader.TryBestGuess(out string best, out string bestDetail))
        {
            answer = best;
            kind = $"{lateLabel}, 확정 전 입력";
            detail = "확정 전 | " + bestDetail;
            return true;
        }
        answer = reader.FallbackAnswer(out detail);
        kind = $"{lateLabel}, 판독 부족 채운 답 입력";
        return true;
    }

    private void Send(string answer, bool wholeWord, int maxTries, TimeSpan now, InputController input, Func<Mat?> recapture, Action<string> log)
    {
        deliverAnswer = answer;
        deliverAttempt = reader.OpenAttempt;
        deliverSends++;
        deliverAccepted = false;
        var spent = Stopwatch.StartNew();
        try
        {
        input.BringGameToFront();
        int expected = answer.Count(c => c is >= '\uAC00' and <= '\uD7A3');
        int limit = Math.Clamp(maxTries, 1, 3);
        for (int i = 0; i < limit; i++)
        {
            int round = i + 1;
            bool last = i == limit - 1;
            if (!input.TypePuzzleText(answer, wholeWord, out string ime))
            {
                log($"[허풍선] {round}번째 입력을 하지 못했습니다. {ime}");
                input.BringGameToFront();
                continue;
            }
            int cells = ReadCells(recapture());
            if (cells != expected && !last)
            {
                log($"[허풍선] {round}번째 입력 뒤 입력칸 {cells}/{expected}칸. 비우고 다시 넣습니다. {ime}");
                input.ClearPuzzleField();
                continue;
            }
            if (cells < 0)
            {
                log($"[허풍선] {round}번째 입력 뒤 칸 수를 읽지 못해 확인을 누르지 않습니다.");
                break;
            }
            if (cells != expected)
                log($"[허풍선] {round}번째 입력칸 {cells}/{expected}칸에서 확인을 누릅니다. {ime}");
            if (!input.ClickPuzzleOk())
            {
                log("[허풍선] 확인 버튼이 나가지 않았습니다.");
                continue;
            }
            Thread.Sleep(350);
            Mat? after = recapture();
            if (after is not null && !reader.PanelVisible(after))
            {
                deliverAccepted = true;
                log("[허풍선] 확인 뒤 판이 닫혔습니다.");
                return;
            }
            int left = after is null ? -1 : PuzzleField.CountCells(after);
            if (left == 0)
            {
                deliverAccepted = true;
                log("[허풍선] 확인 뒤 입력칸이 비었습니다.");
                return;
            }
            input.PressPuzzleReturn();
            Thread.Sleep(350);
            Mat? entered = recapture();
            if (entered is not null && !reader.PanelVisible(entered))
            {
                deliverAccepted = true;
                log("[허풍선] Enter 뒤 판이 닫혔습니다.");
                return;
            }
            log($"[허풍선] {round}번째 확인이 받아지지 않았습니다. 칸 {left}.");
            break;
        }

        if (wholeWord && !input.ClickPuzzleRetry())
            log("[허풍선] 다시하기 버튼이 나가지 않았습니다.");
        }
        finally
        {
            // 입력에 걸린 시간 뒤에 다음 제출을 센다. 시작 시각으로 재면 입력이 끝난 직후 바로 다시 넣는다.
            deliverAt = now + spent.Elapsed;
        }
    }

    private static int ReadCells(Mat? frame) =>
        frame is null || frame.Empty() ? -1 : PuzzleField.CountCells(frame);

    private void ClearDelivery()
    {
        deliverAnswer = null;
        deliverSends = 0;
        deliverAccepted = false;
        deliverAt = TimeSpan.MinValue;
    }
}
