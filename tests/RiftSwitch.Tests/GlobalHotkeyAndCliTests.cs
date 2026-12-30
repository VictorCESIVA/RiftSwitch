using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Input;
using RiftSwitch.Models;
using RiftSwitch.Services;
using RiftSwitch.Storage;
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

        Assert.Equal(new CliLaunchRequest("A", RiotGame.Valorant),
            CliLaunchHelper.TryParseLaunchArgs(["--GAME=VaLo", "--LAUNCH", "A"]));
        Assert.Null(CliLaunchHelper.TryParseLaunchArgs(["--minimized"]));
        Assert.Null(CliLaunchHelper.TryParseLaunchArgs(["--game", "lol"]));
    }

    [Theory]
    [InlineData("--launch A --game")]
    [InlineData("--launch A --game=")]
    [InlineData("--launch A --game --minimized")]
    [InlineData("--game --launch A")]
    [InlineData("--launch A --game val0")]
    [InlineData("--launch A --game=lol --game=valorant")]
    [InlineData("--launch A --game=lol --game lol")]
    [InlineData("--launch A --game nope --game lol")]
    [InlineData("--launch A --game 1")]
    public void InvalidGame_RemainsInvalidWhenForwardedToAnotherInstance(string commandLine)
    {
        var parsed = Assert.IsType<CliLaunchRequest>(CliLaunchHelper.TryParseLaunchArgs(commandLine.Split(' ')));
        Assert.True(parsed.InvalidGame);
        var wire = JsonSerializer.Serialize(parsed.ToIpcCommand());
        var command = Assert.IsType<IpcCommand>(JsonSerializer.Deserialize<IpcCommand>(wire));
        Assert.Null(command.Target);
        Assert.True(CliLaunchRequest.Parse(command.Target, command.Game).InvalidGame);
    }

    [Theory]
    [InlineData("--launch")]
    [InlineData("--launch= --game lol")]
    [InlineData("--launch --game valorant")]
    [InlineData("--launch A --launch B")]
    public void MissingOrRepeatedLaunchTarget_NeverSelectsAnAccount(string commandLine)
    {
        var parsed = Assert.IsType<CliLaunchRequest>(CliLaunchHelper.TryParseLaunchArgs(commandLine.Split(' ')));
        Assert.Empty(parsed.AccountTarget);
        Assert.True(string.IsNullOrEmpty(parsed.ToIpcCommand().Target));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Test Data\")]
    [InlineData(@"C:\Test Data\\")]
    [InlineData(@"C:\Test Data")]
    public void DesktopShortcutService_CustomDataDirectorySurvivesWindowsArgumentParsing(string directory)
    {
        var id = Guid.NewGuid();
        var args = DesktopShortcutService.BuildLaunchArguments(id, RiotGame.Valorant, directory);
        var argv = CommandLineToArgvW("RiftSwitch.exe " + args, out var count);
        Assert.NotEqual(IntPtr.Zero, argv);
        try
        {
            var parsed = Enumerable.Range(1, count - 1)
                .Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!)
                .ToArray();
            Assert.Equal(directory, AppPaths.ParseDataDirectoryArg(parsed));
            Assert.Equal(new CliLaunchRequest(id.ToString("D"), RiotGame.Valorant), CliLaunchHelper.TryParseLaunchArgs(parsed));
        }
        finally
        {
            LocalFree(argv);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [Fact]
    public void DesktopShortcutService_BuildsExpectedArgumentsAndFileNames()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var args = DesktopShortcutService.BuildLaunchArguments(id, RiotGame.Valorant, @"C:\Test Data");
        Assert.Equal($"--launch {id:D}", DesktopShortcutService.BuildLaunchArguments(id, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => DesktopShortcutService.BuildLaunchArguments(id, (RiotGame)77, null));
        Assert.Equal("--launch 11111111-2222-3333-4444-555555555555 --game valorant --data-dir \"C:\\Test Data\"", args);

        var single = new AccountRecord { Id = id, Alias = "Main:EUW?" };
        Assert.Equal("RiftSwitch - MainEUW.lnk", DesktopShortcutService.BuildShortcutFileName(single, RiotGame.LeagueOfLegends));

        var multi = new AccountRecord { Id = id, Alias = "Dual" };
        multi.SetEnabledGames(true, true, RiotGame.LeagueOfLegends);
        Assert.Equal("RiftSwitch - Dual (VALORANT).lnk", DesktopShortcutService.BuildShortcutFileName(multi, RiotGame.Valorant));
    }
}
