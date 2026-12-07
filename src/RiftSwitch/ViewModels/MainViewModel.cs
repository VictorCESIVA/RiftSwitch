using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;

namespace RiftSwitch.ViewModels;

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
    private readonly AccountStore _accountStore;
    private readonly SettingsStore _settingsStore;
    private readonly ISecretProtector _protector;
    private readonly RiotClientAutomationService _automation;
    private readonly RankSyncService _rankSync;
    private readonly LcuClientService _lcuClient;
    private readonly LocalizationService _localization;
    private readonly TrayIconService _tray;

    private readonly List<AccountItemViewModel> _allAccounts = [];
    private CancellationTokenSource? _switchCts;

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
    private AppSettings _settings = new();

    public ObservableCollection<AccountItemViewModel> FilteredAccounts { get; } = [];

    public Func<string, string, bool>? ConfirmDialogAsync { get; set; }

    public bool HasStatusBanner => StatusKind != StatusBannerKind.None && !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasAnyAccounts => _allAccounts.Count > 0;
    public bool IsEmptyNoAccounts => !HasAnyAccounts;
    public bool IsEmptyFiltered => HasAnyAccounts && FilteredAccounts.Count == 0;

    public MainViewModel(
        AccountStore accountStore,
        SettingsStore settingsStore,
        ISecretProtector protector,
        RiotClientAutomationService automation,
        RankSyncService rankSync,
        LcuClientService lcuClient,
        LocalizationService localization,
        TrayIconService tray)
    {
        _accountStore = accountStore;
        _settingsStore = settingsStore;
        _protector = protector;
        _automation = automation;
        _rankSync = rankSync;
        _lcuClient = lcuClient;
        _localization = localization;
        _tray = tray;

        _localization.LanguageChanged += (_, _) =>
        {
            foreach (var item in _allAccounts)
            {
                item.RefreshBindings();
            }
        };
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnStatusKindChanged(StatusBannerKind value) => OnPropertyChanged(nameof(HasStatusBanner));

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatusBanner));

    public async Task InitializeAsync()
    {
        Settings = await _settingsStore.LoadAsync();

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

        _localization.ApplyLanguage(Settings.Language);
        await ReloadAccountsAsync();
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

        _allAccounts.Clear();
        foreach (var rec in records)
        {
            var isActive = Settings.ActiveAccountId == rec.Id;
            var isLastUsed = !isActive && lastUsedId == rec.Id;
            _allAccounts.Add(new AccountItemViewModel(rec, _localization, isActive, isLastUsed));
        }

        ApplyFilter();
        _tray.UpdateAccounts(_allAccounts);
        OnPropertyChanged(nameof(HasAnyAccounts));
        OnPropertyChanged(nameof(IsEmptyNoAccounts));
    }

    public async Task SaveAccountAsync(AccountRecord record)
    {
        await _accountStore.UpsertAsync(record);
        await ReloadAccountsAsync();

        var item = _allAccounts.FirstOrDefault(a => a.Id == record.Id);
        if (item is not null && LoLRegionMetadata.TrySplitRiotId(record.RiotId, out _, out _))
        {
            _ = RefreshOneAsync(item);
        }
    }

    public async Task ApplySettingsAsync(AppSettings updated)
    {
        Settings = updated;
        await _settingsStore.SaveAsync(Settings);
        SettingsStore.SetStartWithWindows(Settings.StartWithWindows);
        _localization.ApplyLanguage(Settings.Language);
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
                _localization.GetString("ConfirmInGameMessage")) ?? true;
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

        var progress = new Progress<SwitchStage>(stage =>
        {
            var msgKey = stage switch
            {
                SwitchStage.ClosingSession => "StatusClosingRiot",
                SwitchStage.LaunchingRiot => "StatusLaunchingRiot",
                SwitchStage.WaitingForLoginFields => "StatusWaitingLoginFields",
                SwitchStage.TypingCredentials => "StatusTypingCredentials",
                SwitchStage.WaitingForLeague => "StatusWaitingLoL",
                _ => "StatusLaunchingRiot"
            };
            SetStatus(StatusBannerKind.Info, _localization.GetString(msgKey));
        });

        try
        {
            var result = await _automation.SwitchAndLaunchLeagueAsync(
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
                    SetStatus(StatusBannerKind.Success, _localization.GetString("StatusSuccess", account.Alias));
                    break;
                case LoginOutcome.ManualVerificationRequired:
                    await MarkAccountUsedAsync(account.Id);
                    SetStatus(StatusBannerKind.Warning, _localization.GetString("StatusManualVerification"));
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
        if (account is null || account.IsRefreshing)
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
            if (res.Success && res.Snapshot is not null)
            {
                account.Record.RankSnapshot = res.Snapshot;
                await _accountStore.UpsertAsync(account.Record);
                account.RefreshBindings();
                _tray.UpdateAccounts(_allAccounts);
                SetStatus(StatusBannerKind.Success, _localization.GetString("StatusRanksUpdated", 1, 1));
            }
            else
            {
                SetStatus(StatusBannerKind.Warning, res.ErrorMessage ?? "Rank sync failed.");
            }
        }
        finally
        {
            account.IsRefreshing = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        if (IsRefreshingAll)
        {
            return;
        }

        var targets = _allAccounts
            .Where(a => LoLRegionMetadata.TrySplitRiotId(a.Record.RiotId, out _, out _))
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
                item.IsRefreshing = true;
                try
                {
                    var res = await _rankSync.SyncOnlineAsync(item.Record, Settings);
                    if (res.Success && res.Snapshot is not null)
                    {
                        item.Record.RankSnapshot = res.Snapshot;
                        await _accountStore.UpsertAsync(item.Record);
                        item.RefreshBindings();
                        updatedCount++;
                    }
                    else if (!string.IsNullOrWhiteSpace(res.ErrorMessage))
                    {
                        warnings.Add($"{item.Alias}: {res.ErrorMessage}");
                    }
                }
                finally
                {
                    item.IsRefreshing = false;
                }
            }

            _tray.UpdateAccounts(_allAccounts);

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

    [RelayCommand]
    private async Task MoveUpAsync(AccountItemViewModel? account)
    {
        if (account is null)
        {
            return;
        }

        var idx = _allAccounts.IndexOf(account);
        if (idx <= 0)
        {
            return;
        }

        (_allAccounts[idx - 1], _allAccounts[idx]) = (_allAccounts[idx], _allAccounts[idx - 1]);
        await PersistOrderAsync();
    }

    [RelayCommand]
    private async Task MoveDownAsync(AccountItemViewModel? account)
    {
        if (account is null)
        {
            return;
        }

        var idx = _allAccounts.IndexOf(account);
        if (idx < 0 || idx >= _allAccounts.Count - 1)
        {
            return;
        }

        (_allAccounts[idx + 1], _allAccounts[idx]) = (_allAccounts[idx], _allAccounts[idx + 1]);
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

        if (Settings.ActiveAccountId == account.Id)
        {
            Settings.ActiveAccountId = null;
            await _settingsStore.SaveAsync(Settings);
        }

        await _accountStore.DeleteAsync(account.Id);
        await ReloadAccountsAsync();
    }

    [RelayCommand]
    private void OpenOpGg(AccountItemViewModel? account)
    {
        if (account is null)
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
        StatusKind = StatusBannerKind.None;
        StatusMessage = string.Empty;
    }

    public async Task SyncFromLcuSilentAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.LeagueInstallPath))
        {
            return;
        }

        var lcu = await _lcuClient.TryReadActiveSummonerAsync(Settings.LeagueInstallPath);
        if (lcu is null)
        {
            return;
        }

        AccountItemViewModel? target = null;
        if (!string.IsNullOrWhiteSpace(lcu.RiotId))
        {
            target = _allAccounts.FirstOrDefault(a =>
                string.Equals(a.Record.RiotId, lcu.RiotId, StringComparison.OrdinalIgnoreCase));
        }

        if (target is null && Settings.ActiveAccountId.HasValue)
        {
            var active = _allAccounts.FirstOrDefault(a => a.Id == Settings.ActiveAccountId.Value);
            if (active is not null && string.IsNullOrWhiteSpace(active.Record.RiotId))
            {
                target = active;
            }
        }

        if (target is null)
        {
            return;
        }

        var changed = false;
        if (!string.IsNullOrWhiteSpace(lcu.RiotId) &&
            !string.Equals(target.Record.RiotId, lcu.RiotId, StringComparison.Ordinal))
        {
            target.Record.RiotId = lcu.RiotId;
            changed = true;
        }

        var snapshot = await _rankSync.BuildSnapshotFromLcuAsync(lcu, target.Record.RankSnapshot);
        target.Record.RankSnapshot = snapshot;
        target.Record.LastUsedUtc ??= DateTimeOffset.UtcNow;

        if (Settings.ActiveAccountId != target.Id)
        {
            Settings.ActiveAccountId = target.Id;
            await _settingsStore.SaveAsync(Settings);
        }

        await _accountStore.UpsertAsync(target.Record);
        UpdateActiveFlags(target.Id);
        target.RefreshBindings();
        _tray.UpdateAccounts(_allAccounts);

        if (changed)
        {
            SetStatus(StatusBannerKind.Info, _localization.GetString("StatusLcuSynced", target.Alias));
        }
    }

    private async Task MarkAccountUsedAsync(Guid accountId)
    {
        Settings.ActiveAccountId = accountId;
        await _settingsStore.SaveAsync(Settings);

        var target = _allAccounts.FirstOrDefault(a => a.Id == accountId);
        if (target is not null)
        {
            target.Record.LastUsedUtc = DateTimeOffset.UtcNow;
            await _accountStore.UpsertAsync(target.Record);
        }

        UpdateActiveFlags(accountId);
        _tray.UpdateAccounts(_allAccounts);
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

    private async Task PersistOrderAsync()
    {
        await _accountStore.SaveAllAsync(_allAccounts.Select(a => a.Record));
        ApplyFilter();
        _tray.UpdateAccounts(_allAccounts);
    }

    private void ApplyFilter()
    {
        FilteredAccounts.Clear();
        var query = SearchQuery.Trim();

        foreach (var item in _allAccounts)
        {
            if (string.IsNullOrEmpty(query) ||
                item.Alias.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.RiotId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Note.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.RegionCode.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredAccounts.Add(item);
            }
        }

        OnPropertyChanged(nameof(HasAnyAccounts));
        OnPropertyChanged(nameof(IsEmptyNoAccounts));
        OnPropertyChanged(nameof(IsEmptyFiltered));
    }

    private void SetStatus(StatusBannerKind kind, string message)
    {
        StatusKind = kind;
        StatusMessage = message;
    }
}
