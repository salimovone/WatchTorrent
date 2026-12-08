using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WatchTorrent.Desktop.Services;

namespace WatchTorrent.Desktop.Views;

internal static class ImageViewerWindow
{
    public static async Task ShowAsync(Window owner, string url, string title)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        var window = new Window
        {
            Title = title,
            Width = 720,
            Height = 860,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#111213")),
            Content = new Grid
            {
                Margin = new Thickness(16),
                Children = { image }
            }
        };

        _ = Task.Run(async () =>
        {
            var bmp = await PosterBitmapCache.LoadAsync(url);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => image.Source = bmp);
        });

        await window.ShowDialog(owner);
    }
}
