using System.IO;

namespace RiftSwitch.Storage;

/// <summary>
/// Centralizes %APPDATA%\RiftSwitch\ file paths.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? rootDirectory = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RiftSwitch")
            : rootDirectory;

        AccountsFilePath = Path.Combine(RootDirectory, "accounts.json");
        SettingsFilePath = Path.Combine(RootDirectory, "settings.json");
        IconCacheDirectory = Path.Combine(RootDirectory, "cache", "icons");
    }

    public string RootDirectory { get; }
    public string AccountsFilePath { get; }
    public string SettingsFilePath { get; }
    public string IconCacheDirectory { get; }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(IconCacheDirectory);
    }
}
