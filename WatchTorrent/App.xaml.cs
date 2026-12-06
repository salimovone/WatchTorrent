using System.Diagnostics;
using WatchTorrent.Services;

namespace WatchTorrent
{
    public partial class App : Application
    {
        private readonly DownloadService _downloads;

        public App(DownloadService downloads)
        {
            InitializeComponent();

            UserAppTheme = AppTheme.Dark;
            _downloads = downloads;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var shell = new AppShell(_downloads);
            var window = new Window(shell) { Title = "WatchTorrent" };
#if WINDOWS
            window.TitleBar = new TitleBar
            {
                Title = "WatchTorrent",
                Icon = "appicon.png",
                BackgroundColor = Color.FromRgb(18, 20, 23),
                ForegroundColor = Color.FromRgb(245, 247, 242),
                HeightRequest = 32
            };
#endif
            window.Destroying += (_, _) => { shell.Call.End(); _downloads.Dispose(); };

            // Oldingi sessiyadagi yuklamalar ilova ochilishi bilan davom etadi.
            _ = InitializeDownloadsAsync();

            window.Stopped += async (_, _) => await _downloads.SaveAsync();
            window.Resumed += (_, _) => Localization.AppLanguage.RefreshSystemLanguage();

            return window;
        }

        private async Task InitializeDownloadsAsync()
        {
            try
            {
                await _downloads.InitializeAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Downloads] Ishga tushmadi: {ex}");
            }
        }
    }
}
