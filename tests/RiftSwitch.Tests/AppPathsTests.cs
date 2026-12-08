using System.IO;
using RiftSwitch.Storage;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class AppPathsTests
{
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
