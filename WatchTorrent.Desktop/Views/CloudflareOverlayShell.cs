using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

internal static class CloudflareOverlayShell
{
    public const int ReadyChecksWithoutClearance = 5;
    public const int ReadyChecksWithoutAnyCookie = 8;
    public static readonly TimeSpan HelpDelay = TimeSpan.FromSeconds(15);

    public static Grid BuildChrome(
        Control bodyContent,
        Action onReload,
        Action? onReset,
        Action onCancel,
        out TextBlock statusText,
        out Border helpBanner)
    {
        var reloadBtn = new Button { Content = L.Get("Qayta yuklash"), Classes = { "ghost" } };
        reloadBtn.Click += (_, _) => onReload();

        var cancelBtn = new Button { Content = L.Get("Bekor qilish"), Classes = { "ghost" } };
        cancelBtn.Click += (_, _) => onCancel();

        var actions = new StackPanel
        {
            [Grid.ColumnProperty] = 1,
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { reloadBtn }
        };

        if (onReset != null)
        {
            var resetBtn = new Button { Content = L.Get("Cookie tozalash"), Classes = { "ghost" } };
            resetBtn.Click += (_, _) => onReset();
            actions.Children.Add(resetBtn);
        }

        actions.Children.Add(cancelBtn);

        statusText = new TextBlock
        {
            Text = L.Get("Sayt tekshiruvidan o'tilmoqda…"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#A7AAA8"))
        };

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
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
                statusText
            }
        };

        var header = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#181A1C")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2A2D30")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 10),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { titleStack, actions }
            }
        };

        helpBanner = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Color.Parse("#1F2326")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2E3338")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 8),
            Child = new TextBlock
            {
                Text = L.Get("DesktopCloudflareHelp"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.Parse("#C4C7C5"))
            }
        };

        var root = new Grid
        {
            Background = new SolidColorBrush(Color.Parse("#111213")),
            RowDefinitions = new RowDefinitions("Auto,Auto,*")
        };

        root.Children.Add(header);
        Grid.SetRow(helpBanner, 1);
        root.Children.Add(helpBanner);
        Grid.SetRow(bodyContent, 2);
        root.Children.Add(bodyContent);

        return root;
    }

    public static bool IsChallengeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return true;
        }

        return title.Contains("Just a moment", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Checking your browser", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Attention Required", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Enable JavaScript", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldAcceptCookies(string cookieHeader, ref int readyChecksWithoutClearance)
    {
        if (cookieHeader.Contains("cf_clearance=", StringComparison.Ordinal))
        {
            return true;
        }

        readyChecksWithoutClearance++;
        var required = string.IsNullOrWhiteSpace(cookieHeader)
            ? ReadyChecksWithoutAnyCookie
            : ReadyChecksWithoutClearance;

        return readyChecksWithoutClearance >= required;
    }
}
