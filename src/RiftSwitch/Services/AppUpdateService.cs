using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using RiftSwitch.Storage;

namespace RiftSwitch.Services;

public enum UpdateStatus
{
    UpToDate,
    StagedAndReady,
    DownloadAvailableReadOnly,
    Failed
}

public sealed record ReleaseInfo(
    string TagName,
    Version Version,
    string ReleaseUrl,
    string ExeDownloadUrl,
    string Sha256DownloadUrl);

public sealed class StagedUpdateMetadata
{
    public string Version { get; set; } = string.Empty;
    public string TagName { get; set; } = string.Empty;
    public string StagedExePath { get; set; } = string.Empty;
    public string ExpectedSha256 { get; set; } = string.Empty;
    public string ReleaseUrl { get; set; } = string.Empty;
    public bool RequiresManualRetry { get; set; }
}

public sealed record ApplyUpdateRequest(
    int TargetPid,
    string TargetExePath,
    bool Relaunch,
    bool Minimized,
    string? CustomDataDir);

public sealed record UpdateCheckResult(
    UpdateStatus Status,
    string VersionText,
    string? ReleaseUrl = null,
    StagedUpdateMetadata? StagedUpdate = null,
    string? ErrorMessage = null);

/// <summary>
/// Checks GitHub Releases for newer portable RiftSwitch builds, downloads and verifies SHA-256 checksums,
/// stages updates locally, and coordinates safe atomic binary replacement.
/// </summary>
public sealed class AppUpdateService : IDisposable
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/VictorCESIVA/RiftSwitch/releases/latest";
    public const string AssetExeName = "RiftSwitch-win-x64.exe";
    public const string AssetSha256Name = "RiftSwitch-win-x64.exe.sha256";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly HashSet<string> NonAppExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dotnet.exe",
        "testhost.exe",
        "testhost.x86.exe",
        "vstest.console.exe"
    };

    private readonly AppPaths _paths;
    private readonly string? _currentExe;
    private readonly Func<ProcessStartInfo, bool> _startHelper;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _checkGate = new(1, 1);

    public AppUpdateService(AppPaths paths, HttpClient? httpClient = null)
        : this(paths, Environment.ProcessPath, StartHelper, httpClient)
    {
    }

    internal AppUpdateService(
        AppPaths paths, string? currentExe, Func<ProcessStartInfo, bool> startHelper, HttpClient? httpClient = null)
    {
        _paths = paths;
        _currentExe = currentExe;
        _startHelper = startHelper;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(120)
            };
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"RiftSwitch/{GetCurrentVersion().ToString(3)}");
            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            _ownsHttpClient = true;
        }
    }

    private static bool StartHelper(ProcessStartInfo info)
    {
        using var helper = Process.Start(info);
        return helper is not null;
    }

    public static Version GetCurrentVersion()
    {
        var raw = Assembly.GetExecutingAssembly().GetName().Version;
        return raw is null ? new Version(1, 0, 0) : NormalizeVersion(raw);
    }

    public static Version NormalizeVersion(Version version) =>
        new(Math.Max(0, version.Major), Math.Max(0, version.Minor), Math.Max(0, version.Build));

    public static bool TryParseReleaseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        if (cleaned.Contains('-') || cleaned.Contains('+'))
        {
            return false;
        }

        var parts = cleaned.Split('.');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out var major) || major < 0 ||
            !int.TryParse(parts[1], out var minor) || minor < 0)
        {
            return false;
        }

        var build = 0;
        if (parts.Length == 3 && (!int.TryParse(parts[2], out build) || build < 0))
        {
            return false;
        }

        version = new Version(major, minor, build);
        return true;
    }

    public static bool IsNewerVersion(Version candidate, Version current) =>
        NormalizeVersion(candidate) > NormalizeVersion(current);

    public static bool IsTrustedGitHubDownloadUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = uri.Host;
        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static ReleaseInfo? ParseLatestReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            var tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() : null;

            if (!TryParseReleaseVersion(tagName, out var version) || !IsTrustedGitHubDownloadUrl(htmlUrl))
            {
                return null;
            }

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? exeUrl = null;
            string? shaUrl = null;
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || !IsTrustedGitHubDownloadUrl(url))
                {
                    continue;
                }

                if (string.Equals(name, AssetExeName, StringComparison.OrdinalIgnoreCase))
                {
                    exeUrl = url;
                }
                else if (string.Equals(name, AssetSha256Name, StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = url;
                }
            }

            if (string.IsNullOrWhiteSpace(exeUrl) || string.IsNullOrWhiteSpace(shaUrl))
            {
                return null;
            }

            return new ReleaseInfo(tagName!, version, htmlUrl!, exeUrl, shaUrl);
        }
        catch
        {
            return null;
        }
    }

    public static bool TryParseSha256File(string? content, out string hexSha256)
    {
        hexSha256 = string.Empty;
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var token = content.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(token) || token.Length != 64)
        {
            return false;
        }

        foreach (var ch in token)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        hexSha256 = token.ToUpperInvariant();
        return true;
    }

    public static async Task<bool> VerifyFileSha256Async(
        string filePath,
        string expectedHexSha256,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        await using var stream = File.OpenRead(filePath);
        return await VerifySha256Async(stream, expectedHexSha256, cancellationToken);
    }

    private static async Task<bool> VerifySha256Async(Stream stream, string expected, CancellationToken cancellationToken)
    {
        return TryParseSha256File(expected, out var normalized) &&
               Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)) == normalized;
    }

    public static bool IsRunningAsPortableSingleFileExe(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath) ||
            !processPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = Path.GetFileName(processPath);
        if (NonAppExecutableNames.Contains(fileName))
        {
            return false;
        }

        var directory = Path.GetDirectoryName(processPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        // Dev/debug builds run beside RiftSwitch.dll; published single-file executables do not.
        return !File.Exists(Path.Combine(directory, "RiftSwitch.dll"));
    }

    private bool CanApplyUpdate()
    {
        try
        {
            return _currentExe is not null && IsRunningAsPortableSingleFileExe(_currentExe) &&
                   (File.GetAttributes(_currentExe) & FileAttributes.ReadOnly) == 0 &&
                   CanWriteToDirectory(Path.GetDirectoryName(_currentExe));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool CanWriteToDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return false;
        }

        var probePath = Path.Combine(directoryPath, $".riftswitch_write_probe_{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(probePath))
            {
            }

            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryParseApplyUpdateArgs(IReadOnlyList<string>? args, out ApplyUpdateRequest request)
    {
        request = new ApplyUpdateRequest(0, string.Empty, false, false, null);
        if (args is null || args.Count == 0)
        {
            return false;
        }

        var hasApplyFlag = false;
        var targetPid = 0;
        string? targetExe = null;
        var relaunch = false;
        var minimized = false;
        string? dataDir = null;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            if (string.Equals(arg, "--apply-update", StringComparison.OrdinalIgnoreCase))
            {
                hasApplyFlag = true;
            }
            else if (string.Equals(arg, "--relaunch", StringComparison.OrdinalIgnoreCase))
            {
                relaunch = true;
            }
            else if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
            {
                minimized = true;
            }
            else if (TryReadOptionValue(args, ref i, "--target-pid", out var pidStr) &&
                     int.TryParse(pidStr, out var parsedPid))
            {
                targetPid = parsedPid;
            }
            else if (TryReadOptionValue(args, ref i, "--target-exe", out var exeVal))
            {
                targetExe = exeVal;
            }
            else if (TryReadOptionValue(args, ref i, "--data-dir", out var dirVal))
            {
                dataDir = dirVal;
            }
        }

        if (!hasApplyFlag || targetPid <= 0 || string.IsNullOrWhiteSpace(targetExe))
        {
            return false;
        }

        request = new ApplyUpdateRequest(targetPid, targetExe.Trim().Trim('"'), relaunch, minimized, dataDir);
        return true;
    }

    public static string? ParseCleanupUpdateArg(IReadOnlyList<string>? args)
    {
        if (args is null || args.Count == 0)
        {
            return null;
        }

        for (var i = 0; i < args.Count; i++)
        {
            if (TryReadOptionValue(args, ref i, "--cleanup-update", out var value))
            {
                return value.Trim().Trim('"');
            }
        }

        return null;
    }

    private static bool TryReadOptionValue(IReadOnlyList<string> args, ref int index, string optionName, out string value)
    {
        var arg = args[index];
        if (string.Equals(arg, optionName, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 < args.Count && !string.IsNullOrWhiteSpace(args[index + 1]))
            {
                index++;
                value = args[index];
                return true;
            }
        }
        else if (arg.StartsWith(optionName + "=", StringComparison.OrdinalIgnoreCase))
        {
            value = arg[(optionName.Length + 1)..];
            return !string.IsNullOrWhiteSpace(value);
        }

        value = string.Empty;
        return false;
    }

    internal static bool SwapExecutableFiles(
        string sourceExePath,
        string targetExePath,
        int maxAttempts = 25,
        int retryDelayMs = 200)
    {
        if (string.IsNullOrWhiteSpace(sourceExePath) ||
            string.IsNullOrWhiteSpace(targetExePath) ||
            !File.Exists(sourceExePath))
        {
            return false;
        }

        var targetDir = Path.GetDirectoryName(targetExePath);
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            return false;
        }

        // Keep the installed file in place until the adjacent copy is complete and flushed.
        var copyPath = Path.Combine(targetDir, Path.GetRandomFileName());
        var ownsCopy = false;
        try
        {
            Directory.CreateDirectory(targetDir);
            using (var source = File.OpenRead(sourceExePath))
            using (var copy = new FileStream(copyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsCopy = true;
                source.CopyTo(copy);
                copy.Flush(flushToDisk: true);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(copyPath, targetExePath, overwrite: true);
                    ownsCopy = false;
                    return true;
                }
                catch (Exception ex) when (attempt < maxAttempts && ex is (IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(Math.Max(0, retryDelayMs));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (ownsCopy)
            {
                TryDeleteFileSafe(copyPath);
            }
        }
    }

    public static int ExecuteApplyUpdateHelper(ApplyUpdateRequest request)
    {
        var sourceExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(sourceExe) || !File.Exists(sourceExe))
        {
            return 1;
        }

        try
        {
            using var targetProc = Process.GetProcessById(request.TargetPid);
            if (!targetProc.HasExited)
            {
                targetProc.WaitForExit(15_000);
            }
        }
        catch
        {
            // Target process already exited or cannot be queried directly; SwapExecutableFiles retries safely.
        }

        if (!SwapExecutableFiles(sourceExe, request.TargetExePath))
        {
            return 1;
        }

        if (request.Relaunch)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = request.TargetExePath,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(request.TargetExePath) ?? string.Empty
                };
                psi.ArgumentList.Add("--cleanup-update");
                psi.ArgumentList.Add(sourceExe);
                if (request.Minimized)
                {
                    psi.ArgumentList.Add("--minimized");
                }
                if (!string.IsNullOrWhiteSpace(request.CustomDataDir))
                {
                    psi.ArgumentList.Add("--data-dir");
                    psi.ArgumentList.Add(request.CustomDataDir);
                }

                Process.Start(psi);
            }
            catch
            {
                // Swapped successfully even if relaunch fails.
            }
        }

        return 0;
    }

    internal async Task<bool> TryApplyOnStartupAsync(
        IReadOnlyList<string> args, bool enabled, CliLaunchRequest? launch, bool minimized, Func<bool> isGameRunning)
    {
        var staged = await LoadStagedMetadataAsync(CancellationToken.None);
        if (staged is null)
        {
            return false;
        }

        if (!IsPendingUpdate(staged, GetCurrentVersion()))
        {
            ClearStagedFilesSafe(staged);
            return false;
        }

        // A helper relaunch must not trigger another update or discard an account shortcut.
        if (!enabled || staged.RequiresManualRetry || launch is not null || ParseCleanupUpdateArg(args) is not null ||
            !IsRunningAsPortableSingleFileExe(_currentExe) || isGameRunning())
        {
            return false;
        }

        return await LaunchStagedUpdateHelperAsync(staged, relaunch: true, minimized: minimized, customDataDir: null);
    }

    private bool IsPendingUpdate(StagedUpdateMetadata staged, Version currentVersion) =>
        TryMatchStagedExecutable(staged, out var stagedVersion) &&
        IsNewerVersion(stagedVersion, currentVersion) && File.Exists(staged.StagedExePath);

    public async Task<StagedUpdateMetadata?> TryGetValidStagedUpdateAsync(
        Version? currentVersion = null,
        CancellationToken cancellationToken = default)
    {
        var staged = await LoadStagedMetadataAsync(cancellationToken);
        if (staged is null || !IsPendingUpdate(staged, currentVersion ?? GetCurrentVersion()))
        {
            return null;
        }

        try
        {
            if (await VerifyFileSha256Async(staged.StagedExePath, staged.ExpectedSha256, cancellationToken))
            {
                return staged;
            }

            ClearStagedFilesSafe(staged);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporarily locked payload can be checked again later.
            return null;
        }
    }

    public async Task<UpdateCheckResult> CheckAndStageUpdateAsync(
        bool allowDownload = true,
        CancellationToken cancellationToken = default)
    {
        await _checkGate.WaitAsync(cancellationToken);
        try
        {
            return await CheckAndStageUpdateCoreAsync(allowDownload, cancellationToken);
        }
        finally
        {
            _checkGate.Release();
        }
    }

    private async Task<UpdateCheckResult> CheckAndStageUpdateCoreAsync(
        bool allowDownload,
        CancellationToken cancellationToken)
    {
        var current = GetCurrentVersion();

        ReleaseInfo? release;
        try
        {
            using var metaCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            metaCts.CancelAfter(TimeSpan.FromSeconds(15));

            using var response = await _httpClient.GetAsync(LatestReleaseApiUrl, metaCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(UpdateStatus.Failed, current.ToString(3), ErrorMessage: $"HTTP {(int)response.StatusCode}");
            }

            var json = await response.Content.ReadAsStringAsync(metaCts.Token);
            release = ParseLatestReleaseJson(json);
            if (release is null)
            {
                return new UpdateCheckResult(UpdateStatus.Failed, current.ToString(3), ErrorMessage: "Invalid GitHub release payload.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, current.ToString(3), ErrorMessage: ex.Message);
        }

        if (!IsNewerVersion(release.Version, current))
        {
            ClearStagedFilesSafe(await LoadStagedMetadataAsync(cancellationToken));
            return new UpdateCheckResult(UpdateStatus.UpToDate, current.ToString(3), release.ReleaseUrl);
        }

        if (!allowDownload || !CanApplyUpdate())
        {
            return new UpdateCheckResult(UpdateStatus.DownloadAvailableReadOnly, release.Version.ToString(3), release.ReleaseUrl);
        }

        var existingStaged = await TryGetValidStagedUpdateAsync(current, cancellationToken);
        if (existingStaged is not null && existingStaged.TagName != release.TagName)
        {
            ClearStagedFilesSafe(existingStaged);
            existingStaged = null;
        }

        var partPath = Path.Combine(_paths.UpdatesDirectory, $"RiftSwitch-{release.TagName}.exe.part");
        var finalExePath = Path.Combine(_paths.UpdatesDirectory, $"RiftSwitch-{release.TagName}.exe");

        try
        {
            using var shaResponse = await _httpClient.GetAsync(release.Sha256DownloadUrl, cancellationToken);
            if (!shaResponse.IsSuccessStatusCode ||
                !IsTrustedGitHubDownloadUrl(shaResponse.RequestMessage?.RequestUri?.AbsoluteUri))
            {
                return new UpdateCheckResult(UpdateStatus.Failed, release.Version.ToString(3), release.ReleaseUrl, ErrorMessage: "Failed to fetch SHA-256 checksum.");
            }

            var shaContent = await shaResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!TryParseSha256File(shaContent, out var expectedSha256))
            {
                return new UpdateCheckResult(UpdateStatus.Failed, release.Version.ToString(3), release.ReleaseUrl, ErrorMessage: "Invalid SHA-256 checksum file.");
            }

            if (existingStaged is not null)
            {
                if (string.Equals(existingStaged.ExpectedSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new UpdateCheckResult(UpdateStatus.StagedAndReady, existingStaged.Version, release.ReleaseUrl, existingStaged);
                }
                ClearStagedFilesSafe(existingStaged);
            }

            Directory.CreateDirectory(_paths.UpdatesDirectory);
            using (var exeResponse = await _httpClient.GetAsync(release.ExeDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                if (!exeResponse.IsSuccessStatusCode ||
                    !IsTrustedGitHubDownloadUrl(exeResponse.RequestMessage?.RequestUri?.AbsoluteUri))
                {
                    return new UpdateCheckResult(UpdateStatus.Failed, release.Version.ToString(3), release.ReleaseUrl, ErrorMessage: $"HTTP {(int)exeResponse.StatusCode}");
                }

                await using var netStream = await exeResponse.Content.ReadAsStreamAsync(cancellationToken);
                await using var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await netStream.CopyToAsync(fileStream, cancellationToken);
            }

            var verified = await VerifyFileSha256Async(partPath, expectedSha256, cancellationToken);
            if (!verified)
            {
                TryDeleteFileSafe(partPath);
                return new UpdateCheckResult(UpdateStatus.Failed, release.Version.ToString(3), release.ReleaseUrl, ErrorMessage: "SHA-256 checksum mismatch.");
            }

            File.Move(partPath, finalExePath, overwrite: true);

            var metadata = new StagedUpdateMetadata
            {
                Version = release.Version.ToString(3),
                TagName = release.TagName,
                StagedExePath = finalExePath,
                ExpectedSha256 = expectedSha256,
                ReleaseUrl = release.ReleaseUrl
            };

            await SaveStagedMetadataAsync(metadata, cancellationToken);
            return new UpdateCheckResult(UpdateStatus.StagedAndReady, metadata.Version, metadata.ReleaseUrl, metadata);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            TryDeleteFileSafe(partPath);
            return new UpdateCheckResult(UpdateStatus.Failed, release.Version.ToString(3), release.ReleaseUrl, ErrorMessage: ex.Message);
        }
    }

    public async Task<bool> LaunchStagedUpdateHelperAsync(
        StagedUpdateMetadata staged,
        bool relaunch,
        bool minimized,
        string? customDataDir,
        CancellationToken cancellationToken = default)
    {
        var targetExe = _currentExe;
        if (targetExe is null || !CanApplyUpdate())
        {
            return false;
        }

        await _checkGate.WaitAsync(cancellationToken);
        try
        {
            var pending = await LoadStagedMetadataAsync(cancellationToken);
            if (pending is null || !IsPendingUpdate(pending, GetCurrentVersion()) ||
                !string.Equals(pending.StagedExePath, staged.StagedExePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(pending.ExpectedSha256, staged.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // File.OpenRead denies writes and deletion until the helper starts.
            var path = Path.GetFullPath(pending.StagedExePath);
            await using var payload = File.OpenRead(path);
            if (!await VerifySha256Async(payload, pending.ExpectedSha256, cancellationToken))
            {
                return false;
            }

            // Once the helper starts, this process exits and cannot observe a failed swap.
            if (!pending.RequiresManualRetry)
            {
                pending.RequiresManualRetry = true;
                await SaveStagedMetadataAsync(pending, cancellationToken);
            }

            var psi = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = false,
                WorkingDirectory = _paths.UpdatesDirectory
            };
            psi.ArgumentList.Add("--apply-update");
            psi.ArgumentList.Add("--target-pid");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add("--target-exe");
            psi.ArgumentList.Add(targetExe);

            if (relaunch)
            {
                psi.ArgumentList.Add("--relaunch");
            }
            if (minimized)
            {
                psi.ArgumentList.Add("--minimized");
            }
            if (!string.IsNullOrWhiteSpace(customDataDir))
            {
                psi.ArgumentList.Add("--data-dir");
                psi.ArgumentList.Add(customDataDir);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return _startHelper(psi);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _checkGate.Release();
        }
    }

    private async Task<StagedUpdateMetadata?> LoadStagedMetadataAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(_paths.StagedUpdateMetadataPath))
            {
                return null;
            }

            await using var stream = File.OpenRead(_paths.StagedUpdateMetadataPath);

            return await JsonSerializer.DeserializeAsync<StagedUpdateMetadata>(stream, JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private async Task SaveStagedMetadataAsync(StagedUpdateMetadata metadata, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.UpdatesDirectory);
        var tempPath = _paths.StagedUpdateMetadataPath + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, metadata, JsonOptions, cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        File.Move(tempPath, _paths.StagedUpdateMetadataPath, overwrite: true);
    }

    private void ClearStagedFilesSafe(StagedUpdateMetadata? staged)
    {
        TryDeleteFileSafe(_paths.StagedUpdateMetadataPath);
        if (staged is not null && TryMatchStagedExecutable(staged, out _))
        {
            TryDeleteFileSafe(staged.StagedExePath);
        }
    }

    private bool TryMatchStagedExecutable(StagedUpdateMetadata staged, out Version version) =>
        TryParseReleaseVersion(staged.Version, out version) &&
        TryParseReleaseVersion(staged.TagName, out var tagVersion) && tagVersion == version &&
        !string.Equals(staged.StagedExePath, _currentExe, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(staged.StagedExePath, Path.Combine(_paths.UpdatesDirectory, $"RiftSwitch-{staged.TagName}.exe"),
            StringComparison.OrdinalIgnoreCase);

    private static void TryDeleteFileSafe(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore locked or missing file during cleanup.
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }

        _checkGate.Dispose();
    }
}
