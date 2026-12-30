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
    private readonly Func<bool>? _isStreamerModeEnabled;
    private readonly ISecretProtector _protector;
    private readonly IconCacheService _iconCache;
    private readonly AppUpdateService? _updateService;
    private readonly LeagueSettingsSyncService? _leagueSettingsSync;
    private readonly GlobalHotkeyService? _hotkeyService;
    private readonly AppPaths? _paths;
    private IReadOnlyList<AccountRecord> _accounts;
    private readonly RiotClientAutomationService? _automation;
    private readonly LcuClientService? _lcuClient;
    private readonly AppSettings _original;
    private readonly bool _savedApiKeyUnreadable;
    private bool _riotApiKeyEdited;

    [ObservableProperty]
    private LanguageOption _selectedLanguage;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _autoUpdateEnabled;

    [ObservableProperty]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    private string _riotClientPath = string.Empty;

    [ObservableProperty]
    private string _leagueInstallPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadableRiotApiKey))]
    private string _riotApiKey = string.Empty;

    [ObservableProperty]
    private bool _removeUnreadableRiotApiKey;

    [ObservableProperty]
    private string _quickSwitchHotkey = "Ctrl+Alt+R";

    [ObservableProperty]
    private string _hotkeyStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _isHotkeyError;

    [ObservableProperty]
    private bool _syncLeagueMainSettings;

    [ObservableProperty]
    private bool _hasCapturedMainProfile;

    [ObservableProperty]
    private string _diagnosticSummaryText = string.Empty;

    [ObservableProperty]
    private bool _isCollectingDiagnostics;

    [ObservableProperty]
    private string _latestDiagnosticReport = string.Empty;

    [ObservableProperty]
    private string _feedbackMessage = string.Empty;

    public SettingsViewModel(
        AppSettings currentSettings,
        LocalizationService localization,
        ISecretProtector protector,
        IconCacheService iconCache,
        AppUpdateService? updateService = null,
        LeagueSettingsSyncService? leagueSettingsSync = null,
        GlobalHotkeyService? hotkeyService = null,
        AppPaths? paths = null,
        IReadOnlyList<AccountRecord>? accounts = null,
        RiotClientAutomationService? automation = null,
        LcuClientService? lcuClient = null,
        Func<bool>? isStreamerModeEnabled = null)
    {
        _original = currentSettings.Clone();
        _isStreamerModeEnabled = isStreamerModeEnabled;
        _localization = localization;
        _protector = protector;
        _iconCache = iconCache;
        _updateService = updateService;
        _leagueSettingsSync = leagueSettingsSync;
        _hotkeyService = hotkeyService;
        _paths = paths;
        _accounts = accounts ?? [];
        _automation = automation;
        _lcuClient = lcuClient;

        LanguageOptions =
        [
            new LanguageOption("auto", localization.GetString("LangAuto")),
            new LanguageOption("fr", localization.GetString("LangFr")),
            new LanguageOption("en", localization.GetString("LangEn"))
        ];

        _selectedLanguage = LanguageOptions.FirstOrDefault(
            l => string.Equals(l.Code, currentSettings.Language, StringComparison.OrdinalIgnoreCase))
            ?? LanguageOptions[0];

        _startWithWindows = currentSettings.StartWithWindows || SettingsStore.IsStartWithWindowsEnabled(Environment.ProcessPath);
        _autoUpdateEnabled = currentSettings.AutoUpdateEnabled;
        _riotClientPath = currentSettings.RiotClientPath;
        _leagueInstallPath = currentSettings.LeagueInstallPath;
        _quickSwitchHotkey = currentSettings.QuickSwitchHotkey;
        _syncLeagueMainSettings = currentSettings.SyncLeagueMainSettings;
        _hasCapturedMainProfile = _leagueSettingsSync?.HasCapturedMainProfile(MainLeagueAccount?.Id) ?? false;

        if (!string.IsNullOrWhiteSpace(currentSettings.ProtectedRiotApiKeyBase64) &&
            protector.TryUnprotect(currentSettings.ProtectedRiotApiKeyBase64, out var apiKey, out _))
        {
            _riotApiKey = apiKey;
        }
        _savedApiKeyUnreadable = !string.IsNullOrEmpty(currentSettings.ProtectedRiotApiKeyBase64)
            && string.IsNullOrEmpty(_riotApiKey);

        RefreshHotkeyStatus();
    }

    public IReadOnlyList<LanguageOption> LanguageOptions { get; }
    public UpdateCheckResult? LastUpdateCheckResult { get; private set; }

    public event EventHandler? CacheCleared;
    public event EventHandler? BulkImportRequested;
    public event EventHandler? ExportBackupRequested;
    public event EventHandler? ImportBackupRequested;
    public event EventHandler<string>? ExportDiagnosticsRequested;

    public string AppVersion =>
        $"{_localization.GetString("SettingsVersionPrefix")} {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.5.0"}";

    public bool HasHotkeyStatus => !string.IsNullOrWhiteSpace(HotkeyStatusMessage);
    public bool HasUnreadableRiotApiKey => _savedApiKeyUnreadable && string.IsNullOrWhiteSpace(RiotApiKey);
    public AccountRecord? MainLeagueAccount => _accounts.FirstOrDefault(a => a.HasGame(RiotGame.LeagueOfLegends) && a.IsLeagueMain);
    public bool HasMainLeagueAccount => MainLeagueAccount is not null;

    internal void UpdateAccounts(IReadOnlyList<AccountRecord> accounts)
    {
        _accounts = accounts;
        HasCapturedMainProfile = _leagueSettingsSync?.HasCapturedMainProfile(MainLeagueAccount?.Id) ?? false;
        OnPropertyChanged(nameof(MainLeagueAccount));
        OnPropertyChanged(nameof(HasMainLeagueAccount));
        OnPropertyChanged(nameof(MainLeagueAccountStatusText));
    }

    public string MainLeagueAccountStatusText
    {
        get
        {
            if (MainLeagueAccount is not { } main)
            {
                return _localization.GetString("SettingsSyncLeagueMainNone");
            }

            var profileState = HasCapturedMainProfile
                ? _localization.GetString("SettingsSyncLeagueMainCaptured")
                : _localization.GetString("SettingsSyncLeagueMainPending");
            // A restore can publish new accounts while this dialog still holds the old settings.
            var mask = _original.StreamerModeEnabled || _isStreamerModeEnabled?.Invoke() == true;
            var alias = StreamerMode.GetAliasDisplay(main, mask, _localization);
            return _localization.GetString("SettingsSyncLeagueMainActive", alias, profileState);
        }
    }

    partial void OnRiotApiKeyChanged(string value) => _riotApiKeyEdited = true;
    partial void OnQuickSwitchHotkeyChanged(string value) => RefreshHotkeyStatus();
    partial void OnHotkeyStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasHotkeyStatus));
    partial void OnHasCapturedMainProfileChanged(bool value) => OnPropertyChanged(nameof(MainLeagueAccountStatusText));

    private void RefreshHotkeyStatus()
    {
        if (string.IsNullOrWhiteSpace(QuickSwitchHotkey))
        {
            IsHotkeyError = false;
            HotkeyStatusMessage = _localization.GetString("SettingsHotkeyDisabled");
            return;
        }

        if (!GlobalHotkeyService.TryParseHotkey(QuickSwitchHotkey, out _, out _, out _))
        {
            IsHotkeyError = true;
            HotkeyStatusMessage = _localization.GetString("SettingsHotkeyInvalid");
            return;
        }

        if (_hotkeyService is not null &&
            string.Equals(_hotkeyService.CurrentHotkey, QuickSwitchHotkey, StringComparison.OrdinalIgnoreCase) &&
            !_hotkeyService.IsRegistered)
        {
            IsHotkeyError = true;
            HotkeyStatusMessage = _localization.GetString("SettingsHotkeyConflict", QuickSwitchHotkey);
            return;
        }

        IsHotkeyError = false;
        HotkeyStatusMessage = string.Empty;
    }

    [RelayCommand]
    private void ClearHotkey()
    {
        QuickSwitchHotkey = string.Empty;
    }

    [RelayCommand]
    private void ResetHotkey()
    {
        QuickSwitchHotkey = "Ctrl+Alt+R";
    }

    [RelayCommand]
    private void CaptureMainSettingsNow()
    {
        if (_leagueSettingsSync is null)
        {
            return;
        }

        if (MainLeagueAccount is { } main && _leagueSettingsSync.CaptureFromLeague(LeagueInstallPath, main.Id))
        {
            HasCapturedMainProfile = true;
            FeedbackMessage = _localization.GetString("StatusMainProfileCaptured");
        }
        else
        {
            FeedbackMessage = _localization.GetString("StatusMainProfileCaptureFailed");
        }
    }

    [RelayCommand]
    private void RequestBulkImport() => BulkImportRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestExportBackup() => ExportBackupRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestImportBackup() => ImportBackupRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task RefreshDiagnosticsAsync()
    {
        if (IsCollectingDiagnostics || _paths is null || _automation is null || _lcuClient is null || _leagueSettingsSync is null)
        {
            return;
        }

        IsCollectingDiagnostics = true;
        try
        {
            // A scan must never read or protect the API key being edited.
            var settingsSnapshot = new AppSettings
            {
                RiotClientPath = RiotClientPath.Trim(),
                LeagueInstallPath = LeagueInstallPath.Trim(),
                QuickSwitchHotkey = QuickSwitchHotkey,
                SyncLeagueMainSettings = SyncLeagueMainSettings
            };
            var (summary, report) = await DiagnosticsService.CollectAsync(
                _paths,
                settingsSnapshot,
                _accounts,
                _automation,
                _lcuClient,
                _leagueSettingsSync,
                _hotkeyService);

            LatestDiagnosticReport = report;
            DiagnosticSummaryText = _localization.GetString(
                "SettingsDiagnosticsSummaryFormat",
                summary.RiotClientFound ? _localization.GetString("BadgePathFound") : _localization.GetString("BadgePathNotFound"),
                summary.LeagueFound ? _localization.GetString("BadgePathFound") : _localization.GetString("BadgePathNotFound"),
                summary.RiotSessionState,
                _hotkeyService?.IsRegistered == true ? _hotkeyService.CurrentHotkey : _localization.GetString("SettingsHotkeyDisabled"));
        }
        finally
        {
            IsCollectingDiagnostics = false;
        }
    }

    [RelayCommand]
    private async Task CopyDiagnosticsAsync()
    {
        if (string.IsNullOrWhiteSpace(LatestDiagnosticReport))
        {
            await RefreshDiagnosticsAsync();
        }

        if (!string.IsNullOrWhiteSpace(LatestDiagnosticReport) &&
            MainViewModel.TrySetClipboardText(LatestDiagnosticReport))
        {
            FeedbackMessage = _localization.GetString("StatusDiagnosticsCopied");
        }
    }

    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        if (string.IsNullOrWhiteSpace(LatestDiagnosticReport))
        {
            await RefreshDiagnosticsAsync();
        }

        if (!string.IsNullOrWhiteSpace(LatestDiagnosticReport))
        {
            ExportDiagnosticsRequested?.Invoke(this, LatestDiagnosticReport);
        }
    }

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

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates || _updateService is null)
        {
            return;
        }

        IsCheckingUpdates = true;
        FeedbackMessage = _localization.GetString("StatusCheckingUpdates");
        try
        {
            var result = await _updateService.CheckAndStageUpdateAsync();
            LastUpdateCheckResult = result;
            FeedbackMessage = result.Status switch
            {
                UpdateStatus.UpToDate => _localization.GetString("StatusUpdateUpToDate", result.VersionText),
                UpdateStatus.StagedAndReady => _localization.GetString("StatusUpdateReadyBanner", result.VersionText),
                UpdateStatus.DownloadAvailableReadOnly => _localization.GetString("StatusUpdateAvailableManual", result.VersionText),
                _ => _localization.GetString("StatusUpdateCheckFailed", result.ErrorMessage ?? "Unknown error")
            };
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    public AppSettings BuildUpdatedSettings()
    {
        var updated = _original.Clone();
        updated.Language = SelectedLanguage.Code;
        updated.StartWithWindows = StartWithWindows;
        updated.AutoUpdateEnabled = AutoUpdateEnabled;
        updated.RiotClientPath = RiotClientPath.Trim();
        updated.LeagueInstallPath = LeagueInstallPath.Trim();
        updated.QuickSwitchHotkey = QuickSwitchHotkey.Trim();
        updated.SyncLeagueMainSettings = SyncLeagueMainSettings;
        var updateKey = HasUnreadableRiotApiKey ? RemoveUnreadableRiotApiKey : _riotApiKeyEdited;
        if (updateKey)
        {
            updated.ProtectedRiotApiKeyBase64 = string.IsNullOrWhiteSpace(RiotApiKey)
                ? string.Empty
                : _protector.Protect(RiotApiKey.Trim());
        }
        return updated;
    }
}
