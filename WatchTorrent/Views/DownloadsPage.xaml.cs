using WatchTorrent.Services;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Views
{
    public partial class DownloadsPage : ContentPage
    {
        public DownloadsPage(DownloadsViewModel viewModel)
        {
            InitializeComponent();

            BindingContext = viewModel;
#if WINDOWS
            SizeChanged += (_, _) => UpdateDesktopSpan();
#endif
        }

#if WINDOWS
        private void UpdateDesktopSpan()
        {
            if (Width <= 0) return;
            DownloadsGridLayout.Span = Width >= 880 ? 2 : 1;
        }
#endif

        private bool _openingDetails;

        private async void OnSearchClicked(object? sender, EventArgs e) => await Routes.OpenSearchAsync();

        private async void OnDownloadSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (sender is not CollectionView list || e.CurrentSelection.FirstOrDefault() is not DownloadItem item) return;
            list.SelectedItem = null;
            if (_openingDetails) return;
            _openingDetails = true;
            try { await Routes.OpenDownloadAsync(item); }
            finally { _openingDetails = false; }
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();

            // Sahifa ochiq va yuklash ketayotganda ekran o'chmaydi (Sozlamalarda o'chirish mumkin).
            DownloadKeepAlive.SetPageVisible(true);
        }

        protected override void OnDisappearing()
        {
            base.OnDisappearing();

            DownloadKeepAlive.SetPageVisible(false);
        }
    }
}
