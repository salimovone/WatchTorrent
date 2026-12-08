using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TorrentReader.Http;
using WatchTorrent.Platform;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

internal static class CloudflarePromptWindow
{
    public static async Task<CloudflareClearance?> ShowAsync(Window owner, Uri url)
    {
        CloudflareClearance? clearance = null;
        var window = new Window
        {
            Title = L.Get("Cloudflare tekshiruvi"),
            Width = 540,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = new SolidColorBrush(Color.Parse("#1B1D1F"))
        };

        var defaultUa = OperatingSystem.IsWindows()
            ? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
            : "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
        var uaBox = new TextBox { Watermark = "Mozilla/5.0 ...", Text = defaultUa };
        var cookieBox = new TextBox { Watermark = "cf_clearance=..." };

        var openBrowser = new Button { Content = L.Get("Brauzerda ochish"), Classes = { "ghost" } };
        openBrowser.Click += async (_, _) => await AppHost.Current.TryOpenUriAsync(url);

        var cancelBtn = new Button { Content = L.Get("Bekor qilish"), Classes = { "ghost" } };
        cancelBtn.Click += (_, _) => window.Close();

        var applyBtn = new Button { Content = L.Get("Davom etish"), Classes = { "primary" } };
        applyBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(uaBox.Text) && !string.IsNullOrWhiteSpace(cookieBox.Text))
            {
                clearance = new CloudflareClearance(uaBox.Text.Trim(), cookieBox.Text.Trim());
            }
            window.Close();
        };

        window.Content = new Border
        {
            Padding = new Thickness(22),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = L.Get("Cloudflare tekshiruvi"), FontSize = 18, FontWeight = FontWeight.SemiBold },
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

        await window.ShowDialog(owner);
        return clearance;
    }
}
