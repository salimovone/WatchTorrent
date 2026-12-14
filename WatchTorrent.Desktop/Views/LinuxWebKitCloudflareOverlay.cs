using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using TorrentReader.Http;
using WatchTorrent.Platform;

namespace WatchTorrent.Desktop.Views;

internal sealed class LinuxWebKitCloudflareOverlay : UserControl
{
    private readonly Uri _url;
    private readonly WebKitNativeHost _host;
    private readonly DispatcherTimer _pumpTimer;
    private readonly DispatcherTimer _checkTimer;
    private readonly TextBlock _statusText;
    private readonly Border _helpBanner;
    private readonly TaskCompletionSource<(bool Handled, CloudflareClearance? Clearance)> _tcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool _checking;
    private bool _closed;
    private int _readyChecks;
    private DateTime _attemptStartedAt = DateTime.UtcNow;

    private LinuxWebKitCloudflareOverlay(Uri url)
    {
        _url = url;
        _host = new WebKitNativeHost(url);
        _host.InitFailed += () => Complete(false, null);

        Content = CloudflareOverlayShell.BuildChrome(
            _host,
            Navigate,
            ResetAndNavigate,
            () => Complete(true, null),
            out _statusText,
            out _helpBanner);

        // GTK/WebKit voqealarini bloklamaydigan gtk_main_context orqali Avalonia UI oqimining o'zida yuritamiz.
        _pumpTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _pumpTimer.Tick += (_, _) => _host.PumpEvents();

        _checkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _checkTimer.Tick += (_, _) => CheckReady();

        Loaded += (_, _) =>
        {
            if (!_closed)
            {
                _pumpTimer.Start();
                _checkTimer.Start();
            }
        };
        Unloaded += (_, _) => Shutdown();
    }

    public static async Task<(bool Handled, CloudflareClearance? Clearance)> TrySolveAsync(MainWindow owner, Uri url)
    {
        if (!OperatingSystem.IsLinux() || !LinuxWebKitInterop.EnsureInitialized())
        {
            return (false, null);
        }

        var overlay = new LinuxWebKitCloudflareOverlay(url);
        owner.ShowCloudflareOverlay(overlay, () => overlay.Complete(true, null));
        try
        {
            return await overlay._tcs.Task;
        }
        finally
        {
            overlay.Shutdown();
            owner.HideCloudflareOverlay();
        }
    }

    private void Complete(bool handled, CloudflareClearance? clearance)
    {
        if (_closed) return;
        _tcs.TrySetResult((handled, clearance));
        Shutdown();
    }

    private void Shutdown()
    {
        if (_closed) return;
        _closed = true;
        _checkTimer.Stop();
        _pumpTimer.Stop();
        _host.DisposeNative();
        _tcs.TrySetResult((true, null));
    }

    private void Navigate()
    {
        if (_closed) return;
        _readyChecks = 0;
        _attemptStartedAt = DateTime.UtcNow;
        _helpBanner.IsVisible = false;
        _host.Navigate(_url.ToString());
    }

    private void ResetAndNavigate()
    {
        if (_closed) return;
        _readyChecks = 0;
        _attemptStartedAt = DateTime.UtcNow;
        _helpBanner.IsVisible = false;
        _host.ClearCookiesAndNavigate(_url.ToString());
    }

    private void CheckReady()
    {
        if (_closed || _checking) return;
        if (!_host.IsPageReady(out var checkUri))
        {
            _readyChecks = 0;
            if (DateTime.UtcNow - _attemptStartedAt > CloudflareOverlayShell.HelpDelay)
            {
                _helpBanner.IsVisible = true;
            }
            return;
        }

        var authority = Uri.TryCreate(checkUri, UriKind.Absolute, out var currentUri)
            ? currentUri.GetLeftPart(UriPartial.Authority)
            : _url.GetLeftPart(UriPartial.Authority);

        _checking = true;
        _host.RequestCookies(authority, (cookieHeader, userAgent) =>
        {
            _checking = false;
            if (_closed) return;

            if (!CloudflareOverlayShell.ShouldAcceptCookies(cookieHeader, ref _readyChecks))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(userAgent))
            {
                return;
            }

            Complete(true, new CloudflareClearance(userAgent, cookieHeader));
        });
    }

    private sealed class WebKitNativeHost : NativeControlHost
    {
        private readonly Uri _initialUrl;
        private IntPtr _plug;
        private IntPtr _webView;
        private IntPtr _gdkWindow;
        private IntPtr _settings;
        private IntPtr _cookieManager;
        private IntPtr _context;
        private bool _disposed;

        public event Action? InitFailed;

        public WebKitNativeHost(Uri initialUrl)
        {
            _initialUrl = initialUrl;
            SizeChanged += (_, _) => SyncSize();
        }

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            if (!OperatingSystem.IsLinux()
                || parent.HandleDescriptor != "XID"
                || parent.Handle == IntPtr.Zero
                || !LinuxWebKitInterop.TryCreateEmbeddedWebView(
                    parent.Handle,
                    _initialUrl.ToString(),
                    out _plug,
                    out _webView,
                    out _gdkWindow,
                    out _settings,
                    out _cookieManager,
                    out _context,
                    out var xid))
            {
                Dispatcher.UIThread.Post(() => InitFailed?.Invoke());
                return base.CreateNativeControlCore(parent);
            }

            Dispatcher.UIThread.Post(SyncSize);
            return new PlatformHandle((IntPtr)(nint)xid, "XID");
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            base.DestroyNativeControlCore(control);
            DestroyPlug();
        }

        public void PumpEvents()
        {
            if (!_disposed && _plug != IntPtr.Zero)
            {
                LinuxWebKitInterop.PumpEvents();
            }
        }

        public void Navigate(string url)
        {
            if (!_disposed && _webView != IntPtr.Zero)
            {
                LinuxWebKitInterop.LoadUri(_webView, url);
            }
        }

        public void ClearCookiesAndNavigate(string url)
        {
            if (_disposed || _webView == IntPtr.Zero) return;
            LinuxWebKitInterop.ClearSiteData(_context, _cookieManager);
            LinuxWebKitInterop.LoadUri(_webView, url);
        }

        public bool IsPageReady(out string? currentUri)
        {
            currentUri = null;
            if (_disposed || _webView == IntPtr.Zero) return false;
            return LinuxWebKitInterop.IsPageReady(_webView, out currentUri);
        }

        public void RequestCookies(string authority, Action<string, string?> callback)
        {
            if (_disposed || _cookieManager == IntPtr.Zero || _settings == IntPtr.Zero)
            {
                callback(string.Empty, null);
                return;
            }

            LinuxWebKitInterop.GetCookiesAsync(_cookieManager, _settings, authority, () => _disposed, callback);
        }

        public void DisposeNative()
        {
            _disposed = true;
            _webView = IntPtr.Zero;
            _gdkWindow = IntPtr.Zero;
            _settings = IntPtr.Zero;
            _cookieManager = IntPtr.Zero;
            _context = IntPtr.Zero;
        }

        private void DestroyPlug()
        {
            DisposeNative();
            var plug = _plug;
            _plug = IntPtr.Zero;
            if (plug != IntPtr.Zero)
            {
                LinuxWebKitInterop.DestroyWidget(plug);
            }
        }

        private void SyncSize()
        {
            if (_disposed || _gdkWindow == IntPtr.Zero) return;
            var scale = (TopLevel.GetTopLevel(this) ?? VisualRoot as TopLevel)?.RenderScaling ?? 1.0;
            var width = Math.Max(1, (int)Math.Ceiling(Bounds.Width * scale));
            var height = Math.Max(1, (int)Math.Ceiling(Bounds.Height * scale));
            LinuxWebKitInterop.ResizeGdkWindow(_gdkWindow, _plug, width, height);
        }
    }
}

internal static class LinuxWebKitInterop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GList
    {
        public IntPtr Data;
        public IntPtr Next;
        public IntPtr Prev;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XErrorHandlerDelegate(IntPtr display, IntPtr errorEvent);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr XSetErrorHandlerDelegate(IntPtr handler);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GdkSetAllowedBackendsDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string backends);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GdkDisplayGetDefaultDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint GTypeGetterDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GTypeCheckInstanceIsADelegate(IntPtr instance, nuint ifaceType);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint GdkX11WindowGetXidDelegate(IntPtr window);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GdkWindowMoveResizeDelegate(IntPtr window, int x, int y, int width, int height);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GtkInitCheckDelegate(ref int argc, ref IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GtkPlugNewDelegate(nuint socketId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkContainerAddDelegate(IntPtr container, IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWidgetShowAllDelegate(IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWidgetRealizeDelegate(IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWidgetDestroyDelegate(IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GtkWidgetGetWindowDelegate(IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWidgetQueueDrawDelegate(IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GMainContextIterationDelegate(IntPtr context, int mayBlock);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GListFreeDelegate(IntPtr list);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GErrorFreeDelegate(IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AsyncReadyCallbackDelegate(IntPtr sourceObject, IntPtr result, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebContextGetDefaultDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewNewWithContextDelegate(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewNewDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitWebViewLoadUriDelegate(IntPtr webView, [MarshalAs(UnmanagedType.LPUTF8Str)] string uri);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewGetSettingsDelegate(IntPtr webView);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitSettingsSetEnableJavascriptDelegate(IntPtr settings, int enabled);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitSettingsGetUserAgentDelegate(IntPtr settings);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewGetTitleDelegate(IntPtr webView);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewGetUriDelegate(IntPtr webView);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int WebKitWebViewIsLoadingDelegate(IntPtr webView);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebContextGetCookieManagerDelegate(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitCookieManagerSetAcceptPolicyDelegate(IntPtr manager, int policy);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitCookieManagerSetPersistentStorageDelegate(
        IntPtr manager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        int storage);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitCookieManagerDeleteAllCookiesDelegate(IntPtr manager);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebContextGetWebsiteDataManagerDelegate(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitWebsiteDataManagerClearDelegate(
        IntPtr manager,
        uint types,
        long timespan,
        IntPtr cancellable,
        IntPtr callback,
        IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitCookieManagerGetCookiesDelegate(
        IntPtr manager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string uri,
        IntPtr cancellable,
        IntPtr callback,
        IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitCookieManagerGetCookiesFinishDelegate(IntPtr manager, IntPtr result, out IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr SoupCookieGetNameDelegate(IntPtr cookie);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr SoupCookieGetValueDelegate(IntPtr cookie);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SoupCookieFreeDelegate(IntPtr cookie);

    private sealed class CookieRequestState(
        IntPtr cookieManager,
        IntPtr settings,
        Func<bool> isDisposed,
        Action<string, string?> complete)
    {
        public IntPtr CookieManager { get; } = cookieManager;
        public IntPtr Settings { get; } = settings;
        public Func<bool> IsDisposed { get; } = isDisposed;
        public Action<string, string?> Complete { get; } = complete;
    }

    private static bool _probed;
    private static bool _available;
    private static bool _storageConfigured;

    private static IntPtr _gtk;
    private static IntPtr _gdk;
    private static IntPtr _glib;
    private static IntPtr _gobject;
    private static IntPtr _webkit;
    private static IntPtr _soup;

    private static readonly XErrorHandlerDelegate NoopXErrorHandler = (_, _) => 0;
    private static readonly AsyncReadyCallbackDelegate CookieReadyCallback = OnCookiesReady;
    private static readonly IntPtr CookieReadyCallbackPtr = Marshal.GetFunctionPointerForDelegate(CookieReadyCallback);

    private static GMainContextIterationDelegate? _gMainIteration;
    private static GListFreeDelegate? _gListFree;
    private static GErrorFreeDelegate? _gErrorFree;
    private static GTypeCheckInstanceIsADelegate? _gTypeIsA;
    private static GTypeGetterDelegate? _gdkX11WindowType;
    private static GdkX11WindowGetXidDelegate? _gdkX11WindowGetXid;
    private static GdkWindowMoveResizeDelegate? _gdkWindowMoveResize;
    private static GtkPlugNewDelegate? _gtkPlugNew;
    private static GtkContainerAddDelegate? _gtkContainerAdd;
    private static GtkWidgetShowAllDelegate? _gtkWidgetShowAll;
    private static GtkWidgetRealizeDelegate? _gtkWidgetRealize;
    private static GtkWidgetDestroyDelegate? _gtkWidgetDestroy;
    private static GtkWidgetGetWindowDelegate? _gtkWidgetGetWindow;
    private static GtkWidgetQueueDrawDelegate? _gtkWidgetQueueDraw;
    private static WebKitWebContextGetDefaultDelegate? _wkContextDefault;
    private static WebKitWebViewNewWithContextDelegate? _wkViewNewWithContext;
    private static WebKitWebViewNewDelegate? _wkViewNew;
    private static WebKitWebViewLoadUriDelegate? _wkLoadUri;
    private static WebKitWebViewGetSettingsDelegate? _wkGetSettings;
    private static WebKitSettingsSetEnableJavascriptDelegate? _wkSetJs;
    private static WebKitSettingsGetUserAgentDelegate? _wkGetUa;
    private static WebKitWebViewGetTitleDelegate? _wkGetTitle;
    private static WebKitWebViewGetUriDelegate? _wkGetUri;
    private static WebKitWebViewIsLoadingDelegate? _wkIsLoading;
    private static WebKitWebContextGetCookieManagerDelegate? _wkGetCookieMgr;
    private static WebKitCookieManagerSetAcceptPolicyDelegate? _wkSetPolicy;
    private static WebKitCookieManagerSetPersistentStorageDelegate? _wkSetStorage;
    private static WebKitCookieManagerDeleteAllCookiesDelegate? _wkDeleteCookies;
    private static WebKitWebContextGetWebsiteDataManagerDelegate? _wkGetDataMgr;
    private static WebKitWebsiteDataManagerClearDelegate? _wkClearData;
    private static WebKitCookieManagerGetCookiesDelegate? _wkGetCookies;
    private static WebKitCookieManagerGetCookiesFinishDelegate? _wkGetCookiesFinish;
    private static SoupCookieGetNameDelegate? _soupGetName;
    private static SoupCookieGetValueDelegate? _soupGetValue;
    private static SoupCookieFreeDelegate? _soupFree;

    public static bool EnsureInitialized()
    {
        if (_probed) return _available;
        _probed = true;

        if (!OperatingSystem.IsLinux()) return false;

        try
        {
            // Embedded X11 GtkPlug ichida GBM/DMABUF rendereri ba'zi GPU/Wayland tizimlarda WebProcess'ni yiqitishi mumkin.
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBKIT_DISABLE_DMABUF_RENDERER")))
            {
                Environment.SetEnvironmentVariable("WEBKIT_DISABLE_DMABUF_RENDERER", "1");
            }

            if (!TryLoadLibraries()) return false;

            if (NativeLibrary.TryGetExport(_gdk, "gdk_set_allowed_backends", out var setBackendsPtr))
            {
                var setBackends = Marshal.GetDelegateForFunctionPointer<GdkSetAllowedBackendsDelegate>(setBackendsPtr);
                setBackends("x11");
            }

            XSetErrorHandlerDelegate? xSetError = null;
            IntPtr prevXErrorHandler = IntPtr.Zero;
            if (NativeLibrary.TryLoad("libX11.so.6", out var x11)
                && NativeLibrary.TryGetExport(x11, "XSetErrorHandler", out var xSetErrorPtr))
            {
                xSetError = Marshal.GetDelegateForFunctionPointer<XSetErrorHandlerDelegate>(xSetErrorPtr);
                prevXErrorHandler = xSetError(Marshal.GetFunctionPointerForDelegate(NoopXErrorHandler));
            }

            int argc = 0;
            IntPtr argv = IntPtr.Zero;
            var gtkInitCheck = GetExport<GtkInitCheckDelegate>(_gtk, "gtk_init_check");
            var initOk = gtkInitCheck(ref argc, ref argv) != 0;

            // Avalonia X11 ning asl error handler'ini saqlab qolamiz, aks holda GDK BadWindow da ilovani abort qiladi.
            if (xSetError != null && prevXErrorHandler != IntPtr.Zero)
            {
                xSetError(prevXErrorHandler);
            }

            if (!initOk) return false;

            _gTypeIsA = GetExport<GTypeCheckInstanceIsADelegate>(_gobject, "g_type_check_instance_is_a");
            var gdkDisplayDefault = GetExport<GdkDisplayGetDefaultDelegate>(_gdk, "gdk_display_get_default");
            var gdkX11DisplayType = GetExport<GTypeGetterDelegate>(_gdk, "gdk_x11_display_get_type");
            var display = gdkDisplayDefault();
            if (display == IntPtr.Zero || _gTypeIsA(display, gdkX11DisplayType()) == 0)
            {
                // XWayland/X11 emas ekan; GtkPlug Wayland'da qulamasligi uchun xavfsiz fallback'ga o'tamiz.
                return false;
            }

            _gMainIteration = GetExport<GMainContextIterationDelegate>(_glib, "g_main_context_iteration");
            _gListFree = GetExport<GListFreeDelegate>(_glib, "g_list_free");
            _gErrorFree = GetExport<GErrorFreeDelegate>(_glib, "g_error_free");

            _gdkX11WindowType = GetExport<GTypeGetterDelegate>(_gdk, "gdk_x11_window_get_type");
            _gdkX11WindowGetXid = GetExport<GdkX11WindowGetXidDelegate>(_gdk, "gdk_x11_window_get_xid");
            _gdkWindowMoveResize = GetExport<GdkWindowMoveResizeDelegate>(_gdk, "gdk_window_move_resize");

            _gtkPlugNew = GetExport<GtkPlugNewDelegate>(_gtk, "gtk_plug_new");
            _gtkContainerAdd = GetExport<GtkContainerAddDelegate>(_gtk, "gtk_container_add");
            _gtkWidgetShowAll = GetExport<GtkWidgetShowAllDelegate>(_gtk, "gtk_widget_show_all");
            _gtkWidgetRealize = GetExport<GtkWidgetRealizeDelegate>(_gtk, "gtk_widget_realize");
            _gtkWidgetDestroy = GetExport<GtkWidgetDestroyDelegate>(_gtk, "gtk_widget_destroy");
            _gtkWidgetGetWindow = GetExport<GtkWidgetGetWindowDelegate>(_gtk, "gtk_widget_get_window");
            _gtkWidgetQueueDraw = GetOptionalExport<GtkWidgetQueueDrawDelegate>(_gtk, "gtk_widget_queue_draw");

            _wkContextDefault = GetExport<WebKitWebContextGetDefaultDelegate>(_webkit, "webkit_web_context_get_default");
            _wkViewNewWithContext = GetOptionalExport<WebKitWebViewNewWithContextDelegate>(_webkit, "webkit_web_view_new_with_context");
            _wkViewNew = GetExport<WebKitWebViewNewDelegate>(_webkit, "webkit_web_view_new");
            _wkLoadUri = GetExport<WebKitWebViewLoadUriDelegate>(_webkit, "webkit_web_view_load_uri");
            _wkGetSettings = GetExport<WebKitWebViewGetSettingsDelegate>(_webkit, "webkit_web_view_get_settings");
            _wkSetJs = GetExport<WebKitSettingsSetEnableJavascriptDelegate>(_webkit, "webkit_settings_set_enable_javascript");
            _wkGetUa = GetExport<WebKitSettingsGetUserAgentDelegate>(_webkit, "webkit_settings_get_user_agent");
            _wkGetTitle = GetExport<WebKitWebViewGetTitleDelegate>(_webkit, "webkit_web_view_get_title");
            _wkGetUri = GetOptionalExport<WebKitWebViewGetUriDelegate>(_webkit, "webkit_web_view_get_uri");
            _wkIsLoading = GetExport<WebKitWebViewIsLoadingDelegate>(_webkit, "webkit_web_view_is_loading");
            _wkGetCookieMgr = GetExport<WebKitWebContextGetCookieManagerDelegate>(_webkit, "webkit_web_context_get_cookie_manager");
            _wkSetPolicy = GetExport<WebKitCookieManagerSetAcceptPolicyDelegate>(_webkit, "webkit_cookie_manager_set_accept_policy");
            _wkSetStorage = GetOptionalExport<WebKitCookieManagerSetPersistentStorageDelegate>(_webkit, "webkit_cookie_manager_set_persistent_storage");
            _wkDeleteCookies = GetOptionalExport<WebKitCookieManagerDeleteAllCookiesDelegate>(_webkit, "webkit_cookie_manager_delete_all_cookies");
            _wkGetDataMgr = GetOptionalExport<WebKitWebContextGetWebsiteDataManagerDelegate>(_webkit, "webkit_web_context_get_website_data_manager");
            _wkClearData = GetOptionalExport<WebKitWebsiteDataManagerClearDelegate>(_webkit, "webkit_website_data_manager_clear");
            _wkGetCookies = GetExport<WebKitCookieManagerGetCookiesDelegate>(_webkit, "webkit_cookie_manager_get_cookies");
            _wkGetCookiesFinish = GetExport<WebKitCookieManagerGetCookiesFinishDelegate>(_webkit, "webkit_cookie_manager_get_cookies_finish");

            _soupGetName = GetExport<SoupCookieGetNameDelegate>(_soup, "soup_cookie_get_name");
            _soupGetValue = GetExport<SoupCookieGetValueDelegate>(_soup, "soup_cookie_get_value");
            _soupFree = GetExport<SoupCookieFreeDelegate>(_soup, "soup_cookie_free");

            _available = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryCreateEmbeddedWebView(
        IntPtr parentXid,
        string url,
        out IntPtr plug,
        out IntPtr webView,
        out IntPtr gdkWindow,
        out IntPtr settings,
        out IntPtr cookieManager,
        out IntPtr context,
        out nuint childXid)
    {
        plug = webView = gdkWindow = settings = cookieManager = context = IntPtr.Zero;
        childXid = 0;

        if (!_available) return false;

        try
        {
            context = _wkContextDefault!();
            if (context == IntPtr.Zero) return false;

            cookieManager = _wkGetCookieMgr!(context);
            if (cookieManager == IntPtr.Zero) return false;

            if (!_storageConfigured && _wkSetStorage != null)
            {
                var webkitDir = Path.Combine(AppHost.Current.CacheDirectory, "webkit");
                Directory.CreateDirectory(webkitDir);
                _wkSetStorage(cookieManager, Path.Combine(webkitDir, "cookies.sqlite"), 1); // WEBKIT_COOKIE_PERSISTENCE_STORAGE_SQLITE
                _storageConfigured = true;
            }
            _wkSetPolicy!(cookieManager, 0); // WEBKIT_COOKIE_POLICY_ACCEPT_ALWAYS

            webView = _wkViewNewWithContext != null ? _wkViewNewWithContext(context) : _wkViewNew!();
            if (webView == IntPtr.Zero) return false;

            settings = _wkGetSettings!(webView);
            if (settings == IntPtr.Zero) return false;
            _wkSetJs!(settings, 1);

            plug = _gtkPlugNew!((nuint)parentXid);
            if (plug == IntPtr.Zero) return false;

            _gtkContainerAdd!(plug, webView);
            _gtkWidgetShowAll!(plug);
            _gtkWidgetRealize!(plug);

            gdkWindow = _gtkWidgetGetWindow!(plug);
            if (gdkWindow == IntPtr.Zero || _gTypeIsA!(gdkWindow, _gdkX11WindowType!()) == 0)
            {
                _gtkWidgetDestroy!(plug);
                plug = webView = gdkWindow = IntPtr.Zero;
                return false;
            }

            childXid = _gdkX11WindowGetXid!(gdkWindow);
            if (childXid == 0)
            {
                _gtkWidgetDestroy!(plug);
                plug = webView = gdkWindow = IntPtr.Zero;
                return false;
            }

            _wkLoadUri!(webView, url);
            PumpEvents();
            return true;
        }
        catch
        {
            if (plug != IntPtr.Zero)
            {
                try { _gtkWidgetDestroy?.Invoke(plug); } catch { }
            }
            plug = webView = gdkWindow = settings = cookieManager = context = IntPtr.Zero;
            childXid = 0;
            return false;
        }
    }

    public static void PumpEvents()
    {
        if (!_available || _gMainIteration == null) return;
        int iterations = 0;
        while (iterations++ < 32 && _gMainIteration(IntPtr.Zero, 0) != 0)
        {
        }
    }

    public static void LoadUri(IntPtr webView, string url)
    {
        if (_available && webView != IntPtr.Zero)
        {
            _wkLoadUri?.Invoke(webView, url);
        }
    }

    public static void ClearSiteData(IntPtr context, IntPtr cookieManager)
    {
        if (!_available) return;
        try
        {
            if (_wkGetDataMgr != null && _wkClearData != null && context != IntPtr.Zero)
            {
                var dataMgr = _wkGetDataMgr(context);
                if (dataMgr != IntPtr.Zero)
                {
                    _wkClearData(dataMgr, 0xFFFFFFFFu, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                }
            }
            else if (_wkDeleteCookies != null && cookieManager != IntPtr.Zero)
            {
                _wkDeleteCookies(cookieManager);
            }
        }
        catch
        {
        }
    }

    public static bool IsPageReady(IntPtr webView, out string? currentUri)
    {
        currentUri = null;
        if (!_available || webView == IntPtr.Zero) return false;
        if (_wkIsLoading!(webView) != 0) return false;

        var title = Marshal.PtrToStringUTF8(_wkGetTitle!(webView));
        if (CloudflareOverlayShell.IsChallengeTitle(title))
        {
            return false;
        }

        if (_wkGetUri != null)
        {
            currentUri = Marshal.PtrToStringUTF8(_wkGetUri(webView));
        }

        return true;
    }

    public static void GetCookiesAsync(
        IntPtr cookieManager,
        IntPtr settings,
        string authority,
        Func<bool> isDisposed,
        Action<string, string?> onCompleted)
    {
        var state = new CookieRequestState(cookieManager, settings, isDisposed, onCompleted);
        var handle = GCHandle.Alloc(state);
        _wkGetCookies!(cookieManager, authority, IntPtr.Zero, CookieReadyCallbackPtr, GCHandle.ToIntPtr(handle));
    }

    public static void ResizeGdkWindow(IntPtr gdkWindow, IntPtr plug, int width, int height)
    {
        if (!_available || gdkWindow == IntPtr.Zero) return;
        _gdkWindowMoveResize?.Invoke(gdkWindow, 0, 0, Math.Max(1, width), Math.Max(1, height));
        if (plug != IntPtr.Zero)
        {
            _gtkWidgetQueueDraw?.Invoke(plug);
        }
    }

    public static void DestroyWidget(IntPtr plug)
    {
        if (!_available || plug == IntPtr.Zero) return;
        try
        {
            _gtkWidgetDestroy?.Invoke(plug);
            PumpEvents();
        }
        catch
        {
        }
    }

    private static void OnCookiesReady(IntPtr sourceObject, IntPtr result, IntPtr userData)
    {
        var handle = GCHandle.FromIntPtr(userData);
        var state = (CookieRequestState?)handle.Target;
        handle.Free();
        if (state == null || state.IsDisposed()) return;

        var list = _wkGetCookiesFinish!(state.CookieManager, result, out var err);
        if (err != IntPtr.Zero)
        {
            _gErrorFree!(err);
            state.Complete(string.Empty, null);
            return;
        }

        var pairs = new List<string>();
        var node = list;
        while (node != IntPtr.Zero)
        {
            var item = Marshal.PtrToStructure<GList>(node);
            if (item.Data != IntPtr.Zero)
            {
                var name = Marshal.PtrToStringUTF8(_soupGetName!(item.Data));
                var value = Marshal.PtrToStringUTF8(_soupGetValue!(item.Data));
                if (!string.IsNullOrEmpty(name))
                {
                    pairs.Add($"{name}={value ?? string.Empty}");
                }
                _soupFree!(item.Data);
            }
            node = item.Next;
        }
        if (list != IntPtr.Zero)
        {
            _gListFree!(list);
        }

        var cookieHeader = string.Join("; ", pairs);
        var userAgent = Marshal.PtrToStringUTF8(_wkGetUa!(state.Settings));
        state.Complete(cookieHeader, userAgent);
    }

    private static bool TryLoadLibraries()
    {
        if (!NativeLibrary.TryLoad("libgtk-3.so.0", out _gtk)
            || !NativeLibrary.TryLoad("libgdk-3.so.0", out _gdk)
            || !NativeLibrary.TryLoad("libglib-2.0.so.0", out _glib)
            || !NativeLibrary.TryLoad("libgobject-2.0.so.0", out _gobject))
        {
            return false;
        }

        if (NativeLibrary.TryLoad("libwebkit2gtk-4.1.so.0", out _webkit)
            && NativeLibrary.TryLoad("libsoup-3.0.so.0", out _soup))
        {
            return true;
        }

        if (_webkit != IntPtr.Zero) NativeLibrary.Free(_webkit);
        _webkit = IntPtr.Zero;

        return NativeLibrary.TryLoad("libwebkit2gtk-4.0.so.37", out _webkit)
            && NativeLibrary.TryLoad("libsoup-2.4.so.1", out _soup);
    }

    private static T GetExport<T>(IntPtr handle, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));

    private static T? GetOptionalExport<T>(IntPtr handle, string name) where T : Delegate =>
        NativeLibrary.TryGetExport(handle, name, out var ptr)
            ? Marshal.GetDelegateForFunctionPointer<T>(ptr)
            : null;
}
