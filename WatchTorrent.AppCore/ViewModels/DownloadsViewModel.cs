using L = WatchTorrent.Core.Localization.AppText;
using System.Collections.ObjectModel;
using WatchTorrent.Platform;
using WatchTorrent.Services;

namespace WatchTorrent.ViewModels
{
    public class DownloadsViewModel : ObservableObject
    {
        private const string RemoveKeepFiles = "Faqat ro'yxatdan";
        private const string RemoveWithFiles = "Fayllari bilan birga";

        private readonly DownloadService _service;

        public DownloadsViewModel(DownloadService service)
        {
            _service = service;
            service.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(service.ConnectionStatus)) OnPropertyChanged(nameof(EngineStatus)); };
            _service.Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
            service.PartnerDownloads.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));

            ToggleCommand = new AppCommand<DownloadItem>(async item => await ToggleAsync(item));
            RemoveCommand = new AppCommand<DownloadItem>(async item => await RemoveAsync(item));
            OpenCommand = new AppCommand<DownloadItem>(async item => await OpenAsync(item));
            WatchCommand = new AppCommand<DownloadItem>(async item =>
            {
                if (item != null) await AppHost.Current.WatchDownloadAsync(item);
            });
        }

        public ObservableCollection<DownloadItem> Items => _service.Items;

        public ObservableCollection<PartnerDownload> PartnerDownloads => _service.PartnerDownloads;
        public bool IsEmpty => Items.Count == 0 && PartnerDownloads.Count == 0;

        public string DownloadDirectory => _service.DownloadDirectory;
        public string EngineStatus => L.Get(_service.ConnectionStatus);

        public AppCommand<DownloadItem> ToggleCommand { get; }

        public AppCommand<DownloadItem> RemoveCommand { get; }

        public AppCommand<DownloadItem> OpenCommand { get; }

        public AppCommand<DownloadItem> WatchCommand { get; }

        private async Task ToggleAsync(DownloadItem? item)
        {
            if (item == null || item.IsBusy || item.IsComplete) return;
            try
            {
                if (item.IsRunning)
                {
                    await _service.PauseAsync(item);
                }
                else
                {
                    await _service.ResumeAsync(item);
                }
            }
            catch (Exception ex)
            {
                await AppHost.Current.AlertAsync(L.Get("Xatolik"), ex.Message, "OK");
            }
        }

        private async Task RemoveAsync(DownloadItem? item)
        {
            if (item == null || item.IsBusy) return;
            var keepFiles = L.Get(RemoveKeepFiles);
            var deleteFiles = L.Get(RemoveWithFiles);
            var choice = await AppHost.Current.ActionSheetAsync(
                L.F("S001", item.Name),
                L.Get("Bekor qilish"),
                deleteFiles,
                keepFiles);

            if (choice != keepFiles && choice != deleteFiles)
            {
                return;
            }

            try
            {
                await _service.RemoveAsync(item, deleteFiles: choice == deleteFiles);
            }
            catch (Exception ex)
            {
                await AppHost.Current.AlertAsync(L.Get("O'chirib bo'lmadi"), ex.Message, "OK");
            }
        }

        private static async Task OpenAsync(DownloadItem? item)
        {
            if (item == null) return;
            try
            {
                await AppHost.Current.OpenDownloadAsync(item);
            }
            catch (Exception ex)
            {
                await AppHost.Current.AlertAsync(L.Get("Ochib bo'lmadi"), ex.Message, "OK");
            }
        }
    }
}
