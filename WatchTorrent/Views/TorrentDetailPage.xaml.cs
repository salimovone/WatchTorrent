using WatchTorrent.ViewModels;

namespace WatchTorrent.Views
{
    public partial class TorrentDetailPage : ContentPage, IQueryAttributable
    {
        private readonly TorrentDetailViewModel _viewModel;

        public TorrentDetailPage(TorrentDetailViewModel viewModel)
        {
            InitializeComponent();

            BindingContext = _viewModel = viewModel;
        }

        public void ApplyQueryAttributes(IDictionary<string, object> query) => _viewModel.ApplyQueryAttributes(query);

        protected override void OnAppearing()
        {
            base.OnAppearing();

            _viewModel.UpdateDownloadState();
        }
    }
}
