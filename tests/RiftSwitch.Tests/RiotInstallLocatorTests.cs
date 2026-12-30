using System.IO;
using System.Text.Json;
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

    [Fact]
    public void Detect_UsesValorantAssociationWhenPrimaryLauncherPathsAreStale()
    {
        var directory = Directory.CreateTempSubdirectory("RiftSwitchRiotInstallTests_");
        var manifestPath = Path.Combine(directory.FullName, "RiotClientInstalls.json");
        var launcherPath = Path.Combine(directory.FullName, "RiotClientServices.exe");
        var league = directory.CreateSubdirectory("League of Legends");

        try
        {
            File.WriteAllText(launcherPath, string.Empty);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
            {
                rc_live = Path.Combine(directory.FullName, "MissingLive.exe"),
                rc_default = Path.Combine(directory.FullName, "MissingDefault.exe"),
                associated_client = new Dictionary<string, string>
                {
                    [league.FullName] = Path.Combine(directory.FullName, "MissingLeagueLauncher.exe"),
                    [Path.Combine(directory.FullName, "VALORANT", "live")] = launcherPath
                }
            }));

            var detected = RiotInstallLocator.Detect(manifestPath);
            Assert.Equal(launcherPath, detected.RiotClientServicesPath);
            Assert.Equal(league.FullName, detected.LeagueInstallDirectory);
        }
        finally
        {
            File.Delete(manifestPath);
            File.Delete(launcherPath);
            league.Delete();
            directory.Delete();
        }
    }
}
