using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using RiftSwitch.Localization;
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

    private TrayIconService? _trayService;
    private OpGgRankProvider? _opGgProvider;
    private RiotApiRankProvider? _riotApiProvider;
    private IconCacheService? _iconCacheService;
    private DispatcherTimer? _lcuTimer;
    private MainWindow? _mainWindow;
    private MainViewModel? _mainViewModel;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = AppPaths.FromArgs(e.Args);
        var (mutexName, showEventName) = BuildInstanceSynchronizationNames(paths);

        _singleInstanceMutex = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(showEventName);
                existingEvent.Set();
            }
            catch
            {
                // Ignore if the existing instance is shutting down.
            }

            Shutdown();
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);

        var protector = new DpapiSecretProtector();
        var accountStore = new AccountStore(paths);
        var settingsStore = new SettingsStore(paths);
        var localization = new LocalizationService();

        _opGgProvider = new OpGgRankProvider();
        _riotApiProvider = new RiotApiRankProvider();
        _iconCacheService = new IconCacheService(paths);
        var rankSync = new RankSyncService(_opGgProvider, _riotApiProvider, _iconCacheService, protector);
        var automation = new RiotClientAutomationService();
        var lcuClient = new LcuClientService();

        _trayService = new TrayIconService(localization);
        _mainViewModel = new MainViewModel(
            accountStore,
            settingsStore,
            protector,
            automation,
            rankSync,
            lcuClient,
            localization,
            _trayService);

        _mainWindow = new MainWindow(
            _mainViewModel,
            localization,
            protector,
            _iconCacheService,
            settingsStore,
            _trayService);

        MainWindow = _mainWindow;

        _trayService.OpenRequested += (_, _) => Dispatcher.Invoke(() => _mainWindow?.RestoreFromTray());
        _trayService.RefreshRequested += (_, _) => Dispatcher.Invoke(() => _ = _mainViewModel.RefreshAllCommand.ExecuteAsync(null));
        _trayService.SwitchAccountRequested += (_, id) => Dispatcher.Invoke(() => _ = _mainViewModel.SwitchAccountByIdAsync(id));
        _trayService.QuitRequested += (_, _) => Dispatcher.Invoke(ShutdownApplication);

        _showWindowWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _showWindowEvent,
            (_, _) => Dispatcher.Invoke(() => _mainWindow?.RestoreFromTray()),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        await _mainViewModel.InitializeAsync();

        _lcuTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _lcuTimer.Tick += async (_, _) =>
        {
            if (_mainViewModel is not null)
            {
                await _mainViewModel.SyncFromLcuSilentAsync();
            }
        };
        _lcuTimer.Start();

        var startMinimized = e.Args.Any(arg =>
            string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));

        if (!startMinimized)
        {
            _mainWindow.Show();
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
        _mainWindow?.ForceCloseForQuit();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _lcuTimer?.Stop();
        _showWindowWaitHandle?.Unregister(null);
        _showWindowEvent?.Dispose();
        _trayService?.Dispose();
        _opGgProvider?.Dispose();
        _riotApiProvider?.Dispose();
        _iconCacheService?.Dispose();

        if (_singleInstanceMutex is not null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
                // Not owned if exiting as duplicate instance.
            }
            _singleInstanceMutex.Dispose();
        }

        base.OnExit(e);
    }
}
