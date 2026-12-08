using WatchTorrent.Core;
using WatchTorrent.Desktop.Views;
using WatchTorrent.Models;
using WatchTorrent.Platform;
using WatchTorrent.Services;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Services;

internal sealed class DesktopCallCoordinator
{
    private readonly DownloadService _downloads;
    private readonly Func<MainWindow?> _getMainWindow;
    private Guid _dialogId;
    private MovieChoiceWindow? _dialog;
    private WatchSession? _session;
    private MovieInvite? _outgoing;

    public DesktopCallCoordinator(DownloadService downloads, Func<MainWindow?> getMainWindow)
    {
        _downloads = downloads;
        _getMainWindow = getMainWindow;
        Call.ControlReceived += OnControl;
        Call.MovieReceived += OnMovieReceived;
    }

    public VoiceCall Call { get; } = new();

    private async Task<string> ChooseAsync(MovieInvite movie, bool local, bool waiting, string? file)
    {
        var owner = _getMainWindow() ?? throw new InvalidOperationException("No active window.");
        _dialogId = movie.Session;
        var dialog = _dialog = new MovieChoiceWindow(movie, local, waiting, file);
        try
        {
            _ = dialog.ShowDialog(owner);
            if (waiting) Call.Invite(movie);
            return await dialog.Result.Task.WaitAsync(TimeSpan.FromMinutes(2), Call.Token);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            _dialog = null;
            _dialogId = Guid.Empty;
        }
    }

    private void OnControl(WatchMessage m)
    {
        if (_dialogId == m.Session && m.Action is "accepted" or "download" or "decline" or "cancel")
        {
            _dialog?.Result.TrySetResult(m.Action);
        }

        if (m.Action == "download" && _outgoing?.Session == m.Session && _dialogId == m.Session)
        {
            if (!_downloads.PartnerDownloads.Any(p => p.Id == m.Session))
            {
                _downloads.PartnerDownloads.Add(new(m.Session, _outgoing.Title));
            }
        }

        if (_downloads.PartnerDownloads.FirstOrDefault(p => p.Id == m.Session) is { } report)
        {
            if (m.Action == "progress") report.Percent = (int)Math.Clamp(m.Position, 0, 100);
            if (m.Action == "removed") _downloads.PartnerDownloads.Remove(report);
        }
    }

    public async Task<WatchSession?> InviteMovieAsync(string magnet, string title, TorrentPageData? page)
    {
        if (_dialog != null || _outgoing != null || _session is { Closed: false }) return null;
        var movie = MovieInvite.Create(magnet, title);
        _outgoing = movie;
        try
        {
            movie = await _downloads.DescribeMovieAsync(movie, page);
            if (_dialog != null || !Call.Connected) return null;
            var answer = await ChooseAsync(movie, false, true, null);
            if (answer == "accepted" && Call.Connected) return _session = new(Call, movie.Session, true);
            if (answer == "download")
            {
                await EnsureMovieDownloadAsync(movie);
                await AppHost.Current.AlertAsync(L.Get("Sherigingiz yuklab olishni tanladi"), L.F("S265", title), "OK");
            }
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { await AppHost.Current.AlertAsync(L.Get("Film taklifi"), L.Get("Javob kutilgan vaqt tugadi."), "OK"); }
        catch (Exception ex) { await AppHost.Current.AlertAsync(L.Get("Film taklifi"), ex.Message, "OK"); }
        finally
        {
            _outgoing = null;
            if (_session?.Id != movie.Session) Call.Send(new(movie.Session, "cancel"));
        }
        return null;
    }

    private async void OnMovieReceived(MovieInvite movie, CancellationToken token)
    {
        if (_dialog != null || _session is { Closed: false } || movie.Session == Guid.Empty)
        {
            Call.Send(new(movie.Session, "decline"));
            return;
        }
        try
        {
            await _downloads.InitializeAsync();
            token.ThrowIfCancellationRequested();
            var item = _downloads.FindByMagnet(movie.Magnet);
            var file = movie.SelectFile(item);
            bool local = file != null && file.BitField.AllTrue && File.Exists(file.FullPath);
            var choice = await ChooseAsync(movie, local, false, file == null ? null : Path.GetFileName(file.Path));
            token.ThrowIfCancellationRequested();
            if (choice == "download")
            {
                var download = await EnsureMovieDownloadAsync(movie);
                Call.Send(new(movie.Session, "download"));
                await ReportProgressAsync(movie.Session, download, token);
                return;
            }
            if (choice != "watch") { Call.Send(new(movie.Session, "decline")); return; }
            var mainWindow = _getMainWindow();
            if (mainWindow == null) return;
            await mainWindow.LeavePlayerIfOpenAsync();
            var shared = _session = new(Call, movie.Session, false);
            Call.Send(new(movie.Session, "accepted"));
            await mainWindow.OpenSharedPlayerAsync(movie.Title, movie.FileIndex, shared, local ? item!.InfoHash : null, local ? null : movie.Magnet);
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { }
        catch { Call.Send(new(movie.Session, "decline")); }
    }

    private async Task<DownloadItem> EnsureMovieDownloadAsync(MovieInvite movie)
    {
        await _downloads.InitializeAsync();
        var item = _downloads.FindByMagnet(movie.Magnet);
        if (item != null) return item;
        item = await _downloads.AddAsync(movie.Magnet, movie.Title);
        var wait = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await _downloads.WaitForMetadataAsync(item, wait.Token);
        var file = movie.SelectFile(item);
        if (file != null)
        {
            foreach (var other in item.Manager.Files)
            {
                await item.Manager.SetFilePriorityAsync(other, other == file ? Priority.High :
                    MediaFiles.IsSubtitle(other) ? Priority.High : Priority.DoNotDownload);
            }
        }
        return item;
    }

    private async Task ReportProgressAsync(Guid sessionId, DownloadItem item, CancellationToken token)
    {
        int last = -1;
        while (!token.IsCancellationRequested && Call.Connected)
        {
            if (!_downloads.Contains(item.InfoHash)) { Call.Send(new(sessionId, "removed")); return; }
            int percent = (int)Math.Clamp(Math.Floor(item.Progress * 100), 0, 100);
            if (percent != last) { last = percent; Call.Send(new(sessionId, "progress", percent)); }
            if (item.IsComplete) return;
            await Task.Delay(2000, token);
        }
    }
}
