using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using WatchTorrent.Desktop.Services;
using WatchTorrent.Services;

namespace WatchTorrent.Desktop.Controls;

public sealed class PosterImage : Image
{
    public static readonly StyledProperty<string?> TorrentNameProperty =
        AvaloniaProperty.Register<PosterImage, string?>(nameof(TorrentName));

    public static readonly StyledProperty<string?> ImageUrlProperty =
        AvaloniaProperty.Register<PosterImage, string?>(nameof(ImageUrl));

    public static readonly StyledProperty<int> PosterWidthProperty =
        AvaloniaProperty.Register<PosterImage, int>(nameof(PosterWidth), 240);

    private int _requestId;

    static PosterImage()
    {
        TorrentNameProperty.Changed.AddClassHandler<PosterImage>((control, _) => control.RefreshPoster());
        ImageUrlProperty.Changed.AddClassHandler<PosterImage>((control, _) => control.RefreshPoster());
    }

    public PosterImage()
    {
        Stretch = Stretch.UniformToFill;
    }

    public string? TorrentName
    {
        get => GetValue(TorrentNameProperty);
        set => SetValue(TorrentNameProperty, value);
    }

    public string? ImageUrl
    {
        get => GetValue(ImageUrlProperty);
        set => SetValue(ImageUrlProperty, value);
    }

    public int PosterWidth
    {
        get => GetValue(PosterWidthProperty);
        set => SetValue(PosterWidthProperty, value);
    }

    private async void RefreshPoster()
    {
        int id = Interlocked.Increment(ref _requestId);
        Source = null;

        try
        {
            string? url = ImageUrl;
            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(TorrentName))
            {
                var service = App.Services?.GetService(typeof(PosterService)) as PosterService;
                if (service != null)
                {
                    var info = await service.FindAsync(TorrentName);
                    url = info?.Sized(PosterWidth);
                }
            }

            if (id != _requestId || string.IsNullOrWhiteSpace(url)) return;

            var bitmap = await PosterBitmapCache.LoadAsync(url);
            if (id != _requestId) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (id == _requestId) Source = bitmap;
            });
        }
        catch
        {
        }
    }
}
