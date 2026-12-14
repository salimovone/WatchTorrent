namespace WatchTorrent.Views;

public partial class PlayerPage
{
#if ANDROID
    private Android.Views.View? _touchView;

    private void AttachTouch()
    {
        if (_isShutDown || TouchLayer.Handler?.PlatformView is not Android.Views.View view || view == _touchView) return;
        DetachTouch();
        _touchView = view;
        view.Touch += OnTouch;
        view.ViewDetachedFromWindow += OnTouchViewDetached;
    }

    private void DetachTouch()
    {
        CancelSurfaceInput();
        if (_touchView != null)
        {
            _touchView.Touch -= OnTouch;
            _touchView.ViewDetachedFromWindow -= OnTouchViewDetached;
        }
        _touchView = null;
    }

    private void OnTouchViewDetached(object? sender, Android.Views.View.ViewDetachedFromWindowEventArgs e) => CancelSurfaceInput();

    private void OnTouch(object? sender, Android.Views.View.TouchEventArgs e)
    {
        e.Handled = true;
        if (e.Event is not { } motion || _touchView is not { } view) return;
        var density = view.Resources?.DisplayMetrics?.Density ?? 1;
        var x = motion.GetX() / density;
        var y = motion.GetY() / density;
        switch (motion.ActionMasked)
        {
            case Android.Views.MotionEventActions.Down:
                BeginTouch(x, y);
                break;
            case Android.Views.MotionEventActions.Move:
                var slop = view.Context is { } context ? Android.Views.ViewConfiguration.Get(context)?.ScaledTouchSlop ?? 16 : 16;
                OnTouchMove(x, y, view.Width / density, view.Height / density, slop / density);
                break;
            case Android.Views.MotionEventActions.PointerDown:
                EndTouch(null);
                break;
            case Android.Views.MotionEventActions.PointerUp when motion.PointerCount <= 1:
            case Android.Views.MotionEventActions.Up:
                EndTouch(x);
                break;
            case Android.Views.MotionEventActions.Cancel:
            case Android.Views.MotionEventActions.Outside:
                EndTouch(null);
                break;
        }
    }
#elif IOS
    private UIKit.UIView? _touchView;
    private UIKit.UILongPressGestureRecognizer? _surfacePress;

    private void AttachTouch()
    {
        if (_isShutDown || TouchLayer.Handler?.PlatformView is not UIKit.UIView view || view == _touchView) return;
        DetachTouch();
        _touchView = view;
        // A zero-duration recognizer supplies down/move/up for taps, holds and swipes,
        // including mouse presses when the iPad app runs on an Apple silicon Mac.
        _surfacePress = new UIKit.UILongPressGestureRecognizer(OnSurfacePress)
        {
            MinimumPressDuration = 0,
            AllowableMovement = 100000,
            NumberOfTouchesRequired = 1,
            CancelsTouchesInView = true
        };
        view.UserInteractionEnabled = true;
        view.AddGestureRecognizer(_surfacePress);
    }

    private void DetachTouch()
    {
        CancelSurfaceInput();
        if (_surfacePress != null)
        {
            _touchView?.RemoveGestureRecognizer(_surfacePress);
            _surfacePress.Dispose();
        }
        _surfacePress = null;
        _touchView = null;
    }

    private void OnSurfacePress(UIKit.UILongPressGestureRecognizer press)
    {
        if (_touchView is not { } view) return;
        if (press.NumberOfTouches > 1) { EndTouch(null); return; }
        var point = press.LocationInView(view);
        switch (press.State)
        {
            case UIKit.UIGestureRecognizerState.Began:
                BeginTouch(point.X, point.Y);
                break;
            case UIKit.UIGestureRecognizerState.Changed:
                OnTouchMove(point.X, point.Y, view.Bounds.Width, view.Bounds.Height);
                break;
            case UIKit.UIGestureRecognizerState.Ended:
                EndTouch(point.X);
                break;
            case UIKit.UIGestureRecognizerState.Cancelled:
            case UIKit.UIGestureRecognizerState.Failed:
                EndTouch(null);
                break;
        }
    }
#elif WINDOWS
    private Microsoft.UI.Xaml.UIElement? _touchView;
    private Microsoft.UI.Xaml.Input.Pointer? _surfacePointer;
    private bool _pointerIsMouse;
    private double _pressStartX;
    private double _pressStartY;
    private double _lastHoverX = double.NaN;
    private double _lastHoverY = double.NaN;
    private long _lastMouseClickAt;
    private CancellationTokenSource? _mouseSingleClick;

    private void AttachTouch()
    {
        if (_isShutDown || TouchLayer.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement view || view == _touchView) return;
        DetachTouch();
        _touchView = view;
        view.PointerPressed += OnSurfacePointerPressed;
        view.PointerMoved += OnSurfacePointerMoved;
        view.PointerReleased += OnSurfacePointerReleased;
        view.PointerCanceled += OnSurfacePointerCancelled;
        view.PointerCaptureLost += OnSurfacePointerCancelled;
        view.PointerWheelChanged += OnSurfacePointerWheelChanged;
    }

    private void DetachTouch()
    {
        CancelSurfaceInput();
        _mouseSingleClick?.Cancel();
        _lastMouseClickAt = 0;
        if (_touchView is { } view)
        {
            view.PointerPressed -= OnSurfacePointerPressed;
            view.PointerMoved -= OnSurfacePointerMoved;
            view.PointerReleased -= OnSurfacePointerReleased;
            view.PointerCanceled -= OnSurfacePointerCancelled;
            view.PointerCaptureLost -= OnSurfacePointerCancelled;
            view.PointerWheelChanged -= OnSurfacePointerWheelChanged;
            if (_surfacePointer != null) view.ReleasePointerCapture(_surfacePointer);
        }
        _surfacePointer = null;
        _pointerIsMouse = false;
        _touchView = null;
    }

    private void OnSurfacePointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        EnsureKeyboardFocus(force: true);
        var point = e.GetCurrentPoint(_touchView);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && (GetAsyncKeyState(0x01) & 0x8000) == 0) return;
        if (Services.PictureInPicture.IsActive && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            var hit = GetPipResizeHitTest(point.Position.X, point.Position.Y, TouchLayer.Width, TouchLayer.Height);
            if (hit != 0)
            {
                if (_surfacePointer != null)
                {
                    _touchView?.ReleasePointerCapture(_surfacePointer);
                    _surfacePointer = null;
                    _pointerIsMouse = false;
                }
                CancelSurfaceInput();
                e.Handled = true;
                Services.PictureInPicture.BeginDragResize(hit);
                return;
            }
        }
        if (_surfacePointer != null)
        {
            _touchView?.ReleasePointerCapture(_surfacePointer);
            _surfacePointer = null;
            _pointerIsMouse = false;
            EndTouch(null);
            return;
        }
        _surfacePointer = e.Pointer;
        _pointerIsMouse = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
        _pressStartX = point.Position.X;
        _pressStartY = point.Position.Y;
        if (_touchView?.CapturePointer(e.Pointer) != true) { _surfacePointer = null; return; }
        BeginTouch(point.Position.X, point.Position.Y);
        e.Handled = true;
    }

    private void OnSurfacePointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var currentPoint = e.GetCurrentPoint(_touchView);
        var point = currentPoint.Position;
        if (_surfacePointer == null)
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
                && !_isShutDown
                && !PlaylistOverlay.IsVisible
                && !_menuOpen
                && (double.IsNaN(_lastHoverX) || Math.Abs(point.X - _lastHoverX) > 2 || Math.Abs(point.Y - _lastHoverY) > 2))
            {
                _lastHoverX = point.X;
                _lastHoverY = point.Y;
                ShowControls();
            }
            return;
        }

        if (_surfacePointer.PointerId != e.Pointer.PointerId) return;
        if (_pointerIsMouse)
        {
            if (!currentPoint.Properties.IsLeftButtonPressed || (GetAsyncKeyState(0x01) & 0x8000) == 0)
            {
                EndTouch(null);
                _surfacePointer = null;
                _pointerIsMouse = false;
                _touchView?.ReleasePointerCapture(e.Pointer);
                return;
            }

            if (Services.PictureInPicture.IsActive
                && (Math.Abs(point.X - _pressStartX) > 5 || Math.Abs(point.Y - _pressStartY) > 5))
            {
                CancelSurfaceInput();
                _surfacePointer = null;
                _pointerIsMouse = false;
                _touchView?.ReleasePointerCapture(e.Pointer);
                Services.PictureInPicture.BeginDragMove();
                e.Handled = true;
                return;
            }
        }
        else
        {
            OnTouchMove(point.X, point.Y, TouchLayer.Width, TouchLayer.Height);
        }
        e.Handled = true;
    }

    private static int GetPipResizeHitTest(double x, double y, double width, double height)
    {
        if (width <= 0 || height <= 0 || Services.PictureInPicture.IsPipFullScreen) return 0;
        const double edge = 10;
        var left = x <= edge;
        var right = x >= width - edge;
        var top = y <= edge;
        var bottom = y >= height - edge;
        if (top && left) return Services.PictureInPicture.HitTopLeft;
        if (top && right) return Services.PictureInPicture.HitTopRight;
        if (bottom && left) return Services.PictureInPicture.HitBottomLeft;
        if (bottom && right) return Services.PictureInPicture.HitBottomRight;
        if (left) return Services.PictureInPicture.HitLeft;
        if (right) return Services.PictureInPicture.HitRight;
        if (top) return Services.PictureInPicture.HitTop;
        if (bottom) return Services.PictureInPicture.HitBottom;
        return 0;
    }

    private void OnSurfacePointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_surfacePointer?.PointerId != e.Pointer.PointerId) return;
        var pos = e.GetCurrentPoint(_touchView).Position;
        if (_pointerIsMouse)
        {
            var wasTap = _touchMode == TouchMode.Pending;
            EndTouch(null);
            if (wasTap) HandleMouseClick();
        }
        else
        {
            EndTouch(pos.X);
        }
        _surfacePointer = null;
        _pointerIsMouse = false;
        _touchView?.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnSurfacePointerCancelled(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_surfacePointer?.PointerId != e.Pointer.PointerId) return;
        EndTouch(null);
        _surfacePointer = null;
        _pointerIsMouse = false;
        _touchView?.ReleasePointerCapture(e.Pointer);
    }

    private void OnSurfacePointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_isShutDown || PlaylistOverlay.IsVisible || _menuOpen) return;
        var delta = e.GetCurrentPoint(_touchView).Properties.MouseWheelDelta;
        if (delta == 0) return;
        _viewModel.AdjustVolume(delta > 0 ? 0.05 : -0.05);
        ShowVolumeIndicator();
        e.Handled = true;
    }

    private async void HandleMouseClick()
    {
        if (_isShutDown) return;
        var now = Environment.TickCount64;
        if (now - _lastMouseClickAt < DoubleTapMs)
        {
            _mouseSingleClick?.Cancel();
            _lastMouseClickAt = 0;
            if (Services.PictureInPicture.IsActive)
            {
                Services.PictureInPicture.TogglePipFullScreen();
            }
            else
            {
                Services.PlayerWindow.ToggleFullScreen();
            }
            return;
        }

        _lastMouseClickAt = now;
        if (Services.PictureInPicture.IsActive && _pipPanelOpen)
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
#else
    private void AttachTouch() { }
    private void DetachTouch() => CancelSurfaceInput();
#endif
}
