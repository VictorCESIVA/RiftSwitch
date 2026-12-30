using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows.Automation;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class RiotClientAutomationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly string _fakeRiotClientPath;

    public RiotClientAutomationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchAutoTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
        _fakeRiotClientPath = Path.Combine(_tempDir, "RiotClientServices.exe");
        File.WriteAllText(_fakeRiotClientPath, "stub");
    }

    public void Dispose()
    {
        for (var i = 0; i < 5 && Directory.Exists(_tempDir); i++)
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
                break;
            }
            catch (IOException)
            {
                Thread.Sleep(25);
            }
        }
    }
    [Fact]
    public void ProcessLists_IncludeBothElectronAndLegacyRiotClientNames()
    {
        Assert.Contains("Riot Client", RiotClientAutomationService.RiotClientUiProcesses);
        Assert.Contains("RiotClientUx", RiotClientAutomationService.RiotClientUiProcesses);
        Assert.Contains("Riot Client", RiotClientAutomationService.RiotClientServiceProcesses);
        Assert.Contains("RiotClientUx", RiotClientAutomationService.RiotClientServiceProcesses);
        Assert.Contains("RiotClientServices", RiotClientAutomationService.RiotClientServiceProcesses);
        Assert.Contains("League of Legends", RiotClientAutomationService.MatchProcesses);
        Assert.Contains("VALORANT-Win64-Shipping", RiotClientAutomationService.MatchProcesses);
        Assert.Contains("VALORANT", RiotClientAutomationService.MatchProcesses);
        Assert.Empty(RiotClientAutomationService.MatchProcesses.Intersect(
            RiotClientAutomationService.RiotClientServiceProcesses, StringComparer.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(RiotGame.LeagueOfLegends, "league_of_legends")]
    [InlineData(RiotGame.Valorant, "valorant")]
    public void CreateRiotClientStartInfo_TargetsSelectedGame(RiotGame game, string productId)
    {
        const string launcherPath = @"D:\Riot Games\Riot Client\RiotClientServices.exe";

        var startInfo = RiotClientAutomationService.CreateRiotClientStartInfo(game, launcherPath);

        Assert.Equal(launcherPath, startInfo.FileName);
        Assert.Equal($"--launch-product={productId} --launch-patchline=live", startInfo.Arguments);
    }

    [Theory]
    [InlineData("""{"preferred_username":"SavedLogin","acct":{"game_name":"PublicName"}}""", "savedlogin", true)]
    [InlineData("""{"preferred_username":"  SavedLogin  "}""", " savedlogin ", true)]
    [InlineData("""{"username":"SavedLogin","acct":{"game_name":"PublicName"}}""", "savedlogin", true)]
    [InlineData("""{"userInfo":"{\"preferred_username\":\"SavedLogin\"}"}""", "savedlogin", true)]
    [InlineData("""{"preferred_username":"OtherLogin","acct":{"game_name":"SavedLogin"}}""", "SavedLogin", false)]
    [InlineData("""{"acct":{"game_name":"SavedLogin"}}""", "SavedLogin", false)]
    [InlineData("""{"preferred_username":42}""", "SavedLogin", false)]
    [InlineData("""{"preferred_username":" "}""", "SavedLogin", false)]
    [InlineData("invalid JSON", "SavedLogin", false)]
    public void IsSignedInAs_RequiresMatchingRiotLogin(string userInfo, string savedLogin, bool expected)
    {
        var signedInUsername = RiotClientAutomationService.ReadSignedInUsername(userInfo);

        Assert.Equal(expected, RiotClientAutomationService.IsSignedInAs(signedInUsername, savedLogin));
    }

    [Fact]
    public void ReadSignedInUsername_DecodesJwtStandaloneAndNestedInUserInfo()
    {
        static string ToBase64Url(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        var header = ToBase64Url("""{"alg":"none"}""");
        var payload = ToBase64Url("""{"preferred_username":" JwtLogin ","acct":{"game_name":"IgnoredName"}}""");
        var jwt = $"{header}.{payload}.sig";
        var wrapped = $$"""{"userInfo":"{{jwt}}"}""";

        Assert.Equal("JwtLogin", RiotClientAutomationService.ReadSignedInUsername(jwt));
        Assert.Equal("JwtLogin", RiotClientAutomationService.ReadSignedInUsername(wrapped));
    }

    [Theory]
    [InlineData("Riot Client:1234:54321:secret-pw:https", true, true)]
    [InlineData("Riot Client:1234:54321:secret-pw:HTTPS", true, true)]
    [InlineData("Riot Client:1234:54321:secret-pw:https", false, false)]
    [InlineData("Riot Client:0:54321:secret-pw:https", true, false)]
    [InlineData("Riot Client:1234:0:secret-pw:https", true, false)]
    [InlineData("Riot Client:1234:70000:secret-pw:https", true, false)]
    [InlineData("Riot Client:1234:54321::https", true, false)]
    [InlineData("Riot Client:1234:54321:secret-pw:http", true, false)]
    [InlineData("Riot Client:1234:54321:secret-pw", true, false)]
    [InlineData("", true, false)]
    public void TryParseLockfile_ValidatesFormatPortProtocolAndProcessLiveness(
        string content, bool pidAlive, bool expected)
    {
        var ok = RiotClientAutomationService.TryParseLockfile(content, _ => pidAlive, out var info);

        Assert.Equal(expected, ok);
        if (expected)
        {
            Assert.NotNull(info);
            Assert.Equal(1234, info!.Pid);
            Assert.Equal(54321, info.Port);
            Assert.Equal("secret-pw", info.Password);
        }
        else
        {
            Assert.Null(info);
        }
    }

    [Fact]
    public async Task SameAccountAlreadySignedIn_ReusesSessionAndWaitsForGameSuccess()
    {
        var startUtc = new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc);
        var backend = new FakeRiotAutomationBackend(startUtc)
        {
            AnyRiotClientProcessRunning = true,
            ProbeSessionFunc = b => new RiotSessionProbe(RiotSessionState.SignedInKnown, "MyLogin"),
            GameStartedFunc = (b, _) => b.UtcNow - startUtc >= TimeSpan.FromSeconds(1.5)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "mylogin", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateGameCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
        Assert.Equal(0, backend.FillAndSubmitCalls);
        var started = Assert.Single(backend.StartedProcesses);
        Assert.Equal("--launch-product=league_of_legends --launch-patchline=live", started.Arguments);
    }

    [Fact]
    public async Task SameAccountAlreadySignedIn_GameAlreadyRunning_ReturnsSuccessImmediately()
    {
        var backend = new FakeRiotAutomationBackend
        {
            AnyRiotClientProcessRunning = true,
            GameMatchRunning = true,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "MyLogin"),
            GameStartedFunc = (_, _) => true
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "MyLogin", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Empty(backend.StartedProcesses);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateGameCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
    }

    [Fact]
    public async Task SameAccountAlreadySignedIn_GameDoesNotAutoStart_BringsWindowToFrontAndReturnsActionRequired()
    {
        var hwnd = new IntPtr(0xBEEF);
        var backend = new FakeRiotAutomationBackend
        {
            AnyRiotClientProcessRunning = true,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "MyLogin"),
            FindWindowFunc = _ => hwnd,
            GameStartedFunc = (_, _) => false
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.Valorant, _fakeRiotClientPath, "MyLogin", "secret");

        Assert.Equal(LoginOutcome.RiotClientActionRequired, result.Outcome);
        Assert.True(backend.BringToFrontCalls >= 1);
        Assert.Equal(hwnd, backend.LastBroughtWindow);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
    }

    [Fact]
    public async Task SameAccountAlreadySignedIn_ValorantBootstrapping_ExtendsLaunchWaitAndSucceeds()
    {
        var startUtc = new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc);
        var backend = new FakeRiotAutomationBackend(startUtc)
        {
            AnyRiotClientProcessRunning = true,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "MyLogin"),
            GameBootstrappingFunc = (b, game) => game == RiotGame.Valorant && b.UtcNow - startUtc >= TimeSpan.FromSeconds(1),
            GameStartedFunc = (b, game) => game == RiotGame.Valorant && b.UtcNow - startUtc >= TimeSpan.FromSeconds(25)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.Valorant, _fakeRiotClientPath, "MyLogin", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
    }

    [Fact]
    public async Task SameAccountAlreadySignedIn_SessionExpiresMidLaunch_FallsBackToCredentialLogin()
    {
        var startUtc = new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc);
        var hwnd = new IntPtr(0xCAFE);
        var probeCount = 0;
        var backend = new FakeRiotAutomationBackend(startUtc)
        {
            AnyRiotClientProcessRunning = true,
            FindWindowFunc = _ => hwnd,
            ProbeSessionFunc = _ =>
            {
                probeCount++;
                return probeCount == 1
                    ? new RiotSessionProbe(RiotSessionState.SignedInKnown, "MyLogin")
                    : new RiotSessionProbe(RiotSessionState.SignedOut);
            },
            ProbeLoginFieldsFunc = (_, h, _) =>
                new CredentialFieldProbe(h, null, null, HasFields: true, ElevationBlocked: false, ManualChallenge: false),
            MonitorPostSubmitFunc = (_, _, _, _) => new LoginResult(LoginOutcome.Success)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "MyLogin", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(1, backend.FillAndSubmitCalls);
        Assert.Equal("MyLogin", backend.LastSubmittedUsername);
        Assert.Equal(0, backend.SignOutCalls);
    }

    [Fact]
    public async Task ColdStart_RiotRestoresSameAccount_LaunchesBareThenProductAndReturnsSuccess()
    {
        var startUtc = new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc);
        var bareStarted = false;
        var productStartedAt = DateTime.MinValue;
        var backend = new FakeRiotAutomationBackend(startUtc)
        {
            AnyRiotClientProcessRunning = false,
            ProbeSessionFunc = b =>
            {
                if (!bareStarted || b.UtcNow - startUtc < TimeSpan.FromSeconds(1))
                {
                    return new RiotSessionProbe(RiotSessionState.Unknown);
                }

                return new RiotSessionProbe(RiotSessionState.SignedInKnown, "RestoredUser");
            },
            OnStartRiotClient = (b, info) =>
            {
                if (string.IsNullOrEmpty(info.Arguments))
                {
                    bareStarted = true;
                    b.AnyRiotClientProcessRunning = true;
                }
                else
                {
                    productStartedAt = b.UtcNow;
                }
            },
            GameStartedFunc = (b, _) => productStartedAt != DateTime.MinValue && b.UtcNow - productStartedAt >= TimeSpan.FromMilliseconds(600)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "restoreduser", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(2, backend.StartedProcesses.Count);
        Assert.Equal(string.Empty, backend.StartedProcesses[0].Arguments);
        Assert.Equal("--launch-product=league_of_legends --launch-patchline=live", backend.StartedProcesses[1].Arguments);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
    }

    [Fact]
    public async Task SwitchAccounts_CleanSignOut_ClosesOnlyGamesWaitsForDiskFlushAndLogsIn()
    {
        var startUtc = new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc);
        var hwnd = new IntPtr(0x1234);
        var signedOutAt = DateTime.MinValue;
        DateTime? productLaunchAt = null;
        var sessionState = RiotSessionState.SignedInKnown;
        var sessionUser = "OtherUser";

        var backend = new FakeRiotAutomationBackend(startUtc)
        {
            AnyRiotClientProcessRunning = true,
            FindWindowFunc = _ => hwnd,
            ProbeSessionFunc = b =>
            {
                if (sessionState == RiotSessionState.SignedInKnown)
                {
                    return new RiotSessionProbe(RiotSessionState.SignedInKnown, sessionUser);
                }

                // Simulate Riot taking 600ms after DELETE before reporting SignedOut.
                if (b.UtcNow - signedOutAt < TimeSpan.FromMilliseconds(600))
                {
                    return new RiotSessionProbe(RiotSessionState.SignedInKnown, sessionUser);
                }

                return new RiotSessionProbe(RiotSessionState.SignedOut);
            },
            SendSignOutFunc = b =>
            {
                sessionState = RiotSessionState.SignedOut;
                signedOutAt = b.UtcNow;
                return new RiotSignOutResponse(true, 204);
            },
            OnStartRiotClient = (b, info) =>
            {
                if (!string.IsNullOrEmpty(info.Arguments))
                {
                    productLaunchAt = b.UtcNow;
                }
            },
            ProbeLoginFieldsFunc = (_, h, _) =>
                new CredentialFieldProbe(h, null, null, HasFields: true, ElevationBlocked: false, ManualChallenge: false),
            MonitorPostSubmitFunc = (_, _, _, _) => new LoginResult(LoginOutcome.Success)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(1, backend.TerminateGameCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
        Assert.Equal(1, backend.SignOutCalls);
        Assert.Equal(1, backend.FillAndSubmitCalls);
        Assert.Equal("TargetUser", backend.LastSubmittedUsername);
        Assert.NotNull(productLaunchAt);
        // Must wait for SignedOut (600ms) + SignOutDiskFlushGrace (600ms) before starting next launch.
        Assert.True(productLaunchAt!.Value - signedOutAt >= TimeSpan.FromMilliseconds(1200));
    }

    [Fact]
    public async Task SwitchAccounts_DeleteReturns404WhenAlreadySignedOut_ProceedsCleanly()
    {
        var hwnd = new IntPtr(0x2222);
        var isSignedIn = true;
        var probeCount = 0;

        var backend = new FakeRiotAutomationBackend
        {
            AnyRiotClientProcessRunning = true,
            FindWindowFunc = _ => hwnd,
            ProbeSessionFunc = _ =>
            {
                probeCount++;
                // Initial probe sees OtherUser; once DELETE runs (or 404 probe), session is SignedOut.
                return isSignedIn && probeCount == 1
                    ? new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser")
                    : new RiotSessionProbe(RiotSessionState.SignedOut);
            },
            SendSignOutFunc = _ =>
            {
                isSignedIn = false;
                return new RiotSignOutResponse(false, 404);
            },
            ProbeLoginFieldsFunc = (_, h, _) =>
                new CredentialFieldProbe(h, null, null, HasFields: true, ElevationBlocked: false, ManualChallenge: false),
            MonitorPostSubmitFunc = (_, _, _, _) => new LoginResult(LoginOutcome.Success)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(1, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
        Assert.Equal(1, backend.FillAndSubmitCalls);
    }

    [Fact]
    public async Task SwitchAccounts_DeleteFailsWhileStillSignedIn_DoesNotKillRiotAndReturnsSignOutRequired()
    {
        var hwnd = new IntPtr(0x3333);
        var backend = new FakeRiotAutomationBackend
        {
            AnyRiotClientProcessRunning = true,
            FindWindowFunc = _ => hwnd,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser"),
            SendSignOutFunc = _ => new RiotSignOutResponse(false, 500)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.RiotSignOutRequired, result.Outcome);
        Assert.Equal(2, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
        Assert.Empty(backend.StartedProcesses);
        Assert.Equal(hwnd, backend.LastBroughtWindow);
    }

    [Fact]
    public async Task SwitchAccounts_SessionRefusesToClearAfterRetries_NeverKillsRiotAndReturnsSignOutRequired()
    {
        var hwnd = new IntPtr(0x4444);
        var backend = new FakeRiotAutomationBackend
        {
            AnyRiotClientProcessRunning = true,
            FindWindowFunc = _ => hwnd,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser"),
            SendSignOutFunc = _ => new RiotSignOutResponse(true, 204)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.RiotSignOutRequired, result.Outcome);
        Assert.Equal(2, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
        Assert.Empty(backend.StartedProcesses);
        Assert.Equal(hwnd, backend.LastBroughtWindow);
    }

    [Fact]
    public async Task SwitchAccounts_MatchAppearsWhileRestoringSession_DoesNotCloseIt()
    {
        var backend = new FakeRiotAutomationBackend
        {
            ProbeSessionFunc = b => b.StartedProcesses.Count == 0
                ? new RiotSessionProbe(RiotSessionState.Unknown)
                : new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser"),
            OnStartRiotClient = (b, _) => b.GameMatchRunning = true
        };

        var result = await CreateService(backend).SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.GameStillRunning, result.Outcome);
        Assert.Equal(0, backend.TerminateGameCalls);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Empty(Assert.Single(backend.StartedProcesses).Arguments);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchAccounts_MatchAppearsDuringSignOut_DoesNotRetry(bool accepted)
    {
        var backend = new FakeRiotAutomationBackend
        {
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser"),
            SendSignOutFunc = b =>
            {
                b.GameMatchRunning = true;
                return new RiotSignOutResponse(accepted, accepted ? 204 : 500);
            }
        };

        var result = await CreateService(backend).SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.GameStillRunning, result.Outcome);
        Assert.Equal(1, backend.SignOutCalls);
        Assert.Empty(backend.StartedProcesses);
    }

    private static FakeRiotAutomationBackend CreateStalledLoginBackend() => new()
    {
        ProbeSessionFunc = b => b.SignOutCalls == 0
            ? new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser")
            : new RiotSessionProbe(RiotSessionState.SignedOut),
        SendSignOutFunc = _ => new RiotSignOutResponse(true, 204)
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchAccounts_GameStartsBeforeOrDuringRestart_DoesNotRelaunch(bool beforeRestart)
    {
        var backend = CreateStalledLoginBackend();
        if (beforeRestart) backend.OnStartRiotClient = (b, _) => b.GameMatchRunning = true;
        else backend.OnTerminateRiotClient = b => b.GameMatchRunning = true;

        var result = await CreateService(backend).SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.GameStillRunning, result.Outcome);
        Assert.Equal(beforeRestart ? 0 : 1, backend.TerminateRiotClientCalls);
        Assert.Single(backend.StartedProcesses);
        Assert.Equal(0, backend.FillAndSubmitCalls);
    }

    [Fact]
    public async Task SwitchAccounts_ManualVerificationAppearsAtRestartDeadline_LeavesClientOpen()
    {
        var backend = CreateStalledLoginBackend();
        DateTime? launched = null;
        backend.OnStartRiotClient = (b, _) => launched ??= b.UtcNow;
        backend.FindWindowFunc = _ => new IntPtr(123);
        backend.ProbeLoginFieldsFunc = (b, window, checkManual) =>
            new CredentialFieldProbe(window, null, null, false, false,
                checkManual && b.UtcNow - launched >= RiotAutomationTimings.Default.PostSignOutRestartThreshold);

        var result = await CreateService(backend).SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.ManualVerificationRequired, result.Outcome);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
        Assert.Single(backend.StartedProcesses);
        Assert.Equal(0, backend.FillAndSubmitCalls);
    }

    [Fact]
    public async Task SwitchAccounts_CancelledDuringRestart_DoesNotRelaunch()
    {
        using var cts = new CancellationTokenSource();
        var backend = CreateStalledLoginBackend();
        backend.OnTerminateRiotClient = _ => cts.Cancel();

        var result = await CreateService(backend).SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret", cancellationToken: cts.Token);

        Assert.Equal(LoginOutcome.Cancelled, result.Outcome);
        Assert.Single(backend.StartedProcesses);
        Assert.Equal(0, backend.FillAndSubmitCalls);
    }

    [Fact]
    public async Task SwitchAccounts_CancelledDuringInitialProbe_DoesNotStartClient()
    {
        using var cts = new CancellationTokenSource();
        var backend = new FakeRiotAutomationBackend
        {
            ProbeSessionFunc = _ =>
            {
                cts.Cancel();
                return new RiotSessionProbe(RiotSessionState.Unknown);
            }
        };

        var result = await CreateService(backend).SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret", cancellationToken: cts.Token);

        Assert.Equal(LoginOutcome.Cancelled, result.Outcome);
        Assert.Empty(backend.StartedProcesses);
    }

    [Fact]
    public async Task SwitchAccounts_ReentrantLaunchIsRejectedUntilConfirmationReturns()
    {
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var opGg = new OpGgRankProvider();
        using var api = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = new LcuClientService(null, () => false);
        var protector = new DpapiSecretProtector();
        var backend = new FakeRiotAutomationBackend
        {
            GameMatchRunning = true,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser"),
            CanCloseMatch = true
        };
        var vm = new MainViewModel(store, settings, protector, CreateService(backend),
            new RankSyncService(opGg, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance)
        {
            Settings = new AppSettings { RiotClientPath = _fakeRiotClientPath }
        };
        var account = new AccountRecord { Alias = "A", Username = "user", ProtectedPasswordBase64 = protector.Protect("test") };
        await store.SaveAllAsync([account]);
        await vm.ReloadAccountsAsync();
        var prompts = 0;
        var nested = Task.CompletedTask;
        vm.ConfirmDialogAsync = (_, _) =>
        {
            if (++prompts == 1) nested = vm.SwitchAccountByIdAsync(account.Id);
            return prompts > 1;
        };

        await vm.SwitchAccountByIdAsync(account.Id);
        await nested;
        Assert.Equal(1, prompts);
        Assert.False(vm.IsSwitching);
        Assert.Equal(0, backend.TerminateGameCalls);
        await vm.SwitchAccountByIdAsync(account.Id);
        Assert.Equal(2, prompts);
        Assert.Equal(1, backend.TerminateGameCalls);
        Assert.False(backend.GameMatchRunning);
        Assert.Equal(1, backend.SignOutCalls);
        Assert.False(vm.IsSwitching);
        Assert.Empty(backend.StartedProcesses);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchAccounts_ReusedOrUnreadableProcessId_DoesNotInheritConsent(bool readable)
    {
        var backend = new FakeRiotAutomationBackend
        {
            GameMatchRunning = true,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser")
        };
        if (!readable) backend.Match = backend.Match with { StartedUtc = null };
        var approved = backend.GetRunningMatches();
        if (readable) backend.Match = backend.Match with { StartedUtc = DateTime.UnixEpoch.AddSeconds(1) };

        var result = await CreateService(backend).SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret",
            approved, progress: null, cancellationToken: default);

        Assert.Equal(LoginOutcome.GameStillRunning, result.Outcome);
        Assert.Equal(0, backend.TerminateGameCalls);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Empty(backend.StartedProcesses);
    }

    [Fact]
    public async Task SwitchAccounts_GameMatchStillRunning_AbortsBeforeCallingSignOut()
    {
        var backend = new FakeRiotAutomationBackend
        {
            AnyRiotClientProcessRunning = true,
            GameMatchRunning = true,
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser")
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret",
            backend.GetRunningMatches(), progress: null, cancellationToken: default);

        Assert.Equal(LoginOutcome.GameStillRunning, result.Outcome);
        Assert.Equal(1, backend.TerminateGameCalls);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
        Assert.Empty(backend.StartedProcesses);
    }

    [Fact]
    public async Task SwitchAccounts_StuckSignedOutWithoutLoginFields_RestartsRiotOnceAndLogsIn()
    {
        var startUtc = new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc);
        var hwnd = new IntPtr(0x5555);
        var signedIn = true;
        var restarted = false;

        var backend = new FakeRiotAutomationBackend(startUtc)
        {
            AnyRiotClientProcessRunning = true,
            FindWindowFunc = _ => hwnd,
            ProbeSessionFunc = _ => signedIn
                ? new RiotSessionProbe(RiotSessionState.SignedInKnown, "OtherUser")
                : new RiotSessionProbe(RiotSessionState.SignedOut),
            SendSignOutFunc = _ =>
            {
                signedIn = false;
                return new RiotSignOutResponse(true, 204);
            },
            OnTerminateRiotClient = _ => restarted = true,
            ProbeLoginFieldsFunc = (_, h, _) => restarted
                ? new CredentialFieldProbe(h, null, null, HasFields: true, ElevationBlocked: false, ManualChallenge: false)
                : new CredentialFieldProbe(h, null, null, HasFields: false, ElevationBlocked: false, ManualChallenge: false),
            MonitorPostSubmitFunc = (_, _, _, _) => new LoginResult(LoginOutcome.Success)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "TargetUser", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(1, backend.SignOutCalls);
        Assert.Equal(1, backend.TerminateRiotClientCalls);
        Assert.Equal(2, backend.StartedProcesses.Count);
        Assert.All(backend.StartedProcesses, p =>
            Assert.Equal("--launch-product=league_of_legends --launch-patchline=live", p.Arguments));
        Assert.Equal(1, backend.FillAndSubmitCalls);
    }

    [Fact]
    public async Task SignedOutFreshLaunch_OpensRiotSeesFieldsLaunchesProductAndLogsIn()
    {
        var hwnd = new IntPtr(0x6666);
        var bareLaunched = false;

        var backend = new FakeRiotAutomationBackend
        {
            AnyRiotClientProcessRunning = false,
            ProbeSessionFunc = _ => bareLaunched
                ? new RiotSessionProbe(RiotSessionState.SignedOut)
                : new RiotSessionProbe(RiotSessionState.Unknown),
            OnStartRiotClient = (b, info) =>
            {
                if (string.IsNullOrEmpty(info.Arguments))
                {
                    bareLaunched = true;
                    b.AnyRiotClientProcessRunning = true;
                }
            },
            FindWindowFunc = _ => bareLaunched ? hwnd : IntPtr.Zero,
            ProbeLoginFieldsFunc = (_, h, _) =>
                new CredentialFieldProbe(h, null, null, HasFields: true, ElevationBlocked: false, ManualChallenge: false),
            MonitorPostSubmitFunc = (_, _, _, _) => new LoginResult(LoginOutcome.Success)
        };
        var service = CreateService(backend);

        var result = await service.SwitchAndLaunchGameAsync(
            RiotGame.LeagueOfLegends, _fakeRiotClientPath, "FreshUser", "secret");

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(2, backend.StartedProcesses.Count);
        Assert.Equal(string.Empty, backend.StartedProcesses[0].Arguments);
        Assert.Equal("--launch-product=league_of_legends --launch-patchline=live", backend.StartedProcesses[1].Arguments);
        Assert.Equal(1, backend.FillAndSubmitCalls);
        Assert.Equal("FreshUser", backend.LastSubmittedUsername);
        Assert.Equal(0, backend.SignOutCalls);
        Assert.Equal(0, backend.TerminateRiotClientCalls);
    }

    private RiotClientAutomationService CreateService(FakeRiotAutomationBackend backend) =>
        new(_paths, backend, RiotAutomationTimings.Default);

    private sealed class FakeRiotAutomationBackend(DateTime? initialUtc = null) : IRiotAutomationBackend
    {
        public DateTime UtcNow { get; set; } = initialUtc ?? new DateTime(2026, 12, 13, 19, 0, 0, DateTimeKind.Utc);
        public bool GameMatchRunning { get; set; }
        public GameProcessIdentity Match { get; set; } = new(101, DateTime.UnixEpoch);
        public bool AnyRiotClientProcessRunning { get; set; }
        public List<ProcessStartInfo> StartedProcesses { get; } = [];
        public int TerminateGameCalls { get; private set; }
        public int TerminateRiotClientCalls { get; private set; }
        public int SignOutCalls { get; private set; }
        public int BringToFrontCalls { get; private set; }
        public int FillAndSubmitCalls { get; private set; }
        public IntPtr LastBroughtWindow { get; private set; }
        public string? LastSubmittedUsername { get; private set; }

        public Func<FakeRiotAutomationBackend, RiotGame, bool>? GameStartedFunc { get; set; }
        public Func<FakeRiotAutomationBackend, RiotGame, bool>? GameBootstrappingFunc { get; set; }
        public Func<FakeRiotAutomationBackend, RiotSessionProbe>? ProbeSessionFunc { get; set; }
        public Func<FakeRiotAutomationBackend, RiotSignOutResponse>? SendSignOutFunc { get; set; }
        public bool CanCloseMatch { get; init; }
        public Action<FakeRiotAutomationBackend>? OnTerminateRiotClient { get; set; }
        public Action<FakeRiotAutomationBackend, ProcessStartInfo>? OnStartRiotClient { get; set; }
        public Func<FakeRiotAutomationBackend, IntPtr>? FindWindowFunc { get; set; }
        public Func<FakeRiotAutomationBackend, IntPtr, bool, CredentialFieldProbe>? ProbeLoginFieldsFunc { get; set; }
        public Func<FakeRiotAutomationBackend, RiotGame, IntPtr, TimeSpan, LoginResult>? MonitorPostSubmitFunc { get; set; }

        public IReadOnlyList<GameProcessIdentity> GetRunningMatches() => GameMatchRunning ? [Match] : [];
        public bool IsGameStarted(RiotGame game) => GameStartedFunc?.Invoke(this, game) ?? false;
        public bool IsGameBootstrapping(RiotGame game) => GameBootstrappingFunc?.Invoke(this, game) ?? false;
        public bool IsAnyRiotClientProcessRunning() => AnyRiotClientProcessRunning;

        public Task<RiotSessionProbe> ProbeSessionAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ProbeSessionFunc?.Invoke(this) ?? new RiotSessionProbe(RiotSessionState.Unknown));
        }

        public Task<RiotSignOutResponse> SendSignOutAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SignOutCalls++;
            return Task.FromResult(SendSignOutFunc?.Invoke(this) ?? new RiotSignOutResponse(false, 404));
        }

        public Task TerminateGameProcessesAsync(IReadOnlyList<GameProcessIdentity> approvedMatches, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TerminateGameCalls++;
            if (CanCloseMatch && approvedMatches.Contains(Match)) GameMatchRunning = false;
            return Task.CompletedTask;
        }

        public Task TerminateRiotClientAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TerminateRiotClientCalls++;
            OnTerminateRiotClient?.Invoke(this);
            return Task.CompletedTask;
        }

        public void StartRiotClient(ProcessStartInfo startInfo)
        {
            StartedProcesses.Add(startInfo);
            OnStartRiotClient?.Invoke(this, startInfo);
        }

        public IntPtr FindRiotClientWindow() => FindWindowFunc?.Invoke(this) ?? IntPtr.Zero;

        public void BringWindowToFront(IntPtr hwnd)
        {
            BringToFrontCalls++;
            LastBroughtWindow = hwnd;
        }

        public void WakeAccessibility(IntPtr hwnd) { }

        public CredentialFieldProbe ProbeLoginFields(IntPtr hwnd, bool checkManualChallenge) =>
            ProbeLoginFieldsFunc?.Invoke(this, hwnd, checkManualChallenge)
            ?? new CredentialFieldProbe(hwnd, null, null, HasFields: false, ElevationBlocked: false, ManualChallenge: false);

        public Task FillAndSubmitAsync(
            IntPtr hwnd,
            AutomationElement? usernameBox,
            AutomationElement? passwordBox,
            string username,
            string password,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FillAndSubmitCalls++;
            LastSubmittedUsername = username;
            return Task.CompletedTask;
        }

        public Task<LoginResult> MonitorPostSubmitAsync(
            RiotGame game,
            IntPtr hwnd,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(MonitorPostSubmitFunc?.Invoke(this, game, hwnd, timeout) ?? new LoginResult(LoginOutcome.Timeout));
        }

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            UtcNow += delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(50);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void SelectCredentialCandidateIndices_FrenchLabels_SelectsUsernameAndPassword()
    {
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "Nom d'utilisateur", "username", "", false, true, false, 100, 200, 300, 40),
            new(1, "Mot de passe", "password", "", true, true, false, 100, 260, 300, 40)
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 0, 0, 1280, 720);

        Assert.Equal(0, userIdx);
        Assert.Equal(1, passIdx);
    }

    [Fact]
    public void SelectCredentialCandidateIndices_UnlabeledWithIsOffscreenInsideWindow_StillSelectsBoth()
    {
        // Chromium at 125% scaling can momentarily mark visible inputs IsOffscreen=true while bounds lie inside the window.
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "", "", "", false, false, false, 10, 10, 100, 20), // disabled hidden helper
            new(1, "", "", "", false, true, true, 120, 220, 280, 36),   // username
            new(2, "", "", "", true, true, true, 120, 280, 280, 36)     // password
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 50, 50, 1000, 750);

        Assert.Equal(1, userIdx);
        Assert.Equal(2, passIdx);
    }

    [Fact]
    public void SelectCredentialCandidateIndices_NoIsPasswordFlag_UsesVerticalOrderFallback()
    {
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "", "", "", false, true, false, 120, 300, 280, 36), // lower box (password)
            new(1, "", "", "", false, true, false, 120, 220, 280, 36)  // upper box (username)
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 0, 0, 1280, 720);

        Assert.Equal(1, userIdx);
        Assert.Equal(0, passIdx);
    }

    [Fact]
    public void SelectCredentialCandidateIndices_ExcludesTrulyOffscreenInputsOutsideWindow()
    {
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "Username", "", "", false, true, true, -500, -500, 200, 30),
            new(1, "Password", "", "", true, true, true, 2000, 2000, 200, 30)
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 100, 100, 1000, 700);

        Assert.Null(userIdx);
        Assert.Null(passIdx);
    }

    [Fact]
    public void EnsureTargetStillForegroundOrThrow_AbortsImmediatelyWhenFocusLost()
    {
        var targetHwnd = new IntPtr(0x1234);

        // Focus retained -> no exception
        RiotClientAutomationService.EnsureTargetStillForegroundOrThrow(targetHwnd, h => h == targetHwnd);

        // Focus stolen by another window -> throws immediately before SendInput
        var ex = Record.Exception(() =>
            RiotClientAutomationService.EnsureTargetStillForegroundOrThrow(targetHwnd, _ => false));
        Assert.NotNull(ex);
    }

    [Fact]
    public void IsTrustedRiotLoopbackCertificate_ValidatesLoopbackAndRiotSubjectOrIssuer()
    {
        using var rsa = RSA.Create(2048);
        var riotReq = new CertificateRequest("CN=rclient, O=Riot Games", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var riotCert = riotReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        var otherReq = new CertificateRequest("CN=unrelated-local-app", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var otherCert = otherReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        Assert.True(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://127.0.0.1:2999/lol-summoner"), riotCert));
        Assert.False(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://example.com:2999/lol-summoner"), riotCert));
        Assert.False(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://127.0.0.1:2999/lol-summoner"), otherCert));
        Assert.False(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://127.0.0.1:2999/lol-summoner"), null));
    }

    [Theory]
    [InlineData(" Shared ", null, "StatusCliAccountAmbiguous")]
    [InlineData("SHARED", RiotGame.Valorant, "StatusCliAccountAmbiguous")]
    [InlineData("alpha", null, "StatusCliAccountAmbiguous")]
    [InlineData("Amber#EUW", null, "StatusCliAccountAmbiguous")]
    [InlineData("Private#NA1", null, "StatusCliAccountNotFound")]
    [InlineData("", null, "StatusCliMissingTarget")]
    [InlineData("11111111-2222-3333-4444-555555555555", null, "StatusCliAccountNotFound")]
    [InlineData("beta", RiotGame.LeagueOfLegends, "StatusCliGameDisabled")]
    [InlineData("beta", (RiotGame)123, "StatusCliInvalidGame")]
    public async Task DirectLaunch_UnsafeTargetNeverTouchesRiot(string target, RiotGame? game, string error)
    {
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var opGg = new OpGgRankProvider();
        using var api = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = new LcuClientService(null, () => false);
        var protector = new DpapiSecretProtector();
        var probes = 0;
        var backend = new FakeRiotAutomationBackend
        {
            ProbeSessionFunc = _ =>
            {
                probes++;
                return new RiotSessionProbe(RiotSessionState.SignedInKnown, "beta");
            },
            GameStartedFunc = (_, _) => true
        };
        var localization = new LocalizationService();
        var vm = new MainViewModel(store, settings, protector, CreateService(backend),
            new RankSyncService(opGg, api, icons, protector), lcu, localization, NullTrayIconService.Instance)
        {
            Settings = new AppSettings { RiotClientPath = _fakeRiotClientPath, StreamerModeEnabled = true }
        };
        await store.SaveAllAsync([
            new AccountRecord { Alias = "Shared", Username = "alpha", RiotId = "Amber#EUW" },
            new AccountRecord { Alias = "SHARED", Username = "beta", Game = RiotGame.Valorant },
            new AccountRecord { Alias = "Alpha", Username = "gamma", RiotId = "AMBER#euw" },
            new AccountRecord { Alias = "11111111-2222-3333-4444-555555555555", Username = "delta" }
        ]);
        await vm.ReloadAccountsAsync();

        Assert.False(await vm.SwitchAccountByIdentifierAsync(target, game));
        Assert.Equal(0, probes);
        Assert.Equal(StatusBannerKind.Warning, vm.StatusKind);
        Assert.Equal(localization.GetString(error), vm.StatusMessage);
        if (target.Length > 0) Assert.DoesNotContain(target.Trim(), vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.All(vm.AllAccounts, a => Assert.Null(a.Record.LastUsedUtc));
        if (target == "beta")
        {
            await vm.SwitchAccountByIdAsync(vm.AllAccounts[1].Id, game);
            Assert.Equal(0, probes);
            Assert.Equal(localization.GetString(error), vm.StatusMessage);
        }
    }

    [Theory]
    [InlineData("dual", null, RiotGame.Valorant)]
    [InlineData(" DUal ", "lol", RiotGame.LeagueOfLegends)]
    [InlineData("Agent#EUW", "league_of_legends", RiotGame.LeagueOfLegends)]
    [InlineData("11111111-2222-3333-4444-555555555555", "VALO", RiotGame.Valorant)]
    [InlineData("dual", "0", null)]
    [InlineData("dual", "unknown", null)]
    [InlineData("dual", "", null)]
    public async Task DirectLaunch_CliAndIpcChooseTheSameEnabledGame(string target, string? game, RiotGame? expected)
    {
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var opGg = new OpGgRankProvider();
        using var api = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = new LcuClientService(null, () => false);
        var protector = new DpapiSecretProtector();
        RiotGame? observed = null;
        var backend = new FakeRiotAutomationBackend
        {
            ProbeSessionFunc = _ => new RiotSessionProbe(RiotSessionState.SignedInKnown, "dual"),
            GameStartedFunc = (_, selected) =>
            {
                observed = selected;
                return true;
            }
        };
        var vm = new MainViewModel(store, settings, protector, CreateService(backend),
            new RankSyncService(opGg, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance)
        {
            Settings = new AppSettings { RiotClientPath = _fakeRiotClientPath }
        };
        var account = new AccountRecord
        {
            Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            Alias = "Dual",
            Username = "dual",
            RiotId = "Agent#EUW"
        };
        account.SetEnabledGames(true, true, RiotGame.Valorant);
        await store.SaveAllAsync([new AccountRecord { Alias = account.Id.ToString(), Username = "other" }, account]);
        await vm.ReloadAccountsAsync();

        var request = Assert.IsType<CliLaunchRequest>(CliLaunchHelper.TryParseLaunchArgs(
            game is null ? ["--launch", target] : ["--launch", target, "--game", game]));
        var ipc = request.ToIpcCommand();
        vm.IsSwitching = true;
        var status = vm.StatusMessage;
        Assert.False(await vm.SwitchAccountByRequestAsync(request));
        Assert.Equal(status, vm.StatusMessage);
        Assert.Null(observed);
        vm.IsSwitching = false;

        foreach (var launch in new[] { request, CliLaunchRequest.Parse(ipc.Target, ipc.Game), CliLaunchRequest.Parse(target, game) })
        {
            observed = null;
            Assert.Equal(expected.HasValue, await vm.SwitchAccountByRequestAsync(launch));
            Assert.Equal(expected, observed);
            Assert.Equal(expected.HasValue ? StatusBannerKind.Success : StatusBannerKind.Warning, vm.StatusKind);
            Assert.Null(vm.AllAccounts[0].Record.LastUsedUtc);
        }
    }
}
