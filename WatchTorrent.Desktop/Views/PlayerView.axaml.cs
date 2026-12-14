using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WatchTorrent.Desktop.Controls;
using WatchTorrent.Desktop.Services;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

/// <summary>
/// Desktop player. Layout and input follow the WatchTorrent 1.2.5 (WinUI) player: click toggles play,
/// double click toggles full screen, holding plays at 2x, the wheel changes volume, and PiP turns the
/// window into a small always-on-top video with Firefox-style controls.
/// </summary>
public partial class PlayerView : UserControl
{
    private const int DoubleTapMs = 300;
    private const int LongPressMs = 500;
    private const double SeekStepSeconds = 10;
    private const double PipResizeEdge = 10;
    private static readonly TimeSpan ControlsTimeout = TimeSpan.FromSeconds(4);
    private static Cursor? s_hiddenCursor;
    private static Cursor HiddenCursor => s_hiddenCursor ??= new Cursor(StandardCursorType.None);

    private enum TouchMode { None, Pending, HoldSpeed, Ignored }

    private readonly PlayerViewModel _viewModel;
    private readonly DesktopCallCoordinator _coordinator;
    private readonly PlayerWindowController _window;
    private readonly Func<Task> _onClose;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<Key, long> _keysDown = new();

    private CancellationTokenSource? _hideControls;
    private CancellationTokenSource? _longPress;
    private CancellationTokenSource? _hideLevel;
    private CancellationTokenSource? _mouseSingleClick;
    private TouchMode _touchMode;
    private IPointer? _surfacePointer;
    private PointerPressedEventArgs? _pressArgs;
    private Point _pressStart;
    private Point _lastHover = new(double.NaN, double.NaN);
    private long _lastMouseClickAt;
    private Control? _menuAnchor;
    private TopLevel? _overlayTopLevel;
    private TopLevel? _hostTopLevel;
    private string? _levelIcon;
    private bool _controlsVisible = true;
    private bool _menuOpen;
    private bool _isDraggingSeek;
    private bool _isDraggingPipSeek;
    private bool _isUpdatingSeekBar;
    private bool _isUpdatingPipSpeedSlider;
    private bool _pipWasPlaying;
    private bool _pipPointerInside;
    private bool _pipPanelOpen;
    private bool _isShutDown;
    private bool _leaving;
    private double _lastPipBtnSize = -1;
    private int _lastPipLayoutMask = -1;

    public PlayerView()
    {
        InitializeComponent();
        _viewModel = null!;
        _coordinator = null!;
        _window = null!;
        _onClose = () => Task.CompletedTask;
        _timer = new DispatcherTimer();
    }

    internal PlayerView(
        PlayerViewModel viewModel,
        DesktopCallCoordinator coordinator,
        IDictionary<string, object> query,
        PlayerWindowController window,
        Func<Task> onClose) : this()
    {
        DataContext = _viewModel = viewModel;
        _coordinator = coordinator;
        _window = window;
        _onClose = onClose;

        _viewModel.ApplyQueryAttributes(query);
        _viewModel.CloseRequested += async (_, _) => await LeaveAsync();
        _viewModel.PlayerChanged += OnPlayerChanged;
        _viewModel.SelectOptionAsync = SelectPlayerOptionAsync;
        _viewModel.PickSubtitleFileAsync = PickSubtitleFileAsync;
        _viewModel.StatusMessageRequested += (_, text) => Dispatcher.UIThread.Post(() => _ = ShowOsdAsync(text));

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

        TouchLayer.PointerPressed += OnSurfacePointerPressed;
        TouchLayer.PointerMoved += OnSurfacePointerMoved;
        TouchLayer.PointerReleased += OnSurfacePointerReleased;
        TouchLayer.PointerCaptureLost += OnSurfacePointerCaptureLost;
        OverlayHost.AddHandler(PointerMovedEvent, OnOverlayPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        OverlayHost.AddHandler(PointerWheelChangedEvent, OnOverlayWheel, RoutingStrategies.Bubble, handledEventsToo: false);
        OverlayHost.PointerEntered += OnOverlayPointerEntered;
        OverlayHost.PointerExited += OnOverlayPointerExited;
        OverlayHost.SizeChanged += (_, _) =>
        {
            if (_window.IsPip) UpdatePipResponsiveLayout(OverlayHost.Bounds.Width, OverlayHost.Bounds.Height);
        };
        OverlayHost.AttachedToVisualTree += (_, _) => AttachOverlayKeyboard();

        AttachSeekBar(SeekBar, pip: false);
        AttachSeekBar(PipSeekBar, pip: true);
        PipSpeedSlider.PropertyChanged += OnPipSpeedSliderChanged;

        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        Focus();
        DesktopSleepInhibitor.Set("player", true);
        _coordinator.Call.Changed += RefreshMic;
        RefreshMic();
        _window.PipChanged += OnPictureInPictureChanged;
        _window.SetFullScreen(true);
        AttachHostTopLevel();
        AttachOverlayKeyboard();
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

    /// <summary>The video overlay lives in its own top-level window; it must answer the keyboard too.</summary>
    private void AttachOverlayKeyboard()
    {
        var topLevel = TopLevel.GetTopLevel(OverlayHost);
        if (topLevel == null || ReferenceEquals(topLevel, _overlayTopLevel) || ReferenceEquals(topLevel, TopLevel.GetTopLevel(this))) return;
        DetachTopLevel(ref _overlayTopLevel, keyboard: true);
        _overlayTopLevel = topLevel;
        topLevel.AddHandler(KeyDownEvent, OnOverlayKeyDown, RoutingStrategies.Tunnel);
        topLevel.AddHandler(KeyUpEvent, OnOverlayKeyUp, RoutingStrategies.Tunnel);
        topLevel.AddHandler(PointerReleasedEvent, OnTopLevelPointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        if (topLevel is Window overlayWindow) overlayWindow.Deactivated += OnWindowDeactivated;
    }

    private void AttachHostTopLevel()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || ReferenceEquals(topLevel, _hostTopLevel)) return;
        DetachTopLevel(ref _hostTopLevel, keyboard: false);
        _hostTopLevel = topLevel;
        topLevel.AddHandler(PointerReleasedEvent, OnTopLevelPointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        if (topLevel is Window hostWindow) hostWindow.Deactivated += OnWindowDeactivated;
    }

    private void DetachTopLevel(ref TopLevel? topLevel, bool keyboard)
    {
        if (topLevel == null) return;
        if (keyboard)
        {
            topLevel.RemoveHandler(KeyDownEvent, OnOverlayKeyDown);
            topLevel.RemoveHandler(KeyUpEvent, OnOverlayKeyUp);
        }
        topLevel.RemoveHandler(PointerReleasedEvent, OnTopLevelPointerReleased);
        if (topLevel is Window window) window.Deactivated -= OnWindowDeactivated;
        topLevel = null;
    }

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (HandleKeyDown(e)) e.Handled = true;
    }

    private void OnOverlayKeyUp(object? sender, KeyEventArgs e)
    {
        if (HandleKeyUp(e)) e.Handled = true;
    }

    // ---------------------------------------------------------------- keyboard

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (_isShutDown) return false;
        var now = Environment.TickCount64;
        var repeat = _keysDown.TryGetValue(e.Key, out var downAt) && now - downAt < 1000;
        _keysDown[e.Key] = now;

        if (_menuOpen)
        {
            if (e.Key == Key.Escape) DropdownMenu.Dismiss();
            return e.Key == Key.Escape;
        }

        if (PlaylistOverlay.IsVisible)
        {
            if (e.Key != Key.Escape) return false;
            HidePlaylist();
            return true;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var pip = _window.IsPip;

        if (pip && _pipPanelOpen && e.Key == Key.Escape)
        {
            PipSpeedPanel.IsVisible = false;
            _pipPanelOpen = false;
            return true;
        }

        if (pip && ctrl && e.Key == Key.W && !repeat)
        {
            _viewModel.Pause();
            _ = LeaveAsync();
            return true;
        }

        switch (e.Key)
        {
            case Key.Left or Key.J:
                ShowControls();
                if (pip)
                {
                    _viewModel.SeekBy(-(ctrl ? _viewModel.DurationSeconds * 0.1 : 5));
                }
                else
                {
                    _viewModel.SeekBy(-SeekStepSeconds);
                    _ = ShowSeekFeedbackAsync("« 10 s", HorizontalAlignment.Left);
                }
                return true;
            case Key.Right or Key.L:
                ShowControls();
                if (pip)
                {
                    _viewModel.SeekBy(ctrl ? _viewModel.DurationSeconds * 0.1 : 5);
                }
                else
                {
                    _viewModel.SeekBy(SeekStepSeconds);
                    _ = ShowSeekFeedbackAsync("10 s »", HorizontalAlignment.Right);
                }
                return true;
            case Key.Home when pip:
                ShowControls();
                _viewModel.SeekTo(0);
                return true;
            case Key.End when pip:
                ShowControls();
                _viewModel.SeekTo(Math.Max(0, _viewModel.DurationSeconds - 1));
                return true;
            case Key.Space or Key.K:
                if (!repeat)
                {
                    ShowControls();
                    _viewModel.TogglePlay();
                }
                return true;
            case Key.Up:
                if (pip && ctrl) _viewModel.IsMuted = false;
                else
                {
                    _viewModel.AdjustVolume(0.05);
                    if (!pip) ShowVolumeIndicator();
                }
                return true;
            case Key.Down:
                if (pip && ctrl) _viewModel.IsMuted = true;
                else
                {
                    _viewModel.AdjustVolume(-0.05);
                    if (!pip) ShowVolumeIndicator();
                }
                return true;
            case Key.M:
                if (!repeat)
                {
                    _viewModel.ToggleMute();
                    if (!pip) ShowVolumeIndicator();
                }
                return true;
            case Key.OemComma when shift && pip:
                if (!repeat) _viewModel.CycleSpeed(-1);
                return true;
            case Key.OemPeriod when shift && pip:
                if (!repeat) _viewModel.CycleSpeed(1);
                return true;
            case Key.F or Key.F11:
                if (!repeat)
                {
                    if (pip) _window.TogglePipFullScreen();
                    else _window.ToggleFullScreen();
                }
                return true;
            case Key.P:
                if (!repeat)
                {
                    if (pip) _window.ExitPip();
                    else EnterPip();
                }
                return true;
            case Key.N:
                if (!repeat) _ = PlayNextAsync();
                return true;
            case Key.Escape when pip && _window.IsPipFullScreen:
                _window.TogglePipFullScreen();
                return true;
            case Key.Escape when pip:
                _window.ExitPip();
                return true;
            case Key.Escape when _window.IsFullScreen:
                _window.ToggleFullScreen();
                return true;
        }
        return false;
    }

    /// <summary>Swallows the key-ups of handled keys so a focused control never repeats the command.</summary>
    public bool HandleKeyUp(KeyEventArgs e)
    {
        _keysDown.Remove(e.Key);
        if (_isShutDown || _menuOpen || PlaylistOverlay.IsVisible) return false;
        return e.Key is Key.Space or Key.K or Key.Left or Key.Right or Key.J or Key.L or Key.Up or Key.Down
            or Key.M or Key.F or Key.F11 or Key.P or Key.N;
    }

    // ---------------------------------------------------------------- lifecycle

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
        _window.PipChanged -= OnPictureInPictureChanged;
        _timer.Stop();
        _hideControls?.Cancel();
        _mouseSingleClick?.Cancel();
        CancelSurfaceInput();
        ApplyPlayerCursor(hide: false, clearPointerOver: true);
        DropdownMenu.Dismiss();
        DetachTopLevel(ref _overlayTopLevel, keyboard: true);
        DetachTopLevel(ref _hostTopLevel, keyboard: false);

        await _viewModel.StopPlaybackAsync();
        Video.MediaPlayer = null;
        _viewModel.DisposePlayer();
        _window.Reset();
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
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshMic);
            return;
        }
        MicButton.IsVisible = _coordinator.Call.Connected;
        var on = _coordinator.Call.Microphone;
        MicIcon.Path = on
            ? "avares://WatchTorrent/Assets/Images/ic_mic_on.svg"
            : "avares://WatchTorrent/Assets/Images/ic_mic_off.svg";
        ToolTip.SetTip(MicButton, on ? L.Get("Mikrofonni o‘chirish") : L.Get("Mikrofonni yoqish"));
    }

    private async void OnMicClicked(object? sender, RoutedEventArgs e) =>
        await _coordinator.Call.ToggleMicrophoneAsync();

    // ---------------------------------------------------------------- surface input

    private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Focus();
        var point = e.GetCurrentPoint(TouchLayer);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (e.Pointer.Type == PointerType.Mouse && !IsPrimaryMouseButtonDown()) return;

        if (_window.IsPip && GetPipResizeEdge(point.Position) is { } edge)
        {
            CancelSurfaceInput();
            e.Handled = true;
            _window.BeginResize(edge, e);
            return;
        }

        if (_surfacePointer != null)
        {
            EndSurfaceTouch();
            return;
        }

        if (_isShutDown || PlaylistOverlay.IsVisible) return;
        _surfacePointer = e.Pointer;
        _pressArgs = e;
        _pressStart = point.Position;
        e.Pointer.Capture(TouchLayer);
        _touchMode = TouchMode.Pending;
        _ = DetectLongPressAsync();
        e.Handled = true;
    }

    private void OnSurfacePointerMoved(object? sender, PointerEventArgs e)
    {
        var point = e.GetCurrentPoint(TouchLayer);
        if (_surfacePointer == null)
        {
            if (_window.IsPip) UpdatePipResizeCursor(point.Position);
            return;
        }

        if (!ReferenceEquals(_surfacePointer, e.Pointer)) return;
        if (!point.Properties.IsLeftButtonPressed || (e.Pointer.Type == PointerType.Mouse && !IsPrimaryMouseButtonDown()))
        {
            EndSurfaceTouch();
            return;
        }

        if (_window.IsPip && _pressArgs != null
            && (Math.Abs(point.Position.X - _pressStart.X) > 5 || Math.Abs(point.Position.Y - _pressStart.Y) > 5))
        {
            var press = _pressArgs;
            CancelSurfaceInput();
            ReleaseSurfacePointer();
            _window.BeginMove(press);
        }
        e.Handled = true;
    }

    private void OnSurfacePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(_surfacePointer, e.Pointer)) return;
        var wasTap = _touchMode == TouchMode.Pending;
        EndSurfaceTouch();
        if (wasTap) HandleMouseClick();
        e.Handled = true;
    }

    private void OnTopLevelPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_surfacePointer == null) return;
        if (!ReferenceEquals(_surfacePointer, e.Pointer)
            && !(e.Pointer.Type == PointerType.Mouse && _surfacePointer.Type == PointerType.Mouse && !IsPrimaryMouseButtonDown()))
        {
            return;
        }

        EndSurfaceTouch();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_surfacePointer != null || _touchMode != TouchMode.None)
        {
            EndSurfaceTouch();
        }
    }

    private void OnSurfacePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!ReferenceEquals(_surfacePointer, e.Pointer)) return;
        EndSurfaceTouch();
    }

    private void EndSurfaceTouch()
    {
        EndTouch();
        ReleaseSurfacePointer();
    }

    private void ReleaseSurfacePointer()
    {
        var pointer = _surfacePointer;
        _surfacePointer = null;
        _pressArgs = null;
        if (pointer?.Captured == TouchLayer) pointer.Capture(null);
        if (!_controlsVisible && !_isShutDown) Focus();
    }

    private void OnOverlayPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_surfacePointer != null)
        {
            if (ReferenceEquals(_surfacePointer, e.Pointer)
                && (!e.GetCurrentPoint(TouchLayer).Properties.IsLeftButtonPressed
                    || (e.Pointer.Type == PointerType.Mouse && !IsPrimaryMouseButtonDown())))
            {
                EndSurfaceTouch();
            }
            return;
        }
        if (_isShutDown || PlaylistOverlay.IsVisible || _menuOpen) return;
        var point = e.GetPosition(OverlayHost);
        if (!double.IsNaN(_lastHover.X) && Math.Abs(point.X - _lastHover.X) <= 2 && Math.Abs(point.Y - _lastHover.Y) <= 2) return;
        _lastHover = point;
        ShowControls();
    }

    private void OnOverlayWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_isShutDown || PlaylistOverlay.IsVisible || _menuOpen || e.Delta.Y == 0) return;
        _viewModel.AdjustVolume(e.Delta.Y > 0 ? 0.05 : -0.05);
        ShowVolumeIndicator();
        e.Handled = true;
    }

    private void OnOverlayPointerEntered(object? sender, PointerEventArgs e)
    {
        if (_isShutDown || !_window.IsPip) return;
        _pipPointerInside = true;
        ShowControls();
    }

    private void OnOverlayPointerExited(object? sender, PointerEventArgs e)
    {
        if (_isShutDown || !_window.IsPip) return;
        _pipPointerInside = false;
        if (!_pipPanelOpen && _viewModel.IsPlaying && !_isDraggingSeek && !_isDraggingPipSeek && !_menuOpen)
        {
            HideControls();
        }
    }

    private WindowEdge? GetPipResizeEdge(Point p)
    {
        if (!_window.IsPip || _window.IsPipFullScreen) return null;
        var w = TouchLayer.Bounds.Width;
        var h = TouchLayer.Bounds.Height;
        if (w <= 0 || h <= 0) return null;
        var left = p.X <= PipResizeEdge;
        var right = p.X >= w - PipResizeEdge;
        var top = p.Y <= PipResizeEdge;
        var bottom = p.Y >= h - PipResizeEdge;
        if (top && left) return WindowEdge.NorthWest;
        if (top && right) return WindowEdge.NorthEast;
        if (bottom && left) return WindowEdge.SouthWest;
        if (bottom && right) return WindowEdge.SouthEast;
        if (left) return WindowEdge.West;
        if (right) return WindowEdge.East;
        if (top) return WindowEdge.North;
        if (bottom) return WindowEdge.South;
        return null;
    }

    private void UpdatePipResizeCursor(Point p)
    {
        var cursor = GetPipResizeEdge(p) switch
        {
            WindowEdge.NorthWest or WindowEdge.SouthEast => new Cursor(StandardCursorType.TopLeftCorner),
            WindowEdge.NorthEast or WindowEdge.SouthWest => new Cursor(StandardCursorType.TopRightCorner),
            WindowEdge.West or WindowEdge.East => new Cursor(StandardCursorType.SizeWestEast),
            WindowEdge.North or WindowEdge.South => new Cursor(StandardCursorType.SizeNorthSouth),
            _ => null,
        };
        TouchLayer.Cursor = cursor ?? (_controlsVisible || _window.IsPip ? Cursor.Default : HiddenCursor);
    }

    private async Task DetectLongPressAsync()
    {
        _longPress?.Cancel();
        var longPress = _longPress = new CancellationTokenSource();
        var token = longPress.Token;
        try
        {
            await Task.Delay(LongPressMs, token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || _isShutDown || _touchMode != TouchMode.Pending) return;
        if (_surfacePointer?.Type == PointerType.Mouse && !IsPrimaryMouseButtonDown())
        {
            EndSurfaceTouch();
            return;
        }

        // Paused or loading: holding does nothing (and the release is not a click either).
        if (!_viewModel.BeginHoldSpeed())
        {
            _touchMode = TouchMode.Ignored;
            return;
        }

        if (token.IsCancellationRequested || _isShutDown || _touchMode != TouchMode.Pending)
        {
            _viewModel.EndHoldSpeed();
            return;
        }

        _touchMode = TouchMode.HoldSpeed;
        _mouseSingleClick?.Cancel();
        _lastMouseClickAt = 0;
        HideControls();
        HoldSpeedBadge.Opacity = 1;

        // On Windows, Avalonia's Win32 backend does not translate WM_CAPTURECHANGED into PointerCaptureLost,
        // so poll the physical mouse button while 2x hold is active as a backstop if release was missed.
        // Also exit hold mode if playback stops/pauses/ends while pressed on any platform.
        try
        {
            var isWindowsMouse = OperatingSystem.IsWindows() && _surfacePointer?.Type == PointerType.Mouse;
            while (!token.IsCancellationRequested && !_isShutDown && _touchMode == TouchMode.HoldSpeed)
            {
                await Task.Delay(isWindowsMouse ? 50 : 200, token);
                if (token.IsCancellationRequested || _isShutDown || _touchMode != TouchMode.HoldSpeed) break;
                if ((isWindowsMouse && !IsPrimaryMouseButtonDown())
                    || (!_viewModel.IsPlaying && !_viewModel.IsBuffering))
                {
                    EndSurfaceTouch();
                    break;
                }
            }
        }
        catch (TaskCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_longPress, longPress)) _longPress = null;
            longPress.Dispose();
        }
    }

    private static bool IsPrimaryMouseButtonDown()
    {
        if (!OperatingSystem.IsWindows()) return true;
        const int smSwapButton = 23;
        const int vkLButton = 0x01;
        const int vkRButton = 0x02;
        var primaryKey = GetSystemMetrics(smSwapButton) != 0 ? vkRButton : vkLButton;
        return (GetAsyncKeyState(primaryKey) & 0x8000) != 0;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private void EndTouch()
    {
        _longPress?.Cancel();
        _longPress = null;
        var mode = _touchMode;
        _touchMode = TouchMode.None;
        if (mode == TouchMode.HoldSpeed)
        {
            _viewModel.EndHoldSpeed();
            HoldSpeedBadge.Opacity = 0;
        }
    }

    private void CancelSurfaceInput()
    {
        EndTouch();
        _mouseSingleClick?.Cancel();
        _lastMouseClickAt = 0;
        _hideLevel?.Cancel();
        LevelIndicator.Opacity = 0;
    }

    private async void HandleMouseClick()
    {
        if (_isShutDown) return;
        var now = Environment.TickCount64;
        if (now - _lastMouseClickAt < DoubleTapMs)
        {
            _mouseSingleClick?.Cancel();
            _lastMouseClickAt = 0;
            if (_window.IsPip) _window.TogglePipFullScreen();
            else _window.ToggleFullScreen();
            return;
        }

        _lastMouseClickAt = now;
        if (_window.IsPip && _pipPanelOpen)
        {
            PipSpeedPanel.IsVisible = false;
            _pipPanelOpen = false;
            return;
        }

        _mouseSingleClick?.Cancel();
        var click = _mouseSingleClick = new CancellationTokenSource();
        try
        {
            await Task.Delay(DoubleTapMs, click.Token);
            if (_isShutDown) return;
            _viewModel.TogglePlay();
            ShowControls();
        }
        catch (TaskCanceledException)
        {
        }
    }

    // ---------------------------------------------------------------- overlays

    private async Task ShowSeekFeedbackAsync(string text, HorizontalAlignment side)
    {
        SeekFeedbackText.Text = text;
        SeekFeedback.HorizontalAlignment = side;
        SeekFeedback.Opacity = 1;
        await Task.Delay(600);
        if (SeekFeedbackText.Text == text) SeekFeedback.Opacity = 0;
    }

    private async Task ShowOsdAsync(string text)
    {
        OsdText.Text = text;
        Osd.Opacity = 1;
        await Task.Delay(1500);
        if (OsdText.Text == text) Osd.Opacity = 0;
    }

    private void ShowVolumeIndicator()
    {
        ShowLevel(_viewModel.VolumeIcon, _viewModel.EffectiveVolume);
        _ = HideLevelAsync();
    }

    private void ShowLevel(string icon, double level)
    {
        _hideLevel?.Cancel();
        if (_levelIcon != icon)
        {
            _levelIcon = icon;
            LevelIcon.Path = Dropdown.IconPath(icon);
        }
        LevelBar.Value = level;
        LevelText.Text = $"{level * 100:0}%";
        LevelIndicator.Opacity = 1;
    }

    private async Task HideLevelAsync()
    {
        _hideLevel?.Cancel();
        var hideLevel = _hideLevel = new CancellationTokenSource();
        try
        {
            await Task.Delay(800, hideLevel.Token);
            LevelIndicator.Opacity = 0;
        }
        catch (TaskCanceledException)
        {
        }
    }

    private void ShowControls()
    {
        SetControlsVisible(true);
        ScheduleHideControls();
    }

    private void HideControls()
    {
        _hideControls?.Cancel();
        SetControlsVisible(false);
    }

    private void SetControlsVisible(bool visible)
    {
        _controlsVisible = visible;
        var inPip = _window.IsPip;
        Controls.IsVisible = !inPip;
        PipOverlay.IsVisible = inPip;
        if (inPip)
        {
            PipControls.Opacity = visible ? 1 : 0;
            PipControls.IsHitTestVisible = visible;
            if (!visible && _pipPanelOpen)
            {
                PipSpeedPanel.IsVisible = false;
                _pipPanelOpen = false;
            }
        }
        else
        {
            Controls.Opacity = visible ? 1 : 0;
            Controls.IsHitTestVisible = visible;
            PipSpeedPanel.IsVisible = false;
            _pipPanelOpen = false;
        }

        // Hide the pointer across overlay/video/top-levels when controls hide (full player only).
        var hideCursor = !visible && !inPip && !_menuOpen && !PlaylistOverlay.IsVisible;
        ApplyPlayerCursor(hideCursor);
        if (!visible && _surfacePointer == null) Focus();
    }

    private void ApplyPlayerCursor(bool hide, bool clearPointerOver = false)
    {
        var target = hide ? HiddenCursor : null;
        Cursor = target;
        Video.Cursor = target;
        OverlayHost.Cursor = target;
        Controls.Cursor = target;
        if (!_window.IsPip || !hide)
        {
            TouchLayer.Cursor = target;
        }

        ApplyTopLevelCursor(_overlayTopLevel ?? TopLevel.GetTopLevel(OverlayHost), TouchLayer, target, hide, clearPointerOver);
        ApplyTopLevelCursor(_hostTopLevel ?? TopLevel.GetTopLevel(this), this, target, hide, clearPointerOver);
    }

    private static void ApplyTopLevelCursor(
        TopLevel? topLevel,
        IInputElement pointerTarget,
        Cursor? target,
        bool hide,
        bool clearPointerOver)
    {
        if (topLevel == null) return;
        topLevel.Cursor = target;
        if (topLevel is not IInputRoot root) return;

        if (clearPointerOver)
        {
            root.PointerOverElement = null;
        }
        else if (hide && !ReferenceEquals(root.PointerOverElement, pointerTarget))
        {
            // Sichqoncha tugma yoki slayder ustida to'xtagan bo'lsa ham TopLevel kursorini darhol None ga almashtiramiz.
            root.PointerOverElement = pointerTarget;
        }
    }

    private async void ScheduleHideControls()
    {
        _hideControls?.Cancel();
        var hideControls = _hideControls = new CancellationTokenSource();
        var delay = _window.IsPip ? TimeSpan.FromSeconds(3) : ControlsTimeout;
        try
        {
            while (true)
            {
                await Task.Delay(delay, hideControls.Token);
                if (_viewModel.IsPlaying && !_viewModel.IsLoading && !_viewModel.IsBuffering && !_isDraggingSeek
                    && !_isDraggingPipSeek && !_menuOpen && !(_window.IsPip && (_pipPointerInside || _pipPanelOpen)))
                {
                    SetControlsVisible(false);
                    return;
                }
            }
        }
        catch (TaskCanceledException)
        {
        }
    }

    // ---------------------------------------------------------------- seek bars

    private void AttachSeekBar(Slider slider, bool pip)
    {
        slider.AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (pip)
            {
                _isDraggingPipSeek = true;
                _pipWasPlaying = _viewModel.IsPlaying;
                if (_pipWasPlaying) _viewModel.Pause();
            }
            else
            {
                _isDraggingSeek = true;
                _viewModel.BeginSeek();
            }
            ShowControls();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        slider.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            if (pip)
            {
                if (!_isDraggingPipSeek) return;
                _isDraggingPipSeek = false;
                _viewModel.SeekTo(PipSeekBar.Value * _viewModel.DurationSeconds);
                if (_pipWasPlaying) _viewModel.Play();
            }
            else
            {
                if (!_isDraggingSeek) return;
                _isDraggingSeek = false;
                _viewModel.EndSeek(SeekBar.Value);
            }
            ShowControls();
            Focus();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || _isUpdatingSeekBar) return;
            if (pip)
            {
                if (_isDraggingPipSeek) _viewModel.SeekTo(PipSeekBar.Value * _viewModel.DurationSeconds);
            }
            else if (_isDraggingSeek)
            {
                _viewModel.PreviewSeek(SeekBar.Value);
            }
        };
    }

    private void UpdateSeekBar()
    {
        if (_isDraggingSeek || _isDraggingPipSeek) return;
        _isUpdatingSeekBar = true;
        if (Math.Abs(SeekBar.Maximum - _viewModel.DurationSeconds) > 0.5)
        {
            SeekBar.Maximum = Math.Max(1, _viewModel.DurationSeconds);
        }
        SeekBar.Value = Math.Min(_viewModel.PositionSeconds, SeekBar.Maximum);
        PipSeekBar.Value = _viewModel.PlaybackFraction;
        _isUpdatingSeekBar = false;
    }

    // ---------------------------------------------------------------- buttons

    private async void OnBackClicked(object? sender, RoutedEventArgs e) => await LeaveAsync();

    private void OnPlayPauseClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _viewModel.TogglePlay();
    }

    private void OnRewindClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _viewModel.SeekBy(-SeekStepSeconds);
    }

    private void OnForwardClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _viewModel.SeekBy(SeekStepSeconds);
    }

    private async void OnAudioClicked(object? sender, RoutedEventArgs e)
    {
        _menuAnchor = sender as Control;
        ShowControls();
        await _viewModel.ChooseAudioAsync();
    }

    private async void OnSubtitlesClicked(object? sender, RoutedEventArgs e)
    {
        _menuAnchor = sender as Control;
        ShowControls();
        await _viewModel.ChooseSubtitleAsync();
    }

    private async void OnAspectClicked(object? sender, RoutedEventArgs e)
    {
        _menuAnchor = sender as Control;
        ShowControls();
        await _viewModel.ChooseAspectAsync();
    }

    private async void OnSpeedClicked(object? sender, RoutedEventArgs e)
    {
        _menuAnchor = sender as Control;
        ShowControls();
        await _viewModel.ChooseSpeedAsync();
    }

    private async void OnHdrClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        var text = await _viewModel.ToggleHdrAsync();
        _ = ShowOsdAsync(text);
    }

    private void OnMuteClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _viewModel.ToggleMute();
        ShowVolumeIndicator();
    }

    private void OnFullScreenClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _window.ToggleFullScreen();
    }

    private void OnPipClicked(object? sender, RoutedEventArgs e) => EnterPip();

    private void EnterPip()
    {
        HideControls();
        if (!_window.EnterPip(_viewModel.VideoAspectRatio)) ShowControls();
    }

    private void OnRestartClicked(object? sender, RoutedEventArgs e) => _viewModel.RestartFromBeginning();

    private async void OnNextClicked(object? sender, RoutedEventArgs e) => await PlayNextAsync();

    private async Task PlayNextAsync()
    {
        if (!_viewModel.HasNext) return;
        ShowControls();
        await _viewModel.PlayNextAsync();
        _ = ShowOsdAsync(_viewModel.Title);
    }

    private async Task<int> SelectPlayerOptionAsync(IReadOnlyList<string> options, int selected)
    {
        if (_menuAnchor == null) return -1;
        _menuOpen = true;
        _hideControls?.Cancel();
        ApplyPlayerCursor(hide: false);
        try
        {
            return await DropdownMenu.ShowAsync(_menuAnchor, options, selected);
        }
        finally
        {
            _menuOpen = false;
            ShowControls();
            Focus();
        }
    }

    private async Task<string?> PickSubtitleFileAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        _menuOpen = true;
        _hideControls?.Cancel();
        ApplyPlayerCursor(hide: false);
        try
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = L.Get("Subtitr"),
                FileTypeFilter =
                [
                    new FilePickerFileType(L.Get("Subtitr")) { Patterns = MediaFiles.SupportedSubtitleExtensions.Select(ext => "*" + ext).ToArray() }
                ]
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            await DialogWindow.ShowAlertAsync(owner, L.Get("Subtitr"), ex.Message, "OK");
            return null;
        }
        finally
        {
            _menuOpen = false;
            ShowControls();
            Focus();
        }
    }

    // ---------------------------------------------------------------- playlist

    private void OnPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        _viewModel.RefreshPlaylist();
        PlaylistOverlay.IsVisible = true;
        _hideControls?.Cancel();
        ApplyPlayerCursor(hide: false);
        Dispatcher.UIThread.Post(() =>
        {
            var index = _viewModel.Playlist.ToList().FindIndex(item => item.IsCurrent);
            if (index >= 0 && PlaylistItems.ContainerFromIndex(index) is { } container)
            {
                var y = container.Bounds.Y - (PlaylistScroll.Viewport.Height - container.Bounds.Height) / 2;
                PlaylistScroll.Offset = new Vector(0, Math.Max(0, y));
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnPlaylistCloseClicked(object? sender, RoutedEventArgs e) => HidePlaylist();

    private void OnPlaylistBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        HidePlaylist();
        e.Handled = true;
    }

    private async void OnPlaylistItemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PlaylistItem item }) return;
        HidePlaylist();
        if (!item.IsCurrent)
        {
            await _viewModel.SwitchToAsync(item);
            _ = ShowOsdAsync(item.Title);
        }
    }

    private void HidePlaylist()
    {
        PlaylistOverlay.IsVisible = false;
        ShowControls();
        Focus();
    }

    // ---------------------------------------------------------------- picture-in-picture

    private void OnPictureInPictureChanged(object? sender, EventArgs e)
    {
        PipSpeedPanel.IsVisible = false;
        _pipPanelOpen = false;
        ResumePromptHost.IsVisible = !_window.IsPip;
        if (_window.IsPip)
        {
            DropdownMenu.Dismiss();
            PlaylistOverlay.IsVisible = false;
            _lastPipLayoutMask = -1;
            UpdatePipResponsiveLayout(OverlayHost.Bounds.Width, OverlayHost.Bounds.Height);
        }
        else
        {
            _pipPointerInside = false;
        }
        ShowControls();
        Focus();
    }

    private void OnExitPipClicked(object? sender, RoutedEventArgs e)
    {
        PipSpeedPanel.IsVisible = false;
        _pipPanelOpen = false;
        _window.ExitPip();
    }

    private async void OnPipCloseClicked(object? sender, RoutedEventArgs e)
    {
        PipSpeedPanel.IsVisible = false;
        _pipPanelOpen = false;
        var shiftHeld = _keysDown.ContainsKey(Key.LeftShift) || _keysDown.ContainsKey(Key.RightShift);
        if (!shiftHeld) _viewModel.Pause();
        await LeaveAsync();
    }

    private void OnPipSeekBackClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _viewModel.SeekBy(-5);
    }

    private void OnPipPlayPauseClicked(object? sender, RoutedEventArgs e)
    {
        _viewModel.TogglePlay();
        ShowControls();
    }

    private void OnPipSeekForwardClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _viewModel.SeekBy(5);
    }

    private void OnPipMuteClicked(object? sender, RoutedEventArgs e)
    {
        ShowControls();
        _viewModel.ToggleMute();
    }

    private void OnPipSpeedClicked(object? sender, RoutedEventArgs e)
    {
        _pipPanelOpen = !PipSpeedPanel.IsVisible;
        PipSpeedPanel.IsVisible = _pipPanelOpen;
        if (_pipPanelOpen)
        {
            _isUpdatingPipSpeedSlider = true;
            PipSpeedSlider.Value = _viewModel.CurrentPlaybackRate;
            _isUpdatingPipSpeedSlider = false;
        }
        ShowControls();
    }

    private void OnPipSpeedSliderChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != RangeBase.ValueProperty || _isUpdatingPipSpeedSlider || _viewModel == null) return;
        _viewModel.ApplySpeed(PipSpeedSlider.Value);
        ShowControls();
    }

    private void OnPipSpeedPresetClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw }
            && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rate))
        {
            _viewModel.ApplySpeed(rate);
            _isUpdatingPipSpeedSlider = true;
            PipSpeedSlider.Value = _viewModel.CurrentPlaybackRate;
            _isUpdatingPipSpeedSlider = false;
        }
        ShowControls();
    }

    private void OnPipFullscreenClicked(object? sender, RoutedEventArgs e)
    {
        PipSpeedPanel.IsVisible = false;
        _pipPanelOpen = false;
        _window.TogglePipFullScreen();
    }

    private void UpdatePipResponsiveLayout(double width, double height)
    {
        if (width <= 0 || height <= 0) return;

        var btnSize = Math.Round(Math.Clamp(Math.Max(width, height) * 0.10, 16, 32));
        if (Math.Abs(btnSize - _lastPipBtnSize) >= 0.5)
        {
            _lastPipBtnSize = btnSize;
            foreach (var box in new Control[] { PipUnpipBox, PipCloseBox, PipSeekBackBox, PipPlayPauseBox, PipSeekForwardBox, PipAudioBox, PipSpeedBox, PipCcBox, PipFullscreenBox })
            {
                box.Width = box.Height = btnSize;
            }
        }

        var isCompactWidth = width <= 300;
        var hideScrubber = height <= 190 || width <= 300;
        var hideTimestamp = width <= 400 || isCompactWidth;
        var hideExtraTools = width <= 390 || (height <= 220 && width > 630);
        var showVolumeBar = width >= 540 && height > 220;
        var showFullscreen = width > 340;
        var compactBottom = height <= 160;

        var mask = (isCompactWidth ? 1 : 0) | (hideScrubber ? 2 : 0) | (hideTimestamp ? 4 : 0) | (hideExtraTools ? 8 : 0)
            | (showVolumeBar ? 16 : 0) | (showFullscreen ? 32 : 0) | (compactBottom ? 64 : 0);
        if (mask == _lastPipLayoutMask) return;
        _lastPipLayoutMask = mask;

        PipScrubberRow.IsVisible = !hideScrubber;
        PipTimestampLabel.IsVisible = !hideTimestamp;
        PipSeekBackBox.IsVisible = !isCompactWidth;
        PipSeekForwardBox.IsVisible = !isCompactWidth;
        PipVolumeBar.IsVisible = showVolumeBar;
        PipSpeedBox.IsVisible = !hideExtraTools;
        PipCcBox.IsVisible = !hideExtraTools;
        PipFullscreenBox.IsVisible = showFullscreen;
        PipLowerBar.Margin = isCompactWidth ? new Thickness(12, 0) : new Thickness(24, 0);
        PipBottomControls.Margin = new Thickness(0, 0, 0, compactBottom ? 6 : 14);
    }
}
