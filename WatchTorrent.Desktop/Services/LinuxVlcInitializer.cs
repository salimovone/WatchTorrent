using System.Reflection;
using System.Runtime.InteropServices;
using L = WatchTorrent.Core.Localization.AppText;

namespace WatchTorrent.Desktop.Services;

internal static class LinuxVlcInitializer
{
    private static bool _initialized;
    private static bool _resolverRegistered;

    private static readonly string[] LinuxSearchDirs =
    [
        AppContext.BaseDirectory,
        Path.Combine(AppContext.BaseDirectory, "vlc"),
        "/usr/lib/x86_64-linux-gnu",
        "/usr/lib/aarch64-linux-gnu",
        "/usr/lib64",
        "/usr/lib"
    ];

    public static void EnsureInitialized()
    {
        if (_initialized) return;

        if (!OperatingSystem.IsLinux())
        {
            LibVLCSharp.Shared.Core.Initialize();
            _initialized = true;
            return;
        }

        RegisterLinuxResolver();

        var bundledVlc = Path.Combine(AppContext.BaseDirectory, "vlc");
        var bundledPlugins = Path.Combine(bundledVlc, "plugins");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_PLUGIN_PATH"))
            && Directory.Exists(bundledPlugins))
        {
            Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", bundledPlugins);
        }

        try
        {
            // LibVLCSharp rejects a non-null directory path on Linux; load via dlopen / DllImportResolver.
            LibVLCSharp.Shared.Core.Initialize();
            _initialized = true;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                L.Get("LibVLC topilmadi. Linuxda VLC kutubxonasini o'rnating (masalan: sudo apt install vlc libvlc-dev yoki sudo pacman -S vlc).") + " " + ex.Message,
                ex);
        }
    }

    private static void RegisterLinuxResolver()
    {
        if (_resolverRegistered) return;
        _resolverRegistered = true;

        NativeLibrary.SetDllImportResolver(typeof(LibVLCSharp.Shared.LibVLC).Assembly, ResolveLinuxVlcLibrary);
    }

    private static IntPtr ResolveLinuxVlcLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, "libvlc", StringComparison.Ordinal)
            && !libraryName.StartsWith("libvlc.", StringComparison.Ordinal))
        {
            return IntPtr.Zero;
        }

        if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out var direct))
        {
            return direct;
        }

        string[] fileNames = ["libvlc.so.5", "libvlc.so"];
        foreach (var name in fileNames)
        {
            if (NativeLibrary.TryLoad(name, assembly, searchPath, out var bySoname))
            {
                return bySoname;
            }
        }

        foreach (var dir in LinuxSearchDirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var name in fileNames)
            {
                var fullPath = Path.Combine(dir, name);
                if (File.Exists(fullPath) && NativeLibrary.TryLoad(fullPath, out var handle))
                {
                    return handle;
                }
            }
        }

        return IntPtr.Zero;
    }
}
