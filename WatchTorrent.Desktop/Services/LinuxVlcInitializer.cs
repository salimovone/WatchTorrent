using System.Runtime.InteropServices;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Services;

internal static class LinuxVlcInitializer
{
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        if (_initialized) return;

        if (!OperatingSystem.IsLinux())
        {
            LibVLCSharp.Shared.Core.Initialize();
            _initialized = true;
            return;
        }

        string[] candidates =
        [
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, "vlc"),
            "/usr/lib/x86_64-linux-gnu",
            "/usr/lib/aarch64-linux-gnu",
            "/usr/lib64",
            "/usr/lib"
        ];

        string? found = null;
        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "libvlc.so.5")) || File.Exists(Path.Combine(dir, "libvlc.so")))
            {
                found = dir;
                break;
            }
        }

        try
        {
            if (found != null && found != AppContext.BaseDirectory)
            {
                LibVLCSharp.Shared.Core.Initialize(found);
            }
            else
            {
                LibVLCSharp.Shared.Core.Initialize();
            }

            _initialized = true;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                L.Get("LibVLC topilmadi. Linuxda VLC kutubxonasini o'rnating (masalan: sudo apt install vlc libvlc-dev yoki sudo pacman -S vlc).") + " " + ex.Message,
                ex);
        }
    }
}
