using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using TorrentReader;
using WatchTorrent.Desktop.Services;
using WatchTorrent.Desktop.Views;
using WatchTorrent.Localization;
using WatchTorrent.Platform;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;

namespace WatchTorrent.Desktop;

public partial class App : Application
{
    public static IServiceProvider? Services { get; private set; }
    private MainWindow? _mainWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        AppHost.Current = new DesktopAppHost(() => _mainWindow);
        AppLanguage.Initialize();

        var services = new ServiceCollection();
        services.AddSingleton(_ => new DesktopCloudflareSolver(() => _mainWindow));
        services.AddSingleton(sp =>
        {
            var solver = sp.GetRequiredService<DesktopCloudflareSolver>();
            var client = new TorrentClient(solver.SolveAsync) { Clearance = solver.LoadSaved() };
            client.ClearanceUpdated += solver.SaveClearance;
            return client;
        });
        services.AddSingleton(new TorrentPageCache(Path.Combine(AppHost.Current.AppDataDirectory, "torrent-pages")));
        services.AddSingleton<DownloadService>();
        services.AddSingleton<PosterService>();
        services.AddSingleton(sp => new DesktopCallCoordinator(sp.GetRequiredService<DownloadService>(), () => _mainWindow));

        services.AddTransient<DiscoverViewModel>();
        services.AddTransient<SearchViewModel>();
        services.AddTransient<TorrentDetailViewModel>();
        services.AddTransient<DownloadsViewModel>();
        services.AddTransient<PlayerViewModel>();
        services.AddTransient<SettingsViewModel>();

        Services = services.BuildServiceProvider();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _mainWindow = new MainWindow(Services);
            desktop.MainWindow = _mainWindow;
            desktop.Exit += (_, _) =>
            {
                DesktopSleepInhibitor.Set("downloads", false);
                DesktopSleepInhibitor.Set("player", false);
                Services.GetService<DownloadService>()?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
