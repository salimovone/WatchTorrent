using WatchTorrent.ViewModels;

namespace WatchTorrent.Views
{
    public partial class SearchPage : ContentPage
    {
        protected override bool OnBackButtonPressed() => Controls.DropdownMenu.Dismiss(this) || base.OnBackButtonPressed();

        private readonly SearchViewModel _viewModel;

        public SearchPage(SearchViewModel viewModel)
        {
            InitializeComponent();

            BindingContext = _viewModel = viewModel;
            _viewModel.ResultsReplaced += OnResultsReplaced;
#if WINDOWS
            SizeChanged += (_, _) => UpdateDesktopSpan();
#endif
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();
#if WINDOWS
            Dispatcher.Dispatch(() => SearchInput.Focus());
#endif
        }

#if WINDOWS
        private void UpdateDesktopSpan()
        {
            if (Width <= 0) return;
            ResultsGridLayout.Span = Width >= 1120 ? 3 : Width >= 680 ? 2 : 1;
        }
#endif

        private async void OnSearchPressed(object? sender, EventArgs e)
        {
#if !WINDOWS
            await SearchInput.HideSoftInputAsync(CancellationToken.None);
            SearchInput.Unfocus();
#else
            await Task.CompletedTask;
#endif
            _viewModel.SearchCommand.Execute(null);
        }

        private void OnResultsReplaced(object? sender, EventArgs e)
        {
            var first = _viewModel.Items.FirstOrDefault();
            Dispatcher.Dispatch(() =>
            {
                if (first != null && first == _viewModel.Items.FirstOrDefault())
                    ResultsList.ScrollTo(first, position: ScrollToPosition.Start, animate: false);
            });
        }

        private async void OnTorrentSelected(object? sender, SelectionChangedEventArgs e)
        {
            await Routes.OpenTorrentAsync(sender, e);
        }
    }
}
