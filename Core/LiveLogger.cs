using System.Text;

sealed class LiveLogger : IDisposable
{
    private readonly StreamWriter? writer;
    private readonly object gate = new();

    public string LogPath { get; }

    public LiveLogger(string logPath)
    {
        LogPath = logPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 5 * 1024 * 1024)
            {
                string oldPath = logPath + ".old";
                File.Move(logPath, oldPath, overwrite: true);
            }
            writer = new StreamWriter(logPath, append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }
        catch
        {
            writer = null;
        }
    }

    public void Write(string line)
    {
        Console.WriteLine(line);
        WriteFile(line);
    }

    public void WriteError(string line)
    {
        Console.Error.WriteLine(line);
        WriteFile(line);
    }

    private void WriteFile(string line)
    {
        try
        {
            lock (gate)
                writer?.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}");
        }
        catch
        {
        }
    }

    public void Dispose() => writer?.Dispose();
}
