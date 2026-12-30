using System.IO;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class DiagnosticsServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;

    public DiagnosticsServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchDiagTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
    }

    [Fact]
    public async Task CollectAsync_ReportsStatusWithoutLogContentsPathsOrFreeText()
    {
        await File.WriteAllTextAsync(
            _paths.DiagnosticLogPath,
            "Login failed for SecretLoginUser (SecretPlayer#EUW) at C:\\Users\\SecretWinUser\\Riot\n" +
            "LegacyLoginMarker89 access_token=OpaqueMarker83");
        await File.WriteAllTextAsync(_paths.CrashLogPath, "ExceptionMarker42: Bearer CrashMarker55");

        var protector = new DpapiSecretProtector();
        var settings = new AppSettings
        {
            RiotClientPath = Path.Combine(_tempDir, "RiotClientServices.exe"),
            LeagueInstallPath = Path.Combine(_tempDir, "League of Legends"),
            ProtectedRiotApiKeyBase64 = protector.Protect("RGAPI-super-secret-token")
        };
        settings.QuickSwitchHotkey = "HotkeyMarker72";
        settings.Language = "LanguageMarker14";
        settings.SyncLeagueMainSettings = true;
        var accounts = new List<AccountRecord>
        {
            new()
            {
                Alias = "SecretAliasOne",
                Username = "SecretLoginUser",
                RiotId = "SecretPlayer#EUW",
                Note = "SecretAccountNote",
                IsFavorite = true
            }
        };

        using var lcu = OfflineClients.League();
        var automation = OfflineClients.Riot(_paths);
        var leagueSync = new LeagueSettingsSyncService(_paths);

        var (summary, report) = await DiagnosticsService.CollectAsync(
            _paths,
            settings,
            accounts,
            automation,
            lcu,
            leagueSync,
            hotkeyService: null);

        Assert.Equal(1, summary.AccountCount);
        Assert.False(summary.RiotClientRunning);
        Assert.False(summary.LcuRunning);
        Assert.False(summary.ValorantRunning);
        Assert.Equal("NotRunning", summary.RiotSessionState);
        Assert.DoesNotContain("SecretWinUser", report);
        Assert.DoesNotContain("SecretLoginUser", report);
        Assert.DoesNotContain("SecretPlayer", report);
        Assert.DoesNotContain("SecretAliasOne", report);
        Assert.DoesNotContain("SecretAccountNote", report);
        Assert.DoesNotContain("RGAPI-super-secret-token", report);
        Assert.DoesNotContain(settings.ProtectedRiotApiKeyBase64, report);
        Assert.DoesNotContain("Marker", report);
        Assert.DoesNotContain(Path.GetFileName(_tempDir), report);
        Assert.DoesNotContain("RiotClientServices.exe", report);
        Assert.DoesNotContain("League of Legends", report);
        Assert.DoesNotContain("last-login.log", report);
        Assert.DoesNotContain("crash.log", report);
        Assert.Contains("Accounts          : Total=1", report);
        Assert.Contains("Global Hotkey     : Configured=True, Registered=False", report);
        Assert.Contains("Main LoL Sync     : Enabled=True", report);
        Assert.Contains("OS / Runtime      : Windows ", report);

        // Export without a prior scan should use the same report, even with an unsaved key.
        using var iconCache = new IconCacheService(_paths);
        var vm = new SettingsViewModel(
            new AppSettings { StartWithWindows = true }, new LocalizationService(), new RejectSecretAccess(),
            iconCache, leagueSettingsSync: leagueSync, paths: _paths, accounts: accounts,
            automation: automation, lcuClient: lcu)
        {
            RiotClientPath = settings.RiotClientPath,
            LeagueInstallPath = settings.LeagueInstallPath,
            QuickSwitchHotkey = settings.QuickSwitchHotkey,
            SyncLeagueMainSettings = true,
            RiotApiKey = "UnsavedKeyMarker92"
        };
        string? exported = null;
        vm.ExportDiagnosticsRequested += (_, text) => exported = text;
        await vm.ExportDiagnosticsCommand.ExecuteAsync(null);

        Assert.Equal(report, exported);
        Assert.Equal(report, vm.LatestDiagnosticReport);
        Assert.False(vm.IsCollectingDiagnostics);
    }

    private sealed class RejectSecretAccess : ISecretProtector
    {
        public string Protect(string plainText) => throw new InvalidOperationException();
        public bool TryUnprotect(string protectedBase64, out string plainText, out string? errorMessage) =>
            throw new InvalidOperationException();
    }

    [Theory]
    [InlineData("SignedInKnown", "SignedInKnown")]
    [InlineData("SignedInUnknown", "SignedInUnknown")]
    [InlineData("SignedOut", "SignedOut")]
    [InlineData("NotRunning", "NotRunning")]
    [InlineData("SignedOut\r\nSessionMarker78", "Unknown")]
    public void BuildReport_OnlyIncludesKnownSessionLabels(string state, string expected)
    {
        var summary = new DiagnosticSummary(
            IsCustomDataDirectory: false,
            RiotClientFound: true,
            LeagueFound: true,
            RiotClientRunning: true,
            LcuRunning: false,
            ValorantRunning: false,
            RiotSessionState: state,
            HotkeyConfigured: false,
            HotkeyRegistered: false,
            MainProfileEnabled: false,
            MainProfileCaptured: false,
            LeagueConfigReadOnly: false,
            AccountCount: 0);

        var report = DiagnosticsService.BuildReport(summary);

        Assert.Contains($"Riot Session      : {expected}", report);
        Assert.DoesNotContain("SessionMarker78", report);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
