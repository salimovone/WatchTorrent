using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TorrentReader.Http;
using WatchTorrent.Platform;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

internal sealed class CloudflarePromptOverlay : UserControl
{
    private readonly TaskCompletionSource<CloudflareClearance?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CloudflarePromptOverlay(Uri url)
    {
        var defaultUa = OperatingSystem.IsWindows()
            ? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36"
            : "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";

        var uaBox = new TextBox { Watermark = "Mozilla/5.0 ...", Text = defaultUa };
        var cookieBox = new TextBox { Watermark = "cf_clearance=..." };

        var openBrowser = new Button { Content = L.Get("Brauzerda ochish"), Classes = { "ghost" } };
        openBrowser.Click += async (_, _) => await AppHost.Current.TryOpenUriAsync(url);

        var cancelBtn = new Button { Content = L.Get("Bekor qilish"), Classes = { "ghost" } };
        cancelBtn.Click += (_, _) => Cancel();

        var applyBtn = new Button { Content = L.Get("Davom etish"), Classes = { "primary" } };
        applyBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(uaBox.Text) && !string.IsNullOrWhiteSpace(cookieBox.Text))
            {
                _tcs.TrySetResult(new CloudflareClearance(uaBox.Text.Trim(), cookieBox.Text.Trim()));
            }
        };

        var card = new Border
        {
            MaxWidth = 540,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.Parse("#1B1D1F")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2D3033")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(24),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = L.Get("Cloudflare tekshiruvi"), FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
                    new TextBlock
                    {
                        Text = L.Get("Sayt brauzer tekshiruvini so'radi. Brauzerda oching va cookie qiymatlarini kiriting:"),
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = new SolidColorBrush(Color.Parse("#A7AAA8"))
                    },
                    openBrowser,
                    new TextBlock { Text = "User-Agent", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#A7AAA8")) },
                    uaBox,
                    new TextBlock { Text = "Cookies (cf_clearance=...)", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#A7AAA8")) },
                    cookieBox,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Children = { cancelBtn, applyBtn }
                    }
                }
            }
        };

        Content = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#D90F1011")),
            Padding = new Thickness(24),
            Child = card
        };
    }

    public void Cancel() => _tcs.TrySetResult(null);

    public static async Task<CloudflareClearance?> ShowAsync(MainWindow owner, Uri url)
    {
        var overlay = new CloudflarePromptOverlay(url);
        owner.ShowCloudflareOverlay(overlay, overlay.Cancel);
        try
        {
            return await overlay._tcs.Task;
        }
        finally
        {
            owner.HideCloudflareOverlay();
        }
    }
}
