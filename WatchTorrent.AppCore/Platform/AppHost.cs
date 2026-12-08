using System.Collections.Concurrent;
using System.Globalization;
using WatchTorrent.Models;
using WatchTorrent.Services;

namespace WatchTorrent.Platform;

public interface IPreferencesStore
{
    T Get<T>(string key, T fallback);
    void Set<T>(string key, T value);
    void Remove(string key);
}

public interface IAppTimer : IDisposable
{
    TimeSpan Interval { get; set; }
    event EventHandler Tick;
    void Start();
    void Stop();
}

public interface IAppHost
{
    IPreferencesStore Preferences { get; }
    string AppDataDirectory { get; }
    string CacheDirectory { get; }
    string DefaultDownloadDirectory { get; }
    string AppVersion { get; }
    string SystemLanguageTag { get; }
    bool IsMobile { get; }
    bool IsAndroid { get; }
    bool CanSwitchHdr { get; }
    bool PreferHdrOutput { get; }
    bool IsHdrDisplaySupported { get; }
    bool CanUseNvidiaSuperResolution { get; }
    bool UseNvidiaSuperResolution { get; }
    bool IsPictureInPictureActive { get; }
    bool IsBatteryUnrestricted { get; }
    Func<PlayerAudioOutput.IPcmDevice>? CreatePcmDevice { get; }
    void SetHdrActive(bool active);
    void BeginInvokeOnMainThread(Action action);
    Task InvokeOnMainThreadAsync(Func<Task> action);
    IAppTimer CreateTimer(TimeSpan interval, Func<Task> onTick);
    void OnDownloadsUpdated(IReadOnlyCollection<DownloadItem> items);
    Task AlertAsync(string title, string message, string cancel);
    Task<string?> ActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons);
    Task CopyTextAsync(string text);
    Task ShareTextAsync(string title, string text);
    Task<bool> TryOpenUriAsync(Uri uri);
    Task OpenDownloadAsync(DownloadItem item);
    Task NavigateToDownloadsAsync();
    Task NavigateToImageAsync(string url, string title);
    Task NavigateToDescriptionAsync(string html, string title);
    Task WatchTorrentAsync(string magnet, string title, TorrentPageData? page = null);
    Task WatchDownloadAsync(DownloadItem item, TorrentPageData? page = null);
    Task<bool> RequestMicrophonePermissionAsync();
    void RequestBatteryExemption();
}

public static class AppHost
{
    public static IAppHost Current { get; set; } = new DefaultAppHost();

    private sealed class DefaultAppHost : IAppHost
    {
        private sealed class InMemoryPreferences : IPreferencesStore
        {
            private readonly ConcurrentDictionary<string, object?> _values = new();
            public T Get<T>(string key, T fallback) => _values.TryGetValue(key, out var value) && value is T typed ? typed : fallback;
            public void Set<T>(string key, T value) => _values[key] = value;
            public void Remove(string key) => _values.TryRemove(key, out _);
        }

        private sealed class NullTimer : IAppTimer
        {
            public TimeSpan Interval { get; set; }
            public event EventHandler? Tick { add { } remove { } }
            public void Start() { }
            public void Stop() { }
            public void Dispose() { }
        }

        public IPreferencesStore Preferences { get; } = new InMemoryPreferences();
        public string AppDataDirectory => Path.Combine(Path.GetTempPath(), "WatchTorrent");
        public string CacheDirectory => Path.Combine(Path.GetTempPath(), "WatchTorrent", "Cache");
        public string DefaultDownloadDirectory => Path.Combine(Path.GetTempPath(), "WatchTorrent", "Downloads");
        public string AppVersion => "1.3.2";
        public string SystemLanguageTag => CultureInfo.CurrentUICulture.Name;
        public bool IsMobile => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
        public bool IsAndroid => OperatingSystem.IsAndroid();
        public bool CanSwitchHdr => false;
        public bool PreferHdrOutput => true;
        public bool IsHdrDisplaySupported => false;
        public bool CanUseNvidiaSuperResolution => false;
        public bool UseNvidiaSuperResolution => false;
        public bool IsPictureInPictureActive => false;
        public bool IsBatteryUnrestricted => true;
        public Func<PlayerAudioOutput.IPcmDevice>? CreatePcmDevice => null;
        public void SetHdrActive(bool active) { }
        public void BeginInvokeOnMainThread(Action action) => action();
        public Task InvokeOnMainThreadAsync(Func<Task> action) => action();
        public IAppTimer CreateTimer(TimeSpan interval, Func<Task> onTick) => new NullTimer { Interval = interval };
        public void OnDownloadsUpdated(IReadOnlyCollection<DownloadItem> items) { }
        public Task AlertAsync(string title, string message, string cancel) => Task.CompletedTask;
        public Task<string?> ActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons) => Task.FromResult<string?>(cancel);
        public Task CopyTextAsync(string text) => Task.CompletedTask;
        public Task ShareTextAsync(string title, string text) => Task.CompletedTask;
        public Task<bool> TryOpenUriAsync(Uri uri) => Task.FromResult(false);
        public Task OpenDownloadAsync(DownloadItem item) => Task.CompletedTask;
        public Task NavigateToDownloadsAsync() => Task.CompletedTask;
        public Task NavigateToImageAsync(string url, string title) => Task.CompletedTask;
        public Task NavigateToDescriptionAsync(string html, string title) => Task.CompletedTask;
        public Task WatchTorrentAsync(string magnet, string title, TorrentPageData? page = null) => Task.CompletedTask;
        public Task WatchDownloadAsync(DownloadItem item, TorrentPageData? page = null) => Task.CompletedTask;
        public Task<bool> RequestMicrophonePermissionAsync() => Task.FromResult(true);
        public void RequestBatteryExemption() { }
    }
}
