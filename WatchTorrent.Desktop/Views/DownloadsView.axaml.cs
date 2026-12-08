using Avalonia.Controls;
using Avalonia.Interactivity;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Desktop.Views;

public partial class DownloadsView : UserControl
{
    private readonly Action<DownloadItem>? _openDownload;
    private readonly Action? _openSearch;

    public DownloadsView()
    {
        InitializeComponent();
        CardGrid.AddHandler(Button.ClickEvent, OnCardClicked);
        SizeChanged += (_, _) => TorrentGrid.UpdateColumns(CardGrid, Bounds.Width, three: double.MaxValue, two: 880);
    }

    public DownloadsView(DownloadsViewModel viewModel, Action<DownloadItem> openDownload, Action openSearch) : this()
    {
        DataContext = viewModel;
        _openDownload = openDownload;
        _openSearch = openSearch;
    }

    private void OnSearchClicked(object? sender, RoutedEventArgs e) => _openSearch?.Invoke();

    private void OnCardClicked(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: DownloadItem item } button && button.Classes.Contains("download-card"))
        {
            e.Handled = true;
            _openDownload?.Invoke(item);
        }
    }
}
