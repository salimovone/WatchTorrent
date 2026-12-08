using System.Collections.Concurrent;

// A serial UI dispatcher for the console host. The linked app files are the real production peer/audio code.
// Like Avalonia's and WinUI's UI threads, it is a COM single-threaded apartment on Windows, so the probe
// catches native audio code that must not run on an STA thread.
internal static class MainThread
{
    private static readonly BlockingCollection<Action> queue = new();
    static MainThread()
    {
        var thread = new Thread(() => { foreach (var action in queue.GetConsumingEnumerable()) action(); })
        { IsBackground = true, Name = "Probe UI" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
    public static void BeginInvokeOnMainThread(Action action) => queue.Add(action);
}

namespace WatchTorrent.Platform
{
    public static class AppHost
    {
        public static SerialHost Current { get; } = new();
    }

    public sealed class SerialHost
    {
        public void BeginInvokeOnMainThread(Action action) => MainThread.BeginInvokeOnMainThread(action);
    }
}

namespace WatchTorrent.Services
{
    // Movie playback is outside this voice probe; these DTOs only satisfy linked peer signatures.
    internal sealed record MovieInvite(string Magnet, string Title, int FileIndex, Guid Session, string? Details = null)
    {
        public const int MaxBytes = 65536;
        public bool Valid => false;
    }
    internal sealed record WatchMessage(string Type, Guid Session);
}
