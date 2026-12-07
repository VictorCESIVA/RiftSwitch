using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;

namespace RiftSwitch.ViewModels;

public sealed record LanguageOption(string Code, string DisplayName);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly ISecretProtector _protector;
    private readonly IconCacheService _iconCache;
    private readonly AppSettings _original;

    [ObservableProperty]
    private LanguageOption _selectedLanguage;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private string _riotClientPath = string.Empty;

    [ObservableProperty]
    private string _leagueInstallPath = string.Empty;

    [ObservableProperty]
    private string _riotApiKey = string.Empty;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    public SettingsViewModel(
        AppSettings currentSettings,
        LocalizationService localization,
        ISecretProtector protector,
        IconCacheService iconCache)
    {
        _original = currentSettings.Clone();
        _localization = localization;
        _protector = protector;
        _iconCache = iconCache;

        LanguageOptions =
        [
            new LanguageOption("auto", localization.GetString("LangAuto")),
            new LanguageOption("fr", localization.GetString("LangFr")),
            new LanguageOption("en", localization.GetString("LangEn"))
        ];

        _selectedLanguage = LanguageOptions.FirstOrDefault(
            l => string.Equals(l.Code, currentSettings.Language, StringComparison.OrdinalIgnoreCase))
            ?? LanguageOptions[0];

        _startWithWindows = currentSettings.StartWithWindows || SettingsStore.IsStartWithWindowsEnabled();
        _riotClientPath = currentSettings.RiotClientPath;
        _leagueInstallPath = currentSettings.LeagueInstallPath;

        if (!string.IsNullOrWhiteSpace(currentSettings.ProtectedRiotApiKeyBase64) &&
            protector.TryUnprotect(currentSettings.ProtectedRiotApiKeyBase64, out var apiKey, out _))
        {
            _riotApiKey = apiKey;
        }
    }

    public IReadOnlyList<LanguageOption> LanguageOptions { get; }

    public event EventHandler? CacheCleared;

    public string AppVersion =>
        $"{_localization.GetString("SettingsVersionPrefix")} {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"}";

    [RelayCommand]
    private void AutoDetectPaths()
    {
        var detected = RiotInstallLocator.Detect();
        if (!string.IsNullOrWhiteSpace(detected.RiotClientServicesPath))
        {
            RiotClientPath = detected.RiotClientServicesPath;
        }

        if (!string.IsNullOrWhiteSpace(detected.LeagueInstallDirectory))
        {
            LeagueInstallPath = detected.LeagueInstallDirectory;
        }

        FeedbackMessage = !string.IsNullOrWhiteSpace(RiotClientPath)
            ? _localization.GetString("SettingsDetected")
            : _localization.GetString("SettingsNotDetected");
    }

    [RelayCommand]
    private void ClearCache()
    {
        _iconCache.ClearCache();
        CacheCleared?.Invoke(this, EventArgs.Empty);
        FeedbackMessage = _localization.GetString("SettingsCacheCleared");
    }

    public AppSettings BuildUpdatedSettings()
    {
        var updated = _original.Clone();
        updated.Language = SelectedLanguage.Code;
        updated.StartWithWindows = StartWithWindows;
        updated.RiotClientPath = RiotClientPath.Trim();
        updated.LeagueInstallPath = LeagueInstallPath.Trim();
        updated.ProtectedRiotApiKeyBase64 = string.IsNullOrWhiteSpace(RiotApiKey)
            ? string.Empty
            : _protector.Protect(RiotApiKey.Trim());
        return updated;
    }
}
