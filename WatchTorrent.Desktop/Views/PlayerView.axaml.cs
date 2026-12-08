using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WatchTorrent.Desktop.Services;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

public partial class PlayerView : UserControl
{
    private const double SeekStepSeconds = 10;
    private static readonly TimeSpan ControlsTimeout = TimeSpan.FromSeconds(4);

    private readonly PlayerViewModel _viewModel;
    private readonly DesktopCallCoordinator _coordinator;
    private readonly Action<bool> _setFullscreen;
    private readonly Func<Task> _onClose;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _hideControls;
    private bool _isDraggingSeek;
    private bool _isUpdatingSeekBar;
    private bool _isShutDown;
    private bool _leaving;
    private bool _menuOpen;
    private bool _isFullscreen;

    public PlayerView()
    {
        InitializeComponent();
        _viewModel = null!;
        _coordinator = null!;
        _setFullscreen = _ => { };
        _onClose = () => Task.CompletedTask;
        _timer = new DispatcherTimer();
    }

    internal PlayerView(
        PlayerViewModel viewModel,
        DesktopCallCoordinator coordinator,
        IDictionary<string, object> query,
        Action<bool> setFullscreen,
        Func<Task> onClose) : this()
    {
        DataContext = _viewModel = viewModel;
        _coordinator = coordinator;
        _setFullscreen = setFullscreen;
        _onClose = onClose;

        _viewModel.ApplyQueryAttributes(query);
        _viewModel.CloseRequested += async (_, _) => await LeaveAsync();
        _viewModel.PlayerChanged += OnPlayerChanged;
        _viewModel.SelectOptionAsync = SelectOptionAsync;
        _viewModel.PickSubtitleFileAsync = PickSubtitleFileAsync;
        _viewModel.StatusMessageRequested += (_, text) => _ = ShowOsdAsync(text);
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.PlayPauseIcon))
            {
                PlayPauseSvg.Path = _viewModel.IsPlaying
                    ? "avares://WatchTorrent/Assets/Images/ic_pause.svg"
                    : "avares://WatchTorrent/Assets/Images/ic_play.svg";
            }
            if (e.PropertyName is nameof(PlayerViewModel.EffectiveVolume) or nameof(PlayerViewModel.IsMuted) or nameof(PlayerViewModel.VolumeIcon))
            {
                VolumeSvg.Path = _viewModel.EffectiveVolume <= 0
                    ? "avares://WatchTorrent/Assets/Images/ic_volume_off.svg"
                    : "avares://WatchTorrent/Assets/Images/ic_audio.svg";
            }
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) =>
        {
            _viewModel.Tick();
            PartnerBuffer.IsVisible = _viewModel.Session?.RemoteLoading == true && !_viewModel.ShowSpinner && !_viewModel.HasError;
            UpdateSeekBar();
            if (PlaylistOverlay.IsVisible)
            {
                _viewModel.RefreshPlaylist();
            }
        };

        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        Focus();
        DesktopSleepInhibitor.Set("player", true);
        _coordinator.Call.Changed += RefreshMic;
        RefreshMic();
        _timer.Start();
        ShowControls();

        try
        {
            LinuxVlcInitializer.EnsureInitialized();
            _viewModel.CreatePlayer(Array.Empty<string>());
            Video.MediaPlayer = _viewModel.Player;
            _viewModel.SetScreenSize(Bounds.Width, Bounds.Height);
            SizeChanged += (_, _) => _viewModel.SetScreenSize(Bounds.Width, Bounds.Height);
            await _viewModel.StartAsync();
        }
        catch (Exception ex)
        {
            _viewModel.ShowError(ex);
        }
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (_isShutDown) return false;
        ShowControls();
        switch (e.Key)
        {
            case Key.Space or Key.K:
                _viewModel.TogglePlay();
                return true;
            case Key.Left or Key.J:
                _viewModel.SeekBy(-SeekStepSeconds);
                _ = ShowOsdAsync("« 10 s");
                return true;
            case Key.Right or Key.L:
                _viewModel.SeekBy(SeekStepSeconds);
                _ = ShowOsdAsync("10 s »");
                return true;
            case Key.Up:
                _viewModel.Volume = Math.Clamp(_viewModel.Volume + 0.05, 0, 1);
                _ = ShowOsdAsync($"{Math.Round(_viewModel.EffectiveVolume * 100)}%");
                return true;
            case Key.Down:
                _viewModel.Volume = Math.Clamp(_viewModel.Volume - 0.05, 0, 1);
                _ = ShowOsdAsync($"{Math.Round(_viewModel.EffectiveVolume * 100)}%");
                return true;
            case Key.M:
                _viewModel.ToggleMute();
                _ = ShowOsdAsync(_viewModel.IsMuted ? L.Get("Ovoz o'chiq") : $"{Math.Round(_viewModel.EffectiveVolume * 100)}%");
                return true;
            case Key.F or Key.F11:
                ToggleFullscreen();
                return true;
            case Key.N:
                if (_viewModel.HasNext) _ = _viewModel.PlayNextAsync();
                return true;
            case Key.Escape:
                if (PlaylistOverlay.IsVisible) PlaylistOverlay.IsVisible = false;
                else if (_isFullscreen) ToggleFullscreen();
                else _ = LeaveAsync();
                return true;
        }
        return false;
    }

    public async Task LeaveAsync()
    {
        if (_leaving) return;
        _leaving = true;
        await ShutDownAsync();
        await _onClose();
    }

    public async Task ShutDownAsync()
    {
        if (_isShutDown) return;
        _isShutDown = true;
        _viewModel.Session?.Close();
        _coordinator.Call.Changed -= RefreshMic;
        _timer.Stop();
        _hideControls?.Cancel();
        if (_isFullscreen)
        {
            _isFullscreen = false;
            _setFullscreen(false);
        }
        await _viewModel.StopPlaybackAsync();
        Video.MediaPlayer = null;
        _viewModel.DisposePlayer();
        DesktopSleepInhibitor.Set("player", false);
        _ = _viewModel.ReleaseTorrentAsync();
    }

    private void OnPlayerChanged(object? sender, EventArgs e)
    {
        if (_isShutDown) return;
        Video.MediaPlayer = _viewModel.Player;
    }

    private void RefreshMic()
    {
        MicButton.IsVisible = _coordinator.Call.Connected;
        bool on = _coordinator.Call.Microphone;
        MicIcon.Path = on
            ? "avares://WatchTorrent/Assets/Images/ic_mic_on.svg"
            : "avares://WatchTorrent/Assets/Images/ic_mic_off.svg";
    }

    private async void OnMicClicked(object? sender, RoutedEventArgs e) =>
        await _coordinator.Call.ToggleMicrophoneAsync();

    private void UpdateSeekBar()
    {
        if (_isDraggingSeek) return;
        _isUpdatingSeekBar = true;
        SeekSlider.Value = _viewModel.PositionSeconds;
        _isUpdatingSeekBar = false;
    }

    private void OnSeekPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _isDraggingSeek = true;
        ShowControls();
    }

    private void OnSeekPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingSeek) return;
        _isDraggingSeek = false;
        _viewModel.SeekTo(SeekSlider.Value);
        ScheduleHideControls();
    }

    private void OnSeekSliderPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty || _isUpdatingSeekBar || _isDraggingSeek) return;
        if (Math.Abs(SeekSlider.Value - _viewModel.PositionSeconds) > 1.5)
        {
            _viewModel.SeekTo(SeekSlider.Value);
        }
    }

    private void OnSurfacePointerMoved(object? sender, PointerEventArgs e) => ShowControls();

    private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ShowControls();
        if (e.Source == OverlayHost)
        {
            _viewModel.TogglePlay();
        }
    }

    private void OnSurfaceDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source == OverlayHost)
        {
            ToggleFullscreen();
        }
    }

    private void OnSurfaceWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        _viewModel.Volume = Math.Clamp(_viewModel.Volume + (e.Delta.Y > 0 ? 0.05 : -0.05), 0, 1);
        _ = ShowOsdAsync($"{Math.Round(_viewModel.EffectiveVolume * 100)}%");
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        _setFullscreen(_isFullscreen);
    }

    private async Task<int> SelectOptionAsync(IReadOnlyList<string> options, int selected)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return -1;
        _menuOpen = true;
        _hideControls?.Cancel();
        try { return await DialogWindow.ShowSelectOptionAsync(owner, L.Get("Tanlang"), options, selected); }
        finally { _menuOpen = false; ShowControls(); }
    }

    private async Task<string?> PickSubtitleFileAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        _menuOpen = true;
        _hideControls?.Cancel();
        try
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = L.Get("Subtitr"),
                FileTypeFilter =
                [
                    new FilePickerFileType("Subtitles") { Patterns = MediaFiles.SupportedSubtitleExtensions.Select(ext => "*" + ext).ToArray() }
                ]
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        }
        finally { _menuOpen = false; ShowControls(); }
    }

    private async Task ShowOsdAsync(string text)
    {
        OsdText.Text = text;
        Osd.Opacity = 1;
        await Task.Delay(1500);
        if (OsdText.Text == text) Osd.Opacity = 0;
    }

    private void ShowControls()
    {
        Controls.Opacity = 1;
        Controls.IsHitTestVisible = true;
        ScheduleHideControls();
    }

    private async void ScheduleHideControls()
    {
        _hideControls?.Cancel();
        var cts = _hideControls = new CancellationTokenSource();
        try
        {
            while (true)
            {
                await Task.Delay(ControlsTimeout, cts.Token);
                if (_viewModel.IsPlaying && !_viewModel.IsLoading && !_viewModel.IsBuffering && !_isDraggingSeek && !_menuOpen)
                {
                    Controls.Opacity = 0;
                    Controls.IsHitTestVisible = false;
                    return;
                }
            }
        }
        catch (TaskCanceledException) { }
    }

    private async void OnBackClicked(object? sender, RoutedEventArgs e) => await LeaveAsync();
    private void OnPlayPauseClicked(object? sender, RoutedEventArgs e) { ShowControls(); _viewModel.TogglePlay(); }
    private void OnRewindClicked(object? sender, RoutedEventArgs e) { ShowControls(); _viewModel.SeekBy(-SeekStepSeconds); }
    private void OnForwardClicked(object? sender, RoutedEventArgs e) { ShowControls(); _viewModel.SeekBy(SeekStepSeconds); }
    private async void OnNextClicked(object? sender, RoutedEventArgs e) { ShowControls(); await _viewModel.PlayNextAsync(); }
    private void OnMuteClicked(object? sender, RoutedEventArgs e) { ShowControls(); _viewModel.ToggleMute(); }
    private async void OnSpeedClicked(object? sender, RoutedEventArgs e) { ShowControls(); await _viewModel.ChooseSpeedAsync(); }
    private async void OnAudioClicked(object? sender, RoutedEventArgs e) { ShowControls(); await _viewModel.ChooseAudioAsync(); }
    private async void OnSubtitlesClicked(object? sender, RoutedEventArgs e) { ShowControls(); await _viewModel.ChooseSubtitleAsync(); }
    private async void OnAspectClicked(object? sender, RoutedEventArgs e) { ShowControls(); await _viewModel.ChooseAspectAsync(); }
    private void OnFullScreenClicked(object? sender, RoutedEventArgs e) { ShowControls(); ToggleFullscreen(); }
    private void OnTogglePlaylistClicked(object? sender, RoutedEventArgs e) { _viewModel.RefreshPlaylist(); PlaylistOverlay.IsVisible = !PlaylistOverlay.IsVisible; }
    private void OnClosePlaylistClicked(object? sender, RoutedEventArgs e) => PlaylistOverlay.IsVisible = false;
    private async void OnPlaylistItemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PlaylistItem entry })
        {
            PlaylistOverlay.IsVisible = false;
            await _viewModel.SwitchToAsync(entry);
        }
    }
}
