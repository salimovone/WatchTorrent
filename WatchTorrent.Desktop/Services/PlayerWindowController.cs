using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using WatchTorrent.Platform;

namespace WatchTorrent.Desktop.Services;

/// <summary>
/// Full screen and picture-in-picture for the main window (WatchTorrent 1.2.5 behaviour): the player enters
/// full screen, and PiP turns the same window into a small borderless always-on-top video window.
/// </summary>
public sealed class PlayerWindowController
{
    private const double MinPipWidth = 136;
    private const double MinPipHeight = 80;
    private const string PrefPipLeft = "PipWinLeft";
    private const string PrefPipTop = "PipWinTop";
    private const string PrefPipWidth = "PipWinWidth";
    private const string PrefPipHeight = "PipWinHeight";

    private readonly Window _window;
    private readonly Action<bool> _setChromeVisible;

    private WindowState _stateBeforeFullScreen = WindowState.Normal;

    // Saved before PiP.
    private WindowState _savedState;
    private PixelPoint _savedPosition;
    private Size _savedSize;
    private SystemDecorations _savedDecorations;
    private bool _savedExtendClientArea;
    private bool _savedTopmost;
    private double _savedMinWidth;
    private double _savedMinHeight;
    private bool _wasFullScreenBeforePip;

    // PiP bounds while PiP is temporarily full screen.
    private PixelPoint _pipPosition;
    private Size _pipSize;

    // Video aspect the PiP window keeps while it is resized (WM_SIZING, as in 1.2.5).
    private double _pipAspect = 16 / 9.0;
    private bool _sizingHookInstalled;

    public PlayerWindowController(Window window, Action<bool> setChromeVisible)
    {
        _window = window;
        _setChromeVisible = setChromeVisible;
    }

    public static bool IsPipActive { get; private set; }

    public event EventHandler? PipChanged;

    public bool IsFullScreen { get; private set; }
    public bool IsPip => IsPipActive;
    public bool IsPipFullScreen { get; private set; }

    public void SetFullScreen(bool fullScreen)
    {
        if (IsPip || fullScreen == IsFullScreen) return;
        if (fullScreen)
        {
            _stateBeforeFullScreen = _window.WindowState == WindowState.FullScreen ? WindowState.Normal : _window.WindowState;
            if (_window.WindowState == WindowState.Normal) SaveNormalBounds();
            IsFullScreen = true;
            _setChromeVisible(false);
            _window.WindowState = WindowState.FullScreen;
        }
        else
        {
            IsFullScreen = false;
            _window.WindowState = _stateBeforeFullScreen;
            if (_stateBeforeFullScreen == WindowState.Normal && _savedSize.Width > 0)
            {
                _window.Width = _savedSize.Width;
                _window.Height = _savedSize.Height;
                _window.Position = _savedPosition;
            }
            _setChromeVisible(true);
        }
    }

    public void ToggleFullScreen() => SetFullScreen(!IsFullScreen);

    private void SaveNormalBounds()
    {
        _savedPosition = _window.Position;
        _savedSize = _window.ClientSize;
    }

    public bool EnterPip(double aspectRatio)
    {
        if (IsPip) return true;

        _wasFullScreenBeforePip = IsFullScreen;
        _savedState = IsFullScreen ? _stateBeforeFullScreen : _window.WindowState;
        // Full screen already recorded the normal bounds; the window's size now is the screen's.
        if (!_wasFullScreenBeforePip && _window.WindowState == WindowState.Normal) SaveNormalBounds();
        IsFullScreen = false;
        _window.WindowState = WindowState.Normal;

        _savedDecorations = _window.SystemDecorations;
        _savedExtendClientArea = _window.ExtendClientAreaToDecorationsHint;
        _savedTopmost = _window.Topmost;
        _savedMinWidth = _window.MinWidth;
        _savedMinHeight = _window.MinHeight;

        IsPipActive = true;
        IsPipFullScreen = false;
        _setChromeVisible(false);
        _window.ExtendClientAreaToDecorationsHint = false;
        _window.SystemDecorations = SystemDecorations.None;
        _window.MinWidth = MinPipWidth;
        _window.MinHeight = MinPipHeight;
        _window.Topmost = true;
        _pipAspect = ClampAspect(aspectRatio);
        InstallSizingHook();
        ApplyPipBounds(_pipAspect);
        PipChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void ExitPip()
    {
        if (!IsPip) return;
        if (IsPipFullScreen)
        {
            _window.WindowState = WindowState.Normal;
            IsPipFullScreen = false;
        }
        else
        {
            SavePipPlacement();
        }

        IsPipActive = false;
        _window.Topmost = _savedTopmost;
        _window.SystemDecorations = _savedDecorations;
        _window.ExtendClientAreaToDecorationsHint = _savedExtendClientArea;
        _window.MinWidth = _savedMinWidth;
        _window.MinHeight = _savedMinHeight;
        if (_savedSize.Width > 0)
        {
            _window.Width = _savedSize.Width;
            _window.Height = _savedSize.Height;
            _window.Position = _savedPosition;
        }

        if (_wasFullScreenBeforePip)
        {
            _stateBeforeFullScreen = _savedState;
            IsFullScreen = true;
            _window.WindowState = WindowState.FullScreen;
        }
        else
        {
            _window.WindowState = _savedState;
            _setChromeVisible(true);
        }

        PipChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Leaving the player: drop PiP and full screen, restoring the normal app window.</summary>
    public void Reset()
    {
        if (IsPip)
        {
            ExitPip();
        }
        SetFullScreen(false);
    }

    public void TogglePipFullScreen()
    {
        if (!IsPip) return;
        if (!IsPipFullScreen)
        {
            _pipPosition = _window.Position;
            _pipSize = _window.ClientSize;
            IsPipFullScreen = true;
            _window.WindowState = WindowState.FullScreen;
        }
        else
        {
            IsPipFullScreen = false;
            _window.WindowState = WindowState.Normal;
            if (_pipSize.Width > 0)
            {
                _window.Width = _pipSize.Width;
                _window.Height = _pipSize.Height;
                _window.Position = _pipPosition;
            }
        }
        PipChanged?.Invoke(this, EventArgs.Empty);
    }

    public void BeginMove(PointerPressedEventArgs e)
    {
        if (!IsPip || IsPipFullScreen) return;
        _window.BeginMoveDrag(e);
        SavePipPlacement();
    }

    public void BeginResize(WindowEdge edge, PointerPressedEventArgs e)
    {
        if (!IsPip || IsPipFullScreen) return;
        _window.BeginResizeDrag(edge, e);
        SavePipPlacement();
    }

    private void InstallSizingHook()
    {
        if (_sizingHookInstalled || !OperatingSystem.IsWindows()) return;
        Win32Properties.AddWndProcHookCallback(_window, SizingHook);
        _sizingHookInstalled = true;
    }

    // Keeps the PiP window at the video's aspect ratio while an edge or corner is dragged.
    private IntPtr SizingHook(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const uint WmSizing = 0x0214;
        const int WmszLeft = 1, WmszTop = 3, WmszTopLeft = 4, WmszTopRight = 5, WmszBottom = 6, WmszBottomLeft = 7;
        if (msg != WmSizing || lParam == IntPtr.Zero || !IsPip || IsPipFullScreen) return IntPtr.Zero;

        var rect = Marshal.PtrToStructure<NativeRect>(lParam);
        var frameW = 0;
        var frameH = 0;
        if (GetWindowRect(hWnd, out var outer) && GetClientRect(hWnd, out var client))
        {
            frameW = Math.Max(0, (outer.Right - outer.Left) - (client.Right - client.Left));
            frameH = Math.Max(0, (outer.Bottom - outer.Top) - (client.Bottom - client.Top));
        }

        var scale = _window.RenderScaling;
        var aspect = _pipAspect;
        var screen = _window.Screens.ScreenFromWindow(_window) ?? _window.Screens.Primary;
        var minW = Math.Max(MinPipWidth * scale, MinPipHeight * scale * aspect);
        var maxW = screen == null
            ? double.MaxValue
            : Math.Max(minW, Math.Min(screen.WorkingArea.Width * 0.85, screen.WorkingArea.Height * 0.85 * aspect));

        var edge = wParam.ToInt32();
        var clientW = Math.Max(1.0, rect.Right - rect.Left - frameW);
        var clientH = Math.Max(1.0, rect.Bottom - rect.Top - frameH);
        clientW = Math.Clamp(edge is WmszTop or WmszBottom ? clientH * aspect : clientW, minW, maxW);

        var finalW = Math.Max(1, (int)Math.Round(clientW));
        var finalH = Math.Max(1, (int)Math.Round(finalW / aspect));
        var outerW = finalW + frameW;
        var outerH = finalH + frameH;
        if (edge is WmszLeft or WmszTopLeft or WmszBottomLeft) rect.Left = rect.Right - outerW;
        else rect.Right = rect.Left + outerW;
        if (edge is WmszTop or WmszTopLeft or WmszTopRight) rect.Top = rect.Bottom - outerH;
        else rect.Bottom = rect.Top + outerH;

        Marshal.StructureToPtr(rect, lParam, false);
        handled = true;
        return new IntPtr(1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

    private static double ClampAspect(double aspectRatio) =>
        Math.Clamp(aspectRatio > 0 && double.IsFinite(aspectRatio) ? aspectRatio : 16 / 9.0, 0.4, 3.0);

    private void ApplyPipBounds(double aspect)
    {
        var screen = _window.Screens.ScreenFromWindow(_window) ?? _window.Screens.Primary;
        if (screen == null) return;

        var scale = screen.Scaling;
        var work = screen.WorkingArea;
        var prefs = AppHost.Current.Preferences;
        var savedLeft = prefs.Get(PrefPipLeft, int.MinValue);
        var savedTop = prefs.Get(PrefPipTop, int.MinValue);
        var savedW = prefs.Get(PrefPipWidth, 0);
        var savedH = prefs.Get(PrefPipHeight, 0);

        int clientW, clientH, x, y;
        var minW = (int)Math.Round(MinPipWidth * scale);
        var minH = (int)Math.Round(MinPipHeight * scale);
        var savedCenter = new PixelPoint(savedLeft + savedW / 2, savedTop + savedH / 2);

        if (savedLeft != int.MinValue && savedTop != int.MinValue && savedW > 0 && savedH > 0 && work.Contains(savedCenter))
        {
            clientH = Math.Clamp(savedH, minH, (int)Math.Round(work.Height * 0.85));
            clientW = Math.Max(minW, (int)Math.Round(clientH * aspect));
            if (clientW > work.Width * 0.85)
            {
                clientW = (int)Math.Round(work.Width * 0.85);
                clientH = Math.Max(minH, (int)Math.Round(clientW / aspect));
            }
            x = savedLeft;
            y = savedTop;
            // Keep a window that was snapped to the right edge snapped there.
            var distFromRight = work.Right - (x + clientW);
            if (distFromRight > 0 && distFromRight <= (int)Math.Round(5 * scale) + (savedW - clientW))
            {
                x += distFromRight;
            }
        }
        else
        {
            // Firefox default: at most 1/3 of the screen width and 1/4 of its height, bottom-right.
            var maxW = Math.Max(minW, work.Width / 3);
            var maxH = Math.Max(minH, work.Height / 4);
            if (aspect >= (double)maxW / maxH)
            {
                clientW = maxW;
                clientH = Math.Max(minH, (int)Math.Round(clientW / aspect));
            }
            else
            {
                clientH = maxH;
                clientW = Math.Max(minW, (int)Math.Round(clientH * aspect));
            }
            x = work.Right - clientW;
            y = work.Bottom - clientH;
        }

        x = Math.Clamp(x, work.X, Math.Max(work.X, work.Right - clientW));
        y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Bottom - clientH));
        _window.Width = clientW / scale;
        _window.Height = clientH / scale;
        _window.Position = new PixelPoint(x, y);
    }

    private void SavePipPlacement()
    {
        if (!IsPip || IsPipFullScreen) return;
        var scale = _window.RenderScaling;
        var size = _window.ClientSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        var prefs = AppHost.Current.Preferences;
        prefs.Set(PrefPipLeft, _window.Position.X);
        prefs.Set(PrefPipTop, _window.Position.Y);
        prefs.Set(PrefPipWidth, (int)Math.Round(size.Width * scale));
        prefs.Set(PrefPipHeight, (int)Math.Round(size.Height * scale));
    }
}
