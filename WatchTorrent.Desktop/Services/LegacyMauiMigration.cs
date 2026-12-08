using System.Text.Json;

namespace WatchTorrent.Desktop.Services;

/// <summary>
/// Windows builds up to 1.2.x were MAUI/WinUI apps that kept their state under
/// %LOCALAPPDATA%\&lt;publisher&gt;\com.companyname.watchtorrent\{Data,Settings}.
/// The Avalonia app uses %LOCALAPPDATA%\WatchTorrent, so on the first start after an
/// upgrade the old transfers, page cache and settings are copied over once.
/// </summary>
internal static class LegacyMauiMigration
{
    private const string LegacyAppId = "com.companyname.watchtorrent";
    private const string MarkerName = ".legacy-maui-migrated";
    private static readonly string[] DataFolders = ["libtorrent", "torrent-pages"];

    public static void Run(string appDataDirectory, string configDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var marker = Path.Combine(appDataDirectory, MarkerName);
            if (File.Exists(marker))
            {
                return;
            }

            var legacyRoot = FindLegacyRoot();
            if (legacyRoot is not null)
            {
                foreach (var folder in DataFolders)
                {
                    var source = Path.Combine(legacyRoot, "Data", folder);
                    var target = Path.Combine(appDataDirectory, folder);
                    if (Directory.Exists(source) && !Directory.Exists(target))
                    {
                        CopyDirectory(source, target);
                    }
                }

                var settingsPath = Path.Combine(configDirectory, "settings.json");
                var legacyPreferences = Path.Combine(legacyRoot, "Settings", "preferences.dat");
                if (!File.Exists(settingsPath) && File.Exists(legacyPreferences))
                {
                    ImportPreferences(legacyPreferences, settingsPath);
                }
            }

            Directory.CreateDirectory(appDataDirectory);
            File.WriteAllText(marker, legacyRoot ?? string.Empty);
        }
        catch
        {
            // A failed import must never stop the app from starting; it is retried next launch.
        }
    }

    private static string? FindLegacyRoot()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Directory.Exists(localAppData))
        {
            return null;
        }

        // The MAUI publisher folder was "User Name" in released builds; search instead of hard-coding it.
        return Directory.EnumerateDirectories(localAppData)
            .Select(publisher => Path.Combine(publisher, LegacyAppId))
            .Where(Directory.Exists)
            .OrderByDescending(path => Directory.GetLastWriteTimeUtc(path))
            .FirstOrDefault();
    }

    private static void ImportPreferences(string legacyPath, string settingsPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(legacyPath));
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        // MAUI stores { "<sharedName>": { "key": "invariant string" } }; the default container is "".
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var container in document.RootElement.EnumerateObject().OrderBy(c => c.Name.Length == 0 ? 1 : 0))
        {
            if (container.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in container.Value.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.String)
                    {
                        values[entry.Name] = entry.Value.GetString()!;
                    }
                }
            }
            else if (container.Value.ValueKind == JsonValueKind.String)
            {
                values[container.Name] = container.Value.GetString()!;
            }
        }

        if (values.Count == 0)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(values, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void CopyDirectory(string source, string target)
    {
        var staging = target + ".migrating";
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(staging, Path.GetRelativePath(source, directory)));
        }
        Directory.CreateDirectory(staging);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(staging, Path.GetRelativePath(source, file)), overwrite: true);
        }
        Directory.Move(staging, target);
    }
}
