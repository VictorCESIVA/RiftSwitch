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
    public void FromArgs_DefaultsToAppDataWhenMissingOrEmpty()
    {
        var expectedDefault = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RiftSwitch");

        var fromNull = AppPaths.FromArgs(null);
        Assert.False(fromNull.IsCustomDataDirectory);
        Assert.Equal(expectedDefault, fromNull.RootDirectory);

        var fromOtherFlags = AppPaths.FromArgs(["--minimized", "--data-dir", "   "]);
        Assert.False(fromOtherFlags.IsCustomDataDirectory);
        Assert.Equal(expectedDefault, fromOtherFlags.RootDirectory);
    }
}
