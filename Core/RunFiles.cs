using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

static class RunFiles
{
#if PORTABLE_SINGLE_FILE
    public const bool Portable = true;
#else
    public const bool Portable = false;
#endif

    public static string Root => Portable
        ? Path.Combine(AppContext.BaseDirectory, "HyunggaHunt-logs")
        : AppContext.BaseDirectory;
    public static string LogPath => Path.Combine(Root, "HyunggaHunt.log");
    public static string Recordings => Path.Combine(Root, "recordings");
    public static string Clips => Path.Combine(Root, "clips");

    public static StreamWriter OpenLaunchReport(string mode)
    {
        string directory = Path.Combine(Root, "runs");
        Directory.CreateDirectory(directory);
        string name = $"run_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Environment.ProcessId}.txt";
        string path = Path.Combine(directory, name);
        string? executable = Environment.ProcessPath;
        string hash = "unknown";
        if (executable is not null)
        {
            using var stream = File.OpenRead(executable);
            hash = Convert.ToHexString(SHA256.HashData(stream));
        }
        var info = new StringBuilder();
        info.AppendLine($"Started: {DateTimeOffset.Now:O}");
        info.AppendLine($"Mode: {mode}");
        info.AppendLine($"Version: {typeof(RunFiles).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
        info.AppendLine($"Executable: {Path.GetFileName(executable)}");
        info.AppendLine($"SHA256: {hash}");
        info.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        info.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
        File.WriteAllText(path, info.ToString(), new UTF8Encoding(false));
        return new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true };
    }
}
