using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using RiftSwitch.Services;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class LcuClientServiceTests : IDisposable
{
    private readonly string _tempDir;

    public LcuClientServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchLcuTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task PollAsync_MissingOrNullPath_DoesNotThrowAndReturnsNullSummoner()
    {
        using var service = new LcuClientService();
        var clientRunning = service.IsLeagueClientProcessRunning();

        var nullPoll = await service.PollAsync(null);
        Assert.Equal(clientRunning, nullPoll.IsClientRunning);
        Assert.Null(nullPoll.Summoner);

        var missingPoll = await service.PollAsync(Path.Combine(_tempDir, "does-not-exist"));
        Assert.Equal(clientRunning, missingPoll.IsClientRunning);
        Assert.Null(missingPoll.Summoner);
    }

    [Fact]
    public async Task PollAsync_StaleOrMalformedLockfile_DoesNotThrowAndReturnsNullSummoner()
    {
        using var service = new LcuClientService();
        var clientRunning = service.IsLeagueClientProcessRunning();

        var staleLockfile = Path.Combine(_tempDir, "lockfile");
        await File.WriteAllTextAsync(staleLockfile, "LeagueClient:999999:54321:password123:https");
        var stalePoll = await service.PollAsync(_tempDir);
        Assert.Equal(clientRunning, stalePoll.IsClientRunning);
        Assert.Null(stalePoll.Summoner);

        await File.WriteAllTextAsync(staleLockfile, "LeagueClient:badpid:notaport:pw");
        var malformedPoll = await service.PollAsync(_tempDir);
        Assert.Equal(clientRunning, malformedPoll.IsClientRunning);
        Assert.Null(malformedPoll.Summoner);
    }

    [Fact]
    public async Task PollAsync_LivePidAndMockedEndpoints_ParsesSummonerAndRankedQueues()
    {
        var lockfilePath = Path.Combine(_tempDir, "lockfile");
        await File.WriteAllTextAsync(lockfilePath, $"LeagueClient:{Environment.ProcessId}:29999:secretToken:https");

        var handler = new FakeLcuHandler();
        using var service = new LcuClientService(handler);

        var poll = await service.PollAsync(_tempDir);

        Assert.True(poll.IsClientRunning);
        Assert.NotNull(poll.Summoner);
        Assert.Equal("Hextech Prodigy#EUW", poll.Summoner!.RiotId);
        Assert.Equal(412, poll.Summoner.SummonerLevel);
        Assert.Equal(588, poll.Summoner.ProfileIconId);

        Assert.NotNull(poll.Summoner.SoloQueue);
        Assert.Equal("CHALLENGER", poll.Summoner.SoloQueue!.Tier);
        Assert.Equal(string.Empty, poll.Summoner.SoloQueue.Division);
        Assert.Equal(1084, poll.Summoner.SoloQueue.LeaguePoints);
        Assert.Equal(312, poll.Summoner.SoloQueue.Wins);
        Assert.Equal(241, poll.Summoner.SoloQueue.Losses);

        Assert.NotNull(poll.Summoner.FlexQueue);
        Assert.False(poll.Summoner.FlexQueue!.IsRanked);
        Assert.Equal("UNRANKED", poll.Summoner.FlexQueue.Tier);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FakeLcuHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);

            var path = request.RequestUri?.AbsolutePath;
            if (path == "/lol-summoner/v1/current-summoner")
            {
                const string json = """
                {
                  "gameName": "Hextech Prodigy",
                  "tagLine": "EUW",
                  "summonerLevel": 412,
                  "profileIconId": 588
                }
                """;
                return Task.FromResult(JsonResponse(json));
            }

            if (path == "/lol-ranked/v1/current-ranked-stats")
            {
                const string json = """
                {
                  "queues": [
                    {
                      "queueType": "RANKED_SOLO_5x5",
                      "tier": "CHALLENGER",
                      "division": "NA",
                      "leaguePoints": 1084,
                      "wins": 312,
                      "losses": 241
                    },
                    {
                      "queueType": "RANKED_FLEX_SR",
                      "tier": "NONE",
                      "division": "NA",
                      "leaguePoints": 0,
                      "wins": 0,
                      "losses": 0
                    }
                  ]
                }
                """;
                return Task.FromResult(JsonResponse(json));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage JsonResponse(string json) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
    }
}
