using System.Collections.Concurrent;
using System.Net;
using Avalonia.Media.Imaging;

namespace WatchTorrent.Desktop.Services;

internal static class PosterBitmapCache
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly ConcurrentDictionary<string, Lazy<Task<Bitmap?>>> Cache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Throttle = new(4, 4);

    static PosterBitmapCache()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("WatchTorrent/1.3.3");
    }

    public static Task<Bitmap?> LoadAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return Task.FromResult<Bitmap?>(null);
        }

        return Cache.GetOrAdd(url, _ => new Lazy<Task<Bitmap?>>(() => FetchAsync(uri, url))).Value;
    }

    private static async Task<Bitmap?> FetchAsync(Uri uri, string key)
    {
        await Throttle.WaitAsync().ConfigureAwait(false);
        try
        {
            var bytes = await Http.GetByteArrayAsync(uri).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch
        {
            Cache.TryRemove(key, out _);
            return null;
        }
        finally
        {
            Throttle.Release();
        }
    }
}
