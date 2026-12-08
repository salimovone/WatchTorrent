using Avalonia.Controls;
using Avalonia.Interactivity;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Desktop.Views;

public partial class DownloadsView : UserControl
{
    private readonly Action<DownloadItem>? _openDownload;

    public DownloadsView()
    {
        InitializeComponent();
    }

    public DownloadsView(DownloadsViewModel viewModel, Action<DownloadItem> openDownload) : this()
    {
        DataContext = viewModel;
        _openDownload = openDownload;
    }

    private void OnDetailsClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItem item })
        {
            _openDownload?.Invoke(item);
        }
    }
}
