static class BundledFiles
{
    public static string TemplateDirectory { get; private set; } = "";

    public static void Prepare()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "Templates");
        if (!RunFiles.Portable && File.Exists(Path.Combine(beside, "hud", "digit-0.png")))
        {
            TemplateDirectory = beside;
            return;
        }

        var assembly = typeof(BundledFiles).Assembly;
        string cache = Path.Combine(Path.GetTempPath(), "HyunggaHunt", assembly.ManifestModule.ModuleVersionId.ToString("N"), "Templates");
        int extracted = 0;
        foreach (string name in assembly.GetManifestResourceNames())
        {
            const string prefix = "templates/";
            string normalized = name.Replace('\\', '/');
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !normalized.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relative = normalized[prefix.Length..];
            string destination = Path.Combine(cache, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(destination))
            {
                using Stream? source = assembly.GetManifestResourceStream(name);
                if (source is null)
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string staging = destination + "." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var target = File.Create(staging))
                        source.CopyTo(target);
                    File.Move(staging, destination);
                }
                catch (IOException) when (File.Exists(destination))
                {
                    // Another launch finished extracting this build's template first.
                }
                finally
                {
                    File.Delete(staging);
                }
            }
            extracted++;
        }

        if (extracted == 0 || !File.Exists(Path.Combine(cache, "hud", "digit-0.png")))
            throw new InvalidDataException("실행 파일 안에 HUD 템플릿(digit-0.png 등)이 없습니다.");

        TemplateDirectory = cache;
    }
}
