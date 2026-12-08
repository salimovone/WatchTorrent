using System.Diagnostics;
using System.Text.Json;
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
    private DateTime _lastSolvedAt = DateTime.MinValue;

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

    public async Task<CloudflareClearance?> SolveAsync(Uri url)
    {
        await _solveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (DateTime.UtcNow - _lastSolvedAt < TimeSpan.FromSeconds(15) && LoadSaved() is { } recent)
            {
                return recent;
            }

            CloudflareClearance? clearance;
            if (OperatingSystem.IsWindows())
            {
                var (handled, result) = await TrySolveWithWindowsWebViewAsync(url).ConfigureAwait(false);
                clearance = handled ? result : await PromptFallbackAsync(url).ConfigureAwait(false);
            }
            else if (OperatingSystem.IsLinux())
            {
                var (handled, result) = await TrySolveWithWebKitAsync(url).ConfigureAwait(false);
                clearance = handled ? result : await PromptFallbackAsync(url).ConfigureAwait(false);
            }
            else
            {
                clearance = await PromptFallbackAsync(url).ConfigureAwait(false);
            }

            if (clearance != null)
            {
                AppHost.Current.Preferences.Set(UserAgentKey, clearance.UserAgent);
                AppHost.Current.Preferences.Set(CookiesKey, clearance.Cookies);
                _lastSolvedAt = DateTime.UtcNow;
            }

            return clearance;
        }
        finally
        {
            _solveLock.Release();
        }
    }

    private static async Task<(bool Handled, CloudflareClearance? Clearance)> TrySolveWithWebKitAsync(Uri url)
    {
        try
        {
            var processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath)) return (false, null);

            var psi = new ProcessStartInfo(processPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = false
            };

            if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var entryLocation = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrWhiteSpace(entryLocation)) return (false, null);
                psi.ArgumentList.Add(entryLocation);
            }

            psi.ArgumentList.Add("--cloudflare-webview");
            psi.ArgumentList.Add(url.ToString());

            using var process = Process.Start(psi);
            if (process == null) return (false, null);

            var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);

            if (process.ExitCode == 2)
            {
                // WebKitGTK is not available on this machine; fall back to manual prompt.
                return (false, null);
            }

            if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
            {
                var parsed = JsonSerializer.Deserialize<WebKitClearanceResult>(output.Trim());
                if (parsed != null && !string.IsNullOrWhiteSpace(parsed.UserAgent))
                {
                    return (true, new CloudflareClearance(parsed.UserAgent, parsed.Cookies ?? string.Empty));
                }
            }

            // User closed the WebView window without completing verification.
            return (true, null);
        }
        catch
        {
            return (false, null);
        }
    }

    private Task<(bool Handled, CloudflareClearance? Clearance)> TrySolveWithWindowsWebViewAsync(Uri url)
    {
#if WT_WEBVIEW2
        var tcs = new TaskCompletionSource<(bool, CloudflareClearance?)>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var owner = getMainWindow();
                if (owner == null) { tcs.TrySetResult((false, null)); return; }
                tcs.TrySetResult(await WindowsWebView2CloudflareWindow.TrySolveAsync(owner, url));
            }
            catch
            {
                tcs.TrySetResult((false, null));
            }
        });
        return tcs.Task;
#else
        return Task.FromResult<(bool, CloudflareClearance?)>((false, null));
#endif
    }

    private Task<CloudflareClearance?> PromptFallbackAsync(Uri url)
    {
        var tcs = new TaskCompletionSource<CloudflareClearance?>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var owner = getMainWindow();
                if (owner == null) { tcs.TrySetResult(null); return; }
                tcs.TrySetResult(await CloudflarePromptWindow.ShowAsync(owner, url));
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }
}
