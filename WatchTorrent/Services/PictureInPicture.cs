using L = WatchTorrent.Core.Localization.AppText;
using System.Runtime.Versioning;
#if ANDROID
using System.Diagnostics;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.Util;
#elif WINDOWS
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#endif

namespace WatchTorrent.Services
{
    /// <summary>Kichik oynadagi tugmalardan keladigan buyruqlar.</summary>
    public enum PictureInPictureCommand
    {
        Rewind,
        PlayPause,
        Forward
    }

    /// <summary>
    /// Kichik oyna (Picture-in-Picture, Android 8+ va Windows Desktop CompactOverlay): film ekran burchagida,
    /// boshqa ilovalar ustida o'ynayveradi.
    /// </summary>
    public static class PictureInPicture
    {
#pragma warning disable CS0067
        /// <summary>Kichik oynaga o'tildi yoki undan chiqildi.</summary>
        public static event EventHandler? Changed;

        public static event EventHandler<PictureInPictureCommand>? CommandReceived;
#pragma warning restore CS0067

        /// <summary>Film hozir kichik oynada.</summary>
        public static bool IsActive { get; private set; }

        /// <summary>Qurilma kichik oynani qo'llaydimi (Android 8+ va Windows Desktop CompactOverlay).</summary>
        [SupportedOSPlatformGuard("android26.0")]
        public static bool IsSupported
        {
            get
            {
#if ANDROID
                return Supported.Value;
#elif WINDOWS
                return WindowsSupported;
#else
                return false;
#endif
            }
        }

        /// <summary>Player ochildi: oynadagi tugmalar tinglanadi, "Home" bosilganda kichik oynaga o'tiladi.</summary>
        public static void Enable()
        {
#if ANDROID
            if (!IsSupported || _isEnabled)
            {
                return;
            }

            _isEnabled = true;
            _isPlaying = false;
            _applied = null;
            _receiver = new CommandReceiver();

            // Faqat o'zimizning PendingIntent'larimiz yetib keladi — boshqa ilovalar filmni boshqara olmaydi.
            AndroidX.Core.Content.ContextCompat.RegisterReceiver(Microsoft.Maui.ApplicationModel.Platform.AppContext, _receiver, new IntentFilter(CommandAction), AndroidX.Core.Content.ContextCompat.ReceiverNotExported);
#elif WINDOWS
            if (!IsSupported || _isEnabled)
            {
                return;
            }

            _isEnabled = true;
            _appliedAspect = 0;
            _customClientWidthDip = 0;
            _appWindow = GetAppWindow();
            if (_appWindow != null)
            {
                _appWindow.Changed += OnAppWindowChanged;
            }
#endif
        }

        /// <summary>Player yopildi: ilovaning boshqa sahifalari "Home" bosilganda kichik oynaga o'tib ketmasin.</summary>
        public static void Disable()
        {
#if ANDROID
            if (!IsSupported || !_isEnabled)
            {
                return;
            }

            _isEnabled = false;
            _isPlaying = false;
            Apply();

            if (_receiver != null)
            {
                Microsoft.Maui.ApplicationModel.Platform.AppContext.UnregisterReceiver(_receiver);
                _receiver = null;
            }
#elif WINDOWS
            if (!_isEnabled)
            {
                return;
            }

            _isEnabled = false;
            if (IsActive)
            {
                ExitWindows(restoreFullScreen: false);
            }

            if (_appWindow != null)
            {
                _appWindow.Changed -= OnAppWindowChanged;
                _appWindow = null;
            }

            _savedBounds = null;
            _wasFullScreen = false;
#endif
        }

        /// <summary>
        /// Har ~0.5 soniyada: oynadagi pauza/davom tugmasi va oyna shakli (video nisbati) film holatiga moslanadi.
        /// Faqat nimadir o'zgarganda tizimga yuboriladi.
        /// </summary>
        public static void Update(bool isPlaying, double aspectRatio)
        {
#if ANDROID
            if (!IsSupported || !_isEnabled)
            {
                return;
            }

            _isPlaying = isPlaying;
            _aspectRatio = aspectRatio;
            Apply();
#elif WINDOWS
            if (!IsSupported || !_isEnabled)
            {
                return;
            }

            _aspectRatio = aspectRatio;
            if (IsActive && !_isPipFullScreen && _appWindow != null)
            {
                var clamped = ClampAspect(aspectRatio);
                if (Math.Abs(clamped - _appliedAspect) > 0.01)
                {
                    ApplyPipBounds(_appWindow, clamped, initialOpen: false);
                    UpdateNonClientResizeRegions(_appWindow);
                }
            }
#endif
        }

        /// <summary>Kichik oynaga o'tadi. Foydalanuvchi sozlamalarda ilovaga bu ruxsatni o'chirib qo'ygan bo'lsa — false.</summary>
        public static bool Enter()
        {
#if ANDROID
            if (!IsSupported || !_isEnabled || Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { } activity)
            {
                return false;
            }

            if (IsActive)
            {
                return true;
            }

            try
            {
                return activity.EnterPictureInPictureMode(BuildParams(activity));
            }
            catch (Java.Lang.RuntimeException ex)
            {
                Debug.WriteLine(L.F("S262", ex));

                return false;
            }
#elif WINDOWS
            if (!IsSupported || !_isEnabled)
            {
                return false;
            }

            var window = GetPlatformWindow();
            var appWindow = _appWindow ??= window?.AppWindow;
            if (window == null || appWindow == null)
            {
                return false;
            }

            if (IsActive)
            {
                return true;
            }

            _wasFullScreen = appWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            _updatingPresenter = true;
            SetWindowTransitionsDisabled(hwnd, true);
            try
            {
                _savedBackdrop = window.SystemBackdrop;
                window.SystemBackdrop = null;

                if (_wasFullScreen)
                {
                    appWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
                }

                _savedBounds = new global::Windows.Graphics.RectInt32(
                    appWindow.Position.X, appWindow.Position.Y, appWindow.Size.Width, appWindow.Size.Height);

                HideWindowChrome(window, appWindow);

                if (appWindow.Presenter.Kind != Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped)
                {
                    appWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
                }

                if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                {
                    _savedMinWidth = presenter.PreferredMinimumWidth;
                    _savedMinHeight = presenter.PreferredMinimumHeight;
                    presenter.IsMinimizable = false;
                    presenter.IsMaximizable = false;
                    presenter.IsResizable = true;
                    presenter.IsAlwaysOnTop = true;
                    presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);

                    var scale = GetWindowScale();
                    presenter.PreferredMinimumWidth = (int)Math.Round(MinClientDipWidth * scale);
                    presenter.PreferredMinimumHeight = (int)Math.Round(MinClientDipHeight * scale);
                }

                _isPipFullScreen = false;
                _inSizeMove = false;
                _dragPending = false;
                _deferredPipBounds = null;
                AttachSubclass(window);
                ApplyPipBounds(appWindow, ClampAspect(_aspectRatio), initialOpen: true);
                UpdateNonClientResizeRegions(appWindow);
            }
            finally
            {
                SetWindowTransitionsDisabled(hwnd, false);
                _updatingPresenter = false;
            }

            IsActive = true;
            Changed?.Invoke(null, EventArgs.Empty);
            return true;
#else
            return false;
#endif
        }

        /// <summary>Kichik oynadan odatiy player oynasiga qaytadi (Windows Desktop).</summary>
        public static void Exit()
        {
#if WINDOWS
            if (IsActive)
            {
                ExitWindows(restoreFullScreen: true);
            }
#endif
        }

        /// <summary>Kichik oynani yopadi (masalan film tugadi) — ilova fonga o'tadi, "X" bosilgandagidek.</summary>
        public static void Dismiss()
        {
#if ANDROID
            if (IsActive)
            {
                Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.MoveTaskToBack(true);
            }
#elif WINDOWS
            if (IsActive)
            {
                ExitWindows(restoreFullScreen: false);
            }
#endif
        }

#if ANDROID
        // Tizim 2.39:1 dan cho'zinchoqroq oynaga ruxsat bermaydi (istisno beradi).
        private const double MaxAspectRatio = 2.38;

        private const string CommandExtra = "command";

        private static readonly Lazy<bool> Supported = new(() =>
            OperatingSystem.IsAndroidVersionAtLeast(26)
            && Microsoft.Maui.ApplicationModel.Platform.AppContext.PackageManager?.HasSystemFeature(PackageManager.FeaturePictureInPicture) == true);

        private static CommandReceiver? _receiver;
        private static bool _isEnabled;
        private static bool _isPlaying;
        private static double _aspectRatio = 16 / 9.0;
        private static (bool IsEnabled, bool IsPlaying, int Aspect)? _applied;

        private static string CommandAction => $"{Microsoft.Maui.ApplicationModel.Platform.AppContext.PackageName}.PICTURE_IN_PICTURE";

        // Nisbat 1000 ga ko'paytirilgan butun son: Rational uchun va kichik tebranishlarda tizimga qayta yubormaslik uchun.
        private static int AspectKey => (int)Math.Round(Math.Clamp(_aspectRatio, 1 / MaxAspectRatio, MaxAspectRatio) * 1000);

        /// <summary>"Home" yoki "Recents" bosildi (MainActivity). Android 12+ da buni tizim o'zi qiladi (SetAutoEnterEnabled).</summary>
        public static void OnUserLeaveHint()
        {
            if (_isEnabled && _isPlaying && !OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                Enter();
            }
        }

        /// <summary>MainActivity.OnPictureInPictureModeChanged dan chaqiriladi.</summary>
        public static void OnModeChanged(bool isActive)
        {
            if (IsActive == isActive)
            {
                return;
            }

            IsActive = isActive;
            PlayerWindow.OnPictureInPictureChanged(isActive);
            Changed?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>Oyna parametrlari oldindan beriladi: Android 12+ da "Home" bosilganda shular bilan silliq o'tadi.</summary>
        private static void Apply()
        {
            if (!IsSupported || Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { } activity)
            {
                return;
            }

            var state = (_isEnabled, _isPlaying, AspectKey);

            if (state == _applied)
            {
                return;
            }

            try
            {
                activity.SetPictureInPictureParams(BuildParams(activity));
                _applied = state;
            }
            catch (Java.Lang.RuntimeException ex)
            {
                Debug.WriteLine($"[PiP] Parametrlar o'rnatilmadi: {ex}");
            }
        }

        [SupportedOSPlatform("android26.0")]
        private static PictureInPictureParams BuildParams(Android.App.Activity activity)
        {
            var actions = new List<RemoteAction>
            {
                CreateAction(activity, PictureInPictureCommand.Rewind, Resource.Drawable.ic_rewind, L.Get("10 s orqaga")),
                _isPlaying
                    ? CreateAction(activity, PictureInPictureCommand.PlayPause, Resource.Drawable.ic_pause, L.Get("Pauza"))
                    : CreateAction(activity, PictureInPictureCommand.PlayPause, Resource.Drawable.ic_play, L.Get("Davom ettirish")),
                CreateAction(activity, PictureInPictureCommand.Forward, Resource.Drawable.ic_forward, L.Get("10 s oldinga"))
            };

            var builder = new PictureInPictureParams.Builder();
            builder.SetAspectRatio(new Rational(AspectKey, 1000));
            builder.SetActions(actions);

            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                // Film o'ynab turganda "Home" (imo-ishora bilan ham) bosilsa — tizim o'zi silliq animatsiya bilan o'tkazadi.
                builder.SetAutoEnterEnabled(_isEnabled && _isPlaying);

                // Video uchun tavsiya etilgan: oyna o'lchami o'zgarganda eski va yangi kadr ustma-ust chiqmaydi.
                builder.SetSeamlessResizeEnabled(false);
            }

            return builder.Build()!;
        }

        [SupportedOSPlatform("android26.0")]
        private static RemoteAction CreateAction(Context context, PictureInPictureCommand command, int icon, string title)
        {
            var intent = new Intent(CommandAction);
            intent.SetPackage(context.PackageName);
            intent.PutExtra(CommandExtra, (int)command);

            // Har buyruqning o'z requestCode'i — aks holda tizim PendingIntent'larni bitta deb hisoblaydi.
            var pendingIntent = PendingIntent.GetBroadcast(context, (int)command, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

            return new RemoteAction(Icon.CreateWithResource(context, icon), title, title, pendingIntent);
        }

        private sealed class CommandReceiver : BroadcastReceiver
        {
            public override void OnReceive(Context? context, Intent? intent)
            {
                var command = (PictureInPictureCommand)(intent?.GetIntExtra(CommandExtra, -1) ?? -1);

                if (Enum.IsDefined(command))
                {
                    CommandReceived?.Invoke(null, command);
                }
            }
        }
#elif WINDOWS
        private const double MinClientDipWidth = 136.0;
        private const double MinClientDipHeight = 80.0;
        private const string PrefPipLeft = "PipWinLeft";
        private const string PrefPipTop = "PipWinTop";
        private const string PrefPipWidth = "PipWinWidth";
        private const string PrefPipHeight = "PipWinHeight";
        private const uint WmGetMinMaxInfo = 0x0024;
        private const uint WmNcLButtonDown = 0x00A1;
        private const uint WmSizing = 0x0214;
        private const uint WmEnterSizeMove = 0x0231;
        private const uint WmExitSizeMove = 0x0232;
        private const int HtCaption = 2;
        private const int VkLButton = 0x01;
        private const int VkControl = 0x11;
        private const int DwmwaTransitionsForceDisabled = 3;
        internal const int HitLeft = 10;
        internal const int HitRight = 11;
        internal const int HitTop = 12;
        internal const int HitTopLeft = 13;
        internal const int HitTopRight = 14;
        internal const int HitBottom = 15;
        internal const int HitBottomLeft = 16;
        internal const int HitBottomRight = 17;
        private const nuint SubclassId = 0x57545049;

        private static Microsoft.UI.Windowing.AppWindow? _appWindow;
        private static global::Windows.Graphics.RectInt32? _savedBounds;
        private static global::Windows.Graphics.RectInt32? _deferredPipBounds;
        private static Microsoft.UI.Xaml.Media.SystemBackdrop? _savedBackdrop;
        private static readonly List<(Microsoft.UI.Xaml.UIElement Element, Microsoft.UI.Xaml.Controls.RowDefinition? Row)> _hiddenChrome = [];
        private static readonly List<(Microsoft.UI.Xaml.FrameworkElement Element, Microsoft.UI.Xaml.Thickness SavedMargin, long Token)> _guardedContentGrids = [];
        private static bool _suppressMarginGuard;
        private static bool _inSizeMove;
        private static bool _dragPending;
        private static int _dragFrameW;
        private static int _dragFrameH;
        private static double _dragAspect = 16 / 9.0;
        private static double _dragMinW;
        private static double _dragMaxW;
        private static double _dragScale = 1.0;
        private static int? _savedMinWidth;
        private static int? _savedMinHeight;
        private static bool _wasFullScreen;
        private static bool _isPipFullScreen;
        private static bool _isEnabled;
        private static bool _updatingPresenter;
        private static double _aspectRatio = 16 / 9.0;
        private static double _appliedAspect;
        private static double _customClientWidthDip;
        private static IntPtr _subclassedHwnd;

        internal static bool IsPipFullScreen => IsActive && _isPipFullScreen;

        private static bool WindowsSupported =>
            DeviceInfo.Current.Idiom == DeviceIdiom.Desktop;

        private static Microsoft.UI.Xaml.Window? GetPlatformWindow() =>
            Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;

        private static Microsoft.UI.Windowing.AppWindow? GetAppWindow() =>
            GetPlatformWindow()?.AppWindow;

        private static double GetWindowScale() =>
            GetPlatformWindow()?.Content?.XamlRoot?.RasterizationScale ?? 1.0;

        private static double ClampAspect(double aspectRatio) =>
            Math.Clamp(aspectRatio > 0 ? aspectRatio : 16 / 9.0, 0.4, 3.0);

        private static void SetWindowTransitionsDisabled(IntPtr hwnd, bool disabled)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                var value = disabled ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DwmwaTransitionsForceDisabled, ref value, sizeof(int));
            }
            catch
            {
            }
        }

        internal static void TogglePipFullScreen()
        {
            if (!IsActive || _appWindow is not { } appWindow) return;

            var hwnd = _subclassedHwnd != IntPtr.Zero ? _subclassedHwnd : (GetPlatformWindow() is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : IntPtr.Zero);
            _updatingPresenter = true;
            SetWindowTransitionsDisabled(hwnd, true);
            try
            {
                if (!_isPipFullScreen)
                {
                    _deferredPipBounds = new global::Windows.Graphics.RectInt32(
                        appWindow.Position.X, appWindow.Position.Y, appWindow.Size.Width, appWindow.Size.Height);
                    ClearNonClientResizeRegions(appWindow);
                    appWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
                    _isPipFullScreen = true;
                }
                else
                {
                    appWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
                    if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                    {
                        presenter.IsMinimizable = false;
                        presenter.IsMaximizable = false;
                        presenter.IsResizable = true;
                        presenter.IsAlwaysOnTop = true;
                        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
                        var scale = GetWindowScale();
                        presenter.PreferredMinimumWidth = (int)Math.Round(MinClientDipWidth * scale);
                        presenter.PreferredMinimumHeight = (int)Math.Round(MinClientDipHeight * scale);
                    }

                    if (_deferredPipBounds is { Width: > 0, Height: > 0 } rect)
                    {
                        appWindow.MoveAndResize(rect);
                    }

                    _deferredPipBounds = null;
                    _isPipFullScreen = false;
                    UpdateNonClientResizeRegions(appWindow);
                }
            }
            finally
            {
                SetWindowTransitionsDisabled(hwnd, false);
                _updatingPresenter = false;
            }

            Changed?.Invoke(null, EventArgs.Empty);
        }

        internal static void BeginDragMove() => EnqueueNcDrag(HtCaption, snapCtrlMove: true);

        internal static void BeginDragResize(int hitTest)
        {
            if (hitTest >= HitLeft && hitTest <= HitBottomRight)
            {
                EnqueueNcDrag(hitTest, snapCtrlMove: false);
            }
        }

        private static void EnqueueNcDrag(int hitTest, bool snapCtrlMove)
        {
            if (!IsActive || _isPipFullScreen || _dragPending || _subclassedHwnd == IntPtr.Zero) return;
            if ((GetAsyncKeyState(VkLButton) & 0x8000) == 0) return;
            var window = GetPlatformWindow();
            if (window?.DispatcherQueue is not { } dq) return;

            _dragPending = true;
            dq.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
            {
                _dragPending = false;
                if (!IsActive || _isPipFullScreen || _subclassedHwnd == IntPtr.Zero || _appWindow is not { } appWindow) return;
                if ((GetAsyncKeyState(VkLButton) & 0x8000) == 0) return;

                var startX = appWindow.Position.X;
                var startY = appWindow.Position.Y;
                var lParam = GetCursorPos(out var pt)
                    ? new IntPtr((pt.Y << 16) | (pt.X & 0xFFFF))
                    : IntPtr.Zero;

                ReleaseCapture();
                SendMessage(_subclassedHwnd, WmNcLButtonDown, new IntPtr(hitTest), lParam);

                if (snapCtrlMove && (GetAsyncKeyState(VkControl) & 0x8000) != 0)
                {
                    SnapAfterDrag(appWindow, startX, startY);
                }

                UpdateNonClientResizeRegions(appWindow);
                SavePipPosition(appWindow);
            });
        }

        private static void SnapAfterDrag(Microsoft.UI.Windowing.AppWindow appWindow, int startX, int startY)
        {
            var curX = appWindow.Position.X;
            var curY = appWindow.Position.Y;
            var deltaX = startX - curX;
            var deltaY = startY - curY;
            if (deltaX == 0 && deltaY == 0) return;

            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(appWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
            var centerX = curX + appWindow.Size.Width / 2.0;
            var centerY = curY + appWindow.Size.Height / 2.0;
            var halfX = area.X + area.Width / 2.0;
            var halfY = area.Y + area.Height / 2.0;

            var topHalf = centerY < halfY;
            var rightHalf = centerX >= halfX;

            string dir = Math.Abs(deltaX) >= Math.Abs(deltaY)
                ? (deltaX < 0 ? "right" : "left")
                : (deltaY < 0 ? "down" : "up");

            if (dir == "right") rightHalf = true;
            else if (dir == "left") rightHalf = false;
            else if (dir == "down") topHalf = false;
            else if (dir == "up") topHalf = true;

            var x = rightHalf ? area.X + area.Width - appWindow.Size.Width : area.X;
            var y = topHalf ? area.Y : area.Y + area.Height - appWindow.Size.Height;
            appWindow.Move(new global::Windows.Graphics.PointInt32(x, y));
        }

        private static void SavePipPosition(Microsoft.UI.Windowing.AppWindow appWindow)
        {
            if (!IsActive || _isPipFullScreen || appWindow.ClientSize.Width <= 0 || appWindow.ClientSize.Height <= 0) return;
            Preferences.Default.Set(PrefPipLeft, appWindow.Position.X);
            Preferences.Default.Set(PrefPipTop, appWindow.Position.Y);
            Preferences.Default.Set(PrefPipWidth, appWindow.ClientSize.Width);
            Preferences.Default.Set(PrefPipHeight, appWindow.ClientSize.Height);
        }

        private static void ApplyPipBounds(Microsoft.UI.Windowing.AppWindow appWindow, double aspectRatio, bool initialOpen)
        {
            var scale = GetWindowScale();
            var minW = Math.Max(1, (int)Math.Round(MinClientDipWidth * scale));
            var minH = Math.Max(1, (int)Math.Round(MinClientDipHeight * scale));

            var savedLeft = Preferences.Default.Get(PrefPipLeft, int.MinValue);
            var savedTop = Preferences.Default.Get(PrefPipTop, int.MinValue);
            var savedW = Preferences.Default.Get(PrefPipWidth, 0);
            var savedH = Preferences.Default.Get(PrefPipHeight, 0);

            int clientW = 0;
            int clientH = 0;
            int targetX = 0;
            int targetY = 0;
            bool useSavedPlacement = false;

            Microsoft.UI.Windowing.DisplayArea area;
            if (initialOpen && savedLeft != int.MinValue && savedTop != int.MinValue && savedW > 0 && savedH > 0)
            {
                var center = new global::Windows.Graphics.PointInt32(savedLeft + savedW / 2, savedTop + savedH / 2);
                area = Microsoft.UI.Windowing.DisplayArea.GetFromPoint(center, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
                var work = area.WorkArea;
                if (center.X >= work.X && center.X <= work.X + work.Width && center.Y >= work.Y && center.Y <= work.Y + work.Height)
                {
                    clientH = Math.Clamp(savedH, minH, (int)Math.Round(work.Height * 0.85));
                    clientW = Math.Max(minW, (int)Math.Round(clientH * aspectRatio));
                    if (clientW > work.Width * 0.85)
                    {
                        clientW = (int)Math.Round(work.Width * 0.85);
                        clientH = Math.Max(minH, (int)Math.Round(clientW / aspectRatio));
                    }

                    targetX = savedLeft;
                    targetY = savedTop;
                    // Firefox WIGGLE_ROOM right-edge snap
                    var wiggle = (int)Math.Round(5 * scale);
                    var rightEdge = work.X + work.Width;
                    var distFromRight = rightEdge - (targetX + clientW);
                    if (distFromRight > 0 && distFromRight <= wiggle + (savedW - clientW))
                    {
                        targetX += distFromRight;
                    }
                    useSavedPlacement = true;
                }
            }

            area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(appWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            var screen = area.WorkArea;

            if (!useSavedPlacement)
            {
                if (!initialOpen && _customClientWidthDip > 0)
                {
                    var maxW = (int)Math.Round(screen.Width * 0.85);
                    var maxH = (int)Math.Round(screen.Height * 0.85);
                    clientW = Math.Clamp((int)Math.Round(_customClientWidthDip * scale), minW, maxW);
                    clientH = Math.Max(minH, (int)Math.Round(clientW / aspectRatio));
                    if (clientH > maxH)
                    {
                        clientH = maxH;
                        clientW = Math.Max(minW, (int)Math.Round(clientH * aspectRatio));
                    }
                }
                else
                {
                    // Firefox default fitToScreen: max 1/3 screen width, max 1/4 screen height, bottom-right
                    var maxW = Math.Max(minW, screen.Width / 3);
                    var maxH = Math.Max(minH, screen.Height / 4);
                    if (aspectRatio >= (double)maxW / maxH)
                    {
                        clientW = maxW;
                        clientH = Math.Max(minH, (int)Math.Round(clientW / aspectRatio));
                    }
                    else
                    {
                        clientH = maxH;
                        clientW = Math.Max(minW, (int)Math.Round(clientH * aspectRatio));
                    }
                }
            }

            var prevRight = appWindow.Position.X + appWindow.Size.Width;
            var prevBottom = appWindow.Position.Y + appWindow.Size.Height;

            _updatingPresenter = true;
            try
            {
                var frameW = Math.Max(0, appWindow.Size.Width - appWindow.ClientSize.Width);
                var frameH = Math.Max(0, appWindow.Size.Height - appWindow.ClientSize.Height);
                var outerW = clientW + frameW;
                var outerH = clientH + frameH;

                void ComputeClampedPosition(int w, int h, out int ox, out int oy)
                {
                    if (useSavedPlacement)
                    {
                        ox = Math.Clamp(targetX, screen.X, Math.Max(screen.X, screen.X + screen.Width - w));
                        oy = Math.Clamp(targetY, screen.Y, Math.Max(screen.Y, screen.Y + screen.Height - h));
                    }
                    else if (initialOpen)
                    {
                        ox = screen.X + screen.Width - w;
                        oy = screen.Y + screen.Height - h;
                    }
                    else
                    {
                        ox = Math.Clamp(prevRight - w, screen.X, Math.Max(screen.X, screen.X + screen.Width - w));
                        oy = Math.Clamp(prevBottom - h, screen.Y, Math.Max(screen.Y, screen.Y + screen.Height - h));
                    }
                }

                ComputeClampedPosition(outerW, outerH, out var x, out var y);
                appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(x, y, outerW, outerH));

                var actualClient = appWindow.ClientSize;
                if (actualClient.Width != clientW || actualClient.Height != clientH)
                {
                    outerW = Math.Max(1, appWindow.Size.Width + (clientW - actualClient.Width));
                    outerH = Math.Max(1, appWindow.Size.Height + (clientH - actualClient.Height));
                    ComputeClampedPosition(outerW, outerH, out x, out y);
                    appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(x, y, outerW, outerH));
                }
            }
            finally
            {
                _updatingPresenter = false;
            }

            _appliedAspect = aspectRatio;
            if (scale > 0) _customClientWidthDip = appWindow.ClientSize.Width / scale;
        }

        private static void UpdateNonClientResizeRegions(Microsoft.UI.Windowing.AppWindow appWindow)
        {
            try
            {
                var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(appWindow.Id);
                var scale = GetWindowScale();
                var edge = Math.Max(6, (int)Math.Round(10 * scale));
                var cornerBtn = Math.Max(42, (int)Math.Round(46 * scale));
                var w = appWindow.ClientSize.Width;
                var h = appWindow.ClientSize.Height;
                if (w <= 0 || h <= 0) return;

                source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.LeftBorder,
                    h > cornerBtn
                        ? [new global::Windows.Graphics.RectInt32(0, cornerBtn, Math.Min(edge, w), h - cornerBtn)]
                        : Array.Empty<global::Windows.Graphics.RectInt32>());
                source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.BottomBorder,
                    [new global::Windows.Graphics.RectInt32(0, Math.Max(0, h - edge), w, Math.Min(edge, h))]);
                source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.TopBorder,
                    w > cornerBtn * 2
                        ? [new global::Windows.Graphics.RectInt32(cornerBtn, 0, w - cornerBtn * 2, Math.Min(edge, h))]
                        : Array.Empty<global::Windows.Graphics.RectInt32>());
                source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.RightBorder,
                    h > cornerBtn
                        ? [new global::Windows.Graphics.RectInt32(Math.Max(0, w - edge), cornerBtn, Math.Min(edge, w), h - cornerBtn)]
                        : Array.Empty<global::Windows.Graphics.RectInt32>());
            }
            catch
            {
            }
        }

        private static void ClearNonClientResizeRegions(Microsoft.UI.Windowing.AppWindow appWindow)
        {
            try
            {
                var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(appWindow.Id);
                source.ClearRegionRects(Microsoft.UI.Input.NonClientRegionKind.LeftBorder);
                source.ClearRegionRects(Microsoft.UI.Input.NonClientRegionKind.RightBorder);
                source.ClearRegionRects(Microsoft.UI.Input.NonClientRegionKind.TopBorder);
                source.ClearRegionRects(Microsoft.UI.Input.NonClientRegionKind.BottomBorder);
            }
            catch
            {
            }
        }

        private static unsafe void AttachSubclass(Microsoft.UI.Xaml.Window window)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (hwnd == IntPtr.Zero || _subclassedHwnd == hwnd) return;
            DetachSubclass();
            if (SetWindowSubclass(hwnd, &SubclassProc, SubclassId, 0))
            {
                _subclassedHwnd = hwnd;
            }
        }

        private static unsafe void DetachSubclass()
        {
            if (_subclassedHwnd == IntPtr.Zero) return;
            RemoveWindowSubclass(_subclassedHwnd, &SubclassProc, SubclassId);
            _subclassedHwnd = IntPtr.Zero;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, nuint uIdSubclass, nuint dwRefData)
        {
            if (IsActive && !_isPipFullScreen && _appWindow is { } appWindow)
            {
                if (msg == WmEnterSizeMove)
                {
                    _inSizeMove = true;
                    CacheDragSizingMetrics(appWindow);
                }
                else if (msg == WmExitSizeMove)
                {
                    _inSizeMove = false;
                    var scale = _dragScale > 0 ? _dragScale : GetWindowScale();
                    if (appWindow.ClientSize.Width > 0 && scale > 0)
                    {
                        _customClientWidthDip = appWindow.ClientSize.Width / scale;
                    }
                    UpdateNonClientResizeRegions(appWindow);
                    SavePipPosition(appWindow);
                }
                else if (msg == WmGetMinMaxInfo && lParam != IntPtr.Zero)
                {
                    var result = DefSubclassProc(hWnd, msg, wParam, lParam);
                    var scale = _inSizeMove ? _dragScale : GetWindowScale();
                    var frameW = _inSizeMove ? _dragFrameW : Math.Max(0, appWindow.Size.Width - appWindow.ClientSize.Width);
                    var frameH = _inSizeMove ? _dragFrameH : Math.Max(0, appWindow.Size.Height - appWindow.ClientSize.Height);
                    Marshal.WriteInt32(lParam, 24, (int)Math.Round(MinClientDipWidth * scale) + frameW);
                    Marshal.WriteInt32(lParam, 28, (int)Math.Round(MinClientDipHeight * scale) + frameH);
                    return result;
                }
                else if (msg == WmSizing && lParam != IntPtr.Zero)
                {
                    ApplyAspectRatioToSizingRect(appWindow, wParam.ToInt32(), lParam);
                    return new IntPtr(1);
                }
            }

            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }

        private static void CacheDragSizingMetrics(Microsoft.UI.Windowing.AppWindow appWindow)
        {
            _dragScale = GetWindowScale();
            _dragFrameW = Math.Max(0, appWindow.Size.Width - appWindow.ClientSize.Width);
            _dragFrameH = Math.Max(0, appWindow.Size.Height - appWindow.ClientSize.Height);
            _dragAspect = ClampAspect(_aspectRatio);
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(appWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            _dragMinW = Math.Max(MinClientDipWidth * _dragScale, (MinClientDipHeight * _dragScale) * _dragAspect);
            _dragMaxW = Math.Max(_dragMinW, Math.Min(area.WorkArea.Width * 0.85, (area.WorkArea.Height * 0.85) * _dragAspect));
        }

        private static void ApplyAspectRatioToSizingRect(Microsoft.UI.Windowing.AppWindow appWindow, int edge, IntPtr rectPtr)
        {
            if (!_inSizeMove)
            {
                CacheDragSizingMetrics(appWindow);
            }

            var left = Marshal.ReadInt32(rectPtr, 0);
            var top = Marshal.ReadInt32(rectPtr, 4);
            var right = Marshal.ReadInt32(rectPtr, 8);
            var bottom = Marshal.ReadInt32(rectPtr, 12);

            var frameW = _dragFrameW;
            var frameH = _dragFrameH;
            var clientW = Math.Max(1.0, (right - left) - frameW);
            var clientH = Math.Max(1.0, (bottom - top) - frameH);

            var aspect = _dragAspect;
            var minW = _dragMinW;
            var maxW = _dragMaxW;

            if (edge is HitTop or HitBottom)
            {
                clientW = Math.Clamp(clientH * aspect, minW, maxW);
            }
            else
            {
                clientW = Math.Clamp(clientW, minW, maxW);
            }

            var finalClientW = Math.Max(1, (int)Math.Round(clientW));
            var finalClientH = Math.Max(1, (int)Math.Round(finalClientW / aspect));
            var outerW = finalClientW + frameW;
            var outerH = finalClientH + frameH;

            if (edge is HitLeft or HitTopLeft or HitBottomLeft)
            {
                left = right - outerW;
            }
            else
            {
                right = left + outerW;
            }

            if (edge is HitTop or HitTopLeft or HitTopRight)
            {
                top = bottom - outerH;
            }
            else
            {
                bottom = top + outerH;
            }

            Marshal.WriteInt32(rectPtr, 0, left);
            Marshal.WriteInt32(rectPtr, 4, top);
            Marshal.WriteInt32(rectPtr, 8, right);
            Marshal.WriteInt32(rectPtr, 12, bottom);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Win32Point
        {
            public int X;
            public int Y;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern unsafe bool SetWindowSubclass(
            IntPtr hWnd,
            delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, nuint, nuint, IntPtr> pfnSubclass,
            nuint uIdSubclass,
            nuint dwRefData);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern unsafe bool RemoveWindowSubclass(
            IntPtr hWnd,
            delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, nuint, nuint, IntPtr> pfnSubclass,
            nuint uIdSubclass);

        [DllImport("comctl32.dll")]
        private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Win32Point lpPoint);

        private static void ExitWindows(bool restoreFullScreen)
        {
            var appWindow = _appWindow ?? GetAppWindow();
            if (appWindow != null && IsActive && !_isPipFullScreen)
            {
                SavePipPosition(appWindow);
            }

            var saved = _savedBounds;
            var wasFull = _wasFullScreen;
            var savedBackdrop = _savedBackdrop;
            var savedMinWidth = _savedMinWidth;
            var savedMinHeight = _savedMinHeight;
            _savedBounds = null;
            _deferredPipBounds = null;
            _savedBackdrop = null;
            _savedMinWidth = null;
            _savedMinHeight = null;
            _wasFullScreen = false;
            _isPipFullScreen = false;
            _inSizeMove = false;
            _dragPending = false;

            var hwnd = _subclassedHwnd != IntPtr.Zero ? _subclassedHwnd : (GetPlatformWindow() is { } pw ? WinRT.Interop.WindowNative.GetWindowHandle(pw) : IntPtr.Zero);
            DetachSubclass();

            if (appWindow != null)
            {
                ClearNonClientResizeRegions(appWindow);
                _updatingPresenter = true;
                SetWindowTransitionsDisabled(hwnd, true);
                try
                {
                    if (GetPlatformWindow() is { } window && savedBackdrop != null)
                    {
                        window.SystemBackdrop = savedBackdrop;
                    }

                    if (appWindow.Presenter.Kind != Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped)
                    {
                        appWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
                    }

                    if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                    {
                        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: true);
                        presenter.IsAlwaysOnTop = false;
                        presenter.IsMinimizable = true;
                        presenter.IsMaximizable = true;
                        presenter.IsResizable = true;
                        presenter.PreferredMinimumWidth = savedMinWidth ?? 760;
                        presenter.PreferredMinimumHeight = savedMinHeight ?? 540;
                    }

                    if (saved is { Width: > 0, Height: > 0 } rect)
                    {
                        appWindow.MoveAndResize(rect);
                    }

                    RestoreWindowChrome(appWindow);

                    if (restoreFullScreen && wasFull)
                    {
                        if (Application.Current?.Windows.FirstOrDefault()?.TitleBar is TitleBar fsTitleBar)
                        {
                            fsTitleBar.IsVisible = false;
                        }
                        appWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
                    }
                }
                finally
                {
                    SetWindowTransitionsDisabled(hwnd, false);
                    _updatingPresenter = false;
                }
            }

            if (IsActive)
            {
                IsActive = false;
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }

        private static void OnAppWindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
        {
            if (_updatingPresenter || !IsActive)
            {
                return;
            }

            if (args.DidPresenterChange && !_isPipFullScreen && sender.Presenter.Kind != Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped)
            {
                DetachSubclass();
                ClearNonClientResizeRegions(sender);
                if (GetPlatformWindow() is { } window && _savedBackdrop != null)
                {
                    window.SystemBackdrop = _savedBackdrop;
                }
                _savedBounds = null;
                _deferredPipBounds = null;
                _savedBackdrop = null;
                _savedMinWidth = null;
                _savedMinHeight = null;
                _wasFullScreen = false;
                _isPipFullScreen = false;
                _inSizeMove = false;
                _dragPending = false;
                IsActive = false;
                Changed?.Invoke(null, EventArgs.Empty);
                return;
            }

            if (args.DidSizeChange && !_isPipFullScreen && !_inSizeMove)
            {
                var scale = GetWindowScale();
                if (sender.ClientSize.Width > 0 && scale > 0)
                {
                    _customClientWidthDip = sender.ClientSize.Width / scale;
                }

                UpdateNonClientResizeRegions(sender);
            }
        }

        private static void HideWindowChrome(Microsoft.UI.Xaml.Window window, Microsoft.UI.Windowing.AppWindow appWindow)
        {
            _hiddenChrome.Clear();
            if (Application.Current?.Windows.FirstOrDefault()?.TitleBar is TitleBar titleBar)
            {
                titleBar.IsVisible = false;
                titleBar.HeightRequest = 0;
            }

            try
            {
                window.ExtendsContentIntoTitleBar = true;
                appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                appWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Collapsed;
            }
            catch
            {
            }

            if (window.Content is not Microsoft.UI.Xaml.DependencyObject root) return;
            FindAndCollapseTitleBar(root, depth: 0);
        }

        private static void FindAndCollapseTitleBar(Microsoft.UI.Xaml.DependencyObject parent, int depth)
        {
            if (depth > 16) return;
            var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is Microsoft.UI.Xaml.FrameworkElement fe)
                {
                    if (fe.GetType().Name.Contains("TitleBar", StringComparison.OrdinalIgnoreCase)
                        || fe.Name.Contains("TitleBar", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(fe), "AppTitleBar", StringComparison.Ordinal))
                    {
                        Microsoft.UI.Xaml.Controls.RowDefinition? row = null;
                        if (parent is Microsoft.UI.Xaml.Controls.Grid grid)
                        {
                            var rIdx = Microsoft.UI.Xaml.Controls.Grid.GetRow(fe);
                            if (rIdx >= 0 && rIdx < grid.RowDefinitions.Count)
                            {
                                row = grid.RowDefinitions[rIdx];
                                row.Height = new Microsoft.UI.Xaml.GridLength(0);
                            }
                        }
                        fe.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                        _hiddenChrome.Add((fe, row));
                        continue;
                    }

                    if (fe.Name == "ContentGrid")
                    {
                        var savedMargin = fe.Margin;
                        if (savedMargin.Top != 0)
                        {
                            _suppressMarginGuard = true;
                            try { fe.Margin = new Microsoft.UI.Xaml.Thickness(savedMargin.Left, 0, savedMargin.Right, savedMargin.Bottom); }
                            finally { _suppressMarginGuard = false; }
                        }
                        var token = fe.RegisterPropertyChangedCallback(
                            Microsoft.UI.Xaml.FrameworkElement.MarginProperty,
                            OnShellContentMarginChanged);
                        _guardedContentGrids.Add((fe, savedMargin, token));
                    }
                }

                FindAndCollapseTitleBar(child, depth + 1);
            }
        }

        private static void OnShellContentMarginChanged(Microsoft.UI.Xaml.DependencyObject sender, Microsoft.UI.Xaml.DependencyProperty dp)
        {
            if (_suppressMarginGuard || !IsActive || sender is not Microsoft.UI.Xaml.FrameworkElement fe || fe.Margin.Top == 0)
                return;

            for (int i = 0; i < _guardedContentGrids.Count; i++)
            {
                if (ReferenceEquals(_guardedContentGrids[i].Element, fe))
                {
                    _guardedContentGrids[i] = (fe, fe.Margin, _guardedContentGrids[i].Token);
                    break;
                }
            }

            _suppressMarginGuard = true;
            try { fe.Margin = new Microsoft.UI.Xaml.Thickness(fe.Margin.Left, 0, fe.Margin.Right, fe.Margin.Bottom); }
            finally { _suppressMarginGuard = false; }
        }

        private static void RestoreWindowChrome(Microsoft.UI.Windowing.AppWindow appWindow)
        {
            _suppressMarginGuard = true;
            try
            {
                foreach (var (element, savedMargin, token) in _guardedContentGrids)
                {
                    if (token != 0)
                    {
                        element.UnregisterPropertyChangedCallback(
                            Microsoft.UI.Xaml.FrameworkElement.MarginProperty, token);
                    }
                    element.Margin = savedMargin;
                }
            }
            finally
            {
                _suppressMarginGuard = false;
            }
            _guardedContentGrids.Clear();

            foreach (var (element, row) in _hiddenChrome)
            {
                element.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                if (row != null)
                {
                    row.Height = Microsoft.UI.Xaml.GridLength.Auto;
                }
            }
            _hiddenChrome.Clear();

            try
            {
                appWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Standard;
            }
            catch
            {
            }

            if (Application.Current?.Windows.FirstOrDefault()?.TitleBar is TitleBar titleBar)
            {
                titleBar.HeightRequest = 32;
                titleBar.IsVisible = true;
            }
        }
#endif
    }
}
