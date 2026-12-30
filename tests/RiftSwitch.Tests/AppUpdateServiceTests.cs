using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RiftSwitch.Localization;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class AppUpdateServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;

    public AppUpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchUpdateTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
        Directory.CreateDirectory(_paths.UpdatesDirectory);
    }

    [Fact]
    public void TryParseReleaseVersion_ParsesValidTagsAndRejectsPrereleases()
    {
        Assert.True(AppUpdateService.TryParseReleaseVersion("v1.3.0", out var v130));
        Assert.Equal(new Version(1, 3, 0), v130);

        Assert.True(AppUpdateService.TryParseReleaseVersion("V2.4", out var v240));
        Assert.Equal(new Version(2, 4, 0), v240);

        Assert.True(AppUpdateService.IsNewerVersion(v130, new Version(1, 2, 0)));
        Assert.False(AppUpdateService.IsNewerVersion(new Version(1, 2, 0), new Version(1, 2, 0)));

        Assert.False(AppUpdateService.TryParseReleaseVersion("v1.3.0-beta.1", out _));
        Assert.False(AppUpdateService.TryParseReleaseVersion("invalid", out _));
    }

    [Fact]
    public void ParseLatestReleaseJson_ValidatesTrustedAssetsAndRejectsDraftOrPrerelease()
    {
        const string validJson = """
        {
          "tag_name": "v1.3.0",
          "html_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/tag/v1.3.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "RiftSwitch-win-x64.exe",
              "browser_download_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/download/v1.3.0/RiftSwitch-win-x64.exe"
            },
            {
              "name": "RiftSwitch-win-x64.exe.sha256",
              "browser_download_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/download/v1.3.0/RiftSwitch-win-x64.exe.sha256"
            }
          ]
        }
        """;

        var info = AppUpdateService.ParseLatestReleaseJson(validJson);
        Assert.NotNull(info);
        Assert.Equal("v1.3.0", info!.TagName);
        Assert.Equal(new Version(1, 3, 0), info.Version);

        var untrustedUrlJson = validJson.Replace("https://github.com", "https://evil.example.com");
        Assert.Null(AppUpdateService.ParseLatestReleaseJson(untrustedUrlJson));

        var httpUrlJson = validJson.Replace("https://github.com", "http://github.com");
        Assert.Null(AppUpdateService.ParseLatestReleaseJson(httpUrlJson));

        var draftJson = validJson.Replace("\"draft\": false", "\"draft\": true");
        Assert.Null(AppUpdateService.ParseLatestReleaseJson(draftJson));

        var prereleaseJson = validJson.Replace("\"prerelease\": false", "\"prerelease\": true");
        Assert.Null(AppUpdateService.ParseLatestReleaseJson(prereleaseJson));
    }

    [Fact]
    public async Task Sha256ParsingAndVerification_DetectsValidAndTamperedFiles()
    {
        var payloadPath = Path.Combine(_tempDir, "sample.bin");
        var bytes = Encoding.UTF8.GetBytes("RiftSwitch update payload");
        await File.WriteAllBytesAsync(payloadPath, bytes);

        var expectedHex = Convert.ToHexString(SHA256.HashData(bytes));
        Assert.True(AppUpdateService.TryParseSha256File($"{expectedHex}  RiftSwitch-win-x64.exe\r\n", out var parsed));
        Assert.Equal(expectedHex, parsed);
        Assert.True(await AppUpdateService.VerifyFileSha256Async(payloadPath, parsed));

        await File.WriteAllBytesAsync(payloadPath, Encoding.UTF8.GetBytes("Tampered payload"));
        Assert.False(await AppUpdateService.VerifyFileSha256Async(payloadPath, parsed));

        Assert.False(AppUpdateService.TryParseSha256File("not-a-hash", out _));
    }

    [Fact]
    public void CliArgParsing_ParsesApplyAndCleanupArgumentsWithSpaces()
    {
        var targetExe = @"C:\Games Tools\RiftSwitch\RiftSwitch-win-x64.exe";
        var customData = @"C:\Users\Test User\RiftData";

        Assert.True(AppUpdateService.TryParseApplyUpdateArgs(
            ["--apply-update", "--target-pid", "4242", "--target-exe", targetExe, "--relaunch", "--minimized", "--data-dir", customData],
            out var req));

        Assert.Equal(4242, req.TargetPid);
        Assert.Equal(targetExe, req.TargetExePath);
        Assert.True(req.Relaunch);
        Assert.True(req.Minimized);
        Assert.Equal(customData, req.CustomDataDir);

        var stagedFile = Path.Combine(_paths.UpdatesDirectory, "RiftSwitch-v1.3.0.exe");
        Assert.Equal(stagedFile, AppUpdateService.ParseCleanupUpdateArg(["--cleanup-update", stagedFile]));
    }

    [Fact]
    public void SwapExecutableFiles_ReplacesTargetFileAtomically()
    {
        var targetDir = Path.Combine(_tempDir, "install");
        Directory.CreateDirectory(targetDir);

        var sourceExe = Path.Combine(_paths.UpdatesDirectory, "RiftSwitch-v1.3.0.exe");
        File.WriteAllText(sourceExe, "new-binary-v1.3.0");

        var targetExe = Path.Combine(targetDir, "RiftSwitch-win-x64.exe");
        File.WriteAllText(targetExe, "old-binary-v1.2.0");

        Assert.True(AppUpdateService.SwapExecutableFiles(sourceExe, targetExe, maxAttempts: 2, retryDelayMs: 10));
        Assert.Equal("new-binary-v1.3.0", File.ReadAllText(targetExe));
        Assert.False(File.Exists(targetExe + ".new"));
        Assert.False(File.Exists(targetExe + ".old"));
    }

    [Fact]
    public void SwapExecutableFiles_LeavesUnrelatedNeighborsAloneOnSuccessAndFailure()
    {
        var source = StageUpdate().StagedExePath;
        var target = Path.Combine(_tempDir, "My RiftSwitch.exe");
        File.WriteAllText(target, "installed");
        File.WriteAllText(target + ".new", "unrelated");
        File.WriteAllText(target + ".old", "saved copy");

        using (File.OpenRead(target))
        {
            Assert.False(AppUpdateService.SwapExecutableFiles(source, target, maxAttempts: 2, retryDelayMs: 0));
            Assert.Equal("installed", File.ReadAllText(target));
            Assert.Equal("saved copy", File.ReadAllText(target + ".old"));
            Assert.Equal("unrelated", File.ReadAllText(target + ".new"));
            Assert.Equal(3, Directory.GetFiles(_tempDir).Length);
        }

        Assert.True(AppUpdateService.SwapExecutableFiles(source, target));
        Assert.Equal("updated", File.ReadAllText(target));
        Assert.Equal("updated", File.ReadAllText(source));
        Assert.Equal("saved copy", File.ReadAllText(target + ".old"));
        Assert.Equal("unrelated", File.ReadAllText(target + ".new"));
        Assert.Equal(3, Directory.GetFiles(_tempDir).Length);
    }

    [Fact]
    public async Task LockedStagedPayload_IsUnavailableWithoutDiscardingThePendingUpdate()
    {
        var staged = StageUpdate();
        var target = Path.Combine(_tempDir, "My RiftSwitch.exe");
        File.WriteAllText(target, "installed");
        var starts = 0;
        using var updater = new AppUpdateService(_paths, target, _ => { starts++; return true; });
        using (File.Open(staged.StagedExePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(await updater.TryGetValidStagedUpdateAsync());
            Assert.False(await updater.TryApplyOnStartupAsync([], true, null, false, () => false));
        }

        Assert.Equal(0, starts);
        Assert.NotNull(await updater.TryGetValidStagedUpdateAsync());
    }

    [Fact]
    public async Task StartupCleanup_PreservesUnrelatedFilesInTheUpdateDirectory()
    {
        var staged = StageUpdate("0.1.0");
        File.WriteAllText(staged.StagedExePath + ".old", "unrelated");
        var other = Path.Combine(_paths.UpdatesDirectory, "RiftSwitch-v2.0.0.exe");
        File.WriteAllText(other, "unrelated");
        using var updater = new AppUpdateService(_paths);
        Assert.False(await updater.TryApplyOnStartupAsync(["--cleanup-update", other],
            false, null, false, () => false));

        Assert.False(File.Exists(staged.StagedExePath));
        Assert.False(File.Exists(_paths.StagedUpdateMetadataPath));
        Assert.Equal("unrelated", File.ReadAllText(staged.StagedExePath + ".old"));
        Assert.Equal("unrelated", File.ReadAllText(other));
    }

    [Fact]
    public async Task ValidDigestOutsideTheUpdateDirectory_DoesNotPermitLaunchOrCleanup()
    {
        var target = Path.Combine(_tempDir, "My RiftSwitch.exe");
        File.WriteAllText(target, "installed");
        var staged = StageUpdate();
        var other = Path.Combine(_tempDir, Path.GetFileName(staged.StagedExePath));
        File.Copy(staged.StagedExePath, other);
        staged.StagedExePath = other;
        var starts = 0;
        using var updater = new AppUpdateService(_paths, target, _ => { starts++; return true; });

        Assert.False(await updater.LaunchStagedUpdateHelperAsync(staged, true, false, null));
        Assert.False(await updater.TryApplyOnStartupAsync(["--cleanup-update", other], false, null, false, () => false));
        Assert.Equal(0, starts);
        Assert.Equal("updated", File.ReadAllText(other));
    }

    [Fact]
    public async Task Restart_RechecksTheFileEvenAfterItWasVerifiedForTheBanner()
    {
        var target = Path.Combine(_tempDir, "My RiftSwitch.exe");
        File.WriteAllText(target, "installed");
        var calls = 0;
        using var updater = new AppUpdateService(_paths, target, _ => { calls++; return true; });
        StageUpdate();
        var staged = Assert.IsType<StagedUpdateMetadata>(await updater.TryGetValidStagedUpdateAsync());
        File.WriteAllText(staged.StagedExePath, "changed");

        Assert.False(await updater.LaunchStagedUpdateHelperAsync(staged, true, false, null));
        Assert.Equal(0, calls);
        Assert.Equal("installed", File.ReadAllText(target));
    }

    [Fact]
    public async Task Restart_HoldsTheVerifiedFileOpenThroughLaunchAndPreservesArguments()
    {
        var target = Path.Combine(_tempDir, "My RiftSwitch.exe");
        File.WriteAllText(target, "installed");
        var staged = StageUpdate();
        var customRoot = Path.Combine(_tempDir, "custom root");
        ProcessStartInfo? captured = null;
        Exception? writeError = null;
        Exception? deleteError = null;
        using var updater = new AppUpdateService(_paths, target, info =>
        {
            captured = info;
            writeError = Record.Exception(() => File.WriteAllText(info.FileName, "changed"));
            deleteError = Record.Exception(() => File.Delete(info.FileName));
            return true;
        });

        Assert.True(await updater.LaunchStagedUpdateHelperAsync(staged, true, true, customRoot));
        Assert.IsType<IOException>(writeError);
        Assert.IsType<IOException>(deleteError);
        Assert.NotNull(captured);
        Assert.Equal(staged.StagedExePath, captured.FileName);
        Assert.False(captured.UseShellExecute);
        Assert.True(AppUpdateService.TryParseApplyUpdateArgs(captured.ArgumentList, out var request));
        Assert.Equal(new ApplyUpdateRequest(Environment.ProcessId, target, true, true, customRoot), request);
        File.Delete(staged.StagedExePath);
    }

    [Fact]
    public async Task Startup_LeavesTheUpdatePendingForADirectLaunchAndAppliesOnAnOrdinaryStart()
    {
        var target = Path.Combine(_tempDir, "My RiftSwitch.exe");
        File.WriteAllText(target, "installed");
        File.WriteAllText(target + ".old", "unrelated");
        File.WriteAllText(target + ".new", "unrelated");
        var staged = StageUpdate();
        var starts = 0;
        using var updater = new AppUpdateService(_paths, target, _ => { starts++; return true; });
        string[] args = ["--launch=Player", "--game", "valorant"];

        Assert.False(await updater.TryApplyOnStartupAsync(args, true, CliLaunchHelper.TryParseLaunchArgs(args), true, () => false));
        Assert.False(await updater.TryApplyOnStartupAsync([], true, null, false, () => true));
        Assert.False(await updater.TryApplyOnStartupAsync([], false, null, false, () => false));
        Assert.Equal(0, starts);
        Assert.True(File.Exists(staged.StagedExePath));
        Assert.True(await updater.TryApplyOnStartupAsync([], true, null, false, () => false));
        Assert.Equal(1, starts);
        Assert.Equal("unrelated", File.ReadAllText(target + ".old"));
        Assert.Equal("unrelated", File.ReadAllText(target + ".new"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task RestartCommand_ExcludesAccountSwitchesAndOnlyShutsDownAfterHandoff(bool canStart, bool cancel)
    {
        var staged = StageUpdate();
        var target = Path.Combine(_tempDir, "My RiftSwitch.exe");
        File.WriteAllText(target, "installed");
        var releaseCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new ReleaseHandler("updated", releaseCheck.Task));
        var starts = 0;
        using var updater = new AppUpdateService(_paths, target, _ =>
        {
            starts++;
            return canStart ? true : throw new System.ComponentModel.Win32Exception("Unable to start");
        }, http);
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var handler = new StubHttpMessageHandler("");
        using var opGg = new OpGgRankProvider(handler);
        using var api = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        using var lcu = new LcuClientService(handler, () => false);
        var protector = new DpapiSecretProtector();
        var vm = new MainViewModel(store, settings, protector, new RiotClientAutomationService(_paths),
            new RankSyncService(opGg, api, icons, protector), lcu, new LocalizationService(),
            NullTrayIconService.Instance, updater, paths: _paths);
        var shutdowns = 0;
        vm.RestartForUpdateRequested += (_, _) => shutdowns++;
        vm.ApplyUpdateResult(new UpdateCheckResult(UpdateStatus.StagedAndReady, staged.Version, staged.ReleaseUrl, staged));

        // An existing switch owns the client, even if a command bypasses WPF's CanExecute.
        vm.IsSwitching = true;
        Assert.False(vm.ApplyUpdateNowCommand.CanExecute(null));
        await vm.ApplyUpdateNowCommand.ExecuteAsync(null);
        Assert.Equal(0, starts);
        Assert.True(vm.IsSwitching);
        Assert.True(vm.IsUpdateStagedReady);
        vm.IsSwitching = false;
        Assert.True(vm.ApplyUpdateNowCommand.CanExecute(null));

        // Hold the update lock with a simulated background check. IPC and tray shortcuts
        // must see the same busy state from the first await until shutdown.
        var backgroundCheck = updater.CheckAndStageUpdateAsync();
        var restart = vm.ApplyUpdateNowCommand.ExecuteAsync(null);
        Assert.False(restart.IsCompleted);
        Assert.True(vm.IsSwitching);
        Assert.True(vm.HasStatusBanner);
        if (cancel) vm.CancelSwitchCommand.Execute(null);
        releaseCheck.SetResult();
        await backgroundCheck;
        await restart;

        Assert.Equal(cancel ? 0 : 1, starts);
        Assert.Equal(canStart && !cancel ? 1 : 0, shutdowns);
        Assert.Equal(canStart && !cancel, vm.IsSwitching);
        Assert.Equal(canStart && !cancel, vm.HasStatusBanner);
        if (cancel)
        {
            Assert.True(vm.IsUpdateStagedReady);
            Assert.True(vm.ApplyUpdateNowCommand.CanExecute(null));
        }
        else if (!canStart)
        {
            Assert.False(vm.IsUpdateStagedReady);
            Assert.Null(vm.StagedUpdate);
            Assert.Equal(staged.ReleaseUrl, vm.PendingUpdateReleaseUrl);
            Assert.True(vm.HasUpdateBanner);
        }

        vm.ApplyUpdateResult(new UpdateCheckResult(UpdateStatus.UpToDate, "1.5.0"));
        Assert.False(vm.HasUpdateBanner);
        Assert.False(vm.IsUpdateStagedReady);
        Assert.Null(vm.StagedUpdate);
        Assert.Empty(vm.PendingUpdateReleaseUrl);
    }

    private StagedUpdateMetadata StageUpdate(string version = "99.0.0")
    {
        var bytes = Encoding.UTF8.GetBytes("updated");
        var staged = new StagedUpdateMetadata
        {
            Version = version, TagName = "v" + version,
            StagedExePath = Path.Combine(_paths.UpdatesDirectory, $"RiftSwitch-v{version}.exe"),
            ExpectedSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            ReleaseUrl = $"https://github.com/VictorCESIVA/RiftSwitch/releases/tag/v{version}"
        };
        File.WriteAllBytes(staged.StagedExePath, bytes);
        // v1.5.0 staged this shape before the launcher knew about manual retries.
        var legacy = new { staged.Version, staged.TagName, staged.StagedExePath, staged.ExpectedSha256, staged.ReleaseUrl };
        File.WriteAllText(_paths.StagedUpdateMetadataPath, JsonSerializer.Serialize(legacy, JsonSerializerOptions.Web));
        return staged;
    }

    [Fact]
    public void IsRunningAsPortableSingleFileExe_RejectsTestHostAndSiblingDll()
    {
        Assert.False(AppUpdateService.IsRunningAsPortableSingleFileExe(Environment.ProcessPath));

        var devDir = Path.Combine(_tempDir, "devbuild");
        Directory.CreateDirectory(devDir);
        var devExe = Path.Combine(devDir, "RiftSwitch.exe");
        File.WriteAllText(devExe, "stub");
        File.WriteAllText(Path.Combine(devDir, "RiftSwitch.dll"), "stub");
        Assert.False(AppUpdateService.IsRunningAsPortableSingleFileExe(devExe));

        var portableDir = Path.Combine(_tempDir, "portable");
        Directory.CreateDirectory(portableDir);
        var portableExe = Path.Combine(portableDir, "RiftSwitch-win-x64.exe");
        File.WriteAllText(portableExe, "stub");
        Assert.True(AppUpdateService.IsRunningAsPortableSingleFileExe(portableExe));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttemptedHandoff_DoesNotRepeatOnStartupButAllowsManualRetry(bool helperStarted)
    {
        var target = Path.Combine(_tempDir, "portable.exe");
        File.WriteAllText(target, "installed");
        StageUpdate();
        using (var first = new AppUpdateService(_paths, target, _ => helperStarted))
        {
            Assert.Equal(helperStarted, await first.TryApplyOnStartupAsync([], true, null, false, () => false));
        }

        // A helper can start but fail to replace a locked target. Reopen the unchanged launcher.
        var starts = 0;
        using var http = new HttpClient(new ReleaseHandler("updated"));
        using var next = new AppUpdateService(_paths, target, _ => { starts++; return true; }, http);
        Assert.False(await next.TryApplyOnStartupAsync([], true, null, false, () => false));
        var result = await next.CheckAndStageUpdateAsync();
        Assert.Equal(UpdateStatus.StagedAndReady, result.Status);
        Assert.False(await next.TryApplyOnStartupAsync([], true, null, false, () => false));
        Assert.Equal(0, starts);
        Assert.True(await next.LaunchStagedUpdateHelperAsync(result.StagedUpdate!, true, false, null));
        Assert.Equal(1, starts);
        Assert.Equal("installed", File.ReadAllText(target));
    }

    [Fact]
    public async Task Startup_DoesNotStartHelperIfAttemptCannotBeRecorded()
    {
        var target = Path.Combine(_tempDir, "portable.exe");
        File.WriteAllText(target, "installed");
        StageUpdate();
        var starts = 0;
        using var updater = new AppUpdateService(_paths, target, _ => { starts++; return true; });
        using (File.OpenRead(_paths.StagedUpdateMetadataPath))
        {
            Assert.False(await updater.TryApplyOnStartupAsync([], true, null, false, () => false));
        }
        Assert.Equal(0, starts);
        Assert.True(await updater.TryApplyOnStartupAsync([], true, null, false, () => false));
    }

    [Fact]
    public async Task CachedBanner_CannotRecreateAnInvalidatedUpdate()
    {
        var target = Path.Combine(_tempDir, "portable.exe");
        File.WriteAllText(target, "installed");
        var staged = StageUpdate();
        File.Delete(_paths.StagedUpdateMetadataPath);
        using var updater = new AppUpdateService(_paths, target, _ => true);

        Assert.False(await updater.LaunchStagedUpdateHelperAsync(staged, true, false, null));
        Assert.False(File.Exists(_paths.StagedUpdateMetadataPath));
    }

    [Theory]
    [InlineData("read-only")]
    [InlineData("development")]
    [InlineData("check-only")]
    public async Task CachedUpdate_RespectsCurrentInstallEligibility(string mode)
    {
        var target = Path.Combine(_tempDir, "portable.exe");
        File.WriteAllText(target, "installed");
        var staged = StageUpdate();
        if (mode == "development") File.WriteAllText(Path.Combine(_tempDir, "RiftSwitch.dll"), "library");
        if (mode == "read-only") File.SetAttributes(target, FileAttributes.ReadOnly);
        try
        {
            using var http = new HttpClient(new ReleaseHandler("updated"));
            using var updater = new AppUpdateService(_paths, target, _ => true, http);
            var result = await updater.CheckAndStageUpdateAsync(allowDownload: mode != "check-only");
            Assert.Equal(UpdateStatus.DownloadAvailableReadOnly, result.Status);
            if (mode != "check-only")
            {
                Assert.False(await updater.LaunchStagedUpdateHelperAsync(staged, true, false, null));
            }
            Assert.True(File.Exists(staged.StagedExePath));
        }
        finally
        {
            File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    [Theory]
    [InlineData("100.0.0")]
    [InlineData("99.0.0")]
    public async Task LatestRelease_ReplacesWithdrawnTagOrRepublishedPayload(string cachedVersion)
    {
        var target = Path.Combine(_tempDir, "portable.exe");
        File.WriteAllText(target, "installed");
        var cached = StageUpdate(cachedVersion);
        using var http = new HttpClient(new ReleaseHandler("fresh"));
        using var updater = new AppUpdateService(_paths, target, _ => true, http);
        Assert.True(await updater.TryApplyOnStartupAsync([], true, null, false, () => false));
        var result = await updater.CheckAndStageUpdateAsync();
        Assert.Equal(UpdateStatus.StagedAndReady, result.Status);
        Assert.Equal("99.0.0", result.VersionText);
        Assert.Equal("fresh", File.ReadAllText(result.StagedUpdate!.StagedExePath));
        Assert.False(await updater.LaunchStagedUpdateHelperAsync(cached, true, false, null));
        Assert.True(await updater.TryApplyOnStartupAsync([], true, null, false, () => false));
    }

    private const string NewerReleaseJson = """
        {
          "tag_name": "v99.0.0",
          "html_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/tag/v99.0.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "RiftSwitch-win-x64.exe",
              "browser_download_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/download/v99.0.0/RiftSwitch-win-x64.exe"
            },
            {
              "name": "RiftSwitch-win-x64.exe.sha256",
              "browser_download_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/download/v99.0.0/RiftSwitch-win-x64.exe.sha256"
            }
          ]
        }
        """;

    private sealed class ReleaseHandler(string payload, Task? beforeReply = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (beforeReply is not null) await beforeReply.WaitAsync(cancellationToken);
            var body = request.RequestUri!.AbsoluteUri switch
            {
                AppUpdateService.LatestReleaseApiUrl => NewerReleaseJson,
                var url when url.EndsWith(".sha256") => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))),
                _ => payload
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(body)
            };
        }
    }

    [Fact]
    public async Task CheckAndStageUpdateAsync_ReturnsUpToDateOrManualReadOnlyFromMockedGitHubApi()
    {
        using var http = new HttpClient(new StubHttpMessageHandler(NewerReleaseJson));
        using var updater = new AppUpdateService(_paths, http);

        var result = await updater.CheckAndStageUpdateAsync();
        Assert.Equal(UpdateStatus.DownloadAvailableReadOnly, result.Status);
        Assert.Equal("99.0.0", result.VersionText);
        Assert.Equal("https://github.com/VictorCESIVA/RiftSwitch/releases/tag/v99.0.0", result.ReleaseUrl);

        // Concurrent checks serialize cleanly via _checkGate without throwing or racing.
        var parallel = await Task.WhenAll(
            updater.CheckAndStageUpdateAsync(),
            updater.CheckAndStageUpdateAsync());
        Assert.All(parallel, r => Assert.Equal(UpdateStatus.DownloadAvailableReadOnly, r.Status));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler(string payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
    }
}
