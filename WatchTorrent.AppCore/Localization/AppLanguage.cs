using System.Globalization;
using WatchTorrent.Core.Localization;
using WatchTorrent.Platform;

namespace WatchTorrent.Localization;

public static class AppLanguage
{
    private const string PreferenceKey = "settings.language";
    private static readonly string originalDeviceLanguage = CultureInfo.CurrentUICulture.Name;
    public static string Preference
    {
        get
        {
            var selected = AppHost.Current.Preferences.Get(PreferenceKey, "system");
            return selected is "uz" or "en" ? selected : "system";
        }
    }

    public static void Initialize() => RefreshSystemLanguage();

    public static void Select(string preference)
    {
        if (preference is not ("system" or "uz" or "en")) throw new ArgumentException("Unsupported language preference.", nameof(preference));
        if (preference == "system") AppHost.Current.Preferences.Remove(PreferenceKey);
        else AppHost.Current.Preferences.Set(PreferenceKey, preference);
        RefreshSystemLanguage();
    }

    public static void RefreshSystemLanguage()
    {
        string deviceLanguage = AppHost.Current.SystemLanguageTag;
        if (string.IsNullOrWhiteSpace(deviceLanguage)) deviceLanguage = originalDeviceLanguage;
        AppText.SetLanguage(AppText.ResolveLanguage(Preference, deviceLanguage));
    }
}
