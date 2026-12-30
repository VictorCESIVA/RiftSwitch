using System.Globalization;
using System.IO;
using System.Xml.Linq;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Storage;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class SettingsStoreAndLocalizationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly SettingsStore _store;

    public SettingsStoreAndLocalizationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchSettingsTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _store = new SettingsStore(_paths);
    }

    private sealed class PausedDispatcher : SynchronizationContext
    {
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Posted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Post(SendOrPostCallback callback, object? state)
        {
            _ = _resume.Task.ContinueWith(_ => callback(state), TaskScheduler.Default);
            Posted.TrySetResult();
        }

        public void Resume() => _resume.TrySetResult();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShutdownSave_CompletesWhileDispatcherIsPaused(bool pendingRead)
    {
        // Exceed the serializer's buffer to exercise asynchronous I/O.
        var previous = new AppSettings { ProtectedRiotApiKeyBase64 = new string('x', 64 * 1024) };
        await _store.SaveAsync(previous);
        var dispatcher = new PausedDispatcher();
        var original = SynchronizationContext.Current;
        Task pending;
        try
        {
            SynchronizationContext.SetSynchronizationContext(dispatcher);
            pending = pendingRead ? _store.LoadAsync() : _store.SaveAsync(previous);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }

        // The window waits synchronously for this save during shutdown, so it cannot pump callbacks.
        var shutdown = Task.Run(() => _store.SaveAsync(new AppSettings { WindowWidth = 1234 }));
        var completed = Task.WhenAll(pending, shutdown);
        var timeout = TimeSpan.FromSeconds(5);
        try
        {
            Assert.Same(completed, await Task.WhenAny(completed, dispatcher.Posted.Task).WaitAsync(timeout));
        }
        finally
        {
            dispatcher.Resume();
            await completed.WaitAsync(timeout);
        }

        Assert.Equal(1234, (await _store.LoadAsync()).WindowWidth);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task SaveAndLoadAsync_RoundTripsSortModeWindowSizeAndPreferences()
    {
        var defaults = await _store.LoadAsync();
        Assert.Equal("custom", defaults.SortMode);
        Assert.Equal(840, defaults.WindowWidth);
        Assert.Equal(680, defaults.WindowHeight);
        Assert.Equal("auto", defaults.Language);
        Assert.True(defaults.AutoUpdateEnabled);

        var updated = new AppSettings
        {
            Language = "fr",
            StartWithWindows = true,
            AutoUpdateEnabled = false,
            RiotClientPath = @"C:\Riot Games\Riot Client\RiotClientServices.exe",
            LeagueInstallPath = @"C:\Riot Games\League of Legends",
            ProtectedRiotApiKeyBase64 = "cipher",
            TrayBalloonShown = true,
            SortMode = "rank",
            WindowWidth = 960,
            WindowHeight = 720,
            StreamerModeEnabled = true,
            QuickSwitchHotkey = "Ctrl+Shift+R",
            SyncLeagueMainSettings = true
        };

        await _store.SaveAsync(updated);
        var loaded = await _store.LoadAsync();

        Assert.Equal("fr", loaded.Language);
        Assert.True(loaded.StartWithWindows);
        Assert.False(loaded.AutoUpdateEnabled);
        Assert.Equal(updated.RiotClientPath, loaded.RiotClientPath);
        Assert.Equal(updated.LeagueInstallPath, loaded.LeagueInstallPath);
        Assert.Equal("cipher", loaded.ProtectedRiotApiKeyBase64);
        Assert.True(loaded.TrayBalloonShown);
        Assert.Equal("rank", loaded.SortMode);
        Assert.Equal(960, loaded.WindowWidth);
        Assert.Equal(720, loaded.WindowHeight);
        Assert.True(loaded.StreamerModeEnabled);
        Assert.Equal("Ctrl+Shift+R", loaded.QuickSwitchHotkey);
        Assert.True(loaded.SyncLeagueMainSettings);
    }

    [Fact]
    public void LocalizationDictionaries_HaveExactKeyParityBetweenEnglishAndFrench()
    {
        var repoRoot = FindRepoRoot();
        var enDoc = XDocument.Load(Path.Combine(repoRoot, "src", "RiftSwitch", "Localization", "Strings.en.xaml"));
        var frDoc = XDocument.Load(Path.Combine(repoRoot, "src", "RiftSwitch", "Localization", "Strings.fr.xaml"));

        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var enKeys = enDoc.Root!.Elements().Select(e => e.Attribute(x + "Key")!.Value).ToHashSet(StringComparer.Ordinal);
        var frKeys = frDoc.Root!.Elements().Select(e => e.Attribute(x + "Key")!.Value).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(enKeys.Except(frKeys));
        Assert.Empty(frKeys.Except(enKeys));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RiftSwitch.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate RiftSwitch.sln from test base directory.");
    }

    [Fact]
    public async Task PreCancelledOperations_LeaveExistingSettingsReadable()
    {
        await _store.SaveAsync(new AppSettings { Language = "fr" });
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.LoadAsync(cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.SaveAsync(new AppSettings(), cancelled));

        Assert.Equal("fr", (await _store.LoadAsync().WaitAsync(TimeSpan.FromSeconds(5))).Language);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task SaveAsync_FailedSerializationLeavesExistingSettingsIntactAndNoTempFile()
    {
        await _store.SaveAsync(new AppSettings { ProtectedRiotApiKeyBase64 = "kept" });
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveAsync(new AppSettings { WindowWidth = double.NaN }));

        Assert.Equal("kept", (await _store.LoadAsync()).ProtectedRiotApiKeyBase64);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task LoadAsync_LockedSettingsAreNotTreatedAsFirstRun()
    {
        await _store.SaveAsync(new AppSettings { ProtectedRiotApiKeyBase64 = "kept" });
        await using (File.Open(_paths.SettingsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => _store.LoadAsync());
        }

        Assert.Equal("kept", (await _store.LoadAsync()).ProtectedRiotApiKeyBase64);
    }

    [Fact]
    public async Task LoadAsync_CorruptJsonFallsBackToDefaults()
    {
        _paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(_paths.SettingsFilePath, "{ broken json");

        var loaded = await _store.LoadAsync();
        Assert.Equal("custom", loaded.SortMode);
        Assert.Equal(840, loaded.WindowWidth);
        Assert.Equal(680, loaded.WindowHeight);
        Assert.Equal("auto", loaded.Language);
        await _store.SaveAsync(loaded);
        var archive = Assert.Single(Directory.GetFiles(_tempDir, "settings.json.corrupt-*"));
        Assert.Equal("{ broken json", await File.ReadAllTextAsync(archive));
    }

    [Fact]
    public void ResolveLanguageCode_RespectsExplicitAndAutoCulture()
    {
        Assert.Equal("fr", LocalizationService.ResolveLanguageCode("fr"));
        Assert.Equal("fr", LocalizationService.ResolveLanguageCode("FR"));
        Assert.Equal("en", LocalizationService.ResolveLanguageCode("en"));
        Assert.Equal("en", LocalizationService.ResolveLanguageCode("EN"));

        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");
            Assert.Equal("fr", LocalizationService.ResolveLanguageCode("auto"));
            Assert.Equal("fr", LocalizationService.ResolveLanguageCode(null));

            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            Assert.Equal("en", LocalizationService.ResolveLanguageCode("auto"));

            CultureInfo.CurrentUICulture = new CultureInfo("ko-KR");
            Assert.Equal("en", LocalizationService.ResolveLanguageCode("auto"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    [Fact]
    public void StartupCommandParsing_DetectsMatchingAndMovedPortableExecutablePaths()
    {
        var oldExe = @"C:\Users\Player\Downloads\RiftSwitch-win-x64.exe";
        var movedExe = @"D:\Tools\RiftSwitch\RiftSwitch-win-x64.exe";

        var cmd = SettingsStore.BuildStartupCommand(oldExe);
        Assert.Equal("\"C:\\Users\\Player\\Downloads\\RiftSwitch-win-x64.exe\" --minimized", cmd);
        Assert.Equal(oldExe, SettingsStore.ExtractExecutablePathFromStartupCommand(cmd));

        Assert.True(SettingsStore.IsStartupCommandMatchingExecutable(cmd, oldExe));
        Assert.False(SettingsStore.IsStartupCommandMatchingExecutable(cmd, movedExe));
        Assert.False(SettingsStore.IsStartupCommandMatchingExecutable(string.Empty, movedExe));
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
