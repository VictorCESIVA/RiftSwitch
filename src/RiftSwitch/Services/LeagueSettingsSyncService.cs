using System.IO;
using RiftSwitch.Models;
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

    public bool HasCapturedMainProfile() =>
        File.Exists(_paths.LeagueMainPersistedSettingsPath);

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

    public bool CaptureFromLeague(string? leagueInstallPath)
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
            var liveBytes = File.ReadAllBytes(livePath);
            if (liveBytes.Length == 0)
            {
                return false;
            }

            Directory.CreateDirectory(_paths.LeagueMainProfileDirectory);
            var storedPath = _paths.LeagueMainPersistedSettingsPath;
            if (File.Exists(storedPath))
            {
                var existingBytes = File.ReadAllBytes(storedPath);
                if (existingBytes.AsSpan().SequenceEqual(liveBytes))
                {
                    return true;
                }

                var storedAttrs = File.GetAttributes(storedPath);
                if ((storedAttrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(storedPath, storedAttrs & ~FileAttributes.ReadOnly);
                }
            }

            File.WriteAllBytes(storedPath, liveBytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool ApplyMainProfileReadOnly(string? leagueInstallPath)
    {
        if (!HasCapturedMainProfile() ||
            string.IsNullOrWhiteSpace(leagueInstallPath) ||
            !Directory.Exists(leagueInstallPath))
        {
            return false;
        }

        var livePath = GetLeaguePersistedSettingsPath(leagueInstallPath);
        try
        {
            var configDir = Path.GetDirectoryName(livePath);
            if (!string.IsNullOrWhiteSpace(configDir))
            {
                Directory.CreateDirectory(configDir);
            }

            Directory.CreateDirectory(_paths.LeagueMainProfileDirectory);
            if (File.Exists(livePath) && !File.Exists(_paths.LeagueOriginalBackupPath))
            {
                File.Copy(livePath, _paths.LeagueOriginalBackupPath, overwrite: false);
                var bakAttrs = File.GetAttributes(_paths.LeagueOriginalBackupPath);
                if ((bakAttrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(_paths.LeagueOriginalBackupPath, bakAttrs & ~FileAttributes.ReadOnly);
                }
            }

            _ = EnsureWritable(leagueInstallPath);
            File.Copy(_paths.LeagueMainPersistedSettingsPath, livePath, overwrite: true);
            var attrs = File.GetAttributes(livePath);
            File.SetAttributes(livePath, attrs | FileAttributes.ReadOnly);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void PrepareForLeagueLaunch(
        AccountRecord targetAccount,
        bool syncEnabled,
        string? leagueInstallPath,
        bool previousAccountWasMain)
    {
        if (!syncEnabled || string.IsNullOrWhiteSpace(leagueInstallPath))
        {
            _ = EnsureWritable(leagueInstallPath);
            return;
        }

        if (previousAccountWasMain)
        {
            _ = EnsureWritable(leagueInstallPath);
            _ = CaptureFromLeague(leagueInstallPath);
        }

        if (targetAccount.IsLeagueMain)
        {
            _ = EnsureWritable(leagueInstallPath);
        }
        else if (HasCapturedMainProfile())
        {
            _ = ApplyMainProfileReadOnly(leagueInstallPath);
        }
    }
}
