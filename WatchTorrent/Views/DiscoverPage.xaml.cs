using WatchTorrent.ViewModels;

namespace WatchTorrent.Views
{
    public partial class DiscoverPage : ContentPage
    {
        protected override bool OnBackButtonPressed() => Controls.DropdownMenu.Dismiss(this) || base.OnBackButtonPressed();

        private readonly DiscoverViewModel _viewModel;

        public DiscoverPage(DiscoverViewModel viewModel)
        {
            InitializeComponent();

            BindingContext = _viewModel = viewModel;
#if WINDOWS
            SizeChanged += (_, _) => UpdateDesktopSpan();
#endif
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();

            await _viewModel.InitializeAsync();
        }

#if WINDOWS
        private void UpdateDesktopSpan()
        {
            if (Width <= 0) return;
            DesktopGridLayout.Span = Width >= 1120 ? 3 : Width >= 680 ? 2 : 1;
        }
#endif

        private async void OnSearchClicked(object? sender, EventArgs e) => await Routes.OpenSearchAsync();

        private async void OnDownloadsClicked(object? sender, EventArgs e) => await Shell.Current.GoToAsync(Routes.Downloads);

        private async void OnTorrentSelected(object? sender, SelectionChangedEventArgs e)
        {
            await Routes.OpenTorrentAsync(sender, e);
        }
    }
}
