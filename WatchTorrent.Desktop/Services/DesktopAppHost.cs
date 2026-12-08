using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using WatchTorrent.Desktop.Views;
using WatchTorrent.Models;
using WatchTorrent.Platform;
using WatchTorrent.Services;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Services;

internal sealed class DesktopAppHost : IAppHost
{
    private readonly Func<MainWindow?> _getMainWindow;

    public DesktopAppHost(Func<MainWindow?> getMainWindow)
    {
        _getMainWindow = getMainWindow;
        AppDataDirectory = ResolveAppDataDirectory();
        CacheDirectory = ResolveCacheDirectory();
        var configDirectory = ResolveConfigDirectory();
        LegacyMauiMigration.Run(AppDataDirectory, configDirectory);
        Preferences = new JsonPreferencesStore(Path.Combine(configDirectory, "settings.json"));
    }

    public IPreferencesStore Preferences { get; }
    public string AppDataDirectory { get; }
    public string CacheDirectory { get; }
    public string DefaultDownloadDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "WatchTorrent");
    public string AppVersion => GetAppVersionText();
    public string SystemLanguageTag => CultureInfo.CurrentUICulture.Name;
    public bool IsMobile => false;
    public bool IsAndroid => false;
    public bool CanSwitchHdr => false;
    public bool PreferHdrOutput => false;
    public bool IsHdrDisplaySupported => false;
    public bool CanUseNvidiaSuperResolution => NvidiaSuperResolution.IsSupported;
    public bool UseNvidiaSuperResolution => NvidiaSuperResolution.IsSupported && AppSettings.NvidiaSuperResolution;
    public bool IsPictureInPictureActive => PlayerWindowController.IsPipActive;
    public bool IsBatteryUnrestricted => true;
    public Func<PlayerAudioOutput.IPcmDevice>? CreatePcmDevice => DesktopPcmFactory.Create();

    public void SetHdrActive(bool active) { }

    public void BeginInvokeOnMainThread(Action action) => Dispatcher.UIThread.Post(action);

    public Task InvokeOnMainThreadAsync(Func<Task> action) =>
        Dispatcher.UIThread.CheckAccess() ? action() : Dispatcher.UIThread.InvokeAsync(action);

    public IAppTimer CreateTimer(TimeSpan interval, Func<Task> onTick) => new AvaloniaAppTimer(interval, onTick);

    public void OnDownloadsUpdated(IReadOnlyCollection<DownloadItem> items)
    {
        bool hasActive = items.Any(item => item.IsRunning && !item.IsComplete);
        DesktopSleepInhibitor.Set("downloads", hasActive && AppSettings.BackgroundDownloads);
        _getMainWindow()?.UpdateDownloadsStatus(items);
    }

    public async Task AlertAsync(string title, string message, string cancel)
    {
        await InvokeOnMainThreadAsync(async () =>
        {
            var owner = _getMainWindow();
            if (owner == null) return;
            await DialogWindow.ShowAlertAsync(owner, title, message, cancel);
        });
    }

    public Task<string?> ActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons)
    {
        var tcs = new TaskCompletionSource<string?>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var owner = _getMainWindow();
                if (owner == null) { tcs.TrySetResult(cancel); return; }
                tcs.TrySetResult(await DialogWindow.ShowActionSheetAsync(owner, title, cancel, destruction, buttons));
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public async Task CopyTextAsync(string text)
    {
        await InvokeOnMainThreadAsync(async () =>
        {
            var clipboard = TopLevel.GetTopLevel(_getMainWindow())?.Clipboard;
            if (clipboard != null)
            {
                await clipboard.SetTextAsync(text);
            }
        });
    }

    public async Task ShareTextAsync(string title, string text)
    {
        await CopyTextAsync(text);
        _ = AlertAsync(title, L.Get("Taklif havolasi buferga nusxalandi:") + "\n\n" + text, "OK");
    }

    public Task<bool> TryOpenUriAsync(Uri uri)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                Process.Start(new ProcessStartInfo("xdg-open", uri.ToString()) { UseShellExecute = false });
                return Task.FromResult(true);
            }

            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public Task OpenDownloadAsync(DownloadItem item)
    {
        var mainFile = item.Manager.Files.OrderByDescending(file => file.Length).FirstOrDefault()?.FullPath;

        if (OperatingSystem.IsWindows())
        {
            var arguments = mainFile != null && File.Exists(mainFile)
                ? $"/select,\"{mainFile}\""
                : $"\"{item.Manager.ContainingDirectory}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
            return Task.CompletedTask;
        }

        var folder = !string.IsNullOrWhiteSpace(mainFile) && File.Exists(mainFile)
            ? Path.GetDirectoryName(mainFile) ?? item.Manager.ContainingDirectory
            : item.Manager.ContainingDirectory;

        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException(L.Get("Papka topilmadi"));
        }

        Process.Start(new ProcessStartInfo("xdg-open", folder) { UseShellExecute = false });
        return Task.CompletedTask;
    }

    public Task NavigateToDownloadsAsync() => InvokeOnMainThreadAsync(() =>
    {
        _getMainWindow()?.NavigateToDownloads();
        return Task.CompletedTask;
    });

    public Task NavigateToImageAsync(string url, string title) => InvokeOnMainThreadAsync(async () =>
    {
        var owner = _getMainWindow();
        if (owner != null) await ImageViewerWindow.ShowAsync(owner, url, title);
    });

    public Task NavigateToDescriptionAsync(string html, string title) => InvokeOnMainThreadAsync(async () =>
    {
        var owner = _getMainWindow();
        if (owner != null) await DescriptionWindow.ShowAsync(owner, title, html);
    });

    public Task WatchTorrentAsync(string magnet, string title, TorrentPageData? page = null) =>
        InvokeOnMainThreadAsync(() => _getMainWindow()?.WatchTorrentAsync(magnet, title, page) ?? Task.CompletedTask);

    public Task WatchDownloadAsync(DownloadItem item, TorrentPageData? page = null) =>
        InvokeOnMainThreadAsync(() => _getMainWindow()?.WatchDownloadAsync(item, page) ?? Task.CompletedTask);

    public Task<bool> RequestMicrophonePermissionAsync() => Task.FromResult(true);

    public void RequestBatteryExemption() { }

    private static string ResolveConfigDirectory()
    {
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var baseDir = !string.IsNullOrWhiteSpace(xdg) ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(baseDir, "WatchTorrent");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WatchTorrent");
    }

    private static string ResolveAppDataDirectory()
    {
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var baseDir = !string.IsNullOrWhiteSpace(xdg) ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(baseDir, "WatchTorrent");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WatchTorrent");
    }

    private static string ResolveCacheDirectory()
    {
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            var baseDir = !string.IsNullOrWhiteSpace(xdg) ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            return Path.Combine(baseDir, "WatchTorrent");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WatchTorrent", "Cache");
    }

    private static string GetAppVersionText()
    {
        var info = typeof(DesktopAppHost).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        return "1.3.3";
    }

    private sealed class AvaloniaAppTimer : IAppTimer
    {
        private readonly DispatcherTimer _timer;

        public AvaloniaAppTimer(TimeSpan interval, Func<Task> onTick)
        {
            _timer = new DispatcherTimer { Interval = interval };
            _timer.Tick += async (_, _) => await onTick();
        }

        public TimeSpan Interval { get => _timer.Interval; set => _timer.Interval = value; }
        public event EventHandler? Tick
        {
            add => _timer.Tick += value;
            remove => _timer.Tick -= value;
        }
        public void Start() => _timer.Start();
        public void Stop() => _timer.Stop();
        public void Dispose() => _timer.Stop();
    }

    private sealed class JsonPreferencesStore : IPreferencesStore
    {
        private readonly string _path;
        private readonly object _sync = new();
        private Dictionary<string, JsonElement> _values;

        public JsonPreferencesStore(string path)
        {
            _path = path;
            _values = Load();
        }

        public T Get<T>(string key, T fallback)
        {
            lock (_sync)
            {
                if (!_values.TryGetValue(key, out var element))
                {
                    return fallback;
                }

                try
                {
                    if (element.ValueKind == JsonValueKind.String && typeof(T) != typeof(string))
                    {
                        // Settings imported from the MAUI build are stored as invariant strings.
                        return FromLegacyString(element.GetString()!, fallback);
                    }
                    return JsonSerializer.Deserialize<T>(element.GetRawText()) ?? fallback;
                }
                catch
                {
                    return fallback;
                }
            }
        }

        private static T FromLegacyString<T>(string text, T fallback)
        {
            var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            object? value = type == typeof(DateTime)
                ? (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var binary)
                    ? DateTime.FromBinary(binary)
                    : DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
                : type.IsEnum ? Enum.Parse(type, text, ignoreCase: true)
                : Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
            return value is T typed ? typed : fallback;
        }

        public void Set<T>(string key, T value)
        {
            lock (_sync)
            {
                _values[key] = JsonSerializer.SerializeToElement(value);
                Save();
            }
        }

        public void Remove(string key)
        {
            lock (_sync)
            {
                if (_values.Remove(key))
                {
                    Save();
                }
            }
        }

        private Dictionary<string, JsonElement> Load()
        {
            try
            {
                if (File.Exists(_path))
                {
                    var json = File.ReadAllText(_path);
                    return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? new(StringComparer.Ordinal);
                }
            }
            catch
            {
            }
            return new(StringComparer.Ordinal);
        }

        private void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, _path, overwrite: true);
            }
            catch
            {
            }
        }
    }
}
