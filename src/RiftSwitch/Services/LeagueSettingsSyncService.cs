using System.IO;
using System.Text.Json;
using RiftSwitch.Storage;

namespace RiftSwitch.Services;

/// <summary>
/// Synchronizes League of Legends in-game settings (Config\PersistedSettings.json) from a designated Main account.
/// Keeps the Main account writable for automatic capture and locks other accounts read-only to prevent Riot cloud overwrite.
/// </summary>
public sealed class LeagueSettingsSyncService
{
    private readonly AppPaths _paths;

    public LeagueSettingsSyncService(AppPaths paths)
    {
        _paths = paths;
    }

    public string GetLeaguePersistedSettingsPath(string leagueInstallPath) =>
        Path.Combine(leagueInstallPath, "Config", "PersistedSettings.json");

    public bool HasCapturedMainProfile(Guid? mainId) =>
        mainId is { } id && File.Exists(_paths.GetLeagueProfilePath(id));

    public bool IsLeagueConfigReadOnly(string? leagueInstallPath)
    {
        if (string.IsNullOrWhiteSpace(leagueInstallPath))
        {
            return false;
        }

        var livePath = GetLeaguePersistedSettingsPath(leagueInstallPath);
        if (!File.Exists(livePath))
        {
            return false;
        }

        try
        {
            return (File.GetAttributes(livePath) & FileAttributes.ReadOnly) != 0;
        }
        catch
        {
            return false;
        }
    }

    public bool EnsureWritable(string? leagueInstallPath)
    {
        if (string.IsNullOrWhiteSpace(leagueInstallPath))
        {
            return false;
        }

        var livePath = GetLeaguePersistedSettingsPath(leagueInstallPath);
        if (!File.Exists(livePath))
        {
            return true;
        }

        try
        {
            var attrs = File.GetAttributes(livePath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(livePath, attrs & ~FileAttributes.ReadOnly);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool CaptureFromLeague(string? leagueInstallPath, Guid mainId, bool automatic = false)
    {
        if (string.IsNullOrWhiteSpace(leagueInstallPath))
        {
            return false;
        }

        var livePath = GetLeaguePersistedSettingsPath(leagueInstallPath);
        if (!File.Exists(livePath))
        {
            return false;
        }

        try
        {
            var liveBytes = ReadSettings(livePath);
            Directory.CreateDirectory(_paths.LeagueMainProfileDirectory);
            var storedPath = _paths.GetLeagueProfilePath(mainId);
            var replace = File.Exists(storedPath);
            if (replace && File.ReadAllBytes(storedPath).AsSpan().SequenceEqual(liveBytes))
            {
                return true;
            }

            // A locked file may still contain another Main's settings. Only an explicit
            // capture may adopt it when this account has no identical saved copy.
            if (automatic && (File.GetAttributes(livePath) & FileAttributes.ReadOnly) != 0) return false;

            WriteAtomically(storedPath, liveBytes, replace);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool ApplyMainProfileReadOnly(string? leagueInstallPath, Guid mainId)
    {
        if (!HasCapturedMainProfile(mainId) ||
            string.IsNullOrWhiteSpace(leagueInstallPath) ||
            !Directory.Exists(leagueInstallPath))
        {
            return false;
        }

        var livePath = GetLeaguePersistedSettingsPath(leagueInstallPath);
        try
        {
            var profile = ReadSettings(_paths.GetLeagueProfilePath(mainId));
            var live = File.Exists(livePath) ? ReadSettings(livePath) : null;
            var unchanged = live is not null && live.AsSpan().SequenceEqual(profile);
            if (live is not null && !File.Exists(_paths.LeagueOriginalBackupPath))
            {
                WriteAtomically(_paths.LeagueOriginalBackupPath, live, replace: false);
            }
            else if (live is not null && !unchanged && (File.GetAttributes(livePath) & FileAttributes.ReadOnly) == 0)
            {
                // League can exit after the final edit but before the next poll. Keep
                // those bytes without attributing them to the last player we saw.
                WriteAtomically(_paths.LeaguePreviousBackupPath, live, File.Exists(_paths.LeaguePreviousBackupPath));
            }

            if (unchanged)
            {
                File.SetAttributes(livePath, File.GetAttributes(livePath) | FileAttributes.ReadOnly);
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(livePath)!);
            WriteAtomically(livePath, profile, replace: live is not null, readOnly: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] ReadSettings(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // Parsing the stream accepts a UTF-8 BOM and leaves the original bytes intact.
        using var stream = new MemoryStream(bytes, writable: false);
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Expected a JSON object in PersistedSettings.json.");
        }

        return bytes;
    }

    private static void WriteAtomically(string path, byte[] bytes, bool replace, bool readOnly = false)
    {
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            if (readOnly)
            {
                File.SetAttributes(tempPath, FileAttributes.ReadOnly);
            }

            var attributes = replace ? File.GetAttributes(path) : FileAttributes.Normal;
            // Only applying to the live League file can temporarily release our lock.
            var unlockForReplacement = readOnly && (attributes & FileAttributes.ReadOnly) != 0;
            if (unlockForReplacement)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }

            try
            {
                // A same-directory rename also publishes the staged read-only flag.
                File.Move(tempPath, path, overwrite: replace);
            }
            catch when (unlockForReplacement)
            {
                File.SetAttributes(path, attributes);
                throw;
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.SetAttributes(tempPath, FileAttributes.Normal);
                File.Delete(tempPath);
            }
        }
    }

    public void PrepareForLeagueLaunch(
        Guid targetId,
        Guid mainId,
        string? leagueInstallPath,
        bool previousAccountWasMain)
    {
        // Check a returning Main's lock before unlocking it for the next automatic poll.
        var returningToMain = targetId == mainId;
        if ((previousAccountWasMain || (returningToMain && IsLeagueConfigReadOnly(leagueInstallPath))) &&
            !CaptureFromLeague(leagueInstallPath, mainId, automatic: true)) return;

        if (returningToMain)
        {
            _ = EnsureWritable(leagueInstallPath);
        }
        else
        {
            _ = ApplyMainProfileReadOnly(leagueInstallPath, mainId);
        }
    }
}
