using System.IO;
using RiftSwitch.Services;
using RiftSwitch.Storage;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class AppPathsTests
{
    private static (string Mutex, string ShowEvent, string Pipe) ActivationNames(AppPaths paths)
    {
        var (mutex, showEvent) = App.BuildInstanceSynchronizationNames(paths);
        return (mutex, showEvent, SingleInstanceIpcService.BuildPipeName(paths));
    }

    [Fact]
    public void SameAccountsFile_HasOneOwnerAcrossCustomPathSpellings()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"RiftSwitch-{Guid.NewGuid():N}");
        var profile = new AppPaths(temp);
        var alias = AppPaths.FromArgs(["--data-dir", temp.ToUpperInvariant() + "/child/../"]);
        Assert.Equal(profile.AccountsFilePath, alias.AccountsFilePath, ignoreCase: true);
        Assert.Equal(ActivationNames(profile), ActivationNames(alias));
        Assert.NotEqual(ActivationNames(profile), ActivationNames(new AppPaths(temp + "-other")));
    }

    [Fact]
    public void ExplicitDefaultPath_KeepsCustomModeAndUsesTheHistoricalDefaultNames()
    {
        var standard = new AppPaths();
        var explicitPath = AppPaths.FromArgs(["--data-dir", standard.RootDirectory.ToUpperInvariant() + @"\"]);
        Assert.True(explicitPath.IsCustomDataDirectory);
        Assert.Equal(explicitPath.RootDirectory, explicitPath.LocalRootDirectory);
        Assert.Equal(standard.AccountsFilePath, explicitPath.AccountsFilePath, ignoreCase: true);
        Assert.Equal(("RiftSwitch_SingleInstance_Mutex", "RiftSwitch_ShowMainWindow_Event", "RiftSwitch_IPC"),
            ActivationNames(standard));
        Assert.Equal(ActivationNames(standard), ActivationNames(explicitPath));
    }

    [Theory]
    [InlineData(@"C:\", "_28F709D79730058E")]
    [InlineData(@"C:\Temp\RiftSwitch-Profile", "_48F12118C764E3D9")]
    public void ExistingCustomProfiles_KeepHistoricalNamesIncludingDriveRoot(string path, string suffix)
    {
        Assert.Equal(("RiftSwitch_SingleInstance_Mutex" + suffix, "RiftSwitch_ShowMainWindow_Event" + suffix,
            "RiftSwitch_IPC" + suffix), ActivationNames(new AppPaths(path)));
    }

    [Fact]
    public void FromArgs_SupportsSpaceAndEqualsSyntaxAndNormalizesPath()
    {
        var tempCustom = Path.Combine(Path.GetTempPath(), "RiftSwitchCustomData_" + Guid.NewGuid().ToString("N"));

        var fromSpace = AppPaths.FromArgs(["--minimized", "--data-dir", tempCustom]);
        Assert.True(fromSpace.IsCustomDataDirectory);
        Assert.Equal(Path.GetFullPath(tempCustom), fromSpace.RootDirectory);
        Assert.Equal(Path.Combine(Path.GetFullPath(tempCustom), "accounts.json"), fromSpace.AccountsFilePath);
        Assert.Equal(Path.Combine(Path.GetFullPath(tempCustom), "settings.json"), fromSpace.SettingsFilePath);
        Assert.Equal(Path.Combine(Path.GetFullPath(tempCustom), "cache", "icons"), fromSpace.IconCacheDirectory);

        var fromEquals = AppPaths.FromArgs([$"--data-dir=\"{tempCustom}\""]);
        Assert.True(fromEquals.IsCustomDataDirectory);
        Assert.Equal(Path.GetFullPath(tempCustom), fromEquals.RootDirectory);
    }

    [Fact]
    public void FromArgs_DefaultsToRoamingForConfigAndLocalAppDataForCacheAndUpdates()
    {
        var expectedRoaming = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RiftSwitch");
        var expectedLocal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RiftSwitch");

        var fromNull = AppPaths.FromArgs(null);
        Assert.False(fromNull.IsCustomDataDirectory);
        Assert.Equal(expectedRoaming, fromNull.RootDirectory);
        Assert.Equal(expectedLocal, fromNull.LocalRootDirectory);
        Assert.Equal(Path.Combine(expectedRoaming, "accounts.json"), fromNull.AccountsFilePath);
        Assert.Equal(Path.Combine(expectedRoaming, "settings.json"), fromNull.SettingsFilePath);
        Assert.Equal(Path.Combine(expectedLocal, "cache", "icons"), fromNull.IconCacheDirectory);
        Assert.Equal(Path.Combine(expectedLocal, "updates"), fromNull.UpdatesDirectory);
        Assert.Equal(Path.Combine(expectedLocal, "last-login.log"), fromNull.DiagnosticLogPath);
        Assert.Equal(Path.Combine(expectedLocal, "crash.log"), fromNull.CrashLogPath);

        var fromOtherFlags = AppPaths.FromArgs(["--minimized", "--data-dir", "   "]);
        Assert.False(fromOtherFlags.IsCustomDataDirectory);
        Assert.Equal(expectedRoaming, fromOtherFlags.RootDirectory);
    }
}
