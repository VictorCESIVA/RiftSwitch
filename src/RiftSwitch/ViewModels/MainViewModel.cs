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

    private readonly List<AccountItemViewModel> _allAccounts = [];
    private CancellationTokenSource? _switchCts;
    private CancellationTokenSource? _statusAutoClearCts;
    private Guid? _liveConnectedAccountId;
    private bool _suppressSortPersistence;
    private UpdateCheckResult? _lastActionableUpdate;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private StatusBannerKind _statusKind = StatusBannerKind.None;

    [ObservableProperty]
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
    public bool HasLeagueAccounts => _allAccounts.Any(a => a.IsLeague);
    public bool HasRankRefreshAccounts => _allAccounts.Any(a => a.CanRefreshRank);
    public bool IsEmptyNoAccounts => !HasAnyAccounts;
    public bool IsEmptyFiltered => HasAnyAccounts && FilteredAccounts.Count == 0;
    public bool HasSearchQuery => !string.IsNullOrEmpty(SearchQuery);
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
        bool manageWindowsStartupRegistry = false)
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
        var lastUsedId = records
            .Where(r => r.LastUsedUtc.HasValue)
            .OrderByDescending(r => r.LastUsedUtc)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefault();

        if (!records.Any(r => r.Id == _liveConnectedAccountId && r.Game == RiotGame.LeagueOfLegends))
        {
            _liveConnectedAccountId = null;
        }

        _allAccounts.Clear();
        foreach (var rec in records)
        {
            var isActive = Settings.ActiveAccountId == rec.Id;
            var isLastUsed = !isActive && lastUsedId == rec.Id;
            var isLiveConnected = _liveConnectedAccountId == rec.Id;
            _allAccounts.Add(new AccountItemViewModel(rec, _localization, isActive, isLastUsed, isLiveConnected));
        }

        ApplyFilter();
        NotifyAccountsUpdated();
        OnPropertyChanged(nameof(HasAnyAccounts));
        OnPropertyChanged(nameof(HasLeagueAccounts));
        OnPropertyChanged(nameof(HasRankRefreshAccounts));
        OnPropertyChanged(nameof(IsEmptyNoAccounts));
        RefreshAllCommand.NotifyCanExecuteChanged();
    }

    public async Task SaveAccountAsync(AccountRecord record)
    {
        await _accountStore.UpsertAsync(record);
        await ReloadAccountsAsync();

        var item = _allAccounts.FirstOrDefault(a => a.Id == record.Id);
        if (item is { CanRefreshRank: true } && LoLRegionMetadata.TrySplitRiotId(record.RiotId, out _, out _))
        {
            _ = RefreshOneAsync(item);
        }
    }

    public async Task ApplySettingsAsync(AppSettings updated)
    {
        updated.SortMode = NormalizeSortMode(updated.SortMode);
        Settings = updated;
        await _settingsStore.SaveAsync(Settings);
        if (_manageWindowsStartupRegistry)
        {
            SettingsStore.SetStartWithWindows(Settings.StartWithWindows);
        }
        _localization.ApplyLanguage(Settings.Language);
        RebuildSortOptions(Settings.SortMode);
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
    private async Task ConnectAsync(AccountItemViewModel? account)
    {
        if (account is null || IsSwitching)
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

        IsSwitching = true;
        _switchCts?.Dispose();
        _switchCts = new CancellationTokenSource();
        var gameName = account.GameDisplayName;

        var progress = new Progress<SwitchStage>(stage =>
        {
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
                account.Record.Game,
                Settings.RiotClientPath,
                account.Record.Username,
                password,
                progress,
                _switchCts.Token);

            password = string.Empty;

            switch (result.Outcome)
            {
                case LoginOutcome.Success:
                    await MarkAccountUsedAsync(account.Id);
                    SetStatus(StatusBannerKind.Success, _localization.GetString("StatusSuccess", account.Alias, gameName));
                    break;
                case LoginOutcome.ManualVerificationRequired:
                    if (account.IsLeague)
                    {
                        await MarkAccountUsedAsync(account.Id);
                    }
                    SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusManualVerification"));
                    break;
                case LoginOutcome.RiotClientActionRequired:
                    SetStatus(StatusBannerKind.Info, _localization.GetString("StatusRiotClientActionRequired", gameName));
                    break;
                case LoginOutcome.GameStillRunning:
                    SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusGameStillRunning"));
                    break;
                case LoginOutcome.InvalidCredentials:
                    SetStatus(StatusBannerKind.Error, _localization.GetString("StatusInvalidCredentials"));
                    break;
                case LoginOutcome.RiotPathMissing:
                    SetStatus(StatusBannerKind.Error, _localization.GetString("StatusRiotPathMissing"));
                    break;
                case LoginOutcome.ElevatedPermissionError:
                    SetStatus(StatusBannerKind.Error, _localization.GetString("StatusElevatedError"));
                    break;
                case LoginOutcome.FocusLost:
                    SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusFocusLost"));
                    break;
                case LoginOutcome.Timeout when !account.IsLeague:
                    SetStatus(StatusBannerKind.Error, _localization.GetString("StatusGameLaunchTimeout", gameName));
                    break;
                case LoginOutcome.Cancelled:
                    SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusCancelled"));
                    break;
                default:
                    SetStatus(StatusBannerKind.Error, result.Detail ?? _localization.GetString("StatusInvalidCredentials"));
                    break;
            }
        }
        finally
        {
            IsSwitching = false;
        }
    }

    public Task SwitchAccountByIdAsync(Guid accountId)
    {
        var item = _allAccounts.FirstOrDefault(a => a.Id == accountId);
        return item is null ? Task.CompletedTask : ConnectAsync(item);
    }

    [RelayCommand]
    private void CancelSwitch()
    {
        _switchCts?.Cancel();
    }

    [RelayCommand]
    private async Task RefreshOneAsync(AccountItemViewModel? account)
    {
        if (account is null || !account.CanRefreshRank || account.IsRefreshing)
        {
            return;
        }

        if (!LoLRegionMetadata.TrySplitRiotId(account.Record.RiotId, out _, out _))
        {
            SetStatus(StatusBannerKind.Warning, _localization.GetString("ErrRiotIdInvalid"));
            return;
        }

        account.IsRefreshing = true;
        try
        {
            var res = await _rankSync.SyncOnlineAsync(account.Record, Settings);
            if (!_allAccounts.Contains(account))
            {
                return;
            }

            if (res.Success && res.Snapshot is not null)
            {
                account.Record.RankSnapshot = res.Snapshot;
                await _accountStore.UpsertAsync(account.Record);
                account.RefreshBindings();
                if (!IsCustomSort)
                {
                    ApplyFilter();
                }
                NotifyAccountsUpdated();
                SetStatus(StatusBannerKind.Success, _localization.GetString("StatusRanksUpdated", 1, 1));
            }
            else
            {
                SetStatus(StatusBannerKind.Warning, GetRankError(res));
            }
        }
        finally
        {
            account.IsRefreshing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasRankRefreshAccounts))]
    private async Task RefreshAllAsync()
    {
        if (IsRefreshingAll || !HasRankRefreshAccounts)
        {
            return;
        }

        var targets = _allAccounts
            .Where(a => a.CanRefreshRank && !a.IsRefreshing && LoLRegionMetadata.TrySplitRiotId(a.Record.RiotId, out _, out _))
            .ToList();

        if (targets.Count == 0)
        {
            await SyncFromLcuSilentAsync();
            return;
        }

        IsRefreshingAll = true;
        SetStatus(StatusBannerKind.Info, _localization.GetString("StatusSyncingRanks"));

        var updatedCount = 0;
        var warnings = new List<string>();
        try
        {
            foreach (var item in targets)
            {
                if (item.IsRefreshing || !_allAccounts.Contains(item))
                {
                    continue;
                }

                item.IsRefreshing = true;
                try
                {
                    var res = await _rankSync.SyncOnlineAsync(item.Record, Settings);
                    if (!_allAccounts.Contains(item))
                    {
                        continue;
                    }

                    if (res.Success && res.Snapshot is not null)
                    {
                        item.Record.RankSnapshot = res.Snapshot;
                        item.RefreshBindings();
                        updatedCount++;
                    }
                    else
                    {
                        warnings.Add($"{item.Alias} · {GetRankError(res)}");
                    }
                }
                finally
                {
                    item.IsRefreshing = false;
                }
            }

            if (updatedCount > 0)
            {
                await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
            }

            if (!IsCustomSort)
            {
                ApplyFilter();
            }

            NotifyAccountsUpdated();

            if (warnings.Count == 0)
            {
                SetStatus(StatusBannerKind.Success, _localization.GetString("StatusRanksUpdated", updatedCount, targets.Count));
            }
            else
            {
                SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusRankSyncPartial", warnings.Count, warnings[0]));
            }
        }
        finally
        {
            IsRefreshingAll = false;
        }
    }

    private string GetRankError(RankFetchResult result) => result.ErrorResourceKey is { } key
        ? _localization.GetString(key)
        : result.ErrorMessage ?? _localization.GetString("StatusRankSyncFailed");

    [RelayCommand]
    private async Task MoveUpAsync(AccountItemViewModel? account)
    {
        if (account is null || !IsCustomSort)
        {
            return;
        }

        var filteredIdx = FilteredAccounts.IndexOf(account);
        if (filteredIdx <= 0)
        {
            return;
        }

        var previous = FilteredAccounts[filteredIdx - 1];
        var idx = _allAccounts.IndexOf(account);
        var prevIdx = _allAccounts.IndexOf(previous);
        if (idx < 0 || prevIdx < 0)
        {
            return;
        }

        (_allAccounts[prevIdx], _allAccounts[idx]) = (_allAccounts[idx], _allAccounts[prevIdx]);
        await PersistOrderAsync();
    }

    [RelayCommand]
    private async Task MoveDownAsync(AccountItemViewModel? account)
    {
        if (account is null || !IsCustomSort)
        {
            return;
        }

        var filteredIdx = FilteredAccounts.IndexOf(account);
        if (filteredIdx < 0 || filteredIdx >= FilteredAccounts.Count - 1)
        {
            return;
        }

        var next = FilteredAccounts[filteredIdx + 1];
        var idx = _allAccounts.IndexOf(account);
        var nextIdx = _allAccounts.IndexOf(next);
        if (idx < 0 || nextIdx < 0)
        {
            return;
        }

        (_allAccounts[nextIdx], _allAccounts[idx]) = (_allAccounts[idx], _allAccounts[nextIdx]);
        await PersistOrderAsync();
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
            _localization.GetString("ConfirmDeleteMessage", account.Alias)) ?? true;

        if (!confirm)
        {
            return;
        }

        if (_liveConnectedAccountId == account.Id)
        {
            _liveConnectedAccountId = null;
        }

        if (Settings.ActiveAccountId == account.Id)
        {
            Settings.ActiveAccountId = null;
            await _settingsStore.SaveAsync(Settings);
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

        SetStatus(
            StatusBannerKind.Success,
            _localization.GetString("StatusRiotIdCopied", account.RiotId),
            autoDismissMs: 3000);
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    [RelayCommand]
    private void OpenOpGg(AccountItemViewModel? account)
    {
        if (account is null || !account.HasOpGgProfile || string.IsNullOrWhiteSpace(account.OpGgUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = account.OpGgUrl,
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
        if (result.Status == UpdateStatus.StagedAndReady && result.StagedUpdate is not null)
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

    [RelayCommand]
    private void ApplyUpdateNow()
    {
        if (IsUpdateStagedReady && StagedUpdate is not null)
        {
            RestartForUpdateRequested?.Invoke(this, StagedUpdate);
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
        var poll = await _lcuClient.PollAsync(Settings.LeagueInstallPath);
        IsLeagueClientLive = poll.IsClientRunning;

        if (!poll.IsClientRunning)
        {
            if (_liveConnectedAccountId.HasValue || _allAccounts.Any(a => a.IsLiveConnected))
            {
                _liveConnectedAccountId = null;
                UpdateLiveFlags(null);
                NotifyAccountsUpdated();
            }

            return;
        }

        var lcu = poll.Summoner;
        if (lcu is null || IsSwitching)
        {
            return;
        }

        AccountItemViewModel? target = null;
        if (!string.IsNullOrWhiteSpace(lcu.RiotId))
        {
            target = _allAccounts.FirstOrDefault(a =>
                a.IsLeague && string.Equals(a.Record.RiotId, lcu.RiotId, StringComparison.OrdinalIgnoreCase));
        }

        if (target is null && Settings.ActiveAccountId.HasValue)
        {
            var active = _allAccounts.FirstOrDefault(a => a.Id == Settings.ActiveAccountId.Value);
            if (active is { IsLeague: true } && string.IsNullOrWhiteSpace(active.Record.RiotId))
            {
                target = active;
            }
        }

        if (target is null)
        {
            if (_liveConnectedAccountId.HasValue || _allAccounts.Any(a => a.IsLiveConnected))
            {
                _liveConnectedAccountId = null;
                UpdateLiveFlags(null);
                NotifyAccountsUpdated();
            }

            return;
        }

        var riotIdChanged = !string.IsNullOrWhiteSpace(lcu.RiotId) &&
                            !string.Equals(target.Record.RiotId, lcu.RiotId, StringComparison.Ordinal);
        var activeChanged = Settings.ActiveAccountId != target.Id;
        var wasLiveOnTarget = _liveConnectedAccountId == target.Id && target.IsLiveConnected;
        var liveChanged = !wasLiveOnTarget;
        var snapshotChanged = HasLcuSnapshotChanged(target.Record.RankSnapshot, lcu);

        if (!riotIdChanged && !activeChanged && !liveChanged && !snapshotChanged)
        {
            return;
        }

        if (snapshotChanged || target.Record.RankSnapshot is null)
        {
            var snapshot = await _rankSync.BuildSnapshotFromLcuAsync(lcu, target.Record.RankSnapshot);
            if (IsSwitching || !_allAccounts.Contains(target))
            {
                return;
            }

            target.Record.RankSnapshot = snapshot;
        }

        if (riotIdChanged)
        {
            target.Record.RiotId = lcu.RiotId!;
        }

        if (activeChanged || liveChanged || !target.Record.LastUsedUtc.HasValue)
        {
            target.Record.LastUsedUtc = DateTimeOffset.UtcNow;
        }

        if (activeChanged)
        {
            Settings.ActiveAccountId = target.Id;
            await _settingsStore.SaveAsync(Settings);
        }

        _liveConnectedAccountId = target.Id;
        await _accountStore.UpsertAsync(target.Record);
        UpdateActiveFlags(target.Id);
        UpdateLiveFlags(target.Id);
        target.RefreshBindings();

        if (!IsCustomSort)
        {
            ApplyFilter();
        }

        NotifyAccountsUpdated();

        if (riotIdChanged)
        {
            SetStatus(StatusBannerKind.Info, _localization.GetString("StatusLcuSynced", target.Alias));
        }
    }

    internal static bool HasLcuSnapshotChanged(RankSnapshot? existing, LcuSummonerSyncResult lcu)
    {
        if (existing is null || existing.Source != RankSource.Lcu)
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

    private async Task MarkAccountUsedAsync(Guid accountId)
    {
        Settings.ActiveAccountId = accountId;
        await _settingsStore.SaveAsync(Settings);

        var target = _allAccounts.FirstOrDefault(a => a.Id == accountId);
        if (target is not null)
        {
            if (!target.IsLeague)
            {
                _liveConnectedAccountId = null;
                UpdateLiveFlags(null);
            }
            target.Record.LastUsedUtc = DateTimeOffset.UtcNow;
            await _accountStore.UpsertAsync(target.Record);
        }

        UpdateActiveFlags(accountId);
        if (string.Equals(GetActiveSortMode(), SortModeRecent, StringComparison.OrdinalIgnoreCase))
        {
            ApplyFilter();
        }
        NotifyAccountsUpdated();
    }

    private void UpdateActiveFlags(Guid activeId)
    {
        foreach (var item in _allAccounts)
        {
            var isAct = item.Id == activeId;
            item.IsActive = isAct;
            item.IsLastUsed = false;
        }
    }

    private void UpdateLiveFlags(Guid? liveId)
    {
        foreach (var item in _allAccounts)
        {
            item.IsLiveConnected = liveId.HasValue && item.Id == liveId.Value;
        }
    }

    private void NotifyAccountsUpdated()
    {
        _tray.UpdateAccounts(_allAccounts);
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task PersistOrderAsync()
    {
        await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
        ApplyFilter();
        NotifyAccountsUpdated();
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
        var matching = _allAccounts.Where(item =>
            string.IsNullOrEmpty(query) ||
            item.Alias.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.RiotId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Note.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.GameDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.RegionCode.Contains(query, StringComparison.OrdinalIgnoreCase));

        var sortMode = GetActiveSortMode();
        IEnumerable<AccountItemViewModel> sorted = sortMode switch
        {
            SortModeRank => matching
                .OrderBy(a => a.Record.Game)
                .ThenByDescending(a => a.ValorantRank?.TierId ?? a.SoloQueue?.RankScore ?? 0)
                .ThenByDescending(a => a.ValorantRank?.Rating ?? 0)
                .ThenByDescending(a => a.FlexQueue?.RankScore ?? 0)
                .ThenBy(a => a.Alias, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Record.SortOrder),
            SortModeRecent => matching
                .OrderByDescending(a => a.Record.LastUsedUtc.HasValue)
                .ThenByDescending(a => a.Record.LastUsedUtc ?? DateTimeOffset.MinValue)
                .ThenBy(a => a.Record.SortOrder)
                .ThenBy(a => a.Alias, StringComparer.OrdinalIgnoreCase),
            SortModeAlias => matching
                .OrderBy(a => a.Alias, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.RiotId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Record.SortOrder),
            _ => matching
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
            FilteredAccounts[i].CanMoveUp = i > 0;
            FilteredAccounts[i].CanMoveDown = i < FilteredAccounts.Count - 1;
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
