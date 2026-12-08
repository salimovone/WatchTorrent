using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Desktop.Views;

public partial class DiscoverView : UserControl
{
    private readonly Action? _openSearch;
    private readonly Action? _openDownloads;
    private readonly Action<TorrentRow>? _openTorrent;

    public DiscoverView()
    {
        InitializeComponent();
        CardGrid.AddHandler(Button.ClickEvent, OnCardClicked);
        SizeChanged += (_, _) => TorrentGrid.UpdateColumns(CardGrid, Bounds.Width);
    }

    public DiscoverView(DiscoverViewModel viewModel, Action openSearch, Action openDownloads, Action<TorrentRow> openTorrent) : this()
    {
        DataContext = viewModel;
        _openSearch = openSearch;
        _openDownloads = openDownloads;
        _openTorrent = openTorrent;
        Loaded += async (_, _) => await viewModel.InitializeAsync();
    }

    private void OnSearchClicked(object? sender, RoutedEventArgs e) => _openSearch?.Invoke();

    private void OnDownloadsClicked(object? sender, RoutedEventArgs e) => _openDownloads?.Invoke();

    private void OnCardClicked(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Tag: TorrentRow row })
        {
            e.Handled = true;
            _openTorrent?.Invoke(row);
        }
    }
}

/// <summary>Responsive span from WatchTorrent 1.2.5: 3 columns from 1120px, 2 from 680px, otherwise 1.</summary>
internal static class TorrentGrid
{
    public static void UpdateColumns(ItemsControl items, double width, double three = 1120, double two = 680)
    {
        if (width <= 0) return;
        var columns = width >= three ? 3 : width >= two ? 2 : 1;
        if (items.ItemsPanelRoot is UniformGrid grid && grid.Columns != columns)
        {
            grid.Columns = columns;
        }
    }
}
