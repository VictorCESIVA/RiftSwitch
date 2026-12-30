using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RiftSwitch.Converters;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;

namespace RiftSwitch.ViewModels;

public sealed record SortOption(string Key, string DisplayName);

public sealed record DuplicateAccountCheck(
    IReadOnlyList<AccountItemViewModel> UsernameMatches,
    IReadOnlyList<AccountItemViewModel> RiotIdMatches)
{
    public bool HasDuplicates => UsernameMatches.Count > 0 || RiotIdMatches.Count > 0;
}

public enum StatusBannerKind
{
    None,
    Info,
    Success,
    Warning,
    Error
}

public sealed partial class MainViewModel : ObservableObject
{
    public const string SortModeCustom = "custom";
    public const string SortModeRank = "rank";
    public const string SortModeRecent = "recent";
    public const string SortModeAlias = "alias";

    public const string GameFilterAll = "all";
    public const string GameFilterLeague = "lol";
    public const string GameFilterValorant = "valorant";

    private readonly AccountStore _accountStore;
    private readonly SettingsStore _settingsStore;
    private readonly ISecretProtector _protector;
    private readonly RiotClientAutomationService _automation;
    private readonly RankSyncService _rankSync;
    private readonly LcuClientService _lcuClient;
    private readonly LocalizationService _localization;
    private readonly ITrayIconService _tray;
    private readonly AppUpdateService? _updateService;
    private readonly bool _manageWindowsStartupRegistry;
    private readonly LeagueSettingsSyncService? _leagueSettingsSync;
    private readonly GlobalHotkeyService? _hotkeyService;
    private readonly AppPaths? _paths;

    private readonly List<AccountItemViewModel> _allAccounts = [];
    private CancellationTokenSource? _switchCts;
    private CancellationTokenSource? _statusAutoClearCts;
    private bool _suppressSortPersistence;
    private UpdateCheckResult? _lastActionableUpdate;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll), nameof(IsFilterLeague), nameof(IsFilterValorant))]
    private string _gameFilter = GameFilterAll;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveTagFilter))]
    private string _activeTagFilter = string.Empty;

    [ObservableProperty]
    private bool _isStreamerModeEnabled;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private StatusBannerKind _statusKind = StatusBannerKind.None;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateNowCommand))]
    private bool _isSwitching;

    [ObservableProperty]
    private bool _isRefreshingAll;

    [ObservableProperty]
    private bool _isLeagueClientLive;

    [ObservableProperty]
    private AppSettings _settings = new();

    [ObservableProperty]
    private IReadOnlyList<SortOption> _sortOptions = [];

    [ObservableProperty]
    private SortOption? _selectedSortOption;

    [ObservableProperty]
    private string _updateBannerMessage = string.Empty;

    [ObservableProperty]
    private bool _isUpdateStagedReady;

    [ObservableProperty]
    private string _pendingUpdateReleaseUrl = string.Empty;

    [ObservableProperty]
    private StagedUpdateMetadata? _stagedUpdate;

    public ObservableCollection<AccountItemViewModel> FilteredAccounts { get; } = [];
    public IReadOnlyList<AccountItemViewModel> AllAccounts => _allAccounts;

    public event EventHandler? AccountsChanged;
    public event EventHandler<StagedUpdateMetadata>? RestartForUpdateRequested;

    public Func<string, string, bool>? ConfirmDialogAsync { get; set; }

    public bool HasStatusBanner => StatusKind != StatusBannerKind.None && !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasUpdateBanner => !string.IsNullOrWhiteSpace(UpdateBannerMessage);
    public bool HasAnyAccounts => _allAccounts.Count > 0;
    public bool HasLeagueAccounts => _allAccounts.Any(a => a.HasLeague);
    public bool HasRankRefreshAccounts => _allAccounts.Any(a => a.CanRefreshRank);
    public bool IsEmptyNoAccounts => !HasAnyAccounts;
    public bool IsEmptyFiltered => HasAnyAccounts && FilteredAccounts.Count == 0;
    public bool HasSearchQuery => !string.IsNullOrEmpty(SearchQuery);
    public bool HasActiveTagFilter => !string.IsNullOrWhiteSpace(ActiveTagFilter);
    public bool IsFilterAll => string.Equals(GameFilter, GameFilterAll, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterLeague => string.Equals(GameFilter, GameFilterLeague, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterValorant => string.Equals(GameFilter, GameFilterValorant, StringComparison.OrdinalIgnoreCase);
    public int TotalAccountCount => _allAccounts.Count;
    public int FilteredAccountCount => FilteredAccounts.Count;
    public bool IsCustomSort => string.Equals(GetActiveSortMode(), SortModeCustom, StringComparison.OrdinalIgnoreCase);

    public string AccountCountText
    {
        get
        {
            if (TotalAccountCount == 0)
            {
                return _localization.GetString("LabelAccountCountZero");
            }

            if (FilteredAccountCount != TotalAccountCount)
            {
                return _localization.GetString("LabelAccountCountFiltered", FilteredAccountCount, TotalAccountCount);
            }

            return TotalAccountCount == 1
                ? _localization.GetString("LabelAccountCountOne")
                : _localization.GetString("LabelAccountCountMany", TotalAccountCount);
        }
    }

    public MainViewModel(
        AccountStore accountStore,
        SettingsStore settingsStore,
        ISecretProtector protector,
        RiotClientAutomationService automation,
        RankSyncService rankSync,
        LcuClientService lcuClient,
        LocalizationService localization,
        ITrayIconService tray,
        AppUpdateService? updateService = null,
        bool manageWindowsStartupRegistry = false,
        LeagueSettingsSyncService? leagueSettingsSync = null,
        GlobalHotkeyService? hotkeyService = null,
        AppPaths? paths = null)
    {
        _accountStore = accountStore;
        _settingsStore = settingsStore;
        _protector = protector;
        _automation = automation;
        _rankSync = rankSync;
        _lcuClient = lcuClient;
        _localization = localization;
        _tray = tray;
        _updateService = updateService;
        _manageWindowsStartupRegistry = manageWindowsStartupRegistry;
        _leagueSettingsSync = leagueSettingsSync;
        _hotkeyService = hotkeyService;
        _paths = paths;

        RebuildSortOptions(SortModeCustom);

        _localization.LanguageChanged += (_, _) =>
        {
            foreach (var item in _allAccounts)
            {
                item.RefreshBindings();
            }

            RebuildSortOptions();
            OnPropertyChanged(nameof(AccountCountText));
            if (_lastActionableUpdate is not null && HasUpdateBanner)
            {
                ApplyUpdateResult(_lastActionableUpdate);
            }
        };
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchQuery));
        ApplyFilter();
    }

    partial void OnGameFilterChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnActiveTagFilterChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnSettingsChanged(AppSettings value)
    {
        IsStreamerModeEnabled = value.StreamerModeEnabled;
    }

    partial void OnIsStreamerModeEnabledChanged(bool value)
    {
        foreach (var item in _allAccounts)
        {
            item.IsStreamerMode = value;
        }
    }

    partial void OnSelectedSortOptionChanged(SortOption? value)
    {
        if (value is null)
        {
            return;
        }

        OnPropertyChanged(nameof(IsCustomSort));
        ApplyFilter();

        if (!_suppressSortPersistence)
        {
            var normalized = NormalizeSortMode(value.Key);
            if (!string.Equals(Settings.SortMode, normalized, StringComparison.OrdinalIgnoreCase))
            {
                Settings.SortMode = normalized;
                _ = PersistSettingsSafeAsync();
            }
        }
    }

    partial void OnStatusKindChanged(StatusBannerKind value) => OnPropertyChanged(nameof(HasStatusBanner));

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatusBanner));

    partial void OnUpdateBannerMessageChanged(string value) => OnPropertyChanged(nameof(HasUpdateBanner));

    public async Task InitializeAsync()
    {
        Settings = await _settingsStore.LoadAsync();
        Settings.SortMode = NormalizeSortMode(Settings.SortMode);
        IsStreamerModeEnabled = Settings.StreamerModeEnabled;

        var detected = RiotInstallLocator.Detect();
        var changed = false;
        if (string.IsNullOrWhiteSpace(Settings.RiotClientPath) && !string.IsNullOrWhiteSpace(detected.RiotClientServicesPath))
        {
            Settings.RiotClientPath = detected.RiotClientServicesPath;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(Settings.LeagueInstallPath) && !string.IsNullOrWhiteSpace(detected.LeagueInstallDirectory))
        {
            Settings.LeagueInstallPath = detected.LeagueInstallDirectory;
            changed = true;
        }
        if (changed)
        {
            await _settingsStore.SaveAsync(Settings);
        }

        if (_manageWindowsStartupRegistry)
        {
            SettingsStore.SelfHealStartWithWindowsIfEnabled(Settings.StartWithWindows);
        }

        _localization.ApplyLanguage(Settings.Language);
        RebuildSortOptions(Settings.SortMode);
        await ReloadAccountsAsync();

        if (_accountStore.LastLoadStatus == AccountLoadStatus.RecoveredFromBackup)
        {
            SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusAccountsRecoveredBackup"));
        }
        else if (_accountStore.LastLoadStatus == AccountLoadStatus.ResetCorruptFile)
        {
            SetStatus(StatusBannerKind.Error, _localization.GetString("StatusAccountsResetCorrupt"));
        }

        await SyncFromLcuSilentAsync();
    }

    public async Task ReloadAccountsAsync()
    {
        var records = await _accountStore.LoadAsync();
        var liveAccountId = _allAccounts.FirstOrDefault(a => a.IsLiveConnected)?.Id;
        var liveRiotId = _allAccounts.FirstOrDefault(a => a.IsLiveConnected)?.RiotId;

        _allAccounts.Clear();
        foreach (var record in records)
        {
            _allAccounts.Add(new AccountItemViewModel(record, _localization)
            {
                IsStreamerMode = IsStreamerModeEnabled
            });
        }

        var liveTarget = (liveAccountId.HasValue ? _allAccounts.FirstOrDefault(a => a.Id == liveAccountId.Value) : null)
            ?? FindLeagueAccount(liveRiotId);
        UpdateAccountStatus(liveTarget);

        ApplyFilter();
        NotifyAccountsUpdated();
        OnPropertyChanged(nameof(HasLeagueAccounts));
        OnPropertyChanged(nameof(HasRankRefreshAccounts));
        RefreshAllCommand.NotifyCanExecuteChanged();
    }

    public DuplicateAccountCheck FindDuplicates(AccountRecord candidate)
    {
        var usernameMatches = new List<AccountItemViewModel>();
        var riotIdMatches = new List<AccountItemViewModel>();

        var user = candidate.Username.Trim();
        var riotId = candidate.RiotId.Trim();

        foreach (var item in _allAccounts)
        {
            if (item.Id == candidate.Id)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(user) &&
                string.Equals(item.Record.Username.Trim(), user, StringComparison.OrdinalIgnoreCase))
            {
                usernameMatches.Add(item);
            }

            if (!string.IsNullOrEmpty(riotId) &&
                string.Equals(item.RiotId.Trim(), riotId, StringComparison.OrdinalIgnoreCase))
            {
                riotIdMatches.Add(item);
            }
        }

        return new DuplicateAccountCheck(usernameMatches, riotIdMatches);
    }

    public async Task SaveAccountAsync(AccountRecord record)
    {
        if (record.IsLeagueMain)
        {
            var currentRecords = (await _accountStore.LoadAsync()).Select(r => r.Clone()).ToList();
            var idx = currentRecords.FindIndex(r => r.Id == record.Id);
            foreach (var r in currentRecords)
            {
                r.IsLeagueMain = false;
            }

            if (idx >= 0)
            {
                currentRecords[idx] = record.Clone();
            }
            else
            {
                var copy = record.Clone();
                copy.SortOrder = currentRecords.Count > 0 ? currentRecords.Max(a => a.SortOrder) + 1 : 0;
                currentRecords.Add(copy);
            }

            await _accountStore.SaveAllAsync(currentRecords);
        }
        else
        {
            await _accountStore.UpsertAsync(record);
        }

        await ReloadAccountsAsync();

        var item = _allAccounts.FirstOrDefault(a => a.Id == record.Id);
        if (item is { CanRefreshRank: true })
        {
            _ = RefreshOneAsync(item);
        }
    }

    public async Task ApplySettingsAsync(AppSettings updated)
    {
        var previousSyncMain = Settings.SyncLeagueMainSettings;
        updated.SortMode = NormalizeSortMode(updated.SortMode);
        Settings = updated;
        IsStreamerModeEnabled = updated.StreamerModeEnabled;
        await _settingsStore.SaveAsync(Settings);
        if (_manageWindowsStartupRegistry)
        {
            SettingsStore.SetStartWithWindows(Settings.StartWithWindows);
        }

        if (previousSyncMain && !updated.SyncLeagueMainSettings)
        {
            _leagueSettingsSync?.EnsureWritable(updated.LeagueInstallPath);
        }

        if (_hotkeyService is not null && !_hotkeyService.TryRegister(updated.QuickSwitchHotkey, out _))
        {
            SetStatus(
                StatusBannerKind.Warning,
                _localization.GetString("SettingsHotkeyConflict", updated.QuickSwitchHotkey),
                autoDismissMs: 5000);
        }

        _localization.ApplyLanguage(Settings.Language);
        RebuildSortOptions(Settings.SortMode);
        NotifyAccountsUpdated();
    }

    public void NotifyIconCacheCleared()
    {
        PathToImageSourceConverter.ClearMemoryCache();
        foreach (var item in _allAccounts)
        {
            if (item.Record.RankSnapshot is not null)
            {
                item.Record.RankSnapshot.CachedIconPath = null;
            }
            item.RefreshBindings();
        }

        NotifyAccountsUpdated();
        _ = PersistAccountsSafeAsync();
    }

    public void RefreshRelativeTimestamps()
    {
        foreach (var item in _allAccounts)
        {
            item.NotifyRelativeTimeChanged();
        }
    }

    [RelayCommand]
    private void SetGameFilter(string? filter)
    {
        GameFilter = NormalizeGameFilter(filter);
    }

    [RelayCommand]
    private void FilterByTag(string? tag)
    {
        var trimmed = tag?.Trim() ?? string.Empty;
        ActiveTagFilter = string.Equals(ActiveTagFilter, trimmed, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : trimmed;
    }

    [RelayCommand]
    private void ClearTagFilter()
    {
        ActiveTagFilter = string.Empty;
    }

    [RelayCommand]
    private void ClearAllFilters()
    {
        SearchQuery = string.Empty;
        ActiveTagFilter = string.Empty;
        GameFilter = GameFilterAll;
    }

    [RelayCommand]
    private async Task ToggleStreamerModeAsync()
    {
        var next = !IsStreamerModeEnabled;
        IsStreamerModeEnabled = next;
        Settings.StreamerModeEnabled = next;
        await PersistSettingsSafeAsync();
        NotifyAccountsUpdated();
        SetStatus(
            StatusBannerKind.Info,
            _localization.GetString(next ? "StatusStreamerModeOn" : "StatusStreamerModeOff"),
            autoDismissMs: 2500);
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(AccountItemViewModel? account)
    {
        if (account is null || !_allAccounts.Contains(account))
        {
            return;
        }

        account.Record.IsFavorite = !account.Record.IsFavorite;
        account.RefreshBindings();
        await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
        ApplyFilter();
        NotifyAccountsUpdated();
    }

    [RelayCommand]
    private async Task SetLeagueMainAsync(AccountItemViewModel? account)
    {
        if (account is not { HasLeague: true } || !_allAccounts.Contains(account))
        {
            return;
        }

        var settingAsMain = !account.Record.IsLeagueMain;
        foreach (var item in _allAccounts)
        {
            item.Record.IsLeagueMain = settingAsMain && item == account;
            item.RefreshBindings();
        }

        await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
        if (settingAsMain && Settings.SyncLeagueMainSettings && account.IsLiveConnected)
        {
            _leagueSettingsSync?.EnsureWritable(Settings.LeagueInstallPath);
            _leagueSettingsSync?.CaptureFromLeague(Settings.LeagueInstallPath);
        }

        NotifyAccountsUpdated();
        SetStatus(
            StatusBannerKind.Success,
            _localization.GetString(settingAsMain ? "StatusLeagueMainAssigned" : "StatusLeagueMainCleared", account.Alias),
            autoDismissMs: 3000);
    }

    [RelayCommand]
    private Task ConnectAsync(AccountItemViewModel? account) =>
        account is null ? Task.CompletedTask : ConnectGameAsync(account, account.DefaultGame);

    [RelayCommand]
    private Task ConnectSecondaryAsync(AccountItemViewModel? account) =>
        account?.SecondaryGame is { } secondary
            ? ConnectGameAsync(account, secondary)
            : Task.CompletedTask;

    private async Task ConnectGameAsync(AccountItemViewModel account, RiotGame targetGame)
    {
        if (IsSwitching)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Settings.RiotClientPath))
        {
            var detected = RiotInstallLocator.Detect();
            if (!string.IsNullOrWhiteSpace(detected.RiotClientServicesPath))
            {
                Settings.RiotClientPath = detected.RiotClientServicesPath;
                await _settingsStore.SaveAsync(Settings);
            }
        }

        if (string.IsNullOrWhiteSpace(Settings.RiotClientPath))
        {
            SetStatus(StatusBannerKind.Error, _localization.GetString("StatusRiotPathMissing"));
            return;
        }

        if (_automation.IsGameMatchRunning())
        {
            var proceed = ConfirmDialogAsync?.Invoke(
                _localization.GetString("ConfirmInGameTitle"),
                _localization.GetString("ConfirmInGameMessage")) ?? false;
            if (!proceed)
            {
                return;
            }
        }

        if (!_protector.TryUnprotect(account.Record.ProtectedPasswordBase64, out var password, out var decryptErr))
        {
            SetStatus(StatusBannerKind.Error, decryptErr ?? "Failed to decrypt account credentials.");
            return;
        }

        if (targetGame == RiotGame.LeagueOfLegends)
        {
            _leagueSettingsSync?.PrepareForLeagueLaunch(
                account.Record,
                Settings.SyncLeagueMainSettings,
                Settings.LeagueInstallPath,
                WasPreviousAccountLeagueMain());
        }

        IsSwitching = true;
        _switchCts?.Dispose();
        _switchCts = new CancellationTokenSource();
        if (_allAccounts.Any(a => a.IsLiveConnected && a != account))
        {
            UpdateAccountStatus(null);
            NotifyAccountsUpdated();
        }

        var gameName = GetSingleGameDisplayName(targetGame);
        var progress = new Progress<SwitchStage>(stage =>
        {
            if (!IsSwitching) return;
            var msgKey = stage switch
            {
                SwitchStage.ClosingSession => "StatusClosingRiot",
                SwitchStage.LaunchingRiot => "StatusLaunchingRiot",
                SwitchStage.WaitingForLoginFields => "StatusWaitingLoginFields",
                SwitchStage.TypingCredentials => "StatusTypingCredentials",
                SwitchStage.WaitingForGame => "StatusWaitingGame",
                _ => "StatusLaunchingRiot"
            };
            SetStatus(StatusBannerKind.Info, _localization.GetString(msgKey, gameName));
        });

        try
        {
            var result = await _automation.SwitchAndLaunchGameAsync(
                targetGame,
                Settings.RiotClientPath,
                account.Record.Username,
                password,
                progress,
                _switchCts.Token);

            password = string.Empty;

            await HandleLaunchResultAsync(account, targetGame, result);
        }
        finally
        {
            IsSwitching = false;
        }
    }

    internal Task HandleLaunchResultAsync(AccountItemViewModel account, LoginResult result) =>
        HandleLaunchResultAsync(account, account.DefaultGame, result);

    internal async Task HandleLaunchResultAsync(AccountItemViewModel account, RiotGame launchedGame, LoginResult result)
    {
        if (result.Outcome == LoginOutcome.Success && _allAccounts.Contains(account))
        {
            account.Record.LastUsedUtc = DateTimeOffset.UtcNow;
            UpdateAccountStatus(account.IsLiveConnected ? account : null);
            await PersistUsageAsync(account);
        }

        var (kind, key) = result.Outcome switch
        {
            LoginOutcome.Success => (StatusBannerKind.Success, "StatusSuccess"),
            LoginOutcome.ManualVerificationRequired => (StatusBannerKind.Warning, "StatusManualVerification"),
            LoginOutcome.RiotClientActionRequired => (StatusBannerKind.Info, "StatusRiotClientActionRequired"),
            LoginOutcome.RiotSignOutRequired => (StatusBannerKind.Warning, "StatusRiotSignOutRequired"),
            LoginOutcome.GameStillRunning => (StatusBannerKind.Warning, "StatusGameStillRunning"),
            LoginOutcome.InvalidCredentials => (StatusBannerKind.Error, "StatusInvalidCredentials"),
            LoginOutcome.RiotPathMissing => (StatusBannerKind.Error, "StatusRiotPathMissing"),
            LoginOutcome.ElevatedPermissionError => (StatusBannerKind.Error, "StatusElevatedError"),
            LoginOutcome.FocusLost => (StatusBannerKind.Warning, "StatusFocusLost"),
            LoginOutcome.Timeout => (StatusBannerKind.Error, "StatusGameLaunchTimeout"),
            LoginOutcome.Cancelled => (StatusBannerKind.Warning, "StatusCancelled"),
            LoginOutcome.Error => (StatusBannerKind.Error, "StatusLaunchError"),
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
        SetStatus(kind, _localization.GetString(key, GetSingleGameDisplayName(launchedGame), account.Alias));
    }

    public Task SwitchAccountByIdAsync(Guid accountId, RiotGame? gameOverride = null)
    {
        var item = _allAccounts.FirstOrDefault(a => a.Id == accountId);
        if (item is null || IsSwitching)
        {
            return Task.CompletedTask;
        }

        var targetGame = gameOverride is { } g && item.Record.HasGame(g)
            ? g
            : item.DefaultGame;
        return ConnectGameAsync(item, targetGame);
    }

    public async Task<bool> SwitchAccountByIdentifierAsync(string target, RiotGame? gameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var trimmed = target.Trim();
        AccountItemViewModel? item = null;
        if (Guid.TryParse(trimmed, out var guid))
        {
            item = _allAccounts.FirstOrDefault(a => a.Id == guid);
        }

        item ??= _allAccounts.FirstOrDefault(a => string.Equals(a.Alias, trimmed, StringComparison.OrdinalIgnoreCase))
            ?? _allAccounts.FirstOrDefault(a => string.Equals(a.RiotId, trimmed, StringComparison.OrdinalIgnoreCase))
            ?? _allAccounts.FirstOrDefault(a => string.Equals(a.Record.Username, trimmed, StringComparison.OrdinalIgnoreCase));

        if (item is null)
        {
            SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusCliAccountNotFound", trimmed));
            return false;
        }

        var targetGame = gameOverride is { } g && item.Record.HasGame(g)
            ? g
            : item.DefaultGame;
        await ConnectGameAsync(item, targetGame);
        return true;
    }

    [RelayCommand]
    private void CancelSwitch()
    {
        _switchCts?.Cancel();
    }

    [RelayCommand]
    private Task RefreshOneAsync(AccountItemViewModel? account) =>
        account is { CanRefreshRank: true, IsRefreshing: false } && !IsRefreshingAll
            ? RefreshRanksAsync([account])
            : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasRankRefreshAccounts))]
    private async Task RefreshAllAsync()
    {
        if (IsRefreshingAll) return;
        var targets = _allAccounts.Where(a => a.CanRefreshRank && !a.IsRefreshing).ToList();
        if (targets.Count == 0) return;

        IsRefreshingAll = true;
        try
        {
            await RefreshRanksAsync(targets);
        }
        finally
        {
            IsRefreshingAll = false;
        }
    }

    private async Task RefreshRanksAsync(IReadOnlyList<AccountItemViewModel> targets)
    {
        var session = _switchCts;
        var switchingAtStart = IsSwitching;
        var updated = 0;
        var warnings = new List<string>();
        for (var idx = 0; idx < targets.Count; idx++)
        {
            var item = targets[idx];
            if (!_allAccounts.Contains(item)) continue;
            if (targets.Count > 5 && idx > 0)
            {
                await Task.Delay(350);
                if (!_allAccounts.Contains(item)) continue;
            }

            if (!switchingAtStart && session == _switchCts)
            {
                SetStatus(StatusBannerKind.Info, _localization.GetString("StatusSyncingRanks",
                    updated + warnings.Count + 1, targets.Count));
            }

            item.IsRefreshing = true;
            try
            {
                var result = await _rankSync.SyncOnlineAsync(item.Record, Settings);
                if (!_allAccounts.Contains(item)) continue;

                if (result.Success)
                {
                    item.Record.RankSnapshot = result.Snapshot;
                    item.RefreshBindings();
                    updated++;
                }
                else
                {
                    warnings.Add($"{item.Alias} · {GetRankError(result)}");
                }
            }
            finally
            {
                item.IsRefreshing = false;
            }
        }

        if (updated > 0)
        {
            if (targets.Count == 1) await _accountStore.UpsertAsync(targets[0].Record);
            else await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
            if (!IsCustomSort) ApplyFilter();
            NotifyAccountsUpdated();
        }

        if (switchingAtStart || session != _switchCts) return;
        if (warnings.Count > 0)
        {
            SetStatus(StatusBannerKind.Warning, targets.Count == 1 ? warnings[0]
                : _localization.GetString("StatusRankSyncPartial", warnings.Count, warnings[0]));
        }
        else if (updated > 0)
        {
            SetStatus(StatusBannerKind.Success, _localization.GetString("StatusRanksUpdated", updated, targets.Count), 3000);
        }
        else
        {
            DismissStatus();
        }
    }

    private string GetRankError(RankFetchResult result) => result.ErrorResourceKey is { } key
        ? _localization.GetString(key)
        : result.ErrorMessage ?? _localization.GetString("StatusRankSyncFailed");

    [RelayCommand]
    private Task MoveUpAsync(AccountItemViewModel? account) => MoveAsync(account, -1);

    [RelayCommand]
    private Task MoveDownAsync(AccountItemViewModel? account) => MoveAsync(account, 1);

    private async Task MoveAsync(AccountItemViewModel? account, int direction)
    {
        if (account is null || !IsCustomSort) return;
        var current = FilteredAccounts.IndexOf(account);
        var next = current + direction;
        if (current < 0 || next < 0 || next >= FilteredAccounts.Count) return;

        var neighbor = FilteredAccounts[next];
        if (account.IsFavorite != neighbor.IsFavorite)
        {
            return;
        }

        var i = _allAccounts.IndexOf(account);
        var j = _allAccounts.IndexOf(neighbor);
        (_allAccounts[i], _allAccounts[j]) = (_allAccounts[j], _allAccounts[i]);
        await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
        ApplyFilter();
        NotifyAccountsUpdated();
    }

    public async Task ReorderAccountAsync(AccountItemViewModel? source, AccountItemViewModel? target)
    {
        if (source is null || target is null || ReferenceEquals(source, target) || !IsCustomSort)
        {
            return;
        }

        if (source.IsFavorite != target.IsFavorite)
        {
            return;
        }

        var sourceIndex = _allAccounts.IndexOf(source);
        var targetIndex = _allAccounts.IndexOf(target);
        if (sourceIndex < 0 || targetIndex < 0)
        {
            return;
        }

        _allAccounts.RemoveAt(sourceIndex);
        _allAccounts.Insert(targetIndex, source);
        await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
        ApplyFilter();
        NotifyAccountsUpdated();
    }

    public async Task<(int AddedCount, int UpdatedCount, int SkippedCount)> ApplyBulkImportAsync(
        IReadOnlyList<BulkImportParsedRow> rows,
        bool enableLeague,
        bool enableValorant,
        RiotGame defaultGame,
        LoLRegion region,
        string? batchTag,
        BulkDuplicatePolicy duplicatePolicy,
        string? sourceFilePath = null)
    {
        var existing = (await _accountStore.LoadAsync()).Select(a => a.Clone()).ToList();
        var byUsername = new Dictionary<string, AccountRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var rec in existing)
        {
            if (!string.IsNullOrWhiteSpace(rec.Username) && !byUsername.ContainsKey(rec.Username.Trim()))
            {
                byUsername[rec.Username.Trim()] = rec;
            }
        }

        var normalizedBatchTags = string.IsNullOrWhiteSpace(batchTag)
            ? new List<string>()
            : AccountRecord.NormalizeTags(batchTag.Split(',', StringSplitOptions.RemoveEmptyEntries));

        var added = 0;
        var updated = 0;
        var skipped = 0;

        foreach (var row in rows)
        {
            if (row.Status == BulkImportRowStatus.Invalid)
            {
                skipped++;
                continue;
            }

            if (row.Status == BulkImportRowStatus.DuplicateUsername)
            {
                if (duplicatePolicy == BulkDuplicatePolicy.UpdatePassword &&
                    byUsername.TryGetValue(row.Username, out var existingRec))
                {
                    existingRec.ProtectedPasswordBase64 = _protector.Protect(row.Password);
                    if (!string.IsNullOrWhiteSpace(row.RiotId) && string.IsNullOrWhiteSpace(existingRec.RiotId))
                    {
                        existingRec.RiotId = row.RiotId;
                    }
                    if (normalizedBatchTags.Count > 0)
                    {
                        existingRec.Tags = AccountRecord.NormalizeTags(existingRec.Tags.Concat(normalizedBatchTags));
                    }
                    updated++;
                }
                else
                {
                    skipped++;
                }

                continue;
            }

            var record = new AccountRecord
            {
                Alias = string.IsNullOrWhiteSpace(row.Alias) ? row.Username : row.Alias,
                Username = row.Username,
                ProtectedPasswordBase64 = _protector.Protect(row.Password),
                RiotId = row.RiotId,
                Region = region,
                Tags = [.. normalizedBatchTags],
                SortOrder = existing.Count
            };
            record.SetEnabledGames(enableLeague, enableValorant, defaultGame);

            existing.Add(record);
            byUsername[record.Username] = record;
            added++;
        }

        await _accountStore.SaveAllAsync(existing);
        await ReloadAccountsAsync();

        var totalSaved = added + updated;
        if (totalSaved > 0)
        {
            var statusKey = !string.IsNullOrWhiteSpace(sourceFilePath)
                ? "StatusBulkImportedFileReminder"
                : "StatusBulkImported";
            SetStatus(
                StatusBannerKind.Success,
                _localization.GetString(statusKey, added, updated, skipped),
                autoDismissMs: 7000);
        }

        return (added, updated, skipped);
    }

    public async Task<BackupImportResult> ImportEncryptedBackupAsync(
        DecryptedBackupBundle bundle,
        BackupImportMode mode,
        bool restoreSettings)
    {
        var existing = await _accountStore.LoadAsync();
        var (merged, summary) = EncryptedBackupService.ApplyImport(
            existing,
            bundle.Accounts,
            mode,
            restoreSettings && bundle.Settings is not null);

        await _accountStore.SaveAllAsync(merged);

        if (restoreSettings && bundle.Settings is { } restored)
        {
            var nextSettings = Settings.Clone();
            nextSettings.Language = string.IsNullOrWhiteSpace(restored.Language) ? nextSettings.Language : restored.Language;
            nextSettings.SortMode = NormalizeSortMode(restored.SortMode);
            nextSettings.StreamerModeEnabled = restored.StreamerModeEnabled;
            nextSettings.QuickSwitchHotkey = restored.QuickSwitchHotkey;
            nextSettings.SyncLeagueMainSettings = restored.SyncLeagueMainSettings;
            if (!string.IsNullOrWhiteSpace(restored.RiotApiKey))
            {
                nextSettings.ProtectedRiotApiKeyBase64 = _protector.Protect(restored.RiotApiKey);
            }
            await ApplySettingsAsync(nextSettings);
        }

        await ReloadAccountsAsync();
        SetStatus(
            StatusBannerKind.Success,
            _localization.GetString("StatusBackupImported", summary.ImportedCount, summary.UpdatedCount),
            autoDismissMs: 5000);
        return summary;
    }

    public void CreateDesktopShortcut(AccountItemViewModel? account, RiotGame? gameOverride = null)
    {
        if (account is null)
        {
            return;
        }

        var exePath = Environment.ProcessPath;
        var customDataDir = _paths is { IsCustomDataDirectory: true } ? _paths.RootDirectory : null;
        var (success, pathOrError) = DesktopShortcutService.CreateDesktopShortcut(
            account.Record,
            gameOverride,
            exePath,
            customDataDir);

        if (success)
        {
            SetStatus(
                StatusBannerKind.Success,
                _localization.GetString("StatusShortcutCreated", Path.GetFileName(pathOrError)),
                autoDismissMs: 4000);
        }
        else
        {
            SetStatus(
                StatusBannerKind.Error,
                _localization.GetString("StatusShortcutFailed", pathOrError));
        }
    }

    public async Task<ActiveSessionPrefill?> ProbeActiveSessionForEditorAsync(CancellationToken cancellationToken = default)
    {
        var lcuPoll = await _lcuClient.PollAsync(Settings.LeagueInstallPath, cancellationToken);
        var riotSession = await _automation.ProbeActiveSessionAsync(cancellationToken);

        var riotId = lcuPoll.Summoner?.RiotId ?? riotSession.RiotId;
        var username = riotSession.Username;
        var leagueRunning = lcuPoll.IsClientRunning || _lcuClient.IsLeagueClientProcessRunning();
        var valorantRunning = riotSession.IsValorantRunning;

        if (string.IsNullOrWhiteSpace(username) && string.IsNullOrWhiteSpace(riotId))
        {
            return null;
        }

        return new ActiveSessionPrefill(username, riotId, leagueRunning, valorantRunning);
    }

    [RelayCommand]
    private async Task DeleteAccountAsync(AccountItemViewModel? account)
    {
        if (account is null)
        {
            return;
        }

        var confirm = ConfirmDialogAsync?.Invoke(
            _localization.GetString("ConfirmDeleteTitle"),
            _localization.GetString("ConfirmDeleteMessage", account.Alias)) ?? false;

        if (!confirm)
        {
            return;
        }

        await _accountStore.DeleteAsync(account.Id);
        await ReloadAccountsAsync();
    }

    [RelayCommand]
    private void CopyRiotId(AccountItemViewModel? account)
    {
        if (account is null || string.IsNullOrWhiteSpace(account.RiotId))
        {
            return;
        }

        if (!TrySetClipboardText(account.RiotId))
        {
            return;
        }

        var message = IsStreamerModeEnabled
            ? _localization.GetString("StatusRiotIdCopiedMasked")
            : _localization.GetString("StatusRiotIdCopied", account.RiotId);

        SetStatus(StatusBannerKind.Success, message, autoDismissMs: 3000);
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    [RelayCommand]
    private void OpenOpGg(AccountItemViewModel? account)
    {
        if (account is null)
        {
            return;
        }

        OpenOpGgForGame(account, account.DefaultGame);
    }

    public void OpenOpGgForGame(AccountItemViewModel? account, RiotGame game)
    {
        if (account is null || !account.HasOpGgProfile)
        {
            return;
        }

        var url = game == RiotGame.Valorant ? account.ValorantOpGgUrl : account.LeagueOpGgUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            url = account.OpGgUrl;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore browser launch failures.
        }
    }

    [RelayCommand]
    private void DismissStatus()
    {
        CancelStatusAutoClear();
        StatusKind = StatusBannerKind.None;
        StatusMessage = string.Empty;
    }

    public async Task CheckForUpdatesSilentAsync()
    {
        if (_updateService is null)
        {
            return;
        }

        var result = await _updateService.CheckAndStageUpdateAsync();
        ApplyUpdateResult(result);
    }

    public void ApplyUpdateResult(UpdateCheckResult result)
    {
        if (result.Status == UpdateStatus.UpToDate)
        {
            _lastActionableUpdate = null;
            StagedUpdate = null;
            IsUpdateStagedReady = false;
            PendingUpdateReleaseUrl = string.Empty;
            UpdateBannerMessage = string.Empty;
        }
        else if (result.Status == UpdateStatus.StagedAndReady && result.StagedUpdate is not null)
        {
            _lastActionableUpdate = result;
            StagedUpdate = result.StagedUpdate;
            IsUpdateStagedReady = true;
            PendingUpdateReleaseUrl = result.ReleaseUrl ?? result.StagedUpdate.ReleaseUrl;
            UpdateBannerMessage = _localization.GetString("StatusUpdateReadyBanner", result.VersionText);
        }
        else if (result.Status == UpdateStatus.DownloadAvailableReadOnly && !string.IsNullOrWhiteSpace(result.ReleaseUrl))
        {
            _lastActionableUpdate = result;
            StagedUpdate = null;
            IsUpdateStagedReady = false;
            PendingUpdateReleaseUrl = result.ReleaseUrl;
            UpdateBannerMessage = _localization.GetString("StatusUpdateAvailableManual", result.VersionText);
        }
    }

    private bool CanApplyUpdateNow() => !IsSwitching;

    [RelayCommand(CanExecute = nameof(CanApplyUpdateNow))]
    private async Task ApplyUpdateNowAsync()
    {
        if (!CanApplyUpdateNow()) return;

        if (IsUpdateStagedReady && StagedUpdate is { } staged)
        {
            // Reserve the same gate as account launches before verification can yield.
            // Keep it closed through shutdown once the helper owns the restart.
            _switchCts?.Dispose();
            _switchCts = new CancellationTokenSource();
            var token = _switchCts.Token;
            var checking = _localization.GetString("StatusCheckingUpdates");
            var handedOff = false;
            IsSwitching = true;
            try
            {
                SetStatus(StatusBannerKind.Info, checking);
                var dataDirectory = _paths is { IsCustomDataDirectory: true } ? _paths.RootDirectory : null;
                handedOff = _updateService is not null &&
                    await _updateService.LaunchStagedUpdateHelperAsync(
                        staged, relaunch: true, minimized: false, customDataDir: dataDirectory, cancellationToken: token);
                if (handedOff)
                {
                    RestartForUpdateRequested?.Invoke(this, staged);
                }
                else
                {
                    ApplyUpdateResult(new UpdateCheckResult(UpdateStatus.DownloadAvailableReadOnly, staged.Version, staged.ReleaseUrl));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Leave the staged update available for a later restart.
            }
            finally
            {
                if (!handedOff)
                {
                    if (StatusMessage == checking) DismissStatus();
                    IsSwitching = false;
                }
            }
            return;
        }

        if (AppUpdateService.IsTrustedGitHubDownloadUrl(PendingUpdateReleaseUrl))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = PendingUpdateReleaseUrl,
                    UseShellExecute = true
                });
            }
            catch
            {
                // Ignore browser launch failures.
            }
        }
    }

    [RelayCommand]
    private void DismissUpdateBanner()
    {
        UpdateBannerMessage = string.Empty;
    }

    public async Task SyncFromLcuSilentAsync()
    {
        if (IsSwitching) return;

        var session = _switchCts;
        var poll = await _lcuClient.PollAsync(Settings.LeagueInstallPath);
        if (session != _switchCts) return;

        IsLeagueClientLive = poll.IsClientRunning;
        var lcu = poll.Summoner;
        if (lcu is not null && FindLeagueAccount(lcu.RiotId) is { } target)
        {
            if (target.Record.IsLeagueMain && Settings.SyncLeagueMainSettings)
            {
                _leagueSettingsSync?.EnsureWritable(Settings.LeagueInstallPath);
                _leagueSettingsSync?.CaptureFromLeague(Settings.LeagueInstallPath);
            }

            if (HasLcuSnapshotChanged(target.Record.RankSnapshot, lcu))
            {
                var snapshot = await _rankSync.BuildSnapshotFromLcuAsync(lcu, target.Record.RankSnapshot);
                if (session != _switchCts || !_allAccounts.Contains(target)) return;

                target.Record.RankSnapshot = snapshot;
                target.RefreshBindings();
            }
            else if (target.IsLiveConnected)
            {
                return;
            }

            if (!target.IsLiveConnected) target.Record.LastUsedUtc = DateTimeOffset.UtcNow;
            UpdateAccountStatus(target);
            await PersistUsageAsync(target);
            return;
        }

        var riotSession = await _automation.ProbeActiveSessionAsync();
        if (session != _switchCts) return;

        if ((!poll.IsClientRunning || riotSession.IsValorantRunning) &&
            riotSession.IsSignedIn &&
            (riotSession.IsRiotClientRunning || riotSession.IsValorantRunning) &&
            FindAccountForRiotSession(riotSession) is { } sessionTarget)
        {
            if (sessionTarget.IsLiveConnected)
            {
                return;
            }

            sessionTarget.Record.LastUsedUtc = DateTimeOffset.UtcNow;
            UpdateAccountStatus(sessionTarget);
            await PersistUsageAsync(sessionTarget);
            return;
        }

        if (_allAccounts.Any(a => a.IsLiveConnected))
        {
            UpdateAccountStatus(null);
            NotifyAccountsUpdated();
        }
    }

    private AccountItemViewModel? FindLeagueAccount(string? riotId)
    {
        if (string.IsNullOrWhiteSpace(riotId)) return null;

        var matches = _allAccounts.Where(a => a.HasLeague &&
            string.Equals(a.RiotId, riotId, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private AccountItemViewModel? FindAccountForRiotSession(ActiveRiotSessionSnapshot session)
    {
        if (!string.IsNullOrWhiteSpace(session.Username))
        {
            var userMatches = _allAccounts.Where(a =>
                string.Equals(a.Record.Username.Trim(), session.Username.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (userMatches.Count == 1)
            {
                return userMatches[0];
            }

            if (userMatches.Count > 1 && session.IsValorantRunning)
            {
                var valoMatches = userMatches.Where(a => a.HasValorant).Take(2).ToArray();
                if (valoMatches.Length == 1)
                {
                    return valoMatches[0];
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(session.RiotId))
        {
            var riotIdMatches = _allAccounts.Where(a =>
                string.Equals(a.RiotId.Trim(), session.RiotId.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (riotIdMatches.Count == 1)
            {
                return riotIdMatches[0];
            }

            if (riotIdMatches.Count > 1 && session.IsValorantRunning)
            {
                var valoMatches = riotIdMatches.Where(a => a.HasValorant).Take(2).ToArray();
                if (valoMatches.Length == 1)
                {
                    return valoMatches[0];
                }
            }
        }

        return null;
    }

    private bool WasPreviousAccountLeagueMain()
    {
        var previous = _allAccounts.FirstOrDefault(a => a.IsLiveConnected)
            ?? _allAccounts.Where(a => a.Record.LastUsedUtc.HasValue).MaxBy(a => a.Record.LastUsedUtc);
        return previous?.Record.IsLeagueMain ?? false;
    }

    internal static bool HasLcuSnapshotChanged(RankSnapshot? existing, LcuSummonerSyncResult lcu)
    {
        if (existing is null || (existing.Source != RankSource.Lcu && (lcu.SoloQueue is not null || lcu.FlexQueue is not null)))
        {
            return true;
        }

        if (lcu.SummonerLevel.HasValue && existing.SummonerLevel != lcu.SummonerLevel)
        {
            return true;
        }

        if (lcu.ProfileIconId.HasValue)
        {
            if (existing.ProfileIconId != lcu.ProfileIconId ||
                string.IsNullOrWhiteSpace(existing.CachedIconPath) ||
                !File.Exists(existing.CachedIconPath))
            {
                return true;
            }
        }

        if (lcu.SoloQueue is not null && !AreQueuesEqual(existing.SoloQueue, lcu.SoloQueue))
        {
            return true;
        }

        if (lcu.FlexQueue is not null && !AreQueuesEqual(existing.FlexQueue, lcu.FlexQueue))
        {
            return true;
        }

        return false;
    }

    private static bool AreQueuesEqual(QueueRank? a, QueueRank? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return string.Equals(a.Tier, b.Tier, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(a.Division, b.Division, StringComparison.OrdinalIgnoreCase) &&
               a.LeaguePoints == b.LeaguePoints &&
               a.Wins == b.Wins &&
               a.Losses == b.Losses;
    }

    private void UpdateAccountStatus(AccountItemViewModel? live)
    {
        var last = _allAccounts.Where(a => a.Record.LastUsedUtc.HasValue).MaxBy(a => a.Record.LastUsedUtc);
        foreach (var item in _allAccounts)
        {
            item.Status = item == live ? AccountStatus.Live
                : item == last ? AccountStatus.LastUsed : AccountStatus.None;
        }
    }

    private async Task PersistUsageAsync(AccountItemViewModel account)
    {
        await _accountStore.UpsertAsync(account.Record);
        if (!IsCustomSort) ApplyFilter();
        NotifyAccountsUpdated();
    }

    private void NotifyAccountsUpdated()
    {
        _tray.UpdateAccounts(_allAccounts);
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task PersistSettingsSafeAsync()
    {
        try
        {
            await _settingsStore.SaveAsync(Settings);
        }
        catch
        {
            // Ignore transient settings persistence errors during rapid UI changes.
        }
    }

    private async Task PersistAccountsSafeAsync()
    {
        try
        {
            await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
        }
        catch
        {
            // Ignore transient account persistence errors.
        }
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        var activeGameFilter = NormalizeGameFilter(GameFilter);
        var tagFilter = ActiveTagFilter.Trim();

        var matching = _allAccounts.Where(item =>
            item.MatchesGameFilter(activeGameFilter) &&
            item.Matches(query) &&
            (tagFilter.Length == 0 || item.Tags.Any(t => string.Equals(t, tagFilter, StringComparison.OrdinalIgnoreCase))));

        var sortMode = GetActiveSortMode();
        IEnumerable<AccountItemViewModel> sorted = sortMode switch
        {
            SortModeRank => matching
                .OrderByDescending(a => a.IsFavorite)
                .ThenBy(a => activeGameFilter == GameFilterAll ? a.Record.Game : (activeGameFilter == GameFilterValorant ? RiotGame.Valorant : RiotGame.LeagueOfLegends))
                .ThenByDescending(a => a.GetSortRankScore(activeGameFilter))
                .ThenByDescending(a => a.ValorantRank?.Rating ?? 0)
                .ThenByDescending(a => a.FlexQueue?.RankScore ?? 0)
                .ThenBy(a => a.Alias, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Record.SortOrder),
            SortModeRecent => matching
                .OrderByDescending(a => a.IsFavorite)
                .ThenByDescending(a => a.Record.LastUsedUtc.HasValue)
                .ThenByDescending(a => a.Record.LastUsedUtc ?? DateTimeOffset.MinValue)
                .ThenBy(a => a.Record.SortOrder)
                .ThenBy(a => a.Alias, StringComparer.OrdinalIgnoreCase),
            SortModeAlias => matching
                .OrderByDescending(a => a.IsFavorite)
                .ThenBy(a => a.Alias, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.RiotId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Record.SortOrder),
            _ => matching
                .OrderByDescending(a => a.IsFavorite)
                .ThenBy(a => _allAccounts.IndexOf(a))
        };

        var desired = sorted.ToList();
        if (FilteredAccounts.Count != desired.Count || !FilteredAccounts.SequenceEqual(desired))
        {
            FilteredAccounts.Clear();
            foreach (var item in desired)
            {
                FilteredAccounts.Add(item);
            }
        }

        UpdateMoveFlags();

        OnPropertyChanged(nameof(HasAnyAccounts));
        OnPropertyChanged(nameof(IsEmptyNoAccounts));
        OnPropertyChanged(nameof(IsEmptyFiltered));
        OnPropertyChanged(nameof(TotalAccountCount));
        OnPropertyChanged(nameof(FilteredAccountCount));
        OnPropertyChanged(nameof(AccountCountText));
        OnPropertyChanged(nameof(IsCustomSort));
    }

    private void UpdateMoveFlags()
    {
        foreach (var item in _allAccounts)
        {
            item.CanMoveUp = false;
            item.CanMoveDown = false;
        }

        if (!IsCustomSort)
        {
            return;
        }

        for (var i = 0; i < FilteredAccounts.Count; i++)
        {
            FilteredAccounts[i].CanMoveUp = i > 0 && FilteredAccounts[i].IsFavorite == FilteredAccounts[i - 1].IsFavorite;
            FilteredAccounts[i].CanMoveDown = i < FilteredAccounts.Count - 1 && FilteredAccounts[i].IsFavorite == FilteredAccounts[i + 1].IsFavorite;
        }
    }

    private void RebuildSortOptions(string? targetKey = null)
    {
        var key = NormalizeSortMode(targetKey ?? SelectedSortOption?.Key ?? Settings.SortMode);
        var options = new List<SortOption>
        {
            new(SortModeCustom, _localization.GetString("SortCustom")),
            new(SortModeRank, _localization.GetString("SortRank")),
            new(SortModeRecent, _localization.GetString("SortRecent")),
            new(SortModeAlias, _localization.GetString("SortAlias"))
        };

        _suppressSortPersistence = true;
        try
        {
            SortOptions = options;
            SelectedSortOption = options.FirstOrDefault(o => o.Key == key) ?? options[0];
        }
        finally
        {
            _suppressSortPersistence = false;
        }

        OnPropertyChanged(nameof(IsCustomSort));
    }

    private string GetActiveSortMode() =>
        NormalizeSortMode(SelectedSortOption?.Key ?? Settings.SortMode);

    private static string NormalizeSortMode(string? sortMode) =>
        sortMode?.Trim().ToLowerInvariant() switch
        {
            SortModeRank => SortModeRank,
            SortModeRecent => SortModeRecent,
            SortModeAlias => SortModeAlias,
            _ => SortModeCustom
        };

    internal static string NormalizeGameFilter(string? filter) =>
        filter?.Trim().ToLowerInvariant() switch
        {
            GameFilterLeague => GameFilterLeague,
            GameFilterValorant => GameFilterValorant,
            _ => GameFilterAll
        };

    private static string GetSingleGameDisplayName(RiotGame game) =>
        game == RiotGame.Valorant ? "VALORANT" : "League of Legends";

    internal static bool TrySetClipboardText(string text)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException)
            {
                if (attempt == 0)
                {
                    Thread.Sleep(25);
                }
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private void SetStatus(StatusBannerKind kind, string message, int? autoDismissMs = null)
    {
        CancelStatusAutoClear();
        StatusKind = kind;
        StatusMessage = message;

        if (autoDismissMs is > 0)
        {
            var cts = new CancellationTokenSource();
            _statusAutoClearCts = cts;
            _ = AutoDismissStatusAsync(cts, autoDismissMs.Value);
        }
    }

    private async Task AutoDismissStatusAsync(CancellationTokenSource cts, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs, cts.Token);
            if (!cts.IsCancellationRequested && ReferenceEquals(_statusAutoClearCts, cts))
            {
                StatusKind = StatusBannerKind.None;
                StatusMessage = string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced or dismissed manually.
        }
    }

    private void CancelStatusAutoClear()
    {
        if (_statusAutoClearCts is not null)
        {
            _statusAutoClearCts.Cancel();
            _statusAutoClearCts.Dispose();
            _statusAutoClearCts = null;
        }
    }
}
