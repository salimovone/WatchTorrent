using Avalonia.Threading;
using TorrentReader.Http;
using WatchTorrent.Desktop.Views;
using WatchTorrent.Platform;

namespace WatchTorrent.Desktop.Services;

internal sealed class DesktopCloudflareSolver(Func<MainWindow?> getMainWindow)
{
    private const string UserAgentKey = "cloudflare.user_agent";
    private const string CookiesKey = "cloudflare.cookies";

    public CloudflareClearance? LoadSaved()
    {
        var userAgent = AppHost.Current.Preferences.Get(UserAgentKey, string.Empty);
        var cookies = AppHost.Current.Preferences.Get(CookiesKey, string.Empty);
        if (string.IsNullOrEmpty(userAgent) || string.IsNullOrEmpty(cookies))
        {
            return null;
        }
        return new CloudflareClearance(userAgent, cookies);
    }

    public Task<CloudflareClearance?> SolveAsync(Uri url)
    {
        var tcs = new TaskCompletionSource<CloudflareClearance?>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var owner = getMainWindow();
                if (owner == null) { tcs.TrySetResult(null); return; }
                var clearance = await CloudflarePromptWindow.ShowAsync(owner, url);
                if (clearance != null)
                {
                    AppHost.Current.Preferences.Set(UserAgentKey, clearance.UserAgent);
                    AppHost.Current.Preferences.Set(CookiesKey, clearance.Cookies);
                }
                tcs.TrySetResult(clearance);
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }
}
