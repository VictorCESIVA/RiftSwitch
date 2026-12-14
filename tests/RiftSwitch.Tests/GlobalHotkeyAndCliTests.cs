using System.Windows.Input;
using RiftSwitch.Models;
using RiftSwitch.Services;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class GlobalHotkeyAndCliTests
{
    [Theory]
    [InlineData("Ctrl+Alt+R", true, "Ctrl+Alt+R")]
    [InlineData("ctrl + shift + space", true, "Ctrl+Shift+Space")]
    [InlineData("Alt+F9", true, "Alt+F9")]
    [InlineData("R", false, "")]
    [InlineData("Ctrl+LeftCtrl", false, "")]
    [InlineData("", false, "")]
    public void TryParseHotkey_ValidatesModifiersAndKeyTokens(string input, bool expectedValid, string expectedNormalized)
    {
        var ok = GlobalHotkeyService.TryParseHotkey(input, out var mods, out var vk, out var normalized);

        Assert.Equal(expectedValid, ok);
        if (expectedValid)
        {
            Assert.NotEqual(0u, mods);
            Assert.NotEqual(0u, vk);
            Assert.Equal(expectedNormalized, normalized);
        }
        else
        {
            Assert.Equal(string.Empty, normalized);
        }
    }

    [Fact]
    public void FormatHotkey_FormatsModifiersAndIgnoresModifierOnlyKeys()
    {
        Assert.Equal("Ctrl+Alt+R", GlobalHotkeyService.FormatHotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.R));
        Assert.Equal(string.Empty, GlobalHotkeyService.FormatHotkey(ModifierKeys.None, Key.R));
        Assert.Equal(string.Empty, GlobalHotkeyService.FormatHotkey(ModifierKeys.Control, Key.LeftCtrl));
    }

    [Fact]
    public void CliLaunchHelper_ParsesSpaceAndEqualsFlags()
    {
        var req1 = CliLaunchHelper.TryParseLaunchArgs(["--launch", "Main Account", "--game", "valorant"]);
        Assert.NotNull(req1);
        Assert.Equal("Main Account", req1!.AccountTarget);
        Assert.Equal(RiotGame.Valorant, req1.GameOverride);

        var id = Guid.NewGuid().ToString("D");
        var req2 = CliLaunchHelper.TryParseLaunchArgs([$"--launch={id}", "--game=lol"]);
        Assert.NotNull(req2);
        Assert.Equal(id, req2!.AccountTarget);
        Assert.Equal(RiotGame.LeagueOfLegends, req2.GameOverride);

        Assert.Null(CliLaunchHelper.TryParseLaunchArgs(["--minimized"]));
    }

    [Fact]
    public void DesktopShortcutService_BuildsExpectedArgumentsAndFileNames()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var args = DesktopShortcutService.BuildLaunchArguments(id, RiotGame.Valorant, @"C:\Test Data");
        Assert.Equal("--launch 11111111-2222-3333-4444-555555555555 --game valorant --data-dir \"C:\\Test Data\"", args);

        var single = new AccountRecord { Id = id, Alias = "Main:EUW?" };
        Assert.Equal("RiftSwitch - MainEUW.lnk", DesktopShortcutService.BuildShortcutFileName(single, RiotGame.LeagueOfLegends));

        var multi = new AccountRecord { Id = id, Alias = "Dual" };
        multi.SetEnabledGames(true, true, RiotGame.LeagueOfLegends);
        Assert.Equal("RiftSwitch - Dual (VALORANT).lnk", DesktopShortcutService.BuildShortcutFileName(multi, RiotGame.Valorant));
    }
}
