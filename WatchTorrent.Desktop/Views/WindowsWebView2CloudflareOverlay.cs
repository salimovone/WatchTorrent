#if WT_WEBVIEW2
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using TorrentReader.Http;
using WatchTorrent.Platform;

namespace WatchTorrent.Desktop.Views;

internal sealed class WindowsWebView2CloudflareOverlay : UserControl
{
    private const string PageStateScript =
        "(function () {" +
        "  if (document.readyState === 'loading') return 'loading';" +
        "  var title = document.title || '';" +
        "  var challenge = typeof window._cf_chl_opt !== 'undefined'" +
        "    || title.indexOf('Just a moment') >= 0" +
        "    || title.indexOf('Checking your browser') >= 0" +
        "    || title.indexOf('Attention Required') >= 0" +
        "    || !!document.querySelector('#challenge-form, #challenge-stage, #challenge-running, .cf-turnstile, #cf-wrapper, [name=\"cf-turnstile-response\"]');" +
        "  if (challenge) return 'challenge';" +
        "  var hasBody = document.body && document.body.innerText && document.body.innerText.trim().length > 0;" +
        "  return hasBody ? 'ready' : 'loading';" +
        "})()";

    private readonly Uri _url;
    private readonly WebView2Host _host;
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _statusText;
    private readonly Border _helpBanner;
    private readonly TaskCompletionSource<(bool Handled, CloudflareClearance? Clearance)> _tcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CoreWebView2Controller? _controller;
    private CoreWebView2? _core;
    private bool _checking;
    private bool _closed;
    private bool _initStarted;
    private int _readyChecks;
    private DateTime _attemptStartedAt = DateTime.UtcNow;

    private WindowsWebView2CloudflareOverlay(Uri url)
    {
        _url = url;
        _host = new WebView2Host();
        _host.SizeChanged += (_, _) => UpdateControllerBounds();
        _host.HandleReady += async () => await EnsureInitializedAsync();

        Content = CloudflareOverlayShell.BuildChrome(
            _host,
            Navigate,
            async () => await ResetAndNavigateAsync(),
            () => Complete(true, null),
            out _statusText,
            out _helpBanner);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await CheckReadyAsync();

        Loaded += async (_, _) => await EnsureInitializedAsync();
        Unloaded += (_, _) => Shutdown();
    }

    public static async Task<(bool Handled, CloudflareClearance? Clearance)> TrySolveAsync(MainWindow owner, Uri url)
    {
        var overlay = new WindowsWebView2CloudflareOverlay(url);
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
        _timer.Stop();
        DisposeController();
        _tcs.TrySetResult((true, null));
    }

    private async Task EnsureInitializedAsync()
    {
        if (_closed || _initStarted || _host.Handle == IntPtr.Zero)
        {
            return;
        }

        _initStarted = true;
        try
        {
            var userData = Path.Combine(AppHost.Current.CacheDirectory, "WebView2");
            Directory.CreateDirectory(userData);
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            if (_closed || _host.Handle == IntPtr.Zero) return;

            var controller = await env.CreateCoreWebView2ControllerAsync(_host.Handle);
            if (_closed || _host.Handle == IntPtr.Zero)
            {
                controller.Close();
                return;
            }

            _controller = controller;
            _core = controller.CoreWebView2;
            _controller.IsVisible = true;
            UpdateControllerBounds();
            Navigate();
            _timer.Start();
        }
        catch
        {
            if (!_closed)
            {
                Complete(false, null);
            }
        }
    }

    private void UpdateControllerBounds()
    {
        if (_controller == null) return;
        var scale = (TopLevel.GetTopLevel(this) ?? VisualRoot as TopLevel)?.RenderScaling ?? 1.0;
        var width = Math.Max(1, (int)Math.Ceiling(_host.Bounds.Width * scale));
        var height = Math.Max(1, (int)Math.Ceiling(_host.Bounds.Height * scale));
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, width, height);
    }

    private void Navigate()
    {
        if (_core == null || _closed) return;
        _readyChecks = 0;
        _attemptStartedAt = DateTime.UtcNow;
        _helpBanner.IsVisible = false;
        _core.Navigate(_url.ToString());
    }

    private async Task ResetAndNavigateAsync()
    {
        if (_core == null || _closed) return;
        try
        {
            _core.CookieManager.DeleteAllCookies();
            await _core.Profile.ClearBrowsingDataAsync();
        }
        catch
        {
        }
        Navigate();
    }

    private async Task CheckReadyAsync()
    {
        if (_closed || _checking || _core == null) return;
        _checking = true;
        try
        {
            var rawState = await _core.ExecuteScriptAsync(PageStateScript);
            var state = JsonSerializer.Deserialize<string>(rawState);
            if (state != "ready")
            {
                _readyChecks = 0;
                if (DateTime.UtcNow - _attemptStartedAt > CloudflareOverlayShell.HelpDelay)
                {
                    _helpBanner.IsVisible = true;
                }
                return;
            }

            var authority = Uri.TryCreate(_core.Source, UriKind.Absolute, out var currentUri)
                ? currentUri.GetLeftPart(UriPartial.Authority)
                : _url.GetLeftPart(UriPartial.Authority);
            var cookies = await _core.CookieManager.GetCookiesAsync(authority);
            var cookieHeader = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            if (!CloudflareOverlayShell.ShouldAcceptCookies(cookieHeader, ref _readyChecks))
            {
                return;
            }

            var rawUa = await _core.ExecuteScriptAsync("navigator.userAgent");
            var userAgent = JsonSerializer.Deserialize<string>(rawUa);
            if (string.IsNullOrWhiteSpace(userAgent)) return;

            string? html = null;
            try
            {
                var rawHtml = await _core.ExecuteScriptAsync("document.documentElement.outerHTML");
                html = JsonSerializer.Deserialize<string>(rawHtml);
            }
            catch
            {
            }

            Complete(true, new CloudflareClearance(userAgent, cookieHeader, html));
        }
        catch
        {
        }
        finally
        {
            _checking = false;
        }
    }

    private void DisposeController()
    {
        var controller = _controller;
        _controller = null;
        _core = null;
        try { controller?.Close(); } catch { }
    }

    private sealed class WebView2Host : NativeControlHost
    {
        private const int WsChild = 0x40000000;
        private const int WsVisible = 0x10000000;
        private const int WsClipChildren = 0x02000000;

        public IntPtr Handle { get; private set; }
        public event Action? HandleReady;

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            Handle = CreateWindowExW(
                0,
                "STATIC",
                string.Empty,
                WsChild | WsVisible | WsClipChildren,
                0,
                0,
                100,
                100,
                parent.Handle,
                IntPtr.Zero,
                GetModuleHandleW(null),
                IntPtr.Zero);
            var handle = Handle;
            Dispatcher.UIThread.Post(() => HandleReady?.Invoke());
            return new PlatformHandle(handle, "HWND");
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            Handle = IntPtr.Zero;
            if (control.Handle != IntPtr.Zero)
            {
                DestroyWindow(control.Handle);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            int exStyle,
            string className,
            string windowName,
            int style,
            int x,
            int y,
            int width,
            int height,
            IntPtr parent,
            IntPtr menu,
            IntPtr instance,
            IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? moduleName);
    }
}
#endif
