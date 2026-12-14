using WatchTorrent.Services;

namespace WatchTorrent.Desktop.Services;

internal static class DesktopPcmFactory
{
    public static Func<PlayerAudioOutput.IPcmDevice>? Create()
    {
#if WINDOWS_DESKTOP
        return () => new WindowsPcmDevice();
#else
        if (OperatingSystem.IsWindows())
        {
            return WindowsPcmDeviceLoader.Create();
        }
        // On Linux, LibVLC uses native PulseAudio/PipeWire/ALSA output directly.
        return null;
#endif
    }

    private static class WindowsPcmDeviceLoader
    {
        public static Func<PlayerAudioOutput.IPcmDevice>? Create()
        {
            try
            {
                var naudioAsm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "NAudio.WinMM")
                    ?? System.Reflection.Assembly.Load("NAudio.WinMM");
                if (naudioAsm == null) return null;
                return () => new ReflectionWinPcmDevice();
            }
            catch
            {
                return null;
            }
        }
    }

    private sealed class ReflectionWinPcmDevice : PlayerAudioOutput.IPcmDevice
    {
        private readonly dynamic _buffer;
        private readonly dynamic _output;

        public ReflectionWinPcmDevice()
        {
            var naudioCore = System.Reflection.Assembly.Load("NAudio.Core");
            var naudioWinMm = System.Reflection.Assembly.Load("NAudio.WinMM");
            var waveFormatType = naudioCore.GetType("NAudio.Wave.WaveFormat")!;
            var bufferType = naudioCore.GetType("NAudio.Wave.BufferedWaveProvider")!;
            var waveOutType = naudioWinMm.GetType("NAudio.Wave.WaveOutEvent")!;
            var format = Activator.CreateInstance(waveFormatType, PlayerAudioOutput.SampleRate, 16, PlayerAudioOutput.ChannelCount)!;
            _buffer = Activator.CreateInstance(bufferType, format)!;
            _output = Activator.CreateInstance(waveOutType)!;
            _output.DesiredLatency = 80;
            _output.Init(_buffer);
        }

        public void Write(short[] samples, Func<bool> current)
        {
            var deadline = Environment.TickCount64 + 400;
            while (_buffer.BufferedDuration.TotalMilliseconds > 80 && current())
            {
                if (Environment.TickCount64 >= deadline)
                {
                    if ((int)_output.PlaybackState == 0) _output.Play();
                    return;
                }
                Thread.Sleep(2);
            }
            if (!current()) return;
            var bytes = new byte[samples.Length * sizeof(short)];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            _buffer.AddSamples(bytes, 0, bytes.Length);
        }

        public void Pause() => _output.Pause();
        public void Resume() => _output.Play();
        public void Reset() { _output.Stop(); _buffer.ClearBuffer(); }
        public void Dispose() { _output.Stop(); _output.Dispose(); }
    }
}
