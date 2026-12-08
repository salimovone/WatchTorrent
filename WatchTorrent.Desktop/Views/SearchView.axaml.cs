using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Desktop.Views;

public partial class SearchView : UserControl
{
    private readonly SearchViewModel? _viewModel;
    private readonly Action<TorrentRow>? _openTorrent;

    public SearchView()
    {
        InitializeComponent();
    }

    public SearchView(SearchViewModel viewModel, Action<TorrentRow> openTorrent) : this()
    {
        DataContext = _viewModel = viewModel;
        _openTorrent = openTorrent;
        _viewModel.ResultsReplaced += (_, _) => Dispatcher.UIThread.Post(() => ResultsScroll.Offset = default);
    }

    public void FocusSearch() => Dispatcher.UIThread.Post(() => SearchInput.Focus());

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel?.HasQuery == true)
        {
            _viewModel.SearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnResultsScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_viewModel == null) return;
        if (ResultsScroll.Extent.Height > 0 &&
            ResultsScroll.Offset.Y + ResultsScroll.Viewport.Height >= ResultsScroll.Extent.Height - 240)
        {
            _viewModel.LoadMoreCommand.Execute(null);
        }
    }

    private void OnCardClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TorrentRow row })
        {
            _openTorrent?.Invoke(row);
        }
    }
}
