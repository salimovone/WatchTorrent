using Avalonia.Controls;
using Avalonia.Interactivity;
using TorrentReader.Search.Models;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Desktop.Views;

public partial class TorrentDetailView : UserControl
{
    private readonly TorrentDetailViewModel? _viewModel;
    private readonly Action? _goBack;

    public TorrentDetailView()
    {
        InitializeComponent();
    }

    public TorrentDetailView(TorrentDetailViewModel viewModel, SearchResultItem? item, DownloadItem? download, Action goBack) : this()
    {
        DataContext = _viewModel = viewModel;
        _goBack = goBack;
        BackButton.IsVisible = !OperatingSystem.IsWindows();
        var query = new Dictionary<string, object>();
        if (download != null) query["Download"] = download;
        else if (item != null) query["Item"] = item;
        _viewModel.ApplyQueryAttributes(query);
    }

    public void RefreshState() => _viewModel?.UpdateDownloadState();

    private void OnBackClicked(object? sender, RoutedEventArgs e) => _goBack?.Invoke();
}
