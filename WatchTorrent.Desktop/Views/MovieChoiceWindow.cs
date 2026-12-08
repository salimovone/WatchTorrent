using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WatchTorrent.Desktop.Controls;
using WatchTorrent.Services;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

internal sealed class MovieChoiceWindow : Window
{
    public TaskCompletionSource<string> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public MovieChoiceWindow(MovieInvite movie, bool local, bool waiting, string? file)
    {
        Title = L.Get("Birga ko‘rish");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        Background = new SolidColorBrush(Color.Parse("#1B1D1F"));

        Closing += (_, _) => Result.TrySetResult(waiting ? "cancel" : "decline");

        var d = movie.Details;
        var subtitleParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(d?.Size)) subtitleParts.Add(d.Size);
        if (d?.Seeds != null) subtitleParts.Add($"{d.Seeds} seed");
        if (!string.IsNullOrWhiteSpace(file)) subtitleParts.Add(file);
        else if (!string.IsNullOrWhiteSpace(d?.SelectedVideo)) subtitleParts.Add(d.SelectedVideo);

        var header = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"),
            ColumnSpacing = 14
        };

        if (!string.IsNullOrWhiteSpace(d?.Poster))
        {
            var posterBorder = new Border
            {
                Width = 74,
                Height = 110,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.Parse("#242729")),
                Child = new PosterImage { ImageUrl = d.Poster }
            };
            header.Children.Add(posterBorder);
        }

        var infoStack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(new TextBlock
        {
            Text = waiting ? L.Get("Sherigingiz javobi kutilmoqda…") : L.Get("Birga ko‘rish taklifi"),
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#B6FF2E"))
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = movie.Title,
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        if (subtitleParts.Count > 0)
        {
            infoStack.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", subtitleParts),
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.Parse("#A7AAA8")),
                TextWrapping = TextWrapping.Wrap
            });
        }
        Grid.SetColumn(infoStack, 1);
        header.Children.Add(infoStack);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        if (waiting)
        {
            var cancelBtn = new Button { Content = L.Get("Bekor qilish"), Classes = { "ghost" } };
            cancelBtn.Click += (_, _) => { Result.TrySetResult("cancel"); Close(); };
            actions.Children.Add(cancelBtn);
        }
        else
        {
            var declineBtn = new Button { Content = L.Get("Rad etish"), Classes = { "ghost" } };
            declineBtn.Click += (_, _) => { Result.TrySetResult("decline"); Close(); };

            var downloadBtn = new Button { Content = L.Get("Yuklab olish"), Classes = { "ghost" }, IsVisible = !local };
            downloadBtn.Click += (_, _) => { Result.TrySetResult("download"); Close(); };

            var watchBtn = new Button { Content = L.Get("Ko'rish"), Classes = { "primary" } };
            watchBtn.Click += (_, _) => { Result.TrySetResult("watch"); Close(); };

            actions.Children.Add(declineBtn);
            if (!local) actions.Children.Add(downloadBtn);
            actions.Children.Add(watchBtn);
        }

        Content = new Border
        {
            Padding = new Thickness(22),
            Child = new StackPanel
            {
                Spacing = 18,
                Children = { header, actions }
            }
        };
    }
}
