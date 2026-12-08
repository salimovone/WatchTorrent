using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WatchTorrent.Desktop.Services;

internal static class DesktopSleepInhibitor
{
    private static readonly HashSet<string> Reasons = new(StringComparer.Ordinal);
    private static readonly object Sync = new();
    private static Process? _linuxInhibitProcess;

    public static void Set(string reason, bool keepAwake)
    {
        lock (Sync)
        {
            bool changed = keepAwake ? Reasons.Add(reason) : Reasons.Remove(reason);
            if (!changed) return;
            bool active = Reasons.Count > 0;

            if (OperatingSystem.IsWindows())
            {
                const uint esContinuous = 0x80000000;
                const uint esSystemRequired = 0x00000001;
                const uint esDisplayRequired = 0x00000002;
                SetThreadExecutionState(active ? esContinuous | esSystemRequired | esDisplayRequired : esContinuous);
            }
            else if (OperatingSystem.IsLinux())
            {
                UpdateLinuxInhibit(active);
            }
        }
    }

    private static void UpdateLinuxInhibit(bool active)
    {
        if (active)
        {
            if (_linuxInhibitProcess is { HasExited: false }) return;
            try
            {
                _linuxInhibitProcess = Process.Start(new ProcessStartInfo("systemd-inhibit")
                {
                    ArgumentList =
                    {
                        "--what=idle",
                        "--who=WatchTorrent",
                        "--why=Active torrent download or video playback",
                        "sleep",
                        "infinity"
                    },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
            }
            catch
            {
                _linuxInhibitProcess = null;
            }
        }
        else if (_linuxInhibitProcess != null)
        {
            try
            {
                if (!_linuxInhibitProcess.HasExited)
                {
                    _linuxInhibitProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
            finally
            {
                _linuxInhibitProcess.Dispose();
                _linuxInhibitProcess = null;
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
