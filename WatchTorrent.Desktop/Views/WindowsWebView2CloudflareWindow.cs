#if WT_WEBVIEW2
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using TorrentReader.Http;
using WatchTorrent.Platform;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

internal sealed class WindowsWebView2CloudflareWindow : Window
{
    private const string PageStateScript =
        "(function () {" +
        "  if (document.readyState === 'loading') return 'loading';" +
        "  var challenge = typeof window._cf_chl_opt !== 'undefined'" +
        "    || document.title.indexOf('Just a moment') >= 0" +
        "    || !!document.querySelector('#challenge-form, #challenge-stage, #challenge-running, .cf-turnstile');" +
        "  return challenge ? 'challenge' : 'ready';" +
        "})()";

    private const int ReadyChecksWithoutClearance = 3;

    private readonly Uri _url;
    private readonly WebView2Host _host;
    private readonly DispatcherTimer _timer;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _core;
    private bool _checking;
    private bool _closed;
    private bool _initFailed;
    private int _readyChecks;
    private CloudflareClearance? _clearance;

    private WindowsWebView2CloudflareWindow(Uri url)
    {
        _url = url;
        Title = "WatchTorrent — " + L.Get("Cloudflare tekshiruvi");
        Width = 1040;
        Height = 760;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#111213"));

        var reloadBtn = new Button { Content = L.Get("Qayta yuklash"), Classes = { "ghost" } };
        reloadBtn.Click += (_, _) => Navigate();

        var resetBtn = new Button { Content = L.Get("Cookie tozalash"), Classes = { "ghost" } };
        resetBtn.Click += async (_, _) => await ResetAndNavigateAsync();

        var cancelBtn = new Button { Content = L.Get("Bekor qilish"), Classes = { "ghost" } };
        cancelBtn.Click += (_, _) => Close();

        var header = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#181A1C")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2A2D30")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 10),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    new TextBlock
                    {
                        Text = L.Get("Cloudflare tekshiruvi"),
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 15,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.White
                    },
                    new StackPanel
                    {
                        [Grid.ColumnProperty] = 1,
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children = { reloadBtn, resetBtn, cancelBtn }
                    }
                }
            }
        };

        _host = new WebView2Host();
        _host.SizeChanged += (_, _) => UpdateControllerBounds();

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        layout.Children.Add(header);
        Grid.SetRow(_host, 1);
        layout.Children.Add(_host);
        Content = layout;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await CheckReadyAsync();

        Opened += async (_, _) => await InitializeAsync();
        ScalingChanged += (_, _) => UpdateControllerBounds();
        Closing += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            DisposeController();
        };
    }

    public static async Task<(bool Handled, CloudflareClearance? Clearance)> TrySolveAsync(Window owner, Uri url)
    {
        var window = new WindowsWebView2CloudflareWindow(url);
        await window.ShowDialog(owner);
        return window._initFailed ? (false, null) : (true, window._clearance);
    }

    private async Task InitializeAsync()
    {
        try
        {
            var handle = _host.Handle;
            if (handle == IntPtr.Zero)
            {
                _initFailed = true;
                Close();
                return;
            }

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
                _initFailed = true;
                Close();
            }
        }
    }

    private void UpdateControllerBounds()
    {
        if (_controller == null) return;
        var scale = VisualRoot?.RenderScaling ?? 1.0;
        var width = Math.Max(1, (int)Math.Ceiling(_host.Bounds.Width * scale));
        var height = Math.Max(1, (int)Math.Ceiling(_host.Bounds.Height * scale));
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, width, height);
    }

    private void Navigate()
    {
        if (_core == null || _closed) return;
        _readyChecks = 0;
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
        if (_closed || _checking || _core == null || _clearance != null) return;
        _checking = true;
        try
        {
            var rawState = await _core.ExecuteScriptAsync(PageStateScript);
            var state = JsonSerializer.Deserialize<string>(rawState);
            if (state != "ready")
            {
                _readyChecks = 0;
                return;
            }

            var authority = Uri.TryCreate(_core.Source, UriKind.Absolute, out var currentUri)
                ? currentUri.GetLeftPart(UriPartial.Authority)
                : _url.GetLeftPart(UriPartial.Authority);
            var cookies = await _core.CookieManager.GetCookiesAsync(authority);
            var cookieHeader = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            if (!cookieHeader.Contains("cf_clearance=", StringComparison.Ordinal) && ++_readyChecks < ReadyChecksWithoutClearance)
            {
                return;
            }

            var rawUa = await _core.ExecuteScriptAsync("navigator.userAgent");
            var userAgent = JsonSerializer.Deserialize<string>(rawUa);
            if (string.IsNullOrWhiteSpace(userAgent)) return;

            _clearance = new CloudflareClearance(userAgent, cookieHeader);
            Close();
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
            return new PlatformHandle(Handle, "HWND");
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
