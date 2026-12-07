using System.Globalization;
using System.Windows;
using WpfApplication = System.Windows.Application;

namespace RiftSwitch.Localization;

/// <summary>
/// Manages dynamic EN/FR localization by swapping the active ResourceDictionary.
/// </summary>
public sealed class LocalizationService
{
    private ResourceDictionary? _activeDictionary;

    public string CurrentLanguageCode { get; private set; } = "en";

    public event EventHandler? LanguageChanged;

    public void ApplyLanguage(string? settingValue)
    {
        var resolved = ResolveLanguageCode(settingValue);
        CurrentLanguageCode = resolved;

        var app = WpfApplication.Current;
        if (app is null)
        {
            return;
        }

        var uri = new Uri($"pack://application:,,,/RiftSwitch;component/Localization/Strings.{resolved}.xaml", UriKind.Absolute);
        var dict = new ResourceDictionary { Source = uri };

        if (_activeDictionary is not null)
        {
            app.Resources.MergedDictionaries.Remove(_activeDictionary);
        }

        app.Resources.MergedDictionaries.Add(dict);
        _activeDictionary = dict;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public static string ResolveLanguageCode(string? settingValue)
    {
        if (string.Equals(settingValue, "fr", StringComparison.OrdinalIgnoreCase))
        {
            return "fr";
        }

        if (string.Equals(settingValue, "en", StringComparison.OrdinalIgnoreCase))
        {
            return "en";
        }

        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("fr", StringComparison.OrdinalIgnoreCase)
            ? "fr"
            : "en";
    }

    public string GetString(string key, params object[] args)
    {
        var raw = WpfApplication.Current?.TryFindResource(key) as string
            ?? _activeDictionary?[key] as string
            ?? key;

        return args.Length > 0 ? string.Format(CultureInfo.CurrentCulture, raw, args) : raw;
    }
}
