using System.Runtime.InteropServices;
using System.Text.Json;

namespace WatchTorrent.Desktop.Services;

internal sealed record WebKitClearanceResult(string UserAgent, string Cookies);

internal static class LinuxWebKitCloudflareHelper
{
    private const int ReadyChecksWithoutClearance = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct GList
    {
        public IntPtr Data;
        public IntPtr Next;
        public IntPtr Prev;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GtkInitCheckDelegate(ref int argc, ref IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GtkWindowNewDelegate(int type);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWindowSetTitleDelegate(IntPtr window, [MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWindowSetDefaultSizeDelegate(IntPtr window, int width, int height);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWindowSetPositionDelegate(IntPtr window, int position);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkContainerAddDelegate(IntPtr container, IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWidgetShowAllDelegate(IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkWidgetDestroyDelegate(IntPtr widget);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkMainDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GtkMainQuitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong GSignalConnectDataDelegate(
        IntPtr instance,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string detailedSignal,
        IntPtr cHandler,
        IntPtr data,
        IntPtr destroyData,
        int connectFlags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint GTimeoutAddDelegate(uint interval, IntPtr function, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GListFreeDelegate(IntPtr list);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GErrorFreeDelegate(IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DestroyCallbackDelegate(IntPtr widget, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int TimeoutCallbackDelegate(IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AsyncReadyCallbackDelegate(IntPtr sourceObject, IntPtr result, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebContextNewEphemeralDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewNewDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewNewWithContextDelegate(IntPtr context);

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
    private delegate int WebKitWebViewIsLoadingDelegate(IntPtr webView);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebViewGetContextDelegate(IntPtr webView);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitWebContextGetCookieManagerDelegate(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitCookieManagerSetAcceptPolicyDelegate(IntPtr manager, int policy);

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

    // Keep delegates rooted so GC cannot collect unmanaged callbacks.
    private static DestroyCallbackDelegate? _destroyCb;
    private static TimeoutCallbackDelegate? _timeoutCb;
    private static AsyncReadyCallbackDelegate? _cookieReadyCb;

    public static int Run(string rawUrl)
    {
        if (!OperatingSystem.IsLinux() || !Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
        {
            return 2;
        }

        if (!TryLoadLibraries(out var gtk, out var glib, out var gobject, out var webkit, out var soup))
        {
            return 2;
        }

        try
        {
            var gtkInitCheck = GetExport<GtkInitCheckDelegate>(gtk, "gtk_init_check");
            int argc = 0;
            IntPtr argv = IntPtr.Zero;
            if (gtkInitCheck(ref argc, ref argv) == 0)
            {
                return 2;
            }

            var gtkWindowNew = GetExport<GtkWindowNewDelegate>(gtk, "gtk_window_new");
            var gtkWindowSetTitle = GetExport<GtkWindowSetTitleDelegate>(gtk, "gtk_window_set_title");
            var gtkWindowSetDefaultSize = GetExport<GtkWindowSetDefaultSizeDelegate>(gtk, "gtk_window_set_default_size");
            var gtkWindowSetPosition = GetExport<GtkWindowSetPositionDelegate>(gtk, "gtk_window_set_position");
            var gtkContainerAdd = GetExport<GtkContainerAddDelegate>(gtk, "gtk_container_add");
            var gtkWidgetShowAll = GetExport<GtkWidgetShowAllDelegate>(gtk, "gtk_widget_show_all");
            var gtkWidgetDestroy = GetExport<GtkWidgetDestroyDelegate>(gtk, "gtk_widget_destroy");
            var gtkMain = GetExport<GtkMainDelegate>(gtk, "gtk_main");
            var gtkMainQuit = GetExport<GtkMainQuitDelegate>(gtk, "gtk_main_quit");

            var gSignalConnect = GetExport<GSignalConnectDataDelegate>(gobject, "g_signal_connect_data");
            var gTimeoutAdd = GetExport<GTimeoutAddDelegate>(glib, "g_timeout_add");
            var gListFree = GetExport<GListFreeDelegate>(glib, "g_list_free");
            var gErrorFree = GetExport<GErrorFreeDelegate>(glib, "g_error_free");

            var wkViewNew = GetExport<WebKitWebViewNewDelegate>(webkit, "webkit_web_view_new");
            var wkLoadUri = GetExport<WebKitWebViewLoadUriDelegate>(webkit, "webkit_web_view_load_uri");
            var wkGetSettings = GetExport<WebKitWebViewGetSettingsDelegate>(webkit, "webkit_web_view_get_settings");
            var wkSetJs = GetExport<WebKitSettingsSetEnableJavascriptDelegate>(webkit, "webkit_settings_set_enable_javascript");
            var wkGetUa = GetExport<WebKitSettingsGetUserAgentDelegate>(webkit, "webkit_settings_get_user_agent");
            var wkGetTitle = GetExport<WebKitWebViewGetTitleDelegate>(webkit, "webkit_web_view_get_title");
            var wkIsLoading = GetExport<WebKitWebViewIsLoadingDelegate>(webkit, "webkit_web_view_is_loading");
            var wkGetContext = GetExport<WebKitWebViewGetContextDelegate>(webkit, "webkit_web_view_get_context");
            var wkGetCookieMgr = GetExport<WebKitWebContextGetCookieManagerDelegate>(webkit, "webkit_web_context_get_cookie_manager");
            var wkSetPolicy = GetExport<WebKitCookieManagerSetAcceptPolicyDelegate>(webkit, "webkit_cookie_manager_set_accept_policy");
            var wkGetCookies = GetExport<WebKitCookieManagerGetCookiesDelegate>(webkit, "webkit_cookie_manager_get_cookies");
            var wkGetCookiesFinish = GetExport<WebKitCookieManagerGetCookiesFinishDelegate>(webkit, "webkit_cookie_manager_get_cookies_finish");

            var soupGetName = GetExport<SoupCookieGetNameDelegate>(soup, "soup_cookie_get_name");
            var soupGetValue = GetExport<SoupCookieGetValueDelegate>(soup, "soup_cookie_get_value");
            var soupFree = GetExport<SoupCookieFreeDelegate>(soup, "soup_cookie_free");

            IntPtr webView = IntPtr.Zero;
            if (NativeLibrary.TryGetExport(webkit, "webkit_web_context_new_ephemeral", out var newEphPtr)
                && NativeLibrary.TryGetExport(webkit, "webkit_web_view_new_with_context", out var newWithCtxPtr))
            {
                var newEphemeral = Marshal.GetDelegateForFunctionPointer<WebKitWebContextNewEphemeralDelegate>(newEphPtr);
                var newWithContext = Marshal.GetDelegateForFunctionPointer<WebKitWebViewNewWithContextDelegate>(newWithCtxPtr);
                var ephemeralCtx = newEphemeral();
                if (ephemeralCtx != IntPtr.Zero)
                {
                    webView = newWithContext(ephemeralCtx);
                }
            }
            if (webView == IntPtr.Zero)
            {
                webView = wkViewNew();
            }

            var settings = wkGetSettings(webView);
            wkSetJs(settings, 1);

            var context = wkGetContext(webView);
            var cookieManager = wkGetCookieMgr(context);
            wkSetPolicy(cookieManager, 0); // WEBKIT_COOKIE_POLICY_ACCEPT_ALWAYS

            var window = gtkWindowNew(0);
            gtkWindowSetTitle(window, "WatchTorrent — Cloudflare");
            gtkWindowSetDefaultSize(window, 1024, 720);
            gtkWindowSetPosition(window, 1);
            gtkContainerAdd(window, webView);

            bool closed = false;
            bool checking = false;
            int readyChecks = 0;
            WebKitClearanceResult? solved = null;

            _destroyCb = (_, _) =>
            {
                closed = true;
                gtkMainQuit();
            };
            gSignalConnect(window, "destroy", Marshal.GetFunctionPointerForDelegate(_destroyCb), IntPtr.Zero, IntPtr.Zero, 0);

            _cookieReadyCb = (_, res, _) =>
            {
                checking = false;
                if (closed || solved != null) return;

                var list = wkGetCookiesFinish(cookieManager, res, out var err);
                if (err != IntPtr.Zero)
                {
                    gErrorFree(err);
                    return;
                }

                var pairs = new List<string>();
                var node = list;
                while (node != IntPtr.Zero)
                {
                    var item = Marshal.PtrToStructure<GList>(node);
                    if (item.Data != IntPtr.Zero)
                    {
                        var name = Marshal.PtrToStringUTF8(soupGetName(item.Data));
                        var value = Marshal.PtrToStringUTF8(soupGetValue(item.Data));
                        if (!string.IsNullOrEmpty(name))
                        {
                            pairs.Add($"{name}={value ?? string.Empty}");
                        }
                        soupFree(item.Data);
                    }
                    node = item.Next;
                }
                if (list != IntPtr.Zero)
                {
                    gListFree(list);
                }

                var cookieHeader = string.Join("; ", pairs);
                if (!cookieHeader.Contains("cf_clearance=", StringComparison.Ordinal) && ++readyChecks < ReadyChecksWithoutClearance)
                {
                    return;
                }

                var userAgent = Marshal.PtrToStringUTF8(wkGetUa(settings));
                if (string.IsNullOrWhiteSpace(userAgent))
                {
                    return;
                }

                solved = new WebKitClearanceResult(userAgent, cookieHeader);
                gtkWidgetDestroy(window);
            };
            var cookieReadyPtr = Marshal.GetFunctionPointerForDelegate(_cookieReadyCb);
            var authority = uri.GetLeftPart(UriPartial.Authority);

            _timeoutCb = _ =>
            {
                if (closed || solved != null) return 0;
                if (checking) return 1;

                if (wkIsLoading(webView) != 0)
                {
                    readyChecks = 0;
                    return 1;
                }

                var title = Marshal.PtrToStringUTF8(wkGetTitle(webView)) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title) || title.Contains("Just a moment", StringComparison.OrdinalIgnoreCase))
                {
                    readyChecks = 0;
                    return 1;
                }

                checking = true;
                wkGetCookies(cookieManager, authority, IntPtr.Zero, cookieReadyPtr, IntPtr.Zero);
                return 1;
            };

            wkLoadUri(webView, uri.ToString());
            gtkWidgetShowAll(window);
            gTimeoutAdd(1000, Marshal.GetFunctionPointerForDelegate(_timeoutCb), IntPtr.Zero);
            gtkMain();

            if (solved != null)
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(solved));
                return 0;
            }

            return 1;
        }
        catch
        {
            return 2;
        }
    }

    private static bool TryLoadLibraries(out IntPtr gtk, out IntPtr glib, out IntPtr gobject, out IntPtr webkit, out IntPtr soup)
    {
        gtk = glib = gobject = webkit = soup = IntPtr.Zero;
        if (!NativeLibrary.TryLoad("libgtk-3.so.0", out gtk)
            || !NativeLibrary.TryLoad("libglib-2.0.so.0", out glib)
            || !NativeLibrary.TryLoad("libgobject-2.0.so.0", out gobject))
        {
            return false;
        }

        if (NativeLibrary.TryLoad("libwebkit2gtk-4.1.so.0", out webkit)
            && NativeLibrary.TryLoad("libsoup-3.0.so.0", out soup))
        {
            return true;
        }

        if (webkit != IntPtr.Zero) NativeLibrary.Free(webkit);
        webkit = IntPtr.Zero;

        if (NativeLibrary.TryLoad("libwebkit2gtk-4.0.so.37", out webkit)
            && NativeLibrary.TryLoad("libsoup-2.4.so.1", out soup))
        {
            return true;
        }

        return false;
    }

    private static T GetExport<T>(IntPtr handle, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));
}
