using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RiftSwitch.Converters;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfContextMenu = System.Windows.Controls.ContextMenu;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;

namespace RiftSwitch.Views;

public partial class MainWindow : Window
{
    private const double DefaultWindowWidth = 840;
    private const double DefaultWindowHeight = 680;
    private static readonly WpfBrush DangerMenuBrush = FrozenBrushPalette.Freeze("#F87171");

    private readonly MainViewModel _viewModel;
    private readonly LocalizationService _localization;
    private readonly ISecretProtector _protector;
    private readonly IconCacheService _iconCache;
    private readonly SettingsStore _settingsStore;
    private readonly ITrayIconService _tray;
    private readonly AppUpdateService? _updateService;
    private readonly LeagueSettingsSyncService? _leagueSettingsSync;
    private readonly GlobalHotkeyService? _hotkeyService;
    private readonly AppPaths? _paths;
    private readonly RiotClientAutomationService? _automation;
    private readonly LcuClientService? _lcuClient;
    private readonly DispatcherTimer _sizeSaveTimer;

    private bool _allowRealClose;
    private bool _hasShownOnce;
    private bool _sizeDirty;
    private bool _isModalOpen;
    private WpfPoint? _dragStartPoint;

    public MainWindow(
        MainViewModel viewModel,
        LocalizationService localization,
        ISecretProtector protector,
        IconCacheService iconCache,
        SettingsStore settingsStore,
        ITrayIconService tray,
        AppUpdateService? updateService = null,
        LeagueSettingsSyncService? leagueSettingsSync = null,
        GlobalHotkeyService? hotkeyService = null,
        AppPaths? paths = null,
        RiotClientAutomationService? automation = null,
        LcuClientService? lcuClient = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _localization = localization;
        _protector = protector;
        _iconCache = iconCache;
        _settingsStore = settingsStore;
        _tray = tray;
        _updateService = updateService;
        _leagueSettingsSync = leagueSettingsSync;
        _hotkeyService = hotkeyService;
        _paths = paths;
        _automation = automation;
        _lcuClient = lcuClient;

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

    private bool ConfirmDuplicateBeforeSave(AccountRecord candidate, Window dialogOwner)
    {
        var dup = _viewModel.FindDuplicates(candidate);
        if (!dup.HasDuplicates)
        {
            return true;
        }

        var details = new List<string>();
        if (dup.UsernameMatches.Count > 0)
        {
            var fieldName = _localization.GetString("FieldUsername").TrimEnd('*', ' ');
            details.Add($"{fieldName} ({dup.UsernameMatches[0].AliasDisplay})");
        }

        if (dup.RiotIdMatches.Count > 0)
        {
            details.Add($"Riot ID ({dup.RiotIdMatches[0].AliasDisplay})");
        }

        return ConfirmDialogWindow.Show(
            dialogOwner,
            _localization.GetString("ConfirmDuplicateTitle"),
            _localization.GetString("ConfirmDuplicateMessage", string.Join(" · ", details)),
            _localization.GetString("ConfirmDuplicateSaveAnyway"),
            _localization.GetString("BtnCancel"),
            isDanger: false);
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

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.H)
        {
            _viewModel.ToggleStreamerModeCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Alt)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.Up or Key.Down &&
                _viewModel.IsCustomSort &&
                GetFocusedAccountItem() is { } focusedAccount)
            {
                if (key == Key.Up)
                {
                    _viewModel.MoveUpCommand.Execute(focusedAccount);
                }
                else
                {
                    _viewModel.MoveDownCommand.Execute(focusedAccount);
                }

                e.Handled = true;
                return;
            }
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
                    _ = OpenEditorAsync();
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
            else if (_viewModel.HasActiveTagFilter)
            {
                _viewModel.ClearTagFilterCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private static AccountItemViewModel? GetFocusedAccountItem() =>
        Keyboard.FocusedElement is FrameworkElement { DataContext: AccountItemViewModel vm } ? vm : null;

    #region Drag and Drop Reordering

    private void AccountsListBox_PreviewMouseLeftButtonDown(object sender, WpfMouseButtonEventArgs e)
    {
        if (!_viewModel.IsCustomSort || IsInteractiveControl(e.OriginalSource as DependencyObject))
        {
            _dragStartPoint = null;
            return;
        }

        _dragStartPoint = e.GetPosition(AccountsListBox);
    }

    private void AccountsListBox_PreviewMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (_dragStartPoint is not { } start ||
            e.LeftButton != MouseButtonState.Pressed ||
            !_viewModel.IsCustomSort)
        {
            return;
        }

        var current = e.GetPosition(AccountsListBox);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragStartPoint = null;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: AccountItemViewModel source })
        {
            DragDrop.DoDragDrop(AccountsListBox, source, DragDropEffects.Move);
        }
    }

    private void AccountsListBox_DragOver(object sender, WpfDragEventArgs e)
    {
        if (!_viewModel.IsCustomSort ||
            e.Data.GetData(typeof(AccountItemViewModel)) is not AccountItemViewModel source ||
            FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { DataContext: AccountItemViewModel target } ||
            ReferenceEquals(source, target) ||
            source.IsFavorite != target.IsFavorite)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private async void AccountsListBox_Drop(object sender, WpfDragEventArgs e)
    {
        if (!_viewModel.IsCustomSort ||
            e.Data.GetData(typeof(AccountItemViewModel)) is not AccountItemViewModel source ||
            FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { DataContext: AccountItemViewModel target })
        {
            return;
        }

        await _viewModel.ReorderAccountAsync(source, target);
    }

    private static bool IsInteractiveControl(DependencyObject? source) =>
        FindAncestor<ButtonBase>(source) is not null ||
        FindAncestor<TextBoxBase>(source) is not null ||
        FindAncestor<Thumb>(source) is not null;

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    #endregion

    #region Overflow & Row Context Menu

    private void MoreAccountActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton { Tag: AccountItemViewModel item } button)
        {
            return;
        }

        var menu = new WpfContextMenu();
        if (TryFindResource("DarkContextMenuStyle") is Style menuStyle)
        {
            menu.Style = menuStyle;
        }

        PopulateAccountContextMenu(menu, item);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void AccountRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Border { Tag: AccountItemViewModel item, ContextMenu: { } menu })
        {
            return;
        }

        PopulateAccountContextMenu(menu, item);
    }

    private void PopulateAccountContextMenu(WpfContextMenu menu, AccountItemViewModel item)
    {
        menu.Items.Clear();
        var itemStyle = TryFindResource("DarkContextMenuItemStyle") as Style;
        var sepStyle = TryFindResource("DarkContextMenuSeparatorStyle") as Style;

        if (item.IsMultiGame)
        {
            menu.Items.Add(CreateMenuItem(
                _localization.GetString("MenuCreateShortcutLeague"),
                itemStyle,
                () => _viewModel.CreateDesktopShortcut(item, RiotGame.LeagueOfLegends)));
            menu.Items.Add(CreateMenuItem(
                _localization.GetString("MenuCreateShortcutValorant"),
                itemStyle,
                () => _viewModel.CreateDesktopShortcut(item, RiotGame.Valorant)));
        }
        else
        {
            menu.Items.Add(CreateMenuItem(
                _localization.GetString("MenuCreateShortcut"),
                itemStyle,
                () => _viewModel.CreateDesktopShortcut(item, item.DefaultGame)));
        }

        if (item.HasLeague)
        {
            var mainKey = item.IsLeagueMain ? "MenuUnsetLeagueMain" : "MenuSetLeagueMain";
            menu.Items.Add(CreateMenuItem(
                _localization.GetString(mainKey),
                itemStyle,
                () => _ = _viewModel.SetLeagueMainCommand.ExecuteAsync(item)));
        }

        if (item.HasOpGgProfile)
        {
            if (item.IsMultiGame)
            {
                menu.Items.Add(CreateMenuItem(
                    _localization.GetString("MenuOpenOpGgLeague"),
                    itemStyle,
                    () => _viewModel.OpenOpGgForGame(item, RiotGame.LeagueOfLegends)));
                menu.Items.Add(CreateMenuItem(
                    _localization.GetString("MenuOpenOpGgValorant"),
                    itemStyle,
                    () => _viewModel.OpenOpGgForGame(item, RiotGame.Valorant)));
            }
            else
            {
                menu.Items.Add(CreateMenuItem(
                    _localization.GetString("TooltipOpenOpGg"),
                    itemStyle,
                    () => _viewModel.OpenOpGgCommand.Execute(item)));
            }
        }

        menu.Items.Add(new Separator { Style = sepStyle });

        var deleteItem = CreateMenuItem(
            _localization.GetString("BtnDelete"),
            itemStyle,
            () => _ = _viewModel.DeleteAccountCommand.ExecuteAsync(item));
        deleteItem.Foreground = DangerMenuBrush;
        menu.Items.Add(deleteItem);
    }

    private static MenuItem CreateMenuItem(string header, Style? style, Action onClick)
    {
        var mi = new MenuItem { Header = header, Style = style };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    #endregion

    private async void AddAccount_Click(object sender, RoutedEventArgs e) => await OpenEditorAsync();

    private async void EditAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton { Tag: AccountItemViewModel item })
        {
            await OpenEditorAsync(item.Id);
        }
    }

    private async Task OpenEditorAsync(Guid? accountId = null)
    {
        if (_isModalOpen) return;

        _isModalOpen = true;
        try
        {
            var existing = accountId is { } id ? await _viewModel.GetAccountForEditingAsync(id) : null;
            if (accountId.HasValue && existing is null) return;

            Func<CancellationToken, Task<ActiveSessionPrefill?>>? sessionProbe = _automation is not null
                ? _viewModel.ProbeActiveSessionForEditorAsync
                : null;

            var editorVm = new AccountEditorViewModel(
                _localization,
                _protector,
                existing,
                sessionProbe,
                _viewModel.IsStreamerModeEnabled);
            var dlg = new AccountEditorWindow(editorVm, ConfirmDuplicateBeforeSave) { Owner = this };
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

    private async void BulkImport_Click(object sender, RoutedEventArgs e) => await OpenBulkImportAsync(this);

    private async Task OpenBulkImportAsync(Window owner)
    {
        if (_isModalOpen && ReferenceEquals(owner, this))
        {
            return;
        }

        var wasModal = _isModalOpen;
        _isModalOpen = true;
        try
        {
            var records = _viewModel.AllAccounts.Select(a => a.Record).ToList();
            var bulkVm = new BulkImportViewModel(_localization, records);
            var dlg = new BulkImportWindow(bulkVm) { Owner = owner };
            if (dlg.ShowDialog() == true)
            {
                await _viewModel.ApplyBulkImportAsync(
                    bulkVm.ParsedRows,
                    bulkVm.EnableLeague,
                    bulkVm.EnableValorant,
                    bulkVm.DefaultGame,
                    bulkVm.SelectedRegion.Region,
                    bulkVm.BatchTag,
                    bulkVm.DuplicatePolicy,
                    bulkVm.LoadedFilePath);
            }
        }
        finally
        {
            _isModalOpen = wasModal;
        }
    }

    private void OpenExportBackup(Window owner, SettingsViewModel? settingsVm = null)
    {
        var passwordDlg = new BackupPasswordDialog(BackupDialogMode.Export) { Owner = owner };
        if (passwordDlg.ShowDialog() != true)
        {
            return;
        }

        var saveDlg = new SaveFileDialog
        {
            Filter = "RiftSwitch Encrypted Backup (*.riftswitch)|*.riftswitch",
            FileName = $"RiftSwitch-backup-{DateTime.Now:yyyyMMdd}.riftswitch"
        };
        if (saveDlg.ShowDialog(owner) != true)
        {
            return;
        }

        if (settingsVm is not null)
        {
            settingsVm.FeedbackMessage = string.Empty;
        }

        var accounts = _viewModel.AllAccounts.Select(a => a.Record).ToList();
        try
        {
            var settingsPayload = passwordDlg.IncludeOrRestoreSettings ? _viewModel.Settings : null;
            EncryptedBackupService.ExportToFile(
                saveDlg.FileName,
                accounts,
                settingsPayload,
                passwordDlg.MasterPassword,
                _protector);

            var msg = _localization.GetString("StatusBackupExported", Path.GetFileName(saveDlg.FileName));
            if (settingsVm is not null)
            {
                settingsVm.FeedbackMessage = msg;
            }
        }
        catch (UnreadableBackupSecretException ex)
        {
            var message = ex.AccountId switch
            {
                null => _localization.GetString("ErrBackupApiKeyUnavailable"),
                _ when _viewModel.IsStreamerModeEnabled => _localization.GetString("ErrBackupPasswordPrivate"),
                Guid id => _localization.GetString("ErrBackupPasswordUnavailable", accounts.First(a => a.Id == id).Alias)
            };
            MessageBox.Show(owner, message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception)
        {
            MessageBox.Show(owner, _localization.GetString("ErrBackupExportFailed"), Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task OpenImportBackupAsync(SettingsWindow owner, SettingsViewModel settingsVm)
    {
        var openDlg = new OpenFileDialog
        {
            Filter = "RiftSwitch Encrypted Backup (*.riftswitch)|*.riftswitch|All files (*.*)|*.*"
        };
        if (openDlg.ShowDialog(owner) != true)
        {
            return;
        }

        var passwordDlg = new BackupPasswordDialog(BackupDialogMode.Import) { Owner = owner };
        if (passwordDlg.ShowDialog() != true)
        {
            return;
        }

        settingsVm.FeedbackMessage = string.Empty;
        try
        {
            var summary = await owner.RunBackupImportAsync(async () =>
            {
                var json = await File.ReadAllTextAsync(openDlg.FileName);
                var bundle = EncryptedBackupService.ImportFromJson(json, passwordDlg.MasterPassword, _protector);
                return await _viewModel.ImportEncryptedBackupAsync(
                    bundle,
                    passwordDlg.ImportMode,
                    passwordDlg.IncludeOrRestoreSettings);
            });

            if (!summary.SettingsRestored)
            {
                settingsVm.FeedbackMessage = _viewModel.StatusMessage;
            }
        }
        catch (InvalidBackupPasswordException)
        {
            MessageBox.Show(
                owner,
                _localization.GetString("ErrBackupWrongPassword"),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (InvalidBackupFormatException)
        {
            MessageBox.Show(
                owner,
                _localization.GetString("ErrBackupInvalidFormat"),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception)
        {
            MessageBox.Show(owner, _localization.GetString("ErrBackupImportFailed"), Title, MessageBoxButton.OK, MessageBoxImage.Error);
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

        var records = _viewModel.AllAccounts.Select(a => a.Record).ToList();
        var settingsVm = new SettingsViewModel(
            _viewModel.Settings,
            _localization,
            _protector,
            _iconCache,
            _updateService,
            _leagueSettingsSync,
            _hotkeyService,
            _paths,
            records,
            _automation,
            _lcuClient,
            isStreamerModeEnabled: () => _viewModel.IsStreamerModeEnabled);

        SettingsWindow? dlg = null;
        // An accounts-only import can replace the selected Main while Settings stays open.
        void OnAccountsChanged(object? _, EventArgs __) =>
            settingsVm.UpdateAccounts(_viewModel.AllAccounts.Select(a => a.Record).ToList());
        void OnCacheCleared(object? _, EventArgs __) => _viewModel.NotifyIconCacheCleared();
        async void OnBulkImportRequested(object? _, EventArgs __)
        {
            if (dlg is not null) await OpenBulkImportAsync(dlg);
        }
        void OnExportBackupRequested(object? _, EventArgs __)
        {
            if (dlg is not null) OpenExportBackup(dlg, settingsVm);
        }
        async void OnImportBackupRequested(object? _, EventArgs __)
        {
            if (dlg is not null) await OpenImportBackupAsync(dlg, settingsVm);
        }

        _viewModel.AccountsChanged += OnAccountsChanged;
        settingsVm.CacheCleared += OnCacheCleared;
        settingsVm.BulkImportRequested += OnBulkImportRequested;
        settingsVm.ExportBackupRequested += OnExportBackupRequested;
        settingsVm.ImportBackupRequested += OnImportBackupRequested;

        try
        {
            dlg = new SettingsWindow(settingsVm) { Owner = this };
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
            _viewModel.AccountsChanged -= OnAccountsChanged;
            settingsVm.CacheCleared -= OnCacheCleared;
            settingsVm.BulkImportRequested -= OnBulkImportRequested;
            settingsVm.ExportBackupRequested -= OnExportBackupRequested;
            settingsVm.ImportBackupRequested -= OnImportBackupRequested;
            _isModalOpen = false;
        }
    }
}
