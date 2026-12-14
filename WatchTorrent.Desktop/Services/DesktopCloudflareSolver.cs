using Avalonia.Threading;
using TorrentReader.Http;
using WatchTorrent.Desktop.Views;
using WatchTorrent.Platform;

namespace WatchTorrent.Desktop.Services;

internal sealed class DesktopCloudflareSolver(Func<MainWindow?> getMainWindow)
{
    private const string UserAgentKey = "cloudflare.user_agent";
    private const string CookiesKey = "cloudflare.cookies";
    private readonly SemaphoreSlim _solveLock = new(1, 1);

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

    public void SaveClearance(CloudflareClearance? clearance)
    {
        if (clearance == null || string.IsNullOrWhiteSpace(clearance.UserAgent))
        {
            return;
        }

        AppHost.Current.Preferences.Set(UserAgentKey, clearance.UserAgent);
        if (!string.IsNullOrWhiteSpace(clearance.Cookies))
        {
            AppHost.Current.Preferences.Set(CookiesKey, clearance.Cookies);
        }
    }

    public async Task<CloudflareClearance?> SolveAsync(Uri url)
    {
        await _solveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CloudflareClearance? clearance;
            if (OperatingSystem.IsWindows())
            {
                var (handled, result) = await SolveOnUiThreadAsync(owner => TrySolveWithWindowsWebViewAsync(owner, url)).ConfigureAwait(false);
                clearance = handled ? result : await SolveOnUiThreadAsync(owner => CloudflarePromptOverlay.ShowAsync(owner, url)).ConfigureAwait(false);
            }
            else if (OperatingSystem.IsLinux())
            {
                var (handled, result) = await SolveOnUiThreadAsync(owner => LinuxWebKitCloudflareOverlay.TrySolveAsync(owner, url)).ConfigureAwait(false);
                clearance = handled ? result : await SolveOnUiThreadAsync(owner => CloudflarePromptOverlay.ShowAsync(owner, url)).ConfigureAwait(false);
            }
            else
            {
                clearance = await SolveOnUiThreadAsync(owner => CloudflarePromptOverlay.ShowAsync(owner, url)).ConfigureAwait(false);
            }

            SaveClearance(clearance);
            return clearance;
        }
        finally
        {
            _solveLock.Release();
        }
    }

    private Task<TResult> SolveOnUiThreadAsync<TResult>(Func<MainWindow, Task<TResult>> action)
    {
        var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var owner = getMainWindow();
                if (owner == null)
                {
                    tcs.TrySetResult(default!);
                    return;
                }
                tcs.TrySetResult(await action(owner));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private static Task<(bool Handled, CloudflareClearance? Clearance)> TrySolveWithWindowsWebViewAsync(MainWindow owner, Uri url)
    {
#if WT_WEBVIEW2
        return WindowsWebView2CloudflareOverlay.TrySolveAsync(owner, url);
#else
        return Task.FromResult<(bool, CloudflareClearance?)>((false, null));
#endif
    }
}
