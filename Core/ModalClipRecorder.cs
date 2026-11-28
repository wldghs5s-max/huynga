using System.Collections.Concurrent;
using OpenCvSharp;

sealed class ModalClipRecorder : IDisposable
{
    private const double ClipFps = 6.0;
    private const long SampleIntervalMs = 166;
    private const int PreFramesMax = 12;   // ~2s before trigger
    private const int PostFramesMax = 24;  // ~4s after trigger
    private const int MaxSavedClips = 10;

    private readonly string clipsDirectory;
    private readonly Queue<Mat> rollingBuffer = new();
    private readonly BlockingCollection<ClipSaveJob> saveQueue = new(boundedCapacity: 4);
    private readonly Thread writerThread;
    private readonly object bufferLock = new();

    private long lastSampleMs = -SampleIntervalMs;
    private List<Mat>? activePostFrames;
    private string? activeReason;

    private sealed record ClipSaveJob(string FilePath, string Reason, List<Mat> Frames);

    public ModalClipRecorder(string clipsDirectory)
    {
        this.clipsDirectory = clipsDirectory;
        writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "ModalClipWriter"
        };
        writerThread.Start();
    }

    public string LastSavedClipPath { get; private set; } = "";
    public int SavedClipCount { get; private set; }

    public void PushFrame(Mat frame1080p, long elapsedMs)
    {
        if (frame1080p.Empty() || frame1080p.Width != 1920 || frame1080p.Height != 1080)
            return;

        if (elapsedMs - lastSampleMs < SampleIntervalMs)
            return;
        lastSampleMs = elapsedMs;

        Mat clone = frame1080p.Clone();
        ClipSaveJob? finishedJob = null;

        lock (bufferLock)
        {
            if (activePostFrames is not null)
            {
                activePostFrames.Add(clone);
                if (activePostFrames.Count >= PreFramesMax + PostFramesMax)
                    finishedJob = BuildJobLocked();
            }
            else
            {
                rollingBuffer.Enqueue(clone);
                while (rollingBuffer.Count > PreFramesMax)
                    rollingBuffer.Dequeue().Dispose();
            }
        }

        if (finishedJob is not null)
            EnqueueOrDispose(finishedJob);
    }

    public void TriggerSave(string reason)
    {
        lock (bufferLock)
        {
            if (activePostFrames is not null)
                return;

            var combined = new List<Mat>(PreFramesMax + PostFramesMax);
            while (rollingBuffer.Count > 0)
                combined.Add(rollingBuffer.Dequeue());
            activePostFrames = combined;
            activeReason = reason;
        }
    }

    public void FlushPending()
    {
        ClipSaveJob? job = null;
        lock (bufferLock)
        {
            if (activePostFrames is not null)
                job = BuildJobLocked();
        }
        if (job is not null)
            EnqueueOrDispose(job);
    }

    private ClipSaveJob BuildJobLocked()
    {
        List<Mat> frames = activePostFrames!;
        string reason = activeReason ?? "unknown";
        activePostFrames = null;
        activeReason = null;
        string name = $"popup_{DateTime.Now:yyyyMMdd_HHmmss_fff}.avi";
        return new ClipSaveJob(Path.Combine(clipsDirectory, name), reason, frames);
    }

    private void EnqueueOrDispose(ClipSaveJob job)
    {
        if (!saveQueue.TryAdd(job))
        {
            foreach (Mat m in job.Frames)
                m.Dispose();
        }
    }

    private void WriterLoop()
    {
        foreach (ClipSaveJob job in saveQueue.GetConsumingEnumerable())
        {
            try
            {
                if (job.Frames.Count == 0)
                    continue;

                Directory.CreateDirectory(clipsDirectory);
                using var writer = new VideoWriter(job.FilePath, FourCC.MJPG, ClipFps, new Size(1920, 1080));
                if (writer.IsOpened())
                {
                    foreach (Mat f in job.Frames)
                        writer.Write(f);
                    LastSavedClipPath = job.FilePath;
                    SavedClipCount++;
                }
                RotateOldClips();
            }
            catch
            {
            }
            finally
            {
                foreach (Mat f in job.Frames)
                    f.Dispose();
            }
        }
    }

    private void RotateOldClips()
    {
        try
        {
            var files = new DirectoryInfo(clipsDirectory)
                .GetFiles("popup_*.avi")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
            for (int i = MaxSavedClips; i < files.Length; i++)
                files[i].Delete();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        FlushPending();
        saveQueue.CompleteAdding();
        if (writerThread.IsAlive)
            writerThread.Join(3000);

        lock (bufferLock)
        {
            while (rollingBuffer.Count > 0)
                rollingBuffer.Dequeue().Dispose();
            if (activePostFrames is not null)
            {
                foreach (Mat f in activePostFrames)
                    f.Dispose();
                activePostFrames = null;
            }
        }
        saveQueue.Dispose();
    }
}
