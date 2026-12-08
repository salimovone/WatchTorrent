using L = WatchTorrent.Core.Localization.AppText;
using System.Collections.ObjectModel;
using System.Diagnostics;
using WatchTorrent.Core;
using WatchTorrent.Libtorrent;
using WatchTorrent.Platform;

namespace WatchTorrent.Services;

public sealed class DownloadService : ViewModels.ObservableObject, IDisposable
{
    private readonly TorrentPageCache _pages;
    private LibtorrentEngine? _engine;
    private Task? _initialization;
    private IAppTimer? _timer;
    private bool _refreshing;
    private long _lastSave;
    private readonly SemaphoreSlim _addLock = new(1, 1);
    private readonly HashSet<string> _streaming = new(StringComparer.OrdinalIgnoreCase);
    public ObservableCollection<DownloadItem> Items { get; } = [];
    public ObservableCollection<ViewModels.PartnerDownload> PartnerDownloads { get; } = [];
    public string DownloadDirectory { get; private set; }
    private string _connectionStatus = string.Empty;
    public string ConnectionStatus { get => L.Get(_connectionStatus); private set => SetProperty(ref _connectionStatus, value); }

    public DownloadService(TorrentPageCache pages)
    {
        _pages = pages;
        DownloadDirectory = AppHost.Current.Preferences.Get("downloads.directory", GetDefaultDownloadDirectory());
        if (OperatingSystem.IsIOS())
        {
            DownloadDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Path.GetFileName(DownloadDirectory));
        }
    }

    internal async Task<MovieInvite> DescribeMovieAsync(MovieInvite movie, Models.TorrentPageData? page)
        {
            var item = FindByMagnet(movie.Magnet);
            if (page == null && item != null) page = await _pages.LoadAsync(item.InfoHash);
            var manager = item?.Manager;
            var selected = movie.SelectFile(item);
            bool catalog = page?.Source != null;
            var size = manager?.Torrent?.Size ?? manager?.MagnetLink.Size;
            int? count = manager?.HasMetadata == true ? manager.Files.Count : page?.Detail.Files.Count;
            return movie with { Details = new MovieDetails(
                size > 0 ? Formatting.Bytes(size.Value) : page?.Size,
                page?.PosterUrl ?? page?.Detail.ImageUrl,
                page == null ? null : string.Join(" Â· ", page.Detail.Tags.Take(3)),
                catalog ? page!.Seeders : manager?.Peers.Seeds,
                catalog ? page!.Leechers : manager?.Peers.Leechs,
                catalog, count, selected == null ? null : Path.GetFileName(selected.Path),
                selected == null ? null : Formatting.Bytes(selected.Length)) };
        }


    public bool UsesCustomDirectory => DownloadDirectory != GetDefaultDownloadDirectory();

        public void RestoreDefaultDirectory()
        {
            AppHost.Current.Preferences.Remove("downloads.directory");
            DownloadDirectory = GetDefaultDownloadDirectory();
        }

        public void SetDownloadDirectory(string directory)
        {
            directory = Path.GetFullPath(directory);
            using (new FileStream(Path.Combine(directory, $".watchtorrent-{Guid.NewGuid():N}"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            AppHost.Current.Preferences.Set("downloads.directory", directory);
            DownloadDirectory = directory;
        }


    private static string GetDefaultDownloadDirectory() => AppHost.Current.DefaultDownloadDirectory;


    public Task InitializeAsync()
    {
        if (_initialization == null || _initialization.IsFaulted || _initialization.IsCanceled)
            _initialization = InitializeCoreAsync();
        return _initialization;
    }
    private async Task InitializeCoreAsync()
    {
        try
        {
        ConnectionStatus = string.Empty;
        _engine?.Dispose();
        _engine = await LibtorrentEngine.CreateAsync(Path.Combine(AppHost.Current.AppDataDirectory, "libtorrent"), AppHost.Current.IsMobile);
        var torrents = await _engine.ListAsync();
        Items.Clear();
        foreach (var torrent in torrents)
        {
            await _engine.RefreshAsync(torrent);
            Items.Add(new DownloadItem(torrent, null));
        }
        if (_timer == null)
        {
            _timer = AppHost.Current.CreateTimer(TimeSpan.FromSeconds(2), RefreshAsync);
            _timer.Start();
        }
        }
        catch (Exception ex)
        {
            ConnectionStatus = L.Get("libtorrent ishga tushmadi. ") + ex.Message;
            throw;
        }
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || _engine == null) return;
        _refreshing = true;
        try
        {
            foreach (var item in Items.ToArray())
            {
                if (item.IsBusy) continue;
                try
                {
                    await _engine.RefreshAsync(item.Manager);
                    item.Refresh();
                    if(item.IsComplete && item.IsRunning && !_streaming.Contains(item.InfoHash))
                        await PauseAsync(item);
                }
                catch (Exception ex) { Debug.WriteLine(ex); item.SetConnectionError(ex.Message); }
            }
            AppHost.Current.OnDownloadsUpdated(Items);
            if (Environment.TickCount64 - _lastSave > 30_000)
            {
                try { await SaveAsync(); _lastSave = Environment.TickCount64; }
                catch (Exception ex) { ConnectionStatus = L.Get("Yuklama holati saqlanmadi: ") + ex.Message; }
            }
        }
        finally { _refreshing = false; }
    }

    public DownloadItem? Find(string infoHash) => Items.FirstOrDefault(i => string.Equals(i.InfoHash, infoHash, StringComparison.OrdinalIgnoreCase));
    public bool Contains(string infoHash) => Find(infoHash) != null;
    public DownloadItem? FindByMagnet(string magnet) => Magnet.TryParse(magnet, out var link) ? Find(link!.Hash) : null;
    internal static string ShareMagnet(DownloadItem item) => item.Manager.MagnetLink.ToV1String();

    public async Task<DownloadItem> AddAsync(string magnetUri, string? name = null)
    {
        await InitializeAsync();
        await _addLock.WaitAsync();
        try
        {
            var hash = Magnet.Parse(magnetUri).Hash;
            if (Find(hash) is { } existing) { await ResumeAsync(existing); return existing; }
            var manager = await _engine!.AddAsync(magnetUri, hash, Directory.CreateDirectory(DownloadDirectory).FullName);
            var item = new DownloadItem(manager, name);
            Items.Insert(0, item);
            return item;
        }
        finally { _addLock.Release(); }
    }

    // "Download" on a shared-movie invitation fetches the whole torrent the partner shared, so a series
    // brings every episode, not only the one the invitation points at; that episode goes first. Files
    // skipped earlier (e.g. by streaming a single episode) are re-enabled; nothing is ever lowered.
    internal async Task<DownloadItem> DownloadInvitedAsync(MovieInvite movie, CancellationToken token = default)
    {
        var item = await AddAsync(movie.Magnet, movie.Title);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(TimeSpan.FromSeconds(45));
        try { await WaitForMetadataAsync(item, wait.Token); }
        // Without metadata yet, a new torrent downloads all files by default once it arrives.
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return item; }

        var selected = movie.SelectFile(item);
        bool changed = false;
        foreach (var file in item.Manager.Files)
        {
            var wanted = file == selected ? Priority.High : Priority.Normal;
            if (file.Priority >= wanted) continue;
            await item.Manager.SetFilePriorityAsync(file, wanted);
            changed = true;
        }
        if (changed) await SaveAsync();
        return item;
    }

    public Task PauseAsync(DownloadItem item) => SetPausedAsync(item, true);
    public Task ResumeAsync(DownloadItem item) => SetPausedAsync(item, false);
    private async Task SetPausedAsync(DownloadItem item, bool paused)
    {
        if (!item.TryBeginOperation(paused ? L.Get("Pauza qilinmoqdaâ€¦") : L.Get("Davom ettirilmoqdaâ€¦"))) return;
        try { await _engine!.SetPausedAsync(item.Manager, paused); }
        finally { item.EndOperation(); }
    }

    public async Task RemoveAsync(DownloadItem item, bool deleteFiles)
    {
        if (!item.TryBeginOperation(L.Get("O'chirilmoqdaâ€¦"))) return;
        try
        {
            await _engine!.RemoveAsync(item.Manager, deleteFiles);
            Items.Remove(item);
            await _pages.RemoveAsync(item.InfoHash);
        }
        finally { item.EndOperation(); }
    }

    public async Task WaitForMetadataAsync(DownloadItem item, CancellationToken token)
    {
        await ResumeAsync(item);
        while (!item.Manager.HasMetadata)
        {
            token.ThrowIfCancellationRequested();
            await _engine!.RefreshAsync(item.Manager, token);
            if (item.Manager.State == TorrentState.Error) throw new IOException(item.Manager.Error?.Reason);
            await Task.Delay(400, token);
        }
    }

    public async Task<Stream> OpenStreamAsync(DownloadItem item, ITorrentManagerFile file, bool onlyThisFile, CancellationToken token)
    {
        foreach (var other in item.Manager.Files)
        {
            token.ThrowIfCancellationRequested();
            await item.Manager.SetFilePriorityAsync(other, other == file ? Priority.Highest : MediaFiles.IsSubtitle(other) ? Priority.High : onlyThisFile ? Priority.DoNotDownload : Priority.Normal);
        }
        await ResumeAsync(item);
        var stream = await _engine!.OpenStreamAsync(item.Manager, file, token);
        _streaming.Add(item.InfoHash);
        return stream;
    }
    public async Task CloseStreamAsync(DownloadItem item, Stream? stream)
    {
        stream?.Dispose();
        _streaming.Remove(item.InfoHash);
        try { await _engine!.EndStreamingAsync(item.Manager); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }
    // Resume data is saved without pausing active peer connections.
    public async Task SaveAsync()
    {
        var engine=_engine;
        if(engine==null)return;
        try { await engine.SaveAsync(); }
        catch(ObjectDisposedException) when(_engine==null) { }
        catch(Exception ex)
        {
            ConnectionStatus=L.Get("Yuklama holati saqlanmadi: ")+ex.Message;
            Debug.WriteLine(ex);
        }
    }
    public void Dispose()
    {
        _timer?.Stop();
        var engine=_engine;
        _engine=null;
        try { engine?.Dispose(); }
        catch(Exception ex) { Debug.WriteLine("[Downloads] Final save failed: "+ex); }
    }
}
