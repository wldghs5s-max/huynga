// Start and Stop are owned by the runner thread. Only the worker calls the audio API.
sealed class RepeatingAlert(Func<AlertPlayResult> play, TimeSpan silence) : IDisposable
{
    private CancellationTokenSource? cancellation;
    private Task? worker;

    public void Start(Action<AlertPlayResult> report)
    {
        if (worker is not null)
            return;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        worker = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                AlertPlayResult result;
                try { result = play(); }
                catch (Exception ex)
                {
                    result = new(false, false, 0, false, -1, false, ex.Message);
                }
                report(result);
                await Task.Delay(silence, token).ConfigureAwait(false);
            }
        });
    }

    public void Stop()
    {
        if (cancellation is null)
            return;
        cancellation.Cancel();
        try { worker!.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            cancellation.Dispose();
            cancellation = null;
            worker = null;
        }
    }

    public void Dispose() => Stop();
}
