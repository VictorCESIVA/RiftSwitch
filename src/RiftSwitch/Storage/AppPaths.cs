using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RiftSwitch.Storage;

/// <summary>
/// Centralizes %APPDATA%\RiftSwitch\ (config/accounts) and %LOCALAPPDATA%\RiftSwitch\ (cache/updates/logs),
/// or an isolated root folder when --data-dir is specified.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? rootDirectory = null)
    {
        var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RiftSwitch");
        IsCustomDataDirectory = !string.IsNullOrWhiteSpace(rootDirectory);
        RootDirectory = IsCustomDataDirectory
            ? Path.GetFullPath(rootDirectory!.Trim())
            : defaultRoot;

        // Ownership follows the accounts directory, even when --data-dir explicitly names the default.
        var instanceRoot = Path.TrimEndingDirectorySeparator(RootDirectory);
        if (!string.Equals(instanceRoot, defaultRoot, StringComparison.OrdinalIgnoreCase))
        {
            var bytes = Encoding.UTF8.GetBytes(instanceRoot.ToUpperInvariant());
            InstanceNameSuffix = "_" + Convert.ToHexString(SHA256.HashData(bytes))[..16];
        }

        LocalRootDirectory = IsCustomDataDirectory
            ? RootDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RiftSwitch");

        AccountsFilePath = Path.Combine(RootDirectory, "accounts.json");
        AccountsBackupFilePath = Path.Combine(RootDirectory, "accounts.json.bak");
        SettingsFilePath = Path.Combine(RootDirectory, "settings.json");
        IconCacheDirectory = Path.Combine(LocalRootDirectory, "cache", "icons");
        UpdatesDirectory = Path.Combine(LocalRootDirectory, "updates");
        StagedUpdateMetadataPath = Path.Combine(UpdatesDirectory, "staged.json");
        DiagnosticLogPath = Path.Combine(LocalRootDirectory, "last-login.log");
        CrashLogPath = Path.Combine(LocalRootDirectory, "crash.log");
        LeagueMainProfileDirectory = Path.Combine(RootDirectory, "lol-main-profile");
        LeagueOriginalBackupPath = Path.Combine(LeagueMainProfileDirectory, "PersistedSettings.original.bak");
        LeaguePreviousBackupPath = Path.Combine(LeagueMainProfileDirectory, "PersistedSettings.previous.bak");
    }

    public bool IsCustomDataDirectory { get; }
    internal string InstanceNameSuffix { get; } = string.Empty;
    public string RootDirectory { get; }
    public string LocalRootDirectory { get; }
    public string AccountsFilePath { get; }
    public string AccountsBackupFilePath { get; }
    public string SettingsFilePath { get; }
    public string IconCacheDirectory { get; }
    public string UpdatesDirectory { get; }
    public string StagedUpdateMetadataPath { get; }
    public string DiagnosticLogPath { get; }
    public string CrashLogPath { get; }
    public string LeagueMainProfileDirectory { get; }
    // The old unscoped PersistedSettings.json has no verifiable owner. Leave it untouched.
    public string GetLeagueProfilePath(Guid accountId) =>
        Path.Combine(LeagueMainProfileDirectory, $"PersistedSettings.{accountId:N}.json");
    public string LeagueOriginalBackupPath { get; }
    public string LeaguePreviousBackupPath { get; }

    public static AppPaths FromArgs(IReadOnlyList<string>? args) =>
        new(ParseDataDirectoryArg(args));

    public static string? ParseDataDirectoryArg(IReadOnlyList<string>? args)
    {
        if (args is null || args.Count == 0)
        {
            return null;
        }

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            if (string.Equals(arg, "--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count && !string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    return args[i + 1].Trim().Trim('"');
                }
            }
            else if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                var value = arg["--data-dir=".Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(LocalRootDirectory);
        Directory.CreateDirectory(IconCacheDirectory);
    }
}
