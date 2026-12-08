using System.Net;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace WatchTorrent.Desktop.Views;

internal static class DescriptionWindow
{
    private static readonly Regex BreakRegex = new(@"<br\s*/?>|</p>|</div>|</li>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TagRegex = new("<[^>]+>", RegexOptions.Compiled);

    public static async Task ShowAsync(Window owner, string title, string html)
    {
        var text = WebUtility.HtmlDecode(TagRegex.Replace(BreakRegex.Replace(html ?? string.Empty, "\n"), string.Empty)).Trim();
        var close = new Button { Content = "OK", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };

        var window = new Window
        {
            Title = title,
            Width = 680,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#1B1D1F"))
        };
        close.Click += (_, _) => window.Close();

        window.Content = new Grid
        {
            Margin = new Thickness(22),
            RowDefinitions = RowDefinitions.Parse("*,Auto"),
            RowSpacing = 14,
            Children =
            {
                new ScrollViewer
                {
                    Content = new SelectableTextBlock
                    {
                        Text = text,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 22
                    }
                },
                close
            }
        };
        Grid.SetRow(close, 1);

        await window.ShowDialog(owner);
    }
}
