using System.IO;
using RiftSwitch.Models;
using RiftSwitch.Services;
using RiftSwitch.Storage;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class LeagueSettingsSyncServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _leagueDir;
    private readonly string _configFile;
    private readonly AppPaths _paths;

    public LeagueSettingsSyncServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchLeagueSyncTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(Path.Combine(_tempDir, "data"));
        _leagueDir = Path.Combine(_tempDir, "League of Legends");
        Directory.CreateDirectory(Path.Combine(_leagueDir, "Config"));
        _configFile = Path.Combine(_leagueDir, "Config", "PersistedSettings.json");
    }

    [Fact]
    public void MainAccountCycle_CapturesLocksNonMainAndUnlocksOnReturnToMain()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        var mainAccount = new AccountRecord { Alias = "Main", IsLeagueMain = true };
        var smurfAccount = new AccountRecord { Alias = "Smurf", IsLeagueMain = false };

        File.WriteAllText(_configFile, """{"main":"settings-v1"}""");

        // Capture when launching a smurf after playing on Main: applies Main settings + sets ReadOnly.
        sync.PrepareForLeagueLaunch(smurfAccount, syncEnabled: true, _leagueDir, previousAccountWasMain: true);

        Assert.True(sync.HasCapturedMainProfile());
        Assert.True(File.Exists(_paths.LeagueOriginalBackupPath));
        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Equal("""{"main":"settings-v1"}""", File.ReadAllText(_configFile));

        // Returning to Main unlocks ReadOnly so the user can modify keybinds normally.
        sync.PrepareForLeagueLaunch(mainAccount, syncEnabled: true, _leagueDir, previousAccountWasMain: false);
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));

        // Simulate user editing keybinds on Main, then switching back to Smurf.
        File.WriteAllText(_configFile, """{"main":"settings-v2"}""");
        sync.PrepareForLeagueLaunch(smurfAccount, syncEnabled: true, _leagueDir, previousAccountWasMain: true);

        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Equal("""{"main":"settings-v2"}""", File.ReadAllText(_paths.LeagueMainPersistedSettingsPath));
        Assert.Equal("""{"main":"settings-v2"}""", File.ReadAllText(_configFile));
        Assert.Equal("""{"main":"settings-v1"}""", File.ReadAllText(_paths.LeagueOriginalBackupPath));

        // Disabling sync unlocks the live file safely.
        sync.PrepareForLeagueLaunch(smurfAccount, syncEnabled: false, _leagueDir, previousAccountWasMain: false);
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
    }

    public void Dispose()
    {
        if (File.Exists(_configFile))
        {
            try
            {
                File.SetAttributes(_configFile, FileAttributes.Normal);
            }
            catch
            {
                // Ignore cleanup attribute reset failures.
            }
        }

        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
