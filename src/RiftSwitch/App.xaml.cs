using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using RiftSwitch.Views;

namespace RiftSwitch;

public partial class App : System.Windows.Application
{
    private const string MutexName = "RiftSwitch_SingleInstance_Mutex";
    private const string ShowEventName = "RiftSwitch_ShowMainWindow_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private RegisteredWaitHandle? _showWindowWaitHandle;
    private SingleInstanceIpcService? _ipcService;
    private GlobalHotkeyService? _hotkeyService;
    private LeagueSettingsSyncService? _leagueSettingsSync;

    private AppPaths? _paths;
    private AccountStore? _accountStore;
    private SettingsStore? _settingsStore;
    private ITrayIconService? _trayService;
    private TrayQuickSwitchWindow? _quickSwitchPopover;
    private AppUpdateService? _updateService;
    private OpGgRankProvider? _opGgProvider;
    private RiotApiRankProvider? _riotApiProvider;
    private IconCacheService? _iconCacheService;
    private LcuClientService? _lcuClient;
    private DispatcherTimer? _lcuTimer;
    private MainWindow? _mainWindow;
    private MainViewModel? _mainViewModel;
    private int _lcuTickInFlight;
    private int _lcuTickCounter;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (AppUpdateService.TryParseApplyUpdateArgs(e.Args, out var applyRequest))
        {
            var exitCode = AppUpdateService.ExecuteApplyUpdateHelper(applyRequest);
            Shutdown(exitCode);
            return;
        }

        _paths = AppPaths.FromArgs(e.Args);
        RegisterGlobalExceptionHandlers(_paths);

        try
        {
            await InitializeApplicationAsync(e.Args, _paths);
        }
        catch (Exception ex)
        {
            LogCrashSafe(_paths, "Fatal startup error", ex);
            MessageBox.Show(
                $"RiftSwitch encountered an unexpected error during startup:\n\n{ex.Message}",
                "RiftSwitch",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal static Mutex? TryCreatePrimaryMutex(string mutexName)
    {
        var mutex = new Mutex(true, mutexName, out var createdNew);
        if (createdNew) return mutex;

        // A secondary waiting for IPC must not keep the mutex alive across a primary restart.
        mutex.Dispose();
        return null;
    }

    private async Task InitializeApplicationAsync(string[] args, AppPaths paths)
    {
        var (mutexName, showEventName) = BuildInstanceSynchronizationNames(paths);
        var cliLaunch = CliLaunchHelper.TryParseLaunchArgs(args);

        _singleInstanceMutex = TryCreatePrimaryMutex(mutexName);
        if (_singleInstanceMutex is null)
        {
            var ipcCommand = cliLaunch is not null
                ? new IpcCommand("launch", cliLaunch.AccountTarget, cliLaunch.GameOverride?.ToString())
                : new IpcCommand("show");

            var sentIpc = await SingleInstanceIpcService.TrySendCommandAsync(paths, ipcCommand);
            if (!sentIpc && cliLaunch is null)
            {
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting(showEventName);
                    sentIpc = existingEvent.Set();
                }
                catch
                {
                    // Ignore if the existing instance is shutting down.
                }
            }

            if (!sentIpc && cliLaunch is not null)
            {
                var messages = new LocalizationService();
                messages.ApplyLanguage(null);
                MessageBox.Show(messages.GetString("LaunchNotConfirmed"), "RiftSwitch",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            Shutdown(sentIpc ? 0 : 1);
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);

        var startMinimized = args.Any(arg =>
            string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase)) || cliLaunch is not null;

        var protector = new DpapiSecretProtector();
        _accountStore = new AccountStore(paths);
        _settingsStore = new SettingsStore(paths);
        var localization = new LocalizationService();
        var automation = new RiotClientAutomationService(paths);
        _leagueSettingsSync = new LeagueSettingsSyncService(paths);
        _hotkeyService = new GlobalHotkeyService();

        _updateService = new AppUpdateService(paths);
        _updateService.CleanupAfterUpdate(args);

        var initialSettings = await _settingsStore.LoadAsync();
        if (initialSettings.AutoUpdateEnabled &&
            !paths.IsCustomDataDirectory &&
            AppUpdateService.IsRunningAsPortableSingleFileExe(Environment.ProcessPath) &&
            !automation.IsGameMatchRunning())
        {
            var staged = await _updateService.TryGetValidStagedUpdateAsync();
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (staged is not null &&
                AppUpdateService.CanWriteToDirectory(exeDir) &&
                _updateService.LaunchStagedUpdateHelper(staged, relaunch: true, minimized: startMinimized, customDataDir: null))
            {
                Shutdown();
                return;
            }
        }

        _opGgProvider = new OpGgRankProvider();
        _riotApiProvider = new RiotApiRankProvider();
        _iconCacheService = new IconCacheService(paths);
        var rankSync = new RankSyncService(_opGgProvider, _riotApiProvider, _iconCacheService, protector);
        _lcuClient = new LcuClientService();

        _trayService = new TrayIconService(localization);
        _mainViewModel = new MainViewModel(
            _accountStore,
            _settingsStore,
            protector,
            automation,
            rankSync,
            _lcuClient,
            localization,
            _trayService,
            _updateService,
            manageWindowsStartupRegistry: !paths.IsCustomDataDirectory,
            leagueSettingsSync: _leagueSettingsSync,
            hotkeyService: _hotkeyService,
            paths: paths);
        await _mainViewModel.InitializeAsync(initialSettings);

        _mainWindow = new MainWindow(
            _mainViewModel,
            localization,
            protector,
            _iconCacheService,
            _settingsStore,
            _trayService,
            _updateService,
            _leagueSettingsSync,
            _hotkeyService,
            paths,
            automation,
            _lcuClient);
        MainWindow = _mainWindow;

        _mainViewModel.RestartForUpdateRequested += (_, staged) => Dispatcher.Invoke(() =>
        {
            if (_updateService is not null &&
                _updateService.LaunchStagedUpdateHelper(
                    staged,
                    relaunch: true,
                    minimized: false,
                    customDataDir: paths.IsCustomDataDirectory ? paths.RootDirectory : null))
            {
                ShutdownApplication();
            }
        });

        _trayService.OpenRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            _quickSwitchPopover?.HidePopover();
            _mainWindow?.RestoreFromTray();
        });
        _trayService.QuickSwitchRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            var openedOrToggled = _quickSwitchPopover?.ShowOrToggle() ?? false;
            if (!openedOrToggled)
            {
                // Restore the dashboard so any switch goes through the game-close confirmation.
                _mainWindow?.RestoreFromTray();
            }
        });
        _trayService.RefreshRequested += (_, _) => Dispatcher.Invoke(() => _ = _mainViewModel.RefreshAllCommand.ExecuteAsync(null));
        _trayService.SwitchAccountRequested += (_, id) => Dispatcher.Invoke(() =>
        {
            _quickSwitchPopover?.HidePopover();
            _ = _mainViewModel.SwitchAccountByIdAsync(id);
        });
        _trayService.QuitRequested += (_, _) => Dispatcher.Invoke(ShutdownApplication);

        _quickSwitchPopover = new TrayQuickSwitchWindow(_mainViewModel, localization, () => automation.IsGameMatchRunning());
        _quickSwitchPopover.OpenDashboardRequested += (_, _) => _mainWindow?.RestoreFromTray();
        _quickSwitchPopover.OpenSettingsRequested += (_, _) => _mainWindow?.OpenSettingsFromTray();
        _quickSwitchPopover.RefreshRequested += (_, _) => _ = _mainViewModel.RefreshAllCommand.ExecuteAsync(null);
        _quickSwitchPopover.SwitchAccountRequested += (_, id) => _ = _mainViewModel.SwitchAccountByIdAsync(id);
        _quickSwitchPopover.SwitchAccountGameRequested += (_, req) => _ = _mainViewModel.SwitchAccountByIdAsync(req.AccountId, req.GameOverride);
        _quickSwitchPopover.QuitRequested += (_, _) => ShutdownApplication();

        _hotkeyService.HotkeyPressed += (_, _) => Dispatcher.Invoke(() =>
        {
            var openedOrToggled = _quickSwitchPopover?.ShowCenteredForHotkey() ?? false;
            if (!openedOrToggled)
            {
                _mainWindow?.RestoreFromTray();
            }
        });

        _mainViewModel.PropertyChanged += (_, propArgs) =>
        {
            if (propArgs.PropertyName == nameof(MainViewModel.IsSwitching) && _mainViewModel.IsSwitching)
            {
                Dispatcher.Invoke(() => _quickSwitchPopover?.HidePopover());
            }
        };

        SessionEnding += OnWindowsSessionEnding;
        _ = _hotkeyService.TryRegister(_mainViewModel.Settings.QuickSwitchHotkey, out _);

        // Publish activation only once account lookup and the window are ready.
        _showWindowWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _showWindowEvent,
            (_, _) => Dispatcher.Invoke(() => _mainWindow?.RestoreFromTray()),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _ipcService = new SingleInstanceIpcService();
        _ipcService.StartListening(paths, (cmd, token) => Dispatcher.Invoke(() =>
        {
            if (Dispatcher.HasShutdownStarted ||
                (_mainViewModel.IsSwitching && string.Equals(cmd.Action, "launch", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            // Confirm admission before a game-close prompt can block the handler.
            _ = Dispatcher.InvokeAsync(() => HandleIpcCommand(cmd));
            return true;
        }, DispatcherPriority.Normal, token));

        _lcuTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _lcuTimer.Tick += OnLcuTimerTickAsync;
        _lcuTimer.Start();

        if (!startMinimized)
        {
            _mainWindow.Show();
        }

        if (cliLaunch is not null)
        {
            var launched = await _mainViewModel.SwitchAccountByIdentifierAsync(cliLaunch.AccountTarget, cliLaunch.GameOverride);
            if (!launched)
            {
                _mainWindow.RestoreFromTray();
            }
        }

        if (_mainViewModel.Settings.AutoUpdateEnabled && !paths.IsCustomDataDirectory)
        {
            _ = RunStartupUpdateCheckAsync();
        }

        // A slow client or icon download must not delay the first paint or shortcut delivery.
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (!Dispatcher.HasShutdownStarted) await PollClientAsync();
    }

    private async void HandleIpcCommand(IpcCommand cmd)
    {
        if (string.Equals(cmd.Action, "launch", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(cmd.Target) &&
            _mainViewModel is not null)
        {
            RiotGame? gameOverride = Enum.TryParse<RiotGame>(cmd.Game, ignoreCase: true, out var parsed)
                ? parsed
                : (CliLaunchHelper.TryParseGame(cmd.Game, out var shortParsed) ? shortParsed : null);

            var found = await _mainViewModel.SwitchAccountByIdentifierAsync(cmd.Target, gameOverride);
            if (!found)
            {
                _mainWindow?.RestoreFromTray();
            }
            return;
        }

        _quickSwitchPopover?.HidePopover();
        _mainWindow?.RestoreFromTray();
    }

    private async void OnLcuTimerTickAsync(object? sender, EventArgs e)
    {
        await PollClientAsync();
    }

    private async Task PollClientAsync()
    {
        if (Interlocked.Exchange(ref _lcuTickInFlight, 1) != 0)
        {
            return;
        }

        try
        {
            if (_mainViewModel is not null)
            {
                await _mainViewModel.SyncFromLcuSilentAsync();
                if ((++_lcuTickCounter % 4) == 0)
                {
                    _mainViewModel.RefreshRelativeTimestamps();
                }
            }
        }
        catch (Exception ex)
        {
            LogCrashSafe(_paths, "Background LCU timer error", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _lcuTickInFlight, 0);
        }
    }

    private void OnWindowsSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _lcuTimer?.Stop();
        _mainWindow?.FlushPendingWindowSizeSync();
    }

    private void RegisterGlobalExceptionHandlers(AppPaths paths)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrashSafe(paths, "DispatcherUnhandledException", args.Exception);
            if (_mainViewModel is not null)
            {
                _mainViewModel.StatusKind = StatusBannerKind.Error;
                _mainViewModel.StatusMessage = args.Exception.Message;
                args.Handled = true;
            }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                LogCrashSafe(paths, "AppDomain.UnhandledException", ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrashSafe(paths, "TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private static void LogCrashSafe(AppPaths? paths, string context, Exception ex)
    {
        if (paths is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(paths.LocalRootDirectory);
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{context}] {ex.GetType().FullName}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}";
            File.AppendAllText(paths.CrashLogPath, line);
        }
        catch
        {
            // Never throw from diagnostic crash logger.
        }
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (_mainViewModel is not null)
            {
                await _mainViewModel.CheckForUpdatesSilentAsync();
            }
        }
        catch
        {
            // Never surface transient background update errors on startup.
        }
    }

    private static (string MutexName, string ShowEventName) BuildInstanceSynchronizationNames(AppPaths paths)
    {
        if (!paths.IsCustomDataDirectory)
        {
            return (MutexName, ShowEventName);
        }

        // Scope single-instance synchronization per custom --data-dir so isolated test/screenshot sessions
        // never collide with an already-running primary RiftSwitch instance.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paths.RootDirectory.ToUpperInvariant())))[..16];
        return ($"{MutexName}_{hash}", $"{ShowEventName}_{hash}");
    }

    private void ShutdownApplication()
    {
        _lcuTimer?.Stop();
        _quickSwitchPopover?.ForceCloseForQuit();
        _mainWindow?.ForceCloseForQuit();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SessionEnding -= OnWindowsSessionEnding;
        _lcuTimer?.Stop();
        _showWindowWaitHandle?.Unregister(null);
        _showWindowEvent?.Dispose();
        _ipcService?.Dispose();
        _hotkeyService?.Dispose();
        _quickSwitchPopover?.ForceCloseForQuit();
        _trayService?.Dispose();
        _updateService?.Dispose();
        _lcuClient?.Dispose();
        _opGgProvider?.Dispose();
        _riotApiProvider?.Dispose();
        _iconCacheService?.Dispose();
        _accountStore?.Dispose();
        _settingsStore?.Dispose();

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }
}
