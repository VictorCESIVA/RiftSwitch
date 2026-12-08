using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using RiftSwitch.Services;
using RiftSwitch.Storage;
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
        Directory.CreateDirectory(_paths.UpdatesDirectory);
        File.WriteAllText(sourceExe, "new-binary-v1.3.0");

        var targetExe = Path.Combine(targetDir, "RiftSwitch-win-x64.exe");
        File.WriteAllText(targetExe, "old-binary-v1.2.0");

        Assert.True(AppUpdateService.SwapExecutableFiles(sourceExe, targetExe, maxAttempts: 2, retryDelayMs: 10));
        Assert.Equal("new-binary-v1.3.0", File.ReadAllText(targetExe));
        Assert.False(File.Exists(targetExe + ".new"));
        Assert.False(File.Exists(targetExe + ".old"));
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

    [Fact]
    public async Task CheckAndStageUpdateAsync_ReturnsUpToDateOrManualReadOnlyFromMockedGitHubApi()
    {
        const string newerReleaseJson = """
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

        using var http = new HttpClient(new StubHttpMessageHandler(newerReleaseJson));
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
