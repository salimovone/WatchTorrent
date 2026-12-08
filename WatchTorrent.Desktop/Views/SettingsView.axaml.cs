using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using WatchTorrent.ViewModels;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Views;

public partial class SettingsView : UserControl
{
    private readonly SettingsViewModel? _viewModel;

    public SettingsView()
    {
        InitializeComponent();
    }

    public SettingsView(SettingsViewModel viewModel) : this()
    {
        DataContext = _viewModel = viewModel;
        Loaded += (_, _) => _viewModel.Refresh();
    }

    private async void ChooseFolder(object? sender, RoutedEventArgs e)
    {
        if (_viewModel == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = L.Get("S115")
            });
            var localPath = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                _viewModel.SetDownloadDirectory(localPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await DialogWindow.ShowAlertAsync(
                owner,
                L.Get("Papka tanlanmadi"),
                L.Get("Telefon yoki kompyuterdagi yozish mumkin bo‘lgan boshqa papkani tanlang."),
                L.Get("Yopish"));
        }
        finally
        {
            if (sender is Button b) b.IsEnabled = true;
        }
    }

    private void RestoreFolder(object? sender, RoutedEventArgs e) => _viewModel?.RestoreDefaultDirectory();
}
