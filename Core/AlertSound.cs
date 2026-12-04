using System.Runtime.InteropServices;

readonly record struct AlertPlayResult(
    bool Success,
    bool EndpointVolumeUpdated,
    uint WaveOutResult,
    bool PlaySoundReturned,
    int LastWin32Error,
    bool FallbackBeepUsed,
    string Summary);

static class AlertSound
{
    private static readonly byte[] AlarmWav = BuildAlarm();
    private static readonly object Gate = new();

    public static string EnableLoudOutput()
    {
        if (!OperatingSystem.IsWindows())
            return "알림음은 Windows에서만 납니다.";

        bool wave = waveOutSetVolume(0, 0xFFFFFFFF) == 0;
        bool endpoint = TrySetEndpointFullVolume(out _);
        if (endpoint)
            return "팝업 알림은 헤드셋(기본 소리 장치)으로 내고, 그 음량을 최대로 올렸습니다.";
        if (wave)
            return "팝업 알림은 헤드셋으로 냅니다. Windows 볼륨이 낮으면 작을 수 있습니다.";
        return "팝업 알림음을 재생합니다. Windows 볼륨을 올려 두세요.";
    }

    public static AlertPlayResult PlayDetailed()
    {
        if (!OperatingSystem.IsWindows())
            return new(false, false, 0, false, 0, false, "Windows 전용 API 미지원");

        lock (Gate)
        {
            bool endpoint = TrySetEndpointFullVolume(out string output);
            uint waveOut = waveOutSetVolume(0, 0xFFFFFFFF);
            bool played = PlaySound(AlarmWav, 0, 0x0004 | 0x0002);
            int win32Err = played ? 0 : Marshal.GetLastWin32Error();
            bool fallbackBeep = false;
            if (!played)
                fallbackBeep = MessageBeep(0x00000010);

            bool ok = played || fallbackBeep;
            string summary = $"PlaySound={played}(err={win32Err}), waveOutSetVolume={waveOut}, endpointMaxVol={endpoint}, fallbackBeep={fallbackBeep}, endpoints=[{output}]";
            return new(ok, endpoint, waveOut, played, win32Err, fallbackBeep, summary);
        }
    }

    public static void Play(Action<AlertPlayResult>? onComplete = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            onComplete?.Invoke(new(false, false, 0, false, 0, false, "Windows 전용 API 미지원"));
            return;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                AlertPlayResult result = PlayDetailed();
                onComplete?.Invoke(result);
            }
            catch (Exception ex)
            {
                onComplete?.Invoke(new(false, false, 0, false, -1, false, $"예외={ex.GetType().Name}:{ex.Message}"));
            }
        });
    }

    private static bool TrySetEndpointFullVolume(out string output)
    {
        bool updatedAny = false;
        var devices = new List<string>();
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Guid iid = new("5CDF2C82-841E-4546-9722-0CF74078229A");
            foreach (int role in new[] { 0, 1 })
            {
                IMMDevice? device = null;
                object? activated = null;
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(0, role, out device) != 0 || device is null)
                        continue;
                    if (device.Activate(ref iid, 23, 0, out activated) != 0 || activated is not IAudioEndpointVolume volume)
                        continue;

                    Guid context = Guid.Empty;
                    volume.SetMute(false, ref context);
                    if (volume.SetMasterVolumeLevelScalar(1f, ref context) == 0)
                        updatedAny = true;
                    device.GetId(out string id);
                    string level = volume.GetMasterVolumeLevelScalar(out float v) == 0 ? $"{v:P0}" : "?";
                    string mute = volume.GetMute(out bool m) == 0 ? m.ToString() : "?";
                    devices.Add($"role={role} id={id} volume={level} mute={mute}");
                }
                catch (Exception)
                {
                }
                finally
                {
                    if (activated is not null) Marshal.ReleaseComObject(activated);
                    if (device is not null) Marshal.ReleaseComObject(device);
                }
            }
            return updatedAny;
        }
        catch (Exception)
        {
            return updatedAny;
        }
        finally
        {
            output = string.Join(" | ", devices);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static byte[] BuildAlarm()
    {
        const int rate = 44100;
        var samples = new List<short>(rate * 2);
        for (int round = 0; round < 3; round++)
        {
            AddTone(samples, rate, 1760, 150);
            AddSilence(samples, rate, 40);
            AddTone(samples, rate, 1760, 150);
            AddSilence(samples, rate, 40);
            AddTone(samples, rate, 2480, 220);
            AddSilence(samples, rate, 90);
        }

        var wav = new byte[44 + (samples.Count * 2)];
        wav[0] = (byte)'R';
        wav[1] = (byte)'I';
        wav[2] = (byte)'F';
        wav[3] = (byte)'F';
        WriteInt(wav, 4, wav.Length - 8);
        wav[8] = (byte)'W';
        wav[9] = (byte)'A';
        wav[10] = (byte)'V';
        wav[11] = (byte)'E';
        wav[12] = (byte)'f';
        wav[13] = (byte)'m';
        wav[14] = (byte)'t';
        wav[15] = (byte)' ';
        WriteInt(wav, 16, 16);
        wav[20] = 1;
        wav[22] = 1;
        WriteInt(wav, 24, rate);
        WriteInt(wav, 28, rate * 2);
        wav[32] = 2;
        wav[34] = 16;
        wav[36] = (byte)'d';
        wav[37] = (byte)'a';
        wav[38] = (byte)'t';
        wav[39] = (byte)'a';
        WriteInt(wav, 40, samples.Count * 2);
        for (int i = 0; i < samples.Count; i++)
        {
            short sample = samples[i];
            wav[44 + (i * 2)] = (byte)sample;
            wav[45 + (i * 2)] = (byte)(sample >> 8);
        }
        return wav;
    }

    private static void AddTone(List<short> samples, int rate, double hz, int milliseconds)
    {
        int count = rate * milliseconds / 1000;
        for (int i = 0; i < count; i++)
        {
            double fade = Math.Min(1, Math.Min(i, count - 1 - i) / (rate * 0.004));
            double wave = Math.Sin(2 * Math.PI * hz * i / rate) >= 0 ? 1 : -1;
            samples.Add((short)(wave * fade * 32000));
        }
    }

    private static void AddSilence(List<short> samples, int rate, int milliseconds)
    {
        int count = rate * milliseconds / 1000;
        for (int i = 0; i < count; i++)
            samples.Add(0);
    }

    private static void WriteInt(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    [DllImport("winmm.dll")]
    private static extern uint waveOutSetVolume(nint device, uint volume);

    [DllImport("winmm.dll", SetLastError = true)]
    private static extern bool PlaySound(byte[] sound, nint module, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MessageBeep(uint uType);

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint classContext, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out nint store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint client);
        [PreserveSig] int UnregisterControlChangeNotify(nint client);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute(out bool mute);
    }
}
