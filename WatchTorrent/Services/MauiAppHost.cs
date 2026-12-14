using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using WatchTorrent.Models;
using WatchTorrent.Platform;
using WatchTorrent.Views;
#if ANDROID
using Android.Content;
using Android.OS;
#endif

namespace WatchTorrent.Services;

internal sealed class MauiAppHost : IAppHost
{
    private const int AudioRate = PlayerAudioOutput.SampleRate;
    private const int AudioChannels = PlayerAudioOutput.ChannelCount;

    public IPreferencesStore Preferences { get; } = new MauiPreferencesStore();
    public string AppDataDirectory => FileSystem.AppDataDirectory;
    public string CacheDirectory => FileSystem.CacheDirectory;
    public string DefaultDownloadDirectory => GetDefaultDownloadDirectory();
    public string AppVersion => GetAppVersionText();
    public string SystemLanguageTag => GetSystemLanguageTag();
    public bool IsMobile => DeviceInfo.Current.Platform != DevicePlatform.WinUI;
    public bool IsAndroid => DeviceInfo.Current.Platform == DevicePlatform.Android;
    public bool CanSwitchHdr => HdrDisplay.CanSwitch;
    public bool PreferHdrOutput => HdrDisplay.PreferHdrOutput;
    public bool IsHdrDisplaySupported => HdrDisplay.IsSupported;
    public bool CanUseNvidiaSuperResolution => NvidiaSuperResolution.IsSupported;
    public bool UseNvidiaSuperResolution => NvidiaSuperResolution.IsSupported && AppSettings.NvidiaSuperResolution;
    public bool IsPictureInPictureActive => PictureInPicture.IsActive;
    public bool IsBatteryUnrestricted => CheckBatteryUnrestricted();
    public Func<PlayerAudioOutput.IPcmDevice>? CreatePcmDevice => () => new MauiPcmDevice();

    public void SetHdrActive(bool active) => SamsungHdrMode.SetActive(active);
    public void BeginInvokeOnMainThread(Action action) => MainThread.BeginInvokeOnMainThread(action);
    public Task InvokeOnMainThreadAsync(Func<Task> action) => MainThread.InvokeOnMainThreadAsync(action);

    public IAppTimer CreateTimer(TimeSpan interval, Func<Task> onTick)
    {
        var timer = (Dispatcher.GetForCurrentThread() ?? Application.Current!.Dispatcher).CreateTimer();
        timer.Interval = interval;
        timer.Tick += async (_, _) => await onTick();
        return new MauiTimer(timer);
    }

    public void OnDownloadsUpdated(IReadOnlyCollection<DownloadItem> items) => DownloadKeepAlive.Update(items);
    public Task AlertAsync(string title, string message, string cancel) => Shell.Current.DisplayAlertAsync(title, message, cancel);
    public Task<string?> ActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons) =>
        Shell.Current.DisplayActionSheetAsync(title, cancel, destruction, buttons);
    public Task CopyTextAsync(string text) => Clipboard.Default.SetTextAsync(text);
    public async Task ShareTextAsync(string title, string text)
    {
        if (OperatingSystem.IsWindows())
        {
            await Clipboard.Default.SetTextAsync(text);
        }
        try
        {
            await Share.Default.RequestAsync(new ShareTextRequest { Title = title, Text = text });
        }
        catch when (OperatingSystem.IsWindows())
        {
            await AlertAsync(title, Core.Localization.AppText.Get("Taklif havolasi buferga nusxalandi:") + "\n\n" + text, "OK");
        }
    }
    public Task<bool> TryOpenUriAsync(Uri uri) => Launcher.Default.TryOpenAsync(uri);
    public Task OpenDownloadAsync(DownloadItem item) => DownloadLauncher.OpenAsync(item);
    public Task NavigateToDownloadsAsync() => Shell.Current.GoToAsync(Routes.Downloads);
    public Task NavigateToImageAsync(string url, string title) =>
        Shell.Current.GoToAsync(nameof(ImageViewerPage), new ShellNavigationQueryParameters
        {
            ["Url"] = url,
            ["Title"] = title
        });
    public Task NavigateToDescriptionAsync(string html, string title) =>
        Shell.Current.GoToAsync(nameof(DescriptionPage), new ShellNavigationQueryParameters
        {
            ["Title"] = title,
            ["Html"] = html
        });
    public Task WatchTorrentAsync(string magnet, string title, TorrentPageData? page = null) =>
        Routes.WatchAsync(magnet, title, page);
    public Task WatchDownloadAsync(DownloadItem item, TorrentPageData? page = null) =>
        Routes.WatchAsync(item, page);
    public async Task<bool> RequestMicrophonePermissionAsync() =>
        await Permissions.RequestAsync<Permissions.Microphone>() == PermissionStatus.Granted;

    public void RequestBatteryExemption()
    {
#if ANDROID
        var context = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity ?? Microsoft.Maui.ApplicationModel.Platform.AppContext;
        try
        {
            var intent = new Intent(Android.Provider.Settings.ActionRequestIgnoreBatteryOptimizations, Android.Net.Uri.Parse($"package:{context.PackageName}"));
            context.StartActivity(intent);
        }
        catch (ActivityNotFoundException)
        {
            context.StartActivity(new Intent(Android.Provider.Settings.ActionIgnoreBatteryOptimizationSettings));
        }
#endif
    }

    private static bool CheckBatteryUnrestricted()
    {
#if ANDROID
        var power = Microsoft.Maui.ApplicationModel.Platform.AppContext.GetSystemService(Context.PowerService) as PowerManager;
        return power?.IsIgnoringBatteryOptimizations(Microsoft.Maui.ApplicationModel.Platform.AppContext.PackageName) == true;
#else
        return true;
#endif
    }

    private static string GetDefaultDownloadDirectory()
    {
#if ANDROID
        var external = Android.App.Application.Context.GetExternalFilesDir(Android.OS.Environment.DirectoryDownloads)?.AbsolutePath;
        return string.IsNullOrEmpty(external) ? Path.Combine(FileSystem.AppDataDirectory, "Downloads") : external;
#elif WINDOWS
        return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "Downloads", "WatchTorrent");
#elif IOS
        return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "Downloads");
#else
        return Path.Combine(FileSystem.AppDataDirectory, "Downloads");
#endif
    }

    private static string GetAppVersionText()
    {
#if WINDOWS
        var info = typeof(MauiAppHost).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
#endif
        return AppInfo.Current.VersionString;
    }

    private static string GetSystemLanguageTag()
    {
        string deviceLanguage = CultureInfo.CurrentUICulture.Name;
#if ANDROID
        deviceLanguage = Android.App.Application.Context.Resources?.Configuration?.Locales?.Get(0)?.ToLanguageTag() ?? deviceLanguage;
#elif WINDOWS
        deviceLanguage = global::Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault() ?? deviceLanguage;
#elif IOS
        deviceLanguage = Foundation.NSLocale.PreferredLanguages.FirstOrDefault() ?? deviceLanguage;
#endif
        return deviceLanguage;
    }

    private sealed class MauiPreferencesStore : IPreferencesStore
    {
        public T Get<T>(string key, T fallback) => fallback switch
        {
            bool b => (T)(object)Microsoft.Maui.Storage.Preferences.Default.Get(key, b),
            int i => (T)(object)Microsoft.Maui.Storage.Preferences.Default.Get(key, i),
            long l => (T)(object)Microsoft.Maui.Storage.Preferences.Default.Get(key, l),
            double d => (T)(object)Microsoft.Maui.Storage.Preferences.Default.Get(key, d),
            float f => (T)(object)Microsoft.Maui.Storage.Preferences.Default.Get(key, f),
            string s => (T)(object)Microsoft.Maui.Storage.Preferences.Default.Get(key, s),
            DateTime dt => (T)(object)Microsoft.Maui.Storage.Preferences.Default.Get(key, dt),
            _ => fallback
        };

        public void Set<T>(string key, T value)
        {
            switch (value)
            {
                case bool b: Microsoft.Maui.Storage.Preferences.Default.Set(key, b); break;
                case int i: Microsoft.Maui.Storage.Preferences.Default.Set(key, i); break;
                case long l: Microsoft.Maui.Storage.Preferences.Default.Set(key, l); break;
                case double d: Microsoft.Maui.Storage.Preferences.Default.Set(key, d); break;
                case float f: Microsoft.Maui.Storage.Preferences.Default.Set(key, f); break;
                case string s: Microsoft.Maui.Storage.Preferences.Default.Set(key, s); break;
                case DateTime dt: Microsoft.Maui.Storage.Preferences.Default.Set(key, dt); break;
            }
        }

        public void Remove(string key) => Microsoft.Maui.Storage.Preferences.Default.Remove(key);
    }

    private sealed class MauiTimer(IDispatcherTimer inner) : IAppTimer
    {
        public TimeSpan Interval { get => inner.Interval; set => inner.Interval = value; }
        public event EventHandler Tick { add => inner.Tick += value; remove => inner.Tick -= value; }
        public void Start() => inner.Start();
        public void Stop() => inner.Stop();
        public void Dispose() => inner.Stop();
    }

#if ANDROID
    private sealed class MauiPcmDevice : PlayerAudioOutput.IPcmDevice
    {
        private readonly Android.Media.AudioTrack _track;
        public MauiPcmDevice()
        {
            using var attributes = new Android.Media.AudioAttributes.Builder()
                .SetUsage(Android.Media.AudioUsageKind.Media)!
                .SetContentType(Android.Media.AudioContentType.Movie)!.Build()!;
            using var format = new Android.Media.AudioFormat.Builder()
                .SetSampleRate(AudioRate)!.SetChannelMask(Android.Media.ChannelOut.Stereo)!
                .SetEncoding(Android.Media.Encoding.Pcm16bit)!.Build()!;
            int size = Math.Max(AudioRate * AudioChannels * sizeof(short) / 10,
                Android.Media.AudioTrack.GetMinBufferSize(AudioRate, Android.Media.ChannelOut.Stereo, Android.Media.Encoding.Pcm16bit));
            _track = new Android.Media.AudioTrack.Builder().SetAudioAttributes(attributes)!
                .SetAudioFormat(format)!.SetBufferSizeInBytes(size)!
                .SetTransferMode(Android.Media.AudioTrackMode.Stream)!.Build()!;
            if (_track.State != Android.Media.AudioTrackState.Initialized) throw new IOException("AudioTrack could not initialize.");
        }
        public void Write(short[] samples, Func<bool> current)
        {
            int offset = 0;
            long stallStart = 0;
            while (offset < samples.Length && current())
            {
                int written = _track.Write(samples, offset, samples.Length - offset, Android.Media.WriteMode.NonBlocking);
                if (written < 0) throw new IOException($"AudioTrack write failed: {written}");
                if (written > 0)
                {
                    offset += written;
                    stallStart = 0;
                    continue;
                }
                if (stallStart == 0) stallStart = System.Environment.TickCount64;
                else if (System.Environment.TickCount64 - stallStart >= 400)
                {
                    if (_track.PlayState != Android.Media.PlayState.Playing) _track.Play();
                    return;
                }
                Thread.Sleep(2);
            }
        }
        public void Pause() => _track.Pause();
        public void Resume() => _track.Play();
        public void Reset() { _track.Pause(); _track.Flush(); }
        public void Dispose() { _track.Stop(); _track.Release(); _track.Dispose(); }
    }
#elif WINDOWS
    private sealed class MauiPcmDevice : PlayerAudioOutput.IPcmDevice
    {
        private readonly NAudio.Wave.BufferedWaveProvider _buffer = new(new NAudio.Wave.WaveFormat(AudioRate, 16, AudioChannels));
        private readonly NAudio.Wave.WaveOutEvent _output = new() { DesiredLatency = 80 };
        public MauiPcmDevice() => _output.Init(_buffer);
        public void Write(short[] samples, Func<bool> current)
        {
            var deadline = Environment.TickCount64 + 400;
            while (_buffer.BufferedDuration.TotalMilliseconds > 80 && current())
            {
                if (Environment.TickCount64 >= deadline)
                {
                    if (_output.PlaybackState == NAudio.Wave.PlaybackState.Stopped) _output.Play();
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
#elif IOS
    private sealed class MauiPcmDevice : PlayerAudioOutput.IPcmDevice
    {
        private const int SamplesPerBuffer = AudioRate * AudioChannels / 50;
        private readonly AudioToolbox.OutputAudioQueue _queue;
        private readonly ConcurrentQueue<IntPtr> _available = new();
        private readonly List<IntPtr> _buffers = [];
        private bool _primed;
        public MauiPcmDevice()
        {
            var session = AVFoundation.AVAudioSession.SharedInstance();
            var error = session.Category.ToString() == AVFoundation.AVAudioSessionCategory.PlayAndRecord.ToString()
                ? null : session.SetCategory(AVFoundation.AVAudioSessionCategory.Playback);
            error ??= session.SetActive(true);
            if (error != null) throw new IOException(error.LocalizedDescription);
            _queue = new(AudioToolbox.AudioStreamBasicDescription.CreateLinearPCM(AudioRate, AudioChannels, 16, false));
            _queue.BufferCompleted += (_, e) => _available.Enqueue(e.IntPtrBuffer);
            for (int i = 0; i < 5; i++)
            {
                Check(_queue.AllocateBuffer(SamplesPerBuffer * sizeof(short), out IntPtr buffer));
                _buffers.Add(buffer);
                _available.Enqueue(buffer);
            }
        }
        public void Write(short[] samples, Func<bool> current)
        {
            int offset = 0;
            while (offset < samples.Length && current())
            {
                if (!_available.TryDequeue(out var buffer)) { Thread.Sleep(2); continue; }
                int count = Math.Min(SamplesPerBuffer, samples.Length - offset);
                var data = Marshal.PtrToStructure<AudioToolbox.AudioQueueBuffer>(buffer);
                Marshal.Copy(samples, offset, data.AudioData, count);
                Check(_queue.EnqueueBuffer(buffer, count * sizeof(short), null!));
                _primed = true;
                if (!_queue.IsRunning) Check(_queue.Start());
                offset += count;
            }
        }
        private static void Check(AudioToolbox.AudioQueueStatus status)
        {
            if (status != AudioToolbox.AudioQueueStatus.Ok) throw new IOException($"AudioQueue: {status}");
        }
        public void Pause() => Check(_queue.Pause());
        public void Resume() { if (_primed && !_queue.IsRunning) Check(_queue.Start()); }
        public void Reset()
        {
            Check(_queue.Stop(true));
            _primed = false;
            while (_available.TryDequeue(out _)) { }
            foreach (var buffer in _buffers) _available.Enqueue(buffer);
        }
        public void Dispose() { _queue.Stop(true); _queue.Dispose(); }
    }
#else
    private sealed class MauiPcmDevice : PlayerAudioOutput.IPcmDevice
    {
        public void Write(short[] samples, Func<bool> current) => throw new PlatformNotSupportedException();
        public void Pause() { }
        public void Resume() { }
        public void Reset() { }
        public void Dispose() { }
    }
#endif
}
