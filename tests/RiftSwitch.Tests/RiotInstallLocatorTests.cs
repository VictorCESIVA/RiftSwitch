using RiftSwitch.Services;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class RiotInstallLocatorTests
{
    [Fact]
    public void ParseInstallsJson_ExtractsRiotClientAndLeagueDirectory()
    {
        const string json = """
        {
            "associated_client": {
                "C:/Riot Games/League of Legends/": "C:/Riot Games/Riot Client/RiotClientServices.exe",
                "C:/Riot Games/Teamfight Tactics/Live/": "C:/Riot Games/Riot Client/RiotClientServices.exe"
            },
            "patchlines": {
                "KeystoneFoundationLiveWin": "C:/Riot Games/Riot Client/RiotClientServices.exe"
            },
            "rc_default": "C:/Riot Games/Riot Client/RiotClientServices.exe",
            "rc_live": "C:/Riot Games/Riot Client/RiotClientServices.exe"
        }
        """;

        var parsed = RiotInstallLocator.ParseInstallsJson(json);

        Assert.Equal(@"C:\Riot Games\Riot Client\RiotClientServices.exe", parsed.RiotClientServicesPath);
        Assert.Equal(@"C:\Riot Games\League of Legends", parsed.LeagueInstallDirectory);
    }

    [Fact]
    public void ParseInstallsJson_HandlesEmptyInput()
    {
        var parsed = RiotInstallLocator.ParseInstallsJson(string.Empty);
        Assert.Null(parsed.RiotClientServicesPath);
        Assert.Null(parsed.LeagueInstallDirectory);
    }
}
