using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using RiftSwitch.Localization;
using RiftSwitch.ViewModels;
using WpfButton = System.Windows.Controls.Button;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace RiftSwitch.Views;

public partial class TrayQuickSwitchWindow : Window
{
    private readonly TrayQuickSwitchViewModel _viewModel;
    private readonly Func<bool> _isLeagueRunning;
    private readonly bool _enableAutoHide;
    private readonly DispatcherTimer _leagueWatchTimer;

    private bool _allowRealClose;
    private bool _positionedInteractive;
    private DateTimeOffset _lastDeactivatedUtc = DateTimeOffset.MinValue;

    public event EventHandler? OpenDashboardRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? QuitRequested;
    public event EventHandler<Guid>? SwitchAccountRequested;

    public TrayQuickSwitchViewModel ViewModel => _viewModel;

    public TrayQuickSwitchWindow(
        MainViewModel mainViewModel,
        LocalizationService localization,
        Func<bool>? isLeagueRunning = null,
        bool enableAutoHide = true)
    {
        InitializeComponent();

        _viewModel = new TrayQuickSwitchViewModel(mainViewModel, localization);
        _isLeagueRunning = isLeagueRunning ?? (() => false);
        _enableAutoHide = enableAutoHide;

        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        _leagueWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _leagueWatchTimer.Tick += (_, _) =>
        {
            if (TrayQuickSwitchViewModel.ShouldAutoClose(IsVisible, _isLeagueRunning()))
            {
                HidePopover();
            }
        };

        SizeChanged += (_, _) =>
        {
            if (_positionedInteractive && IsVisible)
            {
                PositionBottomRight();
            }
        };
    }

    public bool ShowOrToggle()
    {
        if (!TrayQuickSwitchViewModel.ShouldAllowOpen(_isLeagueRunning()))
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

        _positionedInteractive = true;
        _viewModel.RefreshFromMain();

        Show();
        UpdateLayout();
        PositionBottomRight();
        Activate();
        Focus();

        if (_enableAutoHide)
        {
            _leagueWatchTimer.Start();
        }

        return true;
    }

    public void HidePopover()
    {
        _leagueWatchTimer.Stop();
        _positionedInteractive = false;
        _viewModel.IsSearchOpen = false;
        if (IsVisible)
        {
            Hide();
        }
    }

    public void ForceCloseForQuit()
    {
        _leagueWatchTimer.Stop();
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
    }

    private void PositionBottomRight()
    {
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;

        Left = Math.Max(workArea.Left + 4, workArea.Right - width - 4);
        Top = Math.Max(workArea.Top + 4, workArea.Bottom - height - 4);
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

        _leagueWatchTimer.Stop();
        _viewModel.Dispose();
        base.OnClosing(e);
    }

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        if (_viewModel.IsSearchOpen)
        {
            _viewModel.IsSearchOpen = false;
        }
        else
        {
            HidePopover();
        }

        e.Handled = true;
    }

    private void CopySpotlightRiotId_Click(object sender, RoutedEventArgs e) =>
        _viewModel.CopyRiotId(_viewModel.SpotlightAccount);

    private void SwitchSpotlight_Click(object sender, RoutedEventArgs e)
    {
        var spotlight = _viewModel.SpotlightAccount;
        if (spotlight is null)
        {
            return;
        }

        HidePopover();
        SwitchAccountRequested?.Invoke(this, spotlight.Id);
    }

    private void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { Tag: AccountItemViewModel account })
        {
            return;
        }

        HidePopover();
        SwitchAccountRequested?.Invoke(this, account.Id);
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
