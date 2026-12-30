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
    private readonly Guid _mainId = Guid.NewGuid();
    private string StoredProfile => _paths.GetLeagueProfilePath(_mainId);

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
        var smurfAccount = new AccountRecord { Alias = "Smurf", IsLeagueMain = false };

        File.WriteAllText(_configFile, """{"main":"settings-v1"}""");

        // Capture when launching a smurf after playing on Main: applies Main settings + sets ReadOnly.
        sync.PrepareForLeagueLaunch(smurfAccount.Id, _mainId, _leagueDir, previousAccountWasMain: true);

        Assert.True(sync.HasCapturedMainProfile(_mainId));
        Assert.True(File.Exists(_paths.LeagueOriginalBackupPath));
        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Equal("""{"main":"settings-v1"}""", File.ReadAllText(_configFile));

        // Returning to Main unlocks ReadOnly so the user can modify keybinds normally.
        sync.PrepareForLeagueLaunch(_mainId, _mainId, _leagueDir, previousAccountWasMain: false);
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));

        // Simulate user editing keybinds on Main, then switching back to Smurf.
        File.WriteAllText(_configFile, """{"main":"settings-v2"}""");
        sync.PrepareForLeagueLaunch(smurfAccount.Id, _mainId, _leagueDir, previousAccountWasMain: true);

        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Equal("""{"main":"settings-v2"}""", File.ReadAllText(StoredProfile));
        Assert.Equal("""{"main":"settings-v2"}""", File.ReadAllText(_configFile));
        Assert.Equal("""{"main":"settings-v1"}""", File.ReadAllText(_paths.LeagueOriginalBackupPath));

        // A transition to disabled explicitly unlocks the previously configured installation.
        Assert.True(sync.EnsureWritable(_leagueDir));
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
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        File.WriteAllText(_configFile, currentSettings);
        if (readOnly)
        {
            File.SetAttributes(_configFile, FileAttributes.ReadOnly);
        }

        // Reading the old profile is still possible, but replacing it is not.
        using var lockedProfile = File.Open(StoredProfile, FileMode.Open, FileAccess.Read, FileShare.Read);
        sync.PrepareForLeagueLaunch(Guid.NewGuid(), _mainId, _leagueDir, previousAccountWasMain: true);

        Assert.Equal(currentSettings, File.ReadAllText(_configFile));
        Assert.Equal(readOnly, sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Equal(oldProfile, File.ReadAllText(StoredProfile));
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
        File.WriteAllText(StoredProfile, valid);
        File.WriteAllText(_configFile, invalid);

        Assert.False(sync.CaptureFromLeague(_leagueDir, _mainId));
        Assert.Equal(valid, File.ReadAllText(StoredProfile));
        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));
        Assert.Equal(invalid, File.ReadAllText(_configFile));
        Assert.False(File.Exists(_paths.LeagueOriginalBackupPath));

        File.WriteAllText(_configFile, valid);
        File.WriteAllText(StoredProfile, invalid);
        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));
        Assert.Equal(valid, File.ReadAllText(_configFile));
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.False(File.Exists(_paths.LeagueOriginalBackupPath));
    }

    [Fact]
    public void Profiles_CannotCrossMainAccountsOrAdoptAnUnattributedLegacyFile()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        var next = Guid.NewGuid();
        Directory.CreateDirectory(_paths.LeagueMainProfileDirectory);
        var legacy = Path.Combine(_paths.LeagueMainProfileDirectory, "PersistedSettings.json");
        File.WriteAllText(legacy, """{"legacy":true}""");
        File.WriteAllText(_configFile, """{"a":1}""");

        Assert.False(sync.HasCapturedMainProfile(_mainId));
        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        Assert.False(sync.HasCapturedMainProfile(next));
        Assert.False(sync.HasCapturedMainProfile(null));
        File.WriteAllText(_configFile, """{"b":2}""");
        sync.PrepareForLeagueLaunch(Guid.NewGuid(), next, _leagueDir, previousAccountWasMain: false);
        Assert.Equal("""{"b":2}""", File.ReadAllText(_configFile));
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.True(sync.CaptureFromLeague(_leagueDir, next));

        Assert.Equal("""{"legacy":true}""", File.ReadAllText(legacy));
        Assert.Equal("""{"a":1}""", File.ReadAllText(StoredProfile));
        Assert.Equal("""{"b":2}""", File.ReadAllText(_paths.GetLeagueProfilePath(next)));
    }

    [Fact]
    public void AutomaticCapture_DoesNotAdoptAnotherMainsLock_ButManualCaptureCan()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        var next = Guid.NewGuid();
        File.WriteAllText(_configFile, """{"owner":"A"}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        Assert.True(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));

        sync.PrepareForLeagueLaunch(Guid.NewGuid(), next, _leagueDir, previousAccountWasMain: true);
        sync.PrepareForLeagueLaunch(next, next, _leagueDir, previousAccountWasMain: false);
        Assert.False(sync.HasCapturedMainProfile(next));
        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));

        Assert.True(sync.CaptureFromLeague(_leagueDir, next));
        sync.PrepareForLeagueLaunch(next, next, _leagueDir, previousAccountWasMain: false);
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
    }

    [Fact]
    public void Capture_RespectsReadOnlyOnTheSavedProfile()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, """{"version":1}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        File.SetAttributes(StoredProfile, FileAttributes.ReadOnly);
        try
        {
            File.WriteAllText(_configFile, """{"version":2}""");
            Assert.False(sync.CaptureFromLeague(_leagueDir, _mainId));
            Assert.Equal("""{"version":1}""", File.ReadAllText(StoredProfile));
            Assert.True(File.GetAttributes(StoredProfile).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(StoredProfile, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Apply_WhenLiveFileIsMissing_CreatesReadOnlySettingsWithoutBackup()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        Directory.CreateDirectory(_paths.LeagueMainProfileDirectory);
        File.WriteAllText(StoredProfile, "{}");

        Assert.True(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));

        Assert.Equal("{}", File.ReadAllText(_configFile));
        Assert.True(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.False(File.Exists(_paths.LeagueOriginalBackupPath));
    }

    [Fact]
    public void Apply_WhenLiveFileCannotBeReplaced_PreservesContentsAndReadOnlyFlag()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, """{"profile":1}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        const string original = """{"live":2}""";
        File.WriteAllText(_configFile, original);
        File.SetAttributes(_configFile, FileAttributes.ReadOnly);
        var attributes = File.GetAttributes(_configFile);

        // Permit in-place writes but not replacement. Falling back to truncation would lose the original.
        using var file = File.Open(_configFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));

        Assert.Equal(original, File.ReadAllText(_configFile));
        Assert.Equal(attributes, File.GetAttributes(_configFile));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Apply_WhenFirstBackupCannotBeCreated_LeavesLiveFileUntouched()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, """{"profile":1}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        const string original = """{"live":2}""";
        File.WriteAllText(_configFile, original);
        Directory.CreateDirectory(_paths.LeagueOriginalBackupPath);

        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));

        Assert.Equal(original, File.ReadAllText(_configFile));
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Apply_WhenUnableToSaveTheLastChanges_PreservesTheWritableLiveFile()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, """{"profile":1}""");
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        File.WriteAllText(_paths.LeagueOriginalBackupPath, "{}");
        Directory.CreateDirectory(_paths.LeaguePreviousBackupPath);
        File.WriteAllText(_configFile, """{"profile":2}""");

        Assert.False(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));
        Assert.Equal("""{"profile":2}""", File.ReadAllText(_configFile));
        Assert.False(sync.IsLeagueConfigReadOnly(_leagueDir));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void CaptureAndApply_PreserveBomAndFormattingAndKeepFirstBackupWritable()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        File.WriteAllText(_configFile, "{ \"futureKey\": true }\r\n", System.Text.Encoding.UTF8);
        var expected = File.ReadAllBytes(_configFile);
        Assert.True(sync.CaptureFromLeague(_leagueDir, _mainId));
        File.WriteAllText(_configFile, """{"original":1}""");
        File.SetAttributes(_configFile, FileAttributes.ReadOnly);

        Assert.True(sync.ApplyMainProfileReadOnly(_leagueDir, _mainId));

        Assert.Equal(expected, File.ReadAllBytes(StoredProfile));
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
