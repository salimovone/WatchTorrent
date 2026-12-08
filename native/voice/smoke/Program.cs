using System.Runtime.InteropServices;
using System.Security.Cryptography;
using VoiceConnection;

if (args.Length < 1 || !Path.IsPathFullyQualified(args[0]) || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: VoiceConnection.Smoke <absolute native DLL path> [--device-host] [--relay-only]");
    return 2;
}
NativeLibrary.SetDllImportResolver(typeof(VoiceSession).Assembly, (name, assembly, path) =>
    name == "voiceconnection_native" ? NativeLibrary.Load(args[0], assembly, DllImportSearchPath.SafeDirectories | DllImportSearchPath.UseDllDirectoryForDependencies) : IntPtr.Zero);
if (args.Contains("--device-host"))
{
    using var probeTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    using var meter = args.Contains("--measure-playback") && OperatingSystem.IsWindows() ? new PlaybackMeter() : null;
    try
    {
        if (args.Contains("--full-peer")) await WatchTorrent.Services.DirectPeerProbe.RunAsync(true, 47900, Console.WriteLine, probeTimeout.Token);
        else await VoiceProbe.RunAsync(true, 47900, Console.WriteLine, probeTimeout.Token, args.Contains("--relay-only"));
        return 0;
    }
    catch (Exception error) { Console.Error.WriteLine("FAIL " + error); return 1; }
}
var key = RandomNumberGenerator.GetBytes(256);
using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(60));
try
{
    await using var caller = new VoiceSession(key, true, args.Contains("--relay-only"));
    await using var receiver = new VoiceSession(key, false, args.Contains("--relay-only"));
    caller.SignalingEmitted += receiver.ReceiveSignaling;
    receiver.SignalingEmitted += caller.ReceiveSignaling;
    caller.StateChanged += state => Console.WriteLine($"Caller: {state}");
    receiver.StateChanged += state => Console.WriteLine($"Receiver: {state}");
    caller.Start();
    receiver.Start();
    await Task.WhenAll(caller.WaitAsync(lifetime.Token), receiver.WaitAsync(lifetime.Token));
    if (caller.Microphone || receiver.Microphone) throw new Exception("Microphone must start muted.");
    // Establishment exercises both real ICE transports and the native device setup. It does not measure audible quality.
    Console.WriteLine("PASS: two real VoiceConnection native sessions established; both microphones start muted.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("FAIL: " + ex.Message);
    return 1;
}
finally { CryptographicOperations.ZeroMemory(key); }

// Records what Windows actually renders on the default output and prints its level every 5 seconds.
// Digital silence stays at -inf dBFS; a live remote microphone shows its noise floor or speech.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
sealed class PlaybackMeter : IDisposable
{
    private readonly NAudio.Wave.WasapiLoopbackCapture capture = new();
    private readonly Timer timer;
    private readonly object sync = new();
    private double sum, peak;
    private long count;

    public PlaybackMeter()
    {
        var format = capture.WaveFormat;
        if (format.BitsPerSample != 32 || (format.Encoding != NAudio.Wave.WaveFormatEncoding.IeeeFloat
            && format.Encoding != NAudio.Wave.WaveFormatEncoding.Extensible))
            throw new NotSupportedException("Loopback format " + format);
        capture.DataAvailable += (_, e) =>
        {
            lock (sync)
            {
                for (int i = 0; i + 4 <= e.BytesRecorded; i += 4)
                {
                    double sample = BitConverter.ToSingle(e.Buffer, i);
                    sum += sample * sample;
                    peak = Math.Max(peak, Math.Abs(sample));
                    count++;
                }
            }
        };
        capture.StartRecording();
        timer = new Timer(_ => Report(), null, 5000, 5000);
        Console.WriteLine($"Measuring default output via loopback ({format}).");
    }

    private void Report()
    {
        double rms, max; long samples;
        lock (sync) { rms = count == 0 ? 0 : Math.Sqrt(sum / count); max = peak; samples = count; sum = peak = 0; count = 0; }
        static string Db(double v) => v <= 0 ? "-inf" : (20 * Math.Log10(v)).ToString("F1");
        Console.WriteLine($"Playback level: rms {Db(rms)} dBFS, peak {Db(max)} dBFS, samples {samples}");
    }

    public void Dispose() { timer.Dispose(); capture.StopRecording(); capture.Dispose(); }
}
