using L = WatchTorrent.Core.Localization.AppText;
using WatchTorrent.Platform;
using WatchTorrent.Services;

namespace WatchTorrent.ViewModels
{
    public class SettingsViewModel : ObservableObject
    {
        private readonly DownloadService _downloads;
        private bool _isBatteryUnrestricted;
        public string LanguageFlag => L.Language == "uz" ? "flag_uz.png" : "flag_en.png";
        public IReadOnlyList<LanguageOption> LanguageOptions { get; } =
            [new("system"), new("uz"), new("en")];
        public int LanguageIndex
        {
            get => WatchTorrent.Localization.AppLanguage.Preference switch { "uz" => 1, "en" => 2, _ => 0 };
            set
            {
                if (value is < 0 or > 2 || value == LanguageIndex) return;
                WatchTorrent.Localization.AppLanguage.Select(LanguageOptions[value].Id);
                OnPropertyChanged();
            }
        }

        public SettingsViewModel(DownloadService downloads)
        {
            _downloads = downloads;

            RequestBatteryExemptionCommand = new AppCommand(RequestBatteryExemption);

        }

        public bool HdrOutput
        {
            get => AppSettings.HdrOutput;
            set
            {
                AppSettings.HdrOutput = value;
                OnPropertyChanged();
            }
        }

        public string HdrDescription => L.Get(AppHost.Current.IsHdrDisplaySupported
            ? L.Instance["SettingsHdrHelp"]
            : AppHost.Current.CanSwitchHdr ? L.Get("HDR videolar ekraningizga mos rang va yorqinlikda ko'rsatiladi.")
                : L.Get("HDR videolarning rang va yorqinligi ekranga avtomatik moslanadi."));

        public bool CanSwitchHdr => AppHost.Current.CanSwitchHdr;

        public bool CanUseNvidiaSuperResolution => AppHost.Current.CanUseNvidiaSuperResolution;

        public bool NvidiaSuperResolutionOutput
        {
            get => AppSettings.NvidiaSuperResolution;
            set
            {
                AppSettings.NvidiaSuperResolution = value;
                OnPropertyChanged();
            }
        }

        public bool KeepScreenOnInDownloads
        {
            get => AppSettings.KeepScreenOnInDownloads;
            set
            {
                AppSettings.KeepScreenOnInDownloads = value;
                OnPropertyChanged();
            }
        }

        public bool BackgroundDownloads
        {
            get => AppSettings.BackgroundDownloads;
            set
            {
                AppSettings.BackgroundDownloads = value;
                OnPropertyChanged();
            }
        }

        public string BackgroundDownloadsDescription => L.Get(AppHost.Current.IsAndroid
            ? L.Instance["SettingsBackgroundHelp"]
            : L.Get("Yuklash davom etayotganda kompyuter uyqu rejimiga o'tmaydi."));

        /// <summary>Batareya cheklovi faqat Android'da (Samsung fon ilovalarini tez to'xtatadi).</summary>
        public bool HasBatterySetting => AppHost.Current.IsAndroid;

        public bool IsBatteryUnrestricted
        {
            get => _isBatteryUnrestricted;
            private set
            {
                if (SetProperty(ref _isBatteryUnrestricted, value))
                {
                    OnPropertyChanged(nameof(BatteryStatus));
                }
            }
        }

        public string BatteryStatus => L.Get(IsBatteryUnrestricted
            ? L.Get("Cheklanmagan — tizim fondagi yuklashni to'xtatmaydi.")
            : L.Get("Cheklangan — tizim uzoq vaqt fonda qolgan yuklashni to'xtatib qo'yishi mumkin."));

        public AppCommand RequestBatteryExemptionCommand { get; }

        public string DownloadDirectory => _downloads.DownloadDirectory;
        public bool UsesCustomDirectory => _downloads.UsesCustomDirectory;

        public void SetDownloadDirectory(string path)
        {
            _downloads.SetDownloadDirectory(path);
            OnPropertyChanged(nameof(DownloadDirectory));
            OnPropertyChanged(nameof(UsesCustomDirectory));
        }

        public void RestoreDefaultDirectory()
        {
            _downloads.RestoreDefaultDirectory();
            OnPropertyChanged(nameof(DownloadDirectory));
            OnPropertyChanged(nameof(UsesCustomDirectory));
        }

        public string AppVersion => $"WatchTorrent {AppHost.Current.AppVersion}";

        /// <summary>Sahifa ochilganda: foydalanuvchi tizim sozlamalarida o'zgartirgan bo'lishi mumkin.</summary>
        public void Refresh()
        {
            IsBatteryUnrestricted = AppHost.Current.IsBatteryUnrestricted;
        }

        private void RequestBatteryExemption() => AppHost.Current.RequestBatteryExemption();
    }

    public sealed class LanguageOption(string id) : ObservableObject
    {
        public string Id { get; } = id;
        public string Title => Id switch
        {
            "uz" => "O‘zbekcha",
            "en" => "English",
            _ => WatchTorrent.Core.Localization.AppText.Instance["LanguageSystem"]
        };
    }
}
