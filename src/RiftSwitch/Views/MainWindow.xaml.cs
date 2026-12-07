using System.ComponentModel;
using System.Windows;
using RiftSwitch.Localization;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using WpfButton = System.Windows.Controls.Button;
using WpfMessageBox = System.Windows.MessageBox;

namespace RiftSwitch.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly LocalizationService _localization;
    private readonly ISecretProtector _protector;
    private readonly IconCacheService _iconCache;
    private readonly SettingsStore _settingsStore;
    private readonly TrayIconService _tray;
    private bool _allowRealClose;

    public MainWindow(
        MainViewModel viewModel,
        LocalizationService localization,
        ISecretProtector protector,
        IconCacheService iconCache,
        SettingsStore settingsStore,
        TrayIconService tray)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _localization = localization;
        _protector = protector;
        _iconCache = iconCache;
        _settingsStore = settingsStore;
        _tray = tray;

        DataContext = viewModel;
        _viewModel.ConfirmDialogAsync = (title, message) =>
            WpfMessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

        SourceInitialized += (_, _) => Win32InputHelper.EnableDarkTitleBar(this);
    }

    public void ForceCloseForQuit()
    {
        _allowRealClose = true;
        Close();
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

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            Hide();

            if (!_viewModel.Settings.TrayBalloonShown)
            {
                _viewModel.Settings.TrayBalloonShown = true;
                await _settingsStore.SaveAsync(_viewModel.Settings);
                _tray.ShowMinimizedBalloon();
            }

            return;
        }

        base.OnClosing(e);
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        var editorVm = new AccountEditorViewModel(_localization, _protector);
        var dlg = new AccountEditorWindow(editorVm) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultRecord is not null)
        {
            await _viewModel.SaveAccountAsync(dlg.ResultRecord);
        }
    }

    private async void EditAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { Tag: AccountItemViewModel item })
        {
            return;
        }

        var editorVm = new AccountEditorViewModel(_localization, _protector, item.Record);
        var dlg = new AccountEditorWindow(editorVm) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultRecord is not null)
        {
            await _viewModel.SaveAccountAsync(dlg.ResultRecord);
        }
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var settingsVm = new SettingsViewModel(_viewModel.Settings, _localization, _protector, _iconCache);
        var dlg = new SettingsWindow(settingsVm) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultSettings is not null)
        {
            await _viewModel.ApplySettingsAsync(dlg.ResultSettings);
        }
    }
}
