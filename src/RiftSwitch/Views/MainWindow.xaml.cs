using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using WpfButton = System.Windows.Controls.Button;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace RiftSwitch.Views;

public partial class MainWindow : Window
{
    private const double DefaultWindowWidth = 840;
    private const double DefaultWindowHeight = 680;

    private readonly MainViewModel _viewModel;
    private readonly LocalizationService _localization;
    private readonly ISecretProtector _protector;
    private readonly IconCacheService _iconCache;
    private readonly SettingsStore _settingsStore;
    private readonly ITrayIconService _tray;
    private readonly AppUpdateService? _updateService;
    private readonly DispatcherTimer _sizeSaveTimer;

    private bool _allowRealClose;
    private bool _hasShownOnce;
    private bool _sizeDirty;
    private bool _isModalOpen;

    public MainWindow(
        MainViewModel viewModel,
        LocalizationService localization,
        ISecretProtector protector,
        IconCacheService iconCache,
        SettingsStore settingsStore,
        ITrayIconService tray,
        AppUpdateService? updateService = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _localization = localization;
        _protector = protector;
        _iconCache = iconCache;
        _settingsStore = settingsStore;
        _tray = tray;
        _updateService = updateService;

        _sizeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _sizeSaveTimer.Tick += SizeSaveTimer_Tick;

        DataContext = viewModel;
        RestoreWindowSize(viewModel.Settings);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.ConfirmDialogAsync = ShowConfirmDialog;

        SourceInitialized += (_, _) => Win32InputHelper.EnableDarkTitleBar(this);
        Loaded += (_, _) => _hasShownOnce = true;
        SizeChanged += OnWindowSizeChanged;
    }

    public void ForceCloseForQuit()
    {
        _allowRealClose = true;
        Close();
    }

    public void FlushPendingWindowSizeSync()
    {
        _sizeSaveTimer.Stop();
        if (TryCaptureCurrentWindowSizeToSettings())
        {
            _sizeDirty = true;
        }

        if (_sizeDirty)
        {
            _sizeDirty = false;
            try
            {
                var snapshot = _viewModel.Settings.Clone();
                Task.Run(() => _settingsStore.SaveAsync(snapshot)).GetAwaiter().GetResult();
            }
            catch
            {
                // Ignore shutdown settings persistence errors.
            }
        }
    }

    public void RestoreFromTray()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void OpenSettingsFromTray()
    {
        RestoreFromTray();
        _ = OpenSettingsAsync();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        _sizeSaveTimer.Stop();
        if (TryCaptureCurrentWindowSizeToSettings())
        {
            _sizeDirty = true;
        }

        if (!_allowRealClose)
        {
            e.Cancel = true;
            Hide();

            var showBalloon = false;
            var needsSave = _sizeDirty;
            if (!_viewModel.Settings.TrayBalloonShown)
            {
                _viewModel.Settings.TrayBalloonShown = true;
                showBalloon = true;
                needsSave = true;
            }

            if (needsSave)
            {
                _sizeDirty = false;
                await PersistSettingsSafeAsync();
            }

            if (showBalloon)
            {
                _tray.ShowMinimizedBalloon();
            }

            return;
        }

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        if (_sizeDirty)
        {
            _sizeDirty = false;
            try
            {
                var snapshot = _viewModel.Settings.Clone();
                Task.Run(() => _settingsStore.SaveAsync(snapshot)).GetAwaiter().GetResult();
            }
            catch
            {
                // Ignore shutdown settings persistence errors.
            }
        }

        base.OnClosing(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Settings) && !_hasShownOnce)
        {
            RestoreWindowSize(_viewModel.Settings);
        }
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_hasShownOnce || !IsVisible)
        {
            return;
        }

        if (TryCaptureCurrentWindowSizeToSettings())
        {
            _sizeDirty = true;
            _sizeSaveTimer.Stop();
            _sizeSaveTimer.Start();
        }
    }

    private async void SizeSaveTimer_Tick(object? sender, EventArgs e)
    {
        _sizeSaveTimer.Stop();
        if (!_sizeDirty)
        {
            return;
        }

        _sizeDirty = false;
        await PersistSettingsSafeAsync();
    }

    private void RestoreWindowSize(AppSettings settings)
    {
        var workArea = SystemParameters.WorkArea;
        var maxWidth = workArea.Width > 0 ? Math.Max(MinWidth, workArea.Width) : 1920;
        var maxHeight = workArea.Height > 0 ? Math.Max(MinHeight, workArea.Height) : 1080;

        var targetWidth = double.IsFinite(settings.WindowWidth) && settings.WindowWidth > 0
            ? settings.WindowWidth
            : DefaultWindowWidth;
        var targetHeight = double.IsFinite(settings.WindowHeight) && settings.WindowHeight > 0
            ? settings.WindowHeight
            : DefaultWindowHeight;

        Width = Math.Clamp(targetWidth, MinWidth, maxWidth);
        Height = Math.Clamp(targetHeight, MinHeight, maxHeight);
    }

    private bool TryCaptureCurrentWindowSizeToSettings()
    {
        double width;
        double height;
        if (WindowState == WindowState.Normal)
        {
            width = ActualWidth > 0 ? ActualWidth : Width;
            height = ActualHeight > 0 ? ActualHeight : Height;
        }
        else if (RestoreBounds != Rect.Empty && RestoreBounds.Width > 0 && RestoreBounds.Height > 0)
        {
            width = RestoreBounds.Width;
            height = RestoreBounds.Height;
        }
        else
        {
            return false;
        }

        if (!double.IsFinite(width) || !double.IsFinite(height) || width < MinWidth || height < MinHeight)
        {
            return false;
        }

        var roundedW = Math.Round(width);
        var roundedH = Math.Round(height);
        if (Math.Abs(_viewModel.Settings.WindowWidth - roundedW) < 0.5 &&
            Math.Abs(_viewModel.Settings.WindowHeight - roundedH) < 0.5)
        {
            return false;
        }

        _viewModel.Settings.WindowWidth = roundedW;
        _viewModel.Settings.WindowHeight = roundedH;
        return true;
    }

    private async Task PersistSettingsSafeAsync()
    {
        try
        {
            await _settingsStore.SaveAsync(_viewModel.Settings);
        }
        catch
        {
            // Ignore transient settings persistence errors.
        }
    }

    private bool ShowConfirmDialog(string title, string message)
    {
        var isDelete = string.Equals(title, _localization.GetString("ConfirmDeleteTitle"), StringComparison.Ordinal);
        var isInGameAbort = string.Equals(title, _localization.GetString("ConfirmInGameTitle"), StringComparison.Ordinal);
        var isDanger = isDelete || isInGameAbort;

        var confirmText = isDelete ? _localization.GetString("BtnDelete") : null;
        var cancelText = isDelete ? _localization.GetString("BtnCancel") : null;
        var owner = IsVisible ? this : null;

        return ConfirmDialogWindow.Show(owner, title, message, confirmText, cancelText, isDanger);
    }

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!_viewModel.IsRefreshingAll && _viewModel.RefreshAllCommand.CanExecute(null))
            {
                _viewModel.RefreshAllCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.F:
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                    return;
                case Key.N:
                    _ = OpenAddAccountAsync();
                    e.Handled = true;
                    return;
                case Key.OemComma:
                    _ = OpenSettingsAsync();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (SortComboBox.IsDropDownOpen)
            {
                return;
            }

            if (_viewModel.HasSearchQuery)
            {
                _viewModel.ClearSearchCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        await OpenAddAccountAsync();
    }

    private async Task OpenAddAccountAsync()
    {
        if (_isModalOpen)
        {
            return;
        }

        _isModalOpen = true;
        try
        {
            var editorVm = new AccountEditorViewModel(_localization, _protector);
            var dlg = new AccountEditorWindow(editorVm) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.ResultRecord is not null)
            {
                await _viewModel.SaveAccountAsync(dlg.ResultRecord);
            }
        }
        finally
        {
            _isModalOpen = false;
        }
    }

    private async void EditAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_isModalOpen || sender is not WpfButton { Tag: AccountItemViewModel item })
        {
            return;
        }

        _isModalOpen = true;
        try
        {
            var editorVm = new AccountEditorViewModel(_localization, _protector, item.Record);
            var dlg = new AccountEditorWindow(editorVm) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.ResultRecord is not null)
            {
                await _viewModel.SaveAccountAsync(dlg.ResultRecord);
            }
        }
        finally
        {
            _isModalOpen = false;
        }
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        await OpenSettingsAsync();
    }

    private async Task OpenSettingsAsync()
    {
        if (_isModalOpen)
        {
            return;
        }

        _isModalOpen = true;
        TryCaptureCurrentWindowSizeToSettings();

        var settingsVm = new SettingsViewModel(_viewModel.Settings, _localization, _protector, _iconCache, _updateService);
        void OnCacheCleared(object? _, EventArgs __) => _viewModel.NotifyIconCacheCleared();
        settingsVm.CacheCleared += OnCacheCleared;

        try
        {
            var dlg = new SettingsWindow(settingsVm) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.ResultSettings is not null)
            {
                await _viewModel.ApplySettingsAsync(dlg.ResultSettings);
            }

            if (settingsVm.LastUpdateCheckResult is not null)
            {
                _viewModel.ApplyUpdateResult(settingsVm.LastUpdateCheckResult);
            }
        }
        finally
        {
            settingsVm.CacheCleared -= OnCacheCleared;
            _isModalOpen = false;
        }
    }
}
