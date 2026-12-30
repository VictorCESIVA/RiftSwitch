using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using RiftSwitch.Models;

namespace RiftSwitch.Storage;

/// <summary>
/// Persists user settings and manages self-healing Windows startup registration under HKCU.
/// </summary>
public sealed class SettingsStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private const string RunRegistryKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "RiftSwitch";

    private readonly AppPaths _paths;

    // The UI waits synchronously for its final save. Gate holders must be able to finish without it.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stream = new FileStream(
                _paths.SettingsFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

            await using (stream.ConfigureAwait(false))
            {
                return await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken)
                    .ConfigureAwait(false) ?? throw new JsonException("Settings JSON deserialized to null.");
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AppSettings();
        }
        catch (JsonException)
        {
            // Keep the original before startup can save detected paths over it.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(_paths.SettingsFilePath, $"{_paths.SettingsFilePath}.corrupt-{Guid.NewGuid():N}");
            return new AppSettings();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _paths.EnsureDirectoriesExist();
            await JsonFile.SaveAsync(_paths.SettingsFilePath, settings, JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string BuildStartupCommand(string executablePath) =>
        $"\"{executablePath.Trim().Trim('"')}\" --minimized";

    public static string? ExtractExecutablePathFromStartupCommand(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var trimmed = commandLine.Trim();
        if (trimmed.StartsWith('"'))
        {
            var closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote > 1)
            {
                return trimmed[1..closingQuote].Trim();
            }
        }

        var exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeIndex > 0 ? trimmed[..(exeIndex + 4)].Trim() : trimmed;
    }

    public static bool IsStartupCommandMatchingExecutable(string? registeredCommand, string? expectedExecutablePath)
    {
        var registeredExe = ExtractExecutablePathFromStartupCommand(registeredCommand);
        if (string.IsNullOrWhiteSpace(registeredExe))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(expectedExecutablePath))
        {
            try
            {
                return string.Equals(
                    Path.GetFullPath(registeredExe),
                    Path.GetFullPath(expectedExecutablePath),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        return File.Exists(registeredExe);
    }

    public static void SetStartWithWindows(bool enabled, string? executablePath = null)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunRegistryKeyPath, writable: true);

        if (enabled)
        {
            var exePath = string.IsNullOrWhiteSpace(executablePath) ? Environment.ProcessPath : executablePath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(RunValueName, BuildStartupCommand(exePath));
            }
        }
        else
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// Repairs the HKCU\Run entry if the user moved the portable executable since enabling Start with Windows.
    /// </summary>
    public static void SelfHealStartWithWindowsIfEnabled(bool enabledInSettings, string? currentExecutablePath = null)
    {
        if (!enabledInSettings)
        {
            return;
        }

        var exePath = string.IsNullOrWhiteSpace(currentExecutablePath) ? Environment.ProcessPath : currentExecutablePath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKeyPath, writable: false);
            var existing = key?.GetValue(RunValueName) as string;
            if (!IsStartupCommandMatchingExecutable(existing, exePath))
            {
                SetStartWithWindows(true, exePath);
            }
        }
        catch
        {
            // Ignore registry access errors in restricted environments.
        }
    }

    public static bool IsStartWithWindowsEnabled(string? expectedExecutablePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKeyPath, writable: false);
            var raw = key?.GetValue(RunValueName) as string;
            return IsStartupCommandMatchingExecutable(raw, expectedExecutablePath);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => _gate.Dispose();
}
