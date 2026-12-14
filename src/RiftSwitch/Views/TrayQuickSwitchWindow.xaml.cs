using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Services;
using RiftSwitch.ViewModels;
using WpfButton = System.Windows.Controls.Button;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace RiftSwitch.Views;

public partial class TrayQuickSwitchWindow : Window
{
    private readonly TrayQuickSwitchViewModel _viewModel;
    private readonly Func<bool> _isGameRunning;
    private readonly bool _enableAutoHide;
    private readonly DispatcherTimer _gameWatchTimer;

    private bool _allowRealClose;
    private bool _positionedInteractive;
    private bool _isCenteredMode;
    private DateTimeOffset _lastDeactivatedUtc = DateTimeOffset.MinValue;

    public event EventHandler? OpenDashboardRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? QuitRequested;
    public event EventHandler<Guid>? SwitchAccountRequested;
    public event EventHandler<(Guid AccountId, RiotGame? GameOverride)>? SwitchAccountGameRequested;

    public TrayQuickSwitchViewModel ViewModel => _viewModel;

    public TrayQuickSwitchWindow(
        MainViewModel mainViewModel,
        LocalizationService localization,
        Func<bool>? isGameRunning = null,
        bool enableAutoHide = true)
    {
        InitializeComponent();

        _viewModel = new TrayQuickSwitchViewModel(mainViewModel, localization);
        _isGameRunning = isGameRunning ?? (() => false);
        _enableAutoHide = enableAutoHide;

        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        _gameWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _gameWatchTimer.Tick += (_, _) =>
        {
            if (TrayQuickSwitchViewModel.ShouldAutoClose(IsVisible, _isGameRunning()))
            {
                HidePopover();
            }
        };

        SizeChanged += (_, _) =>
        {
            if (_positionedInteractive && IsVisible)
            {
                PositionCurrentWindow();
            }
        };
    }

    public bool ShowOrToggle()
    {
        if (!TrayQuickSwitchViewModel.ShouldAllowOpen(_isGameRunning()))
        {
            HidePopover();
            return false;
        }

        if (IsVisible)
        {
            HidePopover();
            return true;
        }

        if ((DateTimeOffset.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250)
        {
            return true;
        }

        _isCenteredMode = false;
        _viewModel.IsSpotlightMode = false;
        _positionedInteractive = true;
        _viewModel.RefreshFromMain();

        Show();
        UpdateLayout();
        PositionCurrentWindow();
        Activate();
        Focus();

        if (_enableAutoHide)
        {
            _gameWatchTimer.Start();
        }

        return true;
    }

    public bool ShowCenteredForHotkey()
    {
        if (!TrayQuickSwitchViewModel.ShouldAllowOpen(_isGameRunning()))
        {
            HidePopover();
            return false;
        }

        if (IsVisible && _isCenteredMode)
        {
            HidePopover();
            return true;
        }

        _isCenteredMode = true;
        _viewModel.IsSpotlightMode = true;
        _positionedInteractive = true;
        _viewModel.IsSearchOpen = true;
        _viewModel.RefreshFromMain();
        _viewModel.EnsureValidSelection();

        Show();
        UpdateLayout();
        PositionCurrentWindow();

        var hwnd = new WindowInteropHelper(this).Handle;
        Win32InputHelper.BringWindowToFront(hwnd);
        Activate();
        Focus();

        Dispatcher.BeginInvoke(() =>
        {
            QuickSearchBox.Focus();
            QuickSearchBox.SelectAll();
        }, DispatcherPriority.Input);

        if (_enableAutoHide)
        {
            _gameWatchTimer.Start();
        }

        return true;
    }

    public void HidePopover()
    {
        _gameWatchTimer.Stop();
        _positionedInteractive = false;
        _isCenteredMode = false;
        _viewModel.IsSpotlightMode = false;
        _viewModel.IsSearchOpen = false;
        if (IsVisible)
        {
            Hide();
        }
    }

    public void ForceCloseForQuit()
    {
        _gameWatchTimer.Stop();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _allowRealClose = true;
        _viewModel.Dispose();
        Close();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrayQuickSwitchViewModel.IsSearchOpen) && _viewModel.IsSearchOpen && IsVisible)
        {
            Dispatcher.BeginInvoke(() => QuickSearchBox.Focus());
        }
        else if (e.PropertyName == nameof(TrayQuickSwitchViewModel.SelectedAccount) &&
                 _viewModel.SelectedAccount is { } selected &&
                 _viewModel.OtherAccounts.Contains(selected))
        {
            OtherAccountsListBox.ScrollIntoView(selected);
        }
    }

    private void PositionCurrentWindow()
    {
        if (_isCenteredMode)
        {
            Win32InputHelper.PositionWindowCenteredOnActiveMonitor(this);
        }
        else
        {
            PositionBottomRight();
        }
    }

    private void PositionBottomRight()
    {
        Win32InputHelper.PositionPopoverNearTrayMonitor(this);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_enableAutoHide && IsVisible)
        {
            _lastDeactivatedUtc = DateTimeOffset.UtcNow;
            HidePopover();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            HidePopover();
            return;
        }

        _gameWatchTimer.Stop();
        _viewModel.Dispose();
        base.OnClosing(e);
    }

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Up:
                _viewModel.MoveSelection(-1);
                e.Handled = true;
                return;

            case Key.Down:
                _viewModel.MoveSelection(1);
                e.Handled = true;
                return;

            case Key.Enter:
                if (_viewModel.SelectedAccount is { } selected)
                {
                    var gameOverride = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
                        ? selected.SecondaryGame
                        : null;
                    DispatchSwitch(selected.Id, gameOverride);
                    e.Handled = true;
                }
                return;

            case Key.Escape when Keyboard.Modifiers == ModifierKeys.None:
                if (_isCenteredMode && _viewModel.HasSearchQuery)
                {
                    _viewModel.ClearSearchCommand.Execute(null);
                }
                else if (!_isCenteredMode && _viewModel.IsSearchOpen)
                {
                    _viewModel.IsSearchOpen = false;
                }
                else
                {
                    HidePopover();
                }
                e.Handled = true;
                return;
        }
    }

    private void DispatchSwitch(Guid accountId, RiotGame? gameOverride = null)
    {
        HidePopover();
        if (SwitchAccountGameRequested is not null)
        {
            SwitchAccountGameRequested.Invoke(this, (accountId, gameOverride));
        }
        else
        {
            SwitchAccountRequested?.Invoke(this, accountId);
        }
    }

    private void CopySpotlightRiotId_Click(object sender, RoutedEventArgs e) =>
        _viewModel.CopyRiotId(_viewModel.SpotlightAccount);

    private void SwitchSpotlight_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SpotlightAccount is { } spotlight)
        {
            DispatchSwitch(spotlight.Id, spotlight.DefaultGame);
        }
    }

    private void SwitchSpotlightSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SpotlightAccount is { SecondaryGame: { } sec } spotlight)
        {
            DispatchSwitch(spotlight.Id, sec);
        }
    }

    private void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton { Tag: AccountItemViewModel account })
        {
            DispatchSwitch(account.Id, account.DefaultGame);
        }
    }

    private void SwitchAccountSecondary_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton { Tag: AccountItemViewModel { SecondaryGame: { } sec } account })
        {
            DispatchSwitch(account.Id, sec);
        }
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e)
    {
        HidePopover();
        OpenDashboardRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) =>
        RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        HidePopover();
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Quit_Click(object sender, RoutedEventArgs e)
    {
        HidePopover();
        QuitRequested?.Invoke(this, EventArgs.Empty);
    }
}
