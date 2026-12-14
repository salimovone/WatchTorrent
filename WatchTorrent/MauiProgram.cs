using LibVLCSharp.MAUI;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using TorrentReader;
using WatchTorrent.Platform;
using WatchTorrent.Services;
using WatchTorrent.ViewModels;
using WatchTorrent.Views;

namespace WatchTorrent
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            AppHost.Current = new MauiAppHost();
            Localization.AppLanguage.Initialize();
#if ANDROID
            Microsoft.Maui.Handlers.PickerHandler.Mapper.AppendToMapping("WatchTorrentInput", (handler, _) =>
                handler.PlatformView.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent));
            Microsoft.Maui.Handlers.SearchBarHandler.Mapper.AppendToMapping("WatchTorrentInput", (handler, _) =>
                handler.PlatformView.FindViewById(Resource.Id.search_plate)?.SetBackgroundColor(Android.Graphics.Color.Transparent));
#endif
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseLibVLCSharp()
#if ANDROID
                .ConfigureMauiHandlers(handlers => handlers.AddHandler<Controls.SubtitleSurface, Controls.SubtitleSurfaceHandler>())
#elif WINDOWS
                .ConfigureLifecycleEvents(events => events.AddWindows(windows => windows.OnWindowCreated(ConfigureDesktopWindow)))
#endif
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

#if WINDOWS
            Microsoft.Maui.Controls.Handlers.Items.CollectionViewHandler.Mapper.AppendToMapping(
                "WatchTorrentNoItemChrome",
                (handler, _) =>
                {
                    if (handler.PlatformView is Microsoft.UI.Xaml.Controls.ListViewBase listViewBase)
                        ConfigureCollectionViewNoChrome(listViewBase);
                });
#endif

            builder.Services.AddSingleton<CloudflareSolver>();
            builder.Services.AddSingleton(services =>
            {
                var solver = services.GetRequiredService<CloudflareSolver>();

                // Saqlangan cf_clearance bo'lsa WebView har safar ochilmaydi.
                var client = new TorrentClient(solver.SolveAsync) { Clearance = solver.LoadSaved() };
                client.ClearanceUpdated += solver.SaveClearance;
                return client;
            });
            builder.Services.AddSingleton(new TorrentPageCache(Path.Combine(FileSystem.AppDataDirectory, "torrent-pages")));
            builder.Services.AddSingleton<DownloadService>();
            builder.Services.AddSingleton<PosterService>();

            builder.Services.AddTransient<DiscoverViewModel>();
            builder.Services.AddTransient<SearchViewModel>();
            builder.Services.AddTransient<TorrentDetailViewModel>();
            builder.Services.AddTransient<DownloadsViewModel>();
            builder.Services.AddTransient<PlayerViewModel>();
            builder.Services.AddTransient<SettingsViewModel>();

            builder.Services.AddTransient<DiscoverPage>();
            builder.Services.AddTransient<SearchPage>();
            builder.Services.AddTransient<TorrentDetailPage>();
            builder.Services.AddTransient<DescriptionPage>();
            builder.Services.AddTransient<DownloadsPage>();
            builder.Services.AddTransient<PlayerPage>();
            builder.Services.AddTransient<ImageViewerPage>();
            builder.Services.AddTransient<SettingsPage>();
            builder.Services.AddTransient<DirectConnectionTestPage>();

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }

#if WINDOWS
        private static void ConfigureDesktopWindow(Microsoft.UI.Xaml.Window window)
        {
            var appWindow = window.AppWindow;
            appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "watchtorrent.ico"));

            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(appWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
            var width = Math.Min(1240, Math.Max(760, (int)(area.WorkArea.Width * 0.86)));
            var height = Math.Min(800, Math.Max(540, (int)(area.WorkArea.Height * 0.86)));
            appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
                area.WorkArea.X + (area.WorkArea.Width - width) / 2,
                area.WorkArea.Y + (area.WorkArea.Height - height) / 2,
                width,
                height));

            if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 760;
                presenter.PreferredMinimumHeight = 540;
            }

            if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
                window.SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();

            if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
            {
                var bg = global::Windows.UI.Color.FromArgb(255, 18, 20, 23);
                var transparent = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);
                var hover = global::Windows.UI.Color.FromArgb(255, 42, 46, 52);
                var pressed = global::Windows.UI.Color.FromArgb(255, 56, 61, 68);
                var fg = global::Windows.UI.Color.FromArgb(255, 245, 247, 242);
                var muted = global::Windows.UI.Color.FromArgb(255, 167, 170, 168);

                var titleBar = appWindow.TitleBar;
                titleBar.BackgroundColor = bg;
                titleBar.ForegroundColor = fg;
                titleBar.InactiveBackgroundColor = bg;
                titleBar.InactiveForegroundColor = muted;
                titleBar.ButtonBackgroundColor = transparent;
                titleBar.ButtonForegroundColor = fg;
                titleBar.ButtonHoverBackgroundColor = hover;
                titleBar.ButtonHoverForegroundColor = fg;
                titleBar.ButtonPressedBackgroundColor = pressed;
                titleBar.ButtonPressedForegroundColor = fg;
                titleBar.ButtonInactiveBackgroundColor = transparent;
                titleBar.ButtonInactiveForegroundColor = muted;
            }
        }

        private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush TransparentBrush =
            new(Microsoft.UI.Colors.Transparent);

        private static Microsoft.UI.Xaml.Style? listItemStyle;
        private static Microsoft.UI.Xaml.Style? gridItemStyle;

        private static Microsoft.UI.Xaml.Style GetNoChromeItemStyle(bool isGrid)
        {
            ref var cached = ref (isGrid ? ref gridItemStyle : ref listItemStyle);
            if (cached != null) return cached;

            var targetType = isGrid
                ? typeof(Microsoft.UI.Xaml.Controls.GridViewItem)
                : typeof(Microsoft.UI.Xaml.Controls.ListViewItem);
            var targetName = isGrid ? "GridViewItem" : "ListViewItem";

            var template = (Microsoft.UI.Xaml.Controls.ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                $@"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" TargetType=""{targetName}"">
                    <ContentPresenter
                        Content=""{{TemplateBinding Content}}""
                        ContentTemplate=""{{TemplateBinding ContentTemplate}}""
                        ContentTransitions=""{{TemplateBinding ContentTransitions}}""
                        HorizontalAlignment=""Stretch""
                        VerticalAlignment=""Stretch""
                        HorizontalContentAlignment=""{{TemplateBinding HorizontalContentAlignment}}""
                        VerticalContentAlignment=""{{TemplateBinding VerticalContentAlignment}}""
                        Margin=""{{TemplateBinding Padding}}"" />
                </ControlTemplate>");

            var style = new Microsoft.UI.Xaml.Style(targetType);
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.BackgroundProperty, TransparentBrush));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty, TransparentBrush));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.BorderThicknessProperty, new Microsoft.UI.Xaml.Thickness(0)));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.PaddingProperty, new Microsoft.UI.Xaml.Thickness(0)));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.FrameworkElement.MarginProperty, new Microsoft.UI.Xaml.Thickness(0)));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.FrameworkElement.MinWidthProperty, 0.0));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.FrameworkElement.MinHeightProperty, 0.0));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.HorizontalContentAlignmentProperty, Microsoft.UI.Xaml.HorizontalAlignment.Stretch));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.VerticalContentAlignmentProperty, Microsoft.UI.Xaml.VerticalAlignment.Stretch));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.UIElement.UseSystemFocusVisualsProperty, false));
            style.Setters.Add(new Microsoft.UI.Xaml.Setter(Microsoft.UI.Xaml.Controls.Control.TemplateProperty, template));

            cached = style;
            return style;
        }

        private static void ConfigureCollectionViewNoChrome(Microsoft.UI.Xaml.Controls.ListViewBase listViewBase)
        {
            var style = GetNoChromeItemStyle(listViewBase is Microsoft.UI.Xaml.Controls.GridView);
            if (!ReferenceEquals(listViewBase.ItemContainerStyle, style))
                listViewBase.ItemContainerStyle = style;

            listViewBase.ContainerContentChanging -= OnCollectionContainerChanging;
            listViewBase.ContainerContentChanging += OnCollectionContainerChanging;
        }

        private static void OnCollectionContainerChanging(
            Microsoft.UI.Xaml.Controls.ListViewBase sender,
            Microsoft.UI.Xaml.Controls.ContainerContentChangingEventArgs args)
        {
            var style = GetNoChromeItemStyle(sender is Microsoft.UI.Xaml.Controls.GridView);
            if (!ReferenceEquals(sender.ItemContainerStyle, style))
                sender.ItemContainerStyle = style;

            if (args.ItemContainer is Microsoft.UI.Xaml.Controls.Primitives.SelectorItem item)
            {
                item.Background = TransparentBrush;
                item.BorderBrush = TransparentBrush;
                item.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
                item.Margin = new Microsoft.UI.Xaml.Thickness(0);
                item.Padding = new Microsoft.UI.Xaml.Thickness(0);
                item.UseSystemFocusVisuals = false;
            }
        }
#endif
    }
}
