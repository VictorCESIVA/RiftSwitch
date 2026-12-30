using System.IO;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Storage;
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
    public async Task CollectAndAnonymize_StripsPathsJwtBasicAuthTokensUsernamesAndApiKeys()
    {
        const string sampleRaw = """
            Path: C:\Users\AliceSmith\AppData\Local\RiftSwitch\last-login.log
            Auth: Basic dXNlcjpzZWNyZXQ=
            JWT: eyJhbGciOiJIUzI1NiJ9.eyJwcmVmZXJyZWRfdXNlcm5hbWUiOiJzZWNyZXQifQ.sig123
            Key: RGAPI-12345678-abcd-efgh
            User: secretLoginName RiotId: SecretPlayer#EUW
            """;

        var scrubbed = DiagnosticsService.AnonymizeText(
            sampleRaw,
            ["secretLoginName", "SecretPlayer#EUW", "SecretPlayer"]);

        Assert.DoesNotContain("AliceSmith", scrubbed);
        Assert.DoesNotContain("dXNlcjpzZWNyZXQ=", scrubbed);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", scrubbed);
        Assert.DoesNotContain("RGAPI-12345678", scrubbed);
        Assert.DoesNotContain("secretLoginName", scrubbed);
        Assert.DoesNotContain("SecretPlayer", scrubbed);

        await File.WriteAllTextAsync(
            _paths.DiagnosticLogPath,
            "Login failed for SecretLoginUser (SecretPlayer#EUW) at C:\\Users\\SecretWinUser\\Riot");

        var protector = new DpapiSecretProtector();
        var settings = new AppSettings
        {
            RiotClientPath = Path.Combine(_tempDir, "RiotClientServices.exe"),
            LeagueInstallPath = Path.Combine(_tempDir, "League of Legends"),
            ProtectedRiotApiKeyBase64 = protector.Protect("RGAPI-super-secret-token")
        };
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
            protector,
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
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
