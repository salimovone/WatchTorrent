using Avalonia.Controls;
using Avalonia.Interactivity;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Desktop.Views;

public partial class DiscoverView : UserControl
{
    public DiscoverView()
    {
        InitializeComponent();
    }

    public DiscoverView(DiscoverViewModel viewModel, Action openSearch, Action<TorrentRow> openTorrent) : this()
    {
        DataContext = viewModel;
        _openSearch = openSearch;
        _openTorrent = openTorrent;
        Loaded += async (_, _) => await viewModel.InitializeAsync();
    }

    private readonly Action? _openSearch;
    private readonly Action<TorrentRow>? _openTorrent;

    private void OnSearchClicked(object? sender, RoutedEventArgs e) => _openSearch?.Invoke();

    private void OnCardClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TorrentRow row })
        {
            _openTorrent?.Invoke(row);
        }
    }
}
