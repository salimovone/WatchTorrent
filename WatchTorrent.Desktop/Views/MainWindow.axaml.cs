using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using TorrentReader.Search.Models;
using WatchTorrent.Core.Localization;
using WatchTorrent.Desktop.Services;
using WatchTorrent.Models;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

public partial class MainWindow : Window, ILocalized
{
    private readonly IServiceProvider _services;
    private readonly DesktopCallCoordinator _coordinator;
    private readonly DiscoverView _discoverView;
    private readonly SearchView _searchView;
    private readonly VoiceCallView _voiceCallView;
    private readonly DownloadsView _downloadsView;
    private readonly SettingsView _settingsView;
    private UserControl _activeRootView;
    private TorrentDetailView? _detailView;
    private PlayerView? _playerView;
    private Action? _onCloudflareCancel;
    private readonly PlayerWindowController _playerWindow;

    public MainWindow()
    {
        InitializeComponent();
        _playerWindow = new PlayerWindowController(this, visible => TitleBar.IsVisible = OperatingSystem.IsWindows() && visible);
        AddHandler(KeyDownEvent, OnWindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _services = null!;
        _coordinator = null!;
        _discoverView = null!;
        _searchView = null!;
        _voiceCallView = null!;
        _downloadsView = null!;
        _settingsView = null!;
        _activeRootView = null!;
    }

    public MainWindow(IServiceProvider services) : this()
    {
        _services = services;
        _coordinator = services.GetRequiredService<DesktopCallCoordinator>();
        _coordinator.Call.Changed += UpdateConnectionTitle;
        AppText.Register(this);

        _discoverView = new DiscoverView(
            services.GetRequiredService<DiscoverViewModel>(),
            OpenSearch,
            NavigateToDownloads,
            row => OpenTorrentDetail(row.Item, null));
        _searchView = new SearchView(
            services.GetRequiredService<SearchViewModel>(),
            row => OpenTorrentDetail(row.Item, null));
        _voiceCallView = new VoiceCallView();
        _voiceCallView.Bind(_coordinator.Call);
        _downloadsView = new DownloadsView(
            services.GetRequiredService<DownloadsViewModel>(),
            item => OpenTorrentDetail(null, item),
            OpenSearch);
        _settingsView = new SettingsView(services.GetRequiredService<SettingsViewModel>());

        _activeRootView = _discoverView;
        ContentHost.Content = _discoverView;
        UpdateConnectionTitle();
        ConfigureChrome();

        Opened += async (_, _) =>
        {
            try { await services.GetRequiredService<DownloadService>().InitializeAsync(); }
            catch { }
        };
        Closing += async (_, _) =>
        {
            _onCloudflareCancel?.Invoke();
            if (_playerView != null) await _playerView.ShutDownAsync();
        };
    }

    /// <summary>Windows: translucent (Mica) window with a 32px custom title bar, as in WatchTorrent 1.2.5.</summary>
    private void ConfigureChrome()
    {
        if (Application.Current?.PlatformSettings?.GetColorValues() is { } colors)
        {
            // WinUI drew the selection pill and the focused text-box underline in the Windows accent colour.
            Resources["NavIndicatorBrush"] = new SolidColorBrush(colors.AccentColor1);
            Resources["TextControlBorderBrushFocused"] = new SolidColorBrush(colors.AccentColor1);
        }

        if (!OperatingSystem.IsWindows()) return;

        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.PreferSystemChrome;
        ExtendClientAreaTitleBarHeightHint = 32;
        TitleBar.IsVisible = true;
        // Mica keeps text crisp; Avalonia's AcrylicBlur dims the whole client area. Without it the window stays solid.
        TransparencyLevelHint = [WindowTransparencyLevel.Mica];
        Background = (IBrush)this.FindResource("WinBgBrush")!;
        Opened += (_, _) =>
        {
            if (ActualTransparencyLevel == WindowTransparencyLevel.None)
            {
                Background = (IBrush)this.FindResource("BgBrush")!;
            }
        };
    }

    void ILocalized.LanguageChanged() => UpdateConnectionTitle();

    private void UpdateConnectionTitle()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(UpdateConnectionTitle);
            return;
        }
        ConnectionNavText.Text = _coordinator.Call.Connected ? L.Get("Ulangan") : L.Get("Ulanish");
    }

    public void UpdateDownloadsStatus(IReadOnlyCollection<DownloadItem> items) { }

    public void NavigateToDownloads() => SwitchRoot(_downloadsView, NavDownloads);

    private void OpenSearch()
    {
        SwitchRoot(_searchView, NavSearch);
        _searchView.FocusSearch();
    }

    private void OpenTorrentDetail(SearchResultItem? item, DownloadItem? download)
    {
        var vm = _services.GetRequiredService<TorrentDetailViewModel>();
        _detailView = new TorrentDetailView(vm, item, download, CloseDetail);
        ContentHost.Content = _detailView;
        TitleBackButton.IsVisible = true;
    }

    private void CloseDetail()
    {
        _detailView = null;
        TitleBackButton.IsVisible = false;
        ContentHost.Content = _activeRootView;
        if (_activeRootView == _discoverView) SetActiveNav(NavDiscover);
        else if (_activeRootView == _searchView) SetActiveNav(NavSearch);
        else if (_activeRootView == _downloadsView) SetActiveNav(NavDownloads);
    }

    private void SwitchRoot(UserControl view, Button navButton)
    {
        _detailView = null;
        TitleBackButton.IsVisible = false;
        _activeRootView = view;
        ContentHost.Content = view;
        SetActiveNav(navButton);
    }

    private void SetActiveNav(Button active)
    {
        foreach (var btn in new[] { NavDiscover, NavSearch, NavConnection, NavDownloads, NavSettings })
        {
            btn.Classes.Set("active", btn == active);
        }
    }

    public async Task WatchTorrentAsync(string magnet, string title, TorrentPageData? page)
    {
        var query = new Dictionary<string, object>
        {
            ["Magnet"] = magnet,
            ["Title"] = title
        };
        if (_coordinator.Call.Connected)
        {
            var session = await _coordinator.InviteMovieAsync(magnet, title, page);
            if (session == null) return;
            query["Session"] = session;
        }
        await OpenPlayerAsync(query);
    }

    public async Task WatchDownloadAsync(DownloadItem item, TorrentPageData? page)
    {
        var query = new Dictionary<string, object>
        {
            ["InfoHash"] = item.InfoHash,
            ["Title"] = item.Name
        };
        if (_coordinator.Call.Connected)
        {
            var session = await _coordinator.InviteMovieAsync(DownloadService.ShareMagnet(item), item.Name, page);
            if (session == null) return;
            query["Session"] = session;
        }
        await OpenPlayerAsync(query);
    }

    internal async Task OpenSharedPlayerAsync(string title, int fileIndex, WatchSession session, string? infoHash, string? magnet)
    {
        var query = new Dictionary<string, object>
        {
            ["Title"] = title,
            ["FileIndex"] = fileIndex,
            ["Session"] = session
        };
        if (infoHash != null) query["InfoHash"] = infoHash;
        if (magnet != null) query["Magnet"] = magnet;
        await OpenPlayerAsync(query);
    }

    internal async Task LeavePlayerIfOpenAsync()
    {
        if (_playerView != null)
        {
            await _playerView.LeaveAsync();
        }
    }

    private async Task OpenPlayerAsync(IDictionary<string, object> query)
    {
        await LeavePlayerIfOpenAsync();
        var vm = _services.GetRequiredService<PlayerViewModel>();
        _playerView = new PlayerView(vm, _coordinator, query, _playerWindow, async () =>
        {
            _playerView = null;
            PlayerHost.Content = null;
            PlayerHost.IsVisible = false;
            ShellLayout.IsVisible = true;
            _detailView?.RefreshState();
        });
        ShellLayout.IsVisible = false;
        PlayerHost.Content = _playerView;
        PlayerHost.IsVisible = true;
        _playerView.Focus();
    }

    internal void ShowCloudflareOverlay(Control overlay, Action? onCancel = null)
    {
        _onCloudflareCancel = onCancel;
        CloudflareHost.Content = overlay;
        CloudflareHost.IsVisible = true;
        overlay.Focus();
    }

    internal void HideCloudflareOverlay()
    {
        _onCloudflareCancel = null;
        CloudflareHost.Content = null;
        CloudflareHost.IsVisible = false;
        if (_playerView != null && PlayerHost.IsVisible)
        {
            _playerView.Focus();
        }
        else
        {
            _activeRootView?.Focus();
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (CloudflareHost.IsVisible && e.Key == Key.Escape)
        {
            _onCloudflareCancel?.Invoke();
            e.Handled = true;
            return;
        }

        if (_playerView != null && PlayerHost.IsVisible && _playerView.HandleKeyDown(e))
        {
            e.Handled = true;
        }
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (_playerView != null && PlayerHost.IsVisible && _playerView.HandleKeyUp(e))
        {
            e.Handled = true;
        }
    }

    private void OnTitleBackClicked(object? sender, RoutedEventArgs e)
    {
        if (_detailView != null) CloseDetail();
    }

    private void OnNavDiscover(object? sender, RoutedEventArgs e) => SwitchRoot(_discoverView, NavDiscover);
    private void OnNavSearch(object? sender, RoutedEventArgs e) => OpenSearch();
    private void OnNavConnection(object? sender, RoutedEventArgs e) => SwitchRoot(_voiceCallView, NavConnection);
    private void OnNavDownloads(object? sender, RoutedEventArgs e) => SwitchRoot(_downloadsView, NavDownloads);
    private void OnNavSettings(object? sender, RoutedEventArgs e) => SwitchRoot(_settingsView, NavSettings);
}
