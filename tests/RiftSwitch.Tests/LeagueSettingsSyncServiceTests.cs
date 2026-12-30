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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrepareForLeagueLaunch_WhenProfileIsLocked_DoesNotReapplyStaleSettings(bool readOnly)
    {
        var sync = new LeagueSettingsSyncService(_paths);
        const string oldProfile = """{"version":1}""";
        const string currentSettings = """{"version":2}""";
        File.WriteAllText(_configFile, oldProfile);
        Assert.True(sync.CaptureFromLeague(_leagueDir));
        File.WriteAllText(_configFile, currentSettings);
        if (readOnly)
        {
            File.SetAttributes(_configFile, FileAttributes.ReadOnly);
        }

        // Reading the old profile is still possible, but replacing it is not.
        using var lockedProfile = File.Open(_paths.LeagueMainPersistedSettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        sync.PrepareForLeagueLaunch(new AccountRecord(), true, _leagueDir, previousAccountWasMain: true);

        Assert.Equal(currentSettings, File.ReadAllText(_configFile));
        Assert.Equal(readOnly, sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Equal(oldProfile, File.ReadAllText(_paths.LeagueMainPersistedSettingsPath));
        Assert.False(File.Exists(_paths.LeagueOriginalBackupPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"partial\":")]
    [InlineData("null")]
    [InlineData("[]")]
    public void CaptureAndApply_RejectInvalidSettingsWithoutChangingTheDestination(string invalid)
    {
        var sync = new LeagueSettingsSyncService(_paths);
        const string valid = """{"hotkey":"F5"}""";
        Directory.CreateDirectory(_paths.LeagueMainProfileDirectory);
        File.WriteAllText(_paths.LeagueMainPersistedSettingsPath, valid);
        File.WriteAllText(_configFile, invalid);

        Assert.False(sync.CaptureFromLeague(_leagueDir));
        Assert.Equal(valid, File.ReadAllText(_paths.LeagueMainPersistedSettingsPath));
        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir));
        Assert.Equal(invalid, File.ReadAllText(_configFile));
        Assert.False(File.Exists(_paths.LeagueOriginalBackupPath));

        File.WriteAllText(_configFile, valid);
        File.WriteAllText(_paths.LeagueMainPersistedSettingsPath, invalid);
        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir));
        Assert.Equal(valid, File.ReadAllText(_configFile));
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.False(File.Exists(_paths.LeagueOriginalBackupPath));
    }

    [Fact]
    public void Capture_RespectsReadOnlyOnTheSavedProfile()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, """{"version":1}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir));
        File.SetAttributes(_paths.LeagueMainPersistedSettingsPath, FileAttributes.ReadOnly);
        try
        {
            File.WriteAllText(_configFile, """{"version":2}""");
            Assert.False(sync.CaptureFromLeague(_leagueDir));
            Assert.Equal("""{"version":1}""", File.ReadAllText(_paths.LeagueMainPersistedSettingsPath));
            Assert.True(File.GetAttributes(_paths.LeagueMainPersistedSettingsPath).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(_paths.LeagueMainPersistedSettingsPath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Apply_WhenLiveFileIsMissing_CreatesReadOnlySettingsWithoutBackup()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        Directory.CreateDirectory(_paths.LeagueMainProfileDirectory);
        File.WriteAllText(_paths.LeagueMainPersistedSettingsPath, "{}");

        Assert.True(sync.ApplyMainProfileReadOnly(_leagueDir));

        Assert.Equal("{}", File.ReadAllText(_configFile));
        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.False(File.Exists(_paths.LeagueOriginalBackupPath));
    }

    [Fact]
    public void Apply_WhenLiveFileCannotBeReplaced_PreservesContentsAndReadOnlyFlag()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, """{"profile":1}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir));
        const string original = """{"live":2}""";
        File.WriteAllText(_configFile, original);
        File.SetAttributes(_configFile, FileAttributes.ReadOnly);
        var attributes = File.GetAttributes(_configFile);

        // Permit in-place writes but not replacement. Falling back to truncation would lose the original.
        using var file = File.Open(_configFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir));

        Assert.Equal(original, File.ReadAllText(_configFile));
        Assert.Equal(attributes, File.GetAttributes(_configFile));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Apply_WhenFirstBackupCannotBeCreated_LeavesLiveFileUntouched()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, """{"profile":1}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir));
        const string original = """{"live":2}""";
        File.WriteAllText(_configFile, original);
        Directory.CreateDirectory(_paths.LeagueOriginalBackupPath);

        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir));

        Assert.Equal(original, File.ReadAllText(_configFile));
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void CaptureAndApply_PreserveBomAndFormattingAndKeepFirstBackupWritable()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, "{ \"futureKey\": true }\r\n", System.Text.Encoding.UTF8);
        var expected = File.ReadAllBytes(_configFile);
        Assert.True(sync.CaptureFromLeague(_leagueDir));
        File.WriteAllText(_configFile, """{"original":1}""");
        File.SetAttributes(_configFile, FileAttributes.ReadOnly);

        Assert.True(sync.ApplyMainProfileReadOnly(_leagueDir));

        Assert.Equal(expected, File.ReadAllBytes(_paths.LeagueMainPersistedSettingsPath));
        Assert.Equal(expected, File.ReadAllBytes(_configFile));
        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Equal("""{"original":1}""", File.ReadAllText(_paths.LeagueOriginalBackupPath));
        Assert.False(File.GetAttributes(_paths.LeagueOriginalBackupPath).HasFlag(FileAttributes.ReadOnly));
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
