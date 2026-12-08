using System.IO;

namespace RiftSwitch.Storage;

/// <summary>
/// Centralizes %APPDATA%\RiftSwitch\ (or custom --data-dir) file paths.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? rootDirectory = null)
    {
        IsCustomDataDirectory = !string.IsNullOrWhiteSpace(rootDirectory);
        RootDirectory = IsCustomDataDirectory
            ? Path.GetFullPath(rootDirectory!.Trim())
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RiftSwitch");

        AccountsFilePath = Path.Combine(RootDirectory, "accounts.json");
        SettingsFilePath = Path.Combine(RootDirectory, "settings.json");
        IconCacheDirectory = Path.Combine(RootDirectory, "cache", "icons");
        UpdatesDirectory = Path.Combine(RootDirectory, "updates");
        StagedUpdateMetadataPath = Path.Combine(UpdatesDirectory, "staged.json");
    }

    public bool IsCustomDataDirectory { get; }
    public string RootDirectory { get; }
    public string AccountsFilePath { get; }
    public string SettingsFilePath { get; }
    public string IconCacheDirectory { get; }
    public string UpdatesDirectory { get; }
    public string StagedUpdateMetadataPath { get; }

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
        Directory.CreateDirectory(IconCacheDirectory);
    }
}
