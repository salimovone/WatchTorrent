using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using WatchTorrent.Platform;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace WatchTorrent.Services;

/// <summary>
/// Keep one PCM device alive across rate changes. VLC's native outputs can
/// insert silence or flush on clock corrections; amem leaves device pacing to
/// this bounded, continuous queue. Native callbacks never call Android JNI.
/// </summary>
public sealed class PlayerAudioOutput : IDisposable
{
    public const int SampleRate = 48000;
    public const int ChannelCount = 2;
    private const int Rate = SampleRate;
    private const int Channels = ChannelCount;
    private readonly ConcurrentQueue<Packet> _packets = new();
    private readonly SemaphoreSlim _slots = new(4, 4);
    private readonly AutoResetEvent _wake = new(false);
    private readonly Task _worker;
    private readonly Func<IPcmDevice> _createDevice;
    private readonly LibVLC _libVlc;
    private volatile bool _closed;
    private volatile bool _paused;
    private volatile bool _writing;
    private volatile float _volume = 1f;
    private volatile bool _muted;
    private int _epoch;
    private int _reset;
    public bool IsClosed => _closed;
    public float Volume { get => _volume; set => _volume = Math.Clamp(value, 0f, 1f); }
    public bool Muted { get => _muted; set => _muted = value; }
    public Exception? Error { get; private set; }
    private sealed record Packet(short[] Samples, long Pts, int Epoch);

    public interface IPcmDevice : IDisposable
    {
        void Write(short[] samples, Func<bool> current);
        void Pause();
        void Resume();
        void Reset();
    }

    public PlayerAudioOutput(VlcPlayer player, LibVLC libVlc, Func<IPcmDevice>? createDevice = null)
    {
        _libVlc = libVlc;
        _createDevice = createDevice ?? AppHost.Current.CreatePcmDevice ?? throw new PlatformNotSupportedException();
        player.SetAudioFormat("S16N", Rate, Channels);
        player.SetAudioCallbacks(Play, Pause, Resume, Flush, Drain);
        _worker = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Play(IntPtr opaque, IntPtr samples, uint count, long pts)
    {
        int epoch = Volatile.Read(ref _epoch);
        while (!_closed && !_paused && epoch == Volatile.Read(ref _epoch))
        {
            if (!_slots.Wait(10)) continue;
            if (_closed || _paused || epoch != Volatile.Read(ref _epoch)) { _slots.Release(); return; }
            var copy = new short[checked((int)count * Channels)];
            Marshal.Copy(samples, copy, 0, copy.Length);
            _packets.Enqueue(new(copy, pts, epoch));
            _wake.Set();
            return;
        }
    }

    private void Pause(IntPtr opaque, long pts) { _paused = true; _wake.Set(); }
    private void Resume(IntPtr opaque, long pts) { _paused = false; _wake.Set(); }
    private void Flush(IntPtr opaque, long pts)
    {
        Interlocked.Increment(ref _epoch);
        while (_packets.TryDequeue(out _)) _slots.Release();
        Interlocked.Exchange(ref _reset, 1);
        _wake.Set();
    }

    private void Drain(IntPtr opaque)
    {
        var deadline = Environment.TickCount64 + 1000;
        while (!_closed && !_paused && (!_packets.IsEmpty || _writing) && Environment.TickCount64 < deadline) Thread.Sleep(5);
        // Let the device play its final bounded buffer before VLC reports EOF.
        for (int i = 0; i < 40 && !_closed && !_paused; i++) Thread.Sleep(5);
    }

    private void Run()
    {
        try
        {
            using var device = _createDevice();
            var scaledBuffer = Array.Empty<short>();
            bool starting = true;
            bool wasPaused = false;
            while (!_closed)
            {
                if (Interlocked.Exchange(ref _reset, 0) != 0)
                {
                    device.Reset();
                    starting = true;
                }
                if (_paused != wasPaused)
                {
                    if (_paused) device.Pause();
                    else if (!starting) device.Resume();
                    wasPaused = _paused;
                }
                if (_paused || !_packets.TryDequeue(out var packet)) { _wake.WaitOne(10); continue; }
                _slots.Release();
                if (packet.Epoch != Volatile.Read(ref _epoch)) continue;
                _writing = true;
                bool Current() => !_closed && !_paused && packet.Epoch == Volatile.Read(ref _epoch);
                try
                {
                    if (starting)
                    {
                        // The first PTS aligns sound with video. Subsequent PCM is
                        // contiguous; rate changes do not restart or empty the device.
                        var alignUntil = Environment.TickCount64 + 1200;
                        while (Current() && packet.Pts - _libVlc.Clock is > 3000 and < 5_000_000
                            && Environment.TickCount64 < alignUntil)
                        {
                            _wake.WaitOne(2);
                        }
                        if (!Current()) continue;
                        device.Resume();
                        starting = false;
                    }
                    var samples = packet.Samples;
                    var gain = _muted ? 0f : _volume;
                    if (gain <= 0f)
                    {
                        if (scaledBuffer.Length != samples.Length) scaledBuffer = new short[samples.Length];
                        else Array.Clear(scaledBuffer, 0, scaledBuffer.Length);
                        samples = scaledBuffer;
                    }
                    else if (gain < 0.999f)
                    {
                        if (scaledBuffer.Length != samples.Length) scaledBuffer = new short[samples.Length];
                        for (int i = 0; i < samples.Length; i++)
                        {
                            scaledBuffer[i] = (short)Math.Clamp((int)MathF.Round(samples[i] * gain), short.MinValue, short.MaxValue);
                        }
                        samples = scaledBuffer;
                    }
                    device.Write(samples, Current);
                }
                finally { _writing = false; }
            }
        }
        catch (Exception ex)
        {
            Error = ex;
            _closed = true;
            System.Diagnostics.Debug.WriteLine($"Player audio output: {ex}");
        }
    }

    public void Cancel() { _closed = true; _wake.Set(); }
    public void Dispose()
    {
        Cancel();
        try { _worker.Wait(1500); }
        catch { }
        // Callbacks are detached by disposing/replacing the stopped VLC player.
    }
}
