using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RiftSwitch.Localization;

namespace RiftSwitch.ViewModels;

public sealed partial class TrayQuickSwitchViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _mainViewModel;
    private readonly LocalizationService _localization;
    private CancellationTokenSource? _toastCts;
    private bool _disposed;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _isSearchOpen;

    [ObservableProperty]
    private AccountItemViewModel? _spotlightAccount;

    [ObservableProperty]
    private bool _isLeagueClientLive;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    public ObservableCollection<AccountItemViewModel> OtherAccounts { get; } = [];

    public bool HasAnyAccounts => _mainViewModel.AllAccounts.Count > 0;
    public bool HasLeagueAccounts => _mainViewModel.HasLeagueAccounts;
    public bool HasRankRefreshAccounts => _mainViewModel.HasRankRefreshAccounts;
    public bool HasSpotlightAccount => SpotlightAccount is not null;
    public bool HasOtherAccounts => OtherAccounts.Count > 0;
    public bool IsEmptyNoAccounts => !HasAnyAccounts;
    public bool IsEmptyFiltered => HasAnyAccounts && !HasSpotlightAccount && !HasOtherAccounts;
    public bool HasSearchQuery => !string.IsNullOrEmpty(SearchQuery);
    public bool HasToastMessage => !string.IsNullOrWhiteSpace(ToastMessage);

    public string OtherAccountsCountText => OtherAccounts.Count switch
    {
        0 => _localization.GetString("LabelAccountCountZero"),
        1 => _localization.GetString("LabelAccountCountOne"),
        _ => _localization.GetString("LabelAccountCountMany", OtherAccounts.Count)
    };

    public string SpotlightStatusSubtitle
    {
        get
        {
            if (SpotlightAccount is null)
            {
                return string.Empty;
            }

            if (SpotlightAccount.IsLiveConnected)
            {
                return _localization.GetString("TrayQuickSwitchInSession");
            }

            return SpotlightAccount.IsActive || SpotlightAccount.IsLastUsed
                ? _localization.GetString("TrayQuickSwitchLastSession")
                : _localization.GetString("TrayQuickSwitchReady");
        }
    }

    /// <summary>
    /// Blocks the quick-switch popover while a game process is open. The League lobby can stay open.
    /// </summary>
    public static bool ShouldAllowOpen(bool isGameMatchRunning) => !isGameMatchRunning;

    public static bool ShouldAutoClose(bool isPopoverOpen, bool isGameMatchRunning) =>
        isPopoverOpen && isGameMatchRunning;

    public TrayQuickSwitchViewModel(MainViewModel mainViewModel, LocalizationService localization)
    {
        _mainViewModel = mainViewModel;
        _localization = localization;

        _mainViewModel.AccountsChanged += OnMainAccountsChanged;
        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        _localization.LanguageChanged += OnLanguageChanged;

        RefreshFromMain();
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchQuery));
        RefreshFromMain();
    }

    partial void OnIsSearchOpenChanged(bool value)
    {
        if (!value && !string.IsNullOrEmpty(SearchQuery))
        {
            SearchQuery = string.Empty;
        }
    }

    partial void OnSpotlightAccountChanged(AccountItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSpotlightAccount));
        OnPropertyChanged(nameof(SpotlightStatusSubtitle));
        OnPropertyChanged(nameof(IsEmptyFiltered));
    }

    partial void OnToastMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasToastMessage));

    public void RefreshFromMain()
    {
        IsLeagueClientLive = _mainViewModel.IsLeagueClientLive;

        var all = _mainViewModel.AllAccounts;
        var primary = PickPrimarySpotlight(all);

        var query = SearchQuery.Trim();
        var matching = all
            .Where(item => MatchesQuery(item, query))
            .ToList();

        var spotlight = primary is not null && matching.Contains(primary)
            ? primary
            : null;

        SpotlightAccount = spotlight;

        var others = spotlight is null
            ? matching
            : matching.Where(item => !ReferenceEquals(item, spotlight)).ToList();

        if (OtherAccounts.Count != others.Count || !OtherAccounts.SequenceEqual(others))
        {
            OtherAccounts.Clear();
            foreach (var item in others)
            {
                OtherAccounts.Add(item);
            }
        }

        OnPropertyChanged(nameof(HasAnyAccounts));
        OnPropertyChanged(nameof(HasLeagueAccounts));
        OnPropertyChanged(nameof(HasRankRefreshAccounts));
        OnPropertyChanged(nameof(HasSpotlightAccount));
        OnPropertyChanged(nameof(HasOtherAccounts));
        OnPropertyChanged(nameof(IsEmptyNoAccounts));
        OnPropertyChanged(nameof(IsEmptyFiltered));
        OnPropertyChanged(nameof(OtherAccountsCountText));
        OnPropertyChanged(nameof(SpotlightStatusSubtitle));
    }

    [RelayCommand]
    private void ToggleSearch()
    {
        IsSearchOpen = !IsSearchOpen;
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    public void CopyRiotId(AccountItemViewModel? account)
    {
        if (account is null || string.IsNullOrWhiteSpace(account.RiotId))
        {
            return;
        }

        if (!MainViewModel.TrySetClipboardText(account.RiotId))
        {
            return;
        }

        ShowToast(_localization.GetString("StatusRiotIdCopied", account.RiotId));
    }

    public void ShowToast(string message, int autoDismissMs = 2000)
    {
        CancelToastTimer();
        ToastMessage = message;

        if (autoDismissMs <= 0)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _toastCts = cts;
        _ = AutoDismissToastAsync(cts, autoDismissMs);
    }

    private async Task AutoDismissToastAsync(CancellationTokenSource cts, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs, cts.Token);
            if (!cts.IsCancellationRequested && ReferenceEquals(_toastCts, cts))
            {
                ToastMessage = string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced or disposed.
        }
    }

    private void CancelToastTimer()
    {
        if (_toastCts is not null)
        {
            _toastCts.Cancel();
            _toastCts.Dispose();
            _toastCts = null;
        }
    }

    private static AccountItemViewModel? PickPrimarySpotlight(IReadOnlyList<AccountItemViewModel> all)
    {
        if (all.Count == 0)
        {
            return null;
        }

        return all.FirstOrDefault(a => a.IsLiveConnected)
            ?? all.FirstOrDefault(a => a.IsActive)
            ?? all.FirstOrDefault(a => a.IsLastUsed)
            ?? all[0];
    }

    private static bool MatchesQuery(AccountItemViewModel item, string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        return item.Alias.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.RiotId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.GameDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.RegionCode.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Note.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void OnMainAccountsChanged(object? sender, EventArgs e) => RefreshFromMain();

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsLeagueClientLive))
        {
            IsLeagueClientLive = _mainViewModel.IsLeagueClientLive;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshFromMain();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelToastTimer();
        _mainViewModel.AccountsChanged -= OnMainAccountsChanged;
        _mainViewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
    }
}
