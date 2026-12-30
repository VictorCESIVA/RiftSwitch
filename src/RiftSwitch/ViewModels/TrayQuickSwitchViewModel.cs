using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RiftSwitch.Localization;
using RiftSwitch.Models;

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
    [NotifyPropertyChangedFor(nameof(IsFilterAll), nameof(IsFilterLeague), nameof(IsFilterValorant))]
    private string _gameFilter = MainViewModel.GameFilterAll;

    [ObservableProperty]
    private AccountItemViewModel? _spotlightAccount;

    [ObservableProperty]
    private AccountItemViewModel? _selectedAccount;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    [ObservableProperty]
    private bool _isSpotlightMode;

    public ObservableCollection<AccountItemViewModel> OtherAccounts { get; } = [];

    public bool HasAnyAccounts => _mainViewModel.AllAccounts.Count > 0;
    public bool HasRankRefreshAccounts => _mainViewModel.HasRankRefreshAccounts;
    public bool HasSpotlightAccount => SpotlightAccount is not null;
    public bool HasOtherAccounts => OtherAccounts.Count > 0;
    public bool IsEmptyNoAccounts => !HasAnyAccounts;
    public bool IsEmptyFiltered => HasAnyAccounts && !HasSpotlightAccount && !HasOtherAccounts;
    public bool HasSearchQuery => !string.IsNullOrEmpty(SearchQuery);
    public bool HasToastMessage => !string.IsNullOrWhiteSpace(ToastMessage);
    public bool IsStreamerModeEnabled => _mainViewModel.IsStreamerModeEnabled;

    public bool IsFilterAll => string.Equals(GameFilter, MainViewModel.GameFilterAll, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterLeague => string.Equals(GameFilter, MainViewModel.GameFilterLeague, StringComparison.OrdinalIgnoreCase);
    public bool IsFilterValorant => string.Equals(GameFilter, MainViewModel.GameFilterValorant, StringComparison.OrdinalIgnoreCase);

    public string OtherAccountsCountText => OtherAccounts.Count switch
    {
        0 => _localization.GetString("LabelAccountCountZero"),
        1 => _localization.GetString("LabelAccountCountOne"),
        _ => _localization.GetString("LabelAccountCountMany", OtherAccounts.Count)
    };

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
        _mainViewModel.PropertyChanged += OnMainPropertyChanged;
        _localization.LanguageChanged += OnLanguageChanged;

        RefreshFromMain();
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchQuery));
        RefreshFromMain();
    }

    partial void OnGameFilterChanged(string value)
    {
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
        OnPropertyChanged(nameof(IsEmptyFiltered));
    }

    partial void OnToastMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasToastMessage));

    public void RefreshFromMain()
    {
        var all = _mainViewModel.AllAccounts;
        var primary = all.FirstOrDefault(a => a.IsLiveConnected)
            ?? all.FirstOrDefault(a => a.IsLastUsed)
            ?? all.FirstOrDefault();

        var query = SearchQuery.Trim();
        var activeFilter = MainViewModel.NormalizeGameFilter(GameFilter);

        SpotlightAccount = primary is not null && primary.Matches(query) && primary.MatchesGameFilter(activeFilter)
            ? primary
            : null;

        var others = all
            .Where(item => item != primary && item.Matches(query) && item.MatchesGameFilter(activeFilter))
            .OrderByDescending(item => item.IsFavorite)
            .ToList();

        if (OtherAccounts.Count != others.Count || !OtherAccounts.SequenceEqual(others))
        {
            OtherAccounts.Clear();
            foreach (var item in others)
            {
                OtherAccounts.Add(item);
            }
        }

        EnsureValidSelection();

        OnPropertyChanged(nameof(HasAnyAccounts));
        OnPropertyChanged(nameof(HasRankRefreshAccounts));
        OnPropertyChanged(nameof(HasSpotlightAccount));
        OnPropertyChanged(nameof(HasOtherAccounts));
        OnPropertyChanged(nameof(IsEmptyNoAccounts));
        OnPropertyChanged(nameof(IsEmptyFiltered));
        OnPropertyChanged(nameof(OtherAccountsCountText));
        OnPropertyChanged(nameof(IsStreamerModeEnabled));
    }

    public IReadOnlyList<AccountItemViewModel> GetVisibleAccounts()
    {
        var list = new List<AccountItemViewModel>(OtherAccounts.Count + 1);
        if (SpotlightAccount is not null)
        {
            list.Add(SpotlightAccount);
        }

        list.AddRange(OtherAccounts);
        return list;
    }

    public void MoveSelection(int delta)
    {
        var visible = GetVisibleAccounts();
        if (visible.Count == 0)
        {
            SelectedAccount = null;
            return;
        }

        var currentIndex = -1;
        if (SelectedAccount is not null)
        {
            for (var i = 0; i < visible.Count; i++)
            {
                if (ReferenceEquals(visible[i], SelectedAccount) || visible[i].Id == SelectedAccount.Id)
                {
                    currentIndex = i;
                    break;
                }
            }
        }

        var nextIndex = currentIndex < 0
            ? (delta >= 0 ? 0 : visible.Count - 1)
            : Math.Clamp(currentIndex + delta, 0, visible.Count - 1);

        SelectedAccount = visible[nextIndex];
    }

    public void EnsureValidSelection()
    {
        var visible = GetVisibleAccounts();
        if (visible.Count == 0)
        {
            SelectedAccount = null;
            return;
        }

        if (SelectedAccount is not null)
        {
            var match = visible.FirstOrDefault(a => ReferenceEquals(a, SelectedAccount) || a.Id == SelectedAccount.Id);
            if (match is not null)
            {
                SelectedAccount = match;
                return;
            }
        }

        SelectedAccount = visible[0];
    }

    [RelayCommand]
    private void SetGameFilter(string? filter)
    {
        GameFilter = MainViewModel.NormalizeGameFilter(filter);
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

        var msg = IsStreamerModeEnabled
            ? _localization.GetString("StatusRiotIdCopiedMasked")
            : _localization.GetString("StatusRiotIdCopied", account.RiotId);
        ShowToast(msg);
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

    private void OnMainAccountsChanged(object? sender, EventArgs e) => RefreshFromMain();

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsStreamerModeEnabled))
        {
            if (IsStreamerModeEnabled) ToastMessage = string.Empty;
            OnPropertyChanged(nameof(IsStreamerModeEnabled));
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
        _mainViewModel.PropertyChanged -= OnMainPropertyChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
    }
}
